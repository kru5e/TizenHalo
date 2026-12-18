using System;
using System.Collections.Generic;
using TizenAmbilight;

static class AirPlayFallbackTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }

    // Synthetic plists (python plistlib, FMT_BINARY) shaped like the receiver's /info answer.
    const string Active = "YnBsaXN0MDDfEBkBAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4fICEiIyQlJicoKSorLC0uLzAxMlhkZXZpY2VJRFhmZWF0dXJlc1NrMDBTazAxU2swMlNrMDNTazA0U2swNVNrMDZTazA3U2swOFNrMDlTazEwU2sxMVNrMTJTazEzU2sxNFNrMTVTazE2U2sxN1NrMThTazE5VW1vZGVsVG5hbWVbc3RhdHVzRmxhZ3NfEBEwMDowMDowMDowMDowMDowMBMAAAAcvpkaFBAAEAEQAhADEAQQBRAGEAcQCBAJEAoQCxAMEA0QDhAPEBAQERASEBNWVGVzdFRWVFRlc3QRCkQACAA9AEYATwBTAFcAWwBfAGMAZwBrAG8AcwB3AHsAfwCDAIcAiwCPAJMAlwCbAJ8ApQCqALYAygDTANUA1wDZANsA3QDfAOEA4wDlAOcA6QDrAO0A7wDxAPMA9QD3APkA+wECAQcAAAAAAAACAQAAAAAAAAAzAAAAAAAAAAAAAAAAAAABCg==";
    const string Idle = "YnBsaXN0MDDVAQIDBAUGBwgJClhkZXZpY2VJRFhmZWF0dXJlc1Vtb2RlbFRuYW1lW3N0YXR1c0ZsYWdzXxARMDA6MDA6MDA6MDA6MDA6MDATAAAAHL6ZGhRWVGVzdFRWVFRlc3QRAkQIExwlKzA8UFlgZQAAAAAAAAEBAAAAAAAAAAsAAAAAAAAAAAAAAAAAAABo";
    const string NoKey = "YnBsaXN0MDDRAQJVb3RoZXIQAQgLEQAAAAAAAAEBAAAAAAAAAAMAAAAAAAAAAAAAAAAAAAAT";

    public static void Run()
    {
        // ---- bplist reader
        Check(AirPlayProbe.StatusFlags(Convert.FromBase64String(Active)) == 2628, "active flags 0xA44 (extended dict count)");
        Check(AirPlayProbe.StatusFlags(Convert.FromBase64String(Idle)) == 580, "idle flags 0x244");
        Check(AirPlayProbe.StatusFlags(Convert.FromBase64String(NoKey)) == null, "missing key -> null");
        Check(AirPlayProbe.StatusFlags(null) == null && AirPlayProbe.StatusFlags(new byte[10]) == null, "short input -> null");
        byte[] junk = Convert.FromBase64String(Active); junk[0] = (byte)'x';
        Check(AirPlayProbe.StatusFlags(junk) == null, "bad magic -> null");
        byte[] cut = Convert.FromBase64String(Active); Array.Resize(ref cut, cut.Length - 40);
        Check(AirPlayProbe.StatusFlags(cut) == null, "truncated -> null, no throw");
        var rnd = new Random(7);
        for (int i = 0; i < 2000; i++)
        {
            byte[] f = Convert.FromBase64String(Active);
            f[8 + rnd.Next(f.Length - 8)] = (byte)rnd.Next(256);
            AirPlayProbe.StatusFlags(f);   // must never throw
        }
        Check(AirPlayProbe.IsSessionActive(2628) && !AirPlayProbe.IsSessionActive(580) && !AirPlayProbe.IsSessionActive(-1), "session bit 0x800");

        // ---- fallback decision
        Check(!NotReadyFallback.ShouldEnter("airplay", false, 60000), "airplay mode: no session -> never (menus, home screen)");
        Check(!NotReadyFallback.ShouldEnter("airplay", true, 2999), "airplay mode: needs 3 s of not-ready");
        Check(NotReadyFallback.ShouldEnter("airplay", true, 3000), "airplay mode: session + 3 s -> enter");
        Check(!NotReadyFallback.ShouldEnter("off", true, 60000), "off -> never");
        Check(NotReadyFallback.ShouldEnter("on", false, 3000), "on -> also without AirPlay");
        Check(!NotReadyFallback.Allowed("airplay", false) && NotReadyFallback.Allowed("airplay", true), "leave when the session ends");
        Check(NotReadyFallback.Parse(true) == "on" && NotReadyFallback.Parse(false) == "off" &&
              NotReadyFallback.Parse("airplay") == "airplay" && NotReadyFallback.Parse("maybe") == null && NotReadyFallback.Parse(1L) == null, "parse");

        // ---- settings + HA contract
        var d = LocalSettings.Defaults();
        Check((string)d["ppiOnNotReady"] == "airplay", "default airplay");
        var m = LocalSettings.MergeAndValidate(d, new Dictionary<string, object> { { "ppiOnNotReady", "off" } });
        Check((string)m["ppiOnNotReady"] == "off", "settings accept off");
        bool threw = false;
        try { LocalSettings.MergeAndValidate(d, new Dictionary<string, object> { { "ppiOnNotReady", "sometimes" } }); } catch (ArgumentException) { threw = true; }
        Check(threw, "settings reject unknown value");
        var p = HaApi.ToPatch(new Dictionary<string, object> { { "ppi_on_not_ready", true } });
        Check((string)p["ppiOnNotReady"] == "on", "HA true -> on");
        threw = false;
        try { HaApi.ToPatch(new Dictionary<string, object> { { "ppi_on_not_ready", "x" } }); } catch (ArgumentException) { threw = true; }
        Check(threw, "HA rejects unknown value");
        var st = HaApi.Status(new Dictionary<string, object> { { "airplay_active", true } }, d);
        Check((string)st["ppi_on_not_ready"] == "airplay" && (bool)st["airplay_active"], "HA status fields");
        // HA hint for streams the TV does not flag (Music Assistant AirPlay 2)
        var t0 = new DateTime(2026, 12, 18, 2, 0, 0, DateTimeKind.Utc);
        AirPlayProbe.Hint(true, t0);
        Check(AirPlayProbe.HintActive(t0.AddMinutes(2)), "hint holds within TTL");
        Check(!AirPlayProbe.HintActive(t0.AddMinutes(4)), "hint expires without refresh");
        AirPlayProbe.Hint(false, t0);
        Check(!AirPlayProbe.HintActive(t0), "hint false clears");
        var hb = new Dictionary<string, object> { { "airplay_hint", true } };
        Check(HaApi.TakeAirPlayHint(hb) == true && hb.Count == 0, "hint taken out of the body");
        Check(HaApi.TakeAirPlayHint(new Dictionary<string, object> { { "mode", "film" } }) == null, "no hint -> null");
        bool hthrew = false;
        try { HaApi.TakeAirPlayHint(new Dictionary<string, object> { { "airplay_hint", "yes" } }); } catch (ArgumentException) { hthrew = true; }
        Check(hthrew, "hint must be boolean");
        Console.WriteLine("PASS: AirPlay not-ready fallback (bplist reader, decision, settings, HA)");
    }
}
