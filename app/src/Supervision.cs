using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace TizenAmbilight
{
    static partial class Ambilight
    {
        // ================================================================ supervision
        //
        // Ported from TizenAmbilight v10 (MIT). Restart-on-death is the PLATFORM's job: the manifest
        // sets auto-restart="true" on the service, so the TV relaunches it after an abnormal exit
        // (upstream measured Exit(3) and FailFast both relaunched in ~22-25 s). This file only makes
        // that safe: one process, no restart storm, and no pause that outlives its controller.
        // Service role only: Run() is reached from App.OnCreate, never from the menu.

        /// <summary>The package's own data dir (shared with the menu; file names below are
        /// service-specific).</summary>
        static string _stateDir;
        static string StateDir
        {
            get
            {
                if (_stateDir != null) return _stateDir;
                string d = null;
                try { d = Tizen.Applications.Application.Current?.DirectoryInfo?.Data; } catch { }
                _stateDir = string.IsNullOrEmpty(d) ? "/home/owner/apps_rw/" + AppId + "/data" : d;
                return _stateDir;
            }
        }

        /// <summary>Guard state for /api/status, so a guard that is off is visible, never silent.</summary>
        static volatile string _lockState = "unset", _stormState = "unset";
        static string SupervisionReport() { return "lock=" + _lockState + " starts=" + _stormState + " dir=" + StateDir; }

        /// <summary>Held for the life of the process. The kernel drops the lock when the process
        /// dies however it dies, so a crash can never leave a stale lock behind.</summary>
        static FileStream _instanceLock;

        /// <summary>Exclusive lock on StateDir/service.lock. A second process waits up to 30 s
        /// (a redeploy's old process may still be dying), then gives up - but only when the last
        /// failure was a lock held by another process (StartStorm.IsLockContention). Any storage
        /// error runs unguarded rather than not at all.</summary>
        static bool AcquireInstanceLock()
        {
            string path = Path.Combine(StateDir, "service.lock");
            IOException last = null;
            for (int i = 0; i < 30; i++)
            {
                try
                {
                    Directory.CreateDirectory(StateDir);
                    _instanceLock = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    _lockState = "held";
                    return true;
                }
                catch (IOException e) { last = e; Thread.Sleep(1000); }
                catch (Exception e)
                {
                    _lockState = "UNAVAILABLE:" + e.GetType().Name;
                    L("instance lock unavailable (" + e.GetType().Name + "), running unguarded");
                    return true;
                }
            }
            if (last != null && StartStorm.IsLockContention(last.HResult)) return false;
            string why = last == null ? "unknown" : last.GetType().Name + " hr=0x" + last.HResult.ToString("x");
            _lockState = "UNAVAILABLE:" + why;
            L("instance lock unavailable (" + why + "), running unguarded");
            return true;
        }

        /// <summary>Record this start; if the service is crash-looping (StartStorm), stay ALIVE but
        /// idle - no capture calls - until the cooldown runs out, then return so Run() starts
        /// normally. The strip follows idleBehavior: black holds black, release sends nothing so
        /// WLED shows its own preset. Opening the TV menu (it sends "run", as does "Resume capture")
        /// ends the cooldown early: an explicit user start.
        /// Returns the config to continue with (settings may change during the cooldown).</summary>
        static string BuildStamp()
        {
            try
            {
                string loc = typeof(StartStorm).Assembly.Location;
                return string.IsNullOrEmpty(loc) ? "" : File.GetLastWriteTimeUtc(loc).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { return ""; }
        }

        /// <summary>True once this start is written to the start history, i.e. once the storm guard can
        /// brake a restart loop. Before that, and while stopping, a failed worker must not exit.</summary>
        static volatile bool _startCounted;
        public static bool ExitOnWorkerFailure { get { return _startCounted && !_stopping; } }

        static Config CrashStormGuard(Config cfg)
        {
            List<long> starts;
            long now = ServiceHeartbeat.UnixMs(DateTime.UtcNow);
            string path = Path.Combine(StateDir, "service-starts.txt");
            try
            {
                // A fresh install (new or rebuilt package) restarts the service on purpose; those starts
                // must not add up to a "crash storm". The installed assembly's write time identifies the build.
                string buildPath = Path.Combine(StateDir, "service-build.txt");
                string build = BuildStamp();
                string seen = File.Exists(buildPath) ? File.ReadAllText(buildPath) : null;
                if (StartStorm.IsNewBuild(seen, build))
                {
                    if (File.Exists(path)) File.Delete(path);
                    File.WriteAllText(buildPath, build);
                    L("new build " + build + ": start history cleared");
                }
                starts = StartStorm.Recent(File.Exists(path) ? StartStorm.Parse(File.ReadAllLines(path)) : null, now);
                starts.Add(now);
                File.WriteAllLines(path, StartStorm.Format(starts));
                _startCounted = true;
            }
            catch (Exception e)
            {
                _stormState = "UNAVAILABLE:" + e.GetType().Name;
                L("start history unavailable (" + e.GetType().Name + "): storm guard off");
                return cfg;
            }

            string counted = starts.Count + "/" + StartStorm.MaxStarts + "in" + StartStorm.WindowMs / 1000 + "s";
            _stormState = counted;
            if (!StartStorm.InCooldown(starts, now)) return cfg;

            _stormState = counted + ":COOLDOWN";
            L("CRASH STORM: " + starts.Count + " starts in " + StartStorm.WindowMs / 1000 + " s - no capture for " +
              StartStorm.CooldownMs / 1000 + " s (idleBehavior=" + cfg.IdleBehavior + ")");
            try { Post(cfg, BuildReport(cfg, "", null, "", null, "cooldown", new Stats())); } catch { }
            long revision = LocalSettings.Revision;
            while (!_stopping && StartStorm.InCooldown(starts, ServiceHeartbeat.UnixMs(DateTime.UtcNow)))
            {
                if (_uiStartRequested)
                {
                    _uiStartRequested = false;
                    L("crash-storm cooldown ended early from the menu");
                    break;
                }
                if (revision != LocalSettings.Revision)
                {
                    revision = LocalSettings.Revision;
                    cfg = ReadConfig(); _cfg = cfg;
                }
                bool black = cfg.IdleBehavior == "black";
                if (black) HoldBlackout(cfg, "crash-storm cooldown: holding black");
                IdleState = black ? "blanked" : "released"; IdleReason = "crash cooldown";
                long leftSec = (starts[starts.Count - 1] + StartStorm.CooldownMs - ServiceHeartbeat.UnixMs(DateTime.UtcNow)) / 1000;
                string status = "crash-storm cooldown: no capture for " + Math.Max(0, leftSec) + " s";
                // "paused" keeps the menu's handshake fresh and offers "Resume capture".
                ServiceHeartbeat.Publish("paused", 0, 0, status, true);
                LocalSettings.LiveStatus = new Dictionary<string, object> {
                    {"version", Version}, {"status", status}, {"paused", true},
                    {"output_enabled", cfg.OutputEnabled}, {"idle_state", IdleState}, {"idle_reason", IdleReason},
                    {"source", "none"}, {"pipeline", cfg.Pipeline}, {"mode", cfg.Mode},
                    {"supervision", SupervisionReport()}
                };
                Thread.Sleep(1000);
            }
            _stormState = counted + ":cooldown-over";
            if (!_stopping) L("cooldown over: starting normally");
            return cfg;
        }

        /// <summary>Last successful control fetch (UTC ticks; Interlocked, written by the I/O worker).
        /// A pause exists only to protect a redeploy the controller is running; if the controller has
        /// been unreachable this long, the pause is orphaned and capture resumes.</summary>
        static long _ctrlOkTicks = MonoClock.UtcNow.Ticks;
        const int PauseOrphanSec = 120;
        static void NoteControlOk() { Interlocked.Exchange(ref _ctrlOkTicks, MonoClock.UtcNow.Ticks); }
        static bool PauseOrphaned()
        {
            return (MonoClock.UtcNow - new DateTime(Interlocked.Read(ref _ctrlOkTicks), DateTimeKind.Utc)).TotalSeconds > PauseOrphanSec;
        }
    }
}
