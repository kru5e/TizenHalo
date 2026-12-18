using System;
using System.Globalization;
using System.Threading;

namespace TizenAmbilight
{
    /// <summary>
    /// Is the WLED controller actually there? DRGB is UDP: a strip without power swallows every packet
    /// and the sender never learns of it, so the service used to report "sending" for hours into a
    /// switched-off socket. A small poller asks the controller's own JSON API (GET /json/info) every
    /// few seconds on its own thread; the render loop never waits for it.
    ///
    /// Reported as wled_reachable (true / false / null = not known) and wled_live (WLED says it is
    /// showing realtime data) in /api/status and /api/ha, so Home Assistant can switch the socket on
    /// or raise an alarm instead of trusting "sending".
    /// </summary>
    public static class WledHealth
    {
        public const int PollMs = 10000;          // while the controller answers
        public const int RetryMs = 4000;          // after a failed poll
        public const int IdleMs = 2000;           // nothing to poll (no controller, standby, output off)
        public const int TimeoutMs = 1500;
        public const int FailsForUnreachable = 2; // one lost reply is not an outage

        /// <summary>Controller address; set by the render loop. Empty = none configured.</summary>
        public static volatile string Target = "";
        /// <summary>Set while there is nothing to deliver (panel in standby, output off): no polling,
        /// state "unknown", so a socket that Home Assistant switched off on purpose is not an alarm.</summary>
        public static volatile bool Suspended = true;

        static volatile string _state = "unknown";
        static volatile bool _live;
        static long _lastOkMs = -1, _restarts, _polls, _failed;
        static int _started;

        public static string State { get { return _state; } }
        /// <summary>true / false, or null while unknown.</summary>
        public static object Reachable
        { get { string s = _state; return s == "reachable" ? (object)true : s == "unreachable" ? (object)false : null; } }
        public static bool Live { get { return _live && _state == "reachable"; } }
        public static long Restarts { get { return Interlocked.Read(ref _restarts); } }
        public static long Polls { get { return Interlocked.Read(ref _polls); } }
        public static long Failed { get { return Interlocked.Read(ref _failed); } }
        /// <summary>Seconds since the controller last answered; -1 when it never did.</summary>
        public static double LastOkAgeSeconds
        { get { long t = Interlocked.Read(ref _lastOkMs); return t < 0 ? -1 : Math.Round((MonoClock.Ms - t) / 1000.0, 1); } }

        /// <summary>Pure decision, host-tested.</summary>
        public static string Decide(bool configured, bool suspended, int consecutiveFails, bool answeredSinceReset)
        {
            if (!configured || suspended) return "unknown";
            if (consecutiveFails >= FailsForUnreachable) return "unreachable";
            return answeredSinceReset ? "reachable" : "unknown";
        }

        /// <summary>Value of a top-level-ish JSON boolean such as "live":true; null when absent.</summary>
        public static bool? ExtractBool(string json, string key)
        {
            int at = ValueStart(json, key);
            if (at < 0) return null;
            if (string.CompareOrdinal(json, at, "true", 0, 4) == 0) return true;
            if (string.CompareOrdinal(json, at, "false", 0, 5) == 0) return false;
            return null;
        }

        /// <summary>Value of a non-negative JSON integer such as "uptime":1234; null when absent.</summary>
        public static long? ExtractLong(string json, string key)
        {
            int at = ValueStart(json, key);
            if (at < 0) return null;
            int end = at;
            while (end < json.Length && end - at < 18 && json[end] >= '0' && json[end] <= '9') end++;
            long v;
            if (end == at || !long.TryParse(json.Substring(at, end - at), NumberStyles.None, CultureInfo.InvariantCulture, out v)) return null;
            return v;
        }

        static int ValueStart(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return -1;
            string needle = "\"" + key + "\"";
            int at = json.IndexOf(needle, StringComparison.Ordinal);
            if (at < 0) return -1;
            at += needle.Length;
            while (at < json.Length && (json[at] == ' ' || json[at] == '\t')) at++;
            if (at >= json.Length || json[at] != ':') return -1;
            at++;
            while (at < json.Length && (json[at] == ' ' || json[at] == '\t')) at++;
            return at < json.Length ? at : -1;
        }

        /// <summary>A controller that reports less uptime than before has rebooted in between.</summary>
        public static bool Restarted(long previousUptime, long uptime)
        { return previousUptime >= 0 && uptime >= 0 && uptime + 5 < previousUptime; }

        /// <summary>Starts the poller once. Safe to call repeatedly.</summary>
        public static void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1) return;
            new Thread(Loop) { IsBackground = true, Name = "wled-health" }.Start();
        }

        static void Loop()
        {
            System.Net.Http.HttpClient http = null;
            string polled = ""; int fails = 0; bool answered = false; long uptime = -1;
            while (true)
            {
                int sleep = IdleMs;
                try
                {
                    string target = Target ?? "";
                    bool suspended = Suspended;
                    if (target != polled || suspended || target.Length == 0)
                    {   // another controller, or nothing to ask: forget what was known
                        polled = target; fails = 0; answered = false; uptime = -1; _live = false;
                    }
                    if (target.Length > 0 && !suspended)
                    {
                        Interlocked.Increment(ref _polls);
                        bool broken = false;
                        try
                        {
                            if (http == null)
                                http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMilliseconds(TimeoutMs), MaxResponseContentBufferSize = 65536 };
                            // Bounded here as well: the client's own timeout needs a free pool thread.
                            var request = http.GetStringAsync("http://" + target + "/json/info");
                            if (!request.Wait(TimeoutMs + 1500)) { broken = true; throw new TimeoutException(); }
                            string body = request.Result;
                            long? up = ExtractLong(body, "uptime");
                            // Anything that answers on port 80 is not yet a WLED: require its info shape.
                            if (!up.HasValue) throw new FormatException("not a WLED /json/info reply");
                            if (Restarted(uptime, up.Value)) Interlocked.Increment(ref _restarts);
                            uptime = up.Value;
                            _live = ExtractBool(body, "live") == true;
                            fails = 0; answered = true;
                            Interlocked.Exchange(ref _lastOkMs, MonoClock.Ms);
                            sleep = PollMs;
                        }
                        catch (Exception)
                        {
                            Interlocked.Increment(ref _failed);
                            if (fails < int.MaxValue) fails++;
                            if (fails >= FailsForUnreachable) { answered = false; _live = false; }
                            // A controller without power fails every few seconds for hours: keep the
                            // client and replace it only now and then, or after a request that hung.
                            if (broken || fails % 15 == 0)
                            {
                                try { if (http != null) http.Dispose(); } catch (Exception) { }
                                http = null;
                            }
                            sleep = RetryMs;
                        }
                    }
                    _state = Decide(target.Length > 0, suspended, fails, answered);
                }
                catch (Exception) { }   // this thread must never end the service
                Thread.Sleep(sleep);
            }
        }
    }
}
