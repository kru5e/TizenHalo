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
        for (int z = 0; z < 12; z++) Check(white.R[z] > 0.995f && white.G[z] > 0.995f && white.B[z] > 0.995f, "white zone " + z);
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
        // saturated chroma: Y=63, U=102, V=240-ish red; a U/V swap or wrong chroma index fails
        for (int i = 0; i < y.Length; i++) y[i] = 63;
        for (int i = 0; i + 1 < c.Length; i += 2) { c[i] = 102; c[i + 1] = 240; }
        var red = layout.ExtractLinear(y, c, w, h);
        for (int z = 0; z < 12; z++) Check(red.R[z] > 0.5f && red.G[z] < 0.05f && red.B[z] < 0.05f, "red zone " + z);
        // active area: black bars x<8 and x>=56, white picture between; side bands slide inside
        for (int i = 0; i < c.Length; i++) c[i] = 128;
        for (int row = 0; row < h; row++) for (int x = 0; x < w; x++) y[row * w + x] = (byte)(x < 8 || x >= 56 ? 16 : 235);
        var act = layout.ExtractLinear(y, c, w, h, 0, 0, 1, 0, -1, 8, 56);
        for (int z = 0; z < 12; z++) Check(act.G[z] > 0.9f, "active-area zone " + z + " G=" + act.G[z]);
        Console.WriteLine("PASS: extract linear");
    }
}
