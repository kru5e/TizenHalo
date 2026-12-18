using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TizenAmbilight
{
    public static class SettingsServer
    {
        public const int Port=8793;
        /// <summary>Connections served at once. Each one holds a thread and a descriptor until it is
        /// answered or its deadline passes, so an idle or slow client can never starve the others.</summary>
        public const int MaxConnections=16;
        /// <summary>Wall time for one whole request (headers and body), not per read.</summary>
        public static int RequestDeadlineMs=5000;
        public static string Url="";
        public static string Error="";
        public static long AcceptErrors,Rejected;
        public static int BoundPort { get { return _port; } }
        static TcpListener _listener;
        static string _html;
        static string _layoutHtml;
        static int _port=Port;
        static int _active;

        /// <summary>The address this TV is reached at right now: the interface that routes to the WLED
        /// controller, else the first non-loopback IPv4. Looked up again every 30 s on a thread of its
        /// own, because a service started before the network was up (cold boot) or a DHCP change would
        /// otherwise leave a stale address behind for the life of the process.</summary>
        static string LocalAddress(HashSet<string> all)
        {
            string address="127.0.0.1";
            try
            {
                foreach(var ni in NetworkInterface.GetAllNetworkInterfaces())
                    foreach(var u in ni.GetIPProperties().UnicastAddresses)
                        if(u.Address.AddressFamily==AddressFamily.InterNetwork&&!IPAddress.IsLoopback(u.Address))
                        { address=u.Address.ToString(); all.Add(address); }
            }
            catch { }
            try
            {
                using(var route=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp))
                {
                    // Ask the OS which local address routes towards the WLED controller (no packet is
                    // sent). Without a controller yet, the interface scan above already chose one.
                    string wled; if(!LocalSettings.TryString("wledIp",out wled)||wled.Length==0) throw new InvalidOperationException();
                    route.Connect(new IPEndPoint(IPAddress.Parse(wled),9));
                    address=((IPEndPoint)route.LocalEndPoint).Address.ToString(); all.Add(address);
                }
            }
            catch { }
            return address;
        }
        /// <summary>This TV's current IPv4 addresses; replaced as a whole, never mutated.</summary>
        static volatile HashSet<string> _addresses=new HashSet<string>();
        public const int AddressRefreshMs=30000;
        /// <summary>Looks the addresses up again. Never called from the render loop: an interface scan
        /// can take a while and takes the settings lock.</summary>
        public static void RefreshAddresses()
        {
            var all=new HashSet<string>();
            string address=LocalAddress(all);
            _addresses=all;
            Url="http://"+address+":"+_port;
            ServiceHeartbeat.SettingsUrl=Url;
        }
        static void AddressLoop()
        {
            while(true)
            {
                Thread.Sleep(AddressRefreshMs);
                try { RefreshAddresses(); } catch { }
            }
        }
        /// <summary>The settings URL (QR code, heartbeat, /api/status); kept current by the address thread.</summary>
        public static string CurrentUrl() { return Url; }
        /// <summary>DNS-rebinding guard: the Host header must be an address of this TV, written as an
        /// IPv4 literal (or loopback). A foreign hostname that merely resolves to the TV never matches.
        /// The address the connection arrived on always counts, so the API keeps answering after the
        /// TV's address changed; the interface list (refreshed every 30 s) covers a runtime that does
        /// not report the connection's own address.</summary>
        public static bool HostAllowed(string hostHeader,IPAddress local) { return HostAllowed(hostHeader,local,_addresses); }
        public static bool HostAllowed(string hostHeader,IPAddress local,ICollection<string> addresses)
        {
            if(string.IsNullOrEmpty(hostHeader)) return false;
            string h=hostHeader.Trim();
            if(h.Length==0||h.Length>64) return false;
            if(h[0]=='[') return false;                      // the listener is IPv4 only
            int colon=h.IndexOf(':');
            if(colon>=0)
            {
                string port=h.Substring(colon+1); int n;
                if(port.Length==0||port.Length>5||!int.TryParse(port,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out n)) return false;
                h=h.Substring(0,colon);
            }
            if(h=="127.0.0.1"||string.Equals(h,"localhost",StringComparison.OrdinalIgnoreCase)) return true;
            if(local!=null)
            {
                if(local.IsIPv4MappedToIPv6) local=local.MapToIPv4();
                if(!local.Equals(IPAddress.Any)&&h==local.ToString()) return true;
            }
            return addresses!=null&&addresses.Contains(h);
        }
        public static void Start(string resourceDirectory,int port=Port)
        {
            try
            {
                _port=port;
                _html=File.ReadAllText(Path.Combine(resourceDirectory,"Settings.html"));
                _layoutHtml=File.ReadAllText(Path.Combine(resourceDirectory,"Layout.html"));
                _listener=new TcpListener(IPAddress.Any,port); _listener.Start(16);
                _port=((IPEndPoint)_listener.LocalEndpoint).Port;
                RefreshAddresses();
                new Thread(AcceptLoop){IsBackground=true,Name="settings-accept"}.Start();
                new Thread(AddressLoop){IsBackground=true,Name="settings-address"}.Start();
            }
            catch(Exception e) { Error=e.GetType().Name+": "+e.Message; }
        }
        /// <summary>What the accept loop does after a failed accept: keep going. A single aborted
        /// connection or a moment without free descriptors must not silence the API until the next
        /// restart; after many failures in a row the listener itself is rebuilt.</summary>
        public const int RebuildListenerAfter=25;
        public static string AfterAcceptFailure(int consecutive)
        { return consecutive>0&&consecutive%RebuildListenerAfter==0?"rebuild":"retry"; }
        static void AcceptLoop()
        {
            int failures=0;
            while(true)
            {
                TcpClient c;
                try { c=_listener.AcceptTcpClient(); failures=0; }
                catch(Exception e)
                {
                    Interlocked.Increment(ref AcceptErrors);
                    Error="accept: "+e.GetType().Name+": "+e.Message;
                    failures++;
                    if(AfterAcceptFailure(failures)=="rebuild")
                    {
                        try { _listener.Stop(); } catch { }
                        try { _listener=new TcpListener(IPAddress.Any,_port); _listener.Start(16); Error=""; }
                        catch(Exception again) { Error="listen: "+again.GetType().Name+": "+again.Message; }
                    }
                    Thread.Sleep(200);
                    continue;
                }
                if(Interlocked.Increment(ref _active)>MaxConnections)
                {
                    Interlocked.Decrement(ref _active); Interlocked.Increment(ref Rejected);
                    try { c.Close(); } catch { }
                    continue;
                }
                try { new Thread(()=>Serve(c)){IsBackground=true,Name="settings-http"}.Start(); }
                catch { Interlocked.Decrement(ref _active); try { c.Close(); } catch { } }
            }
        }
        static void Serve(TcpClient c)
        {
            // Nothing may escape a connection thread: an unhandled exception would end the service.
            try { Handle(c); } catch { }
            finally { Interlocked.Decrement(ref _active); }
        }
        static string Reason(int code)
        {
            switch(code)
            {
                case 200: return "OK"; case 400: return "Bad Request"; case 403: return "Forbidden";
                case 404: return "Not Found"; case 408: return "Request Timeout"; case 409: return "Conflict";
                default: return "Internal Server Error";
            }
        }
        static void Reply(NetworkStream stream,int code,string content,string type="application/json; charset=utf-8")
        {
            byte[] data=Encoding.UTF8.GetBytes(content);
            byte[] head=Encoding.ASCII.GetBytes("HTTP/1.1 "+code+" "+Reason(code)+"\r\nContent-Type: "+type+
                "\r\nContent-Length: "+data.Length+"\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'\r\n\r\n");
            stream.Write(head,0,head.Length); stream.Write(data,0,data.Length);
        }
        /// <summary>Reads one request under a single deadline. The socket timeout is set to the time
        /// that is left before every read, so sending a byte now and then cannot keep a connection (and
        /// its thread) alive beyond <see cref="RequestDeadlineMs"/>.</summary>
        sealed class RequestReader
        {
            readonly TcpClient _client; readonly NetworkStream _stream;
            readonly System.Diagnostics.Stopwatch _age=System.Diagnostics.Stopwatch.StartNew();
            readonly byte[] _buffer=new byte[2048]; int _at,_have,_headerBytes;
            public RequestReader(TcpClient client,NetworkStream stream) { _client=client; _stream=stream; }
            int Fill(byte[] into,int offset,int count)
            {
                long left=RequestDeadlineMs-_age.ElapsedMilliseconds;
                if(left<=0) throw new IOException("Request timed out");
                _client.ReceiveTimeout=(int)left;
                return _stream.Read(into,offset,count);
            }
            public string ReadLine()
            {
                var s=new StringBuilder();
                while(true)
                {
                    if(_at>=_have) { _have=Fill(_buffer,0,_buffer.Length); _at=0; if(_have<=0) throw new IOException("Incomplete request"); }
                    int b=_buffer[_at++];
                    if(++_headerBytes>8192) throw new IOException("Headers too large");
                    if(b==10) return s.ToString().TrimEnd('\r');
                    s.Append((char)b);
                }
            }
            public void ReadBody(byte[] body)
            {
                int got=0;
                if(_at<_have) { got=Math.Min(body.Length,_have-_at); Buffer.BlockCopy(_buffer,_at,body,0,got); _at+=got; }
                while(got<body.Length) { int take=Fill(body,got,body.Length-got); if(take<=0) throw new IOException("Incomplete body"); got+=take; }
            }
        }
        static void Handle(TcpClient client)
        {
            using(client)
            {
                try
                {
                    client.ReceiveTimeout=RequestDeadlineMs; client.SendTimeout=3000;
                    var stream=client.GetStream(); var reader=new RequestReader(client,stream);
                    string[] request=reader.ReadLine().Split(' ');
                    if(request.Length!=3) return;
                    var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    string line;
                    while((line=reader.ReadLine()).Length>0)
                    { int i=line.IndexOf(':'); if(i>0) headers[line.Substring(0,i)]=line.Substring(i+1).Trim(); }
                    IPAddress local=null;
                    try { local=((IPEndPoint)client.Client.LocalEndPoint).Address; } catch { }
                    string host;
                    if(!headers.TryGetValue("Host",out host)||!HostAllowed(host,local))
                    { Reply(stream,403,"{\"error\":\"Host not allowed\"}"); return; }
                    string origin;
                    if(headers.TryGetValue("Origin",out origin)&&origin!="http://"+host)
                    { Reply(stream,403,"{\"error\":\"Origin not allowed\"}"); return; }
                    string path=request[1].Split('?')[0];
                    var query=new Dictionary<string,string>();
                    int question=request[1].IndexOf('?');
                    if(question>=0)foreach(string pair in request[1].Substring(question+1).Split('&')) {
                        int equals=pair.IndexOf('=');if(equals>0)query[pair.Substring(0,equals)]=Uri.UnescapeDataString(pair.Substring(equals+1));
                    }
                    if(request[0]=="GET"&&path=="/api/trace/summary") {Reply(stream,200,Json.ToJson(CaptureTrace.Summary()));return;}
                    if(request[0]=="GET"&&path=="/api/trace") {
                        int offset=0,limit=1000;string value;
                        if(query.TryGetValue("offset",out value)&&!int.TryParse(value,out offset))throw new ArgumentException("Invalid offset");
                        if(query.TryGetValue("limit",out value)&&!int.TryParse(value,out limit))throw new ArgumentException("Invalid limit");
                        Reply(stream,200,Json.ToJson(CaptureTrace.Page(offset,limit)));return;
                    }
                    if(request[0]=="POST"&&path=="/api/trace/reset") {
                        object enabled;
                        if(!LocalSettings.LiveStatus.TryGetValue("output_enabled",out enabled)||!(enabled is bool)||((bool)enabled)||CaptureTrace.NativeInFlight) {
                            Reply(stream,409,"{\"error\":\"Disable capture and wait for output_enabled=false before resetting trace\"}");return;
                        }
                        string label,marker;query.TryGetValue("source",out label);query.TryGetValue("markers",out marker);
                        CaptureTrace.Reset(label??"unspecified",marker=="1");Reply(stream,200,"{\"ok\":true}");return;
                    }
                    if(request[0]=="GET"&&path=="/") { Reply(stream,200,_html,"text/html; charset=utf-8"); return; }
                    if(request[0]=="GET"&&path=="/layout") { Reply(stream,200,_layoutHtml,"text/html; charset=utf-8");return; }
                    if(request[0]=="GET"&&path=="/api/layout") { Reply(stream,200,Json.ToJson(CustomLayout.Current()));return; }
                    if(request[0]=="GET"&&path=="/api/capture-methods") { Reply(stream,200,Json.ToJson(CaptureMethods.Describe()));return; }
                    if(request[0]=="GET"&&path=="/api/settings")
                    { Reply(stream,200,Json.ToJson(LocalSettings.Snapshot())); return; }
                    if(request[0]=="GET"&&path=="/api/status")
                    {
                        var status=new Dictionary<string,object>(LocalSettings.LiveStatus);
                        status["version"]=ServiceHeartbeat.Version; status["url"]=CurrentUrl();
                        status["settings_error"]=LocalSettings.Error;
                        Reply(stream,200,Json.ToJson(status)); return;
                    }
                    if(request[0]=="GET"&&path=="/api/ha")
                    { Reply(stream,200,Json.ToJson(HaApi.Status(LocalSettings.LiveStatus,LocalSettings.Snapshot()))); return; }
                    if(request[0]=="POST"&&(path=="/api/settings"||path=="/api/layout"||path=="/api/preview"||path=="/api/ha"))
                    {
                        string length,type;
                        int n;
                        if(!headers.TryGetValue("Content-Type",out type)||!type.StartsWith("application/json",StringComparison.OrdinalIgnoreCase)||
                           !headers.TryGetValue("Content-Length",out length)||!int.TryParse(length,out n)||n<2||n>131072||headers.ContainsKey("Transfer-Encoding"))
                        { Reply(stream,400,"{\"error\":\"Invalid JSON request\"}"); return; }
                        byte[] body=new byte[n]; reader.ReadBody(body);
                        string json=Encoding.UTF8.GetString(body);
                        if(path=="/api/preview") {
                            // LED Studio live preview: {"rgb":"rrggbb…"} shows a frame, {"off":true} ends it at once
                            var req=ConfigFile.ParseDocument(json) as Dictionary<string,object>;object v;
                            if(req==null)throw new ArgumentException("A JSON object is required");
                            if(req.TryGetValue("off",out v)&&v is bool&&(bool)v)LivePreview.Stop();
                            else if(req.TryGetValue("rgb",out v)&&v is string)LivePreview.Set((string)v,LivePreview.NowMs());
                            else throw new ArgumentException("Preview: send rgb or off");
                            var now=LocalSettings.Snapshot();
                            bool lights=(bool)now["outputEnabled"]&&((string)now["wledIp"]).Length>0;
                            Reply(stream,200,Json.ToJson(new Dictionary<string,object>{{"ok",true},{"lights",lights}}));return;
                        }
                        if(path=="/api/ha") {
                            var haBody=ConfigFile.ParseDocument(json) as Dictionary<string,object>;
                            if(haBody==null) throw new ArgumentException("A JSON object is required");
                            // Validate and save the settings first: a request that is rejected as a
                            // whole must not have switched the live AirPlay hint on the way.
                            bool? hint=HaApi.TakeAirPlayHint(haBody);
                            if(!hint.HasValue||haBody.Count>0) LocalSettings.Save(HaApi.ToPatch(haBody));
                            if(hint.HasValue) AirPlayProbe.Hint(hint.Value,MonoClock.UtcNow);
                            Reply(stream,200,Json.ToJson(HaApi.Status(LocalSettings.LiveStatus,LocalSettings.Snapshot())));return;
                        }
                        if(path=="/api/layout") {
                            var doc=CustomLayout.Parse(json);
                            LocalSettings.Save(new Dictionary<string,object>{{"layoutMode","custom"},{"ledLayout",Json.ToJson(doc)},
                                {"ledCount",CustomLayout.Count(doc)},{"manualSides",false},{"mapOffset",0},{"mapReverse",false}});
                        } else LocalSettings.Save(ConfigFile.Parse(json));
                        Reply(stream,200,"{\"ok\":true}"); return;
                    }
                    Reply(stream,404,"{\"error\":\"Page not found\"}");
                }
                catch(ArgumentException e) { try{Reply(client.GetStream(),400,Json.ToJson(new Dictionary<string,object>{{"error",e.Message}}));}catch{} }
                catch(FormatException e) { try{Reply(client.GetStream(),400,Json.ToJson(new Dictionary<string,object>{{"error",e.Message}}));}catch{} }
                catch(IOException) { }   // timed out, incomplete or oversized request: just close
                catch(Exception) { try{Reply(client.GetStream(),500,"{\"error\":\"Internal error\"}");}catch{} }
            }
        }
    }
}
