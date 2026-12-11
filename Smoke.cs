using Godot;

namespace SmokeKit;

/// <summary>
/// Shared smoke-harness assertion helper — audit P2-1 vacuous-green guard (2026-07-17).
///
/// The suite grew four-plus hand-rolled assert idioms (local Check(), fails++, probe
/// RunAll() counts, _pass/_fail fields), which makes "did this green harness actually
/// CHECK anything?" statically unanswerable. A harness whose checks sit behind an
/// early-return or an empty loop exits 0 having verified nothing — permanently green,
/// permanently useless.
///
/// NEW HARNESSES MUST USE THIS: call <see cref="Check"/> for every assertion and end
/// _Initialize with <see cref="Finish"/>. Finish refuses to report success when ZERO
/// checks ran — the vacuous-green shape fails loudly instead of shipping.
///
/// Legacy harnesses predating this rule are grandfathered; migrate them opportunistically
/// when you touch one.
/// </summary>
public static class Smoke
{
    // The first use of any kit type prints the liveness marker.
    static Smoke() => KitLive.Announce();

    public static int Checks { get; private set; }
    public static int Fails { get; private set; }

    public static void Check(bool cond, string label)
    {
        Checks++;
        if (cond)
        {
            Log.Debug("Smoke", $"PASS: {label}");
        }
        else
        {
            Fails++;
            Log.Error("Smoke", $"FAIL: {label}");
        }
    }

    /// <summary>
    /// Print the machine-readable summary and Quit. checks==0 is a FAILURE by definition
    /// (the vacuous-green guard): a harness that asserted nothing must never report green.
    /// </summary>
    public static void Finish(SmokeHarness harness, string harnessName)
    {
        harness.Quit(Verdict(harnessName));
    }

    /// <summary>SceneTree overload, for a harness that keeps its own MainLoop rather than
    /// running under the batch host.</summary>
    public static void Finish(SceneTree tree, string harnessName)
    {
        tree.Quit(Verdict(harnessName));
    }

    private static int Verdict(string harnessName)
    {
        if (Checks == 0)
        {
            Log.Error("SMOKE-SUMMARY", $"{harnessName}: VACUOUS — 0 checks executed. " +
                        "A green run that verified nothing is a failure (P2-1 guard). " +
                        "If your checks live behind a loop/early-return, the setup they need is broken.");
            return 1;
        }

        Log.Info("SMOKE-SUMMARY", $"{harnessName}: checks={Checks} fails={Fails}");
        return Fails == 0 ? 0 : 1;
    }

    /// <summary>
    /// Zero the process-global counters. BatchSmokeHost calls this between harnesses — without
    /// it one FAIL (or one vacuous run) would bleed into every later harness in the bucket.
    /// </summary>
    internal static void Reset()
    {
        Checks = 0;
        Fails = 0;
    }
}
