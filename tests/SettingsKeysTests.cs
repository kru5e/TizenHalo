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
        Check(Convert.ToInt32(d["settlingMs"]) == 0 && Convert.ToInt32(d["settlingFastMs"]) == 0, "settling off by default");
        Check(Convert.ToInt32(d["antiFlickerStep"]) == 0 && Convert.ToInt32(d["antiFlickerTimeoutMs"]) == 250, "anti-flicker defaults");
        var ok = LocalSettings.MergeAndValidate(d, new Dictionary<string, object> {
            {"idleBehavior","black"},{"releaseAfterMs",8000d},{"settlingMs",150d},{"settlingFastMs",50d},
            {"antiFlickerStep",3d},{"antiFlickerTimeoutMs",500d}});
        Check((string)ok["idleBehavior"] == "black" && Convert.ToInt32(ok["settlingMs"]) == 150, "valid values are kept");
        Check(Rejects(new Dictionary<string, object> {{"idleBehavior","off"}}), "unknown idleBehavior rejected");
        Check(Rejects(new Dictionary<string, object> {{"releaseAfterMs",500d}}), "releaseAfterMs below 1000 rejected");
        Check(Rejects(new Dictionary<string, object> {{"settlingMs",2500d}}), "settlingMs above 2000 rejected");
        Check(Rejects(new Dictionary<string, object> {{"antiFlickerStep",1.5}}), "antiFlickerStep must be an integer");
        Console.WriteLine("PASS: new settings keys");
    }
}
