using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace IproNvrServer
{
    /// <summary>
    /// ASM300 proxy driven by the NVRs registered in this server. Every i-PRO NVR that has an "ASM300 proxy address"
    /// (nvr.asm_listen, set on the admin page) gets a TLS proxy: ASM300 connects to that address as if it were the NVR,
    /// the server forwards to the real NVR (host and HTTPS port from the NVR record). Changes made on the admin page are
    /// picked up within about 15 seconds.
    /// </summary>
    public class AsmProxyHost
    {
        readonly Store store; readonly ServerConfig cfg; readonly MediaMtxRelay relay;
        readonly List<AsmProbe.TlsProxy> proxies = new List<AsmProbe.TlsProxy>();
        X509Certificate2 cert; string signature = ""; Timer timer; bool stopped;
        readonly object lk = new object();

        public AsmProxyHost(Store s, ServerConfig c, MediaMtxRelay r) { store = s; cfg = c; relay = r; }

        public void Start()
        {
            if (!cfg.AsmProxy) { Log.Write("ASM300 proxy: switched off (server.json: AsmProxy=false)."); return; }
            Reload();
            timer = new Timer(delegate { try { Reload(); } catch (Exception ex) { Log.Write("ASM300 proxy: " + ex.Message); } }, null, 15000, 15000);
        }

        sealed class Route { public string Name, Listen, Nvr, Host; public int Plain, Port; }

        List<Route> Routes()
        {
            var list = new List<Route>();
            foreach (Row r in store.List(Schema.ByRoute("nvrs")))
            {
                string listen = Str(r, "asm_listen").Trim();
                if (listen.Length == 0) continue;
                if (!string.Equals(Str(r, "brand"), "ipro", StringComparison.OrdinalIgnoreCase) && Str(r, "brand").Length > 0) continue;   // i-PRO / Panasonic only
                string host = Str(r, "host").Trim();
                if (host.Length == 0) continue;
                // The NVR record holds the API port. https: that is the TLS port, plain HTTP is then assumed on 80;
                // otherwise it is the plain HTTP port and TLS goes to 443.
                int port = 443, plain = 80, rp;
                if (!int.TryParse(Str(r, "port"), out rp) || rp <= 0) rp = 80;
                if (Str(r, "use_https") == "1") port = rp; else plain = rp;
                list.Add(new Route { Name = Str(r, "name"), Listen = listen, Nvr = host + ":" + port, Plain = plain, Host = host, Port = rp });
            }
            return list;
        }

        // RTSP URL of the relay's substream for camera <cam> of this NVR; null = leave the live view to the NVR
        string SwapUrl(Route r, int cam)
        {
            if (!cfg.AsmSwapCams.Contains(cam)) return null;
            if (relay == null || !relay.Running) { SwapWhy(cam, "the relay (MediaMTX) is not running"); return null; }
            string path = MediaMtxRelay.PathName(r.Host, r.Port, cam, false);
            if (!relay.HasPath(path)) { SwapWhy(cam, "the relay has no substream path " + path + " (camera " + cam + " of " + r.Host + ":" + r.Port + " is not registered in the relay)"); return null; }
            return "rtsp://" + Uri.EscapeDataString(relay.ViewUser ?? "") + ":" + Uri.EscapeDataString(relay.ViewPass ?? "") + "@127.0.0.1:" + relay.RtspPort + "/" + path;
        }

        readonly Dictionary<string, DateTime> whyAt = new Dictionary<string, DateTime>();
        // says why a camera of AsmSwapCams is still taken from the NVR (at most once a minute per reason)
        void SwapWhy(int cam, string why)
        {
            string k = cam + why; DateTime t;
            lock (whyAt) { if (whyAt.TryGetValue(k, out t) && (DateTime.UtcNow - t).TotalSeconds < 60) return; whyAt[k] = DateTime.UtcNow; }
            Log.Write("ASM300 proxy: live swap CAM " + cam + " not used: " + why + " - the NVR stream is used");
        }

        static string Str(Row r, string k) { object o; return r.TryGetValue(k, out o) && o != null ? Convert.ToString(o) : ""; }

        void Reload()
        {
            lock (lk)
            {
                if (stopped) return;
                List<Route> routes = Routes();
                var sb = new StringBuilder();
                foreach (Route r in routes) sb.Append(r.Listen).Append('>').Append(r.Nvr).Append('/').Append(r.Plain).Append(';');
                sb.Append(cfg.AsmProxyLog ? "log" : "nolog").Append(";swap=").Append(string.Join(",", cfg.AsmSwapCams.ConvertAll(delegate(int i) { return i.ToString(); }).ToArray()));
                if (sb.ToString() == signature) return;
                signature = sb.ToString();
                foreach (var p in proxies) p.Stop();
                proxies.Clear();
                if (routes.Count == 0) return;

                string dir = Path.Combine(cfg.DataDir, "asmproxy");
                if (cert == null)
                {
                    try { cert = AsmProbe.ProxyCerts.LoadOrCreate(dir, cfg.AsmProxyCertNames); }
                    catch (Exception ex) { Log.Write("ASM300 proxy: certificate could not be created: " + ex.Message); return; }
                }
                Log.Write("ASM300 proxy: live swap " + (cfg.AsmSwapCams != null && cfg.AsmSwapCams.Count > 0 ? "on for CAM " + string.Join(", ", cfg.AsmSwapCams.ConvertAll(delegate(int i) { return i.ToString(); }).ToArray()) + " (live view from the relay substream)" : "off (\"AsmSwapCams\" is empty or missing in server.json)"));
                Log.Write("ASM300 proxy: install the CA certificate on every ASM300 PC (Trusted Root Certification Authorities). Download: http://<this server>:" + cfg.Port + "/asm-ca.cer  (file: " + AsmProbe.ProxyCerts.CaFile(dir) + ")");
                foreach (Route r in routes)
                {
                    try
                    {
                        var p = new AsmProbe.TlsProxy(r.Listen, r.Nvr, r.Plain, cfg.AsmProxyLog ? Path.Combine(dir, "logs") : null, false, cfg.AsmProxyLogMaxMb,
                            cert, delegate(string s) { Log.Write("ASM300 proxy: " + s); });
                        if (cfg.AsmSwapCams != null && cfg.AsmSwapCams.Count > 0)
                        {
                            Route rt = r;
                            p.Swap = delegate(int cam, string comp) { return SwapUrl(rt, cam); };
                        }
                        p.Start();
                        proxies.Add(p);
                        Log.Write("ASM300 proxy started: " + p.Name + (string.IsNullOrEmpty(r.Name) ? "" : "  (" + r.Name + ")") + (cfg.AsmProxyLog ? "  [logging to " + Path.Combine(dir, "logs") + "]" : ""));
                    }
                    catch (Exception ex) { Log.Write("ASM300 proxy " + r.Listen + " -> " + r.Nvr + " could not start: " + ex.Message + " (address in use, or not an IP of this PC?)"); }
                }
            }
        }

        public void Stop()
        {
            lock (lk) { stopped = true; if (timer != null) timer.Dispose(); foreach (var p in proxies) p.Stop(); proxies.Clear(); }
        }
    }
}
