using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace SmokeKit;

/// <summary>
/// MainLoop that runs a bucket of <see cref="SmokeHarness"/>es inside ONE Godot boot
/// (CI speed rework 2026-07-25 — see SmokeHarness.cs for why).
///
/// Invocation (a smoke-test runner script does this; `--` separates engine args from ours):
///   godot --headless --path . -s res://addons/SmokeKit/BatchSmokeHost.cs -- Name1 Name2 …
///
/// Per-harness results go to stdout as machine-parseable markers:
///   [BATCH-RESULT] &lt;HarnessName&gt; rc=&lt;code&gt;
/// The caller should treat a name with no marker (bucket killed / engine crash) as unfinished
/// and re-run it isolated. Process exit code: 0 = every harness rc=0, 1 = any non-zero, 2 = usage.
///
/// Isolation notes:
///   - Smoke.Reset() between harnesses — the shared Check/Fails counters are process-global and
///     would otherwise bleed a FAIL (and the vacuous-green guard) across the whole bucket.
///   - Nodes a harness leaves under Root are removed after it finishes; Paused/TimeScale reset.
///     Static/autoload state a harness mutates is NOT rolled back — that is the accepted cost of
///     sharing a boot, so a caller should re-run any batch failure isolated before reporting it.
///   - The .NET finalizer queue is drained between harnesses (see CleanupAfterHarness): a harness's
///     orphaned Resources must not be finalized on the finalizer thread while a LATER harness drives
///     the engine, or the whole bucket dies with signal 4 (#362).
///   - A harness that never Quit()s is killed by the per-harness watchdog (SMOKE_TIMEOUT env,
///     default 180s, 0 = unbounded) and reported rc=124, mirroring the old external `timeout`.
/// </summary>
public partial class BatchSmokeHost : SceneTree
{
    private readonly Queue<Type> _pending = new();
    private readonly List<Node> _rootBaseline = new();
#nullable enable
    private SmokeHarness? _active;
#nullable restore
    private string _activeName = "";
    private double _activeElapsed;
    private double _watchdogSeconds = 180;
    private int _fails;
    private bool _abort;
#nullable enable
    private MultiplayerApi? _bootMultiplayer;
#nullable restore

    public override void _Initialize()
    {
        KitLive.Announce();
        var requested = OS.GetCmdlineUserArgs();
        if (requested.Length == 0)
        {
            Log.Error("BATCH", "usage: godot --headless -s BatchSmokeHost.cs -- <HarnessName>…");
            _abort = true; // Quit here would be overridden by the frame loop starting anyway.
            return;
        }

        // Culture pin: harnesses assert formatted numbers ("×1.45"); a host whose SYSTEM locale
        // uses comma decimals (this repo's known Esperanto machine) makes .NET render "×1,45"
        // and false-fail every such check, while CI (C.UTF-8) passes. Sibling of the
        // TranslationServer.SetLocale("en") pin — that covers translated STRINGS, this covers
        // number FORMATTING. Invariant matches what CI has always exercised.
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = inv;
        System.Globalization.CultureInfo.CurrentCulture = inv;

        var timeoutEnv = OS.GetEnvironment("SMOKE_TIMEOUT");
        if (double.TryParse(timeoutEnv, out var t)) _watchdogSeconds = t;
        _bootMultiplayer = GetMultiplayer();

        var byName = typeof(BatchSmokeHost).Assembly.GetTypes()
            .Where(ty => !ty.IsAbstract && typeof(SmokeHarness).IsAssignableFrom(ty))
            .ToDictionary(ty => ty.Name);

        foreach (var name in requested)
        {
            if (byName.TryGetValue(name, out var ty))
            {
                _pending.Enqueue(ty);
            }
            else
            {
                // rc marker so the caller sees a definitive failure, not a silent absence.
                Log.Error("BATCH", $"unknown harness: {name} (not a SmokeHarness subclass)");
                Report(name, 2);
            }
        }

        // Run the leading _Initialize-only harnesses right now, before frame 1 — same engine
        // phase they ran in standalone, and a bucket of pure-init harnesses pumps zero frames.
        AdvanceUntilBlocked();
    }

    public override bool _Process(double delta)
    {
        if (_abort)
        {
            Quit(2);
            return true;
        }

        if (_active != null)
        {
            _activeElapsed += delta;
            bool done = false;
            try
            {
                done = _active._Process(delta);
            }
            catch (Exception e)
            {
                Log.Error("BATCH", $"{_activeName} _Process threw: {e}");
                FinishActive(1);
            }

            if (_active != null)
            {
                if (_active.ExitCode is int rc) FinishActive(rc);
                else if (done) FinishActive(0);
                else if (_watchdogSeconds > 0 && _activeElapsed > _watchdogSeconds)
                {
                    Log.Error("BATCH", $"{_activeName} HUNG — no Quit() within {_watchdogSeconds}s (rc=124). " +
                                "Usual cause: _Initialize threw before reaching Quit(), or a settle stage never advanced.");
                    FinishActive(124);
                }
            }
        }

        if (_active == null) AdvanceUntilBlocked();

        if (_active == null && _pending.Count == 0)
        {
            Quit(_fails == 0 ? 0 : 1);
            return true;
        }
        return false;
    }

    public override bool _PhysicsProcess(double delta)
    {
        if (_active == null) return false;
        bool done = false;
        try
        {
            done = _active._PhysicsProcess(delta);
        }
        catch (Exception e)
        {
            Log.Error("BATCH", $"{_activeName} _PhysicsProcess threw: {e}");
            FinishActive(1);
            return false;
        }
        if (_active.ExitCode is int rc) FinishActive(rc);
        else if (done) FinishActive(0);
        // Never `return true` here: quitting is decided in _Process so the two pumps can't race.
        return false;
    }

    private void AdvanceUntilBlocked()
    {
        while (_active == null && _pending.Count > 0)
        {
            var ty = _pending.Dequeue();
            var name = ty.Name;

            Smoke.Reset();
            _rootBaseline.Clear();
            foreach (var child in Root.GetChildren()) _rootBaseline.Add(child);

            SmokeHarness harness;
            try
            {
                harness = (SmokeHarness)Activator.CreateInstance(ty)!;
            }
            catch (Exception e)
            {
                Log.Error("BATCH", $"{name} constructor threw: {e}");
                Report(name, 1);
                continue;
            }
            harness.Bind(this);

            Log.Info("BATCH-BEGIN", name);
            try
            {
                harness._Initialize();
            }
            catch (Exception e)
            {
                Log.Error("BATCH", $"{name} _Initialize threw: {e}");
                Report(name, harness.ExitCode ?? 1);
                CleanupAfterHarness();
                continue;
            }

            if (harness.ExitCode is int rc)
            {
                Report(name, rc);
                CleanupAfterHarness();
                continue;
            }

            // Overrode nothing that quit synchronously — needs frames.
            _active = harness;
            _activeName = name;
            _activeElapsed = 0;
        }
    }

    private void FinishActive(int rc)
    {
        Report(_activeName, rc);
        _active = null;
        _activeName = "";
        CleanupAfterHarness();
    }

    private void Report(string name, int rc)
    {
        if (rc != 0) _fails++;
        Log.Info("BATCH-RESULT", $"{name} rc={rc}");
    }

    /// <summary>
    /// Undo the cheap-to-undo things a harness can leave behind so the next one starts clean:
    /// nodes it parked under Root (standalone runs relied on process death to clear these) and
    /// the tree-level toggles. Autoload/static mutations are intentionally NOT rolled back.
    /// </summary>
    private void CleanupAfterHarness()
    {
        foreach (var child in Root.GetChildren())
        {
            if (_rootBaseline.Contains(child)) continue;
            Root.RemoveChild(child);
            child.QueueFree();
        }
        Paused = false;
        Engine.TimeScale = 1.0;
        // CLOSE any multiplayer peer the harness installed. Standalone runs leaned on process
        // death to release the socket; in a batch the ENetMultiplayerPeer would otherwise hold
        // its port for the rest of THIS process's life, and with SMOKE_JOBS>1 a harness in a
        // CONCURRENT bucket binding the same port then fails "Couldn't create an ENet host."
        // (observed in production: one harness's lingering bound port broke a sibling harness —
        // and the isolated re-run too, because the socket was still alive in the sibling process).
        var mp = GetMultiplayer();
        if (mp.MultiplayerPeer is { } peer && peer is not OfflineMultiplayerPeer)
        {
            peer.Close();
            mp.MultiplayerPeer = new OfflineMultiplayerPeer();
        }
        if (_bootMultiplayer != null) SetMultiplayer(_bootMultiplayer);
        Smoke.Reset();

        // DRAIN THE .NET FINALIZER QUEUE HERE, on a quiescent main thread (#362).
        //
        // Every harness orphans C#-owned RefCounteds — ProjectileProperties, ProjectileModifier,
        // ChannelerFrame and friends are all `: Resource`. Standalone runs never had to think about
        // them because the process died at the end of the harness; in a batch they pile up as
        // garbage and are collected at an arbitrary later moment, on the .NET FINALIZER THREAD,
        // while the MAIN thread is running a LATER harness.
        //
        // That is a genuine data race inside the engine's disposal path, and Godot's debug build
        // asserts on it rather than tolerating it:
        //
        //     FATAL: Condition "gchandle.is_released()" is true.
        //        at: mono_object_disposed_baseref (modules/mono/csharp_script.cpp:1835)
        //        C# backtrace: GodotObject.Dispose(bool) <- GodotObject.Finalize() <- GC.RunFinalizers()
        //
        // CRASH_COND is GENERATE_TRAP, so the whole BUCKET dies with signal 4 mid-harness — and the
        // "caller thread can't call propagate_notification() on /root" line that follows it is just
        // NOTIFICATION_CRASH being delivered from the finalizer thread, not a second bug.
        //
        // The crashing branch is specifically the one where the NATIVE refcount outlives the managed
        // wrapper: _unreference_owner_unsafe() returns false, the gchandle is released, and the engine
        // re-hydrates a fresh managed instance from the finalizer thread — concurrently with the main
        // thread dropping native refs of its own (a QueueFree flush, a sim teardown). Plain `new
        // Resource()` garbage never reaches it (its refcount hits zero and the owner is just deleted),
        // which is why the crash only shows up in long buckets that load and drop CACHED resources.
        //
        // We cannot patch the engine, but we own WHEN finalization happens. Collect and drain right
        // here, between harnesses: the main thread is parked inside WaitForPendingFinalizers and is
        // therefore releasing nothing, so the window the race needs does not exist. Measured against
        // the crash-era #164 snapshot that first surfaced this, on the reporter's exact bucket:
        // 11/24 runs crashed without this, 0/22 with it — and 10 of each arm were run INTERLEAVED
        // (3/10 vs 0/10), so the difference is the drain and not machine drift.
        //
        // Cost is a full Gen-2 collection per harness: measured at ~15-100ms per harness over a
        // 6-harness bucket (4.4-5.9s off vs 4.6-6.5s on, interleaved), i.e. a few seconds spread
        // across the whole suite's parallel buckets. Cheap against a bucket that dies outright.
        // A finalizer that blocked forever would hang here, but the caller's per-bucket external
        // timeout already bounds that.
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }
}
