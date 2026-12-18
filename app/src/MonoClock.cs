using System;
using System.Diagnostics;

namespace TizenAmbilight
{
    /// <summary>A UTC-shaped clock that never jumps. The TV's wall clock is set by NTP some time after
    /// a cold boot and can leap by hours or years; a timeout measured against DateTime.UtcNow then
    /// expires at once or freezes for the size of the leap. Use this for every "how long ago" and
    /// "until when" inside the process, and DateTime.UtcNow only for timestamps people read.</summary>
    public static class MonoClock
    {
        static readonly DateTime Origin = DateTime.UtcNow;
        static readonly Stopwatch Elapsed = Stopwatch.StartNew();
        public static DateTime UtcNow { get { return Origin + Elapsed.Elapsed; } }
        public static long Ms { get { return Elapsed.ElapsedMilliseconds; } }
    }
}
