using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using IproNvrTool;
using System.Web.Script.Serialization;

namespace IproNvrServer
{
    class Session
    {
        public Row User;
        public DateTime Expires;
    }

    /// <summary>Server HTTP (HttpListener) + API JSON. Semua endpoint /api/* butuh token (Authorization: Bearer ...) kecuali /api/login.</summary>
    public class ApiServer
    {
        readonly Store store;
        readonly ServerConfig cfg;
        readonly MediaMtxRelay relay;
        HttpListener listener;
        Thread loop;
        volatile bool stop;
        readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
        readonly Dictionary<string, int[]> fails = new Dictionary<string, int[]>();   // ip -> [jumlah gagal, tick terakhir]
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        // ---------- impor / templat Excel: Nama NVR, Channel, IP Address ----------

        static readonly string[] ImpHead = { "Nama NVR", "Channel", "IP Address", "Nama Kamera", "Username Kamera", "Password Kamera" };

        byte[] BuildIpTemplate()
        {
            var rows = new List<string[]>();
            rows.Add(ImpHead);
            var nvrs = new Dictionary<long, string>();
            foreach (Row n in store.List(Schema.ByRoute("nvrs"))) nvrs[Convert.ToInt64(n["id"])] = Convert.ToString(n["name"]);
            foreach (Row c in store.List(Schema.ByRoute("cameras")))
            {
                string nn;
                if (!nvrs.TryGetValue(Convert.ToInt64(c["nvr_id"]), out nn)) continue;
                // password kamera sengaja tidak diekspor (file Excel mudah menyebar): kosong = tidak diubah saat upload
                rows.Add(new[] { nn, Convert.ToString(c["channel"]), Convert.ToString(c["ip_address"]), Convert.ToString(c["name"]), Convert.ToString(c["cam_user"]), "" });
            }
            if (rows.Count == 1)
            {
                string sample = nvrs.Count > 0 ? new List<string>(nvrs.Values)[0] : "NVR Lobby";
                rows.Add(new[] { sample, "1", "192.168.1.101", "Lobby Utara", "admin", "" });
                rows.Add(new[] { sample, "2", "192.168.1.102", "Lobby Selatan", "admin", "" });
            }
            return ExcelIo.Write("Kamera", rows, new[] { 26, 10, 18, 26, 20, 20 }, new[] { 1 });
        }

        static bool IsInt(string s, out int v)
        {
            double d;
            v = 0;
            if (!double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) return false;
            if (d != Math.Floor(d) || d < 1 || d > 256) return false;
            v = (int)d;
            return true;
        }

        /// <summary>Body: file (base64 .xlsx / .csv), name (nama file), dry (true = hanya cek, belum disimpan).
        /// Kolom: Nama NVR, Channel, IP Address, Nama Kamera, Username Kamera, Password Kamera (judul kolom dikenali; tanpa judul = urutan itu).
        /// Sel kosong = field tidak diubah. Kamera yang belum ada dibuat.</summary>
        object ImportIps(Dictionary<string, object> body, string by, out string error)
        {
            error = null;
            object o;
            string b64 = body.TryGetValue("file", out o) && o != null ? Convert.ToString(o) : "";
            string fname = body.TryGetValue("name", out o) && o != null ? Convert.ToString(o) : "";
            bool dry = body.TryGetValue("dry", out o) && o != null && (o is bool ? (bool)o : Convert.ToString(o) == "true");
            if (b64.Length == 0) { error = "The file is empty."; return null; }
            List<string[]> rows;
            try { rows = ExcelIo.Read(Convert.FromBase64String(b64), fname); }
            catch (Exception ex) { error = "The file cannot be read (must be .xlsx or .csv): " + ex.Message; return null; }
            if (rows.Count == 0) { error = "The file contains no data."; return null; }

            // indeks kolom: 0 nvr, 1 channel, 2 ip, 3 nama kamera, 4 user, 5 password
            int[] col = { 0, 1, 2, 3, 4, 5 };
            int first = 0, tmp;
            string[] h0 = rows[0];
            if (h0.Length < 2 || !IsInt(h0[1], out tmp))
            {
                first = 1;   // baris pertama = judul kolom
                col = new[] { -1, -1, -1, -1, -1, -1 };
                for (int i = 0; i < h0.Length; i++)
                {
                    string t = h0[i].ToLowerInvariant();
                    int k = -1;
                    if (t.Contains("nvr")) k = 0;
                    else if (t.Contains("channel") || t.Contains("kanal") || t == "ch") k = 1;
                    else if (t.Contains("ip") || t.Contains("alamat")) k = 2;
                    else if (t.Contains("pass") || t.Contains("sandi")) k = 5;
                    else if (t.Contains("user") || t.Contains("pengguna")) k = 4;
                    else if (t.Contains("kamera") || t.Contains("camera") || t.Contains("nama") || t == "name") k = 3;
                    if (k >= 0 && col[k] < 0) col[k] = i;
                }
                if (col[0] < 0 || col[1] < 0) { error = "Column headers not recognised. At least the 'Nama NVR' and 'Channel' columns are required (use the template)."; return null; }
            }
            var nvrByName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (Row n in store.List(Schema.ByRoute("nvrs")))
            {
                string nm = (Convert.ToString(n["name"]) ?? "").Trim();
                if (!nvrByName.ContainsKey(nm)) nvrByName[nm] = Convert.ToInt64(n["id"]);
            }
            var cams = new Dictionary<string, Row>();
            foreach (Row c in store.List(Schema.ByRoute("cameras"))) cams[Convert.ToInt64(c["nvr_id"]) + ":" + Convert.ToInt64(c["channel"])] = c;

            int updated = 0, created = 0, same = 0;
            var skipped = new List<object>();
            var work = new Dictionary<string, string[]>();   // nvr:ch -> [ip, nama, user, pass] (null = kolom tidak ada isi)
            var order = new List<string>();
            var nvrOf = new Dictionary<string, KeyValuePair<long, int>>();
            var re = new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9._\-]+$");
            for (int r = first; r < rows.Count; r++)
            {
                string[] row = rows[r];
                Func<int, string> cell = delegate(int k) { return col[k] >= 0 && col[k] < row.Length ? row[col[k]].Trim() : ""; };
                string nn = cell(0), cs = cell(1), ip = cell(2), cname = cell(3), cuser = cell(4), cpass = cell(5);
                int line = r + 1;
                Action<string> skip = delegate(string why) { skipped.Add(new Dictionary<string, object> { { "row", line }, { "reason", why } }); };
                long nid; int ch;
                if (nn.Length == 0 && cs.Length == 0 && ip.Length == 0 && cname.Length == 0 && cuser.Length == 0 && cpass.Length == 0) continue;
                if (!nvrByName.TryGetValue(nn, out nid)) { skip("NVR \"" + nn + "\" not found (the name must match the NVR menu)"); continue; }
                if (!IsInt(cs, out ch)) { skip("Channel \"" + cs + "\" is not valid (number 1-256)"); continue; }
                if (ip.Length == 0 && cname.Length == 0 && cuser.Length == 0 && cpass.Length == 0) { skip("No data filled in (IP, name, user and password are empty)"); continue; }
                if (ip.Length > 0 && !re.IsMatch(ip)) { skip("IP \"" + ip + "\" is not valid (no spaces / http://)"); continue; }
                string key = nid + ":" + ch;
                if (work.ContainsKey(key)) { skip("Duplicate row for channel " + ch + " (the last row is used)"); order.Remove(key); }
                work[key] = new[] { ip, cname, cuser, cpass };
                order.Add(key);
                nvrOf[key] = new KeyValuePair<long, int>(nid, ch);
            }
            foreach (string key in order)
            {
                string[] w = work[key];
                long nid = nvrOf[key].Key; int ch = nvrOf[key].Value;
                Row cur;
                bool exists = cams.TryGetValue(key, out cur);
                var b = new Dictionary<string, object> { { "nvr_id", (double)nid }, { "channel", (double)ch } };
                bool diff = !exists;
                if (w[0].Length > 0 && (!exists || Convert.ToString(cur["ip_address"]) != w[0])) { b["ip_address"] = w[0]; diff = true; }
                if (w[1].Length > 0 && (!exists || Convert.ToString(cur["name"]) != w[1])) { b["name"] = w[1]; diff = true; }
                if (w[2].Length > 0 && (!exists || Convert.ToString(cur["cam_user"]) != w[2])) { b["cam_user"] = w[2]; diff = true; }
                if (w[3].Length > 0 && (!exists || Convert.ToString(cur["cam_pass"]) != w[3])) { b["cam_pass"] = w[3]; diff = true; }
                if (!exists && !b.ContainsKey("name")) b["name"] = "CH" + ch;
                if (!diff) { same++; continue; }
                if (exists) updated++; else created++;
                if (dry) continue;
                store.Upsert(Schema.ByRoute("cameras"), b);
            }
            if (!dry) Log.Write("Impor kamera dari Excel oleh " + by + ": diperbarui " + updated + ", dibuat " + created + ", sama " + same + ", dilewati " + skipped.Count);
            return new Dictionary<string, object> { { "dry", dry }, { "updated", updated }, { "created", created }, { "unchanged", same }, { "skipped", skipped }, { "rows", rows.Count - first } };
        }

        /// <summary>Baca daftar kamera yang terdaftar di NVR (as_getinfo.cgi?FILE=2) dan buat kamera yang belum ada di server.</summary>
        object FetchNvrCameras(Dictionary<string, object> body, string by, out string error)
        {
            error = null;
            object o;
            long nvrId = 0;
            if (body.TryGetValue("nvr_id", out o) && o != null) nvrId = Convert.ToInt64(Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture));
            Row nvr = null;
            foreach (Row r in store.List(Schema.ByRoute("nvrs"))) if (Convert.ToInt64(r["id"]) == nvrId) nvr = r;
            if (nvr == null) { error = "NVR not found."; return null; }
            string host = Convert.ToString(nvr["host"]);
            int port = Convert.ToInt32(nvr["port"]);
            bool https = Convert.ToInt32(nvr["use_https"]) != 0;
            string nu = Convert.ToString(nvr["username"]), np = Convert.ToString(nvr["password"]);
            string brand = BrandCgi.Norm(Convert.ToString(nvr["brand"]));
            SortedDictionary<int, int> cl;
            string text = "";
            try
            {
                if (brand == BrandCgi.Ipro)
                {
                    // 1) tes login (UID), 2) daftar kamera yang terdaftar di NVR: sama dengan "Tes login" + "Ambil Daftar Kamera" di aplikasi client
                    string uid = NvrList.Login(host, port, https, nu, np);
                    NvrList.Logout(host, port, https, nu, np, uid);
                    text = NvrList.Download(host, port, https, nu, np, "/cgi-bin/as_getinfo.cgi?FILE=2", 20000);
                    cl = NvrList.Parse(text);
                }
                else
                {
                    // Hikvision / Dahua: logika sama dengan driver di aplikasi client (BrandCgi dipakai bersama)
                    Func<string, string> get = delegate(string path) { return NvrList.Download(host, port, https, nu, np, path, 20000); };
                    BrandCgi.Login(brand, get);
                    cl = BrandCgi.Cameras(brand, get, out text);
                }
            }
            catch (Exception ex) { error = "Failed to contact NVR " + host + ":" + port + " - " + NvrList.Explain(ex) + BrandCgi.PortHint(brand, port); return null; }
            if (cl.Count == 0)
            {
                string raw = (text ?? "").Replace("\r", " ").Replace("\n", " | ");
                error = "The NVR answered but returned no camera list. Response excerpt: " + (raw.Length > 200 ? raw.Substring(0, 200) : raw);
                return null;
            }
            var have = new HashSet<long>();
            foreach (Row c in store.List(Schema.ByRoute("cameras")))
                if (Convert.ToInt64(c["nvr_id"]) == nvrId) have.Add(Convert.ToInt64(c["channel"]));
            int registered = 0, added = 0, bad = 0, gone = 0;
            int maxCh = 0;
            foreach (KeyValuePair<int, int> cs in cl)
            {
                maxCh = Math.Max(maxCh, cs.Key);
                var cb = new Dictionary<string, object> { { "nvr_id", (double)nvrId }, { "channel", (double)cs.Key }, { "reg_status", (double)cs.Value } };
                if (cs.Value == 0)
                {
                    if (have.Contains(cs.Key)) { store.Upsert(Schema.ByRoute("cameras"), cb); gone++; }   // sudah ada di server tetapi dihapus dari NVR: ditandai, tidak dihapus
                    continue;
                }
                registered++;
                if (cs.Value == 2) bad++;
                if (!have.Contains(cs.Key)) { cb["name"] = "CH" + cs.Key; added++; }
                store.Upsert(Schema.ByRoute("cameras"), cb);
            }
            if (maxCh > 0 && maxCh != Convert.ToInt32(nvr["max_channels"]))
                store.Upsert(Schema.ByRoute("nvrs"), new Dictionary<string, object> { { "id", (double)nvrId }, { "max_channels", (double)maxCh } });
            Log.Write("Ambil kamera dari NVR " + Convert.ToString(nvr["name"]) + " oleh " + by + ": terdaftar " + registered + ", baru " + added);
            return new Dictionary<string, object> { { "registered", registered }, { "added", added }, { "error_conn", bad }, { "unregistered", gone }, { "total_slots", cl.Count }, { "max_channels", maxCh } };
        }

        readonly DiscoveryManager disc;
        readonly WizardManager wiz;
        public ApiServer(Store s, ServerConfig c, MediaMtxRelay relay) { store = s; cfg = c; this.relay = relay; disc = new DiscoveryManager(s, c); wiz = new WizardManager(s, disc); }

        public void Start()
        {
            listener = new HttpListener();
            listener.Prefixes.Add("http://+:" + cfg.Port + "/");
            try { listener.Start(); }
            catch (HttpListenerException ex)
            {
                // tanpa hak urlacl: hanya bisa localhost
                Log.Write("Tidak bisa listen di semua alamat (" + ex.Message + "). Jalankan 'IproNvrServer install' sebagai Administrator. Sementara hanya localhost.");
                listener = new HttpListener();
                listener.Prefixes.Add("http://localhost:" + cfg.Port + "/");
                listener.Start();
            }
            stop = false;
            loop = new Thread(Loop) { IsBackground = true, Name = "http" };
            loop.Start();
            Log.Write("Server berjalan di port " + cfg.Port + ", data: " + cfg.DataDir);
        }

        // ---------- pratinjau live (MJPEG) ----------

        class Preview { public string Url, Error = ""; public DateTime Expires; }
        readonly Dictionary<string, Preview> previews = new Dictionary<string, Preview>();
        readonly List<Process> streams = new List<Process>();
        const int MaxStreams = 4, MaxStreamSeconds = 600;

        string NewKey()
        {
            var b = new byte[12];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>Body: nvr_id, ip_address, cam_user, cam_pass, rtsp_url (nilai form saat ini, belum harus tersimpan).</summary>
        string MakePreview(Dictionary<string, object> b, out string error)
        {
            error = null;
            Func<string, string> g = delegate(string k) { object v; return b.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : ""; };
            long nid; long.TryParse(g("nvr_id"), out nid);
            Row nvr = null;
            foreach (Row r in store.List(Schema.ByRoute("nvrs"))) if (Convert.ToInt64(r["id"]) == nid) nvr = r;
            string tpl = g("rtsp_url"), user = g("cam_user"), pass = g("cam_pass");
            if (tpl.Length == 0 && nvr != null) tpl = Convert.ToString(nvr["rtsp_template"]);
            if (user.Length == 0 && nvr != null) { user = Convert.ToString(nvr["cam_user"]); pass = Convert.ToString(nvr["cam_pass"]); }
            string url = Rtsp.Build(tpl, user, pass, g("ip_address"));
            if (url.Length == 0) { error = "No RTSP URL yet: fill in the camera IP and RTSP URL (or the RTSP template in the NVR data), or run Detect."; return null; }
            string key = NewKey();
            lock (previews)
            {
                var dead = new List<string>();
                foreach (KeyValuePair<string, Preview> p in previews) if (p.Value.Expires < DateTime.UtcNow) dead.Add(p.Key);
                foreach (string k in dead) previews.Remove(k);
                previews[key] = new Preview { Url = url, Expires = DateTime.UtcNow.AddMinutes(10) };
            }
            return key;
        }

        void SetPreviewError(Preview pv, string e) { lock (previews) pv.Error = e; }

        void Stream(HttpListenerContext ctx)
        {
            HttpListenerResponse rs = ctx.Response;
            Preview pv;
            string key = ctx.Request.QueryString["k"] ?? "";
            lock (previews) { if (!previews.TryGetValue(key, out pv) || pv.Expires < DateTime.UtcNow) pv = null; }
            if (pv == null) { Err(rs, 404, "Preview expired, click Live again."); return; }
            string exe = disc.FindFfmpeg();
            if (exe == null) { string m = "ffmpeg tidak ditemukan di server (letakkan ffmpeg.exe di folder server atau isi FfmpegPath di server.json)."; SetPreviewError(pv, m); Err(rs, 500, m); return; }
            int w = 640, fps = 8;
            int.TryParse(ctx.Request.QueryString["w"], out w); if (w < 160 || w > 1280) w = 640;
            bool rtsp = pv.Url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase);
            string args = "-hide_banner -loglevel error " + (rtsp ? "-rtsp_transport tcp -fflags nobuffer -flags low_delay " : "-re ")
                + "-i \"" + pv.Url.Replace("\"", "%22") + "\" -an -vf scale=" + w + ":-2 -r " + fps + " -q:v 6 -f mpjpeg pipe:1";
            Process p;
            lock (streams)
            {
                if (streams.Count >= MaxStreams) { string m = "Terlalu banyak pratinjau live bersamaan (maks " + MaxStreams + "). Tutup yang lain dulu."; SetPreviewError(pv, m); Err(rs, 429, m); return; }
                var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                p = Process.Start(psi);
                streams.Add(p);
            }
            var errText = new StringBuilder();
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null && errText.Length < 4000) lock (errText) errText.AppendLine(e.Data); };
            p.BeginErrorReadLine();
            try
            {
                System.IO.Stream so = p.StandardOutput.BaseStream;
                var buf = new byte[65536];
                Task<int> first = so.ReadAsync(buf, 0, buf.Length);
                int n = 0;
                if (!first.Wait(20000) || (n = first.Result) <= 0)
                {
                    try { p.Kill(); } catch { }
                    string last = "";
                    lock (errText) foreach (string line in errText.ToString().Split('\n')) if (line.Trim().Length > 0) last = line.Trim();
                    bool exited = false;
                    try { exited = p.WaitForExit(500); } catch { }
                    string m = (exited ? "Gagal membuka stream kamera" : "Kamera tidak memberi gambar dalam 20 detik") + (last.Length > 0 ? ": " + last : ".");
                    if (pv.Url.Contains("@")) m = m.Replace(pv.Url, "(url)");
                    SetPreviewError(pv, m);
                    Err(rs, 502, m);
                    return;
                }
                rs.SendChunked = true;
                rs.StatusCode = 200;
                rs.ContentType = "multipart/x-mixed-replace;boundary=ffmpeg";
                rs.Headers["Cache-Control"] = "no-store";
                DateTime end = DateTime.UtcNow.AddSeconds(MaxStreamSeconds);
                while (n > 0 && DateTime.UtcNow < end)
                {
                    rs.OutputStream.Write(buf, 0, n);
                    rs.OutputStream.Flush();
                    n = so.Read(buf, 0, buf.Length);
                }
            }
            catch { /* browser menutup gambar: normal */ }
            finally
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
                lock (streams) streams.Remove(p);
                try { p.Dispose(); } catch { }
            }
        }

        public void Stop()
        {
            lock (streams) foreach (Process p in streams) { try { p.Kill(); } catch { } }
            stop = true;
            try { listener.Stop(); listener.Close(); } catch { }
        }

        void Loop()
        {
            while (!stop)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { if (stop) return; Thread.Sleep(200); continue; }
                ThreadPool.QueueUserWorkItem(delegate { Handle(ctx); });
            }
        }

        // ---------- util ----------

        static void Send(HttpListenerResponse r, int code, string type, string body)
        {
            byte[] b = Encoding.UTF8.GetBytes(body ?? "");
            r.StatusCode = code;
            r.ContentType = type + "; charset=utf-8";
            r.ContentLength64 = b.Length;
            r.Headers["Cache-Control"] = "no-store";
            r.OutputStream.Write(b, 0, b.Length);
        }

        void Json(HttpListenerResponse r, int code, object o) { Send(r, code, "application/json", json.Serialize(o)); }

        void Err(HttpListenerResponse r, int code, string msg)
        {
            var o = new Dictionary<string, object>();
            o["error"] = msg;
            Json(r, code, o);
        }

        Dictionary<string, object> ReadBody(HttpListenerRequest rq)
        {
            using (var sr = new StreamReader(rq.InputStream, Encoding.UTF8))
            {
                string s = sr.ReadToEnd();
                if (s.Length == 0) return new Dictionary<string, object>();
                return json.Deserialize<Dictionary<string, object>>(s);
            }
        }

        Session Auth(HttpListenerRequest rq)
        {
            string h = rq.Headers["Authorization"] ?? "";
            string tok;
            if (h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) tok = h.Substring(7).Trim();
            else if (rq.Url.AbsolutePath == "/api/stream") tok = rq.QueryString["t"] ?? "";   // <img> tidak bisa mengirim header
            else return null;
            lock (sessions)
            {
                Session s;
                if (!sessions.TryGetValue(tok, out s)) return null;
                if (s.Expires < DateTime.UtcNow) { sessions.Remove(tok); return null; }
                s.Expires = DateTime.UtcNow.AddDays(cfg.TokenDays);   // sliding
                return s;
            }
        }

        string NewToken(Row user)
        {
            var b = new byte[32];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            string tok = BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
            lock (sessions)
            {
                // buang token kedaluwarsa
                var dead = new List<string>();
                foreach (KeyValuePair<string, Session> p in sessions) if (p.Value.Expires < DateTime.UtcNow) dead.Add(p.Key);
                foreach (string k in dead) sessions.Remove(k);
                sessions[tok] = new Session { User = user, Expires = DateTime.UtcNow.AddDays(cfg.TokenDays) };
            }
            return tok;
        }

        bool Locked(string ip)
        {
            lock (fails)
            {
                int[] f;
                if (!fails.TryGetValue(ip, out f)) return false;
                if (Environment.TickCount - f[1] > 60000) { fails.Remove(ip); return false; }
                return f[0] >= 5;
            }
        }

        void Fail(string ip)
        {
            lock (fails)
            {
                int[] f;
                if (!fails.TryGetValue(ip, out f)) { f = new int[2]; fails[ip] = f; }
                f[0]++; f[1] = Environment.TickCount;
            }
        }

        static bool IsAdmin(Session s) { return Convert.ToInt64(s.User["is_admin"]) == 1; }

        // ---------- routing ----------

        void Handle(HttpListenerContext ctx)
        {
            HttpListenerRequest rq = ctx.Request;
            HttpListenerResponse rs = ctx.Response;
            try
            {
                string path = rq.Url.AbsolutePath;
                string ip = rq.RemoteEndPoint != null ? rq.RemoteEndPoint.Address.ToString() : "?";
                if (path == "/" || path == "/index.html") { Send(rs, 200, "text/html", AdminPage.Html); return; }
                if (path == "/asm-ca.cer")   // public certificate of the ASM300 proxy CA (no secret in it); install it on the ASM300 PC
                {
                    string cf = AsmProbe.ProxyCerts.CaFile(System.IO.Path.Combine(cfg.DataDir, "asmproxy"));
                    if (!System.IO.File.Exists(cf)) { Err(rs, 404, "No CA certificate yet: give an NVR an ASM300 proxy address on the admin page first."); return; }
                    byte[] cb = System.IO.File.ReadAllBytes(cf);
                    rs.StatusCode = 200; rs.ContentType = "application/x-x509-ca-cert";
                    rs.Headers["Content-Disposition"] = "attachment; filename=\"IproNvrServer-ASM-CA.cer\"";
                    rs.ContentLength64 = cb.Length; rs.OutputStream.Write(cb, 0, cb.Length);
                    return;
                }
                if (path == "/api/ping") { Json(rs, 200, new Dictionary<string, object> { { "ok", true }, { "version", store.Version } }); return; }
                if (path == "/api/login" && rq.HttpMethod == "POST")
                {
                    if (Locked(ip)) { Err(rs, 429, "Too many attempts, try again in 1 minute."); return; }
                    Dictionary<string, object> b = ReadBody(rq);
                    object n, p;
                    b.TryGetValue("name", out n); b.TryGetValue("pass", out p);
                    Row u = store.Login(Convert.ToString(n), Convert.ToString(p));
                    if (u == null) { Fail(ip); Log.Write("Login gagal: " + n + " dari " + ip); Audit.Add(Convert.ToString(n), ip, "login failed", ""); Err(rs, 401, "Wrong username or password."); return; }
                    Log.Write("Login: " + u["name"] + " dari " + ip); Audit.Add(Convert.ToString(u["name"]), ip, "login", "");
                    var o = new Dictionary<string, object>();
                    o["token"] = NewToken(u);
                    o["user"] = u;
                    Json(rs, 200, o);
                    return;
                }
                if (!path.StartsWith("/api/", StringComparison.Ordinal)) { Err(rs, 404, "Not found."); return; }

                Session s = Auth(rq);
                if (s == null) { Err(rs, 401, "Not signed in."); return; }

                string[] seg = path.Substring(5).Trim('/').Split('/');
                string head = seg[0];

                if (head == "version") { Json(rs, 200, new Dictionary<string, object> { { "version", store.Version } }); return; }
                if (head == "me") { Json(rs, 200, s.User); return; }
                if (head == "logout")
                {
                    string h = rq.Headers["Authorization"].Substring(7).Trim();
                    lock (sessions) sessions.Remove(h);
                    Json(rs, 200, new Dictionary<string, object> { { "ok", true } });
                    return;
                }
                if (head == "schema") { Json(rs, 200, SchemaInfo()); return; }
                if (head == "config")
                {
                    // seluruh konfigurasi dalam satu respons: dipakai client untuk sinkron (cache lokal)
                    long ver = store.Version;
                    var o = new Dictionary<string, object>();
                    o["version"] = ver;
                    foreach (TableDef t in Schema.Tables)
                    {
                        if (t.AdminOnlyRead && !IsAdmin(s)) continue;
                        o[t.Route] = store.List(t);
                    }
                    Json(rs, 200, o);
                    return;
                }

                if (head == "audit")
                {
                    if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                    int an = 300; int.TryParse(rq.QueryString["n"], out an); if (an < 1 || an > 2000) an = 300;
                    Json(rs, 200, Audit.List(an, rq.QueryString["q"]));
                    return;
                }
                if (head == "status") { Json(rs, 200, SystemStatus()); return; }
                if (head == "report-xlsx")
                {
                    long rid; long.TryParse(rq.QueryString["id"], out rid);
                    byte[] xb = ReportXlsx(rid, rq.QueryString["probe"] == "1", out string xname);
                    if (xb == null) { Err(rs, 404, "Report not found."); return; }
                    rs.StatusCode = 200;
                    rs.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                    rs.Headers["Content-Disposition"] = "attachment; filename=\"" + xname + "\"";
                    rs.Headers["Cache-Control"] = "no-store";
                    rs.ContentLength64 = xb.Length;
                    rs.OutputStream.Write(xb, 0, xb.Length);
                    Audit.Add(Convert.ToString(s.User["name"]), ip, "export report", xname);
                    return;
                }
                if (head == "report") { Json(rs, 200, CameraReport(rq.QueryString["probe"] == "1")); return; }
                if (head == "relay")
                {
                    if (relay == null) { Json(rs, 200, new Dictionary<string, object> { { "enabled", false }, { "status", "Relay tidak aktif" } }); return; }
                    if (rq.HttpMethod == "POST")
                    {
                        if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                        if (rq.QueryString["restart"] == "1")
                        {
                            string rst = relay.Restart();
                            Audit.Add(s.User["name"] + "", ip, "relay restart", rst);
                            Json(rs, 200, new Dictionary<string, object> { { "ok", relay.Running }, { "enabled", relay.Running }, { "status", rst } });
                            return;
                        }
                        relay.Resync();
                        Audit.Add(s.User["name"] + "", ip, "relay resync", "");
                        Json(rs, 200, new Dictionary<string, object> { { "ok", true } });
                        return;
                    }
                    Json(rs, 200, relay.Info(IsAdmin(s)));
                    return;
                }
                if (head == "stream") { Stream(ctx); return; }
                if (head == "preview")
                {
                    if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                    if (rq.HttpMethod == "POST")
                    {
                        string pe;
                        string k = MakePreview(ReadBody(rq), out pe);
                        if (k == null) { Err(rs, 400, pe); return; }
                        Json(rs, 200, new Dictionary<string, object> { { "key", k } });
                        return;
                    }
                    Preview pp;
                    lock (previews) { previews.TryGetValue(seg.Length > 1 ? seg[1] : "", out pp); }
                    Json(rs, 200, new Dictionary<string, object> { { "error", pp == null ? "Preview expired." : pp.Error } });
                    return;
                }
                if (head == "ip-template" && rq.HttpMethod == "GET")
                {
                    if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                    byte[] xb = BuildIpTemplate();
                    rs.StatusCode = 200;
                    rs.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                    rs.Headers["Content-Disposition"] = "attachment; filename=\"ip-kamera.xlsx\"";
                    rs.Headers["Cache-Control"] = "no-store";
                    rs.ContentLength64 = xb.Length;
                    rs.OutputStream.Write(xb, 0, xb.Length);
                    return;
                }
                if (head == "import-ip" && rq.HttpMethod == "POST")
                {
                    if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                    string ie;
                    object ir = ImportIps(ReadBody(rq), s.User["name"] + "", out ie);
                    if (ir == null) { Err(rs, 400, ie); return; }
                    Audit.Add(s.User["name"] + "", ip, "camera IP import", "");
                    Json(rs, 200, ir);
                    return;
                }
                if (head == "nvr-cameras" && rq.HttpMethod == "POST")
                {
                    if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                    string fe;
                    object fr = FetchNvrCameras(ReadBody(rq), s.User["name"] + "", out fe);
                    if (fr == null) { Err(rs, 400, fe); return; }
                    Json(rs, 200, fr);
                    return;
                }
                if (head == "discover" && rq.HttpMethod == "POST")
                {
                    if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                    Dictionary<string, object> b = ReadBody(rq);
                    string e;
                    string jid = disc.Start(b, s.User["name"] + "", out e);
                    if (jid == null) { Err(rs, 400, e); return; }
                    Audit.Add(s.User["name"] + "", ip, "RTSP detection", "job " + jid);
                    Json(rs, 200, new Dictionary<string, object> { { "job", jid } });
                    return;
                }
                if (head == "wizard")
                {
                    if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                    if (rq.HttpMethod == "POST")
                    {
                        string we;
                        string wj = wiz.Start(ReadBody(rq), s.User["name"] + "", out we);
                        if (wj == null) { Err(rs, 400, we); return; }
                        Audit.Add(s.User["name"] + "", ip, "add-devices wizard", "scan job " + wj);
                        Json(rs, 200, new Dictionary<string, object> { { "job", wj } });
                        return;
                    }
                    if (seg.Length < 2) { Json(rs, 200, new Dictionary<string, object> { { "subnets", WizardManager.LocalSubnets() } }); return; }
                    if (rq.HttpMethod == "DELETE") { wiz.Cancel(seg[1]); Json(rs, 200, new Dictionary<string, object> { { "ok", true } }); return; }
                    object wo = wiz.Get(seg[1]);
                    if (wo == null) { Err(rs, 404, "Scan not found."); return; }
                    Json(rs, 200, wo);
                    return;
                }
                if (head == "wizard-add" && rq.HttpMethod == "POST")
                {
                    if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                    string ae;
                    object ar = wiz.Add(ReadBody(rq), out ae);
                    if (ar == null) { Err(rs, 400, ae); return; }
                    var ad = (Dictionary<string, object>)ar;
                    Audit.Add(s.User["name"] + "", ip, "add-devices wizard", ad["added"] + " cameras added to NVR #" + ad["nvr_id"]);
                    ad["version"] = store.Version;
                    Json(rs, 200, ar);
                    return;
                }
                if (head == "jobs")
                {
                    if (seg.Length < 2) { Json(rs, 200, disc.Latest()); return; }
                    if (rq.HttpMethod == "DELETE")
                    {
                        if (!IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                        disc.Cancel(seg[1]);
                        Json(rs, 200, new Dictionary<string, object> { { "ok", true } });
                        return;
                    }
                    object jo = disc.Get(seg[1]);
                    if (jo == null) { Err(rs, 404, "Job not found."); return; }
                    Json(rs, 200, jo);
                    return;
                }

                TableDef td = Schema.ByRoute(head);
                if (td == null) { Err(rs, 404, "Not found."); return; }

                if (rq.HttpMethod == "GET")
                {
                    if (td.AdminOnlyRead && !IsAdmin(s)) { Err(rs, 403, "Admins only."); return; }
                    Json(rs, 200, store.List(td));
                    return;
                }
                // tulis: hanya admin
                if (!IsAdmin(s)) { Err(rs, 403, "Only admins can change the configuration."); return; }
                if (rq.HttpMethod == "POST" || rq.HttpMethod == "PUT")
                {
                    Dictionary<string, object> wb = ReadBody(rq);
                    long id = store.Upsert(td, wb);
                    Log.Write(s.User["name"] + " simpan " + td.Route + " #" + id);
                    Audit.Add(s.User["name"] + "", ip, (wb.ContainsKey("id") ? "edit " : "add ") + td.Route, "#" + id + (wb.ContainsKey("name") ? " " + wb["name"] : ""));
                    Json(rs, 200, new Dictionary<string, object> { { "id", id }, { "version", store.Version } });
                    return;
                }
                if (rq.HttpMethod == "DELETE")
                {
                    long id;
                    if (seg.Length < 2 || !long.TryParse(seg[1], out id)) { Err(rs, 400, "id required: DELETE /api/" + head + "/{id}"); return; }
                    store.Delete(td, id);
                    Log.Write(s.User["name"] + " hapus " + td.Route + " #" + id);
                    Audit.Add(s.User["name"] + "", ip, "delete " + td.Route, "#" + id);
                    Json(rs, 200, new Dictionary<string, object> { { "ok", true }, { "version", store.Version } });
                    return;
                }
                Err(rs, 405, "Method not supported.");
            }
            catch (Exception ex)
            {
                Log.Write("Error " + ctx.Request.HttpMethod + " " + ctx.Request.Url.AbsolutePath + ": " + ex.Message);
                try { Err(rs, ex is InvalidOperationException ? 400 : 500, ex.Message); } catch { }
            }
            finally
            {
                try { rs.OutputStream.Close(); } catch { }
            }
        }

        static string RS(Row r, string k) { object o; return r.TryGetValue(k, out o) && o != null ? Convert.ToString(o) : ""; }
        static long RL(Row r, string k) { object o; long v; return r.TryGetValue(k, out o) && o != null && long.TryParse(Convert.ToString(o), out v) ? v : 0; }

        /// <summary>Dashboard kesehatan sistem (seperti System Dashboard XProtect): server, relay, ringkasan per NVR, kamera bermasalah.</summary>
        object SystemStatus()
        {
            var o = new Dictionary<string, object>();
            var srv = new Dictionary<string, object>();
            try
            {
                Process pr = Process.GetCurrentProcess();
                srv["started"] = pr.StartTime.ToString("yyyy-MM-dd HH:mm:ss");
                srv["uptime"] = (long)(DateTime.Now - pr.StartTime).TotalSeconds;
                srv["memMB"] = pr.WorkingSet64 / 1048576;
            }
            catch { }
            srv["version"] = store.Version;
            srv["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            lock (sessions) srv["sessions"] = sessions.Count;
            try
            {
                long dbBytes = 0;
                foreach (string f in Directory.GetFiles(cfg.DataDir, "*.db*")) dbBytes += new FileInfo(f).Length;
                srv["dbMB"] = Math.Round(dbBytes / 1048576.0, 1);
                var di = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(cfg.DataDir)));
                srv["diskFreeGB"] = Math.Round(di.AvailableFreeSpace / 1073741824.0, 1);
                srv["diskTotalGB"] = Math.Round(di.TotalSize / 1073741824.0, 1);
            }
            catch { }
            o["server"] = srv;

            Dictionary<string, long[]> live = relay != null ? relay.LivePaths() : new Dictionary<string, long[]>();
            bool relayOn = relay != null && live.Count > 0;
            long readers = 0, readyPaths = 0;
            foreach (long[] v in live.Values) { readers += v[1]; if (v[0] == 1) readyPaths++; }
            var ro = relay == null ? new Dictionary<string, object> { { "enabled", false } } : relay.Info(false);
            ro.Remove("user"); ro.Remove("pass");
            ro["livePaths"] = live.Count; ro["readyPaths"] = readyPaths; ro["readers"] = readers;
            o["relay"] = ro;

            var nvrs = store.List(Schema.ByRoute("nvrs"));
            var cams = store.List(Schema.ByRoute("cameras"));
            var byNvr = new Dictionary<long, Row>();
            foreach (Row n in nvrs) byNvr[RL(n, "id")] = n;
            var per = new Dictionary<long, long[]>();     // id -> [kamera, dengan rtsp, reg ok, reg error, relay siap]
            foreach (Row n in nvrs) per[RL(n, "id")] = new long[5];
            var problems = new List<object>();
            var codecs = new Dictionary<string, int>();
            long withRtsp = 0, regOk = 0, regErr = 0;
            foreach (Row c in cams)
            {
                Row n; long nid = RL(c, "nvr_id");
                if (!byNvr.TryGetValue(nid, out n)) continue;
                long[] p = per[nid];
                p[0]++;
                bool hasUrl = RS(c, "rtsp_url").Length > 0;
                if (hasUrl) { p[1]++; withRtsp++; }
                long reg = RL(c, "reg_status");
                if (reg == 1) { p[2]++; regOk++; } else if (reg == 2) { p[3]++; regErr++; }
                string cd = RS(c, "codec").ToLowerInvariant(); if (cd.Length == 0) cd = "-";
                int cc; codecs.TryGetValue(cd, out cc); codecs[cd] = cc + 1;
                string why = null;
                long[] lv = null;
                if (!hasUrl) why = "No RTSP URL yet (run Detect)";
                else if (reg == 2) why = "NVR reports a camera error";
                if (relayOn)
                {
                    string pn = MediaMtxRelay.PathName(RS(n, "host"), (int)RL(n, "port"), (int)RL(c, "channel"), false);
                    if (live.TryGetValue(pn, out lv))
                    {
                        if (lv[0] == 1) p[4]++;
                        else if (why == null && lv[1] > 0) why = "Relay: stream not ready, but there are viewers";
                    }
                }
                if (why != null && problems.Count < 200)
                    problems.Add(new Dictionary<string, object> { { "nvr", RS(n, "name") }, { "ch", RL(c, "channel") }, { "name", RS(c, "name") }, { "why", why } });
            }
            var perList = new List<object>();
            foreach (Row n in nvrs)
            {
                long[] p = per[RL(n, "id")];
                perList.Add(new Dictionary<string, object> { { "id", RL(n, "id") }, { "name", RS(n, "name") }, { "host", RS(n, "host") }, { "cams", p[0] }, { "rtsp", p[1] }, { "ok", p[2] }, { "err", p[3] }, { "ready", p[4] } });
            }
            o["nvrs"] = perList;
            o["problems"] = problems;
            o["codecs"] = codecs;
            o["totals"] = new Dictionary<string, object> { { "nvrs", nvrs.Count }, { "cameras", cams.Count }, { "rtsp", withRtsp }, { "regOk", regOk }, { "regErr", regErr } };
            return o;
        }

        /// <summary>Laporan semua kamera + statusnya. probe=1: cek TCP langsung ke kamera (port RTSP) secara paralel.</summary>
        object CameraReport(bool probe)
        {
            var nvrs = store.List(Schema.ByRoute("nvrs"));
            var cams = store.List(Schema.ByRoute("cameras"));
            var byNvr = new Dictionary<long, Row>();
            foreach (Row n in nvrs) byNvr[RL(n, "id")] = n;
            Dictionary<string, long[]> live = relay != null ? relay.LivePaths() : new Dictionary<string, long[]>();
            var rows = new List<Dictionary<string, object>>();
            var targets = new List<KeyValuePair<Dictionary<string, object>, string[]>>();
            foreach (Row c in cams)
            {
                Row n; if (!byNvr.TryGetValue(RL(c, "nvr_id"), out n)) continue;
                string url = RS(c, "rtsp_url");
                long reg = RL(c, "reg_status");
                string relayState = "n/a"; long viewers = 0;
                if (relay != null && live.Count > 0)
                {
                    long[] lv;
                    if (live.TryGetValue(MediaMtxRelay.PathName(RS(n, "host"), (int)RL(n, "port"), (int)RL(c, "channel"), false), out lv)) { relayState = lv[0] == 1 ? "ready" : "not ready"; viewers = lv[1]; }
                    else relayState = "idle";
                }
                string host = RS(c, "ip_address"); int port = 554;
                try { if (url.Length > 0) { var u = new Uri(url); if (u.Host.Length > 0) host = u.Host; if (u.Port > 0) port = u.Port; } } catch { }
                var o = new Dictionary<string, object> {
                    { "nvr_id", RL(n, "id") }, { "nvr", RS(n, "name") }, { "nvr_host", RS(n, "host") }, { "channel", RL(c, "channel") }, { "name", RS(c, "name") }, { "ip", host },
                    { "location", RS(c, "location") }, { "codec", RS(c, "codec") }, { "res", RL(c, "width") > 0 ? RL(c, "width") + "x" + RL(c, "height") : "" },
                    { "rtsp", url.Length > 0 }, { "nvr_status", reg == 1 ? "normal" : reg == 2 ? "error" : "unknown" },
                    { "relay", relayState }, { "viewers", viewers }, { "reach", probe ? "checking" : "" } };
                rows.Add(o);
                if (probe && host.Length > 0) targets.Add(new KeyValuePair<Dictionary<string, object>, string[]>(o, new[] { host, port.ToString() }));
                else if (probe) o["reach"] = "no address";
            }
            long ms = 0;
            if (probe)
            {
                var sw = Stopwatch.StartNew();
                Parallel.ForEach(targets, new ParallelOptions { MaxDegreeOfParallelism = 24 }, kv =>
                {
                    bool ok = false; int rtt = 0;
                    try
                    {
                        var s2 = Stopwatch.StartNew();
                        using (var tc = new System.Net.Sockets.TcpClient())
                        {
                            var ar = tc.BeginConnect(kv.Value[0], int.Parse(kv.Value[1]), null, null);
                            ok = ar.AsyncWaitHandle.WaitOne(900) && tc.Connected;
                            rtt = (int)s2.ElapsedMilliseconds;
                        }
                    }
                    catch { ok = false; }
                    kv.Key["reach"] = ok ? "reachable" : "unreachable"; kv.Key["rtt"] = ok ? rtt : 0;
                });
                ms = sw.ElapsedMilliseconds;
            }
            // status keseluruhan: error > warning > ok > unknown
            foreach (var o in rows)
            {
                string st = "ok", why = "";
                string reach = Convert.ToString(o["reach"]), ns = Convert.ToString(o["nvr_status"]);
                if (reach == "unreachable") { st = "error"; why = "Camera not reachable from the server"; }
                else if (ns == "error") { st = "error"; why = "NVR reports a camera error"; }
                else if (!(bool)o["rtsp"]) { st = "warning"; why = "No RTSP URL yet"; }
                else if (Convert.ToString(o["relay"]) == "not ready" && Convert.ToInt64(o["viewers"]) > 0) { st = "warning"; why = "Relay stream not ready"; }
                else if (ns == "unknown" && reach != "reachable") { st = "unknown"; why = "Not checked yet"; }
                o["status"] = st; o["why"] = why;
            }
            return new Dictionary<string, object> { { "time", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") }, { "probed", probe }, { "probe_ms", ms }, { "rows", rows } };
        }

        /// <summary>Ekspor laporan buatan pengguna ke Excel: sheet Summary + satu sheet per grup kamera.</summary>
        byte[] ReportXlsx(long id, bool probe, out string fileName)
        {
            fileName = "report.xlsx";
            Row rep = null;
            foreach (Row r in store.List(Schema.ByRoute("reports"))) if (RL(r, "id") == id) rep = r;
            if (rep == null) return null;
            var groups = new List<KeyValuePair<string, string[]>>();
            try
            {
                object parsed = json.DeserializeObject(RS(rep, "def").Length > 0 ? RS(rep, "def") : "[]");
                var arr = parsed as System.Collections.IEnumerable;
                if (arr != null)
                    foreach (object g in arr)
                    {
                        var d = g as Dictionary<string, object>; if (d == null) continue;
                        object nm, cs; d.TryGetValue("name", out nm); d.TryGetValue("cams", out cs);
                        groups.Add(new KeyValuePair<string, string[]>(Convert.ToString(nm), (Convert.ToString(cs) ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)));
                    }
            }
            catch { }
            var data = (Dictionary<string, object>)CameraReport(probe);
            var byTok = new Dictionary<string, Dictionary<string, object>>();
            foreach (var o in (List<Dictionary<string, object>>)data["rows"]) byTok[Convert.ToString(o["nvr_id"]) + ":" + Convert.ToString(o["channel"])] = o;
            string rname = RS(rep, "name");
            string when = Convert.ToString(data["time"]);
            Func<string, int> sty = s => s == "ok" ? 3 : s == "error" ? 5 : s == "warning" ? 4 : 6;
            Func<string, string> lbl = s => s == "ok" ? "Good" : s == "error" ? "Error" : s == "warning" ? "Warning" : "Unknown";

            var book = new XlsxBook();
            var sum = book.Add("Summary");
            sum.Widths = new double[] { 34, 12, 10, 10, 10, 10 };
            sum.Row(new XlsxCell(rname, 1));
            sum.Row(new XlsxCell("Generated: " + when + (probe ? "  (connectivity checked from the server)" : "  (connectivity not checked)"), 0));
            sum.Blank();
            sum.Row(new XlsxCell("Group", 2), new XlsxCell("Cameras", 2), new XlsxCell("Good", 2), new XlsxCell("Warning", 2), new XlsxCell("Error", 2), new XlsxCell("Unknown", 2));
            long tot = 0, tg = 0, tw = 0, te = 0, tu = 0;
            var sheets = new List<KeyValuePair<string, List<Dictionary<string, object>>>>();
            foreach (var g in groups)
            {
                var rows = new List<Dictionary<string, object>>();
                foreach (string tk in g.Value) { Dictionary<string, object> o; if (byTok.TryGetValue(tk.Trim(), out o)) rows.Add(o); }
                int c1 = 0, c2 = 0, c3 = 0, c4 = 0;
                foreach (var o in rows) { string st = Convert.ToString(o["status"]); if (st == "ok") c1++; else if (st == "warning") c2++; else if (st == "error") c3++; else c4++; }
                sum.Row(new XlsxCell(g.Key, 0), new XlsxCell(rows.Count, 0), new XlsxCell(c1, c1 > 0 ? 3 : 0), new XlsxCell(c2, c2 > 0 ? 4 : 0), new XlsxCell(c3, c3 > 0 ? 5 : 0), new XlsxCell(c4, c4 > 0 ? 6 : 0));
                tot += rows.Count; tg += c1; tw += c2; te += c3; tu += c4;
                sheets.Add(new KeyValuePair<string, List<Dictionary<string, object>>>(g.Key, rows));
            }
            sum.Row(new XlsxCell("Total", 7), new XlsxCell(tot, 7), new XlsxCell(tg, 7), new XlsxCell(tw, 7), new XlsxCell(te, 7), new XlsxCell(tu, 7));
            string[] heads = { "No", "Camera", "NVR", "Ch", "IP", "Location", "Codec", "Resolution", "Status", "NVR says", "RTSP", "Relay", "Reach (ms)", "Note" };
            foreach (var g in sheets)
            {
                var sh = book.Add(g.Key);
                sh.Widths = new double[] { 5, 26, 24, 6, 16, 20, 9, 12, 11, 11, 7, 12, 11, 38 };
                sh.Row(new XlsxCell(rname + " - " + g.Key, 1));
                sh.Row(new XlsxCell("Generated: " + when + "   Cameras: " + g.Value.Count, 0));
                sh.Blank();
                var hr = new List<XlsxCell>(); foreach (string h in heads) hr.Add(new XlsxCell(h, 2)); sh.Rows.Add(hr);
                sh.FreezeRow = 4;
                int n = 0;
                foreach (var o in g.Value)
                {
                    n++;
                    string st = Convert.ToString(o["status"]);
                    string reach = Convert.ToString(o["reach"]);
                    sh.Row(new XlsxCell(n, 0), new XlsxCell(Convert.ToString(o["name"]), 0), new XlsxCell(Convert.ToString(o["nvr"]), 0), new XlsxCell(Convert.ToInt64(o["channel"]), 0),
                        new XlsxCell(Convert.ToString(o["ip"]), 0), new XlsxCell(Convert.ToString(o["location"]), 0), new XlsxCell(Convert.ToString(o["codec"]), 0), new XlsxCell(Convert.ToString(o["res"]), 0),
                        new XlsxCell(lbl(st), sty(st)), new XlsxCell(Convert.ToString(o["nvr_status"]), 0), new XlsxCell((bool)o["rtsp"] ? "yes" : "no", 0),
                        new XlsxCell(Convert.ToString(o["relay"]), 0),
                        reach == "reachable" ? new XlsxCell(Convert.ToInt64(o["rtt"]), 0) : new XlsxCell(reach == "unreachable" ? "no" : "-", 0),
                        new XlsxCell(Convert.ToString(o["why"]), 0));
                }
            }
            var safe = new StringBuilder();
            foreach (char c in rname) safe.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            fileName = (safe.Length > 0 ? safe.ToString() : "report") + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx";
            return book.ToBytes();
        }

        object SchemaInfo()
        {
            var l = new List<object>();
            foreach (TableDef t in Schema.Tables)
            {
                var cols = new List<object>();
                foreach (Col c in t.Cols)
                    cols.Add(new Dictionary<string, object> { { "name", c.Name }, { "kind", c.Kind.ToString() }, { "secret", c.Secret } });
                l.Add(new Dictionary<string, object> { { "route", t.Route }, { "cols", cols }, { "password", t.Table == "app_user" } });
            }
            return l;
        }
    }
}
