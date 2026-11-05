using System;
using System.Collections.Generic;
using TizenAmbilight;

static class HaApiTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        var live = new Dictionary<string, object> { {"idle_state","sending"},{"idle_reason","picture"},{"source","video_plane"},{"fps",21.4} };
        var settings = new Dictionary<string, object> { {"outputEnabled",true},{"gain",0.8} };
        var s = HaApi.Status(live, settings);
        Check((string)s["state"] == "sending" && (string)s["source"] == "video_plane", "state and source");
        Check(Convert.ToInt32(s["brightness"]) == 80 && (bool)s["output_enabled"], "brightness from gain");
        Check(Math.Abs(Convert.ToDouble(s["capture_fps"]) - 21.4) < 1e-9, "fps");
        var empty = HaApi.Status(new Dictionary<string, object>(), settings);
        Check((string)empty["state"] == "waiting" && (string)empty["source"] == "none", "defaults before the loop reports");
        var p = HaApi.ToPatch(new Dictionary<string, object> { {"output_enabled",false},{"brightness",150d} });
        Check((bool)p["outputEnabled"] == false && Math.Abs((double)p["gain"] - 1.5) < 1e-9, "patch mapping");
        bool threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"brightness",5d} }); } catch (ArgumentException) { threw = true; }
        Check(threw, "brightness below 10 rejected");
        foreach (object bad in new object[] { new Dictionary<string, object>(), "50", true, null, 200.01 })
        {
            threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"brightness",bad} }); } catch (ArgumentException) { threw = true; }
            Check(threw, "brightness rejected: " + (bad == null ? "null" : bad.GetType().Name));
        }
        Check((double)HaApi.ToPatch(new Dictionary<string, object> { {"brightness",10d} })["gain"] == 0.1, "brightness 10 accepted");
        Check((double)HaApi.ToPatch(new Dictionary<string, object> { {"brightness",200d} })["gain"] == 2.0, "brightness 200 accepted");
        threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"output_enabled","yes"} }); } catch (ArgumentException) { threw = true; }
        Check(threw, "output_enabled string rejected");
        threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"colour","red"} }); } catch (ArgumentException) { threw = true; }
        Check(threw, "unknown keys rejected");
        var live2 = new Dictionary<string, object> { {"idle_state","sending"},{"active_mode","film"} };
        var set2 = new Dictionary<string, object> { {"outputEnabled",true},{"gain",1.0},{"pipeline","hyperhdr"},{"mode","auto"} };
        var s2 = HaApi.Status(live2, set2);
        Check((string)s2["pipeline"] == "hyperhdr" && (string)s2["mode"] == "auto" && (string)s2["active_mode"] == "film", "mode fields");
        var p2 = HaApi.ToPatch(new Dictionary<string, object> { {"mode","game"},{"pipeline","classic"} });
        Check((string)p2["mode"] == "game" && (string)p2["pipeline"] == "classic", "mode/pipeline patch");
        threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"mode","cinema"} }); } catch (ArgumentException) { threw = true; }
        Check(threw, "unknown mode rejected");
        threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"pipeline",1d} }); } catch (ArgumentException) { threw = true; }
        Check(threw, "non-string pipeline rejected");
        Console.WriteLine("PASS: ha api");
    }
}
