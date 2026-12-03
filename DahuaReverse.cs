using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace IproNvrTool
{
    /// <summary>Putar mundur Dahua. loadfile.cgi hanya mengalirkan data maju, jadi rekaman diambil per potongan pendek,
    /// didekode seluruhnya, lalu gambarnya ditampilkan dari belakang ke depan. Potongan sebelumnya disiapkan selagi
    /// potongan sekarang diputar. Semua kanal memakai satu jam yang sama; kecepatan 1x.</summary>
    class DahuaReverse : IDisposable
    {
        const int WindowSec = 5;       // panjang tiap potongan yang ditampilkan
        const int MarginSec = 4;       // data tambahan sebelum potongan agar ada gambar kunci (diperbesar bila perlu)
        const int MaxMarginSec = 32;
        const int MaxEmpty = 24;       // potongan kosong berturut-turut sebelum berhenti (24 x 5 detik = 2 menit)
        const int MaxParallel = 4;     // permintaan bersamaan ke perangkat

        class Shot { public DateTime T; public int Ch; public byte[] Jpg; }

        class Segment
        {
            public int Ch;
            public List<Shot> Shots = new List<Shot>();
            public string Error = "";
            public bool Fatal;         // login ditolak: percuma diteruskan
            public bool Broken;        // koneksi gagal / terputus: potongan yang sama boleh dicoba lagi
        }

        class Batch
        {
            public DateTime Lo, Hi;
            public Segment[] Segments;
            public int Left;
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
        }

        readonly DahuaDriver drv;
        readonly NvrRecord nvr;
        readonly string exe;
        readonly int width;
        readonly int[] chans;
        readonly DateTime start;
        readonly Action<int, byte[]> onFrame;
        readonly Action<int, string> onStatus;
        readonly Action<DahuaReverse, DateTime, string> onStopped;

        readonly object gate = new object();
        readonly ManualResetEvent cancel = new ManualResetEvent(false);
        readonly List<HttpWebRequest> active = new List<HttpWebRequest>();
        readonly Dictionary<int, int> margins = new Dictionary<int, int>();
        readonly SemaphoreSlim slots = new SemaphoreSlim(MaxParallel);
        volatile bool closed;
        DateTime pos;

        public DahuaReverse(DahuaDriver driver, NvrRecord record, string ffmpeg, int decodeWidth, IEnumerable<int> channels,
            DateTime startUtc, Action<int, byte[]> frame, Action<int, string> status, Action<DahuaReverse, DateTime, string> stopped)
        {
            drv = driver; nvr = record; exe = ffmpeg; width = decodeWidth;
            chans = new List<int>(channels).ToArray();
            start = startUtc; pos = startUtc;
            onFrame = frame; onStatus = status; onStopped = stopped;
        }

        /// <summary>Waktu rekaman gambar yang terakhir ditampilkan (UTC).</summary>
        public DateTime PositionUtc { get { lock (gate) return pos; } }

        public void Start()
        {
            var t = new Thread(Run);
            t.IsBackground = true;
            t.Start();
        }

        public void Dispose()
        {
            List<HttpWebRequest> l;
            lock (gate)
            {
                if (closed) return;
                closed = true;
                l = new List<HttpWebRequest>(active);
            }
            cancel.Set();
            foreach (HttpWebRequest r in l) { try { r.Abort(); } catch { } }
        }

        // ---------- pemutaran ----------

        void Run()
        {
            try { Play(); }
            catch (Exception ex)
            {
                Log.Write("Reverse playback " + nvr.Name + ": " + ex.Message);
                Stopped(PositionUtc, "Reverse playback stopped: " + ex.Message);
            }
        }

        void Play()
        {
            var seen = new Dictionary<int, bool>();
            var clock = new Stopwatch();
            double due = 0;
            int empty = 0, broken = 0;
            DateTime hi = new DateTime(start.Ticks - start.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc).AddSeconds(1);
            DateTime emptyTop = hi;
            Batch cur = Load(hi.AddSeconds(-WindowSec), hi);

            while (!closed)
            {
                if (WaitHandle.WaitAny(new WaitHandle[] { cancel, cur.Done }) == 0) return;
                var shots = new List<Shot>();
                string error = "";
                bool lost = false;
                foreach (Segment s in cur.Segments)
                {
                    if (s.Fatal) { Stopped(PositionUtc, "Reverse playback rejected by Dahua: " + s.Error); return; }
                    shots.AddRange(s.Shots);
                    if (s.Error.Length > 0) error = s.Error;
                    lost |= s.Broken;
                }

                if (shots.Count == 0)
                {
                    if (lost)
                    {
                        if (++broken >= 3) { Stopped(PositionUtc, "Reverse playback stopped: " + error); return; }
                        if (cancel.WaitOne(1000)) return;
                        cur = Load(cur.Lo, cur.Hi);
                        continue;
                    }
                    if (empty++ == 0) emptyTop = cur.Hi < start ? cur.Hi : start;
                    if (empty >= MaxEmpty)
                    {
                        Stopped(cur.Lo, "No recording between " + Clock(cur.Lo) + " and " + Clock(emptyTop)
                            + ".\nPress reverse again to search further back, or click the timeline."
                            + (error.Length > 0 ? "\n" + error : ""));
                        return;
                    }
                    cur = Load(cur.Lo.AddSeconds(-WindowSec), cur.Lo);
                    continue;
                }
                empty = broken = 0;
                Batch next = Load(cur.Lo.AddSeconds(-WindowSec), cur.Lo);

                foreach (Segment s in cur.Segments)
                    if (s.Shots.Count == 0 && !seen.ContainsKey(s.Ch))
                        Say(s.Ch, "No recording at this time." + (s.Error.Length > 0 ? "\n" + s.Error : ""));

                shots.Sort(delegate(Shot a, Shot b) { return b.T.CompareTo(a.T); });
                if (!clock.IsRunning) clock.Start();
                // sempat menunggu data: lanjutkan dari sekarang, jangan mengejar ketertinggalan
                if (clock.Elapsed.TotalSeconds > due + 0.2) due = clock.Elapsed.TotalSeconds;

                foreach (Shot shot in shots)
                {
                    DateTime at = PositionUtc;
                    if (shot.T > at) continue;                   // potongan pertama: lewati yang sesudah posisi awal
                    double d = (at - shot.T).TotalSeconds;
                    if (d > 2) d = 0.04;                         // celah tanpa rekaman: langsung dilompati
                    due += d;
                    int wait = (int)((due - clock.Elapsed.TotalSeconds) * 1000);
                    if (wait > 0 && cancel.WaitOne(wait)) return;
                    lock (gate)
                    {
                        if (closed) return;
                        pos = shot.T;
                    }
                    if (!seen.ContainsKey(shot.Ch)) { seen[shot.Ch] = true; Say(shot.Ch, null); }
                    onFrame(shot.Ch, shot.Jpg);
                }
                cur = next;
            }
        }

        static string Clock(DateTime utc) { return utc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture); }

        void Say(int ch, string msg) { if (!closed) onStatus(ch, msg); }

        void Stopped(DateTime at, string msg)
        {
            if (!closed) onStopped(this, at, msg);
        }

        // ---------- pengambilan data ----------

        Batch Load(DateTime lo, DateTime hi)
        {
            var b = new Batch();
            b.Lo = lo; b.Hi = hi;
            b.Segments = new Segment[chans.Length];
            b.Left = chans.Length;
            if (chans.Length == 0) b.Done.Set();
            for (int i = 0; i < chans.Length; i++)
            {
                int k = i;
                var t = new Thread(delegate()
                {
                    var seg = new Segment();
                    seg.Ch = chans[k];
                    slots.Wait();
                    try { if (!closed) seg = LoadChannel(chans[k], lo, hi); }
                    catch (Exception ex) { seg.Error = ex.Message; Log.Write("Reverse playback CAM " + chans[k] + ": " + ex.Message); }
                    finally
                    {
                        slots.Release();
                        b.Segments[k] = seg;
                        if (Interlocked.Decrement(ref b.Left) == 0) b.Done.Set();
                    }
                });
                t.IsBackground = true;
                t.Start();
            }
            return b;
        }

        Segment LoadChannel(int ch, DateTime lo, DateTime hi)
        {
            while (true)
            {
                int margin;
                lock (gate) if (!margins.TryGetValue(ch, out margin)) margin = MarginSec;
                bool needMore;
                Segment s = Fetch(ch, lo, hi, margin, out needMore);
                if (!needMore || margin >= MaxMarginSec || closed) return s;
                lock (gate) margins[ch] = margin * 2;           // jarak antar gambar kunci lebih panjang dari perkiraan
            }
        }

        /// <summary>Ambil dan dekode satu potongan [lo, hi). needMore: ada rekaman sebelum lo tetapi gambar kuncinya belum terambil.</summary>
        Segment Fetch(int ch, DateTime lo, DateTime hi, int margin, out bool needMore)
        {
            needMore = false;
            var seg = new Segment();
            seg.Ch = ch;
            DateTime from = lo.AddSeconds(-margin);
            DateTime to = hi.AddSeconds(1);
            if (to > DateTime.UtcNow) to = DateTime.UtcNow;
            if ((to - from).TotalSeconds < 1) return seg;

            var video = new List<byte[]>();
            var secs = new List<DateTime>();
            byte[] raw = null;
            DateTime? firstSec = null, firstKey = null;
            HttpWebRequest req = NvrSession.CreateRequest(nvr.ToEndpoint(), drv.HttpPlaybackPath(ch, from, to), 20000);
            req.ReadWriteTimeout = 15000;
            lock (gate)
            {
                if (closed) return seg;
                active.Add(req);
            }
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (Stream net = resp.GetResponseStream())
                {
                    var dav = new DavReader(net);
                    string head = dav.Peek(120);
                    if (head.Length == 0) seg.Error = "The device did not send any data.";
                    else if (head.StartsWith("Error", StringComparison.OrdinalIgnoreCase) || head.StartsWith("<", StringComparison.Ordinal))
                        seg.Error = "Jawaban perangkat: " + head.Replace("\r", " ").Replace("\n", " ").Trim();
                    else if (head.StartsWith("DHAV", StringComparison.Ordinal) || head.StartsWith("DAHUA", StringComparison.Ordinal))
                    {
                        byte[] f;
                        while (!closed && (f = dav.Next()) != null)
                        {
                            bool key = f[4] == 0xFD;
                            if (!key && f[4] != 0xFC) continue;     // hanya gambar (suara dan info dilewati)
                            DateTime? t = DavReader.TimeOf(f);
                            if (!t.HasValue) continue;
                            if (t.Value >= hi) break;               // sudah melewati potongan ini
                            if (!firstSec.HasValue) firstSec = t;
                            if (key)
                            {
                                if (t.Value < lo) { video.Clear(); secs.Clear(); }   // kelompok gambar yang terlalu awal dibuang
                                if (!firstKey.HasValue) firstKey = t;
                            }
                            else if (video.Count == 0) continue;    // belum ada gambar kunci
                            video.Add(f);
                            secs.Add(t.Value);
                        }
                    }
                    else raw = dav.ReadRest(64 * 1024 * 1024);
                }
            }
            catch (Exception ex)
            {
                if (closed) return seg;
                var we = ex as WebException;
                var hr = we == null ? null : we.Response as HttpWebResponse;
                seg.Error = DahuaDriver.Describe(ex);
                if (hr != null) seg.Fatal = hr.StatusCode == HttpStatusCode.Unauthorized || hr.StatusCode == HttpStatusCode.Forbidden;
                if (hr == null || (int)hr.StatusCode >= 500) seg.Broken = true;    // sibuk / terputus: boleh dicoba lagi
                Log.Write("Reverse playback " + nvr.Name + " CAM " + ch + ": " + seg.Error);
                if (hr != null) return seg;
            }
            finally
            {
                try { req.Abort(); } catch { }                      // sisa data tidak diperlukan
                lock (gate) active.Remove(req);
            }
            if (closed) return seg;

            needMore = firstSec.HasValue && firstSec.Value < lo && (!firstKey.HasValue || firstKey.Value > lo)
                && !seg.Broken;
            if (needMore && margin < MaxMarginSec) return seg;

            if (raw != null) DecodeRaw(seg, raw, from, to, lo, hi);
            else if (secs.Count > 0 && secs[secs.Count - 1] >= lo) DecodeDav(seg, video, secs, lo);
            return seg;
        }

        List<byte[]> Decode(Segment seg, string format, byte[] data)
        {
            string err;
            List<byte[]> r = FfmpegPipe.DecodeData(exe, format, width, data, out err, HwAccels.Usable);
            if (r.Count == 0 && err != null)
            {
                seg.Error = err.Length > 160 ? err.Substring(err.Length - 160) : err;
                Log.Write("Reverse playback CAM " + seg.Ch + ": decode: " + seg.Error);
            }
            return r;
        }

        void DecodeDav(Segment seg, List<byte[]> video, List<DateTime> secs, DateTime lo)
        {
            var ms = new MemoryStream();
            foreach (byte[] f in video) ms.Write(f, 0, f.Length);
            List<byte[]> jpg = Decode(seg, "dhav", ms.ToArray());

            // waktu di header hanya sampai detik: gambar dalam satu detik dibagi rata
            var times = new DateTime[secs.Count];
            for (int a = 0; a < secs.Count; )
            {
                int b = a;
                while (b < secs.Count && secs[b] == secs[a]) b++;
                for (int i = a; i < b; i++) times[i] = secs[a].AddTicks(TimeSpan.TicksPerSecond * (i - a) / (b - a));
                a = b;
            }
            int shift = times.Length - jpg.Count;       // dicocokkan dari belakang
            for (int j = 0; j < jpg.Count; j++)
            {
                int i = j + shift;
                if (i < 0 || times[i] < lo) continue;
                seg.Shots.Add(new Shot { T = times[i], Ch = seg.Ch, Jpg = jpg[j] });
            }
        }

        /// <summary>Data tanpa pembungkus DAV (tanpa waktu per gambar): gambar dianggap tersebar rata pada rentang yang diminta.</summary>
        void DecodeRaw(Segment seg, byte[] data, DateTime from, DateTime to, DateTime lo, DateTime hi)
        {
            if (data.Length == 0) return;
            List<byte[]> jpg = Decode(seg, null, data);
            long span = (to - from).Ticks;
            for (int j = 0; j < jpg.Count; j++)
            {
                DateTime t = from.AddTicks(span * j / jpg.Count);
                if (t >= lo && t < hi) seg.Shots.Add(new Shot { T = t, Ch = seg.Ch, Jpg = jpg[j] });
            }
        }
    }

    /// <summary>Pembaca blok DAV Dahua: "DHAV", jenis (0xFD gambar kunci, 0xFC gambar biasa), panjang blok pada byte 12,
    /// tanggal-jam lokal perangkat pada byte 16 (keduanya little-endian).</summary>
    class DavReader
    {
        readonly Stream s;
        byte[] buf = new byte[256 * 1024];
        int at, len;

        public DavReader(Stream source) { s = source; }

        bool Fill(int need)
        {
            if (len - at >= need) return true;
            if (at + need > buf.Length)
            {
                var to = need > buf.Length ? new byte[Math.Max(need, buf.Length * 2)] : buf;
                Buffer.BlockCopy(buf, at, to, 0, len - at);
                buf = to; len -= at; at = 0;
            }
            while (len - at < need)
            {
                int n = s.Read(buf, len, buf.Length - len);
                if (n <= 0) return false;
                len += n;
            }
            return true;
        }

        /// <summary>Awal data sebagai teks (untuk mengenali jenisnya) tanpa memakainya.</summary>
        public string Peek(int count)
        {
            Fill(16);
            return Encoding.ASCII.GetString(buf, at, Math.Min(count, len - at));
        }

        /// <summary>Blok berikutnya secara utuh; null bila data habis.</summary>
        public byte[] Next()
        {
            while (Fill(24))
            {
                if (buf[at] != 'D' || buf[at + 1] != 'H' || buf[at + 2] != 'A' || buf[at + 3] != 'V') { at++; continue; }
                int size = BitConverter.ToInt32(buf, at + 12);
                if (size < 24 || size > 8 * 1024 * 1024) { at += 4; continue; }
                if (!Fill(size)) return null;
                var f = new byte[size];
                Buffer.BlockCopy(buf, at, f, 0, size);
                at += size;
                return f;
            }
            return null;
        }

        /// <summary>Sisa data apa adanya (maksimal "limit" byte).</summary>
        public byte[] ReadRest(int limit)
        {
            var ms = new MemoryStream();
            ms.Write(buf, at, len - at);
            at = len;
            int n;
            while (ms.Length < limit && (n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
            return ms.ToArray();
        }

        /// <summary>Waktu blok (UTC); null bila tidak masuk akal.</summary>
        public static DateTime? TimeOf(byte[] f)
        {
            uint d = BitConverter.ToUInt32(f, 16);
            int year = 2000 + (int)(d >> 26), month = (int)(d >> 22) & 0x0F, day = (int)(d >> 17) & 0x1F;
            int hour = (int)(d >> 12) & 0x1F, min = (int)(d >> 6) & 0x3F, sec = (int)d & 0x3F;
            if (month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || min > 59 || sec > 59) return null;
            return new DateTime(year, month, day, hour, min, sec, DateTimeKind.Local).ToUniversalTime();
        }
    }
}
