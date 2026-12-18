using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using TizenAmbilight;

/// <summary>1.3.8 hardening: the settings server's access check, connection handling and deadlines,
/// controller address validation, the WLED reachability decision and the jump-free clock.</summary>
static class HardeningTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }

    public static void Run()
    {
        Pure();
        CorruptSettingsAreKept();
        Server();
    }

    static void Pure()
    {
        // ---- Host header: the address of this connection, or loopback; never a list from startup
        var lan = IPAddress.Parse("192.168.7.20");
        Check(SettingsServer.HostAllowed("192.168.7.20:8793", lan) && SettingsServer.HostAllowed("192.168.7.20", lan), "own address with and without port");
        Check(SettingsServer.HostAllowed("192.168.9.31:8793", IPAddress.Parse("192.168.9.31")), "a new address works without a restart");
        Check(SettingsServer.HostAllowed("192.168.7.20:8793", lan.MapToIPv6()), "IPv4-mapped local address");
        Check(SettingsServer.HostAllowed("localhost:8793", lan) && SettingsServer.HostAllowed("LOCALHOST", lan) && SettingsServer.HostAllowed("127.0.0.1:8793", lan), "loopback names");
        foreach (string bad in new[] { null, "", " ", "evil.example", "evil.example:8793", "192.168.7.21:8793", "192.168.7.20.evil.example",
                                       "192.168.7.20:", "192.168.7.20:port", "192.168.7.20:8793:1", "192.168.7.20:-1", "[::1]:8793", "192.168.7.20 evil",
                                       "192.168.07.20", new string('a', 300) })
            Check(!SettingsServer.HostAllowed(bad, lan, new HashSet<string>()), "host must be rejected: " + bad);
        var none = new HashSet<string>();
        var known = new HashSet<string> { "192.168.7.20", "10.8.0.3" };
        Check(!SettingsServer.HostAllowed("192.168.7.20:8793", null, none) && !SettingsServer.HostAllowed("192.168.7.20:8793", IPAddress.Any, none), "no usable local address and no interface list: loopback names only");
        // a runtime that reports the listener's 0.0.0.0 instead of the connection's address must not lock everybody out
        Check(SettingsServer.HostAllowed("192.168.7.20:8793", IPAddress.Any, known) && SettingsServer.HostAllowed("10.8.0.3", null, known), "interface addresses are accepted when the connection's own address is unknown");
        Check(!SettingsServer.HostAllowed("0.0.0.0:8793", IPAddress.Any, known) && !SettingsServer.HostAllowed("evil.example", IPAddress.Any, known) && !SettingsServer.HostAllowed("192.168.7.21", IPAddress.Any, known), "0.0.0.0 and foreign names stay rejected");

        // ---- accept loop: a failed accept is retried, never fatal
        Check(SettingsServer.AfterAcceptFailure(1) == "retry" && SettingsServer.AfterAcceptFailure(24) == "retry", "single failures retry");
        Check(SettingsServer.AfterAcceptFailure(25) == "rebuild" && SettingsServer.AfterAcceptFailure(50) == "rebuild" && SettingsServer.AfterAcceptFailure(26) == "retry", "a failing listener is rebuilt");

        // ---- controller address
        IPAddress ip;
        foreach (string good in new[] { "192.168.1.64", " 10.0.0.7 ", "172.16.4.200", "192.0.2.99", "169.254.10.1" })
            Check(LocalSettings.TryControllerAddress(good, out ip) && ip.ToString() == good.Trim(), "address accepted: " + good);
        foreach (string bad in new[] { null, "", "wled.local", "127.0.0.1", "127.1", "0.0.0.0", "0.1.2.3", "224.0.0.1", "239.255.255.250", "255.255.255.255",
                                       "0300.0250.0.1", "192.168.1", "3232235777", "0xC0A80101", "192.168.1.256", "192.168.1.1:80", "192.168.1.01", "1.2.3.4.5", "::1", "192.168.1.-1" })
            Check(!LocalSettings.TryControllerAddress(bad, out ip), "address rejected: " + bad);
        bool threw = false;
        try { LocalSettings.MergeAndValidate(LocalSettings.Defaults(), new Dictionary<string, object> { { "wledIp", "127.0.0.1" } }); } catch (ArgumentException) { threw = true; }
        Check(threw, "loopback controller rejected by the settings");
        Check((string)LocalSettings.MergeAndValidate(LocalSettings.Defaults(), new Dictionary<string, object> { { "wledIp", "" } })["wledIp"] == "", "empty controller stays allowed");
        // a saved address that is no longer accepted costs only itself, never the layout and calibration
        var savedFile = new Dictionary<string, object> { { "wledIp", "127.0.0.1" }, { "ledCount", 60d }, { "calSat", 1.3 } };
        Check(LocalSettings.DropUnusableController(savedFile) != null && !savedFile.ContainsKey("wledIp"), "unusable saved controller is dropped alone");
        var merged = LocalSettings.MergeAndValidate(LocalSettings.Defaults(), savedFile);
        Check(Convert.ToInt32(merged["ledCount"]) == 60 && Math.Abs(Convert.ToDouble(merged["calSat"]) - 1.3) < 1e-9, "the other saved settings survive");
        var fine = new Dictionary<string, object> { { "wledIp", "192.168.1.64" } };
        Check(LocalSettings.DropUnusableController(fine) == null && fine.ContainsKey("wledIp"), "a normal saved controller is kept");
        Check(LocalSettings.DropUnusableController(new Dictionary<string, object> { { "wledIp", "" } }) == null && LocalSettings.DropUnusableController(new Dictionary<string, object>()) == null && LocalSettings.DropUnusableController(null) == null, "empty or absent controller is not an error");

        // ---- WLED reachability
        Check(WledHealth.Decide(false, false, 0, true) == "unknown" && WledHealth.Decide(true, true, 9, true) == "unknown", "no controller or suspended: unknown");
        Check(WledHealth.Decide(true, false, 0, false) == "unknown", "not asked yet: unknown");
        Check(WledHealth.Decide(true, false, 0, true) == "reachable" && WledHealth.Decide(true, false, 1, true) == "reachable", "one lost reply is not an outage");
        Check(WledHealth.Decide(true, false, 2, false) == "unreachable" && WledHealth.Decide(true, false, 2, true) == "unreachable" && WledHealth.Decide(true, false, 500, false) == "unreachable", "two failures: unreachable");
        string info = "{\"ver\":\"0.15.0\",\"leds\":{\"count\":240,\"rgbw\":true},\"name\":\"WLED\",\"live\":true,\"liveseg\":-1,\"lm\":\"DRGB\",\"uptime\":86412,\"freeheap\":123456}";
        Check(WledHealth.ExtractBool(info, "live") == true && WledHealth.ExtractLong(info, "uptime") == 86412, "info fields");
        Check(WledHealth.ExtractBool(info.Replace("\"live\":true", "\"live\": false"), "live") == false, "live false with whitespace");
        Check(WledHealth.ExtractBool(info, "rgbw") == true && WledHealth.ExtractBool(info, "liveseg") == null && WledHealth.ExtractLong(info, "count") == 240, "exact keys only");
        foreach (string junk in new[] { null, "", "<html>router</html>", "{\"live\":", "{\"live\":null}", "{\"uptime\":\"x\"}", "{\"uptime\":-5}", "\"uptime\"", "{\"uptime\" 5}" })
            Check(WledHealth.ExtractBool(junk, "live") == null && WledHealth.ExtractLong(junk, "uptime") == null, "junk yields nothing: " + junk);
        Check(WledHealth.ExtractLong("{\"uptime\":99999999999999999999999}", "uptime").HasValue, "over-long numbers are cut, not thrown");
        Check(WledHealth.Restarted(5000, 12) && !WledHealth.Restarted(5000, 5010) && !WledHealth.Restarted(5000, 4998) && !WledHealth.Restarted(-1, 3), "a lower uptime means a reboot");
        Check(WledHealth.Reachable == null && !WledHealth.Live, "nothing claimed before the poller ran");

        var live = new Dictionary<string, object> { { "idle_state", "sending" }, { "wled_reachable", false }, { "wled_live", false } };
        var ha = HaApi.Status(live, new Dictionary<string, object>());
        Check(ha["wled_reachable"] is bool && !(bool)ha["wled_reachable"], "ha: unreachable controller is visible next to 'sending'");
        Check(HaApi.Status(new Dictionary<string, object>(), new Dictionary<string, object>())["wled_reachable"] == null, "ha: unknown is null");
        Check(Json.ToJson(HaApi.Status(new Dictionary<string, object> { { "wled_reachable", null } }, new Dictionary<string, object>())).Contains("\"wled_reachable\":null"), "ha: null serialises");

        // ---- jump-free clock
        DateTime a = MonoClock.UtcNow; long ms = MonoClock.Ms; Thread.Sleep(30); DateTime b = MonoClock.UtcNow;
        Check(b > a && (b - a).TotalMilliseconds >= 20 && (b - a).TotalMilliseconds < 5000 && MonoClock.Ms >= ms + 20, "monotonic clock advances");
        Check(Math.Abs((MonoClock.UtcNow - DateTime.UtcNow).TotalMinutes) < 5, "monotonic clock starts at the wall clock");
        AirPlayProbe.Hint(true, MonoClock.UtcNow);
        Check(AirPlayProbe.HintActive(MonoClock.UtcNow) && !AirPlayProbe.HintActive(MonoClock.UtcNow.AddMilliseconds(AirPlayProbe.HintTtlMs + 1)), "hint lives on the monotonic clock");
        AirPlayProbe.Hint(false, MonoClock.UtcNow);
        Console.WriteLine("PASS: host check per connection, accept retry, controller address, WLED reachability, monotonic clock");
    }

    static void CorruptSettingsAreKept()
    {
        string dir = Path.Combine(Path.GetTempPath(), "halo-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "tizenhalo-settings.json");
            File.WriteAllText(file, "{\"wledIp\":\"192.168.5.5\",\"ledCount\":24");   // cut off mid-write
            LocalSettings.Initialize(dir);
            Check(LocalSettings.Error.StartsWith("Saved settings are invalid"), "corrupt settings are reported");
            Check(File.Exists(file + ".invalid") && File.ReadAllText(file + ".invalid").Contains("192.168.5.5"), "the unreadable file is kept for recovery");
            LocalSettings.Save(new Dictionary<string, object> { { "ledCount", 60d } });
            Check(File.ReadAllText(file + ".invalid").Contains("192.168.5.5") && Convert.ToInt32(LocalSettings.Snapshot()["ledCount"]) == 60, "a later save does not destroy the copy");
            Console.WriteLine("PASS: a corrupt settings file starts from defaults and is kept as .invalid");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ------------------------------------------------------------------ loopback server
    static int _port;

    static string Raw(string request, int timeoutMs = 4000)
    {
        using (var c = new TcpClient())
        {
            c.Connect(IPAddress.Loopback, _port);
            c.ReceiveTimeout = timeoutMs; c.SendTimeout = timeoutMs;
            var s = c.GetStream();
            byte[] b = Encoding.UTF8.GetBytes(request);
            s.Write(b, 0, b.Length);
            var sb = new StringBuilder(); var buf = new byte[4096]; int n;
            try { while ((n = s.Read(buf, 0, buf.Length)) > 0) sb.Append(Encoding.UTF8.GetString(buf, 0, n)); } catch (IOException) { }
            return sb.ToString();
        }
    }
    static string Get(string path, string host = null, string extra = "")
    { return Raw("GET " + path + " HTTP/1.1\r\nHost: " + (host ?? "127.0.0.1:" + _port) + "\r\n" + extra + "\r\n"); }
    static string Post(string path, string json, string type = "application/json")
    {
        return Raw("POST " + path + " HTTP/1.1\r\nHost: 127.0.0.1:" + _port + "\r\nContent-Type: " + type +
                   "\r\nContent-Length: " + Encoding.UTF8.GetByteCount(json) + "\r\n\r\n" + json);
    }
    static bool Is(string reply, int code) { return reply.StartsWith("HTTP/1.1 " + code + " "); }

    static string FindResources()
    {
        string d = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && d != null; i++, d = Path.GetDirectoryName(d.TrimEnd(Path.DirectorySeparatorChar)))
        {
            string res = Path.Combine(d, "app", "res");
            if (File.Exists(Path.Combine(res, "Settings.html"))) return res;
        }
        return null;
    }

    static void Server()
    {
        string res = FindResources();
        if (res == null) { Console.WriteLine("SKIP: settings server loopback test (app/res not found)"); return; }
        string dir = Path.Combine(Path.GetTempPath(), "halo-server-" + Guid.NewGuid().ToString("N"));
        LocalSettings.Initialize(dir);
        LocalSettings.LiveStatus = new Dictionary<string, object> { { "idle_state", "sending" }, { "wled_reachable", false } };
        SettingsServer.RequestDeadlineMs = 700;
        SettingsServer.Start(res, 0);
        Check(SettingsServer.Error == "" && SettingsServer.BoundPort > 0, "server starts on a free port: " + SettingsServer.Error);
        _port = SettingsServer.BoundPort;
        try
        {
            // ---- access
            string ok = Get("/api/ha");
            Check(Is(ok, 200) && ok.Contains("\"state\":\"sending\"") && ok.Contains("\"wled_reachable\":false"), "GET /api/ha: " + ok);
            Check(Is(Get("/api/ha", "localhost:" + _port), 200), "localhost allowed");
            Check(Is(Get("/api/ha", "evil.example:" + _port), 403) && Is(Get("/api/ha", "192.168.250.250:" + _port), 403), "foreign Host rejected (DNS rebinding)");
            Check(Is(Raw("GET /api/ha HTTP/1.1\r\n\r\n"), 403), "missing Host rejected");
            Check(Is(Get("/api/ha", null, "Origin: http://evil.example\r\n"), 403), "foreign Origin rejected (CSRF)");
            Check(Is(Get("/api/ha", null, "Origin: http://127.0.0.1:" + _port + "\r\n"), 200), "own Origin allowed");
            Check(Is(Get("/nope"), 404) && Is(Raw("OPTIONS /api/ha HTTP/1.1\r\nHost: 127.0.0.1:" + _port + "\r\nOrigin: http://evil.example\r\nAccess-Control-Request-Method: POST\r\n\r\n"), 403), "unknown path and cross-origin preflight");
            Check(!Get("/api/ha").Contains("Access-Control-Allow-Origin"), "no CORS header is ever sent");

            // ---- the same over a real non-loopback address of this machine, as Home Assistant would use it
            string own = null;
            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    foreach (var u in ni.GetIPProperties().UnicastAddresses)
                        if (u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address) && own == null) own = u.Address.ToString();
            }
            catch { }
            if (own != null)
            {
                SettingsServer.RefreshAddresses();
                string viaLan = null;
                try
                {
                    using (var c = new TcpClient())
                    {
                        c.Connect(IPAddress.Parse(own), _port); c.ReceiveTimeout = 4000;
                        byte[] req = Encoding.ASCII.GetBytes("GET /api/ha HTTP/1.1\r\nHost: " + own + ":" + _port + "\r\n\r\n");
                        c.GetStream().Write(req, 0, req.Length);
                        var sb = new StringBuilder(); var buf = new byte[4096]; int n;
                        while ((n = c.GetStream().Read(buf, 0, buf.Length)) > 0) sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                        viaLan = sb.ToString();
                    }
                }
                catch (SocketException) { }   // address not connectable from here (container without hairpin): skip
                catch (IOException) { }       // a host firewall drops inbound LAN traffic to the test process: skip
                if (viaLan != null) Check(Is(viaLan, 200), "Host = this machine's LAN address must be served: " + viaLan);
                Console.WriteLine(viaLan != null ? "PASS: LAN-address Host accepted (" + (own.StartsWith("127.") ? "loopback" : "non-loopback") + ")" : "SKIP: LAN-address request (not connectable or filtered by a host firewall)");
            }

            // ---- bodies
            Check(Is(Post("/api/ha", "{\"brightness\":100}", "text/plain"), 400), "form-style content types rejected (no preflight-free writes)");
            Check(Is(Post("/api/ha", "[1,2]"), 400) && Is(Post("/api/ha", "null"), 400) && Is(Post("/api/ha", "{\"brightness\":"), 400), "non-object and cut-off bodies");
            Check(Is(Post("/api/settings", "{\"wledIp\":\"127.0.0.1\"}"), 400) && Is(Post("/api/settings", "{\"wledIp\":\"0300.0250.0.1\"}"), 400), "controller address validated over HTTP");
            Check(Is(Post("/api/settings", "{\"ledCount\":100000}"), 400) && Is(Post("/api/settings", "{\"nope\":1}"), 400), "range and unknown key");
            string deep = new string('[', 5000) + new string(']', 5000);
            Check(Is(Post("/api/settings", "{\"ledLayout\":" + deep + "}"), 400) && Is(Post("/api/ha", deep), 400), "deep nesting is refused, not recursed into");

            // ---- airplay_hint is applied only when the whole request is valid
            AirPlayProbe.Hint(false, MonoClock.UtcNow);
            Check(Is(Post("/api/ha", "{\"airplay_hint\":true,\"brightness\":5}"), 400) && !AirPlayProbe.HintActive(MonoClock.UtcNow), "rejected request must not set the hint");
            Check(Is(Post("/api/ha", "{\"airplay_hint\":\"yes\"}"), 400) && !AirPlayProbe.HintActive(MonoClock.UtcNow), "hint must be a boolean");
            Check(Is(Post("/api/ha", "{\"airplay_hint\":true}"), 200) && AirPlayProbe.HintActive(MonoClock.UtcNow), "hint on");
            Check(Is(Post("/api/ha", "{\"airplay_hint\":false,\"brightness\":100}"), 200) && !AirPlayProbe.HintActive(MonoClock.UtcNow), "hint off together with a setting");

            // ---- a client that connects and stays silent, or trickles bytes, is cut off at the deadline
            var silent = new TcpClient(); silent.Connect(IPAddress.Loopback, _port);
            var trickle = new TcpClient(); trickle.Connect(IPAddress.Loopback, _port);
            var clock = System.Diagnostics.Stopwatch.StartNew(); bool trickleClosed = false;
            try
            {
                var ts = trickle.GetStream();
                foreach (char ch in "GET /api/ha HTTP/1.1\r\nHost: 127.0.0.1\r\nX-Slow: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")
                {
                    ts.WriteByte((byte)ch); Thread.Sleep(60);
                    if (clock.ElapsedMilliseconds > 4000) break;
                    if (trickle.Client.Poll(0, SelectMode.SelectRead) && trickle.Client.Available == 0) { trickleClosed = true; break; }
                }
            }
            catch (IOException) { trickleClosed = true; }
            catch (SocketException) { trickleClosed = true; }
            Check(trickleClosed && clock.ElapsedMilliseconds < 3000, "a trickling request must end at the request deadline, not per byte (" + clock.ElapsedMilliseconds + " ms)");
            silent.ReceiveTimeout = 3000; int got = -2;
            try { got = silent.GetStream().Read(new byte[16], 0, 16); } catch (IOException) { got = -1; }
            Check(got == 0 || got == -1, "a silent connection is closed by the server");
            silent.Close(); trickle.Close();

            // ---- idle connections must not starve real requests; beyond the cap they are refused
            var idle = new List<TcpClient>();
            for (int i = 0; i < 12; i++) { var c = new TcpClient(); c.Connect(IPAddress.Loopback, _port); idle.Add(c); }
            Thread.Sleep(100);
            clock.Restart();
            Check(Is(Get("/api/ha"), 200) && clock.ElapsedMilliseconds < 2000, "12 idle connections must not delay a request (" + clock.ElapsedMilliseconds + " ms)");
            for (int i = 0; i < 30; i++)
            {
                var c = new TcpClient();
                try { c.Connect(IPAddress.Loopback, _port); idle.Add(c); }
                catch (SocketException) { }      // refused by a full backlog: also a refusal
            }
            Thread.Sleep(SettingsServer.RequestDeadlineMs + 600);     // every held slot has timed out by now
            clock.Restart();
            Check(Is(Get("/api/ha"), 200) && clock.ElapsedMilliseconds < 2000, "the server recovers by itself after a connection flood");
            Check(Interlocked.Read(ref SettingsServer.Rejected) > 0, "connections beyond the cap were refused");
            foreach (var c in idle) try { c.Close(); } catch { }

            // ---- a connection reset straight after connecting must not stop the accept loop
            for (int i = 0; i < 20; i++)
            {
                var c = new TcpClient();
                try { c.Connect(IPAddress.Loopback, _port); c.LingerState = new LingerOption(true, 0); } catch (SocketException) { }
                c.Close();
            }
            Thread.Sleep(100);
            Check(Is(Get("/api/status"), 200), "still serving after reset connections");
            Console.WriteLine("PASS: settings server access checks, validation over HTTP, request deadline, connection cap, survives resets");
        }
        finally
        {
            SettingsServer.RequestDeadlineMs = 5000;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
