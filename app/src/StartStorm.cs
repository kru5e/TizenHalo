using System;
using System.Collections.Generic;
using System.Globalization;

namespace TizenAmbilight
{
    /// <summary>Crash-storm decision, ported from TizenAmbilight v10 (MIT). Pure, so it is host-tested;
    /// the file handling and the cooldown loop live in Supervision.cs.
    ///
    /// With auto-restart on, the TV relaunches the service after every abnormal exit. If something
    /// kills it at startup, that becomes a restart loop. More than MaxStarts starts within WindowMs
    /// means a loop: the process then stays alive but idle (no capture calls) for CooldownMs, counted
    /// from the start that tripped the guard, and afterwards starts normally. Staying alive gives the
    /// platform nothing to restart; the timed end means the cooldown can never stick.</summary>
    public static class StartStorm
    {
        public const int MaxStarts = 5;
        public const long WindowMs = 600000;    // look back 10 min ...
        public const long CooldownMs = 600000;  // ... and idle 10 min when it trips

        /// <summary>The starts with 0 &lt;= now - t &lt; window, sorted. Older starts and starts in
        /// the future (the clock stepped back) are dropped.</summary>
        public static List<long> Recent(IEnumerable<long> startUnixMs, long nowMs, long windowMs = WindowMs)
        {
            var r = new List<long>();
            if (startUnixMs != null)
                foreach (long t in startUnixMs)
                    if (nowMs - t >= 0 && nowMs - t < windowMs) r.Add(t);
            r.Sort();
            return r;
        }

        /// <summary>True while a storm's cooldown runs: some start s &lt;= now had more than maxStarts
        /// starts in (s - window, s], and now - s &lt; cooldown.</summary>
        public static bool InCooldown(IList<long> startUnixMs, long nowMs, int maxStarts = MaxStarts,
                                      long windowMs = WindowMs, long cooldownMs = CooldownMs)
        {
            if (startUnixMs == null) return false;
            var s = new List<long>();
            foreach (long t in startUnixMs) if (t <= nowMs) s.Add(t);
            s.Sort();
            for (int i = s.Count - 1; i >= 0; i--)
            {
                if (nowMs - s[i] >= cooldownMs) break;   // sorted: every earlier start is older still
                int n = 0;
                for (int j = i; j >= 0 && s[i] - s[j] < windowMs; j--) n++;
                if (n > maxStarts) return true;
            }
            return false;
        }

        /// <summary>True when an IOException from opening the instance lock means another process
        /// holds it. .NET on Linux/macOS reports a held flock as the raw errno EWOULDBLOCK (11 Linux,
        /// 35 macOS; measured on the host with .NET 8); Windows-style runtimes use the sharing/lock
        /// violation HRESULTs. Anything else (missing dir, access denied, I/O or full storage) is a
        /// storage error, and a storage error must never stop capture.</summary>
        public static bool IsLockContention(int hresult)
        {
            return hresult == 11 || hresult == 35 ||
                   hresult == unchecked((int)0x80070020) || hresult == unchecked((int)0x80070021);
        }

        /// <summary>True when the installed build differs from the one that recorded the start history
        /// (a reinstall); an unknown current stamp never clears anything.</summary>
        public static bool IsNewBuild(string seen, string current)
        {
            if (string.IsNullOrEmpty(current)) return false;
            return seen == null || seen.Trim() != current;
        }

        /// <summary>Persisted form: one invariant integer (Unix ms) per line; anything else is skipped.</summary>
        public static List<long> Parse(IEnumerable<string> lines)
        {
            var r = new List<long>();
            if (lines == null) return r;
            foreach (string ln in lines)
            {
                long t;
                if (ln != null && long.TryParse(ln.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out t)) r.Add(t);
            }
            return r;
        }

        public static string[] Format(IList<long> starts)
        {
            var r = new string[starts.Count];
            for (int i = 0; i < r.Length; i++) r[i] = starts[i].ToString(CultureInfo.InvariantCulture);
            return r;
        }
    }
}
