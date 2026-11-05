using System;
using TizenAmbilight;

static class ReleasePolicyTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        // release mode
        Check(ReleasePolicy.Decide(true, 100, "release", 5000, 1100) == IdleAction.HoldLast, "short gap holds last colours");
        Check(ReleasePolicy.Decide(true, 4999, "release", 5000, 1100) == IdleAction.HoldLast, "just before the limit still holds");
        Check(ReleasePolicy.Decide(true, 5000, "release", 5000, 1100) == IdleAction.Release, "at the limit the strip is released");
        Check(ReleasePolicy.Decide(true, -1, "release", 5000, 1100) == IdleAction.Release, "no frame yet: nothing to hold");
        Check(ReleasePolicy.Decide(false, 10, "release", 5000, 1100) == IdleAction.Release, "output off releases at once");
        // black mode (upstream behaviour)
        Check(ReleasePolicy.Decide(true, 1000, "black", 5000, 1100) == IdleAction.Wait, "black: wait before blanking");
        Check(ReleasePolicy.Decide(true, 1100, "black", 5000, 1100) == IdleAction.Blackout, "black: blank after blankAfterMs");
        Check(ReleasePolicy.Decide(true, -1, "black", 5000, 1100) == IdleAction.Wait, "black: never blank before a first frame");
        Check(ReleasePolicy.Decide(false, 10, "black", 5000, 1100) == IdleAction.Blackout, "black: output off blanks");
        Check(ReleasePolicy.StateName(IdleAction.Release) == "released", "state name");
        Check(ReleasePolicy.HoldTimeoutSeconds(4500) == 4, "timeout capped at 4");
        Check(ReleasePolicy.HoldTimeoutSeconds(2500) == 3, "timeout rounds up");
        Check(ReleasePolicy.HoldTimeoutSeconds(1) == 1, "timeout min 1 (1 ms)");
        Check(ReleasePolicy.HoldTimeoutSeconds(0) == 1, "timeout min 1 (0)");
        Check(ReleasePolicy.HoldTimeoutSeconds(-50) == 1, "timeout min 1 (negative)");
        Check(ReleasePolicy.HoldTimeoutSeconds(10000) == 4, "timeout capped at 4 (10 s)");
        Check(ReleasePolicy.StateName(IdleAction.HoldLast) == "holding", "state holding");
        Check(ReleasePolicy.StateName(IdleAction.Wait) == "waiting", "state waiting");
        Check(ReleasePolicy.StateName(IdleAction.Blackout) == "blanked", "state blanked");
        Check(ReleasePolicy.CapIdleSleep(2000, true) == 400, "hold caps long sleep at HoldPollMs");
        Check(ReleasePolicy.CapIdleSleep(200, true) == 200, "hold keeps short sleep");
        Check(ReleasePolicy.CapIdleSleep(2000, false) == 2000, "no hold: sleep untouched");
        Check(ReleasePolicy.CapIdleSleep(400, true) == 400, "hold: sleep equal to cap");
        Console.WriteLine("PASS: release policy");
    }
}
