using System;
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
        Console.WriteLine("PASS: hyper colour");
    }
}
