using System;

namespace TizenAmbilight
{
    /// <summary>HyperHDR HybridRgbInterpolator (spring per channel) plus the LedDevice anti-flickering
    /// output hysteresis (MIT, awawa-dev/HyperHDR b1451f2). Values are encoded 0..1 floats.</summary>
    public sealed class SpringState
    {
        float[] _tr, _tg, _tb, _cr, _cg, _cb, _vr, _vg, _vb, _sr, _sg, _sb;
        bool _init;
        public int Count { get; private set; }
        public SpringState(int count) { Resize(count); }

        void Resize(int n)
        {
            Count = n;
            _tr = new float[n]; _tg = new float[n]; _tb = new float[n];
            _cr = new float[n]; _cg = new float[n]; _cb = new float[n];
            _vr = new float[n]; _vg = new float[n]; _vb = new float[n];
            _sr = new float[n]; _sg = new float[n]; _sb = new float[n];
            _init = false;
        }

        public void Reset() { _init = false; }

        public void SetTarget(float[] r, float[] g, float[] b)
        {
            if (r.Length != Count) Resize(r.Length);
            Array.Copy(r, _tr, Count); Array.Copy(g, _tg, Count); Array.Copy(b, _tb, Count);
            if (!_init)
            {
                for (int i = 0; i < Count; i++)
                {
                    _cr[i] = _sr[i] = Clamp01(r[i]); _cg[i] = _sg[i] = Clamp01(g[i]); _cb[i] = _sb[i] = Clamp01(b[i]);
                }
                Array.Clear(_vr, 0, Count); Array.Clear(_vg, 0, Count); Array.Clear(_vb, 0, Count);
                _init = true;
            }
        }

        static float Clamp01(float v) { return float.IsNaN(v) ? 0f : (v < 0f ? 0f : (v > 1f ? 1f : v)); }

        static bool StepOne(ref float cur, ref float vel, float target, double k, double d, double dt, float lo)
        {
            double acc = k * (target - cur) - d * vel;
            vel = (float)(vel + acc * dt);
            cur = (float)(cur + vel * dt);
            if (cur < lo || cur > 1f) { vel = 0f; cur = cur < lo ? lo : 1f; }
            return Math.Abs(target - cur) >= 0.000137f || Math.Abs(vel) >= 0.0005f;
        }

        /// <summary>One clock tick. Returns true while any LED is still moving.</summary>
        public bool Step(double dtMs, double k, double d, float backlight)
        {
            if (!_init) return false;
            if (dtMs < 0.001) dtMs = 0.001; else if (dtMs > 100) dtMs = 100;
            int n = (int)Math.Ceiling(dtMs / 10.0); if (n < 1) n = 1;
            double dt = dtMs / n / 1000.0; bool moving = false;   // equal sub-steps of <= 10 ms keep semi-implicit Euler stable
            for (int s = 0; s < n; s++)
            {
                moving = false;
                for (int i = 0; i < Count; i++)
                {
                    bool m = StepOne(ref _cr[i], ref _vr[i], Math.Min(1f, Math.Max(_tr[i], backlight)), k, d, dt, backlight);
                    m |= StepOne(ref _cg[i], ref _vg[i], Math.Min(1f, Math.Max(_tg[i], backlight)), k, d, dt, backlight);
                    m |= StepOne(ref _cb[i], ref _vb[i], Math.Min(1f, Math.Max(_tb[i], backlight)), k, d, dt, backlight);
                    if (!m) { _cr[i] = Math.Min(1f, Math.Max(_tr[i], backlight)); _cg[i] = Math.Min(1f, Math.Max(_tg[i], backlight)); _cb[i] = Math.Min(1f, Math.Max(_tb[i], backlight)); _vr[i] = _vg[i] = _vb[i] = 0f; }
                    moving |= m;
                }
            }
            return moving;
        }

        /// <summary>Anti-flicker per LED: the sent value changes only when some channel moved by more
        /// than 0.49 of an 8-bit step.</summary>
        public void Render(byte[] r8, byte[] g8, byte[] b8)
        {
            for (int i = 0; i < Count; i++)
            {
                float dmax = Math.Max(Math.Abs(_cr[i] - _sr[i]), Math.Max(Math.Abs(_cg[i] - _sg[i]), Math.Abs(_cb[i] - _sb[i])));
                if (dmax * 255f > 0.49f) { _sr[i] = _cr[i]; _sg[i] = _cg[i]; _sb[i] = _cb[i]; }
                r8[i] = (byte)(_sr[i] * 255f + 0.5f); g8[i] = (byte)(_sg[i] * 255f + 0.5f); b8[i] = (byte)(_sb[i] * 255f + 0.5f);
            }
        }
    }
}
