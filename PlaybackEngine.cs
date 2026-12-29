using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Playback satu NVR (satu UID sendiri) untuk beberapa kamera sekaligus: hdrctl.cgi (MASK/PLAYCMD) + camera.cgi.
    /// Frame JPEG ditampilkan langsung; GOP H.264/H.265 didekode ffmpeg menjadi JPEG. Dipakai tab Playback,
    /// Quick playback, dan Thumbnail search.</summary>
    public class PlaybackEngine : IDisposable
    {
        public readonly NvrRecord Nvr;
        readonly NvrSession sess;
        readonly SerialWorker worker = new SerialWorker(0);
        System.Threading.Timer timer;
        volatile string mode = "STOP";   // STOP, PLAY, BPLAY, FF, REW, PAUSE
        readonly List<int> channels = new List<int>();
        string maskApplied = "";
        readonly object curLock = new object();
        DateTime? _curUtc;
        /// <summary>Posisi waktu terakhir (UTC). Dibaca UI, ditulis thread pekerja: DateTime? tidak atomik, jadi dikunci.</summary>
        DateTime? curUtc
        {
            get { lock (curLock) return _curUtc; }
            set { lock (curLock) _curUtc = value; }
        }
        bool disposed;
        int ffStep = 1;
        static readonly double[] Speeds = { 0.25, 0.5, 1, 2, 4, 8, 16 };
        volatile int speedIdx = 2;
        /// <summary>Kecepatan putar (0.25x - 16x) pada mode PLAY / putar mundur. Diatur di sisi aplikasi: gambar tiap GOP ditebar menurut durasi rekamannya / kecepatan.</summary>
        public virtual double Speed { get { return Speeds[speedIdx]; } }
        public void SpeedUp() { if (speedIdx < Speeds.Length - 1) speedIdx++; }
        public void SpeedDown() { if (speedIdx > 0) speedIdx--; }
        public void SpeedReset() { speedIdx = 2; }
        public void SetSpeed(double v)
        {
            // nearest supported speed (a slider/menu value that is not exactly in the list used to be ignored)
            int best = 2;
            for (int i = 0; i < Speeds.Length; i++) if (Math.Abs(Speeds[i] - v) < Math.Abs(Speeds[best] - v)) best = i;
            speedIdx = best;
        }
        DateTime? _shownUtc;
        /// <summary>Waktu rekaman pada gambar yang sedang tampil (CurUtc = posisi data yang sudah diambil dari NVR, bisa mendahului beberapa detik).</summary>
        public virtual DateTime? ShownUtc { get { lock (curLock) return _shownUtc ?? _curUtc; } }
        void SetShown(DateTime? t) { lock (curLock) _shownUtc = t; }
        DateTime? reqUtc;

        /// <summary>kanal, JPEG (dari thread latar).</summary>
        public event Action<int, byte[]> Frame;
        public event Action<string> StatusChanged;
        /// <summary>Pesan per kanal (menunggu data, gagal, tidak ada rekaman, dsb.) agar area gambar tidak hanya hitam tanpa penjelasan.</summary>
        public event Action<int, string> ChannelStatus;

        protected void RaiseFrame(int ch, byte[] jpg)
        {
            Action<int, byte[]> h = Frame;
            if (h != null) h(ch, jpg);
        }

        /// <summary>Engine playback sesuai merek: i-PRO lewat sesi NVR, merek lain lewat RTSP playback.</summary>
        public static PlaybackEngine Create(NvrRecord nvr)
        {
            INvrDriver d = NvrDrivers.For(nvr);
            if (d.BrandId == "ipro") return new PlaybackEngine(nvr);
            return new RtspPlaybackEngine(nvr, d);
        }

        protected void ChStatus(int ch, string msg)
        {
            Action<int, string> h = ChannelStatus;
            if (h != null) { try { h(ch, msg); } catch { } }
        }

        static string Hex(byte[] d, int n)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < Math.Min(n, d.Length); i++) sb.Append(d[i].ToString("X2")).Append(' ');
            return sb.ToString().Trim();
        }
        public int DecodeWidth = 0;
        /// <summary>Lebar decode saat itu (0 = asli). Dihitung tiap decode agar mengikuti ukuran area / maximize.</summary>
        public Func<int> DecodeWidthProvider;
        public int IntervalMs = 3000;

        public PlaybackEngine(NvrRecord nvr)
        {
            Nvr = nvr;
            sess = new NvrSession("playback " + nvr.Name, nvr.ToEndpoint());
            IntervalMs = Math.Max(300, AppSettings.Current.PlaybackFetchMs);
        }

        public virtual string Mode { get { return mode; } }
        public virtual DateTime? CurUtc { get { return curUtc; } }
        public int FfStep { get { return ffStep; } }
        public virtual bool Active { get { return mode != "STOP"; } }

        protected void Status(string s)
        {
            Action<string> h = StatusChanged;
            if (h != null) h(s);
        }

        public virtual void SetChannels(IEnumerable<int> chans)
        {
            lock (channels)
            {
                channels.Clear();
                foreach (int c in chans) if (c >= 1 && !channels.Contains(c)) channels.Add(c);
            }
        }

        string Mask()
        {
            int max = Math.Max(1, Nvr.MaxChannels);
            lock (channels)
            {
                foreach (int c in channels) if (c >= 1) max = Math.Max(max, c);
                var m = new char[max];
                for (int i = 0; i < max; i++) m[i] = '0';
                foreach (int c in channels) if (c >= 1) m[c - 1] = '1';
                return new string(m);
            }
        }

        void Prepare()
        {
            sess.EnsureLogin();
            string mask = Mask();
            if (mask != maskApplied)
            {
                sess.Cmd("hdrctl.cgi", "PC=AS60&MASK=" + mask);
                maskApplied = mask;
            }
        }

        string TimeStr(DateTime fallbackUtc)
        {
            DateTime? c0 = curUtc;
            return Timef.Format(c0.HasValue ? c0.Value : fallbackUtc);
        }

        const int TickMs = 200;

        void StartTimer()
        {
            if (timer != null) timer.Dispose();
            lastFetchStart = 0;
            timer = new System.Threading.Timer(delegate { Tick(); }, null, TickMs, TickMs);
        }

        int lastFetchStart;
        volatile bool gopMode;   // data terakhir berupa H.264/H.265 (GOP) -> pacing berdasarkan isi buffer; JPEG: berdasarkan interval

        /// <summary>Detik (waktu putar nyata) yang masih tersimpan di antrian kamera paling kosong.</summary>
        double BufferedWallSec()
        {
            double min = double.MaxValue;
            lock (channels)
            {
                foreach (int c in channels)
                {
                    ChanOut co;
                    lock (outs) { if (!outs.TryGetValue(c, out co)) co = null; }
                    double v = 0;
                    // yang masih didekode ikut dihitung: kalau tidak, data terus diambil selama ffmpeg belum selesai
                    if (co != null) lock (co.Q) { foreach (Gop g in co.Q) v += g.Dur; v += co.Playing + co.Decoding * co.LastDur; }
                    min = Math.Min(min, v);
                }
            }
            return min == double.MaxValue ? 0 : min / Speed;
        }

        void Tick()
        {
            string m = mode;
            if (disposed) return;
            lock (channels) { if (channels.Count == 0) return; }   // semua kamera di-pause
            if (m == "PLAY" || m == "BPLAY")
            {
                if (worker.Pending > 1) return;
                int now = Environment.TickCount;
                int since = unchecked(now - lastFetchStart);
                if (gopMode)
                {
                    // jaga buffer sekitar 2,5 dtk waktu putar: kecepatan tidak lagi tergantung lama unduh / interval tetap
                    if (since < 300 || BufferedWallSec() > 2.5) return;
                }
                else if (since < IntervalMs / Speed) return;
                lastFetchStart = now;
                worker.Post(delegate { Fetch(true); });
            }
            else if (m == "FF" || m == "REW")
            {
                if (worker.Pending > 1) return;
                int now = Environment.TickCount;
                // H.264/H.265: lompatan antar-GOP ditentukan NVR, jadi kecepatan terasa hanya bila GOP diambil sesering saat PLAY
                if (unchecked(now - lastFetchStart) < (gopMode ? Math.Min(IntervalMs, 500) : IntervalMs)) return;
                lastFetchStart = now;
                worker.Post(delegate { Fetch(true); });
            }
        }

        // ---------- perintah ----------

        public virtual void GotoUtc(DateTime utc)
        {
            mode = "PLAY";
            ffStep = 1;
            DateTime t = utc;
            reqUtc = utc;
            Flush();       // gambar posisi lama berhenti sekarang, tidak menulis ulang waktu tampil
            SetShown(t);   // sampai data baru tiba, bar waktu tetap di posisi yang diminta (bukan kembali ke gambar lama saat NVR lambat menjawab)
            lock (channels) foreach (int c0 in channels) ChStatus(c0, "Waiting for playback data " + Asm.FormatTime(t.ToLocalTime()) + "...");
            worker.Post(delegate
            {
                try { Prepare(); sess.Cmd("hdrctl.cgi", "PC=AS60&PLAYCMD=GOTODATE&2ND=OFF&TIMEF=" + Timef.Format(t) + "&SDBACKUP=0&NOTIME=ON"); }
                catch (Exception ex)
                {
                    Log.Write("Playback " + Nvr.Name + ": " + ex.Message);
                    lock (channels) foreach (int c1 in channels) ChStatus(c1, "Command to the NVR failed: " + ex.Message);
                    return;
                }
                curUtc = null;
                SetShown(null);
                Flush();   // sisa buffer posisi lama dibuang
                Status("PLAY " + Asm.FormatTime(t.ToLocalTime()));
                Fetch();
            });
            StartTimer();
        }

        public virtual void Play()
        {
            if (!curUtc.HasValue) return;
            string prev = mode;
            mode = "PLAY";
            ffStep = 1;
            worker.Post(delegate
            {
                Prepare();
                sess.Cmd("hdrctl.cgi", "PC=AS60&PLAYCMD=PLAY&2ND=OFF&TIMEF=AS60_UNKNOWN&NOTIME=ON");
                if (prev == "BPLAY" || prev == "FF" || prev == "REW") Flush();
                Fetch();
            });
            StartTimer();
        }

        void Simple(string cmd, string newMode, bool smooth)
        {
            if (!curUtc.HasValue) return;
            DateTime fb = curUtc.Value;
            string prev = mode;
            mode = newMode;
            worker.Post(delegate
            {
                // spec NVR: TIMEF = waktu gambar yang sedang tampil, bukan posisi data yang sudah diambil (bisa mendahului beberapa detik)
                DateTime at = ShownUtc ?? fb;
                try
                {
                    Prepare();
                    sess.Cmd("hdrctl.cgi", "PC=AS60&PLAYCMD=" + cmd + "&2ND=OFF&TIMEF=" + Timef.Format(at) + (smooth ? "&SMOOTH=OFF" : "") + "&NOTIME=ON");
                }
                catch (Exception ex)
                {
                    if (mode == newMode) mode = prev;
                    Log.Write("Playback " + Nvr.Name + " " + cmd + ": " + ex.Message);
                    lock (channels) foreach (int c in channels) ChStatus(c, "Command " + cmd + " to the NVR failed: " + ex.Message);
                    return;
                }
                Flush();   // buffer arah/kecepatan lama dibuang agar perintah langsung terlihat
                curUtc = at;
                SetShown(at);
                Fetch();
            });
            StartTimer();
        }

        /// <summary>Muat ulang di posisi yang sama (mis. daftar kanal berubah).</summary>
        public virtual void Resume(DateTime utc) { GotoUtc(utc); }

        public virtual void Reverse() { ffStep = 1; Simple("BPLAY", "BPLAY", false); }
        public virtual void FastForward() { Fast("FF"); }
        public virtual void FastReverse() { Fast("REW"); }

        /// <summary>FF/REW tidak punya parameter kecepatan: tiap pengiriman ulang menaikkan STEP di NVR (STEP1-STEP8).</summary>
        void Fast(string cmd)
        {
            if (!curUtc.HasValue) return;
            ffStep = mode == cmd ? Math.Min(8, ffStep + 1) : 1;
            Simple(cmd, cmd, true);
        }

        public virtual void Pause()
        {
            DateTime? c0 = curUtc;
            if (!c0.HasValue) return;
            DateTime fb = c0.Value;
            mode = "PAUSE";
            ffStep = 1;
            worker.Post(delegate
            {
                sess.Cmd("hdrctl.cgi", "PC=AS60&PLAYCMD=PAUSE&2ND=OFF&TIMEF=" + TimeStr(fb) + "&SMOOTH=OFF&NOTIME=ON");
                Status("PAUSE");
            });
        }

        public virtual void Step(bool next)
        {
            DateTime? c0 = curUtc;
            if (!c0.HasValue) return;
            DateTime fb = c0.Value;
            mode = "PAUSE";
            string cmd = next ? "NEXTFRAME" : "PREVFRAME";
            worker.Post(delegate
            {
                Prepare();
                sess.Cmd("hdrctl.cgi", "PC=AS60&PLAYCMD=" + cmd + "&2ND=OFF&TIMEF=" + TimeStr(fb) + "&NOTIME=ON");
                Fetch();
            });
        }

        /// <summary>Lompat maju/mundur sekian detik dari posisi sekarang.</summary>
        public virtual void Skip(int seconds)
        {
            DateTime? c0 = curUtc;
            if (!c0.HasValue) return;
            GotoUtc(c0.Value.AddSeconds(seconds));
        }

        public virtual void Stop()
        {
            mode = "STOP";
            ffStep = 1;
            if (timer != null) { timer.Dispose(); timer = null; }
            DateTime fb = curUtc ?? DateTime.UtcNow;
            string tf = TimeStr(fb);
            worker.Post(delegate
            {
                if (maskApplied.Length > 0)
                {
                    try { sess.Cmd("hdrctl.cgi", "PC=AS60&PLAYCMD=STOP&2ND=OFF&TIMEF=" + tf); } catch { }
                }
                maskApplied = "";
                curUtc = null;
                Status("STOP");
            });
        }

        // ---------- ambil frame ----------

        int lastFetchTick;
        double periodMs = 1500;

        /// <summary>paced = dipanggil timer: kamera yang antreannya masih penuh dilewati dulu. Perintah (goto, step, dsb.) selalu mengambil.</summary>
        void Fetch(bool paced = false)
        {
            int nowTick = Environment.TickCount;
            if (lastFetchTick != 0)
            {
                double d = unchecked(nowTick - lastFetchTick);
                if (d > 200 && d < 20000) periodMs = periodMs * 0.6 + Math.Max(500, d) * 0.4; // jeda antar putaran ambil data (untuk menebar gambar GOP)
            }
            lastFetchTick = nowTick;
            List<int> list;
            lock (channels) list = new List<int>(channels);
            if (list.Count == 0) return;
            var po = new ParallelOptions();
            po.MaxDegreeOfParallelism = Math.Max(1, Math.Min(2, list.Count)); // ambil beberapa kamera sekaligus: satu putaran tidak lagi menumpuk 16 unduhan berurutan
            try
            {
                Parallel.ForEach(list, po, delegate(int ch)
                {
                    try { if (!paced || !Backlogged(ch, list.Count)) FetchOne(ch); }
                    catch (Exception ex) { Log.Write("Playback CAM " + ch + ": " + ex.Message); }
                });
            }
            catch (AggregateException) { }
        }

        void FetchOne(int ch)
        {
            {
                if (disposed || mode == "STOP") return;
                int gen = playGen;
                bool backward = mode == "BPLAY" || mode == "REW";
                byte[] data;
                data = null;
                Exception last = null;
                for (int attempt = 0; attempt < 3 && data == null; attempt++)
                {
                    try { data = sess.CmdBytes("camera.cgi", "CAM=" + ch, 30000); }
                    catch (Exception ex)
                    {
                        last = ex;
                        // 503 = NVR busy / session limit, or a transient network error (timeout, reset): wait a moment and retry
                        string em = ex.Message;
                        bool transient = em.IndexOf("(503)", StringComparison.Ordinal) >= 0 || em.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0
                            || em.IndexOf("reset", StringComparison.OrdinalIgnoreCase) >= 0 || em.IndexOf("closed", StringComparison.OrdinalIgnoreCase) >= 0
                            || em.IndexOf("Unable to read", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!transient || disposed || mode == "STOP") break;
                        System.Threading.Thread.Sleep(600 * (attempt + 1));
                    }
                }
                if (data == null)
                {
                    string m = last != null ? last.Message : "";
                    Log.Write("Playback CAM " + ch + ": " + m);
                    ChStatus(ch, "Failed to fetch data from the NVR: " + m + (m.IndexOf("(503)", StringComparison.Ordinal) >= 0 ? " (NVR busy; reduce the number of playback cameras or wait a moment)" : ""));
                    return;
                }
                ParsedFrame f;
                try { f = FrameParser.Parse(data); }
                catch (Exception ex) { Log.Write("Playback CAM " + ch + " parse: " + ex.Message); ChStatus(ch, "Playback data could not be read: " + ex.Message); return; }
                gopMode = f.Codec != "JPEG";
                if (f.UtcTime.HasValue) curUtc = f.UtcTime;
                else if (f.GopStartUtc.HasValue) curUtc = f.GopStartUtc;
                else
                {
                    // NVR tidak menyertakan waktu di data: pakai waktu yang diminta, maju sesuai interval saat PLAY
                    DateTime? c1 = curUtc ?? reqUtc;
                    if (c1.HasValue) curUtc = (mode == "PLAY" || mode == "FF") ? c1.Value.AddMilliseconds(IntervalMs) : c1.Value;
                }
                if (f.Video.Count == 0 && data.Length >= 64 && data[0] == 0xFF && data[1] == 0xD8)
                {
                    // Jaring pengaman: kalau seluruh data bisa dibaca sebagai gambar JPEG, tampilkan apa adanya
                    try { using (Image test = Ui.DecodeImage(data)) { f.Codec = "JPEG"; f.Video.Add(data); } } catch { }
                }
                if (f.Video.Count == 0)
                {
                    string why = data.Length < 64
                        ? "No recording at this time (NVR response " + data.Length + " bytes)"
                        : "Unrecognized playback data (" + data.Length + " bytes, start: " + Hex(data, 32) + ")";
                    if (data.Length >= 64) why += DumpFailure(ch, data);
                    Status(why + " CAM " + ch);
                    ChStatus(ch, why);
                    Log.Write("Playback CAM " + ch + ": " + why);
                    return;
                }
                ChStatus(ch, null);

                if (f.Codec == "JPEG")
                {
                    Action<int, byte[]> h = Frame;
                    if (h != null) h(ch, f.Video[0]);
                }
                else
                {
                    Decode(ch, f, gen, backward);
                }
            }
        }

        DateTime lastDump = DateTime.MinValue;
        /// <summary>Simpan respons NVR yang tidak bisa dibaca ke folder log (playback_gagal_camN.bin) agar susunannya bisa dianalisis.</summary>
        string DumpFailure(int ch, byte[] data)
        {
            if (!AppSettings.Current.WriteLogs) return "";
            try
            {
                if ((DateTime.Now - lastDump).TotalSeconds < 30) return "";
                lastDump = DateTime.Now;
                string path = System.IO.Path.Combine(Log.Directory, "playback_gagal_cam" + ch + ".bin");
                int n = Math.Min(data.Length, 600 * 1024);
                var cut = new byte[n];
                Buffer.BlockCopy(data, 0, cut, 0, n);
                System.IO.File.WriteAllBytes(path, cut);
                var sb = new System.Text.StringBuilder();
                sb.Append("Playback CAM " + ch + " not recognized, " + data.Length + " bytes. Start: " + Hex(data, 160));
                var marks = new List<string>();
                for (int i = 0; i + 3 < data.Length && marks.Count < 24; i++)
                {
                    if (data[i] == 0xFF && (data[i + 1] == 0x05 || data[i + 1] == 0x06 || data[i + 1] == 0x15 || data[i + 1] == 0x16 || data[i + 1] == 0xD8))
                        marks.Add("FF" + data[i + 1].ToString("X2") + "@" + i);
                    else if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1) marks.Add("SC4@" + i);
                    else if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) marks.Add("SC3@" + i);
                }
                sb.Append(" | Penanda: " + string.Join(" ", marks.ToArray()));
                Log.Write(sb.ToString());
                return "  Data disimpan: " + path;
            }
            catch { return ""; }
        }

        class Gop
        {
            public List<byte[]> Jpgs;
            public DateTime? Start;
            public double Dur;       // detik waktu rekaman
            public int Gen;          // generasi saat diambil; basi bila buffer sudah dibuang
            public bool Backward;    // putar mundur / REW: gambar ditampilkan dari akhir GOP
        }

        class ChanOut
        {
            public int Decoding;     // GOP yang sedang / menunggu didekode (diubah dengan Interlocked)
            public readonly Queue<Gop> Q = new Queue<Gop>();
            public bool Running;
            public double Playing;   // sisa detik rekaman pada GOP yang sedang diputar (perkiraan)
            public double LastDur = 1.0;
        }
        readonly Dictionary<int, ChanOut> outs = new Dictionary<int, ChanOut>();
        static readonly int slotCount = Math.Max(2, Environment.ProcessorCount / 2);
        static readonly SemaphoreSlim decodeSlots = new SemaphoreSlim(slotCount);
        volatile int playGen;

        ChanOut Out(int ch)
        {
            lock (outs)
            {
                ChanOut co;
                if (!outs.TryGetValue(ch, out co)) { co = new ChanOut(); outs[ch] = co; }
                return co;
            }
        }

        /// <summary>Kamera ini sudah punya cukup data yang menunggu. Tanpa batas ini, bila dekode lebih lambat daripada pengambilan
        /// (gambar besar, banyak kamera, atau satu kamera tanpa rekaman), GOP menumpuk di memori sampai aplikasi di-restart.</summary>
        bool Backlogged(int ch, int cameras)
        {
            ChanOut co = Out(ch);
            int perCamera = Math.Max(2, slotCount / Math.Max(1, cameras) + 1);
            lock (co.Q) return co.Decoding >= perCamera || co.Q.Count >= 4;
        }

        /// <summary>Buang antrian putar, termasuk GOP yang sedang diputar / didekode. Hanya dipanggil dari thread pekerja.</summary>
        void Flush()
        {
            playGen++;
            lock (outs) foreach (ChanOut o in outs.Values) lock (o.Q) o.Q.Clear();
        }

        void Decode(int ch, ParsedFrame f, int gen, bool backward)
        {
            DateTime? gStart = f.GopStartUtc ?? f.UtcTime;
            double gDur = 0;
            if (f.GopStartUtc.HasValue && f.GopEndUtc.HasValue) gDur = (f.GopEndUtc.Value - f.GopStartUtc.Value).TotalSeconds;
            string exe = FfmpegPipe.FindExe();
            if (exe == null)
            {
                Status("H.264/H.265 playback needs ffmpeg.exe (put it in the application folder or set its path in Setup > Device > Connection)");
                ChStatus(ch, "ffmpeg.exe is required for H.264/H.265 playback");
                return;
            }
            bool h265 = f.Codec == "H265";
            byte[] data;
            using (var ms = new MemoryStream())
            {
                foreach (byte[] v in f.Video) ms.Write(v, 0, v.Length);
                data = ms.ToArray();
            }
            Func<int> wp = DecodeWidthProvider;
            int width = DecodeWidth;
            if (wp != null) { try { width = wp(); } catch { } }
            bool still = Mode == "PAUSE";
            ChanOut waiting = Out(ch);
            Interlocked.Increment(ref waiting.Decoding);
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool got = false;
                try
                {
                    decodeSlots.Wait();
                    got = true;
                    if (disposed || gen != playGen) return;   // sudah pindah posisi / arah: tidak perlu didekode
                    string err;
                    List<byte[]> jpgs = FfmpegPipe.DecodeOnce(exe, h265, width, data, out err, true);
                    if (jpgs.Count == 0)
                    {
                        Status("Decode CAM " + ch + " failed: " + err);
                        ChStatus(ch, "Decode failed: " + err);
                        Log.Write("Decode playback CAM " + ch + ": " + err);
                        return;
                    }
                    Action<int, byte[]> h = Frame;
                    if (h == null) return;
                    if (still) { h(ch, jpgs[jpgs.Count - 1]); return; }
                    Enqueue(ch, jpgs, gStart, gDur, gen, backward);
                }
                catch (Exception ex) { Log.Write("Decode playback CAM " + ch + ": " + ex.Message); }
                finally
                {
                    Interlocked.Decrement(ref waiting.Decoding);
                    if (got) decodeSlots.Release();
                }
            });
        }

        /// <summary>Antrian putar per kamera: GOP berikutnya tidak dibuang saat GOP sebelumnya masih diputar (penyebab loncat/patah-patah).</summary>
        void Enqueue(int ch, List<byte[]> jpgs, DateTime? start, double dur, int gen, bool backward)
        {
            ChanOut co = Out(ch);
            bool startThread = false;
            lock (co.Q)
            {
                if (gen != playGen) return;   // hasil dekode dari sebelum ganti arah / posisi
                // durasi GOP: dari waktu rekaman; bila NVR tidak menyertakannya pakai durasi GOP sebelumnya
                if (dur < 0.05 || dur > 30) dur = co.LastDur; else co.LastDur = dur;
                var g = new Gop(); g.Jpgs = jpgs; g.Start = start; g.Dur = dur; g.Gen = gen; g.Backward = backward;
                co.Q.Enqueue(g);
                while (co.Q.Count > 4) co.Q.Dequeue(); // tertinggal jauh: lompat ke yang terbaru
                if (!co.Running) { co.Running = true; startThread = true; }
            }
            if (startThread) ThreadPool.QueueUserWorkItem(delegate { PlayOut(ch, co); });
        }

        void PlayOut(int ch, ChanOut co)
        {
            try
            {
                while (!disposed && mode != "STOP")
                {
                    Gop gp; int pending;
                    lock (co.Q)
                    {
                        if (co.Q.Count == 0) { co.Running = false; co.Playing = 0; return; }
                        gp = co.Q.Dequeue();
                        pending = co.Q.Count;
                        co.Playing = gp.Dur;
                    }
                    List<byte[]> g = gp.Jpgs;
                    Action<int, byte[]> h = Frame;
                    if (h == null || g.Count == 0) continue;
                    string m = mode;
                    double span;   // milidetik waktu putar nyata untuk GOP ini
                    if (m == "FF" || m == "REW") span = Math.Max(400, periodMs * 0.95) / (1 + pending);
                    else
                    {
                        span = gp.Dur * 1000.0 / Speed;
                        if (pending > 2) span /= 1 + 0.25 * (pending - 2);   // buffer menumpuk: kejar pelan-pelan, bukan loncat
                    }
                    if (double.IsNaN(span) || double.IsInfinity(span) || span < 1) span = 1;   // guard: bad duration/speed must never produce a zero or infinite step
                    double gap = span / g.Count;
                    int step = 1;
                    if (gap < 30) { step = (int)Math.Min(g.Count, Math.Max(1, Math.Ceiling(30.0 / Math.Max(gap, 0.001)))); gap = span / Math.Ceiling((double)g.Count / step); }
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    int shown = 0;
                    for (int k = 0; k < g.Count && !disposed && mode != "STOP" && gp.Gen == playGen; k += step)
                    {
                        int i = gp.Backward ? g.Count - 1 - k : k;   // dekoder menghasilkan urutan rekam (maju)
                        h(ch, g[i]);
                        if (gp.Start.HasValue)
                        {
                            DateTime t = gp.Start.Value.AddSeconds(gp.Dur * i / g.Count);
                            SetShown(t);
                        }
                        shown++;
                        lock (co.Q) { co.Playing = gp.Dur * Math.Max(0, g.Count - k) / g.Count; }
                        double due = shown * gap;
                        double wait = due - sw.Elapsed.TotalMilliseconds;
                        if (wait > 1) Thread.Sleep((int)wait);
                    }
                }
            }
            catch (Exception ex) { Log.Write("Playback putar CAM " + ch + ": " + ex.Message); }
            finally { lock (co.Q) { co.Running = false; co.Playing = 0; } }
        }

        public virtual void Dispose()
        {
            if (disposed) return;
            disposed = true;
            mode = "STOP";
            if (timer != null) { timer.Dispose(); timer = null; }
            // logout dijalankan di thread pekerja setelah antrian habis: kalau di thread lain, perintah yang masih antre
            // (Prepare -> EnsureLogin) bisa login ulang setelah logout dan sesi NVR bocor.
            worker.Post(delegate
            {
                try
                {
                    if (sess.IsLoggedIn && maskApplied.Length > 0)
                    {
                        try { sess.Cmd("hdrctl.cgi", "PC=AS60&PLAYCMD=STOP&2ND=OFF&TIMEF=" + Timef.Format(DateTime.UtcNow)); } catch { }
                    }
                    sess.Logout();
                }
                catch { }
            });
            worker.Close();
        }

        // ---------- satu frame untuk thumbnail ----------

        /// <summary>Ambil satu gambar (JPEG) kamera pada waktu tertentu memakai sesi sendiri; null bila tidak ada rekaman. Blokir (panggil dari thread latar).</summary>
        public static byte[] CaptureStill(NvrRecord nvr, int channel, DateTime utc, int width)
        {
            var s = new NvrSession("thumbnail " + nvr.Name, nvr.ToEndpoint());
            byte[] result = null;
            FfmpegPipe ff = null;
            try
            {
                s.EnsureLogin();
                int max = Math.Max(Math.Max(1, nvr.MaxChannels), channel);
                var m = new char[max];
                for (int i = 0; i < max; i++) m[i] = '0';
                m[channel - 1] = '1';
                s.Cmd("hdrctl.cgi", "PC=AS60&MASK=" + new string(m));
                s.Cmd("hdrctl.cgi", "PC=AS60&PLAYCMD=GOTODATE&2ND=OFF&TIMEF=" + Timef.Format(utc) + "&SDBACKUP=0&NOTIME=ON");
                byte[] data = s.CmdBytes("camera.cgi", "CAM=" + channel, 30000);
                ParsedFrame f = FrameParser.Parse(data);
                if (f.Video.Count == 0) return null;
                if (f.Codec == "JPEG") return f.Video[0];

                string exe = FfmpegPipe.FindExe();
                if (exe == null) return null;
                var got = new ManualResetEvent(false);
                byte[] first = null;
                ff = new FfmpegPipe(exe, f.Codec == "H265", width, "thumb", delegate(byte[] jpg)
                {
                    if (first == null) { first = jpg; got.Set(); }
                }, HwAccels.Usable);
                foreach (byte[] v in f.Video) ff.Input.Write(v, 0, v.Length);
                ff.Input.Flush();
                got.WaitOne(8000);
                result = first;
                try { s.Cmd("hdrctl.cgi", "PC=AS60&PLAYCMD=STOP&2ND=OFF&TIMEF=" + Timef.Format(utc)); } catch { }
            }
            catch (Exception ex)
            {
                Log.Write("Thumbnail CAM " + channel + ": " + ex.Message);
            }
            finally
            {
                if (ff != null) { try { ff.Dispose(); } catch { } }
                try { s.Logout(); } catch { }
            }
            return result;
        }
    }
}
