// Shared by Tools/AsmProbe (console tool) and Server/IproNvrServer (runs inside the service).
// A TLS proxy between ASM300 and an i-PRO / Panasonic NVR: ASM300 connects to this proxy as if it were the NVR,
// the proxy connects to the real NVR and copies the traffic both ways. Optionally the readable (decrypted) messages
// are written to a log folder. Video (UDP) does not pass through here.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace AsmProbe
{
    public sealed class TlsProxy
    {
        readonly string listen, nvrHost, outDir; readonly int nvrPort, plainPort; readonly bool raw, logOn; readonly long maxLogBytes;
        readonly X509Certificate2 cert; readonly Action<string> say;
        TcpListener l; Thread th; volatile bool stop; int connNo;
        /// <summary>Optional: replaces the live video of some cameras (see LiveSwap). null = everything goes to the NVR.</summary>
        public SwapResolver Swap;
        public string Name { get { return listen + " -> " + nvrHost + ":" + nvrPort + (plainPort > 0 ? " (plain HTTP -> " + nvrHost + ":" + plainPort + ")" : ""); } }

        /// <param name="outDir">log folder; null = no logging of the traffic</param>
        /// <param name="plainPort">port on the NVR for plain-HTTP connections (ASM300 uses plain HTTP unless the port is 443); 0 = refuse plain HTTP</param>
        public TlsProxy(string listen, string nvr, int plainPort, string outDir, bool raw, long maxLogMb, X509Certificate2 cert, Action<string> say)
        {
            this.plainPort = plainPort;
            this.listen = listen; this.outDir = outDir; this.raw = raw; this.cert = cert; this.say = say ?? delegate { };
            logOn = outDir != null; maxLogBytes = Math.Max(10, maxLogMb) * 1024L * 1024L;
            int p = 443; Split(nvr, out nvrHost, ref p); nvrPort = p;
        }

        public static void Split(string s, out string host, ref int port)
        {
            int i = s.LastIndexOf(':');
            int pp;
            if (i > 0 && int.TryParse(s.Substring(i + 1), out pp)) { host = s.Substring(0, i); port = pp; } else host = s;
        }

        public void Start()
        {
            string lh; int lp = 443;
            Split(listen, out lh, ref lp);
            if (logOn) Directory.CreateDirectory(outDir);
            l = new TcpListener(lh == "0.0.0.0" || lh == "*" || lh == "" ? IPAddress.Any : IPAddress.Parse(lh), lp);
            l.Start();
            th = new Thread(AcceptLoop); th.IsBackground = true; th.Start();
        }

        public void Stop() { stop = true; try { if (l != null) l.Stop(); } catch { } }

        void AcceptLoop()
        {
            while (!stop)
            {
                TcpClient c;
                try { c = l.AcceptTcpClient(); } catch { break; }
                int n = Interlocked.Increment(ref connNo);
                ThreadPool.QueueUserWorkItem(delegate { Handle(c, n); });
            }
        }

        /// <summary>Certificate for the proxy, signed by a local CA (see ProxyCerts). The files live in the folder of pfxPath.</summary>
        public static X509Certificate2 LoadOrCreateCert(string pfxPath, IList<string> extraNames)
        {
            return ProxyCerts.LoadOrCreate(Path.GetDirectoryName(Path.GetFullPath(pfxPath)), extraNames);
        }

        void Handle(TcpClient client, int n)
        {
            string who = client.Client.RemoteEndPoint.ToString();
            Log log = null;
            if (logOn)
            {
                if (n % 50 == 1) Prune();
                log = new Log(Path.Combine(outDir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + n.ToString("0000") + ".log"));
            }
            TcpClient up = null; int liveTok = 0;
            try
            {
                if (log != null) log.Line("# connection " + n + " from " + who + " at " + DateTime.Now.ToString("o"));
                // TLS starts with a handshake record (0x16); anything else is plain HTTP
                byte[] first = new byte[1];
                client.Client.ReceiveTimeout = 10000;
                int got = client.Client.Receive(first, 0, 1, SocketFlags.Peek);
                client.Client.ReceiveTimeout = 0;
                if (got <= 0) return;
                if (first[0] != 0x16)
                {
                    if (plainPort <= 0) { if (log != null) log.Line("# plain HTTP refused (no plain port configured)"); say("plain HTTP connection from " + who + " refused: no HTTP port configured for this NVR"); return; }
                    if (log != null) log.Line("# plain HTTP (no TLS) -> " + nvrHost + ":" + plainPort);
                    Stream cps = client.GetStream();
                    byte[] head0 = null;
                    if (Swap != null) { head0 = ReadHead(client, cps); if (head0 != null) { liveTok = LiveSwap.Enter(who, head0); if (LiveSwap.TryServe(cps, head0, Swap, log, say, who)) return; } }
                    up = new TcpClient(); up.Connect(nvrHost, plainPort);
                    Stream ups = up.GetStream();
                    if (head0 != null) { ups.Write(head0, 0, head0.Length); if (log != null) log.Data("ASM300 -> NVR", head0, head0.Length, raw); }
                    var tp = new Thread(delegate() { Pump(cps, ups, "ASM300 -> NVR", log); });
                    tp.IsBackground = true; tp.Start();
                    Pump(ups, cps, "NVR -> ASM300", log);
                    tp.Join(3000);
                    return;
                }
                string hello = ClientHello.Describe(client.Client);
                if (log != null) log.Line("# " + hello);
                SslStream cs = new SslStream(client.GetStream(), false);
                try { cs.AuthenticateAsServer(cert, false, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false); }
                catch (Exception ex)
                {
                    string m = "TLS handshake with " + who + " failed: " + ex.GetBaseException().Message + " | " + hello;
                    if (log != null) log.Line("# " + m);
                    say(m);
                    return;
                }
                if (log != null) log.Line("# client accepted our certificate. protocol=" + cs.SslProtocol);
                byte[] head1 = null;
                if (Swap != null) { head1 = ReadHead(client, cs); if (head1 != null) { liveTok = LiveSwap.Enter(who, head1); if (LiveSwap.TryServe(cs, head1, Swap, log, say, who)) return; } }
                up = new TcpClient(); up.Connect(nvrHost, nvrPort);
                SslStream us = new SslStream(up.GetStream(), false, delegate { return true; });
                us.AuthenticateAsClient(nvrHost, null, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false);
                if (log != null)
                {
                    X509Certificate rc = us.RemoteCertificate;
                    if (rc != null) log.Line("# NVR certificate: " + rc.Subject + " | issuer " + rc.Issuer);
                    log.Line("# NVR link: protocol=" + us.SslProtocol);
                }
                if (head1 != null) { us.Write(head1, 0, head1.Length); us.Flush(); if (log != null) log.Data("ASM300 -> NVR", head1, head1.Length, raw); }
                var t = new Thread(delegate() { Pump(cs, us, "ASM300 -> NVR", log); });
                t.IsBackground = true; t.Start();
                Pump(us, cs, "NVR -> ASM300", log);
                t.Join(3000);
            }
            catch (Exception ex)
            {
                string m = "connection " + n + " (" + who + " -> " + nvrHost + ":" + nvrPort + "): " + ex.GetBaseException().Message;
                if (log != null) log.Line("# error: " + ex.GetBaseException().Message);
                say(m);
            }
            finally
            {
                LiveSwap.Leave(who, liveTok);
                try { client.Close(); } catch { }
                try { if (up != null) up.Close(); } catch { }
                if (log != null) { log.Line("# closed"); log.Dispose(); }
            }
        }

        // the first request of a connection (up to the empty line); null when nothing arrived
        static byte[] ReadHead(TcpClient c, Stream s)
        {
            var ms = new MemoryStream(); byte[] b = new byte[4096];
            try
            {
                c.Client.ReceiveTimeout = 10000;
                while (ms.Length < 32768)
                {
                    int r = s.Read(b, 0, b.Length);
                    if (r <= 0) break;
                    ms.Write(b, 0, r);
                    byte[] a = ms.GetBuffer(); int n = (int)ms.Length;
                    if (n >= 4 && Encoding.ASCII.GetString(a, 0, n).IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0) break;
                }
            }
            catch { }
            try { c.Client.ReceiveTimeout = 0; } catch { }
            return ms.Length == 0 ? null : ms.ToArray();
        }

        void Pump(Stream from, Stream to, string dir, Log log)
        {
            byte[] buf = new byte[16384];
            try
            {
                while (true)
                {
                    int r = from.Read(buf, 0, buf.Length);
                    if (r <= 0) break;
                    to.Write(buf, 0, r);
                    to.Flush();
                    if (log != null) log.Data(dir, buf, r, raw);
                }
            }
            catch (Exception ex) { if (log != null) log.Line("# " + dir + " stopped: " + ex.GetBaseException().Message); }
            try { to.Dispose(); } catch { }
        }

        // keep the log folder below the size limit: delete the oldest files first
        void Prune()
        {
            try
            {
                var files = new List<FileInfo>(new DirectoryInfo(outDir).GetFiles("*.log"));
                long total = 0; foreach (FileInfo f in files) total += f.Length;
                if (total <= maxLogBytes) return;
                files.Sort(delegate(FileInfo a, FileInfo b) { return a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc); });
                for (int i = 0; i < files.Count && total > maxLogBytes * 8 / 10; i++) { total -= files[i].Length; try { files[i].Delete(); } catch { } }
            }
            catch { }
        }
    }

    /// <summary>Reads (without consuming) the TLS ClientHello of a new connection and summarises it for the log.</summary>
    static class ClientHello
    {
        static readonly Dictionary<int, string> Suites = new Dictionary<int, string>
        {
            { 0xc02f, "ECDHE_RSA_AES128_GCM_SHA256" }, { 0xc030, "ECDHE_RSA_AES256_GCM_SHA384" }, { 0xc02b, "ECDHE_ECDSA_AES128_GCM_SHA256" },
            { 0xc02c, "ECDHE_ECDSA_AES256_GCM_SHA384" }, { 0x009c, "RSA_AES128_GCM_SHA256" }, { 0x009d, "RSA_AES256_GCM_SHA384" },
            { 0x009e, "DHE_RSA_AES128_GCM_SHA256" }, { 0x009f, "DHE_RSA_AES256_GCM_SHA384" }, { 0xc027, "ECDHE_RSA_AES128_CBC_SHA256" },
            { 0xc028, "ECDHE_RSA_AES256_CBC_SHA384" }, { 0xc013, "ECDHE_RSA_AES128_CBC_SHA" }, { 0xc014, "ECDHE_RSA_AES256_CBC_SHA" },
            { 0x002f, "RSA_AES128_CBC_SHA" }, { 0x0035, "RSA_AES256_CBC_SHA" }, { 0x003c, "RSA_AES128_CBC_SHA256" }, { 0x003d, "RSA_AES256_CBC_SHA256" },
            { 0x000a, "RSA_3DES_CBC_SHA" }, { 0xcca8, "ECDHE_RSA_CHACHA20_POLY1305" }, { 0xcca9, "ECDHE_ECDSA_CHACHA20_POLY1305" },
            { 0x1301, "TLS13_AES128_GCM" }, { 0x1302, "TLS13_AES256_GCM" }, { 0x1303, "TLS13_CHACHA20" }, { 0x00ff, "EMPTY_RENEGOTIATION_SCSV" }
        };

        static string Ver(int v) { return v == 0x0300 ? "SSL3" : v == 0x0301 ? "TLS1.0" : v == 0x0302 ? "TLS1.1" : v == 0x0303 ? "TLS1.2" : v == 0x0304 ? "TLS1.3" : "0x" + v.ToString("x4"); }

        public static string Describe(Socket sock)
        {
            try
            {
                byte[] b = new byte[2048]; int n = 0;
                sock.ReceiveTimeout = 3000;
                for (int i = 0; i < 20; i++)
                {
                    n = sock.Receive(b, 0, b.Length, SocketFlags.Peek);
                    if (n >= 5 && n >= 5 + ((b[3] << 8) | b[4])) break;
                    Thread.Sleep(50);
                }
                sock.ReceiveTimeout = 0;
                if (n < 44 || b[0] != 0x16 || b[5] != 1) return "ClientHello: not readable (" + n + " bytes)";
                int recVer = (b[1] << 8) | b[2], cliVer = (b[9] << 8) | b[10];
                int p = 11 + 32;
                int sid = b[p]; p += 1 + sid;
                int cs = (b[p] << 8) | b[p + 1]; p += 2;
                var suites = new List<string>();
                for (int i = 0; i + 1 < cs && p + i + 1 < n; i += 2)
                {
                    int sv = (b[p + i] << 8) | b[p + i + 1];
                    if ((sv & 0x0f0f) == 0x0a0a) continue;   // GREASE
                    string nm; suites.Add(Suites.TryGetValue(sv, out nm) ? nm : "0x" + sv.ToString("x4"));
                }
                p += cs;
                int comp = b[p]; p += 1 + comp;
                var ext = new List<string>(); string sni = "", versions = "";
                if (p + 1 < n)
                {
                    int el = (b[p] << 8) | b[p + 1]; p += 2;
                    int end = Math.Min(n, p + el);
                    while (p + 3 < end)
                    {
                        int et = (b[p] << 8) | b[p + 1], ln = (b[p + 2] << 8) | b[p + 3]; p += 4;
                        ext.Add(et.ToString());
                        if (et == 0 && ln > 5 && p + ln <= n) sni = Encoding.ASCII.GetString(b, p + 5, ln - 5);
                        if (et == 43 && ln >= 3 && p + ln <= n)
                        {
                            var vs = new List<string>();
                            for (int i = 1; i + 1 < ln; i += 2) { int vv = (b[p + i] << 8) | b[p + i + 1]; if ((vv & 0x0f0f) != 0x0a0a) vs.Add(Ver(vv)); }
                            versions = string.Join("/", vs.ToArray());
                        }
                        p += ln;
                    }
                }
                return "ClientHello: record " + Ver(recVer) + ", client " + Ver(cliVer) + (versions.Length > 0 ? ", offers " + versions : "")
                    + ", " + suites.Count + " cipher suites [" + string.Join(", ", suites.ToArray()) + "], extensions [" + string.Join(",", ext.ToArray()) + "]"
                    + (sni.Length > 0 ? ", SNI " + sni : "") + ", OS " + Environment.OSVersion.VersionString + ", CLR " + Environment.Version;
            }
            catch (Exception ex) { return "ClientHello: could not be read (" + ex.Message + ")"; }
        }
    }

    /// <summary>
    /// ASM300 refuses a certificate that is not from a trusted authority ("The security certificate presented by this device
    /// was not issued by a trusted certificate authority"). So the proxy certificate is issued by a small local CA whose
    /// certificate (asmproxy-ca.cer) is installed once on the ASM300 PC (Trusted Root Certification Authorities).
    /// The proxy certificate lists every IP of this PC (and extra names) so that connecting by IP matches.
    /// Files in the folder: asmproxy-ca.pfx (CA with private key, keep it private), asmproxy-ca.cer (public, install on ASM300 PCs),
    /// asmproxy.pfx (proxy certificate), asmproxy.san (names it was made for).
    /// </summary>
    public static class ProxyCerts
    {
        const X509KeyStorageFlags Flags = X509KeyStorageFlags.Exportable | X509KeyStorageFlags.MachineKeySet;

        public static string CaFile(string dir) { return Path.Combine(dir, "asmproxy-ca.cer"); }

        public static X509Certificate2 LoadOrCreate(string dir, IList<string> extraNames)
        {
            Directory.CreateDirectory(dir);
            string caPfx = Path.Combine(dir, "asmproxy-ca.pfx"), leafPfx = Path.Combine(dir, "asmproxy.pfx"), sanFile = Path.Combine(dir, "asmproxy.san");
            X509Certificate2 ca = null;
            if (File.Exists(caPfx)) { try { ca = new X509Certificate2(caPfx, "", Flags); } catch { ca = null; } }
            if (ca == null || ca.NotAfter < DateTime.Now.AddDays(30))
            {
                ca = MakeCa();
                File.WriteAllBytes(caPfx, ca.Export(X509ContentType.Pfx, ""));
            }
            File.WriteAllBytes(CaFile(dir), ca.Export(X509ContentType.Cert));

            string want = string.Join(",", Names(extraNames).ToArray());
            X509Certificate2 leaf = null;
            if (File.Exists(leafPfx) && File.Exists(sanFile) && File.ReadAllText(sanFile) == want)
            {
                try
                {
                    leaf = new X509Certificate2(leafPfx, "", Flags);
                    if (leaf.NotAfter < DateTime.Now.AddDays(30) || leaf.Issuer != ca.Subject) leaf = null;
                }
                catch { leaf = null; }
            }
            if (leaf == null)
            {
                leaf = MakeLeaf(ca, Names(extraNames));
                File.WriteAllBytes(leafPfx, leaf.Export(X509ContentType.Pfx, ""));
                File.WriteAllText(sanFile, want);
            }
            return leaf;
        }

        /// <summary>IP addresses of this PC + machine name + extra names, as written into the certificate.</summary>
        public static List<string> Names(IList<string> extra)
        {
            var set = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            set["127.0.0.1"] = true; set["localhost"] = true;
            try { set[Environment.MachineName] = true; } catch { }
            try
            {
                foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    foreach (System.Net.NetworkInformation.UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) set[ua.Address.ToString()] = true;
                }
            }
            catch { }
            if (extra != null) foreach (string e in extra) if (!string.IsNullOrWhiteSpace(e)) set[e.Trim()] = true;
            return new List<string>(set.Keys);
        }

        static X509Certificate2 MakeCa()
        {
            using (RSA rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest("CN=IproNvrServer ASM proxy CA", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
                req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
                X509Certificate2 c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
                return new X509Certificate2(c.Export(X509ContentType.Pfx, ""), "", Flags);
            }
        }

        static X509Certificate2 MakeLeaf(X509Certificate2 ca, List<string> names)
        {
            using (RSA rsa = RSA.Create(2048))
            {
                string cn = names.Count > 0 ? names[0] : "IproNvrServer";
                foreach (string n in names) { IPAddress ip; if (IPAddress.TryParse(n, out ip) && n != "127.0.0.1") { cn = n; break; } }
                var req = new CertificateRequest("CN=" + cn, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
                var san = new SubjectAlternativeNameBuilder();
                foreach (string n in names) { IPAddress ip; if (IPAddress.TryParse(n, out ip)) san.AddIpAddress(ip); else san.AddDnsName(n); }
                req.CertificateExtensions.Add(san.Build());
                byte[] serial = new byte[16];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(serial);
                serial[0] &= 0x7F; if (serial[0] == 0) serial[0] = 1;
                DateTimeOffset from = DateTimeOffset.UtcNow.AddDays(-1), to = DateTimeOffset.UtcNow.AddYears(2);
                if (to > ca.NotAfter) to = new DateTimeOffset(ca.NotAfter.AddDays(-1));
                X509Certificate2 c = req.Create(ca, from, to, serial);
                X509Certificate2 withKey = RSACertificateExtensions.CopyWithPrivateKey(c, rsa);
                return new X509Certificate2(withKey.Export(X509ContentType.Pfx, ""), "", Flags);
            }
        }
    }

    sealed class Log : IDisposable
    {
        readonly StreamWriter w;
        readonly object lk = new object();
        public Log(string path) { w = new StreamWriter(path, false, new UTF8Encoding(false)); w.AutoFlush = true; }
        public void Line(string s) { lock (lk) w.WriteLine(s); }
        public void Dispose() { lock (lk) w.Dispose(); }

        static readonly Regex Auth = new Regex(@"(?im)^(authorization|proxy-authorization)\s*:\s*.*$", RegexOptions.Compiled);
        static readonly Regex Pw = new Regex(@"(?i)(pass(?:word|wd)?|pwd)(=|""\s*:\s*"")[^&""\s]*", RegexOptions.Compiled);

        public void Data(string dir, byte[] b, int n, bool raw)
        {
            string text = Encoding.GetEncoding(28591).GetString(b, 0, n);   // Latin-1 keeps bytes 1:1
            int bad = 0;
            for (int i = 0; i < text.Length; i++) { char c = text[i]; if (c < 9 || (c > 13 && c < 32) || c > 126) bad++; }
            bool printable = bad * 8 <= text.Length;
            lock (lk)
            {
                w.WriteLine("---- " + DateTime.Now.ToString("HH:mm:ss.fff") + "  " + dir + "  " + n + " bytes");
                if (printable)
                {
                    if (!raw) { text = Auth.Replace(text, m => m.Value.Substring(0, m.Value.IndexOf(':') + 1) + " ****"); text = Pw.Replace(text, "$1$2****"); }
                    w.WriteLine(text);
                }
                else
                {
                    int max = Math.Min(n, 256);
                    for (int o = 0; o < max; o += 16)
                    {
                        var sb = new StringBuilder(); var asc = new StringBuilder();
                        for (int i = o; i < Math.Min(o + 16, max); i++) { sb.Append(b[i].ToString("x2")).Append(' '); asc.Append(b[i] >= 32 && b[i] < 127 ? (char)b[i] : '.'); }
                        w.WriteLine(o.ToString("x4") + "  " + sb.ToString().PadRight(48) + asc);
                    }
                    if (n > max) w.WriteLine("... (" + (n - max) + " more bytes, binary)");
                }
            }
        }
    }
}
