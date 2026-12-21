// Replaces the live video of selected cameras: instead of forwarding "push.cgi ... CMD=START" to the NVR, the proxy
// pulls the camera's (sub)stream from an RTSP server (the MediaMTX relay of this server) and sends it to ASM300 in
// the format the NX510 uses: multipart/x-mixed-replace, every part = one RTP packet, the first packet of each frame is
// an access unit delimiter carrying the NX510 RTP header extension (camera number, unix time).
// Shared by the console tool AsmProbe and by IproNvrServer.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace AsmProbe
{
    /// <summary>Returns the RTSP URL (with login) that replaces the live view of camera <paramref name="cam"/> (substream in a multiview, main stream otherwise), or null to leave it to the NVR.</summary>
    public delegate string SwapResolver(int cam, string comp, bool multiview);

    static class LiveSwap
    {
        const string Boundary = "--myboundary";

        // Multiview = more than one live stream of the same ASM300 PC at the same time. ASM300 does not say which layout it shows, so
        // the proxy counts the live requests (push.cgi START) of each client address, those still waiting for a decision included.
        static readonly Dictionary<string, List<int>> live = new Dictionary<string, List<int>>();
        static int liveSeq;
        /// <summary>After a request arrived, how long to wait for the other cameras of a multiview before deciding (ms).</summary>
        public static int MultiViewWaitMs = 700;

        static string Ip(string who) { int i = who.LastIndexOf(':'); return i > 0 ? who.Substring(0, i) : who; }
        static bool IsLiveStart(byte[] head)
        {
            string h = Encoding.ASCII.GetString(head, 0, Math.Min(head.Length, 512));
            return Regex.IsMatch(h, @"^GET\s+/cgi-bin/push\.cgi\?[^\s]*CMD=START", RegexOptions.IgnoreCase);
        }
        /// <summary>Registers a live request (0 = the request is not a live start). Call Leave when the connection ends.</summary>
        public static int Enter(string who, byte[] head)
        {
            if (!IsLiveStart(head)) return 0;
            lock (live)
            {
                List<int> l; string ip = Ip(who);
                if (!live.TryGetValue(ip, out l)) live[ip] = l = new List<int>();
                int id = ++liveSeq; l.Add(id); return id;
            }
        }
        public static void Leave(string who, int id)
        {
            if (id == 0) return;
            lock (live) { List<int> l; if (live.TryGetValue(Ip(who), out l)) { l.Remove(id); if (l.Count == 0) live.Remove(Ip(who)); } }
        }
        static int Active(string who) { lock (live) { List<int> l; return live.TryGetValue(Ip(who), out l) ? l.Count : 0; } }

        /// <summary>Handles a "push.cgi ... CMD=START" request. false = not handled (nothing written to the client), pass it on to the NVR.</summary>
        public static bool TryServe(Stream client, byte[] head, SwapResolver resolver, Log log, Action<string> say, string who)
        {
            string h = Encoding.ASCII.GetString(head);
            Match m = Regex.Match(h, @"^GET\s+/cgi-bin/push\.cgi\?([^\s]*)", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            string q = m.Groups[1].Value;
            Match mport = Regex.Match(q, @"(^|&)PORT=(\d+)", RegexOptions.IgnoreCase);
            int udpPort = mport.Success && !Regex.IsMatch(q, @"(^|&)INTERNETMODE=ON", RegexOptions.IgnoreCase) ? int.Parse(mport.Groups[2].Value) : 0;
            if (udpPort > 0 && Regex.IsMatch(q, @"(^|&)CMD=STOP(&|$)", RegexOptions.IgnoreCase)) return StopUdp(Ip(who), udpPort, client, log);
            if (!Regex.IsMatch(q, @"(^|&)CMD=START(&|$)", RegexOptions.IgnoreCase)) return false;
            Match mc = Regex.Match(q, @"(^|&)CAM=(\d+)(&|$)", RegexOptions.IgnoreCase);
            if (!mc.Success) return false;
            int cam = int.Parse(mc.Groups[2].Value);
            Match mp = Regex.Match(q, @"(^|&)COMP=(\w+)", RegexOptions.IgnoreCase);
            string comp = mp.Success ? mp.Groups[2].Value.ToUpperInvariant() : "H264";
            if (comp != "H264") return UdpPassStart(udpPort, who, log, say);   // only H.264 is repackaged
            // ASM300 does not say which layout it shows: wait for the other cameras of a multiview, then count the live streams of this PC
            Thread.Sleep(MultiViewWaitMs);
            int n = Active(who);
            bool multi = n >= 2;
            string url = resolver(cam, comp, multi);
            if (string.IsNullOrEmpty(url)) return UdpPassStart(udpPort, who, log, say);
            if (log != null) log.Line("# swap CAM " + cam + ": " + (multi ? "multiview (" + n + " live streams) - substream" : "single camera view - main stream") + " from the relay");

            RtspClient rc = null;
            try
            {
                rc = new RtspClient(url);
                rc.Open();
                if (rc.Codec != "H264") { if (log != null) log.Line("# swap CAM " + cam + ": source is " + rc.Codec + ", not H264 - left to the NVR"); rc.Dispose(); return UdpPassStart(udpPort, who, log, say); }
            }
            catch (Exception ex)
            {
                if (rc != null) rc.Dispose();
                say("live swap CAM " + cam + " not possible (" + ex.GetBaseException().Message + ") - the NVR stream is used");
                if (log != null) log.Line("# swap CAM " + cam + " failed: " + ex.GetBaseException().Message);
                return UdpPassStart(udpPort, who, log, say);
            }
            if (log != null) log.Line("# swap CAM " + cam + ": live view served from the relay (" + rc.Describe() + ")");
            say("CAM " + cam + " for " + who + ": live view from the relay (" + rc.Describe() + ")");
            DateTime t0 = DateTime.UtcNow;
            try
            {
                if (udpPort > 0) RunUdp(client, rc, cam, Ip(who), udpPort, log, say);
                else { Send(client, "HTTP/1.1 200 OK\r\nConnection: Close\r\nCache-Control: no-cache\r\nContent-type: multipart/x-mixed-replace; boundary=" + Boundary + "\r\n\r\n" + Boundary + "\r\n"); Run(delegate(byte[] pk) { Part(client, pk); }, rc, cam, log, say); }
            }
            catch (Exception ex) { if (log != null) log.Line("# swap CAM " + cam + " ended after " + (DateTime.UtcNow - t0).TotalSeconds.ToString("0.0") + " s: " + ex.GetBaseException().Message); }
            finally { rc.Dispose(); }
            return true;
        }


        // ---- UDP mode: "push.cgi?...&PORT=n" (no INTERNETMODE=ON). The NVR answers 204 and sends the RTP packets as UDP datagrams to the
        // client address and port n; the START connection stays open, a STOP request (another connection, same PORT) ends the stream.
        const string NoContent = "HTTP/1.1 204 No Content\r\nConnection: Keep-Alive\r\nCache-Control: no-cache\r\nContent-type: text/html\r\nContent-Length: 0\r\n\r\n";
        sealed class UdpSession { public string Key; public Action Stop; public bool Own; public volatile bool Ended; }
        static readonly Dictionary<string, UdpSession> udpSessions = new Dictionary<string, UdpSession>();

        static UdpSession UdpRegister(string ip, int port, Action stop)
        {
            string key = ip + ":" + port; UdpSession old = null, s = new UdpSession { Key = key, Stop = stop };
            lock (udpSessions) { udpSessions.TryGetValue(key, out old); udpSessions[key] = s; }
            if (old != null) { try { old.Stop(); } catch (Exception) { } }
            return s;
        }
        static void UdpUnregister(UdpSession s) { s.Ended = true; lock (udpSessions) { UdpSession c; if (udpSessions.TryGetValue(s.Key, out c) && c == s) udpSessions.Remove(s.Key); } }

        // STOP of a stream: end ours (answered here) - or, for a stream relayed from the NVR, end the relay and pass the STOP on
        static bool StopUdp(string ip, int port, Stream client, Log log)
        {
            UdpSession s; lock (udpSessions) udpSessions.TryGetValue(ip + ":" + port, out s);
            if (s == null) return false;
            try { s.Stop(); } catch (Exception) { }
            if (!s.Own) return false;
            Send(client, NoContent);
            return true;
        }

        static void RunUdp(Stream client, RtspClient rc, int cam, string ip, int port, Log log, Action<string> say)
        {
            UdpClient udp = new UdpClient();
            udp.Connect(ip, port);
            UdpSession ses = UdpRegister(ip, port, delegate { rc.Dispose(); }); ses.Own = true;
            try
            {
                Send(client, NoContent);
                // the START connection is kept open like the NVR does; when ASM300 closes it the stream ends
                Thread rd = new Thread(delegate() { try { byte[] b = new byte[256]; while (client.Read(b, 0, b.Length) > 0) { } } catch (Exception) { } rc.Dispose(); });
                rd.IsBackground = true; rd.Start();
                if (log != null) log.Line("# swap CAM " + cam + ": UDP to " + ip + ":" + port);
                Run(delegate(byte[] pk) { udp.Send(pk, pk.Length); }, rc, cam, log, say);
            }
            finally { UdpUnregister(ses); udp.Close(); }
        }

        // Live start that stays with the NVR in UDP mode: the NVR sends the datagrams to the address of the request = this proxy, so the proxy
        // listens on that port and passes the datagrams on to ASM300. Always returns false (the request itself goes to the NVR).
        static bool UdpPassStart(int port, string who, Log log, Action<string> say)
        {
            if (port <= 0) return false;
            string ip = Ip(who);
            UdpClient listen;
            try { listen = new UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Any, port)); }
            catch (Exception ex) { if (log != null) log.Line("# UDP relay port " + port + " not possible: " + ex.Message); return false; }
            System.Net.IPEndPoint dest = new System.Net.IPEndPoint(System.Net.IPAddress.Parse(ip), port);
            UdpSession ses = UdpRegister(ip, port, delegate { try { listen.Close(); } catch (Exception) { } });
            if (log != null) log.Line("# UDP relay: NVR -> proxy:" + port + " -> " + ip + ":" + port);
            Thread t = new Thread(delegate()
            {
                long n = 0; DateTime last = DateTime.UtcNow;
                try
                {
                    listen.Client.ReceiveTimeout = 5000;
                    while (!ses.Ended)
                    {
                        System.Net.IPEndPoint any = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                        byte[] d;
                        try { d = listen.Receive(ref any); }
                        catch (SocketException ex) { if (ex.SocketErrorCode == SocketError.TimedOut) { if ((DateTime.UtcNow - last).TotalSeconds > 120) break; continue; } if (ex.SocketErrorCode == SocketError.ConnectionReset) continue; break; }
                        last = DateTime.UtcNow; n++;
                        listen.Send(d, d.Length, dest);
                    }
                }
                catch (Exception) { }
                finally { UdpUnregister(ses); try { listen.Close(); } catch (Exception) { } if (log != null) log.Line("# UDP relay port " + port + " closed, " + n + " datagrams"); }
            });
            t.IsBackground = true; t.Start();
            return false;
        }

        static void Run(Action<byte[]> output, RtspClient rc, int cam, Log log, Action<string> say)
        {
            Action<byte[]> sink = output;
            uint ssrc = 0x41000000u | (uint)(cam & 0xffff);
            ushort seq = (ushort)(DateTime.UtcNow.Ticks & 0x7fff);
            bool havePkt = false, started = false; uint curTs = 0; long frames = 0, pkts = 0;
            DateTime t0 = DateTime.UtcNow;
            bool inject = false; List<string> sent = new List<string>();
            // statistics every 10 s: real frame rate, bit rate, longest gap between two frames, picture size from the SPS
            DateTime stT = DateTime.UtcNow, lastFrame = DateTime.UtcNow; long stFrames = 0, stBytes = 0; double maxGap = 0; string size = rc.Sps != null ? SpsSize(rc.Sps) : "?";
            Action<byte[]> put = delegate(byte[] pk)
            {
                if (sent.Count < 16)
                {
                    int o2 = 12; if ((pk[0] & 0x10) != 0) o2 += 4 + 4 * ((pk[o2 + 2] << 8) | pk[o2 + 3]);
                    int nt = pk[o2] & 0x1f;
                    sent.Add("nal " + nt + (nt == 28 ? "/" + (pk[o2 + 1] & 0x1f) : "") + " len " + pk.Length + ((pk[0] & 0x10) != 0 ? " ext" : "") + ((pk[1] & 0x80) != 0 ? " M" : ""));
                    if (sent.Count == 16 && log != null) log.Line("# swap CAM " + cam + ": first packets sent: " + string.Join("; ", sent.ToArray()));
                }
                sink(pk); stBytes += pk.Length;
            };
            if (log != null) log.Line("# swap CAM " + cam + ": SDP sps " + (rc.Sps == null ? "-" : BitConverter.ToString(rc.Sps)) + " pps " + (rc.Pps == null ? "-" : BitConverter.ToString(rc.Pps)));
            while (true)
            {
                int ch; byte[] d = rc.ReadInterleaved(out ch);
                if (d == null) break;
                if (ch != rc.RtpChannel || d.Length < 13) continue;
                if ((d[0] >> 6) != 2) continue;
                int cc = d[0] & 0x0f, o = 12 + 4 * cc;
                if ((d[0] & 0x10) != 0) { if (d.Length < o + 4) continue; o += 4 + 4 * ((d[o + 2] << 8) | d[o + 3]); }
                if ((d[0] & 0x20) != 0 && d.Length > o) { int pad = d[d.Length - 1]; if (pad < d.Length - o) { /* padding stripped below */ } }
                int end = d.Length; if ((d[0] & 0x20) != 0) end -= d[d.Length - 1];
                if (end <= o) continue;
                bool marker = (d[1] & 0x80) != 0;
                uint ts = (uint)((d[4] << 24) | (d[5] << 16) | (d[6] << 8) | d[7]);
                int nal = d[o] & 0x1f;
                if (nal == 7 && size == "?" && end - o > 4) { byte[] sp = new byte[end - o]; Buffer.BlockCopy(d, o, sp, 0, sp.Length); size = SpsSize(sp); }
                bool newFrame = !havePkt || ts != curTs;
                if (newFrame)
                {
                    // wait for a picture that can be decoded: parameter sets (7), IDR (5), STAP-A (24) or the start of a fragmented IDR
                    bool key = nal == 7 || nal == 5 || nal == 24 || (nal == 28 && end > o + 1 && (d[o + 1] & 0x1f) == 5);
                    if (!started)
                    {
                        if (!key) continue;
                        started = true;
                        inject = nal != 7 && nal != 24;   // the camera does not send the parameter sets in-band: take them from the SDP
                    }
                    curTs = ts; havePkt = true; frames++; stFrames++;
                    DateTime now = DateTime.UtcNow; double gap = (now - lastFrame).TotalSeconds; if (stFrames > 1 && gap > maxGap) maxGap = gap; lastFrame = now;
                    if ((now - stT).TotalSeconds >= 10)
                    {
                        double sec = (now - stT).TotalSeconds;
                        string msg = "live swap CAM " + cam + ": " + size + ", " + (stFrames / sec).ToString("0.0") + " fps, " + (stBytes * 8 / sec / 1000).ToString("0") + " kbit/s, longest gap " + (maxGap * 1000).ToString("0") + " ms";
                        say(msg); if (log != null) log.Line("# " + msg);
                        stT = now; stFrames = 0; stBytes = 0; maxGap = 0;
                    }
                    // like the NX510: every frame starts with an access unit delimiter carrying the header extension
                    byte[] aud = new byte[] { 0x09, 0x30 };
                    put(Packet(true, false, 98, ref seq, ts, ssrc, cam, aud, 0, 2));
                    if (inject)
                    {
                        inject = false;
                        if (rc.Sps != null) put(Packet(false, false, 98, ref seq, ts, ssrc, cam, rc.Sps, 0, rc.Sps.Length));
                        if (rc.Pps != null) put(Packet(false, false, 98, ref seq, ts, ssrc, cam, rc.Pps, 0, rc.Pps.Length));
                    }
                }
                else if (!started) continue;
                put(Packet(false, marker, 98, ref seq, ts, ssrc, cam, d, o, end - o));
                pkts++;
                if (log != null && frames == 1 && pkts == 1) log.Line("# swap CAM " + cam + ": first frame sent");
            }
            if (log != null) log.Line("# swap CAM " + cam + ": " + frames + " frames, " + pkts + " packets in " + (int)(DateTime.UtcNow - t0).TotalSeconds + " s");
        }

        // "WxH profile N" of an H.264 SPS NAL (with its NAL header byte); "?" if it cannot be read
        static string SpsSize(byte[] nal)
        {
            try
            {
                List<byte> r = new List<byte>();
                for (int i = 1; i < nal.Length; i++) { if (i + 2 < nal.Length && nal[i] == 0 && nal[i + 1] == 0 && nal[i + 2] == 3) { r.Add(0); r.Add(0); i += 2; } else r.Add(nal[i]); }
                byte[] b = r.ToArray(); int p = 0;
                Func<int, int> u = delegate(int n) { int v = 0; for (int k = 0; k < n; k++) { v = (v << 1) | ((b[p >> 3] >> (7 - (p & 7))) & 1); p++; } return v; };
                Func<int> ue = delegate() { int z = 0; while (u(1) == 0) z++; return (1 << z) - 1 + (z > 0 ? u(z) : 0); };
                Func<int> se = delegate() { int k = ue(); return (k & 1) != 0 ? (k + 1) / 2 : -(k / 2); };
                int prof = u(8); u(8); u(8); ue();
                if (prof == 100 || prof == 110 || prof == 122 || prof == 244 || prof == 44 || prof == 83 || prof == 86 || prof == 118 || prof == 128)
                {
                    int c = ue(); if (c == 3) u(1); ue(); ue(); u(1);
                    if (u(1) != 0) for (int i = 0; i < (c != 3 ? 8 : 12); i++) if (u(1) != 0) { int sz = i < 6 ? 16 : 64, last = 8, next = 8; for (int j = 0; j < sz; j++) { if (next != 0) next = (last + se() + 256) % 256; last = next == 0 ? last : next; } }
                }
                ue(); int poc = ue();
                if (poc == 0) ue(); else if (poc == 1) { u(1); se(); se(); int n = ue(); for (int i = 0; i < n; i++) se(); }
                ue(); u(1); int w = ue() + 1, h = ue() + 1, fm = u(1);
                if (fm == 0) u(1);
                u(1); int L = 0, R = 0, T = 0, B = 0;
                if (u(1) != 0) { L = ue(); R = ue(); T = ue(); B = ue(); }
                int width = w * 16 - 2 * (L + R), height = (2 - fm) * h * 16 - 2 * (T + B) * (2 - fm);
                return width + "x" + height + " profile " + prof;
            }
            catch (Exception) { return "?"; }
        }

        // one RTP packet in the NX510 layout; withExt = header extension (profile 0, 7 words): camera, constant, unix time
        static byte[] Packet(bool withExt, bool marker, int pt, ref ushort seq, uint ts, uint ssrc, int cam, byte[] pl, int off, int len)
        {
            int ext = withExt ? 32 : 0;
            byte[] p = new byte[12 + ext + len];
            p[0] = (byte)(0x80 | (withExt ? 0x10 : 0));
            p[1] = (byte)((marker ? 0x80 : 0) | pt);
            p[2] = (byte)(seq >> 8); p[3] = (byte)seq; seq++;
            p[4] = (byte)(ts >> 24); p[5] = (byte)(ts >> 16); p[6] = (byte)(ts >> 8); p[7] = (byte)ts;
            p[8] = (byte)(ssrc >> 24); p[9] = (byte)(ssrc >> 16); p[10] = (byte)(ssrc >> 8); p[11] = (byte)ssrc;
            int o = 12;
            if (withExt)
            {
                uint unix = (uint)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                byte[] e = new byte[] {
                    0x00, 0x00, 0x00, 0x07,
                    0x00, 0x04, 0x00, 0x08, (byte)(cam >> 8), (byte)cam, 0x00, 0x00,
                    0x00, 0x0d, 0x00, 0x08, 0x00, 0x01, 0x00, 0x00,
                    0x00, 0x07, 0x00, 0x0c, (byte)(unix >> 24), (byte)(unix >> 16), (byte)(unix >> 8), (byte)unix, 0x00, 0x07, 0x00, 0x00 };
                Buffer.BlockCopy(e, 0, p, o, e.Length); o += e.Length;
            }
            Buffer.BlockCopy(pl, off, p, o, len);
            return p;
        }

        static void Part(Stream s, byte[] rtp)
        {
            byte[] h = Encoding.ASCII.GetBytes("Content-type: application/octet-stream\r\nContent-Length: " + rtp.Length + "\r\n\r\n");
            byte[] t = Encoding.ASCII.GetBytes("\r\n" + Boundary + "\r\n");
            byte[] all = new byte[h.Length + rtp.Length + t.Length];
            Buffer.BlockCopy(h, 0, all, 0, h.Length); Buffer.BlockCopy(rtp, 0, all, h.Length, rtp.Length); Buffer.BlockCopy(t, 0, all, h.Length + rtp.Length, t.Length);
            s.Write(all, 0, all.Length); s.Flush();
        }

        static void Send(Stream s, string text) { byte[] b = Encoding.ASCII.GetBytes(text); s.Write(b, 0, b.Length); s.Flush(); }
    }

    /// <summary>Minimal RTSP client: DESCRIBE / SETUP (TCP interleaved) / PLAY, Basic and Digest login, one video track.</summary>
    sealed class RtspClient : IDisposable
    {
        readonly string url, user, pass; TcpClient tcp; Stream ns;
        byte[] buf = new byte[65536]; int bp, bl;
        int cseq; string session, control, baseUrl; readonly List<string> challenges = new List<string>();
        readonly object wl = new object(); Timer keep; volatile bool closed;
        public string Codec = ""; public int PayloadType = 96, RtpChannel; public byte[] Sps, Pps; string trackInfo = "";

        public RtspClient(string u)
        {
            Uri uri = new Uri(u);
            string ui = uri.UserInfo; int i = ui.IndexOf(':');
            user = i >= 0 ? Uri.UnescapeDataString(ui.Substring(0, i)) : Uri.UnescapeDataString(ui);
            pass = i >= 0 ? Uri.UnescapeDataString(ui.Substring(i + 1)) : "";
            url = uri.GetLeftPart(UriPartial.Path) + uri.Query;
            url = uri.Scheme + "://" + uri.Host + (uri.Port > 0 ? ":" + uri.Port : "") + uri.PathAndQuery;
            tcp = new TcpClient(); tcp.ReceiveTimeout = 20000; tcp.SendTimeout = 10000;
            tcp.Connect(uri.Host, uri.Port > 0 ? uri.Port : 554);
            ns = tcp.GetStream();
        }

        public string Describe() { return trackInfo; }

        public void Open()
        {
            string body;
            string st = Rpc("DESCRIBE", url, "Accept: application/sdp\r\n", out body);
            if (!st.StartsWith("200")) throw new Exception("DESCRIBE: " + st);
            ParseSdp(body);
            if (control == null) throw new Exception("no video track in the stream");
            st = Rpc("SETUP", control, "Transport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n", out body);
            if (!st.StartsWith("200")) throw new Exception("SETUP: " + st);
            st = Rpc("PLAY", url, "Range: npt=0.000-\r\n", out body);
            if (!st.StartsWith("200")) throw new Exception("PLAY: " + st);
            keep = new Timer(delegate { try { lock (wl) { Write("OPTIONS " + url + " RTSP/1.0\r\nCSeq: " + (++cseq) + "\r\n" + (session != null ? "Session: " + session + "\r\n" : "") + Auth("OPTIONS", url) + "\r\n"); } } catch { } }, null, 20000, 20000);
        }

        void ParseSdp(string sdp)
        {
            string[] lines = sdp.Replace("\r", "").Split('\n');
            bool video = false, got = false;
            foreach (string l in lines)
            {
                if (l.StartsWith("m=")) { if (got) break; video = l.StartsWith("m=video"); if (video) { Match mm = Regex.Match(l, @"^m=video\s+\d+\s+\S+\s+(\d+)"); if (mm.Success) PayloadType = int.Parse(mm.Groups[1].Value); got = true; control = baseUrl ?? url; } continue; }
                if (!video) continue;
                if (l.StartsWith("a=control:")) { string c = l.Substring(10).Trim(); control = c.StartsWith("rtsp://") ? c : (c == "*" ? (baseUrl ?? url) : (baseUrl ?? url).TrimEnd('/') + "/" + c); }
                else if (l.StartsWith("a=rtpmap:")) { Match mm = Regex.Match(l, @"a=rtpmap:(\d+)\s+([A-Za-z0-9]+)/(\d+)"); if (mm.Success && int.Parse(mm.Groups[1].Value) == PayloadType) Codec = mm.Groups[2].Value.ToUpperInvariant(); }
                else if (l.StartsWith("a=fmtp:")) { Match mm = Regex.Match(l, @"sprop-parameter-sets=([^;\s]+)"); if (mm.Success) { string[] ps = mm.Groups[1].Value.Split(','); try { if (ps.Length > 0) Sps = Convert.FromBase64String(ps[0]); if (ps.Length > 1) Pps = Convert.FromBase64String(ps[1]); } catch { } } }
            }
            trackInfo = Codec + " pt " + PayloadType;
        }

        string Auth(string method, string uri)
        {
            if (challenges.Count == 0 || user.Length == 0) return "";
            string dig = null; foreach (string c in challenges) if (c.StartsWith("Digest", StringComparison.OrdinalIgnoreCase)) dig = c;
            if (dig != null)
            {
                string realm = Param(dig, "realm"), nonce = Param(dig, "nonce");
                string ha1 = Md5(user + ":" + realm + ":" + pass), ha2 = Md5(method + ":" + uri);
                string resp = Md5(ha1 + ":" + nonce + ":" + ha2);
                return "Authorization: Digest username=\"" + user + "\", realm=\"" + realm + "\", nonce=\"" + nonce + "\", uri=\"" + uri + "\", response=\"" + resp + "\"\r\n";
            }
            return "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass)) + "\r\n";
        }

        static string Param(string h, string n) { Match m = Regex.Match(h, n + "=\"([^\"]*)\""); return m.Success ? m.Groups[1].Value : ""; }
        static string Md5(string s) { using (MD5 m = MD5.Create()) { StringBuilder sb = new StringBuilder(); foreach (byte b in m.ComputeHash(Encoding.UTF8.GetBytes(s))) sb.Append(b.ToString("x2")); return sb.ToString(); } }

        void Write(string s) { byte[] b = Encoding.ASCII.GetBytes(s); ns.Write(b, 0, b.Length); ns.Flush(); }

        string Rpc(string method, string uri, string hdrs, out string body)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                lock (wl) Write(method + " " + uri + " RTSP/1.0\r\nCSeq: " + (++cseq) + "\r\nUser-Agent: IproNvrServer\r\n" + (session != null ? "Session: " + session + "\r\n" : "") + Auth(method, uri) + hdrs + "\r\n");
                Dictionary<string, string> h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                List<string> www = new List<string>();
                string status = ReadResponse(h, www, out body);
                if (status.StartsWith("401") && attempt == 0 && www.Count > 0) { challenges.Clear(); challenges.AddRange(www); continue; }
                string v;
                if (h.TryGetValue("Session", out v)) { int i = v.IndexOf(';'); session = (i >= 0 ? v.Substring(0, i) : v).Trim(); }
                if (h.TryGetValue("Content-Base", out v) && method == "DESCRIBE") baseUrl = v.Trim().TrimEnd('/');
                if (method == "SETUP" && h.TryGetValue("Transport", out v)) { Match mm = Regex.Match(v, @"interleaved=(\d+)"); if (mm.Success) RtpChannel = int.Parse(mm.Groups[1].Value); }
                return status;
            }
            body = ""; return "401 unauthorized";
        }

        // status line (without "RTSP/1.0 "), headers; consumes the body
        string ReadResponse(Dictionary<string, string> h, List<string> www, out string body)
        {
            string line = ReadLine();
            while (line.Length == 0) line = ReadLine();
            string status = line.StartsWith("RTSP/") ? line.Substring(line.IndexOf(' ') + 1) : line;
            int cl = 0;
            while ((line = ReadLine()).Length > 0)
            {
                int i = line.IndexOf(':'); if (i <= 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                if (k.Equals("WWW-Authenticate", StringComparison.OrdinalIgnoreCase)) www.Add(v);
                h[k] = v;
                if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(v, out cl);
            }
            body = "";
            if (cl > 0) { byte[] b = new byte[cl]; for (int i = 0; i < cl; i++) b[i] = (byte)ReadByte(); body = Encoding.UTF8.GetString(b); }
            return status;
        }

        int ReadByte()
        {
            if (bp >= bl) { bl = ns.Read(buf, 0, buf.Length); bp = 0; if (bl <= 0) throw new EndOfStreamException("RTSP connection closed"); }
            return buf[bp++];
        }

        string ReadLine()
        {
            StringBuilder sb = new StringBuilder();
            while (true) { int c = ReadByte(); if (c == '\n') break; if (c != '\r') sb.Append((char)c); if (sb.Length > 16384) throw new IOException("RTSP line too long"); }
            return sb.ToString();
        }

        /// <summary>Next interleaved packet (channel + data); answers to keep-alives are skipped. null = connection closed.</summary>
        public byte[] ReadInterleaved(out int channel)
        {
            channel = -1;
            try
            {
                while (!closed)
                {
                    int c = ReadByte();
                    if (c == '$')
                    {
                        channel = ReadByte(); int len = (ReadByte() << 8) | ReadByte();
                        byte[] d = new byte[len];
                        for (int i = 0; i < len; i++)
                        {
                            if (bp >= bl) { bl = ns.Read(buf, 0, buf.Length); bp = 0; if (bl <= 0) throw new EndOfStreamException(); }
                            int n = Math.Min(len - i, bl - bp); Buffer.BlockCopy(buf, bp, d, i, n); bp += n; i += n - 1;
                        }
                        return d;
                    }
                    // an RTSP response to OPTIONS: skip it
                    StringBuilder sb = new StringBuilder(); sb.Append((char)c);
                    string first = sb + ReadLine();
                    int cl = 0; string line;
                    while ((line = ReadLine()).Length > 0) { Match m = Regex.Match(line, @"^Content-Length:\s*(\d+)", RegexOptions.IgnoreCase); if (m.Success) cl = int.Parse(m.Groups[1].Value); }
                    for (int i = 0; i < cl; i++) ReadByte();
                }
            }
            catch (Exception) { if (!closed) return null; }
            return null;
        }

        public void Dispose()
        {
            closed = true;
            try { if (keep != null) keep.Dispose(); } catch { }
            try { lock (wl) { if (session != null) Write("TEARDOWN " + url + " RTSP/1.0\r\nCSeq: " + (++cseq) + "\r\nSession: " + session + "\r\n" + Auth("TEARDOWN", url) + "\r\n"); } } catch { }
            try { tcp.Close(); } catch { }
        }
    }
}
