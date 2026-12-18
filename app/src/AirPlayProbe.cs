using System;
using System.Threading;

namespace TizenAmbilight
{
    /// <summary>
    /// Is an AirPlay session running on this TV? Samsung's built-in AirPlay receiver answers
    /// GET http://127.0.0.1:7000/info with a binary plist; its integer "statusFlags" has bit 0x800 set
    /// while a session is active (measured: idle 0x244, playing 0xA44).
    ///
    /// Why: during AirPlay the video plane can answer rc=-1 ("not ready") for the whole session, so
    /// the DRM fallback (rc=-4) never engages and the strip goes dark although a cover is on screen.
    /// The poller runs on its own thread and only while it is wanted, so the render loop never blocks
    /// on HTTP.
    /// </summary>
    /// <summary>When may a plane that keeps answering rc=-1 ("not ready") hand the strip to the ppi
    /// sampler? Setting ppiOnNotReady: "off" never, "airplay" only during an AirPlay session (default),
    /// "on" always (e.g. forced by Home Assistant).</summary>
    public static class NotReadyFallback
    {
        public const int EnterAfterMs = 3000;

        public static bool Allowed(string setting, bool airplayActive)
        {
            return setting == "on" || (setting == "airplay" && airplayActive);
        }

        public static bool ShouldEnter(string setting, bool airplayActive, double notReadyMs)
        {
            return notReadyMs >= EnterAfterMs && Allowed(setting, airplayActive);
        }

        /// <summary>Normalises a Home Assistant / settings value; null when invalid.</summary>
        public static string Parse(object v)
        {
            if (v is bool) return (bool)v ? "on" : "off";
            string s = v as string;
            return s == "off" || s == "airplay" || s == "on" ? s : null;
        }
    }

    public static class AirPlayProbe
    {
        public const long SessionActiveBit = 0x800;
        public const int PollMs = 2000;

        /// <summary>Set by the render loop each iteration: poll only while the setting needs it.</summary>
        public static volatile bool Wanted;
        static volatile bool _active;
        static long _lastFlags = -1;
        static int _started;

        public static bool Active { get { return Wanted && (_active || HintActive(MonoClock.UtcNow)); } }

        /// <summary>External hint (Home Assistant): an AirPlay stream the TV's /info does not flag, e.g.
        /// Music Assistant's AirPlay 2 sender (statusFlags stay at idle). Expires after HintTtlMs unless
        /// refreshed, so a lost "false" can never keep the fallback on. Callers pass MonoClock.UtcNow:
        /// the wall clock may leap when NTP sets it after a cold boot.</summary>
        public const long HintTtlMs = 180000;
        static long _hintUntilTicks;
        public static void Hint(bool on, DateTime nowUtc)
        { System.Threading.Interlocked.Exchange(ref _hintUntilTicks, on ? nowUtc.Ticks + HintTtlMs * TimeSpan.TicksPerMillisecond : 0); }
        public static bool HintActive(DateTime nowUtc)
        {
            long until = System.Threading.Interlocked.Read(ref _hintUntilTicks);
            // A hint never has more than its TTL left; more than that means the clock went backwards.
            return nowUtc.Ticks < until && until - nowUtc.Ticks <= HintTtlMs * TimeSpan.TicksPerMillisecond;
        }
        public static long LastFlags { get { return Interlocked.Read(ref _lastFlags); } }

        public static bool IsSessionActive(long flags) { return flags >= 0 && (flags & SessionActiveBit) != 0; }

        /// <summary>Starts the background poller once. Safe to call repeatedly.</summary>
        public static void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1) return;
            var t = new Thread(Loop) { IsBackground = true, Name = "airplay-probe" };
            t.Start();
        }

        static void Loop()
        {
            System.Net.Http.HttpClient http = null;
            while (true)
            {
                if (!Wanted) { _active = false; Thread.Sleep(PollMs); continue; }
                long flags = -1;
                try
                {
                    if (http == null)
                        http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMilliseconds(1500) };
                    byte[] body = http.GetByteArrayAsync("http://127.0.0.1:7000/info").GetAwaiter().GetResult();
                    long? f = StatusFlags(body);
                    if (f.HasValue) flags = f.Value;
                }
                catch (Exception)
                {
                    // receiver off or busy: treat as no session; a fresh client on the next try
                    try { if (http != null) http.Dispose(); } catch (Exception) { }
                    http = null;
                }
                Interlocked.Exchange(ref _lastFlags, flags);
                _active = IsSessionActive(flags);
                Thread.Sleep(PollMs);
            }
        }

        // ------------------------------------------------------------------ minimal bplist00 reader

        /// <summary>Reads the integer "statusFlags" from the top-level dictionary of a binary plist.
        /// Returns null for anything that is not a well-formed bplist00 with that integer key.</summary>
        public static long? StatusFlags(byte[] b) { return TopLevelInt(b, "statusFlags"); }

        public static long? TopLevelInt(byte[] b, string key)
        {
            try
            {
                if (b == null || b.Length < 40) return null;
                if (b[0] != (byte)'b' || b[1] != (byte)'p' || b[2] != (byte)'l' || b[3] != (byte)'i' ||
                    b[4] != (byte)'s' || b[5] != (byte)'t' || b[6] != (byte)'0' || b[7] != (byte)'0') return null;
                int t = b.Length - 32;                       // trailer
                int offSize = b[t + 6], refSize = b[t + 7];
                long numObjects = ReadBE(b, t + 8, 8), top = ReadBE(b, t + 16, 8), tableOff = ReadBE(b, t + 24, 8);
                if (offSize < 1 || offSize > 8 || refSize < 1 || refSize > 8) return null;
                if (numObjects <= 0 || top >= numObjects || tableOff < 8 || tableOff + numObjects * offSize > t) return null;
                Func<long, int> offsetOf = i => (int)ReadBE(b, (int)(tableOff + i * offSize), offSize);

                int o = offsetOf(top);
                if (o < 8 || o >= t || (b[o] >> 4) != 0xD) return null;  // dict
                int p;
                long n = Count(b, o, out p);
                if (n < 0 || p + 2 * n * refSize > t) return null;
                for (long i = 0; i < n; i++)
                {
                    long kref = ReadBE(b, (int)(p + i * refSize), refSize);
                    if (kref >= numObjects) return null;
                    if (AsciiEquals(b, offsetOf(kref), t, key))
                    {
                        long vref = ReadBE(b, (int)(p + (n + i) * refSize), refSize);
                        if (vref >= numObjects) return null;
                        int vo = offsetOf(vref);
                        if (vo < 8 || vo >= t || (b[vo] >> 4) != 0x1) return null;   // int
                        int bytes = 1 << (b[vo] & 0xF);
                        if (bytes > 8 || vo + 1 + bytes > t) return null;
                        return ReadBE(b, vo + 1, bytes);
                    }
                }
                return null;
            }
            catch (Exception) { return null; }
        }

        static long ReadBE(byte[] b, int at, int n)
        {
            long v = 0;
            for (int i = 0; i < n; i++) v = (v << 8) | b[at + i];
            return v;
        }

        /// <summary>Object count of a collection/string marker; p receives the first payload byte.</summary>
        static long Count(byte[] b, int o, out int p)
        {
            int low = b[o] & 0xF;
            p = o + 1;
            if (low != 0xF) return low;
            if ((b[p] >> 4) != 0x1) return -1;               // extended count must be an int
            int bytes = 1 << (b[p] & 0xF);
            if (bytes > 8) return -1;
            long n = ReadBE(b, p + 1, bytes);
            p += 1 + bytes;
            return n;
        }

        static bool AsciiEquals(byte[] b, int o, int limit, string s)
        {
            if (o < 8 || o >= limit || (b[o] >> 4) != 0x5) return false;     // ASCII string
            int p;
            long n = Count(b, o, out p);
            if (n != s.Length || p + n > limit) return false;
            for (int i = 0; i < n; i++) if (b[p + i] != (byte)s[i]) return false;
            return true;
        }
    }
}
