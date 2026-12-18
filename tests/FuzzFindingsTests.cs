using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using TizenAmbilight;

static class FuzzFindingsTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    static bool Throws<T>(Action a) where T : Exception { try { a(); return false; } catch (T) { return true; } }

    public static void Run()
    {
        // ---- F-01: one bad value / unknown key must not cost the owner every other setting
        string dir = Path.Combine(Path.GetTempPath(), "fz-load-" + Guid.NewGuid().ToString("N"));
        LocalSettings.Initialize(dir);
        LocalSettings.Save(new Dictionary<string, object> { { "wledIp", "192.168.1.50" }, { "ledCount", 120.0 }, { "ledsTop", 40.0 }, { "ledsRight", 20.0 }, { "ledsBottom", 40.0 }, { "ledsLeft", 20.0 }, { "manualSides", true } });
        string file = Path.Combine(dir, "tizenhalo-settings.json"); string good = File.ReadAllText(file);
        File.WriteAllText(file, good.Replace("\"gain\":1", "\"gain\":5").TrimEnd('}') + ",\"futureKey\":1}");
        LocalSettings.Initialize(dir);
        var s = LocalSettings.Snapshot();
        Check((string)s["wledIp"] == "192.168.1.50" && Convert.ToInt32(s["ledCount"]) == 120 && (bool)s["manualSides"], "valid keys survive a file with one bad value and one unknown key");
        Check(Convert.ToDouble(s["gain"]) == 1.0, "the out-of-range value falls back to its default");
        Check(LocalSettings.Error.Length > 0 && File.Exists(file + ".invalid"), "the problem is reported and the original file is kept as .invalid");
        LocalSettings.Save(new Dictionary<string, object> { { "gain", 1.1 } });
        Check(File.Exists(file + ".invalid") && File.ReadAllText(file + ".invalid").Contains("futureKey"), "a later Save does not destroy the quarantined original");
        File.WriteAllText(file, good.Substring(0, good.Length - 5));   // truncated
        LocalSettings.Initialize(dir); LocalSettings.Save(new Dictionary<string, object> { { "gain", 1.2 } });
        Check(File.ReadAllText(file + ".invalid").Length == good.Length - 5, "truncated file is preserved before the next Save overwrites it");

        // ---- F-02: shorthand IPv4 forms must not be silently turned into other addresses
        foreach (string bad in new[] { "1", "123", "127.1", "1.2.3", "0x7f.1", "0.0.0.1", "192.168.1", "1.2.3.4.5", "01.2.3.4x" })
            Check(Throws<ArgumentException>(() => LocalSettings.MergeAndValidate(LocalSettings.Defaults(), new Dictionary<string, object> { { "wledIp", bad } })), "wledIp rejected: " + bad);
        Check((string)LocalSettings.MergeAndValidate(LocalSettings.Defaults(), new Dictionary<string, object> { { "wledIp", " 192.168.1.50 " } })["wledIp"] == "192.168.1.50", "plain dotted quad still accepted");

        // ---- F-03: a clock stepped back must not keep the AirPlay hint alive
        var t = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        AirPlayProbe.Hint(true, t);
        Check(AirPlayProbe.HintActive(t.AddMilliseconds(AirPlayProbe.HintTtlMs - 1)), "active just before the TTL");
        Check(!AirPlayProbe.HintActive(t.AddMilliseconds(AirPlayProbe.HintTtlMs)), "expired exactly at the TTL");
        Check(!AirPlayProbe.HintActive(t.AddDays(-1)), "clock stepped back one day: hint is stale, not extended");
        Check(!AirPlayProbe.HintActive(t.AddSeconds(-AirPlayProbe.HintTtlMs / 1000.0 - 1)), "stepped back by more than the TTL: expired");
        Check(!AirPlayProbe.HintActive(t.AddSeconds(-5)), "any step back before the moment the hint was set expires it (fail-safe; HA refreshes it)");
        AirPlayProbe.Hint(false, t);

        // ---- F-04: a tiny PNG that claims 16384x16384 must fail before allocating a gigabyte
        var ihdr = new byte[13]; ihdr[2] = 0x40; ihdr[6] = 0x40; ihdr[8] = 8; ihdr[9] = 6;   // 16384 x 16384, RGBA8
        var ms = new MemoryStream(); ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
        Action<string, byte[]> chunk = (type, data) => { var c = new byte[12 + data.Length]; c[0] = (byte)(data.Length >> 24); c[1] = (byte)(data.Length >> 16); c[2] = (byte)(data.Length >> 8); c[3] = (byte)data.Length; System.Text.Encoding.ASCII.GetBytes(type).CopyTo(c, 4); data.CopyTo(c, 8); ms.Write(c, 0, c.Length); };
        chunk("IHDR", ihdr);
        var z = new MemoryStream(); using (var zs = new ZLibStream(z, CompressionLevel.Fastest, true)) zs.Write(new byte[10], 0, 10);
        chunk("IDAT", z.ToArray()); chunk("IEND", new byte[0]);
        long before = GC.GetTotalAllocatedBytes(true);
        Check(Throws<InvalidDataException>(() => PngDecoder.Decode(ms.ToArray())), "oversized header with tiny IDAT rejected");
        Check(GC.GetTotalAllocatedBytes(true) - before < 16 * 1024 * 1024, "no large buffer was allocated for it");

        // ---- F-05/06: serializer and validator edge cases
        Check(Json.ToJson(ulong.MaxValue) == "18446744073709551615", "ulong beyond long.MaxValue serialises");
        Check(Throws<ArgumentException>(() => LocalSettings.MergeAndValidate(LocalSettings.Defaults(), new Dictionary<string, object> { { "gain", new List<object>() } })), "a list for a numeric setting is an ArgumentException, not InvalidCastException");
        Check(TvLight.AmbientFactor(double.NaN, 5, 150, 0.5) == 1.0 && TvLight.AmbientFactor(10, 5, 150, double.NaN) == 1.0, "NaN never reaches the brightness factor");
        Console.WriteLine("PASS: fuzz findings (tolerant settings load + .invalid copy, strict wledIp, hint vs clock step, PNG header plausibility, ulong JSON, typed validator, NaN ambient)");
    }
}
