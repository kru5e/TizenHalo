using System;
using System.Collections.Generic;
using TizenAmbilight;

static class SettingsKeysTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    static bool Rejects(Dictionary<string, object> patch)
    {
        try { LocalSettings.MergeAndValidate(LocalSettings.Defaults(), patch); return false; }
        catch (ArgumentException) { return true; }
    }
    public static void Run()
    {
        var d = LocalSettings.Defaults();
        Check((string)d["idleBehavior"] == "release", "idleBehavior defaults to release");
        Check(Convert.ToInt32(d["releaseAfterMs"]) == 5000, "releaseAfterMs defaults to 5000");
        var ok = LocalSettings.MergeAndValidate(d, new Dictionary<string, object> {
            {"idleBehavior","black"},{"releaseAfterMs",8000d}});
        Check((string)ok["idleBehavior"] == "black" && Convert.ToInt32(ok["releaseAfterMs"]) == 8000, "valid values are kept");
        Check(Rejects(new Dictionary<string, object> {{"idleBehavior","off"}}), "unknown idleBehavior rejected");
        Check(Rejects(new Dictionary<string, object> {{"releaseAfterMs",500d}}), "releaseAfterMs below 1000 rejected");
        Check((string)d["pipeline"] == "hyperhdr" && (string)d["mode"] == "auto", "pipeline/mode defaults");
        Check(Math.Abs(Convert.ToDouble(d["hyperGamma"]) - 1.5) < 1e-9 && Math.Abs(Convert.ToDouble(d["backlight"]) - 0.0039) < 1e-9, "gamma/backlight defaults");
        var ok2 = LocalSettings.MergeAndValidate(d, new Dictionary<string, object> {
            {"pipeline","classic"},{"mode","game"},{"hyperGamma",2.0},{"backlight",0.0}});
        Check((string)ok2["pipeline"] == "classic" && (string)ok2["mode"] == "game", "valid pipeline/mode kept");
        Check(Rejects(new Dictionary<string, object> {{"pipeline","fancy"}}), "unknown pipeline rejected");
        Check(Rejects(new Dictionary<string, object> {{"mode","cinema"}}), "unknown mode rejected");
        Check(Rejects(new Dictionary<string, object> {{"hyperGamma",3.5}}), "hyperGamma above 3 rejected");
        Check(Rejects(new Dictionary<string, object> {{"backlight",0.2}}), "backlight above 0.1 rejected");
        Check(!d.ContainsKey("settlingMs") && !d.ContainsKey("antiFlickerStep"), "removed keys gone from defaults");
        var saved = new Dictionary<string, object> { {"settlingMs",150d},{"antiFlickerStep",3d},{"gain",1.5},{"settlingFastMs",0d},{"antiFlickerTimeoutMs",250d} };
        LocalSettings.StripRemoved(saved);
        var merged = LocalSettings.MergeAndValidate(d, saved);
        Check(Math.Abs(Convert.ToDouble(merged["gain"]) - 1.5) < 1e-9, "other saved values survive removed keys");
        Console.WriteLine("PASS: new settings keys");
    }
}
