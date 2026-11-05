using System;
using TizenAmbilight;

static class ExtractLinearTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        int w = 64, h = 36;
        var layout = new ZoneLayout(w, h, 12, 0.25, false);
        var y = new byte[w * h]; var c = new byte[w * h / 2];
        for (int i = 0; i < c.Length; i++) c[i] = 128;           // neutral chroma
        for (int i = 0; i < y.Length; i++) y[i] = 235;           // limited-range white
        var white = layout.ExtractLinear(y, c, w, h);
        Check(white.Count == 12, "one value per zone");
        for (int z = 0; z < 12; z++) Check(white.R[z] > 0.98f && white.G[z] > 0.98f && white.B[z] > 0.98f, "white zone " + z);
        // left half black, right half white: zones that straddle the middle average in LINEAR light
        for (int row = 0; row < h; row++) for (int x = 0; x < w; x++) y[row * w + x] = (byte)(x < 40 ? 16 : 235);   // zone 32..48 is half black, half white
        var mixed = layout.ExtractLinear(y, c, w, h);
        bool sawHalf = false;
        for (int z = 0; z < 12; z++)
        {
            float enc = HyperColor.LinearToSrgb(mixed.G[z]);
            if (mixed.G[z] > 0.3f && mixed.G[z] < 0.7f) { sawHalf = true; Check(enc > 0.6f, "linear mean encodes brighter than code mean: " + enc); }
        }
        Check(sawHalf, "a straddling zone exists");
        var zc = new ZoneColors(2); zc.R[0] = 255; zc.G[1] = 128;
        var lz = new LinearZones(2); lz.FromBytes(zc);
        Check(Math.Abs(lz.R[0] - 1f) < 1e-6 && Math.Abs(lz.G[1] - 0.2158605f) < 1e-3, "FromBytes linearises");
        Console.WriteLine("PASS: extract linear");
    }
}
