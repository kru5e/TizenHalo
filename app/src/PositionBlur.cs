using System;
using System.Collections.Generic;

namespace TizenAmbilight
{
    /// <summary>Blur across LEDs by their position on the screen edge, not by index, so custom layouts
    /// (index = physical LED, jumps at a TV stand) blend correctly. Positions run clockwise from the
    /// top-left corner over a 16:9 perimeter, normalised to 0..1.</summary>
    public sealed class PositionBlur
    {
        const double W = 16.0, H = 9.0, P = 2 * W + 2 * H;
        readonly int[][] _idx; readonly float[][] _w;
        float[] _tr, _tg, _tb;
        public double Sigma { get; private set; }
        public int Count { get { return _idx.Length; } }

        public static double[] Positions(double[,] rects)
        {
            int n = rects.GetLength(0); var s = new double[n];
            for (int i = 0; i < n; i++)
            {
                double cx = (rects[i, 0] + rects[i, 1]) / 2, cy = (rects[i, 2] + rects[i, 3]) / 2;
                double dTop = cy, dBottom = 1 - cy, dLeft = cx, dRight = 1 - cx;
                double m = Math.Min(Math.Min(dTop, dBottom), Math.Min(dLeft, dRight));
                double p;
                if (m == dTop) p = cx * W;
                else if (m == dRight) p = W + cy * H;
                else if (m == dBottom) p = W + H + (1 - cx) * W;
                else p = 2 * W + H + (1 - cy) * H;
                s[i] = (p / P) % 1.0;
            }
            return s;
        }

        public static double[,] RectsFromZones(Zone[] zones, int width, int height)
        {
            var r = new double[zones.Length, 4];
            for (int i = 0; i < zones.Length; i++)
            {
                r[i, 0] = (double)zones[i].X0 / width; r[i, 1] = (double)zones[i].X1 / width;
                r[i, 2] = (double)zones[i].Y0 / height; r[i, 3] = (double)zones[i].Y1 / height;
            }
            return r;
        }

        public PositionBlur(double[,] rects, double sigma)
        {
            Sigma = sigma;
            var s = Positions(rects); int n = s.Length;
            _idx = new int[n][]; _w = new float[n][];
            for (int i = 0; i < n; i++)
            {
                var li = new List<int>(); var lw = new List<float>(); double sum = 0;
                for (int j = 0; j < n; j++)
                {
                    double d = Math.Abs(s[i] - s[j]); if (d > 0.5) d = 1 - d;
                    double wgt;
                    if (sigma <= 0) wgt = (i == j) ? 1 : 0;
                    else { if (d > 3 * sigma) continue; wgt = Math.Exp(-d * d / (2 * sigma * sigma)); }
                    if (wgt <= 0) continue;
                    li.Add(j); lw.Add((float)wgt); sum += wgt;
                }
                for (int k = 0; k < lw.Count; k++) lw[k] = (float)(lw[k] / sum);
                _idx[i] = li.ToArray(); _w[i] = lw.ToArray();
            }
        }

        public void Apply(float[] r, float[] g, float[] b)
        {
            int n = _idx.Length;
            if (_tr == null || _tr.Length != n) { _tr = new float[n]; _tg = new float[n]; _tb = new float[n]; }
            for (int i = 0; i < n; i++)
            {
                float ar = 0, ag = 0, ab = 0; int[] ix = _idx[i]; float[] wx = _w[i];
                for (int k = 0; k < ix.Length; k++) { int j = ix[k]; float wv = wx[k]; ar += r[j] * wv; ag += g[j] * wv; ab += b[j] * wv; }
                _tr[i] = ar; _tg[i] = ag; _tb[i] = ab;
            }
            Array.Copy(_tr, r, n); Array.Copy(_tg, g, n); Array.Copy(_tb, b, n);
        }
    }
}
