using System;

namespace TizenAmbilight
{
    /// <summary>HyperHDR colour maths (InfiniteProcessing, MIT, awawa-dev/HyperHDR b1451f2).
    /// Linear-light calibration, then sRGB encode, then a plain per-channel power (gamma), then a
    /// coloured backlight floor. Inputs and outputs are 0..1 floats.</summary>
    public static class HyperColor
    {
        public static readonly ushort[] SrgbToLinear16 = BuildDecode();
        static readonly float[] Encode512 = BuildEncode();
        sealed class GammaTable
        {
            public readonly double Gamma; public readonly float[] Lut;
            public GammaTable(double gamma)
            {
                Gamma = gamma; Lut = new float[513];
                for (int i = 0; i <= 512; i++) Lut[i] = (float)Math.Pow(i / 512.0, gamma);
            }
        }
        static volatile GammaTable _gamma;

        static ushort[] BuildDecode()
        {
            var t = new ushort[256];
            for (int i = 0; i < 256; i++)
            {
                double v = i / 255.0;
                double lin = v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
                t[i] = (ushort)(lin * 65535.0 + 0.5);
            }
            return t;
        }

        static float[] BuildEncode()
        {
            var t = new float[513];
            for (int i = 0; i <= 512; i++)
            {
                double v = i / 512.0;
                t[i] = (float)(v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055);
            }
            return t;
        }

        static float Lerp(float[] t, float x)
        {
            if (x <= 0f) return t[0];
            if (x >= 1f) return t[t.Length - 1];
            float p = x * (t.Length - 1); int i = (int)p; float f = p - i;
            return t[i] + (t[i + 1] - t[i]) * f;
        }

        public static float SrgbToLinear(byte v) { return SrgbToLinear16[v] / 65535f; }

        /// <summary>Linear 0..1 to sRGB 0..1. Exact formula below 0.02 (the table is too coarse near black).</summary>
        public static float LinearToSrgb(float lin)
        {
            if (lin <= 0f) return 0f;
            if (lin < 0.02f) return lin <= 0.0031308f ? lin * 12.92f : (float)(1.055 * Math.Pow(lin, 1 / 2.4) - 0.055);
            return Lerp(Encode512, lin);
        }

        public static float Gamma(float v, double gamma)
        {
            if (gamma == 1.0) return v;
            if (v < 0.02f && gamma < 1.0) return v <= 0f ? 0f : (float)Math.Pow(v, gamma);
            var t = _gamma;
            if (t == null || t.Gamma != gamma) { t = new GammaTable(gamma); _gamma = t; }
            return Lerp(t.Lut, v);
        }

        static float Clamp01(double v) { return v <= 0 ? 0f : v >= 1 ? 1f : (float)v; }

        /// <summary>Linear in → encoded out. Order: target-colour matrix, channel strength, gain (all
        /// linear), sRGB encode, gamma, saturation (calSat, about the max channel), vibrance, white limiter, backlight floor.</summary>
        public static void Process(ref float r, ref float g, ref float b,
                                   double calRed, double calGreen, double calBlue, double calSat,
                                   int redTo, int greenTo, int blueTo,
                                   double gain, double gamma, double backlight)
        {
            Process(ref r, ref g, ref b, calRed, calGreen, calBlue, calSat, redTo, greenTo, blueTo,
                    gain, gamma, backlight, 1.0, 0.0);
        }

        /// <summary>Vibrance, on encoded values: saturation about the max channel by
        /// k = 1 + vibrance * (1 - s)^2 * max, where s = (max - min) / max. Pale, bright colours gain the
        /// most; already saturated colours barely move (a pure colour not at all), dark tones stay calm,
        /// and greys stay neutral. 0 = off.</summary>
        public static void Vibrance(ref float r, ref float g, ref float b, double vibrance)
        {
            if (vibrance <= 0.0) return;
            float mx = Math.Max(r, Math.Max(g, b));
            if (mx <= 0f) return;
            float s = (mx - Math.Min(r, Math.Min(g, b))) / mx;
            float u = 1f - s;
            float k = 1f + (float)vibrance * u * u * mx;
            r = Clamp01(mx + (r - mx) * k);
            g = Clamp01(mx + (g - mx) * k);
            b = Clamp01(mx + (b - mx) * k);
        }

        /// <summary>White limiter, on encoded values. The whiteness of a colour is min/max of its
        /// channels; the whole colour is scaled by 1 - (1 - limit) * whiteness. Pure white ends at the
        /// limit, a fully saturated colour (one channel at 0) is untouched, and a pastel gets dimmer
        /// while keeping its hue and saturation (all channels scale together, so a muted red stays
        /// muted instead of turning into a pure red). On an RGBW strip with WLED auto-white this also
        /// lowers min(R,G,B), the part that drives the white LED. 1 = off.</summary>
        public static void LimitWhite(ref float r, ref float g, ref float b, double limit)
        {
            if (limit >= 1.0) return;
            if (limit < 0.0) limit = 0.0;
            float mx = Math.Max(r, Math.Max(g, b));
            if (mx <= 0f) return;
            float w = Math.Min(r, Math.Min(g, b)) / mx;
            float k = 1f - (float)(1.0 - limit) * w;
            r *= k; g *= k; b *= k;
        }

        public static void Process(ref float r, ref float g, ref float b,
                                   double calRed, double calGreen, double calBlue, double calSat,
                                   int redTo, int greenTo, int blueTo,
                                   double gain, double gamma, double backlight, double whiteLimit)
        {
            Process(ref r, ref g, ref b, calRed, calGreen, calBlue, calSat, redTo, greenTo, blueTo,
                    gain, gamma, backlight, whiteLimit, 0.0);
        }

        public static void Process(ref float r, ref float g, ref float b,
                                   double calRed, double calGreen, double calBlue, double calSat,
                                   int redTo, int greenTo, int blueTo,
                                   double gain, double gamma, double backlight, double whiteLimit, double vibrance)
        {
            double lr = r, lg = g, lb = b;
            if (redTo != 0xFF0000 || greenTo != 0x00FF00 || blueTo != 0x0000FF)
            {
                double rr = SrgbToLinear((byte)((redTo >> 16) & 255)), rg = SrgbToLinear((byte)((redTo >> 8) & 255)), rb = SrgbToLinear((byte)(redTo & 255));
                double gr = SrgbToLinear((byte)((greenTo >> 16) & 255)), gg = SrgbToLinear((byte)((greenTo >> 8) & 255)), gb = SrgbToLinear((byte)(greenTo & 255));
                double br = SrgbToLinear((byte)((blueTo >> 16) & 255)), bg = SrgbToLinear((byte)((blueTo >> 8) & 255)), bb = SrgbToLinear((byte)(blueTo & 255));
                double nr = lr * rr + lg * gr + lb * br;
                double ng = lr * rg + lg * gg + lb * bg;
                double nb = lr * rb + lg * gb + lb * bb;
                lr = nr; lg = ng; lb = nb;
            }
            lr *= calRed * gain; lg *= calGreen * gain; lb *= calBlue * gain;
            float er = Gamma(LinearToSrgb(Clamp01(lr)), gamma);
            float eg = Gamma(LinearToSrgb(Clamp01(lg)), gamma);
            float eb = Gamma(LinearToSrgb(Clamp01(lb)), gamma);
            if (calSat != 1.0)
            {
                float mx = Math.Max(er, Math.Max(eg, eb));
                er = Clamp01(mx + (er - mx) * calSat);
                eg = Clamp01(mx + (eg - mx) * calSat);
                eb = Clamp01(mx + (eb - mx) * calSat);
            }
            Vibrance(ref er, ref eg, ref eb, vibrance);
            LimitWhite(ref er, ref eg, ref eb, whiteLimit);
            float floor = (float)backlight;
            r = Math.Max(er, floor); g = Math.Max(eg, floor); b = Math.Max(eb, floor);
        }
    }
}
