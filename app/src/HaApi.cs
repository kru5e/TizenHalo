using System;
using System.Collections.Generic;
using System.Globalization;

namespace TizenAmbilight
{
    /// <summary>Stable, small contract for Home Assistant. Kept apart from /api/status so diagnostic
    /// changes never break the HA configuration.</summary>
    public static class HaApi
    {
        static object Get(Dictionary<string, object> d, string k, object dflt)
        { object v; return d != null && d.TryGetValue(k, out v) && v != null ? v : dflt; }

        public static Dictionary<string, object> Status(Dictionary<string, object> live, Dictionary<string, object> settings)
        {
            double gain = Convert.ToDouble(Get(settings, "gain", 1.0), CultureInfo.InvariantCulture);
            return new Dictionary<string, object> {
                {"state", Convert.ToString(Get(live, "idle_state", "waiting"), CultureInfo.InvariantCulture)},
                {"reason", Convert.ToString(Get(live, "idle_reason", ""), CultureInfo.InvariantCulture)},
                {"source", Convert.ToString(Get(live, "source", "none"), CultureInfo.InvariantCulture)},
                {"pipeline", Convert.ToString(Get(settings, "pipeline", "hyperhdr"), CultureInfo.InvariantCulture)},
                {"mode", Convert.ToString(Get(settings, "mode", "auto"), CultureInfo.InvariantCulture)},
                {"active_mode", Convert.ToString(Get(live, "active_mode", ""), CultureInfo.InvariantCulture)},
                {"capture_fps", Math.Round(Convert.ToDouble(Get(live, "fps", 0.0), CultureInfo.InvariantCulture), 1)},
                {"output_enabled", Convert.ToBoolean(Get(settings, "outputEnabled", true), CultureInfo.InvariantCulture)},
                {"brightness", (int)Math.Round(gain * 100)},
                {"ppi_on_not_ready", Convert.ToString(Get(settings, "ppiOnNotReady", "airplay"), CultureInfo.InvariantCulture)},
                {"airplay_active", Convert.ToBoolean(Get(live, "airplay_active", false), CultureInfo.InvariantCulture)},
                {"airplay_hint", Convert.ToBoolean(Get(live, "airplay_hint", false), CultureInfo.InvariantCulture)},
                {"white_limit", Pct(settings, "whiteLimit", 0.7)},
                {"white_limit_airplay", Pct(settings, "whiteLimitAirplay", 0.45)},
                {"saturation", Pct(settings, "calSat", 1.0)},
                {"ambient_min", Pct(settings, "ambientMin", 0.5)},
                {"vibrance", Pct(settings, "vibrance", 1.0)},
                {"ambient_factor", Math.Round(Convert.ToDouble(Get(live, "ambient_factor", 1.0), CultureInfo.InvariantCulture) * 100)},
                {"room_lux", Convert.ToDouble(Get(live, "room_lux_smoothed", -1.0), CultureInfo.InvariantCulture)},
                // true / false, or null while unknown (no controller, standby, output off, first seconds)
                {"wled_reachable", TriState(live, "wled_reachable")},
                {"wled_live", Convert.ToBoolean(Get(live, "wled_live", false), CultureInfo.InvariantCulture)}
            };
        }

        static object TriState(Dictionary<string, object> d, string k)
        { object v; return d != null && d.TryGetValue(k, out v) && v is bool ? v : null; }

        static int Pct(Dictionary<string, object> settings, string key, double dflt)
        { return (int)Math.Round(Convert.ToDouble(Get(settings, key, dflt), CultureInfo.InvariantCulture) * 100); }

        static double Percent(object v, string field, double lo, double hi)
        {
            if (!(v is double || v is long || v is int)) throw new ArgumentException(field + ": number required");
            double p = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            if (double.IsNaN(p) || p < lo || p > hi) throw new ArgumentException(field + ": " + lo + " to " + hi);
            return p / 100.0;
        }

        /// <summary>Removes the live (not persisted) airplay_hint field from an /api/ha body.
        /// Returns its value, or null when absent.</summary>
        public static bool? TakeAirPlayHint(Dictionary<string, object> body)
        {
            object v;
            if (body == null || !body.TryGetValue("airplay_hint", out v)) return null;
            if (!(v is bool)) throw new ArgumentException("airplay_hint: true or false");
            body.Remove("airplay_hint");
            return (bool)v;
        }

        public static Dictionary<string, object> ToPatch(Dictionary<string, object> body)
        {
            if (body == null || body.Count == 0) throw new ArgumentException("Send output_enabled and/or brightness");
            var patch = new Dictionary<string, object>();
            foreach (var kv in body)
            {
                if (kv.Key == "output_enabled")
                {
                    if (!(kv.Value is bool)) throw new ArgumentException("output_enabled: true or false");
                    patch["outputEnabled"] = kv.Value;
                }
                else if (kv.Key == "brightness")
                {
                    if (!(kv.Value is double || kv.Value is long || kv.Value is int)) throw new ArgumentException("brightness: number required");
                    double b = Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture);
                    if (double.IsNaN(b) || b < 10 || b > 200) throw new ArgumentException("brightness: 10 to 200");
                    patch["gain"] = b / 100.0;
                }
                else if (kv.Key == "mode")
                {
                    string v = kv.Value as string;
                    if (v != "auto" && v != "film" && v != "standard" && v != "game") throw new ArgumentException("mode: auto, film, standard or game");
                    patch["mode"] = v;
                }
                else if (kv.Key == "ppi_on_not_ready")
                {
                    string v = NotReadyFallback.Parse(kv.Value);
                    if (v == null) throw new ArgumentException("ppi_on_not_ready: off, airplay, on (or true/false)");
                    patch["ppiOnNotReady"] = v;
                }
                else if (kv.Key == "white_limit") patch["whiteLimit"] = Percent(kv.Value, "white_limit", 20, 100);
                else if (kv.Key == "white_limit_airplay") patch["whiteLimitAirplay"] = Percent(kv.Value, "white_limit_airplay", 20, 100);
                else if (kv.Key == "vibrance") patch["vibrance"] = Percent(kv.Value, "vibrance", 0, 300);
                else if (kv.Key == "ambient_min") patch["ambientMin"] = Percent(kv.Value, "ambient_min", 10, 100);
                else if (kv.Key == "saturation") patch["calSat"] = Percent(kv.Value, "saturation", 0, 300);
                else if (kv.Key == "pipeline")
                {
                    string v = kv.Value as string;
                    if (v != "hyperhdr" && v != "classic") throw new ArgumentException("pipeline: hyperhdr or classic");
                    patch["pipeline"] = v;
                }
                else throw new ArgumentException("Unknown field: " + kv.Key);
            }
            return patch;
        }
    }
}
