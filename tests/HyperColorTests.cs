using System;
using System.Collections.Generic;
using TizenAmbilight;

static class HyperColorTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    static bool Near(double a, double b, double eps) { return Math.Abs(a - b) <= eps; }
    public static void Run()
    {
        Check(HyperColor.SrgbToLinear16[0] == 0 && HyperColor.SrgbToLinear16[255] == 65535, "table ends");
        Check(Near(HyperColor.SrgbToLinear(128), 0.2158605, 1e-4), "sRGB 128 -> linear");
        for (int i = 0; i < 256; i++)
            Check(Near(HyperColor.LinearToSrgb(HyperColor.SrgbToLinear((byte)i)) * 255.0, i, 1.0), "round trip " + i);
        Check(Near(HyperColor.LinearToSrgb(0.5f), 0.7353570, 2e-3), "linear 0.5 -> sRGB 0.735");
        Check(Near(HyperColor.Gamma(0.5f, 1.5), 0.3535534, 2e-3), "gamma 1.5 on 0.5");
        Check(HyperColor.Gamma(0.5f, 1.0) == 0.5f, "gamma 1 is identity");
        float r = 0, g = 0, b = 0;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0039);
        Check(Near(r, 0.0039, 1e-6) && Near(g, 0.0039, 1e-6) && Near(b, 0.0039, 1e-6), "backlight floor");
        r = 0.2f; g = 0.4f; b = 0.6f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0);
        Check(Near(r, HyperColor.LinearToSrgb(0.2f), 1e-3) && Near(b, HyperColor.LinearToSrgb(0.6f), 1e-3), "identity calibration = plain encode");
        r = 1f; g = 0f; b = 0f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF8000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0);
        Check(r > 0.99f && g > 0.5f && b < 0.01f, "red -> orange matrix in linear light");
        r = 0.5f; g = 0.5f; b = 0.5f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 2.0, 1.0, 0.0);
        Check(Near(r, 1.0, 1e-6), "gain 2 clamps to 1");
        r = 0.7f; g = 0.2f; b = 0.1f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 0.0, 0xFF0000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0);
        Check(Near(r, g, 1e-6) && Near(g, b, 1e-6), "calSat 0 collapses to grey");
        r = 0.4f; g = 0.4f; b = 0.4f;
        HyperColor.Process(ref r, ref g, ref b, 0.5, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0);
        Check(Near(r, HyperColor.LinearToSrgb(0.2f), 1e-3) && Near(g, HyperColor.LinearToSrgb(0.4f), 1e-3) && Near(b, HyperColor.LinearToSrgb(0.4f), 1e-3), "calRed 0.5 scales red only, in linear light");
        r = 0.3f; g = 0.3f; b = 0.3f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 1.0, 1.5, 0.0);
        Check(Near(r, HyperColor.Gamma(HyperColor.LinearToSrgb(0.3f), 1.5), 1e-3), "gamma applied inside Process");
        Check(Near(HyperColor.Gamma(0.001f, 0.5), Math.Sqrt(0.001), 1e-4), "gamma < 1 exact near black");
        // white limiter: only min(r,g,b) is scaled
        r = 1f; g = 1f; b = 1f;
        HyperColor.LimitWhite(ref r, ref g, ref b, 0.5);
        Check(Near(r, 0.5, 1e-6) && Near(g, 0.5, 1e-6) && Near(b, 0.5, 1e-6), "white limiter: white -> limit");
        r = 1f; g = 0f; b = 0.3f;
        HyperColor.LimitWhite(ref r, ref g, ref b, 0.5);
        Check(r == 1f && g == 0f && Near(b, 0.3, 1e-6), "white limiter: saturated colour untouched");
        r = 1f; g = 0.6f; b = 0.6f;
        HyperColor.LimitWhite(ref r, ref g, ref b, 0.5);
        Check(Near(r, 0.7, 1e-6) && Near(g, 0.42, 1e-6) && Near(b, 0.42, 1e-6), "white limiter: pastel gets darker");
        Check(Near((r - g) / r, 0.4, 1e-5), "white limiter keeps the saturation of pastels (muted red stays muted)");
        r = 0.8f; g = 0.8f; b = 0.8f;
        HyperColor.LimitWhite(ref r, ref g, ref b, 1.0);
        Check(r == 0.8f, "white limiter 1 = off");
        r = 1f; g = 1f; b = 1f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0039, 0.6);
        Check(Near(r, 0.6, 1e-5) && Near(b, 0.6, 1e-5), "Process applies white limit");
        r = 0f; g = 0f; b = 0f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0039, 0.6);
        Check(Near(r, 0.0039, 1e-6), "backlight floor survives the white limiter");
        // white limit settings + HA contract
        var d = LocalSettings.Defaults();
        Check(Convert.ToDouble(d["whiteLimit"]) == 0.7 && Convert.ToDouble(d["whiteLimitAirplay"]) == 0.45, "white limit defaults");
        bool threw = false;
        try { LocalSettings.MergeAndValidate(d, new Dictionary<string, object> { { "whiteLimit", 0.1 } }); } catch (ArgumentException) { threw = true; }
        Check(threw, "white limit below 0.2 rejected");
        var hp = HaApi.ToPatch(new Dictionary<string, object> { { "white_limit", 60L }, { "white_limit_airplay", 40L }, { "saturation", 130L } });
        Check(Near((double)hp["whiteLimit"], 0.6, 1e-9) && Near((double)hp["whiteLimitAirplay"], 0.4, 1e-9) && Near((double)hp["calSat"], 1.3, 1e-9), "HA percent -> settings");
        threw = false;
        try { HaApi.ToPatch(new Dictionary<string, object> { { "white_limit", 10L } }); } catch (ArgumentException) { threw = true; }
        Check(threw, "HA white_limit below 20 rejected");
        var hs = HaApi.Status(new Dictionary<string, object>(), d);
        Check((int)hs["white_limit"] == 70 && (int)hs["white_limit_airplay"] == 45 && (int)hs["saturation"] == 100, "HA status reports percents");
        // room light factor
        Check(TvLight.AmbientFactor(-1, 5, 150, 0.5) == 1.0, "unknown lux -> full");
        Check(Near(TvLight.AmbientFactor(0, 5, 150, 0.5), 0.5, 1e-9) && Near(TvLight.AmbientFactor(5, 5, 150, 0.5), 0.5, 1e-9), "dark -> min");
        Check(Near(TvLight.AmbientFactor(150, 5, 150, 0.5), 1.0, 1e-9) && Near(TvLight.AmbientFactor(3000, 5, 150, 0.5), 1.0, 1e-9), "bright -> full");
        double m1 = TvLight.AmbientFactor(20, 5, 150, 0.5), m2 = TvLight.AmbientFactor(60, 5, 150, 0.5);
        Check(m1 > 0.5 && m1 < m2 && m2 < 1.0, "monotonic between");
        Check(TvLight.AmbientFactor(0, 5, 150, 1.0) == 1.0, "ambientMin 1 = off");
        var hp2 = HaApi.ToPatch(new Dictionary<string, object> { { "ambient_min", 40L } });
        Check(Near((double)hp2["ambientMin"], 0.4, 1e-9), "HA ambient_min percent");
        // vibrance: pale bright colours gain, saturated ones do not
        r = 1f; g = 0f; b = 0f; HyperColor.Vibrance(ref r, ref g, ref b, 1.0);
        Check(r == 1f && g == 0f && b == 0f, "vibrance: pure colour untouched");
        r = 0.8f; g = 0.8f; b = 0.8f; HyperColor.Vibrance(ref r, ref g, ref b, 1.0);
        Check(r == 0.8f && g == 0.8f && b == 0.8f, "vibrance: grey stays neutral");
        Func<float, float, float, float> sat = (x, y, z) => (Math.Max(x, Math.Max(y, z)) - Math.Min(x, Math.Min(y, z))) / Math.Max(x, Math.Max(y, z));
        r = 1f; g = 0.8f; b = 0.8f; HyperColor.Vibrance(ref r, ref g, ref b, 1.0);
        float paleGain = sat(r, g, b) / 0.2f;
        r = 0.85f; g = 0.45f; b = 0.5f; float s0 = sat(r, g, b); HyperColor.Vibrance(ref r, ref g, ref b, 1.0);
        float mutedGain = sat(r, g, b) / s0;
        Check(paleGain > 1.5f && mutedGain < 1.3f && mutedGain > 1.0f, "vibrance: pale gains much, muted red little (" + paleGain + "/" + mutedGain + ")");
        r = 0.25f; g = 0.2f; b = 0.2f; HyperColor.Vibrance(ref r, ref g, ref b, 1.0);
        Check(sat(r, g, b) / 0.2f < 1.25f, "vibrance: dark tones stay calm");
        r = 1f; g = 0.8f; b = 0.8f; HyperColor.Vibrance(ref r, ref g, ref b, 0.0);
        Check(g == 0.8f, "vibrance 0 = off");
        Check(Near((double)HaApi.ToPatch(new Dictionary<string, object> { { "vibrance", 150L } })["vibrance"], 1.5, 1e-9), "HA vibrance percent");
        Console.WriteLine("PASS: hyper colour");
    }
}
