using Godot;

namespace SmokeKit;

/// <summary>
/// Base class for smoke harnesses (CI speed rework 2026-07-25). Harnesses used to each derive
/// SceneTree and run as their own MainLoop — one full Godot+Mono cold boot per harness, which
/// was ~95% of the ~10-minute CI smoke tier (188 boots × ~3.3s; the checks themselves are
/// milliseconds). Now harnesses are plain objects hosted by <see cref="BatchSmokeHost"/>, which
/// runs a whole bucket of them inside ONE engine boot.
///
/// The contract is unchanged on purpose so the migration diff stays mechanical:
///   - `_Initialize()` runs once; `_Process(delta)` (if overridden) is pumped with REAL engine
///     frames until the harness calls <see cref="Quit"/> or returns true.
///   - `Quit(0)` = pass, `Quit(1)` = fail — recorded, not process-exit; the host aggregates.
///   - `Root`/`GetRoot()`/`CurrentScene`/`AutoAcceptQuit` proxy the LIVE SceneTree (the host),
///     so scene-instancing harnesses behave exactly as before: children added under Root get
///     _Ready and real _Process ticks. The host removes any nodes a harness leaves behind.
///
/// Discovery: a runner finds harnesses by grepping for `: SmokeHarness`, so deriving from this
/// class is what enrols a harness in the batch. A harness that must keep its own MainLoop —
/// one driving a simulation at its own rate, say — stays `: SceneTree` instead and is
/// excluded from the batch path; run those standalone with Godot's `-s`.
/// </summary>
public abstract class SmokeHarness
{
    /// <summary>Creates one. The first kit object in a process prints the liveness marker.</summary>
    protected SmokeHarness() => KitLive.Announce();

    /// <summary>The live SceneTree (the batch host). Pass this to helpers that need a tree.</summary>
    public SceneTree Tree { get; private set; } = null!;

    /// <summary>Exit code recorded by <see cref="Quit"/>; null while still running.</summary>
    public int? ExitCode { get; private set; }

    public Window Root => Tree.Root;
    public Window GetRoot() => Tree.Root;
    public Node CurrentScene => Tree.CurrentScene;

    public bool AutoAcceptQuit
    {
        get => Tree.AutoAcceptQuit;
        set => Tree.AutoAcceptQuit = value;
    }

    // Multiplayer plumbing proxies — harnesses install offline/dummy MultiplayerApi instances.
    // BatchSmokeHost restores the boot-time api after each harness so an install can't leak.
#nullable enable
    public MultiplayerApi GetMultiplayer(NodePath? forPath = null) => Tree.GetMultiplayer(forPath);
    public void SetMultiplayer(MultiplayerApi? multiplayer, NodePath? rootPath = null) => Tree.SetMultiplayer(multiplayer, rootPath);
#nullable restore

    public Godot.Collections.Array<Node> GetNodesInGroup(StringName group) => Tree.GetNodesInGroup(group);

    /// <summary>
    /// Record the harness verdict. First call wins (matches SceneTree.Quit, where a second call
    /// before frame-end could not lower an already-requested exit either). Code after Quit()
    /// still executes, exactly like the old in-process behaviour.
    /// </summary>
    public void Quit(int exitCode = 0) => ExitCode ??= exitCode;

    /// <summary>Runs once, before any frame is pumped for this harness.</summary>
    public virtual void _Initialize() { }

    /// <summary>
    /// Pumped once per engine frame until Quit() is called or this returns true (the MainLoop
    /// "done" convention the SceneTree-era harnesses already used).
    /// </summary>
    public virtual bool _Process(double delta) => false;

    /// <summary>Pumped once per PHYSICS tick, same done convention (AutoStepHarness uses this).</summary>
    public virtual bool _PhysicsProcess(double delta) => false;

    internal void Bind(SceneTree tree) => Tree = tree;
}
