using System;

namespace TizenAmbilight
{
    public enum IdleAction { Wait, HoldLast, Release, Blackout }

    /// <summary>What to do while there is no usable picture. Pure, so it is tested on the host.
    /// "release" (fork default) hands the strip back to WLED: it keeps the last colours for
    /// releaseAfterMs so short gaps do not flash the WLED preset, then sends nothing, and WLED's
    /// realtime timeout restores its own state. "black" is upstream TizenHalo: blank and hold black.</summary>
    public static class ReleasePolicy
    {
        public static IdleAction Decide(bool outputEnabled, double msSinceGoodFrame, string idleBehavior,
                                        int releaseAfterMs, int blankAfterMs)
        {
            bool black = idleBehavior == "black";
            if (!outputEnabled) return black ? IdleAction.Blackout : IdleAction.Release;
            if (msSinceGoodFrame < 0) return black ? IdleAction.Wait : IdleAction.Release;
            if (black) return msSinceGoodFrame >= blankAfterMs ? IdleAction.Blackout : IdleAction.Wait;
            return msSinceGoodFrame >= releaseAfterMs ? IdleAction.Release : IdleAction.HoldLast;
        }

        /// <summary>DRGB timeout byte for a held frame: covers the remaining hold, capped at 4 s so
        /// capture-failure backoff gaps (up to 2 s, standby 3 s) never let WLED drop live mode.</summary>
        public static byte HoldTimeoutSeconds(double remainingHoldMs)
        {
            return (byte)Math.Max(1, Math.Min(4, (int)Math.Ceiling(remainingHoldMs / 1000.0)));
        }

        /// <summary>Longest frame-less sleep while a held frame is being kept alive.</summary>
        public const int HoldPollMs = 400;

        /// <summary>Caps the capture-failure backoff while holding, so the hold resend (and the
        /// release at releaseAfterMs) is not starved by a 1-2 s sleep.</summary>
        public static int CapIdleSleep(int sleepMs, bool holding)
        {
            return holding ? Math.Min(sleepMs, HoldPollMs) : sleepMs;
        }

        public static string StateName(IdleAction a)
        {
            switch (a)
            {
                case IdleAction.HoldLast: return "holding";
                case IdleAction.Release: return "released";
                case IdleAction.Blackout: return "blanked";
                default: return "waiting";
            }
        }
    }
}
