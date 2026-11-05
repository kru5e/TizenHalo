using System;
using TizenAmbilight;

static class SpringOutputTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        bool wasCustom = RectLayout.Enabled; RectLayout.Enabled = false;   // other tests may have loaded a custom layout
        Check(WledOutput.ZoneIndexForLed(0, 10, 3, false) == 3 && WledOutput.ZoneIndexForLed(9, 10, 3, false) == 2, "offset wraps");
        Check(WledOutput.ZoneIndexForLed(1, 10, 0, true) == 9, "reverse");
        using (var rx = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
        {
            rx.Client.ReceiveTimeout = 800;
            int port = ((System.Net.IPEndPoint)rx.Client.LocalEndPoint).Port;
            var ep = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
            var mode = ModeProfile.Resolve("standard", "video_plane");
            SpringOutput.Submit("127.0.0.1", port, new float[] { 1f, 0f }, new float[] { 0f, 0f }, new float[] { 0f, 1f }, 2, 0, false, 1, mode, 0f);
            var p = rx.Receive(ref ep);
            Check(p[0] == 2 && p[1] == 1 && p.Length >= 8, "DRGB header and length (WledOutput pads to the high-water mark)");
            Check(p[2] == 255 && p[7] == 255, "first packet starts at the target (no fade-in from black)");
            SpringOutput.Submit("127.0.0.1", port, new float[] { 0f, 0f }, new float[] { 0f, 0f }, new float[] { 0f, 1f }, 2, 0, false, 1, mode, 0f);
            bool sawMiddle = false; var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 400) { var q = rx.Receive(ref ep); if (q[2] > 10 && q[2] < 245) sawMiddle = true; }
            Check(sawMiddle, "spring glides between targets");
            Check(SpringOutput.LastPacket != null && SpringOutput.LastPacket.Length == 8, "last packet remembered (unpadded)");
            InterpolatedOutput.Stop();
            System.Threading.Thread.Sleep(120); while (rx.Available > 0) rx.Receive(ref ep);
            System.Threading.Thread.Sleep(150);
            Check(rx.Available == 0 && !SpringOutput.Active, "InterpolatedOutput.Stop also stops SpringOutput");
            Check(SpringOutput.LastPacket == null, "Stop clears the held packet");
        }
        RectLayout.Enabled = wasCustom;
        Console.WriteLine("PASS: spring output");
    }
}
