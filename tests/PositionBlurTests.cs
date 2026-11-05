using System;
using TizenAmbilight;

static class PositionBlurTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        // 4 rects: top-left area, top-right area, bottom-left of stand gap, bottom-right of stand gap
        var rects = new double[,] {
            {0.00,0.10,0.00,0.08}, {0.90,1.00,0.00,0.08}, {0.35,0.44,0.92,1.00}, {0.51,0.60,0.92,1.00} };
        var pos = PositionBlur.Positions(rects);
        Check(pos[0] < 0.05 || pos[0] > 0.95, "top-left near 0/1");
        Check(pos[1] > 0.2 && pos[1] < 0.35, "top-right on top edge end");
        Check(pos[2] > pos[3], "bottom runs right-to-left (clockwise)");
        // identity at sigma 0
        var id = new PositionBlur(rects, 0.0);
        float[] r = { 1, 0, 0, 0 }, g = { 0, 0, 0, 0 }, b = { 0, 0, 0, 0 };
        id.Apply(r, g, b);
        Check(r[0] == 1 && r[1] == 0, "sigma 0 is identity");
        // stand gap: the two bottom LEDs are neighbours by POSITION although far apart in index order elsewhere
        var blur = new PositionBlur(rects, 0.05);
        float[] r2 = { 0, 0, 1, 0 }, g2 = new float[4], b2 = new float[4];
        blur.Apply(r2, g2, b2);
        Check(r2[3] > 0.1f, "bottom neighbour across the stand gap gets light");
        Check(r2[0] < 0.01f && r2[1] < 0.01f, "far LEDs untouched");
        float sum = 0; float[] one = { 1, 1, 1, 1 }, z1 = new float[4], z2 = new float[4];
        blur.Apply(one, z1, z2); foreach (float v in one) sum += v;
        Check(Math.Abs(sum - 4f) < 1e-4, "weights normalised (flat field stays flat)");
        // identical rects share a position
        var dup = PositionBlur.Positions(new double[,] { {0.3,0.4,0.9,1.0}, {0.3,0.4,0.9,1.0} });
        Check(dup[0] == dup[1], "identical rectangles, identical position");
        // wrap: positions 0.01 and 0.99 are 0.02 apart
        var wrap = new PositionBlur(new double[,] { {0.005,0.03,0.0,0.02}, {0.0,0.02,0.03,0.06} }, 0.02);   // top edge near the corner vs left edge near the corner
        float[] wr = { 1, 0 }, wg = new float[2], wb = new float[2];
        wrap.Apply(wr, wg, wb);
        Check(wr[1] > 0.1f, "blur wraps round the top-left corner");
        Console.WriteLine("PASS: position blur");
    }
}
