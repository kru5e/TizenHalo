using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace TizenAmbilight
{
    /// <summary>Room light from the TV's own ambient colour sensor (the one its adaptive brightness
    /// uses), plus the picture backlight setting. Signatures from this firmware's Tizen.TV.System.dll
    /// (Avocd). Read-only: nothing on the TV is changed.</summary>
    public static class TvLight
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ColorSensorInfos { public int RedAdc, GreenAdc, BlueAdc, WhiteAdc, IrAdc, Lux, Cct; }

        [DllImport("/usr/lib/libavoc.so", CallingConvention = CallingConvention.Cdecl)]
        static extern int avoc_get_color_sensor_info(ref ColorSensorInfos info);
        [DllImport("/usr/lib/libavoc.so", CallingConvention = CallingConvention.Cdecl)]
        static extern int avoc_get_backlight(int desktopId, out int value, int saveType);

        public static volatile int Lux = -1, Cct = -1, Backlight = -1;
        public static volatile string Error = "Not queried yet";
        static double _logLux = double.NaN;          // smoothed log10(lux + 1)
        static long _updatedTicks;
        static int _started;

        /// <summary>Smoothed lux (seconds-scale EMA in log space), or -1 when the sensor is unavailable.</summary>
        public static double SmoothedLux
        { get { double l = _logLux; return double.IsNaN(l) || !Available ? -1 : Math.Pow(10, l) - 1; } }

        public static bool Available
        { get { return (MonoClock.UtcNow.Ticks - Interlocked.Read(ref _updatedTicks)) < TimeSpan.TicksPerSecond * 10; } }

        /// <summary>Brightness factor for the strip from room light: <paramref name="min"/> at or below
        /// <paramref name="luxDark"/>, 1 at or above <paramref name="luxBright"/>, log-linear between
        /// (perception and the TV's own adaptation are roughly logarithmic in lux). Unknown lux (&lt;0) → 1.</summary>
        public static double AmbientFactor(double lux, double luxDark, double luxBright, double min)
        {
            if (double.IsNaN(lux) || double.IsNaN(min) || double.IsNaN(luxDark) || double.IsNaN(luxBright) || lux < 0 || min >= 1.0) return 1.0;
            if (luxDark < 0) luxDark = 0;
            if (luxBright <= luxDark) luxBright = luxDark + 1;
            double a = Math.Log10(luxDark + 1), b = Math.Log10(luxBright + 1), x = Math.Log10(lux + 1);
            double t = (x - a) / (b - a);
            if (t < 0) t = 0; if (t > 1) t = 1;
            t = t * t * (3 - 2 * t);   // smoothstep: no kink at either end
            return min + (1.0 - min) * t;
        }

        public static void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            var th = new Thread(Loop) { IsBackground = true, Name = "tv-light" };
            th.Start();
        }

        static void Loop()
        {
            bool backlightBroken = false;
            while (true)
            {
                try
                {
                    var info = new ColorSensorInfos();
                    int rc = avoc_get_color_sensor_info(ref info);
                    if (rc == 0 && info.Lux >= 0)
                    {
                        Lux = info.Lux; Cct = info.Cct;
                        double l = Math.Log10(info.Lux + 1.0);
                        double prev = _logLux;
                        // ~8 s time constant at 1 Hz: lamps switching are followed, flicker is not
                        _logLux = double.IsNaN(prev) || !Available ? l : prev + (l - prev) * 0.12;
                        Interlocked.Exchange(ref _updatedTicks, MonoClock.UtcNow.Ticks);
                        Error = "";
                    }
                    else Error = "avoc_get_color_sensor_info rc=" + rc + " lux=" + info.Lux;
                    if (!backlightBroken)
                    {
                        int v;
                        int brc = avoc_get_backlight(0, out v, 0);
                        if (brc == 0) Backlight = v; else Backlight = -1;
                    }
                }
                catch (DllNotFoundException e) { Error = e.GetType().Name; return; }
                catch (EntryPointNotFoundException e) { Error = e.GetType().Name + ": " + e.Message; backlightBroken = true; }
                catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; }
                Thread.Sleep(1000);
            }
        }
    }
}
