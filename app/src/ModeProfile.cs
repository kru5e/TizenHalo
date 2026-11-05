namespace TizenAmbilight
{
    /// <summary>Smoothing parameters per mode. Start values; tuned on the TV and kept only here.</summary>
    public sealed class ModeProfile
    {
        public readonly string Name; public readonly double Stiffness, Damping, Sigma; public readonly int Hz;
        ModeProfile(string n, double k, double d, double s, int hz) { Name = n; Stiffness = k; Damping = d; Sigma = s; Hz = hz; }
        static readonly ModeProfile Film = new ModeProfile("film", 60, 16, 0.030, 50);
        static readonly ModeProfile Standard = new ModeProfile("standard", 150, 26, 0.015, 50);
        static readonly ModeProfile Game = new ModeProfile("game", 400, 40, 0.005, 60);

        public static ModeProfile Resolve(string mode, string activeSource)
        {
            switch (mode)
            {
                case "film": return Film;
                case "standard": return Standard;
                case "game": return Game;
                case "auto": return activeSource == "ppi" ? Film : Standard;
                default: return Standard;
            }
        }
    }
}
