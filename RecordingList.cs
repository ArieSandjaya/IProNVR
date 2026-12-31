using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace IproNvrTool
{
    /// <summary>Satu bagian rekaman dari httpdl.cgi KIND=LIST.</summary>
    public class RecSegment
    {
        public string Id = "";
        public DateTime StartUtc, EndUtc;
        public string Type = "";       // mis. SCH (jadwal)
        public string Codec = "";      // mis. 264
        public int Camera;
    }

    /// <summary>Pembaca balasan KIND=LIST. Isinya tidak dirinci di spec; dari NVR berupa teks biasa, satu baris per bagian:
    /// "id:yyyyMMdd HHmmss  +0700:mmss:SCH:ALM000:V:-:CAM001:264:0000:2BE5B000" (jam setempat NVR + zona; mmss = lama rekaman).</summary>
    public static class RecList
    {
        static readonly Regex Line = new Regex(@"^\s*([0-9A-Za-z]+):(\d{8}) (\d{6})\s*([+-])(\d{2})(\d{2}):(\d{2})(\d{2}):(.*?)\s*$");

        public class Result
        {
            public readonly List<RecSegment> Segments = new List<RecSegment>();
            public string Error = "";     // kosong = berhasil (daftar boleh kosong: tidak ada rekaman)
            public bool Busy;
            public string Text = "";      // baris asli
        }

        public static RecSegment ParseLine(string line)
        {
            Match m = Line.Match(line ?? "");
            if (!m.Success) return null;
            DateTime local;
            if (!DateTime.TryParseExact(m.Groups[2].Value + m.Groups[3].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out local)) return null;
            int offset = int.Parse(m.Groups[5].Value) * 60 + int.Parse(m.Groups[6].Value);
            if (m.Groups[4].Value == "-") offset = -offset;
            int min = int.Parse(m.Groups[7].Value), sec = int.Parse(m.Groups[8].Value);
            if (sec > 59) return null;
            var s = new RecSegment();
            s.Id = m.Groups[1].Value;
            s.StartUtc = DateTime.SpecifyKind(local.AddMinutes(-offset), DateTimeKind.Utc);
            s.EndUtc = s.StartUtc.AddSeconds(min * 60 + sec);
            string[] f = m.Groups[9].Value.Split(':');
            s.Type = f[0];
            for (int i = 0; i < f.Length; i++)
            {
                int cam;
                if (!f[i].StartsWith("CAM", StringComparison.Ordinal) || !int.TryParse(f[i].Substring(3), out cam)) continue;
                s.Camera = cam;
                if (i + 1 < f.Length) s.Codec = f[i + 1];
                break;
            }
            return s;
        }

        static void AddLines(Result r, string text)
        {
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r', '\0');
                RecSegment s = ParseLine(line);
                if (s == null) continue;
                r.Segments.Add(s);
                r.Text += line + "\r\n";
            }
        }

        /// <summary>Isi respon utuh: teks biasa, atau multipart dengan status rekaman.</summary>
        public static Result Parse(byte[] body)
        {
            var r = new Result();
            string text = Encoding.ASCII.GetString(body ?? new byte[0]);
            if (text.TrimStart().StartsWith("--", StringComparison.Ordinal))
            {
                var mr = new MultipartReader(new MemoryStream(body));
                MultipartPart p;
                while ((p = mr.ReadPart()) != null)
                {
                    string status = p.H("X-RecData-Satus");
                    if (status.Length == 0) status = p.H("X-RecData-Status");
                    if (status == "1") return r;
                    if (status == "3") { r.Busy = true; r.Error = "NVR busy (too many simultaneous jobs)."; return r; }
                    if (status.Length > 0 && status != "0") { r.Error = "NVR menolak (status " + status + ")."; return r; }
                    AddLines(r, Encoding.ASCII.GetString(p.Body));
                }
                if (r.Segments.Count == 0) r.Error = "Unrecognized recording list format.";
                return r;
            }
            AddLines(r, text);
            if (r.Segments.Count == 0 && text.Trim('\r', '\n', ' ', '\0').Length > 0)
            {
                string head = text.Replace("\r", " ").Replace("\n", " ").Trim();
                r.Error = "Unrecognized recording list format: " + (head.Length > 80 ? head.Substring(0, 80) : head);
            }
            return r;
        }

        /// <summary>Baca isi respon (daftar rekaman kecil; dibatasi 4 MB).</summary>
        public static byte[] ReadBody(Stream s)
        {
            var ms = new MemoryStream();
            var buf = new byte[16 * 1024];
            int n;
            while (ms.Length < 4 * 1024 * 1024 && (n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
            return ms.ToArray();
        }
    }

    /// <summary>Daftar rekaman Dahua lewat mediaFileFind.cgi (factory.create, findFile, findNextFile, close, destroy).
    /// Waktu dari perangkat = jam lokalnya, diasumsikan sama dengan zona waktu PC (sama seperti playback Dahua).</summary>
    public static class DahuaRecList
    {
        const int MaxPages = 100;      // x 100 file
        const string Find = "/cgi-bin/mediaFileFind.cgi?action=";

        /// <summary>Satu halaman balasan findNextFile (found=N, items[i].StartTime / EndTime / FilePath / Type).
        /// Return nilai "found"; 0 = sudah habis.</summary>
        public static int Parse(string text, int channel, List<RecSegment> into)
        {
            var items = new SortedDictionary<int, Dictionary<string, string>>();
            foreach (Match m in Regex.Matches(text ?? "", @"items\[(\d+)\]\.(StartTime|EndTime|FilePath|Type)[ \t]*=([^\r\n]*)"))
            {
                int i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                Dictionary<string, string> d;
                if (!items.TryGetValue(i, out d)) items[i] = d = new Dictionary<string, string>();
                d[m.Groups[2].Value] = m.Groups[3].Value.Trim();
            }
            foreach (Dictionary<string, string> d in items.Values)
            {
                string a, b, v;
                DateTime from, to;
                if (!d.TryGetValue("StartTime", out a) || !d.TryGetValue("EndTime", out b)) continue;
                if (d.TryGetValue("Type", out v) && v.Equals("jpg", StringComparison.OrdinalIgnoreCase)) continue;
                if (!Time(a, out from) || !Time(b, out to) || to <= from) continue;
                var s = new RecSegment();
                s.Id = d.TryGetValue("FilePath", out v) && v.Length > 0 ? v : a;
                s.StartUtc = from; s.EndUtc = to; s.Camera = channel;
                into.Add(s);
            }
            Match f = Regex.Match(text ?? "", @"found\s*=\s*(\d+)");
            return f.Success ? int.Parse(f.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }

        static bool Time(string text, out DateTime utc)
        {
            DateTime local;
            bool ok = DateTime.TryParseExact(text, "yyyy-M-d H:m:s", CultureInfo.InvariantCulture, DateTimeStyles.None, out local);
            utc = ok ? DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime() : DateTime.MinValue;
            return ok;
        }

        static string Stamp(DateTime utc) { return Uri.EscapeDataString(utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)); }

        static string Short(string text)
        {
            string t = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return t.Length > 80 ? t.Substring(0, 80) : t;
        }

        /// <summary>File rekaman satu kanal dalam rentang. get: GET path -> isi teks (galat jaringan / HTTP dilempar apa adanya).
        /// rejected: alasan bila perangkat menolak pencarian (sebagian firmware juga menolak bila rentangnya kosong).</summary>
        public static List<RecSegment> Search(Func<string, string> get, int channel, DateTime fromUtc, DateTime toUtc, out string rejected)
        {
            rejected = "";
            var list = new List<RecSegment>();
            string r = get(Find + "factory.create");
            Match om = Regex.Match(r, @"result\s*=\s*(\d+)");
            if (!om.Success) throw new Exception("mediaFileFind.create failed: " + Short(r));
            string obj = om.Groups[1].Value;
            try
            {
                try
                {
                    string fr = get(Find + "findFile&object=" + obj + "&condition.Channel=" + channel + "&condition.StartTime=" + Stamp(fromUtc)
                        + "&condition.EndTime=" + Stamp(toUtc) + "&condition.Types[0]=dav");
                    if (fr.IndexOf("OK", StringComparison.OrdinalIgnoreCase) < 0) { rejected = "Search rejected: " + Short(fr); return list; }
                }
                catch (WebException ex)
                {
                    var hr = ex.Response as HttpWebResponse;
                    if (hr == null || hr.StatusCode != HttpStatusCode.BadRequest) throw;
                    rejected = "Search rejected: HTTP 400";
                    return list;
                }
                int page = 0;
                while (page < MaxPages && Parse(get(Find + "findNextFile&object=" + obj + "&count=100"), channel, list) > 0) page++;
                if (page == MaxPages) Log.Write("Dahua recording list CH " + channel + ": more than " + list.Count + " files, list cut short");
            }
            finally
            {
                try { get(Find + "close&object=" + obj); } catch { }
                try { get(Find + "destroy&object=" + obj); } catch { }
            }
            return list;
        }
    }

    /// <summary>Satu kamera yang periode rekamannya ditampilkan di garis waktu.</summary>
    public class RecCamera
    {
        public NvrRecord Nvr;
        public int Channel;
        public RecCamera(NvrRecord nvr, int channel) { Nvr = nvr; Channel = channel; }
    }

    /// <summary>Hasil pencarian urutan rekaman sebelumnya / berikutnya.</summary>
    public enum SeekState { Found, Pending, None, Failed }

    /// <summary>Periode rekaman untuk garis waktu (NVR i-PRO dan Dahua): kamera terpilih dan gabungan semua kamera di view.
    /// Daftar diambil di latar belakang (i-PRO per jam, Dahua per blok 6 jam), hanya untuk rentang yang sedang terlihat (kamera terpilih lebih dulu),
    /// satu permintaan pada satu waktu, lalu disimpan di memori.</summary>
    public sealed class RecordingTrack : IDisposable
    {
        public struct Span
        {
            public DateTime From, To;   // waktu lokal PC
        }

        class Hour { public bool Ok, Rejected; public DateTime FetchedAt; }

        class Cache
        {
            public readonly Dictionary<long, Hour> Hours = new Dictionary<long, Hour>();
            public readonly Dictionary<string, RecSegment> Segments = new Dictionary<string, RecSegment>();
            public string Error = "";
            public bool Logged;        // hasil pencarian pertama sudah dicatat (Dahua)
        }

        class Target
        {
            public NvrRecord Nvr;
            public int Channel;
            public string Key;
            public bool Dahua;
        }

        /// <summary>Batas kamera pada jalur "semua kamera" agar NVR tidak dibanjiri permintaan.</summary>
        public const int MaxCameras = 16;
        const int MaxSeekHours = 48;
        const int IdleMs = 30000;
        const int DahuaBlockHours = 6;      // satu pencarian Dahua = beberapa permintaan HTTP, jadi tidak diambil per jam
        static readonly object gate = new object();
        static readonly Dictionary<string, Cache> caches = new Dictionary<string, Cache>();
        static readonly Dictionary<string, DateTime> pausedUntil = new Dictionary<string, DateTime>();   // per NVR atau per kamera, setelah gagal

        readonly Action changed;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly List<long> wanted = new List<long>();     // jam (UTC) yang terlihat, terdekat ke tengah lebih dulu
        readonly List<Target> targets = new List<Target>();
        Target selected;                                    // juga ada di targets (urutan pertama)
        long seekHour = -1;                                 // jam yang ditunggu pencarian urutan rekaman
        DateTime seekSince;                                 // awal pencarian yang sedang berjalan (MinValue = tidak ada)
        string signature = "";
        Thread worker;
        HttpWebRequest current;
        volatile bool closed;

        /// <summary>changed dipanggil dari thread latar setiap ada data baru.</summary>
        public RecordingTrack(Action onChanged) { changed = onChanged; }

        static string NvrKey(NvrRecord n) { return n.Id + "|" + n.Host + ":" + n.Port + "|" + n.Username; }

        static Target Make(RecCamera c)
        {
            if (c == null || c.Nvr == null || c.Channel < 1) return null;
            string brand = NvrDrivers.For(c.Nvr).BrandId;
            if (brand != "ipro" && brand != "dahua") return null;
            var t = new Target();
            t.Dahua = brand == "dahua";
            t.Nvr = c.Nvr; t.Channel = c.Channel; t.Key = NvrKey(c.Nvr) + "|" + c.Channel;
            return t;
        }

        /// <summary>Kamera terpilih (boleh null) dan semua kamera di view. Merek lain diabaikan. Return true bila berganti.</summary>
        public bool SetCameras(RecCamera sel, IList<RecCamera> all)
        {
            Target s = Make(sel);
            var list = new List<Target>();
            var seen = new Dictionary<string, bool>();
            if (s != null) { list.Add(s); seen[s.Key] = true; }
            if (all != null)
                foreach (RecCamera c in all)
                {
                    Target t = Make(c);
                    if (t == null || seen.ContainsKey(t.Key) || list.Count >= MaxCameras) continue;
                    seen[t.Key] = true;
                    list.Add(t);
                }
            var sig = new StringBuilder(s == null ? "-" : s.Key);
            foreach (Target t in list) sig.Append(';').Append(t.Key);
            lock (gate)
            {
                if (sig.ToString() == signature) return false;
                bool sameSelected = selected != null && s != null && selected.Key == s.Key;
                signature = sig.ToString();
                targets.Clear(); targets.AddRange(list);
                selected = s;
                wanted.Clear();
                if (!sameSelected) { seekHour = -1; seekSince = DateTime.MinValue; }
                return true;
            }
        }

        /// <summary>Kamera terpilih punya daftar rekaman (i-PRO / Dahua).</summary>
        public bool HasSelected { get { lock (gate) return selected != null; } }

        /// <summary>Pesan kegagalan terakhir untuk kamera terpilih (kosong = tidak ada).</summary>
        public string Error
        {
            get
            {
                lock (gate)
                {
                    Cache c;
                    return selected != null && caches.TryGetValue(selected.Key, out c) ? c.Error : "";
                }
            }
        }

        static Cache CacheOf(string key)
        {
            Cache c;
            if (!caches.TryGetValue(key, out c)) caches[key] = c = new Cache();
            return c;
        }

        static long HourOf(DateTime utc) { return utc.Ticks / TimeSpan.TicksPerHour; }
        static DateTime HourStart(long h) { return new DateTime(h * TimeSpan.TicksPerHour, DateTimeKind.Utc); }

        /// <summary>Bagian rekaman (UTC) yang menyentuh rentang a..b, ditambahkan ke daftar.</summary>
        static void Collect(Cache c, DateTime a, DateTime b, DateTime now, List<Span> into)
        {
            foreach (RecSegment s in c.Segments.Values)
            {
                DateTime end = s.EndUtc > now ? now : s.EndUtc;
                if (end > a && s.StartUtc < b && end > s.StartUtc) into.Add(new Span { From = s.StartUtc, To = end });
            }
        }

        /// <summary>Urutkan dan gabungkan yang bersambung (jeda maks. 2 detik).</summary>
        static List<Span> Merge(List<Span> l)
        {
            var result = new List<Span>();
            l.Sort(delegate(Span x, Span y) { return x.From.CompareTo(y.From); });
            foreach (Span s in l)
            {
                if (result.Count > 0 && s.From <= result[result.Count - 1].To.AddSeconds(2))
                {
                    Span last = result[result.Count - 1];
                    if (s.To > last.To) { last.To = s.To; result[result.Count - 1] = last; }
                    continue;
                }
                result.Add(s);
            }
            return result;
        }

        static List<Span> ToLocal(List<Span> l)
        {
            for (int i = 0; i < l.Count; i++) l[i] = new Span { From = l[i].From.ToLocalTime(), To = l[i].To.ToLocalTime() };
            return l;
        }

        /// <summary>Periode rekaman yang sudah diketahui dalam rentang (waktu lokal): kamera terpilih dan semua kamera.
        /// Yang belum ada diambil di latar.</summary>
        public void Query(DateTime fromLocal, DateTime toLocal, out List<Span> one, out List<Span> all)
        {
            one = new List<Span>();
            all = new List<Span>();
            DateTime now = DateTime.UtcNow;
            DateTime a = fromLocal.ToUniversalTime(), b = toLocal.ToUniversalTime();
            if (b > now) b = now;
            lock (gate)
            {
                if (closed || targets.Count == 0 || b <= a) return;

                wanted.Clear();
                long first = HourOf(a), last = (b.Ticks - 1) / TimeSpan.TicksPerHour;
                long mid = (a.Ticks / 2 + b.Ticks / 2) / TimeSpan.TicksPerHour;
                for (long h = first; h <= last && wanted.Count < 49; h++) wanted.Add(h);
                wanted.Sort(delegate(long x, long y) { return Math.Abs(x - mid).CompareTo(Math.Abs(y - mid)); });
                Start(now);

                var union = new List<Span>();
                foreach (Target t in targets)
                {
                    Cache c = CacheOf(t.Key);
                    if (t == selected)
                    {
                        var l = new List<Span>();
                        Collect(c, a, b, now, l);
                        one = Merge(l);
                    }
                    Collect(c, a, b, now, union);
                }
                all = Merge(union);
            }
            ToLocal(one);
            ToLocal(all);
        }

        /// <summary>Awal urutan rekaman kamera terpilih sebelum / sesudah waktu itu (waktu lokal). Pending = data masih
        /// diambil, panggil lagi nanti. Dicari paling jauh 48 jam.</summary>
        public SeekState FindSequence(DateTime fromLocal, bool forward, out DateTime target)
        {
            target = fromLocal;
            DateTime now = DateTime.UtcNow;
            DateTime from = fromLocal.ToUniversalTime();
            if (from > now) from = now;
            lock (gate)
            {
                seekHour = -1;
                if (closed || selected == null) return SeekState.None;
                if (seekSince == DateTime.MinValue) seekSince = now;
                Cache c = CacheOf(selected.Key);
                long h0 = HourOf(from), nowHour = HourOf(now);
                for (int n = 0; n <= MaxSeekHours; n++)
                {
                    long h = forward ? h0 + n : h0 - n;
                    if (h > nowHour) break;
                    Hour x;
                    bool have = c.Hours.TryGetValue(h, out x) && x.Ok;
                    // jam yang belum selesai saat diambil: rekaman bisa bertambah sejak itu, ambil lagi untuk pencarian ini
                    if (have && x.FetchedAt < HourStart(h + 1).AddMinutes(2) && x.FetchedAt < seekSince.AddSeconds(-5) && (forward || x.FetchedAt < from))
                        have = x.Ok = false;
                    if (!have)
                    {
                        if (c.Error.Length > 0 && Paused(selected, now)) return SeekState.Failed;
                        seekHour = h;
                        Start(now);
                        return SeekState.Pending;
                    }
                    var l = new List<Span>();
                    Collect(c, HourStart(forward ? h0 : h), HourStart(forward ? h + 1 : h0 + 1), now, l);
                    l = Merge(l);
                    if (forward)
                    {
                        foreach (Span s in l)
                            if (s.From > from.AddSeconds(1)) { target = s.From.ToLocalTime(); return SeekState.Found; }
                    }
                    else
                    {
                        for (int i = l.Count - 1; i >= 0; i--)
                        {
                            if (l[i].From >= from.AddSeconds(-3)) continue;
                            // mulai tepat di awal jam yang diambil: mungkin lanjutan dari jam sebelumnya, periksa jam itu dulu
                            if (l[i].From > HourStart(h).AddSeconds(2) || n == MaxSeekHours) { target = l[i].From.ToLocalTime(); return SeekState.Found; }
                            break;
                        }
                    }
                }
                return SeekState.None;
            }
        }

        /// <summary>Pencarian urutan selesai atau dibatalkan.</summary>
        public void CancelSeek() { lock (gate) { seekHour = -1; seekSince = DateTime.MinValue; } }

        /// <summary>Bangunkan pekerja bila ada yang perlu diambil. Dipanggil dalam lock.</summary>
        void Start(DateTime now)
        {
            Target t;
            if (Next(now, out t) < 0) return;
            if (worker == null)
            {
                worker = new Thread(Work);
                worker.IsBackground = true;
                worker.Start();
            }
            wake.Set();
        }

        bool Paused(Target t, DateTime now)
        {
            DateTime until;
            if (pausedUntil.TryGetValue(NvrKey(t.Nvr), out until) && now < until) return true;
            return pausedUntil.TryGetValue(t.Key, out until) && now < until;
        }

        static bool Needs(Target t, long h, DateTime now)
        {
            Hour x;
            if (!CacheOf(t.Key).Hours.TryGetValue(h, out x) || !x.Ok) return true;
            if (x.Rejected && (now - x.FetchedAt).TotalSeconds >= 300) return true;
            // diambil sebelum jam itu selesai (rekaman masih bertambah): segarkan tiap menit
            return x.FetchedAt < HourStart(h + 1).AddMinutes(2) && (now - x.FetchedAt).TotalSeconds >= 60;
        }

        /// <summary>Jam dan kamera berikutnya yang perlu diambil, -1 bila tidak ada. Urutan: pencarian urutan rekaman,
        /// kamera terpilih, lalu kamera lain. Dipanggil dalam lock.</summary>
        long Next(DateTime now, out Target target)
        {
            target = selected;
            if (seekHour >= 0 && selected != null && !Paused(selected, now) && Needs(selected, seekHour, now)) return seekHour;
            if (selected != null && !Paused(selected, now))
                foreach (long h in wanted)
                    if (Needs(selected, h, now)) return h;
            foreach (long h in wanted)
                foreach (Target t in targets)
                {
                    if (t == selected || Paused(t, now) || !Needs(t, h, now)) continue;
                    target = t;
                    return h;
                }
            target = null;
            return -1;
        }

        void Work()
        {
            var sessions = new Dictionary<string, NvrSession>();     // satu sesi per NVR
            try
            {
                while (!closed)
                {
                    Target t = null;
                    long hour;
                    lock (gate) hour = Next(DateTime.UtcNow, out t);
                    if (hour < 0)
                    {
                        if (wake.WaitOne(IdleMs)) continue;
                        lock (gate)
                        {
                            Target other;
                            if (Next(DateTime.UtcNow, out other) >= 0) continue;
                            worker = null;                  // lama tidak diperlukan: logout, thread selesai
                        }
                        break;
                    }
                    if (t.Dahua) FetchDahua(t, hour);
                    else
                    {
                        NvrSession sess;
                        string nk = NvrKey(t.Nvr);
                        if (!sessions.TryGetValue(nk, out sess)) sessions[nk] = sess = new NvrSession("recording list " + t.Nvr.Name, t.Nvr.ToEndpoint());
                        Fetch(sess, t, hour);
                    }
                    if (!closed && changed != null) changed();
                    Thread.Sleep(50);
                }
            }
            catch (Exception ex) { Log.Write("Recording list: " + ex.Message); }
            finally
            {
                foreach (NvrSession s in sessions.Values) s.Logout();
                lock (gate)
                {
                    if (worker == Thread.CurrentThread) worker = null;
                }
            }
        }

        void Fetch(NvrSession sess, Target t, long hour)
        {
            DateTime start = HourStart(hour);
            DateTime asked = DateTime.UtcNow;
            string error = "";
            int pause = 30;
            bool wholeNvr = false;      // gagal yang berlaku untuk seluruh NVR (jaringan, login, sibuk), bukan hanya kamera ini
            RecList.Result r = null;
            int gen = 0;
            try
            {
                sess.EnsureLogin();
                gen = sess.Generation;
                // STARTTIME / ENDTIME = UTC, rentang maksimal 1 jam
                string yyh = start.ToString("yyMMddHH", CultureInfo.InvariantCulture);
                HttpWebRequest req = sess.Request("httpdl.cgi", "STARTTIME=" + yyh + "0000&ENDTIME=" + yyh + "5959&KIND=LIST&CAM=" + t.Channel + "&PC=AS60", 20000);
                req.ReadWriteTimeout = 20000;
                lock (gate) { if (closed) return; current = req; }
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                    r = RecList.Parse(RecList.ReadBody(s));
                error = r.Error;
                if (r.Busy) { pause = 15; wholeNvr = true; }
                else if (error.Length > 0) { pause = 60; sess.Invalidate(gen); }
            }
            catch (Exception ex)
            {
                if (closed) return;
                error = ex.Message;
                var we = ex as WebException;
                var hr = we == null ? null : we.Response as HttpWebResponse;
                bool refused = hr != null && (hr.StatusCode == HttpStatusCode.Unauthorized || hr.StatusCode == HttpStatusCode.Forbidden);
                if (refused || (!sess.IsLoggedIn && we == null)) pause = 300;     // login ditolak: jangan diulang cepat (akun bisa terkunci)
                if (refused) sess.Invalidate(gen);
                wholeNvr = refused || hr == null;
            }
            finally { lock (gate) current = null; }

            lock (gate)
            {
                Cache c = CacheOf(t.Key);
                if (error.Length > 0)
                {
                    if (c.Error != error) Log.Write("Recording list " + t.Nvr.Name + " CAM " + t.Channel + ": " + error);
                    c.Error = error;
                    pausedUntil[wholeNvr ? NvrKey(t.Nvr) : t.Key] = DateTime.UtcNow.AddSeconds(pause);
                    return;
                }
                c.Error = "";
                foreach (RecSegment s in r.Segments) c.Segments[s.Id + "|" + s.StartUtc.Ticks] = s;
                c.Hours[hour] = new Hour { Ok = true, FetchedAt = asked };
            }
        }

        string Get(NvrEndpoint ep, string path)
        {
            HttpWebRequest req = NvrSession.CreateRequest(ep, path, 20000);
            req.ReadWriteTimeout = 20000;
            lock (gate) { if (closed) throw new OperationCanceledException(); current = req; }
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                    return Encoding.UTF8.GetString(RecList.ReadBody(s));
            }
            finally { lock (gate) current = null; }
        }

        void FetchDahua(Target t, long hour)
        {
            DateTime asked = DateTime.UtcNow;
            long first = hour, last = hour;
            lock (gate)
            {
                Hour x;
                // belum pernah diambil (atau tadi ditolak): ambil satu blok sekaligus. Penyegaran jam berjalan cukup jam itu saja.
                if (!CacheOf(t.Key).Hours.TryGetValue(hour, out x) || x.Rejected)
                {
                    first = hour - hour % DahuaBlockHours;
                    last = Math.Min(first + DahuaBlockHours - 1, Math.Max(hour, HourOf(asked)));
                }
            }

            string error = "", rejected = "";
            int pause = 30;
            bool wholeNvr = false;
            List<RecSegment> files = null;
            try
            {
                NvrEndpoint ep = t.Nvr.ToEndpoint();
                files = DahuaRecList.Search(delegate(string path) { return Get(ep, path); }, t.Channel,
                    HourStart(first), HourStart(last + 1).AddSeconds(-1), out rejected);
            }
            catch (Exception ex)
            {
                if (closed) return;
                error = ex.Message;
                var we = ex as WebException;
                var hr = we == null ? null : we.Response as HttpWebResponse;
                bool refused = hr != null && (hr.StatusCode == HttpStatusCode.Unauthorized || hr.StatusCode == HttpStatusCode.Forbidden);
                if (refused) pause = 300;               // login ditolak: jangan diulang cepat (akun bisa terkunci)
                else if (hr != null) pause = 60;
                wholeNvr = refused || hr == null;
            }

            lock (gate)
            {
                if (closed) return;
                Cache c = CacheOf(t.Key);
                if (error.Length > 0)
                {
                    if (c.Error != error) Log.Write("Recording list " + t.Nvr.Name + " CH " + t.Channel + ": " + error);
                    c.Error = error;
                    pausedUntil[wholeNvr ? NvrKey(t.Nvr) : t.Key] = DateTime.UtcNow.AddSeconds(pause);
                    return;
                }
                if (rejected.Length > 0 && c.Error != rejected) Log.Write("Recording list " + t.Nvr.Name + " CH " + t.Channel + ": " + rejected);
                c.Error = rejected;
                if (!c.Logged && rejected.Length == 0)
                {
                    c.Logged = true;
                    Log.Write("Recording list " + t.Nvr.Name + " CH " + t.Channel + " (Dahua): " + files.Count + " files from "
                        + HourStart(first).ToLocalTime().ToString("yyyy-MM-dd HH:mm") + " to " + HourStart(last + 1).ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                }
                foreach (RecSegment s in files) c.Segments[s.Id + "|" + s.StartUtc.Ticks] = s;
                for (long h = first; h <= last; h++) c.Hours[h] = new Hour { Ok = true, FetchedAt = asked, Rejected = rejected.Length > 0 };
            }
        }

        public void Dispose()
        {
            HttpWebRequest req;
            lock (gate) { closed = true; req = current; }
            if (req != null) { try { req.Abort(); } catch { } }
            wake.Set();
        }
    }
}
