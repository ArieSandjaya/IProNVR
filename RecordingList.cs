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
                    if (status == "3") { r.Busy = true; r.Error = "NVR sedang sibuk (terlalu banyak proses bersamaan)."; return r; }
                    if (status.Length > 0 && status != "0") { r.Error = "NVR menolak (status " + status + ")."; return r; }
                    AddLines(r, Encoding.ASCII.GetString(p.Body));
                }
                if (r.Segments.Count == 0) r.Error = "Format daftar rekaman tidak dikenali.";
                return r;
            }
            AddLines(r, text);
            if (r.Segments.Count == 0 && text.Trim('\r', '\n', ' ', '\0').Length > 0)
            {
                string head = text.Replace("\r", " ").Replace("\n", " ").Trim();
                r.Error = "Format daftar rekaman tidak dikenali: " + (head.Length > 80 ? head.Substring(0, 80) : head);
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

    /// <summary>Periode rekaman satu kamera untuk garis waktu (hanya NVR i-PRO). Daftar diambil per jam di latar belakang,
    /// hanya untuk rentang yang sedang terlihat, satu permintaan pada satu waktu, lalu disimpan di memori.</summary>
    public sealed class RecordingTrack : IDisposable
    {
        public struct Span
        {
            public DateTime From, To;   // waktu lokal PC
        }

        class Hour { public bool Ok; public DateTime FetchedAt; }

        class Cache
        {
            public readonly Dictionary<long, Hour> Hours = new Dictionary<long, Hour>();
            public readonly Dictionary<string, RecSegment> Segments = new Dictionary<string, RecSegment>();
            public string Error = "";
        }

        const int IdleMs = 30000;
        static readonly object gate = new object();
        static readonly Dictionary<string, Cache> caches = new Dictionary<string, Cache>();
        static readonly Dictionary<string, DateTime> pausedUntil = new Dictionary<string, DateTime>();   // per NVR, setelah gagal

        readonly Action changed;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly List<long> wanted = new List<long>();     // jam (UTC) yang terlihat, terdekat ke tengah lebih dulu
        NvrRecord nvr;
        int channel;
        string key = "";
        Thread worker;
        HttpWebRequest current;
        volatile bool closed;

        /// <summary>changed dipanggil dari thread latar setiap ada data baru.</summary>
        public RecordingTrack(Action onChanged) { changed = onChanged; }

        static string NvrKey(NvrRecord n) { return n.Id + "|" + n.Host + ":" + n.Port + "|" + n.Username; }

        /// <summary>Kamera yang ditampilkan; null atau merek lain = tidak ada. Return true bila berganti.</summary>
        public bool SetCamera(NvrRecord record, int ch)
        {
            if (record != null && (ch < 1 || NvrDrivers.For(record).BrandId != "ipro")) record = null;
            string k = record == null ? "" : NvrKey(record) + "|" + ch;
            lock (gate)
            {
                if (k == key) return false;
                key = k; nvr = record; channel = ch;
                wanted.Clear();
                return true;
            }
        }

        /// <summary>Pesan kegagalan terakhir untuk kamera ini (kosong = tidak ada).</summary>
        public string Error
        {
            get
            {
                lock (gate)
                {
                    Cache c;
                    return key.Length > 0 && caches.TryGetValue(key, out c) ? c.Error : "";
                }
            }
        }

        /// <summary>Periode rekaman yang sudah diketahui dalam rentang (waktu lokal); yang belum ada diambil di latar.</summary>
        public List<Span> Query(DateTime fromLocal, DateTime toLocal)
        {
            var result = new List<Span>();
            DateTime now = DateTime.UtcNow;
            DateTime a = fromLocal.ToUniversalTime(), b = toLocal.ToUniversalTime();
            if (b > now) b = now;
            lock (gate)
            {
                if (closed || nvr == null || b <= a) return result;
                Cache c;
                if (!caches.TryGetValue(key, out c)) caches[key] = c = new Cache();

                wanted.Clear();
                long first = a.Ticks / TimeSpan.TicksPerHour, last = (b.Ticks - 1) / TimeSpan.TicksPerHour;
                long mid = (a.Ticks / 2 + b.Ticks / 2) / TimeSpan.TicksPerHour;
                for (long h = first; h <= last && wanted.Count < 49; h++) wanted.Add(h);
                wanted.Sort(delegate(long x, long y) { return Math.Abs(x - mid).CompareTo(Math.Abs(y - mid)); });
                if (Next(c, now) >= 0)
                {
                    if (worker == null)
                    {
                        worker = new Thread(Work);
                        worker.IsBackground = true;
                        worker.Start();
                    }
                    wake.Set();
                }

                var l = new List<RecSegment>();
                foreach (RecSegment s in c.Segments.Values)
                    if (s.EndUtc > a && s.StartUtc < b && s.EndUtc > s.StartUtc) l.Add(s);
                l.Sort(delegate(RecSegment x, RecSegment y) { return x.StartUtc.CompareTo(y.StartUtc); });
                DateTime from = DateTime.MinValue, to = DateTime.MinValue;
                foreach (RecSegment s in l)
                {
                    DateTime end = s.EndUtc > now ? now : s.EndUtc;
                    if (s.StartUtc <= to.AddSeconds(2) && to != DateTime.MinValue) { if (end > to) to = end; continue; }   // bersambung
                    if (to != DateTime.MinValue) result.Add(new Span { From = from.ToLocalTime(), To = to.ToLocalTime() });
                    from = s.StartUtc; to = end;
                }
                if (to != DateTime.MinValue) result.Add(new Span { From = from.ToLocalTime(), To = to.ToLocalTime() });
            }
            return result;
        }

        /// <summary>Jam berikutnya yang perlu diambil, -1 bila tidak ada. Dipanggil dalam lock.</summary>
        long Next(Cache c, DateTime now)
        {
            DateTime until;
            if (pausedUntil.TryGetValue(NvrKey(nvr), out until) && now < until) return -1;
            foreach (long h in wanted)
            {
                Hour x;
                if (!c.Hours.TryGetValue(h, out x) || !x.Ok) return h;
                // diambil sebelum jam itu selesai (rekaman masih bertambah): segarkan tiap menit
                DateTime hourEnd = new DateTime((h + 1) * TimeSpan.TicksPerHour, DateTimeKind.Utc);
                if (x.FetchedAt < hourEnd.AddMinutes(2) && (now - x.FetchedAt).TotalSeconds >= 60) return h;
            }
            return -1;
        }

        void Work()
        {
            NvrSession sess = null;
            string sessKey = null;
            try
            {
                while (!closed)
                {
                    NvrRecord n = null;
                    string k = null;
                    int ch = 0;
                    long hour = -1;
                    lock (gate)
                    {
                        Cache c;
                        if (nvr != null && caches.TryGetValue(key, out c)) hour = Next(c, DateTime.UtcNow);
                        if (hour >= 0) { n = nvr; k = key; ch = channel; }
                    }
                    if (hour < 0)
                    {
                        if (wake.WaitOne(IdleMs)) continue;
                        lock (gate)
                        {
                            Cache c;
                            if (nvr != null && caches.TryGetValue(key, out c) && Next(c, DateTime.UtcNow) >= 0) continue;
                            worker = null;                  // lama tidak diperlukan: logout, thread selesai
                        }
                        break;
                    }
                    if (sessKey != NvrKey(n))
                    {
                        if (sess != null) sess.Logout();
                        sessKey = NvrKey(n);
                        sess = new NvrSession("daftar rekaman " + n.Name, n.ToEndpoint());
                    }
                    Fetch(sess, n, k, ch, hour);
                    if (!closed && changed != null) changed();
                    Thread.Sleep(50);
                }
            }
            catch (Exception ex) { Log.Write("Daftar rekaman: " + ex.Message); }
            finally
            {
                if (sess != null) sess.Logout();
                lock (gate)
                {
                    if (worker == Thread.CurrentThread) worker = null;
                }
            }
        }

        void Fetch(NvrSession sess, NvrRecord n, string k, int ch, long hour)
        {
            DateTime start = new DateTime(hour * TimeSpan.TicksPerHour, DateTimeKind.Utc);
            DateTime asked = DateTime.UtcNow;
            string error = "";
            int pause = 30;
            RecList.Result r = null;
            int gen = 0;
            try
            {
                sess.EnsureLogin();
                gen = sess.Generation;
                // STARTTIME / ENDTIME = UTC, rentang maksimal 1 jam
                string yyh = start.ToString("yyMMddHH", CultureInfo.InvariantCulture);
                HttpWebRequest req = sess.Request("httpdl.cgi", "STARTTIME=" + yyh + "0000&ENDTIME=" + yyh + "5959&KIND=LIST&CAM=" + ch + "&PC=AS60", 20000);
                req.ReadWriteTimeout = 20000;
                lock (gate) { if (closed) return; current = req; }
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                    r = RecList.Parse(RecList.ReadBody(s));
                error = r.Error;
                if (r.Busy) pause = 15;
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
            }
            finally { lock (gate) current = null; }

            lock (gate)
            {
                Cache c;
                if (!caches.TryGetValue(k, out c)) return;
                if (error.Length > 0)
                {
                    if (c.Error != error) Log.Write("Daftar rekaman " + n.Name + " CAM " + ch + ": " + error);
                    c.Error = error;
                    pausedUntil[NvrKey(n)] = DateTime.UtcNow.AddSeconds(pause);
                    return;
                }
                c.Error = "";
                foreach (RecSegment s in r.Segments) c.Segments[s.Id + "|" + s.StartUtc.Ticks] = s;
                c.Hours[hour] = new Hour { Ok = true, FetchedAt = asked };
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
