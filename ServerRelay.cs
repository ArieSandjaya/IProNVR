using System;
using System.Collections.Generic;

namespace IproNvrTool
{
    /// <summary>Relay RTSP di IPRO NVR Server (MediaMTX): server menarik kamera satu kali dan membagikannya ke semua client, sehingga kamera/NVR tidak
    /// terbebani koneksi ganda. Info (port + login baca-saja) diambil dari server setelah sinkron; nama path dihitung sama dengan server.</summary>
    public static class ServerRelay
    {
        static volatile bool ready;
        static int port;
        static string user = "", pass = "";
        static string host = "";
        static string apiHost = "";   // host relay dari server (RelayHost di server.json), kosong = host server
        static int lastTick;

        public static bool Ready { get { return ready; } }
        public static string Status = "not checked yet";

        /// <summary>Dipanggil ServerLink setelah sinkron (dibatasi sekali per 30 dtk).</summary>
        public static void Refresh(Func<string, object> get) { Refresh(get, false); }

        public static void Refresh(Func<string, object> get, bool force)
        {
            if (!force && unchecked(Environment.TickCount - lastTick) < 30000 && lastTick != 0) return;
            lastTick = Environment.TickCount;
            bool was = ready;
            try
            {
                var d = get("/api/relay") as Dictionary<string, object>;
                if (d == null) { ready = false; Status = "server did not respond"; return; }
                bool en = d.ContainsKey("enabled") && Convert.ToBoolean(d["enabled"]);
                if (!en) { ready = false; Status = d.ContainsKey("status") ? Convert.ToString(d["status"]) : "relay is not enabled"; return; }
                port = Convert.ToInt32(d["port"]);
                user = Convert.ToString(d["user"]); pass = Convert.ToString(d["pass"]);
                host = new Uri(ServerLink.NormalizeUrl(AppSettings.Current.ServerUrl)).Host;
                apiHost = d.ContainsKey("host") ? (Convert.ToString(d["host"]) ?? "").Trim() : "";
                string h; int p;
                Endpoint(out h, out p);
                ready = p > 0 && user.Length > 0 && h.Length > 0;
                Status = ready ? "relay active (" + h + ":" + p + ", " + Convert.ToString(d["paths"]) + " paths)" : "relay info incomplete";
            }
            catch (Exception ex)
            {
                ready = false;
                string st = "failed: " + ex.Message;
                // logged once per distinct error: "ready" never changes when the relay fails from the start, so nothing else records it
                if (st != Status) Log.Write("Relay check failed (Server address \"" + AppSettings.Current.ServerUrl + "\"): " + ex);
                Status = st;
            }
            if (ready != was)
            {
                Log.Write("Relay " + (ready ? "became available" : "became unavailable") + ": " + Status);
                // streams that were opened directly while the relay was unknown are reopened so they pick up the relay
                if (ready && AppSettings.Current.UseRelay) { try { Db.RaiseChanged(); } catch { } }
            }
        }

        static int lazyTick;
        static volatile bool lazyBusy;

        /// <summary>Called when a live stream is planned: if the relay is wanted but its info is not loaded yet, fetch it in the background (once per 10 s).</summary>
        public static void Ensure()
        {
            if (ready || lazyBusy || !AppSettings.Current.UseRelay || !ServerLink.Enabled) return;
            if (lazyTick != 0 && unchecked(Environment.TickCount - lazyTick) < 10000) return;
            lazyTick = Environment.TickCount; lazyBusy = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { ServerLink.RefreshRelayNow(); } catch { } finally { lazyBusy = false; } });
        }

        /// <summary>Alamat relay yang dipakai: isian di Setup (host / host:port / rtsp://host:port) > RelayHost dari server > host server.</summary>
        static void Endpoint(out string h, out int p)
        {
            h = host;
            p = port;
            Override(apiHost, ref h, ref p);
            Override(AppSettings.Current.RelayAddress, ref h, ref p);
        }

        /// <summary>Apply "host", "host:port" or "rtsp://host:port" on top of h/p. False when the text cannot be read (h/p unchanged).</summary>
        static bool Override(string text, ref string h, ref int p)
        {
            string o = (text ?? "").Trim().TrimEnd('/', '.', ',', ';', ':');
            if (o.Length == 0) return true;
            if (o.IndexOf("://", StringComparison.Ordinal) < 0) o = "rtsp://" + o;
            Uri uri;
            if (!Uri.TryCreate(o, UriKind.Absolute, out uri) || uri.Host.Length == 0) return false;
            h = uri.Host;
            if (!uri.IsDefaultPort && uri.Port > 0) p = uri.Port;
            return true;
        }

        /// <summary>True when the URL points to the relay (same host:port as the relay endpoint, path "/n...").</summary>
        public static bool IsRelayUrl(string url)
        {
            if (!ready || string.IsNullOrEmpty(url)) return false;
            try
            {
                string h; int p;
                Endpoint(out h, out p);
                var u = new Uri(url);
                return string.Equals(u.Host, h, StringComparison.OrdinalIgnoreCase) && u.Port == p && u.AbsolutePath.StartsWith("/n", StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>Full diagnosis for the Setup "Test relay" button: fetches the relay info now, then checks that the relay port can be reached from this PC.</summary>
        public static string Diagnose()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Option 'Live via relay server' is " + (AppSettings.Current.UseRelay ? "ON" : "OFF (tick it in Setup > Default screen > Decode & stream)") + ".");
            if (!ServerLink.Enabled) { sb.AppendLine("Server mode is not active: tick 'Use server' and fill in 'Server address' (Setup > System)."); return sb.ToString(); }
            string web = ServerLink.NormalizeUrl(AppSettings.Current.ServerUrl);
            sb.AppendLine("Server address used: " + (web ?? "(not valid: \"" + AppSettings.Current.ServerUrl + "\")"));
            ServerLink.RefreshRelayNow();
            sb.AppendLine("Server answer: " + Status);
            string th = ""; int tp = 0;
            if (!Override(AppSettings.Current.RelayAddress, ref th, ref tp))
                sb.AppendLine("'MediaMTX relay address' \"" + AppSettings.Current.RelayAddress + "\" is not valid and is ignored. Leave it empty, or use IP or IP:8554.");
            if (!ready) return sb.ToString();
            string h; int p;
            Endpoint(out h, out p);
            sb.AppendLine("Relay address used: " + h + ":" + p);
            if (web != null && new Uri(web).Port == p)
                sb.AppendLine("Warning: " + p + " is the server web port; the relay normally listens on 8554. Check 'MediaMTX relay address'.");
            try
            {
                using (var c = new System.Net.Sockets.TcpClient())
                {
                    var ar = c.BeginConnect(h, p, null, null);
                    if (ar.AsyncWaitHandle.WaitOne(3000) && c.Connected) { c.EndConnect(ar); sb.AppendLine("Port reachable from this PC: yes. Live will use the relay after the streams are reopened."); }
                    else sb.AppendLine("Port reachable from this PC: NO. Fill in 'MediaMTX relay address' with an address this PC can reach, or allow inbound TCP " + p + " in Windows Firewall on the server.");
                }
            }
            catch (Exception ex) { sb.AppendLine("Port reachable from this PC: NO (" + ex.Message + ")."); }
            return sb.ToString();
        }

        public static string PathName(string nvrHost, int nvrPort, int channel, bool main)
        {
            return "n" + System.Text.RegularExpressions.Regex.Replace((nvrHost ?? "").Trim().ToLowerInvariant(), "[^a-z0-9]", "-") + "-" + nvrPort + "-" + channel + (main ? "_m" : "_s");
        }

        public static string Url(NvrRecord nvr, int channel, bool main)
        {
            if (!ready || nvr == null) return null;
            string h; int p;
            Endpoint(out h, out p);
            return "rtsp://" + Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(pass) + "@" + h + ":" + p + "/" + PathName(nvr.Host, nvr.Port, channel, main);
        }
    }
}
