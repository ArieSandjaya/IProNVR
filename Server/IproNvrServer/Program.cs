using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace IproNvrServer
{
    public class ServerConfig
    {
        public int Port = 8470;
        public string DataDir = "";     // kosong = folder "data" di samping IproNvrServer.exe
        public int TokenDays = 30;
        public string FfmpegPath = "";   // kosong = ffmpeg.exe di samping server atau di PATH
        public bool Relay = true;        // relay RTSP lewat MediaMTX (aktif bila mediamtx.exe ada di Tools\\mediamtx)
        public bool RelayAlwaysOn = true; // true = server menyimpan koneksi RTSP ke SEMUA kamera (sub + main) terus-menerus, sehingga pindah ke full view instan; false = tarik hanya saat ada penonton (hemat koneksi NVR)
        public int RelayPort = 8554;     // port RTSP relay untuk client
        public string MediaMtxPath = ""; // kosong = Tools\\mediamtx\\mediamtx.exe di samping server
        // MediaMTX di MESIN LAIN (server tidak menjalankannya sendiri): isi alamat API-nya, mis. "http://192.168.1.20:9997". Di mesin itu: api: yes, apiAddress, dan login
        // baca-saja (RelayUser/RelayPass) yang sama dengan di bawah, serta user API bila API memakai autentikasi.
        public string MediaMtxApi = "";
        public string MediaMtxApiUser = "";
        public string MediaMtxApiPass = "";
        public string RelayHost = "";     // host/IP relay yang dilihat client (kosong = host server ini; wajib diisi untuk MediaMTX di mesin lain bila client tak bisa memakai host server)
        public string RelayUser = "";     // login baca-saja untuk mode MediaMTX eksternal
        public string RelayPass = "";

        // Proxy between ASM300 and the NVRs: for every i-PRO NVR registered in this server that has an "ASM300 proxy address"
        // (admin page > NVRs), ASM300 can use that address instead of the NVR. AsmProxy=false switches the whole feature off.
        public bool AsmProxy = true;
        public bool AsmProxyLog = false;    // true = write the readable (decrypted) messages to data\asmproxy\logs (passwords masked), for analysis
        public List<string> AsmProxyCertNames = new List<string>();   // extra host names / IPs to put in the proxy certificate (all IPs of this PC are added automatically)
        public int AsmProxyLogMaxMb = 200;  // log folder limit; the oldest files are deleted
        // Camera numbers (CAM= in ASM300 = channel of the NVR) whose live view is taken from the relay's substream instead of the NVR
        // main stream (E-series cameras that ASM300 shows at 1 fps in multiview). Empty = off. Needs the relay (MediaMTX).
        public List<int> AsmSwapCams = new List<int>();

        public static string Dir { get { return AppDomain.CurrentDomain.BaseDirectory; } }

        public static string LoadError;   // set when server.json exists but cannot be read (all settings are then the defaults)
        public static ServerConfig Load()
        {
            string p = Path.Combine(Dir, "server.json");
            var js = new JavaScriptSerializer();
            ServerConfig c = new ServerConfig();
            if (File.Exists(p))
            {
                try { c = js.Deserialize<ServerConfig>(File.ReadAllText(p)); } catch (Exception ex) { LoadError = ex.Message; Console.WriteLine("server.json rusak: " + ex.Message); }
            }
            else
            {
                try { File.WriteAllText(p, js.Serialize(c)); } catch { }
            }
            if (string.IsNullOrWhiteSpace(c.DataDir)) c.DataDir = Path.Combine(Dir, "data");
            if (c.TokenDays < 1) c.TokenDays = 30;
            return c;
        }
    }

    public static class Log
    {
        static readonly object lk = new object();
        static string dir;
        public static void Init(string d) { dir = Path.Combine(d, "logs"); try { Directory.CreateDirectory(dir); } catch { } }
        public static void Write(string s)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s;
            lock (lk)
            {
                try { Console.WriteLine(line); } catch { }
                try { if (dir != null) File.AppendAllText(Path.Combine(dir, "server-" + DateTime.Now.ToString("yyyyMMdd") + ".log"), line + Environment.NewLine); } catch { }
            }
        }
    }

    /// <summary>Log audit: siapa mengubah apa (login, simpan/hapus konfigurasi, deteksi, impor). Disimpan di logs\audit.log dan 2000 baris terakhir di memori.</summary>
    public static class Audit
    {
        public class Entry { public string Time, User, Ip, Action, Detail; }
        static readonly object lk = new object();
        static readonly List<Entry> ring = new List<Entry>();
        static string file;

        public static void Init(string dataDir)
        {
            try
            {
                string d = Path.Combine(dataDir, "logs");
                Directory.CreateDirectory(d);
                file = Path.Combine(d, "audit.log");
                if (File.Exists(file))
                {
                    string[] lines = File.ReadAllLines(file, Encoding.UTF8);
                    for (int i = Math.Max(0, lines.Length - 2000); i < lines.Length; i++)
                    {
                        string[] p = lines[i].Split('\t');
                        if (p.Length >= 5) ring.Add(new Entry { Time = p[0], User = p[1], Ip = p[2], Action = p[3], Detail = p[4] });
                    }
                }
            }
            catch { }
        }

        static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }

        public static void Add(string user, string ip, string action, string detail)
        {
            var e = new Entry { Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), User = Clean(user), Ip = Clean(ip), Action = Clean(action), Detail = Clean(detail) };
            lock (lk)
            {
                ring.Add(e);
                if (ring.Count > 2000) ring.RemoveRange(0, ring.Count - 2000);
                try { if (file != null) File.AppendAllText(file, e.Time + "\t" + e.User + "\t" + e.Ip + "\t" + e.Action + "\t" + e.Detail + Environment.NewLine, Encoding.UTF8); } catch { }
            }
        }

        /// <summary>Terbaru dulu; q = saring teks (user / aksi / rincian / IP).</summary>
        public static List<Dictionary<string, object>> List(int n, string q)
        {
            var res = new List<Dictionary<string, object>>();
            q = (q ?? "").Trim().ToLowerInvariant();
            lock (lk)
            {
                for (int i = ring.Count - 1; i >= 0 && res.Count < n; i--)
                {
                    Entry e = ring[i];
                    if (q.Length > 0 && (e.User + " " + e.Ip + " " + e.Action + " " + e.Detail).ToLowerInvariant().IndexOf(q, StringComparison.Ordinal) < 0) continue;
                    res.Add(new Dictionary<string, object> { { "time", e.Time }, { "user", e.User }, { "ip", e.Ip }, { "action", e.Action }, { "detail", e.Detail } });
                }
            }
            return res;
        }
    }

    class ServerService : ServiceBase
    {
        Host host;
        public ServerService() { ServiceName = Program.SvcName; }
        protected override void OnStart(string[] args) { host = new Host(); host.Start(); }
        protected override void OnStop() { if (host != null) host.Stop(); }
    }

    class Host
    {
        Store store;
        ApiServer api;
        MediaMtxRelay relay;
        AsmProxyHost asmProxy;
        public void Start()
        {
            ServerConfig cfg = ServerConfig.Load();
            Log.Init(cfg.DataDir);
            Audit.Init(cfg.DataDir);
            if (ServerConfig.LoadError != null) Log.Write("server.json (" + Path.Combine(ServerConfig.Dir, "server.json") + ") is NOT valid JSON and was ignored - all settings are the defaults: " + ServerConfig.LoadError);
            store = new Store(cfg.DataDir);
            if (!store.HasAdmin())
            {
                string pass = Program.RandomPass();
                store.SetAdmin("admin", pass);
                string note = "User admin awal dibuat. Nama: admin  Password: " + pass + "  (segera ganti: IproNvrServer setpass admin PASSWORDBARU)";
                Log.Write(note);
                try { File.WriteAllText(Path.Combine(cfg.DataDir, "admin-awal.txt"), note + Environment.NewLine); } catch { }
            }
            relay = new MediaMtxRelay(store, cfg);
            relay.Start();
            api = new ApiServer(store, cfg, relay);
            api.Start();
            asmProxy = new AsmProxyHost(store, cfg, relay);
            asmProxy.Start();
        }
        public void Stop() { if (api != null) api.Stop(); if (relay != null) relay.Stop(); if (asmProxy != null) asmProxy.Stop(); Log.Write("Server berhenti."); }
    }

    static class Program
    {
        public const string SvcName = "IproNvrServer";

        public static string RandomPass()
        {
            const string abc = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKMNPQRSTUVWXYZ23456789";
            var b = new byte[12];
            using (var rng = new System.Security.Cryptography.RNGCryptoServiceProvider()) rng.GetBytes(b);
            var sb = new StringBuilder();
            foreach (byte x in b) sb.Append(abc[x % abc.Length]);
            return sb.ToString();
        }

        static int Run(string file, string args)
        {
            var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (Process p = Process.Start(psi))
            {
                Console.WriteLine(p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd());
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        static int Main(string[] args)
        {
            string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            string exe = Assembly.GetExecutingAssembly().Location;
            ServerConfig cfg = ServerConfig.Load();
            switch (cmd)
            {
                case "--service":
                    ServiceBase.Run(new ServerService());
                    return 0;
                case "install":
                    Run("netsh", "http add urlacl url=http://+:" + cfg.Port + "/ user=Everyone");
                    Run("sc", "create " + SvcName + " binPath= \"\\\"" + exe + "\\\" --service\" start= auto DisplayName= \"AMAN 300 Server\"");
                    Run("sc", "description " + SvcName + " \"Server konfigurasi AMAN 300 (registrasi NVR/kamera, user, group)\"");
                    Run("sc", "failure " + SvcName + " reset= 86400 actions= restart/5000/restart/5000/restart/30000");
                    Run("netsh", "advfirewall firewall add rule name=\"IPRO NVR Server\" dir=in action=allow protocol=TCP localport=" + cfg.Port);
                    Run("netsh", "advfirewall firewall add rule name=\"IPRO NVR Relay RTSP\" dir=in action=allow protocol=TCP localport=" + cfg.RelayPort);
                    Run("sc", "start " + SvcName);
                    return 0;
                case "uninstall":
                    Run("sc", "stop " + SvcName);
                    Run("sc", "delete " + SvcName);
                    Run("netsh", "http delete urlacl url=http://+:" + cfg.Port + "/");
                    Run("netsh", "advfirewall firewall delete rule name=\"IPRO NVR Server\"");
                    Run("netsh", "advfirewall firewall delete rule name=\"IPRO NVR Relay RTSP\"");
                    return 0;
                case "setpass":
                    if (args.Length < 3) { Console.WriteLine("Pemakaian: IproNvrServer setpass NAMA PASSWORDBARU"); return 1; }
                    {
                        Log.Init(cfg.DataDir);
                        var st = new Store(cfg.DataDir);
                        var body = new Dictionary<string, object>();
                        body["name"] = args[1]; body["password"] = args[2];
                        st.Upsert(Schema.ByRoute("users"), body);
                        Console.WriteLine("Password " + args[1] + " diubah.");
                        return 0;
                    }
                case "help":
                case "--help":
                case "-h":
                case "/?":
                    Console.WriteLine("IproNvrServer [perintah]\n  (kosong)   jalankan di konsol (Ctrl+C untuk berhenti)\n  install    pasang sebagai Windows Service (jalankan sebagai Administrator)\n  uninstall  hapus service\n  setpass NAMA PASSWORD  ubah password user\nPengaturan: server.json di samping exe (Port, DataDir, TokenDays). Halaman admin: http://SERVER:PORT/");
                    return 0;
            }
            var h = new Host();
            h.Start();
            var quit = new ManualResetEvent(false);
            Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e) { e.Cancel = true; quit.Set(); };
            Console.WriteLine("Tekan Ctrl+C untuk berhenti.");
            quit.WaitOne();
            h.Stop();
            return 0;
        }
    }
}
