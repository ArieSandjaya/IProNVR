using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace IproNvrTool
{
    /// <summary>Pilihan akselerasi dekode GPU untuk ffmpeg (-hwaccel). Nilai tersimpan di AppSettings.HwAccel.</summary>
    public static class HwAccels
    {
        public static readonly string[] Values = new string[] { "auto", "d3d11va", "dxva2", "cuda", "qsv", "none" };
        public static readonly string[] Items = new string[]
        {
            "Automatic (GPU if available)",
            "GPU - Direct3D 11 (NVIDIA / AMD / Intel)",
            "GPU - DXVA2",
            "GPU - NVIDIA CUDA (NVDEC)",
            "GPU - Intel Quick Sync",
            "CPU only (no GPU)"
        };

        public static int ToIndex(string value)
        {
            int i = Array.IndexOf(Values, (value ?? "").Trim().ToLowerInvariant());
            return i < 0 ? 0 : i;
        }

        static long failedTick;   // saat terakhir GPU gagal (Environment.TickCount); 0 = belum pernah
        public static void MarkFailed() { failedTick = Environment.TickCount | 1; }
        /// <summary>GPU diprioritaskan; CPU hanya dipakai bila GPU dimatikan di pengaturan atau baru saja gagal (dicoba lagi tiap 10 menit).</summary>
        public static bool Usable
        {
            get
            {
                if (AppSettings.Current.HwAccel == "none") return false;
                long t = failedTick;
                return t == 0 || unchecked(Environment.TickCount - (int)t) > 600000;
            }
        }

        /// <summary>Argumen ffmpeg sebelum -i. Kosong bila CPU saja. codecForQsv: "h264"/"hevc" bila diketahui (mode pipe).</summary>
        public static string Args(string mode, string codecForQsv)
        {
            string m = Values[ToIndex(mode)];
            if (m == "none") return "";
            string a = "-hwaccel " + m + " ";
            if (m == "qsv" && !string.IsNullOrEmpty(codecForQsv)) a += "-c:v " + codecForQsv + "_qsv ";
            return a;
        }
    }

    /// <summary>Dekoder H.264 / H.265 memakai ffmpeg.exe lewat pipe:
    /// stream Annex-B ditulis ke stdin, gambar JPEG (MJPEG) dibaca dari stdout.
    /// ffmpeg.exe tidak ikut dibundel; letakkan di folder aplikasi, di PATH, atau isi path-nya di tab Koneksi.</summary>
    public class FfmpegPipe : IDisposable
    {
        public static string FindExe()
        {
            string cfg = AppSettings.Current.FfmpegPath;
            if (!string.IsNullOrEmpty(cfg) && File.Exists(cfg)) return cfg;

            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            if (File.Exists(local)) return local;

            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                try
                {
                    string d = dir.Trim().Trim('"');
                    if (d.Length == 0) continue;
                    string f = Path.Combine(d, "ffmpeg.exe");
                    if (File.Exists(f)) return f;
                }
                catch { }
            }
            return null;
        }

        /// <summary>Dekode satu potongan stream Annex-B (mis. satu GOP playback) menjadi daftar JPEG. Proses ffmpeg sekali pakai:
        /// stdin ditutup setelah data ditulis sehingga semua gambar (termasuk yang terakhir) keluar. Blokir; panggil dari thread latar.</summary>
        public static List<byte[]> DecodeOnce(string exe, bool h265, int width, byte[] data, out string error, bool hw)
        {
            hw = hw && HwAccels.Usable;
            string codec = h265 ? "hevc" : "h264";
            List<byte[]> r = DecodeOnceCore(exe, codec, codec, width, data, out error, hw);
            if (r.Count == 0 && hw)
            {
                r = DecodeOnceCore(exe, codec, codec, width, data, out error, false); // GPU gagal -> CPU
                if (r.Count > 0) { HwAccels.MarkFailed(); Log.Write("GPU decode failed, switching to CPU (GPU will be retried in 10 minutes)."); }
            }
            return r;
        }

        public static List<byte[]> DecodeOnce(string exe, bool h265, int width, byte[] data, out string error)
        {
            string codec = h265 ? "hevc" : "h264";
            return DecodeOnceCore(exe, codec, codec, width, data, out error, false);
        }

        /// <summary>Seperti DecodeOnce untuk data berpembungkus (mis. "dhav"); format null = dikenali ffmpeg sendiri.</summary>
        public static List<byte[]> DecodeData(string exe, string format, int width, byte[] data, out string error, bool hw)
        {
            hw = hw && HwAccels.Usable;
            List<byte[]> r = DecodeOnceCore(exe, format, null, width, data, out error, hw);
            if (r.Count == 0 && hw)
            {
                r = DecodeOnceCore(exe, format, null, width, data, out error, false); // GPU gagal -> CPU
                if (r.Count > 0) { HwAccels.MarkFailed(); Log.Write("GPU decode failed, switching to CPU (GPU will be retried in 10 minutes)."); }
            }
            return r;
        }

        static List<byte[]> DecodeOnceCore(string exe, string format, string hwCodec, int width, byte[] data, out string error, bool hw)
        {
            error = null;
            var result = new List<byte[]>();
            var sb = new StringBuilder();
            sb.Append("-hide_banner -loglevel error -nostats ");
            if (hw) sb.Append(HwAccels.Args(AppSettings.Current.HwAccel, hwCodec));
            if (format != null) sb.Append("-f " + format + " ");
            // beberapa proses ffmpeg jalan bersamaan (satu per kamera): batasi thread tiap proses supaya CPU tidak habis dan UI tetap responsif
            sb.Append("-threads 2 ");
            sb.Append("-i pipe:0 -an ");
            // playback: perkecil hanya bila sumber lebih besar dari lebar tampil (tidak pernah diperbesar), skala bicubic, JPEG kualitas tinggi
            if (width > 0) sb.Append("-vf scale=w=min(" + width + "\\,iw):h=-2:flags=bicubic ");
            sb.Append(VsyncArg());
            sb.Append("-pix_fmt yuvj420p -q:v 2 -f image2pipe -vcodec mjpeg pipe:1");
            var psi = new ProcessStartInfo(exe, sb.ToString());
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }   // jangan rebut CPU dari thread UI aplikasi
                var err = new StringBuilder();
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null && err.Length < 2000) err.AppendLine(e.Data); };
                p.BeginErrorReadLine();
                var writer = new Thread(delegate()
                {
                    try
                    {
                        p.StandardInput.BaseStream.Write(data, 0, data.Length);
                        p.StandardInput.BaseStream.Flush();
                    }
                    catch { }
                    try { p.StandardInput.Close(); } catch { }
                });
                writer.IsBackground = true;
                writer.Start();

                var ms = new MemoryStream();
                var buf = new byte[64 * 1024];
                Stream o = p.StandardOutput.BaseStream;
                int n;
                while ((n = o.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } }
                writer.Join(2000);

                byte[] acc = ms.ToArray();
                int pos = 0;
                while (true)
                {
                    int soi = IndexOf(acc, 0xFF, 0xD8, pos, acc.Length);
                    if (soi < 0) break;
                    int eoi = IndexOf(acc, 0xFF, 0xD9, soi + 2, acc.Length);
                    if (eoi < 0) break;
                    var jpg = new byte[eoi + 2 - soi];
                    Buffer.BlockCopy(acc, soi, jpg, 0, jpg.Length);
                    result.Add(jpg);
                    pos = eoi + 2;
                }
                if (result.Count == 0) error = err.Length > 0 ? err.ToString().Trim() : "ffmpeg produced no picture";
            }
            return result;
        }

        readonly Process _p;
        readonly Stream _in;
        readonly Action<byte[]> _onJpeg;
        readonly string _name;
        volatile bool _closed;
        volatile bool _hwError;

        /// <summary>True bila ffmpeg melaporkan masalah akselerasi GPU (driver/perangkat tidak mendukung).</summary>
        public bool HwError { get { return _hwError; } }

        /// <summary>Tulis stream Annex-B ke sini (ter-buffer; panggil Flush() setelah tiap gambar). Null pada mode RTSP.</summary>
        public Stream Input { get { return _in; } }

        /// <summary>True bila proses ffmpeg sudah berhenti (stream RTSP terputus / gagal tersambung).</summary>
        public bool HasExited
        {
            get
            {
                try { return _p.HasExited; }
                catch { return true; }
            }
        }

        /// <summary>Mode pipe: stream Annex-B H.264/H.265 dari NVR ditulis ke Input.</summary>
        public FfmpegPipe(string exe, bool h265, int width, string name, Action<byte[]> onJpeg, bool hw = false)
            : this(exe, PipeArgs(h265, width, hw), true, name, onJpeg)
        {
        }

        /// <summary>Playback lewat HTTP: data rekaman (DAV Dahua) ditulis ke Input; -re memutarnya sesuai waktu rekaman (1x),
        /// sehingga pengambilan data dari perangkat ikut tertahan. format null = dikenali ffmpeg sendiri.</summary>
        public static FfmpegPipe ForPlaybackData(string exe, string format, int width, string name, Action<byte[]> onJpeg, bool hw = false)
        {
            var sb = new StringBuilder();
            sb.Append("-hide_banner -loglevel error -nostats -flags low_delay ");
            if (hw) sb.Append(HwAccels.Args(AppSettings.Current.HwAccel, null));
            sb.Append("-probesize 200000 -analyzeduration 1000000 -re ");
            if (format != null) sb.Append("-f " + format + " ");
            sb.Append("-i pipe:0 -an ");
            if (width > 0) sb.Append("-vf scale=" + width + ":-2:flags=fast_bilinear ");
            sb.Append(VsyncArg());
            sb.Append("-pix_fmt yuvj420p -q:v 5 -flush_packets 1 -f image2pipe -vcodec mjpeg pipe:1");
            return new FfmpegPipe(exe, sb.ToString(), true, name, onJpeg);
        }

        /// <summary>Data masukan habis: tutup stdin supaya ffmpeg menyelesaikan sisa gambar lalu berhenti.</summary>
        public void EndInput()
        {
            try { if (_in != null) { _in.Flush(); _p.StandardInput.Close(); } } catch { }
        }

        /// <summary>Mode RTSP: ffmpeg membuka sendiri URL RTSP kamera (TCP) dan mendekodenya; codec dideteksi otomatis.</summary>
        public static FfmpegPipe ForRtsp(string exe, string url, int width, string name, Action<byte[]> onJpeg, bool hw = false, int maxFps = 0, bool bmp = false, Action<byte[], int, int> onSpan = null)
        {
            var sb = new StringBuilder();
            sb.Append("-hide_banner -loglevel error -nostats -fflags nobuffer -flags low_delay ");
            if (hw) sb.Append(HwAccels.Args(AppSettings.Current.HwAccel, null));
            // banyak stream kecil: satu thread dekode per proses (puluhan proses x banyak thread = rebutan CPU) dan loop filter dilewati (~8% lebih ringan)
            if (maxFps > 0 && !hw) sb.Append("-threads 1 ");
            if (maxFps > 0 && maxFps <= 20) sb.Append("-skip_loop_filter all ");
            sb.Append((url.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase) ? "-rtsp_transport tcp " : "") + "-probesize 200000 -analyzeduration 1000000 ");
            sb.Append("-i \"" + url.Replace("\"", "%22") + "\" -an ");
            // batas fps DI ffmpeg (sebelum scale dan encode MJPEG): frame yang toh tidak ditampilkan tidak perlu di-skala/di-encode
            string vf = (maxFps > 0 ? "fps=" + maxFps : "") + (width > 0 ? (maxFps > 0 ? "," : "") + "scale=" + width + ":-2:flags=fast_bilinear" : "");
            if (vf.Length > 0) sb.Append("-vf " + vf + " ");
            sb.Append(VsyncArg());
            // bmp: tanpa kompresi -> ffmpeg tidak meng-encode JPEG dan aplikasi tidak men-decode JPEG (~30-40% lebih ringan per stream)
            if (bmp) sb.Append("-pix_fmt bgr24 -flush_packets 1 -f image2pipe -vcodec bmp pipe:1");
            else sb.Append("-pix_fmt yuvj420p -q:v 5 -flush_packets 1 -f image2pipe -vcodec mjpeg pipe:1");
            return new FfmpegPipe(exe, sb.ToString(), false, name, onJpeg, bmp, onSpan);
        }

        static string _vsync;
        /// <summary>Opsi agar ffmpeg tidak menduplikasi/membuang gambar (penyebab video patah-patah): "-fps_mode passthrough" (ffmpeg >= 5.1) atau "-vsync 0".</summary>
        static string VsyncArg()
        {
            if (_vsync != null) return _vsync;
            string r = "-vsync 0 ";
            try
            {
                string exe = FindExe();
                if (exe != null)
                {
                    var psi = new ProcessStartInfo(exe, "-version");
                    psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true;
                    using (Process p = Process.Start(psi))
                    {
                        string o = p.StandardOutput.ReadLine() ?? "";
                        p.WaitForExit(3000);
                        var m = System.Text.RegularExpressions.Regex.Match(o, @"version\s+[nN]?(\d+)\.(\d+)");
                        if (m.Success)
                        {
                            int maj = int.Parse(m.Groups[1].Value), min = int.Parse(m.Groups[2].Value);
                            if (maj > 5 || (maj == 5 && min >= 1)) r = "-fps_mode passthrough ";
                        }
                        else if (o.IndexOf("git-", StringComparison.OrdinalIgnoreCase) >= 0 || o.IndexOf("N-", StringComparison.Ordinal) >= 0)
                            r = "-fps_mode passthrough "; // build git/nightly: terbaru
                    }
                }
            }
            catch { }
            _vsync = r;
            return r;
        }

        static string PipeArgs(bool h265, int width, bool hw)
        {
            var sb = new StringBuilder();
            sb.Append("-hide_banner -loglevel error -nostats -flags low_delay ");
            if (hw) sb.Append(HwAccels.Args(AppSettings.Current.HwAccel, h265 ? "hevc" : "h264"));
            sb.Append("-probesize 65536 -analyzeduration 0 ");
            sb.Append(h265 ? "-f hevc " : "-f h264 ");
            sb.Append("-i pipe:0 -an ");
            if (width > 0) sb.Append("-vf scale=" + width + ":-2:flags=fast_bilinear ");
            sb.Append(VsyncArg());
            sb.Append("-pix_fmt yuvj420p -q:v 5 -flush_packets 1 -f image2pipe -vcodec mjpeg pipe:1");
            return sb.ToString();
        }

        readonly bool _bmp;
        /// <summary>Bila diisi: frame JPEG diserahkan sebagai potongan buffer baca (tanpa alokasi); penerima WAJIB selesai memakainya sebelum kembali (buffer dipakai ulang).</summary>
        readonly Action<byte[], int, int> _onSpan;

        FfmpegPipe(string exe, string args, bool useStdin, string name, Action<byte[]> onJpeg, bool bmp = false, Action<byte[], int, int> onSpan = null)
        {
            _bmp = bmp;
            _onSpan = onSpan;
            _name = name;
            _onJpeg = onJpeg;

            var psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = useStdin;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            _p = Process.Start(psi);
            if (useStdin) _in = new BufferedStream(_p.StandardInput.BaseStream, 64 * 1024);

            var t1 = new Thread(ReadFrames);
            t1.IsBackground = true;
            t1.Start();
            var t2 = new Thread(ReadErrors);
            t2.IsBackground = true;
            t2.Start();
        }

        static int IndexOf(byte[] d, byte a, byte b, int from, int len)
        {
            for (int i = from; i + 1 < len; i++)
            {
                if (d[i] == a && d[i + 1] == b) return i;
            }
            return -1;
        }

        static bool ReadExact(Stream s, byte[] b, int off, int n)
        {
            while (n > 0)
            {
                int r = s.Read(b, off, n);
                if (r <= 0) return false;
                off += r; n -= r;
            }
            return true;
        }

        /// <summary>Mode BMP: panjang tiap frame ada di header ("BM" + ukuran file 4 byte), jadi dibaca persis tanpa mencari penanda.</summary>
        void ReadBmpFrames()
        {
            try
            {
                Stream s = _p.StandardOutput.BaseStream;
                var hdr = new byte[6];
                while (!_closed)
                {
                    if (!ReadExact(s, hdr, 0, 2)) break;
                    if (hdr[0] != (byte)'B' || hdr[1] != (byte)'M')
                    {
                        // tidak sinkron: geser satu byte sampai ketemu "BM"
                        hdr[0] = hdr[1];
                        if (!ReadExact(s, hdr, 1, 1)) break;
                        if (hdr[0] != (byte)'B' || hdr[1] != (byte)'M') continue;
                    }
                    if (!ReadExact(s, hdr, 2, 4)) break;
                    int size = hdr[2] | (hdr[3] << 8) | (hdr[4] << 16) | (hdr[5] << 24);
                    if (size < 64 || size > 64 * 1024 * 1024) continue;
                    var frame = new byte[size];
                    Buffer.BlockCopy(hdr, 0, frame, 0, 6);
                    if (!ReadExact(s, frame, 6, size - 6)) break;
                    if (!_closed) _onJpeg(frame);
                }
            }
            catch { }
        }

        void ReadFrames()
        {
            if (_bmp) { ReadBmpFrames(); return; }
            try
            {
                Stream s = _p.StandardOutput.BaseStream;
                var buf = new byte[128 * 1024];
                var acc = new byte[512 * 1024];
                int len = 0;
                while (!_closed)
                {
                    int n = s.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    if (len + n > acc.Length) Array.Resize(ref acc, Math.Max(acc.Length * 2, len + n));
                    Buffer.BlockCopy(buf, 0, acc, len, n);
                    len += n;

                    int pos = 0;
                    while (true)
                    {
                        int soi = IndexOf(acc, 0xFF, 0xD8, pos, len);
                        if (soi < 0) { pos = Math.Max(pos, len - 1); break; }
                        int eoi = IndexOf(acc, 0xFF, 0xD9, soi + 2, len);
                        if (eoi < 0) { pos = soi; break; }
                        int flen = eoi + 2 - soi;
                        if (_onSpan != null)
                        {
                            int at = soi;
                            pos = eoi + 2;
                            if (!_closed) _onSpan(acc, at, flen);
                        }
                        else
                        {
                            var jpg = new byte[flen];
                            Buffer.BlockCopy(acc, soi, jpg, 0, flen);
                            pos = eoi + 2;
                            if (!_closed) _onJpeg(jpg);
                        }
                    }
                    if (pos > 0)
                    {
                        Buffer.BlockCopy(acc, pos, acc, 0, len - pos);
                        len -= pos;
                    }
                }
            }
            catch { }
        }

        static bool IsHwMessage(string line)
        {
            string l = line.ToLowerInvariant();
            return l.Contains("hwaccel") || l.Contains("hardware") || l.Contains("cuda") || l.Contains("cuvid")
                || l.Contains("d3d11") || l.Contains("dxva") || l.Contains("qsv") || l.Contains("device creation")
                || l.Contains("no device") || l.Contains("nvdec");
        }

        /// <summary>Metode akselerasi yang dikenal ffmpeg.exe ini (hasil "ffmpeg -hwaccels"), mis. "cuda, dxva2, d3d11va"; null bila gagal.</summary>
        public static string ListHwAccels(string exe)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, "-hide_banner -hwaccels");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(5000);
                    var names = new System.Collections.Generic.List<string>();
                    foreach (string line in output.Split('\n'))
                    {
                        string t = line.Trim();
                        if (t.Length == 0 || t.EndsWith(":", StringComparison.Ordinal)) continue;
                        names.Add(t);
                    }
                    return string.Join(", ", names.ToArray());
                }
            }
            catch { return null; }
        }

        static int Exec(string exe, string args, int timeoutMs, StringBuilder output)
        {
            var psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                DataReceivedEventHandler h = delegate (object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) { lock (output) { output.AppendLine(e.Data); } }
                };
                p.OutputDataReceived += h;
                p.ErrorDataReceived += h;
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    return -999;
                }
                p.WaitForExit(); // pastikan semua keluaran terbaca
                return p.ExitCode;
            }
        }

        /// <summary>Tes sungguhan akselerasi GPU: membuat video H.264 kecil (butuh libx264 di ffmpeg ini) lalu
        /// mendekodenya dengan mode terpilih. Mengembalikan teks ringkas hasilnya.</summary>
        public static string TestHwAccel(string exe, string mode)
        {
            string m = HwAccels.Values[HwAccels.ToIndex(mode)];
            if (m == "none") return "'CPU only' mode selected - nothing to test.";
            string tmp = Path.Combine(Path.GetTempPath(), "ipro_gputest_" + Guid.NewGuid().ToString("N") + ".mp4");
            try
            {
                var mk = new StringBuilder();
                int rc = Exec(exe, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=size=640x360:rate=10 -t 1 -c:v libx264 -pix_fmt yuv420p \"" + tmp + "\"", 30000, mk);
                if (rc != 0 || !File.Exists(tmp))
                    return "Test skipped: this ffmpeg cannot create an H.264 test video (needs libx264). Use the 'full'/'gyan' ffmpeg build.";

                var o = new StringBuilder();
                rc = Exec(exe, "-hide_banner -loglevel verbose " + HwAccels.Args(mode, "h264") + "-i \"" + tmp + "\" -f null -", 30000, o);
                string text = o.ToString();
                bool failed = rc != 0
                    || text.IndexOf("Failed setup", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("Device creation failed", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("Failed to set value", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("No device available", StringComparison.OrdinalIgnoreCase) >= 0;
                bool used = text.IndexOf("hwaccel type", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("Created hwaccel", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("Using auto hwaccel", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("hardware accelerated", StringComparison.OrdinalIgnoreCase) >= 0;

                var sb = new StringBuilder();
                if (failed) sb.AppendLine("FAILED - the GPU/driver cannot be used with mode '" + m + "'. Try another mode, update the GPU driver, or choose CPU only. (During live view the application automatically falls back to CPU if the GPU fails.)");
                else if (used) sb.AppendLine("SUCCESS - H.264 decoding uses the GPU (mode '" + m + "').");
                else sb.AppendLine("ffmpeg ran, but there is no evidence the GPU was used (probably fell back to CPU).");
                int shown = 0;
                foreach (string line in text.Split('\n'))
                {
                    string t = line.Trim();
                    if (t.Length == 0) continue;
                    if (IsHwMessage(t))
                    {
                        sb.AppendLine("  " + (t.Length > 150 ? t.Substring(0, 150) : t));
                        if (++shown >= 4) break;
                    }
                }
                return sb.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                return "The test could not be run: " + ex.Message;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        volatile string _lastError;
        /// <summary>Baris galat terakhir dari ffmpeg (tanpa user/password), "" bila belum ada.</summary>
        public string LastError { get { return _lastError ?? ""; } }

        /// <summary>Samarkan user dan password pada URL RTSP sebelum ditulis ke log atau ditampilkan.</summary>
        public static string HidePassword(string text)
        {
            return System.Text.RegularExpressions.Regex.Replace(text ?? "", "(rtsps?://)[^/\\s\"']*@", "$1***@",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        void ReadErrors()
        {
            try
            {
                string line;
                int count = 0;
                while ((line = _p.StandardError.ReadLine()) != null)
                {
                    if (_closed) continue;
                    if (IsHwMessage(line)) _hwError = true;
                    line = HidePassword(line);
                    if (line.Trim().Length > 0) _lastError = line.Trim();
                    if (count++ < 25) Log.Write("ffmpeg " + _name + ": " + line);
                }
            }
            catch { }
        }

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            try { _p.Kill(); } catch { }
            try { if (_in != null) _in.Close(); } catch { }
            try { _p.Dispose(); } catch { }
        }
    }
}
