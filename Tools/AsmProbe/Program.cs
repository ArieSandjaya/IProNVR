// AsmProbe - TLS logging proxy between ASM300 and an i-PRO / Panasonic NVR (console tool).
//
//   AsmProbe.exe --nvr 192.168.8.240:443 [--listen 0.0.0.0:443] [--out logs] [--pfx file.pfx] [--raw]
//
// The same proxy also runs inside IproNvrServer (see Server\README.md, "ASM300 proxy").
// Passwords: Authorization headers and fields named password/passwd/pwd/pass are masked in the log unless --raw.
using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;

namespace AsmProbe
{
    static class Program
    {
        static int Main(string[] args)
        {
            int plain = 80; string listen = "0.0.0.0:443", nvr = null, outDir = "asmprobe-logs", pfx = null;
            bool raw = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--nvr" && i + 1 < args.Length) nvr = args[++i];
                else if (a == "--nvr-http" && i + 1 < args.Length) plain = int.Parse(args[++i]);
                else if (a == "--listen" && i + 1 < args.Length) listen = args[++i];
                else if (a == "--out" && i + 1 < args.Length) outDir = args[++i];
                else if (a == "--pfx" && i + 1 < args.Length) pfx = args[++i];
                else if (a == "--raw") raw = true;
            }
            if (nvr == null)
            {
                Console.WriteLine("Usage: AsmProbe --nvr <ip[:port]> [--nvr-http <port, default 80, 0=off>] [--listen <ip:port>] [--out <folder>] [--pfx <file.pfx>] [--raw]");
                return 1;
            }
            X509Certificate2 cert;
            try { cert = pfx != null ? new X509Certificate2(pfx, "") : TlsProxy.LoadOrCreateCert(Path.Combine(outDir, "asmprobe.pfx"), null); }
            catch (Exception ex)
            {
                Console.WriteLine("Cannot create/load the certificate: " + ex.Message);
                Console.WriteLine("Create one yourself and pass it with --pfx (empty password), e.g. with OpenSSL:");
                Console.WriteLine("  openssl req -x509 -newkey rsa:2048 -nodes -keyout k.pem -out c.pem -subj \"/CN=AsmProbe\" -days 1825");
                Console.WriteLine("  openssl pkcs12 -export -in c.pem -inkey k.pem -out probe.pfx -passout pass: -certpbe PBE-SHA1-3DES -keypbe PBE-SHA1-3DES -macalg sha1");
                return 3;
            }
            if (pfx == null) Console.WriteLine("Install this CA certificate on the ASM300 PC (Trusted Root Certification Authorities): " + Path.GetFullPath(Path.Combine(outDir, "asmproxy-ca.cer")));
            var px = new TlsProxy(listen, nvr, plain, outDir, raw, 500, cert, delegate(string s) { Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + s); });
            try { px.Start(); }
            catch (Exception ex) { Console.WriteLine("Cannot listen on " + listen + ": " + ex.Message + " (port in use, or administrator rights needed?)"); return 2; }
            Console.WriteLine("AsmProbe: " + px.Name + ", logs in " + Path.GetFullPath(outDir) + (raw ? "   (RAW mode: passwords are NOT masked)" : ""));
            Console.WriteLine("Press Ctrl+C to stop.");
            System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
            return 0;
        }
    }
}
