using System;
using System.Collections.Generic;
using TizenAmbilight;

static class SupervisionTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }

    /// <summary>n starts spaced stepMs apart, the last one at lastMs.</summary>
    static List<long> Starts(int n, long lastMs, long stepMs)
    {
        var l = new List<long>();
        for (int i = n - 1; i >= 0; i--) l.Add(lastMs - i * stepMs);
        return l;
    }

    public static void Run()
    {
        const long now = 1_800_000_000_000L;
        const long min = 60_000L;

        // defaults are the upstream v10 numbers
        Check(StartStorm.MaxStarts == 5 && StartStorm.WindowMs == 600_000 && StartStorm.CooldownMs == 600_000, "defaults 5 starts / 10 min / 10 min");

        // <= 5 starts in the window: no cooldown
        Check(!StartStorm.InCooldown(new List<long>(), now), "no starts: no cooldown");
        Check(!StartStorm.InCooldown(Starts(1, now, min), now), "one start: no cooldown");
        Check(!StartStorm.InCooldown(Starts(5, now, min), now), "5 starts in 4 min: no cooldown");

        // 6 starts within 10 min: cooldown
        Check(StartStorm.InCooldown(Starts(6, now, min), now), "6 starts in 5 min: cooldown");
        Check(StartStorm.InCooldown(Starts(6, now, 1000), now), "6 starts in 5 s: cooldown");
        Check(StartStorm.InCooldown(Starts(6, now, 119_999), now), "6 starts spanning 599.995 s: cooldown");

        // the cooldown lasts 10 min from the start that tripped it, then ends
        var storm = Starts(6, now, min);
        Check(StartStorm.InCooldown(storm, now + 599_999), "cooldown still on just before 10 min");
        Check(!StartStorm.InCooldown(storm, now + 600_000), "cooldown over at 10 min");
        Check(!StartStorm.InCooldown(storm, now + 3_600_000), "cooldown over an hour later");

        // old starts outside the window are ignored
        var mixed = Starts(5, now - 11 * min, min);   // 5 starts 15..11 min ago
        mixed.Add(now);
        Check(!StartStorm.InCooldown(mixed, now), "starts older than 10 min do not count");
        Check(!StartStorm.InCooldown(Starts(6, now, 120_000), now), "6 starts spanning exactly 10 min: the oldest is outside");

        // a start in the future (clock stepped back) does not trip the guard
        var future = Starts(5, now, min); future.Add(now + 5 * min);
        Check(!StartStorm.InCooldown(future, now), "future starts are ignored");

        // custom thresholds are honoured
        Check(StartStorm.InCooldown(Starts(3, now, 1000), now, 2, 10_000, 5_000), "custom: 3 starts > 2 in 10 s");
        Check(!StartStorm.InCooldown(Starts(3, now, 1000), now + 5_000, 2, 10_000, 5_000), "custom cooldown 5 s ends");

        // Recent keeps only 0 <= now - t < window, sorted
        var recent = StartStorm.Recent(new List<long> { now, now - 700_000, now - 600_000, now - 599_999, now + 1, now - 10 }, now);
        Check(recent.Count == 3 && recent[0] == now - 599_999 && recent[1] == now - 10 && recent[2] == now, "Recent prunes old and future starts");

        // persistence round trip; junk lines are skipped
        var parsed = StartStorm.Parse(new[] { "1800000000000", " 1800000060000 ", "", "garbage", "-", "12.5" });
        Check(parsed.Count == 2 && parsed[0] == 1_800_000_000_000L && parsed[1] == 1_800_000_060_000L, "Parse skips junk");
        var lines = StartStorm.Format(parsed);
        Check(lines.Length == 2 && lines[0] == "1800000000000" && lines[1] == "1800000060000", "Format is invariant decimal");

        // instance lock: only a lock held by another process is contention; storage errors run unguarded
        Check(StartStorm.IsNewBuild(null, "123"), "first run with a stamp: new build");
        Check(StartStorm.IsNewBuild("122", "123"), "reinstall: new build");
        Check(!StartStorm.IsNewBuild("123\n", "123"), "same build: keep history");
        Check(!StartStorm.IsNewBuild("122", ""), "unknown stamp never clears");
        Check(StartStorm.IsLockContention(11), "Linux EWOULDBLOCK is contention");
        Check(StartStorm.IsLockContention(35), "macOS EWOULDBLOCK is contention");
        Check(StartStorm.IsLockContention(unchecked((int)0x80070020)), "sharing violation is contention");
        Check(StartStorm.IsLockContention(unchecked((int)0x80070021)), "lock violation is contention");
        Check(!StartStorm.IsLockContention(unchecked((int)0x80070003)), "directory not found is not contention");
        Check(!StartStorm.IsLockContention(unchecked((int)0x80070005)), "access denied is not contention");
        Check(!StartStorm.IsLockContention(28), "ENOSPC is not contention");
        Check(!StartStorm.IsLockContention(5), "EIO is not contention");
        Check(!StartStorm.IsLockContention(0), "0 is not contention");
        // and the real runtime: a second FileShare.None open of a held lock file reports contention
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halo-lock-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        string lockPath = System.IO.Path.Combine(dir, "service.lock");
        try
        {
            using (new System.IO.FileStream(lockPath, System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
            {
                int hr = 0;
                try { using (new System.IO.FileStream(lockPath, System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None)) { } }
                catch (System.IO.IOException e) { hr = e.HResult; }
                Check(hr != 0 && StartStorm.IsLockContention(hr), "held lock file reports contention (hr=" + hr + ")");
            }
            int missing = 0;
            try { using (new System.IO.FileStream(System.IO.Path.Combine(dir, "no", "service.lock"), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None)) { } }
            catch (System.IO.IOException e) { missing = e.HResult; }
            Check(missing != 0 && !StartStorm.IsLockContention(missing), "missing directory is a storage error (hr=" + missing + ")");
        }
        finally { try { System.IO.Directory.Delete(dir, true); } catch { } }

        Console.WriteLine("PASS: crash-storm guard: >5 starts in 10 min -> 10 min cooldown; old/future starts ignored; persistence round trip; lock contention vs storage errors");
    }
}
