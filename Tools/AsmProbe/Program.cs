// AsmProbe - TLS logging proxy between ASM300 and an i-PRO / Panasonic NVR.
//
//   AsmProbe.exe --nvr 192.168.8.240:443 [--listen 0.0.0.0:443] [--out logs] [--raw]
//
// ASM300 is pointed at the PC that runs this tool (as if it were the NVR). The tool accepts the TLS connection with
// its own self-signed certificate, opens a second TLS connection to the real NVR and copies the traffic both ways
// while writing the readable (decrypted) messages to a log folder.
//
// Passwords: values of Authorization headers and of fields named password/passwd/pwd/pass are masked in the log
// unless --raw is given. Check a log before sending it to anybody.
//
// Video does not pass through here: the NVR sends it as UDP straight to the ASM300 PC. The tool only logs UDP
// information seen in the control messages.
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
    static class Program
    {
        static string outDir = "asmprobe-logs";
        static bool raw;
        static string nvrHost; static int nvrPort = 443;
        static X509Certificate2 cert;
        static int connNo;
        static readonly object consoleLock = new object();

        static int Main(string[] args)
        {
            string listen = "0.0.0.0:443";
            string pfx = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--nvr" && i + 1 < args.Length) Split(args[++i], out nvrHost, ref nvrPort);
                else if (a == "--listen" && i + 1 < args.Length) listen = args[++i];
                else if (a == "--out" && i + 1 < args.Length) outDir = args[++i];
                else if (a == "--pfx" && i + 1 < args.Length) pfx = args[++i];
                else if (a == "--raw") raw = true;
            }
            if (nvrHost == null)
            {
                Console.WriteLine("Usage: AsmProbe --nvr <ip[:port]> [--listen <ip:port>] [--out <folder>] [--pfx <file.pfx>] [--raw]");
                return 1;
            }
            string lh; int lp = 443;
            Split(listen, out lh, ref lp);
            Directory.CreateDirectory(outDir);
            try { cert = pfx != null ? new X509Certificate2(pfx, "") : MakeCert(); }
            catch (Exception ex)
            {
                Console.WriteLine("Cannot create/load the certificate: " + ex.Message);
                Console.WriteLine("Create one yourself and pass it with --pfx (empty password), e.g. with OpenSSL:");
                Console.WriteLine("  openssl req -x509 -newkey rsa:2048 -nodes -keyout k.pem -out c.pem -subj \"/CN=AsmProbe\" -days 1825");
                Console.WriteLine("  openssl pkcs12 -export -in c.pem -inkey k.pem -out probe.pfx -passout pass: -certpbe PBE-SHA1-3DES -keypbe PBE-SHA1-3DES -macalg sha1");
                return 3;
            }

            var l = new TcpListener(lh == "0.0.0.0" || lh == "*" ? IPAddress.Any : IPAddress.Parse(lh), lp);
            try { l.Start(); }
            catch (Exception ex) { Console.WriteLine("Cannot listen on " + listen + ": " + ex.Message + " (port in use, or administrator rights needed?)"); return 2; }
            Console.WriteLine("AsmProbe listening on " + listen + " -> NVR " + nvrHost + ":" + nvrPort + ", logs in " + Path.GetFullPath(outDir));
            Console.WriteLine("Certificate: " + cert.Subject + (raw ? "   (RAW mode: passwords are NOT masked)" : ""));
            while (true)
            {
                TcpClient c = l.AcceptTcpClient();
                int n = Interlocked.Increment(ref connNo);
                ThreadPool.QueueUserWorkItem(delegate { Handle(c, n); });
            }
        }

        static void Split(string s, out string host, ref int port)
        {
            int i = s.LastIndexOf(':');
            if (i > 0 && int.TryParse(s.Substring(i + 1), out port)) host = s.Substring(0, i); else host = s;
        }

        static X509Certificate2 MakeCert()
        {
            using (RSA rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest("CN=AsmProbe", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                X509Certificate2 c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
                // re-import with exportable key so SslStream can use it
                return new X509Certificate2(c.Export(X509ContentType.Pfx, ""), "", X509KeyStorageFlags.Exportable | X509KeyStorageFlags.MachineKeySet);
            }
        }

        static void Handle(TcpClient client, int n)
        {
            string who = client.Client.RemoteEndPoint.ToString();
            string file = Path.Combine(outDir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + n.ToString("000") + ".log");
            var log = new Log(file);
            TcpClient up = null;
            try
            {
                log.Line("# connection " + n + " from " + who + " at " + DateTime.Now.ToString("o"));
                Say(n + " " + who + " connected");
                SslStream cs = new SslStream(client.GetStream(), false);
                try { cs.AuthenticateAsServer(cert, false, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false); }
                catch (Exception ex)
                {
                    log.Line("# TLS handshake with ASM300 FAILED: " + ex.GetBaseException().Message);
                    Say(n + " TLS handshake with the client failed: " + ex.GetBaseException().Message + "  (ASM300 may refuse the certificate)");
                    return;
                }
                log.Line("# ASM300 accepted our certificate. protocol=" + cs.SslProtocol + " cipher=" + cs.CipherAlgorithm + "/" + cs.CipherStrength);
                up = new TcpClient(); up.Connect(nvrHost, nvrPort);
                SslStream us = new SslStream(up.GetStream(), false, delegate { return true; });
                us.AuthenticateAsClient(nvrHost, null, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false);
                X509Certificate rc = us.RemoteCertificate;
                if (rc != null) log.Line("# NVR certificate: " + rc.Subject + " | issuer " + rc.Issuer);
                log.Line("# NVR link: protocol=" + us.SslProtocol + " cipher=" + us.CipherAlgorithm);

                var t = new Thread(delegate() { Pump(cs, us, "ASM300 -> NVR", log, n); });
                t.IsBackground = true; t.Start();
                Pump(us, cs, "NVR -> ASM300", log, n);
                t.Join(3000);
            }
            catch (Exception ex) { log.Line("# error: " + ex.GetBaseException().Message); Say(n + " error: " + ex.GetBaseException().Message); }
            finally
            {
                try { client.Close(); } catch { }
                try { if (up != null) up.Close(); } catch { }
                log.Line("# closed");
                log.Dispose();
            }
        }

        static void Pump(Stream from, Stream to, string dir, Log log, int n)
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
                    log.Data(dir, buf, r, raw);
                }
            }
            catch (Exception ex) { log.Line("# " + dir + " stopped: " + ex.GetBaseException().Message); }
            try { to.Dispose(); } catch { }
        }

        static void Say(string s) { lock (consoleLock) Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + s); }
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
            bool printable = true; int bad = 0;
            for (int i = 0; i < text.Length; i++) { char c = text[i]; if (c < 9 || (c > 13 && c < 32) || c > 126) bad++; }
            if (bad * 8 > text.Length) printable = false;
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
