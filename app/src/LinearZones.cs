namespace TizenAmbilight
{
    /// <summary>Linear-light RGB per zone, 0..1.</summary>
    public sealed class LinearZones
    {
        public readonly int Count;
        public readonly float[] R, G, B;
        public LinearZones(int count) { Count = count; R = new float[count]; G = new float[count]; B = new float[count]; }

        /// <summary>Linearise 8-bit sRGB zone colours (ppi measurements, or HDR zones already tone-mapped to SDR).</summary>
        public void FromBytes(ZoneColors c)
        {
            for (int i = 0; i < Count && i < c.Count; i++)
            {
                R[i] = HyperColor.SrgbToLinear16[c.R[i]] / 65535f;
                G[i] = HyperColor.SrgbToLinear16[c.G[i]] / 65535f;
                B[i] = HyperColor.SrgbToLinear16[c.B[i]] / 65535f;
            }
        }
    }
}
