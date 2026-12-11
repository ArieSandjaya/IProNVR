using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography.X509Certificates;

namespace IproNvrServer
{
    /// <summary>One route of the ASM300 proxy: ASM300 connects to Listen as if it were the NVR; traffic goes to Nvr.</summary>
    public class AsmProxyRoute
    {
        public string Name = "";
        public string Listen = "0.0.0.0:443";   // use one IP alias per NVR when several NVRs share this server (ASM300 connects by IP)
        public string Nvr = "";                 // real NVR, "ip:port" (port defaults to 443)
    }

    /// <summary>Runs the TLS proxies configured in server.json ("AsmProxy": [ {Name, Listen, Nvr}, ... ]).</summary>
    public class AsmProxyHost
    {
        readonly ServerConfig cfg;
        readonly List<AsmProbe.TlsProxy> proxies = new List<AsmProbe.TlsProxy>();
        public AsmProxyHost(ServerConfig c) { cfg = c; }

        public void Start()
        {
            if (cfg.AsmProxy == null || cfg.AsmProxy.Count == 0) return;
            string dir = Path.Combine(cfg.DataDir, "asmproxy");
            X509Certificate2 cert;
            try { cert = AsmProbe.TlsProxy.LoadOrCreateCert(Path.Combine(dir, "asmproxy.pfx")); }
            catch (Exception ex) { Log.Write("ASM300 proxy: certificate could not be created: " + ex.Message); return; }
            foreach (AsmProxyRoute r in cfg.AsmProxy)
            {
                if (r == null || string.IsNullOrWhiteSpace(r.Nvr)) continue;
                try
                {
                    var p = new AsmProbe.TlsProxy(string.IsNullOrWhiteSpace(r.Listen) ? "0.0.0.0:443" : r.Listen, r.Nvr,
                        cfg.AsmProxyLog ? Path.Combine(dir, "logs") : null, false, cfg.AsmProxyLogMaxMb,
                        cert, delegate(string s) { Log.Write("ASM300 proxy: " + s); });
                    p.Start();
                    proxies.Add(p);
                    Log.Write("ASM300 proxy started: " + p.Name + (string.IsNullOrEmpty(r.Name) ? "" : "  (" + r.Name + ")") + (cfg.AsmProxyLog ? "  [logging to " + Path.Combine(dir, "logs") + "]" : ""));
                }
                catch (Exception ex) { Log.Write("ASM300 proxy " + r.Listen + " -> " + r.Nvr + " could not start: " + ex.Message + " (address in use or not on this PC?)"); }
            }
        }

        public void Stop() { foreach (var p in proxies) p.Stop(); proxies.Clear(); }
    }
}
