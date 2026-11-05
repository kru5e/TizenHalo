using System;
using System.Diagnostics;
using System.Threading;

namespace TizenAmbilight
{
    /// <summary>Output clock for pipeline=hyperhdr: springs every tick at the mode's rate, anti-flicker,
    /// zone → LED mapping, DRGB send. Stops itself 1100 ms after the last Submit (same contract as
    /// InterpolatedOutput, so the phase-1 hold/release logic is unchanged).</summary>
    public static class SpringOutput
    {
        static readonly object Gate = new object();
        static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static readonly SpringState State = new SpringState(1);
        static Thread worker; static bool active; static string ip; static int port, ledCount, mapOffset; static bool mapReverse;
        static byte timeout; static ModeProfile profile; static float floor;
        static double updated, lastTick, meterStart; static long meterCount, sent, failed;
        static byte[] r8 = new byte[1], g8 = new byte[1], b8 = new byte[1];
        static volatile byte[] _last;
        public static bool Active { get { lock (Gate) return active; } }
        public static double ActualFps { get; private set; }
        public static long Sent { get { return Interlocked.Read(ref sent); } }
        public static long Failed { get { return Interlocked.Read(ref failed); } }
        public static string LastError { get; private set; }
        public static byte[] LastPacket { get { var p = _last; return p == null ? null : (byte[])p.Clone(); } }
        public static string ActiveMode { get { var p = profile; return p == null ? "" : p.Name; } }

        public static void Submit(string host, int udpPort, float[] r, float[] g, float[] b, int leds, int offset, bool reverse,
                                  byte timeoutSeconds, ModeProfile mode, float backlight)
        {
            lock (Gate)
            {
                bool reset = !active || ip != host || port != udpPort || State.Count != r.Length;
                if (reset) { State.Reset(); meterStart = Clock.Elapsed.TotalMilliseconds; meterCount = 0; ActualFps = 0; lastTick = Clock.Elapsed.TotalMilliseconds; }
                ip = host; port = udpPort; ledCount = leds < 1 ? r.Length : leds; mapOffset = offset; mapReverse = reverse;
                timeout = timeoutSeconds; profile = mode; floor = backlight;
                State.SetTarget(r, g, b);
                updated = Clock.Elapsed.TotalMilliseconds; active = true;
                if (worker == null) { worker = new Thread(Run) { IsBackground = true }; worker.Start(); }
                if (reset) Wake.Set();
            }
        }

        public static void Stop() { lock (Gate) { active = false; ActualFps = 0; State.Reset(); _last = null; } Wake.Set(); }

        static void Run()
        {
            while (true)
            {
                int wait = 1000;
                lock (Gate)
                {
                    double now = Clock.Elapsed.TotalMilliseconds;
                    if (active && now - updated > 1100) { active = false; ActualFps = 0; State.Reset(); _last = null; }
                    if (active)
                    {
                        double dt = now - lastTick; lastTick = now;
                        State.Step(dt, profile.Stiffness, profile.Damping, floor);
                        int zones = State.Count;
                        if (r8.Length != zones) { r8 = new byte[zones]; g8 = new byte[zones]; b8 = new byte[zones]; }
                        State.Render(r8, g8, b8);
                        var p = new byte[2 + ledCount * 3]; p[0] = 2; p[1] = timeout;
                        for (int led = 0; led < ledCount; led++)
                        {
                            int o = 2 + led * 3;
                            if (led >= zones) continue;     // past the zone count: black (array is zeroed)
                            int i = WledOutput.ZoneIndexForLed(led, zones, mapOffset, mapReverse);
                            p[o] = r8[i]; p[o + 1] = g8[i]; p[o + 2] = b8[i];
                        }
                        LastError = WledOutput.Send(ip, port, p);
                        if (LastError == null) { Interlocked.Increment(ref sent); meterCount++; _last = p; } else Interlocked.Increment(ref failed);
                        double elapsed = now - meterStart; if (elapsed >= 1000) { ActualFps = meterCount * 1000 / elapsed; meterCount = 0; meterStart = now; }
                        wait = Math.Max(1, (int)Math.Round(1000.0 / Math.Max(1, profile.Hz)));
                    }
                }
                Wake.WaitOne(wait);
            }
        }
    }
}
