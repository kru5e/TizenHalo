using System;
using TizenAmbilight;

static class ShadowChromaFadeTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }

    public static void Run()
    {
        double lo = VideoPlaneCapture.ChromaFadeLo, hi = VideoPlaneCapture.ChromaFadeHi;
        try
        {
            // weight curve: 0 at or below 18, 1 at or above 40, smoothstep between
            Check(VideoPlaneCapture.ShadowChromaWeight(16) == 0.0, "weight 0 at luma 16");
            Check(VideoPlaneCapture.ShadowChromaWeight(18) == 0.0, "weight 0 at luma 18");
            Check(VideoPlaneCapture.ShadowChromaWeight(40) == 1.0, "weight 1 at luma 40");
            Check(VideoPlaneCapture.ShadowChromaWeight(200) == 1.0, "weight 1 at luma 200");
            Check(Math.Abs(VideoPlaneCapture.ShadowChromaWeight(29) - 0.5) < 1e-12, "weight 0.5 at luma 29");
            double prev = -1.0;
            for (int yv = 0; yv < 256; yv++)
            {
                double wv = VideoPlaneCapture.ShadowChromaWeight(yv);
                Check(wv >= prev && wv >= 0.0 && wv <= 1.0, "weight monotonic in [0,1] at " + yv);
                prev = wv;
            }
            VideoPlaneCapture.ChromaFadeHi = VideoPlaneCapture.ChromaFadeLo;
            Check(VideoPlaneCapture.ShadowChromaWeight(16) == 1.0, "Hi<=Lo disables the fade");
            VideoPlaneCapture.ChromaFadeLo = lo; VideoPlaneCapture.ChromaFadeHi = hi;

            // classic / HDR path (YuvToRgb): true black with the measured V bias decodes neutral
            byte r, g, b, r2, g2, b2;
            VideoPlaneCapture.YuvToRgb(16, 128, 125, 1.0, 1, 1, 1, false, false, out r, out g, out b);
            Check(r == g && g == b, "YuvToRgb: biased black is neutral " + r + "," + g + "," + b);
            VideoPlaneCapture.YuvToRgb(90, 100, 170, 1.0, 1, 1, 1, false, false, out r, out g, out b);
            VideoPlaneCapture.ChromaFadeHi = 0;   // disabled
            VideoPlaneCapture.YuvToRgb(90, 100, 170, 1.0, 1, 1, 1, false, false, out r2, out g2, out b2);
            Check(r == r2 && g == g2 && b == b2, "YuvToRgb: bright colour untouched by the fade");
            VideoPlaneCapture.ChromaFadeLo = lo; VideoPlaneCapture.ChromaFadeHi = hi;

            // hyperhdr SDR path (ExtractLinear): Y=17 with the measured bias U=127, V=125
            int w = 64, h = 36;
            var layout = new ZoneLayout(w, h, 12, 0.25, false);
            var y = new byte[w * h]; var c = new byte[w * h / 2];
            for (int i = 0; i < y.Length; i++) y[i] = 17;
            for (int i = 0; i + 1 < c.Length; i += 2) { c[i] = 127; c[i + 1] = 125; }
            var dark = layout.ExtractLinear(y, c, w, h);
            for (int z = 0; z < 12; z++)
                Check(Math.Abs(dark.R[z] - dark.G[z]) < 1e-4 && Math.Abs(dark.G[z] - dark.B[z]) < 1e-4,
                      "ExtractLinear: biased shadow zone " + z + " neutral " + dark.R[z] + "," + dark.G[z] + "," + dark.B[z]);

            // inside the fade band (Y=22, weight 89/1024) the small negative bias must round to 0,
            // not floor to -1 (a floored V=-1 alone adds ~0.5 code of green)
            for (int i = 0; i < y.Length; i++) y[i] = 22;
            var band = layout.ExtractLinear(y, c, w, h);
            for (int z = 0; z < 12; z++)
                Check(Math.Abs(band.R[z] - band.G[z]) < 1e-4 && Math.Abs(band.G[z] - band.B[z]) < 1e-4,
                      "ExtractLinear: fade-band zone " + z + " neutral " + band.R[z] + "," + band.G[z] + "," + band.B[z]);

            // bright saturated red is unchanged: same thresholds as before, and bit-identical to fade off
            for (int i = 0; i < y.Length; i++) y[i] = 63;
            for (int i = 0; i + 1 < c.Length; i += 2) { c[i] = 102; c[i + 1] = 240; }
            var red = layout.ExtractLinear(y, c, w, h);
            float[] rr = (float[])red.R.Clone(), rg = (float[])red.G.Clone(), rb = (float[])red.B.Clone();
            for (int z = 0; z < 12; z++) Check(rr[z] > 0.5f && rg[z] < 0.05f && rb[z] < 0.05f, "ExtractLinear: red zone " + z);
            VideoPlaneCapture.ChromaFadeHi = 0;   // disabled: the table must refresh
            var redOff = layout.ExtractLinear(y, c, w, h);
            for (int z = 0; z < 12; z++)
                Check(redOff.R[z] == rr[z] && redOff.G[z] == rg[z] && redOff.B[z] == rb[z], "ExtractLinear: bright colour untouched by the fade, zone " + z);
            // control: with the fade off, the biased shadow is NOT neutral (proves the test can fail)
            for (int i = 0; i < y.Length; i++) y[i] = 17;
            for (int i = 0; i + 1 < c.Length; i += 2) { c[i] = 127; c[i + 1] = 125; }
            var darkOff = layout.ExtractLinear(y, c, w, h);
            Check(darkOff.G[0] > darkOff.R[0] + 1e-4, "control: fade off leaves the green cast");
        }
        finally { VideoPlaneCapture.ChromaFadeLo = lo; VideoPlaneCapture.ChromaFadeHi = hi; }
        Console.WriteLine("PASS: shadow chroma fade (weight curve, YuvToRgb, ExtractLinear)");
    }
}
