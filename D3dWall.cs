using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>
    /// Wall Direct3D (uji coba): dekode GPU D3D11VA + render D3D11 di dalam proses (modul IproD3D.dll, dimuat lewat reflection).
    /// Satu jendela per layar; semua kamera group digambar di satu swapchain. Bila modul/DLL ffmpeg tidak ada, hanya muncul pesan.
    /// </summary>
    public static class D3dWall
    {
        static readonly Dictionary<string, Form> open = new Dictionary<string, Form>();
        /// <summary>true saat aplikasi keluar: jendela yang tertutup tetap tercatat supaya dipulihkan pada start berikutnya.</summary>
        public static volatile bool Exiting;

        static readonly SerialWorker PtzWorker = new SerialWorker(150);

        static bool cellTried, cellOk;
        static MethodInfo cellMake;
        static Type entryType;   // modul GPU yang sudah dimuat (lewat kotak Live maupun Wall)
        static FieldInfo progressField, beatField;
        static PropertyInfo whereProp;

        /// <summary>Sudah berapa detik thread render kotak GPU tidak menyelesaikan satu putaran (macet = besar); -1 bila modul GPU tidak dipakai.
        /// where = langkah/kotak tempat ia terakhir tercatat.</summary>
        public static double RenderStallSec(out string where)
        {
            where = null;
            try
            {
                Type t = entryType;
                if (t == null) return -1;
                if (beatField == null) { beatField = t.GetField("RenderBeat"); whereProp = t.GetProperty("RenderWhere"); }
                if (beatField == null) return -1;
                long beat = (long)beatField.GetValue(null);
                if (beat == 0) return -1;
                double age = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - beat) / System.Diagnostics.Stopwatch.Frequency;
                if (age > 5 && whereProp != null) where = whereProp.GetValue(null, null) as string;
                return age;
            }
            catch { return -1; }
        }

        /// <summary>Total frame yang sudah didekode modul GPU (naik terus selama video jalan); -1 bila modul GPU tidak dipakai.</summary>
        public static long DecodeProgress()
        {
            try
            {
                if (progressField == null)
                {
                    if (entryType == null) return -1;
                    progressField = entryType.GetField("Progress");
                    if (progressField == null) return -1;
                }
                return (long)progressField.GetValue(null);
            }
            catch { return -1; }
        }

        /// <summary>Teruskan pilihan "tulis file log" ke modul GPU (d3d.log). Tidak berpengaruh pada IproD3D.dll versi lama.</summary>
        public static void ApplyLogging() { ApplyLogging(entryType); }

        static void ApplyLogging(Type entry)
        {
            try
            {
                var f = entry == null ? null : entry.GetField("LogEnabled");
                if (f != null) f.SetValue(null, AppSettings.Current.WriteLogs);
            }
            catch { }
        }

        /// <summary>Jumlah gambar kamera GPU yang sedang tampil (kotak Live + tile Wall); 0 bila modul GPU tidak dipakai.</summary>
        public static int ActiveVideo()
        {
            try
            {
                if (entryType == null) return 0;
                var p = entryType.GetProperty("ActiveVideo");
                return p == null ? 0 : (int)p.GetValue(null, null);
            }
            catch { return 0; }
        }

        /// <summary>Bangun ulang semua gambar GPU tanpa menutup jendela. false bila IproD3D.dll masih versi lama.</summary>
        public static bool Rebuild(string reason)
        {
            try
            {
                var m = entryType == null ? null : entryType.GetMethod("Rebuild");
                if (m == null) return false;
                m.Invoke(null, new object[] { reason });
                return true;
            }
            catch { return false; }
        }

        /// <summary>Buat kotak kamera berdekode GPU untuk Operation/Live window. null bila modul/DLL tidak tersedia (pakai dekoder lama).</summary>
        /// <summary>Adaptive stream (seperti XProtect): stream utama bila kotak lebih lebar dari resolusi substream, selain itu substream.
        /// Histeresis agar tidak bolak-balik: naik saat lebar &gt; 1,05x lebar sub, turun saat &lt; 0,8x.</summary>
        public static bool WantMain(int tileWidthPx, CameraRecord cam, bool currentlyMain)
        {
            if (!AppSettings.Current.AdaptiveStream) return false;
            int subW = cam != null && cam.Width.HasValue && cam.Width.Value >= 160 ? cam.Width.Value : 640;
            return currentlyMain ? tileWidthPx >= subW * 0.8 : tileWidthPx > subW * 1.05;
        }

        public static void SetMain(Control c, bool main)
        {
            try
            {
                var p = c.GetType().GetProperty("UseMain");
                if (p != null) p.SetValue(c, main, null);
            }
            catch { }
        }

        public static void SetRotation(Control c, float deg)
        {
            try
            {
                var p = c.GetType().GetProperty("Rotation");
                if (p != null) p.SetValue(c, deg, null);
            }
            catch { }
        }

        public static bool CanRotate(Control c)
        {
            try { return c.GetType().GetProperty("Rotation") != null; } catch { return false; }
        }

        public static bool IsMain(Control c)
        {
            try
            {
                var p = c.GetType().GetProperty("UseMain");
                return p != null && (bool)p.GetValue(c, null);
            }
            catch { return false; }
        }

        public static bool HasMain(Control c)
        {
            try
            {
                var p = c.GetType().GetProperty("HasMain");
                return p != null && (bool)p.GetValue(c, null);
            }
            catch { return false; }
        }

        public static Control CreateCell(string name, string url) { return CreateCell(name, url, null); }

        public static Control CreateCell(string name, string url, string mainUrl)
        {
            if (!AppSettings.Current.D3dLive || string.IsNullOrEmpty(url)) return null;
            if (!cellTried)
            {
                cellTried = true;
                try
                {
                    string dir = FindDir();
                    string mod = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IproD3D.dll");
                    if (dir != null && File.Exists(mod))
                    {
                        Type entry = Assembly.LoadFrom(mod).GetType("IproD3D.Entry", true);
                        ApplyLogging(entry);
                        string probe = (string)entry.GetMethod("Probe").Invoke(null, new object[] { dir });
                        if (probe == null) { entryType = entry; cellMake = entry.GetMethod("CreateCell"); cellDir = dir; cellOk = cellMake != null; }
                        else Log.Write("GPU display: ffmpeg DLLs failed to load: " + probe);
                    }
                    else Log.Write("GPU display inactive: " + (dir == null ? "ffmpeg 9 DLLs not found (ffmpeg9 folder)" : "IproD3D.dll missing"));
                }
                catch (Exception ex) { Log.Write("GPU display: " + Inner(ex).Message); }
            }
            if (!cellOk) return null;
            try
            {
                Action<string> log = delegate(string m) { try { Log.Write(m); } catch { } };
                int fps = AppSettings.Current.D3dFps <= 0 ? 15 : AppSettings.Current.D3dFps;
                return (Control)cellMake.Invoke(null, new object[] { name, url, mainUrl, cellDir, fps, log });
            }
            catch (Exception ex) { Log.Write("GPU display: " + Inner(ex).Message); cellOk = false; return null; }
        }

        static string cellDir;
        static MethodInfo snapM, headlessM;
        static PropertyInfo picProp;

        /// <summary>Kotak GPU sudah punya gambar pertama.</summary>
        public static bool HasPicture(Control c)
        {
            try
            {
                if (picProp == null) picProp = c.GetType().GetProperty("HasPicture");
                return picProp != null && (bool)picProp.GetValue(c, null);
            }
            catch { return false; }
        }

        /// <summary>Frame yang sedang tampil di kotak GPU sebagai Bitmap (null bila belum ada).</summary>
        public static Bitmap Snapshot(Control c, int maxW)
        {
            try
            {
                if (snapM == null) snapM = c.GetType().GetMethod("Snapshot");
                return (Bitmap)snapM.Invoke(c, new object[] { maxW });
            }
            catch (Exception ex) { try { Log.Write("Snapshot GPU: " + Inner(ex).Message); } catch { } return null; }
        }

        public static void SetHeadless(Control c)
        {
            try
            {
                var p = c.GetType().GetProperty("Headless");
                if (p != null) p.SetValue(c, true, null);
            }
            catch { }
        }

        static PropertyInfo zoomLevelProp;
        static MethodInfo zoomByM, zoomResetM;

        /// <summary>Pembesaran zoom digital kotak GPU (1 = tanpa zoom).</summary>
        public static float ZoomLevel(Control c)
        {
            try
            {
                if (zoomLevelProp == null) zoomLevelProp = c.GetType().GetProperty("ZoomLevel");
                return zoomLevelProp == null ? 1f : (float)zoomLevelProp.GetValue(c, null);
            }
            catch { return 1f; }
        }

        /// <summary>Kotak GPU mendukung tombol zoom digital (versi IproD3D.dll yang baru).</summary>
        public static bool CanZoom(Control c)
        {
            try { return c != null && c.GetType().GetMethod("ZoomBy") != null; } catch { return false; }
        }

        public static void ZoomBy(Control c, float f)
        {
            try
            {
                if (zoomByM == null) zoomByM = c.GetType().GetMethod("ZoomBy");
                if (zoomByM != null) zoomByM.Invoke(c, new object[] { f });
            }
            catch { }
        }

        public static void ResetZoom(Control c)
        {
            try
            {
                if (zoomResetM == null) zoomResetM = c.GetType().GetMethod("ResetZoom");
                if (zoomResetM != null) zoomResetM.Invoke(c, null);
            }
            catch { }
        }

        static PropertyInfo zoomedProp;

        public static bool IsZoomed(Control c)
        {
            try
            {
                if (zoomedProp == null) zoomedProp = c.GetType().GetProperty("Zoomed");
                return zoomedProp != null && (bool)zoomedProp.GetValue(c, null);
            }
            catch { return false; }
        }

        static string Key(GroupRec g, Screen s) { return g.Id + "|" + s.DeviceName; }

        static void Remember(GroupRec g, Screen s, bool add)
        {
            try
            {
                var list = AppSettings.Current.D3dOpen;
                lock (list)
                {
                    list.RemoveAll(delegate(D3dOpenRec r) { return r.GroupId == g.Id && r.Screen == s.DeviceName; });
                    if (add) list.Add(new D3dOpenRec { GroupId = g.Id, GroupName = g.Name, Screen = s.DeviceName });
                }
                AppSettings.Current.Save();
            }
            catch (Exception ex) { try { Log.Write("Direct3D wall: failed to save state: " + ex.Message); } catch { } }
        }

        public static void CloseAll()
        {
            Exiting = true;
            List<Form> l;
            lock (open) l = new List<Form>(open.Values);
            foreach (Form f in l) { try { f.Close(); } catch { } }
        }

        /// <summary>Buka kembali Wall Direct3D yang terbuka saat aplikasi terakhir ditutup (group + monitor yang sama).</summary>
        public static void RestoreOpen()
        {
            List<D3dOpenRec> recs;
            var src = AppSettings.Current.D3dOpen;
            lock (src) recs = new List<D3dOpenRec>(src);
            AppDomain.CurrentDomain.ProcessExit += delegate { Exiting = true; };
            Log.Write("Direct3D wall restore: " + recs.Count + " wall(s) recorded");
            foreach (D3dOpenRec r in recs)
            {
                try
                {
                    Screen sc = null;
                    foreach (Screen s in Screen.AllScreens) if (s.DeviceName == r.Screen) { sc = s; break; }
                    if (sc == null) { Log.Write("Direct3D wall: monitor " + r.Screen + " not present, '" + r.GroupName + "' not restored (still recorded)"); continue; }
                    GroupRec g = AsmDb.GetGroup(r.GroupId);
                    if (g == null) { Log.Write("Direct3D wall: group '" + r.GroupName + "' not found"); continue; }
                    string err = Open(g, sc);
                    if (err != null) Log.Write("Wall Direct3D (pulihkan '" + g.Name + "'): " + err.Replace("\n", " "));
                }
                catch (Exception ex) { Log.Write("Wall Direct3D (pulihkan): " + ex.Message); }
            }
        }

        public const string DownloadUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n9.0-latest-win64-gpl-shared-9.0.zip";

        static string FindDir()
        {
            string b = AppDomain.CurrentDomain.BaseDirectory;
            var c = new List<string>();
            string s = AppSettings.Current.D3dFfmpegDir;
            if (!string.IsNullOrEmpty(s)) { c.Add(s); c.Add(Path.Combine(s, "bin")); }
            c.Add(Path.Combine(b, "ffmpeg9"));
            c.Add(Path.Combine(b, "ffmpeg9", "bin"));
            c.Add(Path.Combine(b, "ffmpeg-shared"));
            c.Add(Path.Combine(b, "ffmpeg-shared", "bin"));
            c.Add(b);
            foreach (string d in c)
                if (File.Exists(Path.Combine(d, "avcodec-63.dll"))) return d;
            return null;
        }

        /// <summary>Buka Wall Direct3D untuk satu group di satu layar. Mengembalikan pesan galat atau null.</summary>
        public static string Open(GroupRec g, Screen screen)
        {
            Form ex0;
            lock (open) { if (open.TryGetValue(Key(g, screen), out ex0) && !ex0.IsDisposed) { try { ex0.Activate(); } catch { } return null; } }
            string dir = FindDir();
            if (dir == null)
                return "ffmpeg 9 (shared) DLLs not found.\n\nDownload: " + DownloadUrl +
                       "\nThen copy all .dll files from the bin folder inside the zip to a folder named 'ffmpeg9' next to IproNvrTool.exe," +
                       "\nor set the folder in Setup > Decode & stream > 'ffmpeg 9 DLL folder'.";
            string mod = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IproD3D.dll");
            if (!File.Exists(mod)) return "IproD3D.dll is missing from the application folder (the IproD3D project was not built).";

            Type entry;
            try { entry = Assembly.LoadFrom(mod).GetType("IproD3D.Entry", true); }
            catch (Exception ex) { return "Direct3D module failed to load: " + Inner(ex).Message; }
            ApplyLogging(entry);

            string probe;
            try { probe = (string)entry.GetMethod("Probe").Invoke(null, new object[] { dir }); }
            catch (Exception ex) { probe = Inner(ex).Message; }
            if (probe != null) return "ffmpeg DLLs failed to load from " + dir + "\n" + probe;
            entryType = entry;

            ScreenLayout lay = ScreenLayout.ById(g.Layout);
            var recNvr = new List<long>(); var recCh = new List<int>();
            var startMain = new List<bool>();
            var urls = new List<string>(); var mains = new List<string>(); var names = new List<string>(); var rects = new List<float>();
            for (int i = 0; i < lay.Count && i < g.Slots.Length; i++)
            {
                CamRef cr = g.Slots[i];
                if (cr == null) continue;
                NvrRecord nvr = Dir.Nvr(cr.NvrId);
                CameraRecord cam = Dir.Cam(cr.NvrId, cr.Channel);
                if (nvr == null) continue;
                string sub = MosaicWall.FirstRtsp(nvr, cam, true);
                if (sub == null) continue;
                string main = MosaicWall.FirstRtsp(nvr, cam, false);
                Rectangle r = lay.Cells[i];
                recNvr.Add(cr.NvrId); recCh.Add(cr.Channel);
                startMain.Add(!string.IsNullOrEmpty(main) && main != sub && WantMain((int)((float)r.Width / lay.Cols * screen.Bounds.Width), cam, false));
                urls.Add(sub); mains.Add(main); names.Add(Dir.Title(cr.NvrId, cr.Channel));
                rects.Add((float)r.X / lay.Cols); rects.Add((float)r.Y / lay.Rows);
                rects.Add((float)r.Width / lay.Cols); rects.Add((float)r.Height / lay.Rows);
            }
            if (urls.Count == 0) return "No camera in this group has an RTSP URL.";

            Action<string> log = delegate(string m) { try { Log.Write(m); } catch { } };
            Action<int, int, int, int> ptz = delegate(int i, int pan, int tilt, int zoom)
            {
                if (i < 0 || i >= recNvr.Count || !AsmApp.Can(Perm.Camera)) return;
                NvrRecord nv = Dir.Nvr(recNvr[i]); int ch = recCh[i];
                if (nv == null) return;
                if (zoom != 0 && PtzWorker.Pending > 0) return;
                PtzWorker.Post(delegate
                {
                    string note;
                    if (pan == 0 && tilt == 0 && LensZoom.Zoom(nv, ch, Math.Sign(zoom), out note)) return;   // lensa motor: langsung ke kamera
                    NvrSession ss = Pool.Control(nv);
                    ss.EnsureLogin();
                    ss.Cmd("directctrl.cgi", "CH=" + ch + "&PAN=" + pan + "&TILT=" + tilt + "&ZOOM=" + zoom + "&PC=AS60");
                });
            };
            Func<int, bool> isRec = delegate(int i) { return i >= 0 && i < recNvr.Count && Dir.IsRecording(recNvr[i], recCh[i]); };
            Form f;
            try
            {
                var s = AppSettings.Current;
                var smf = entry.GetField("StartMain");
                if (smf != null) smf.SetValue(null, startMain.ToArray());
                f = (Form)entry.GetMethod("Open").Invoke(null, new object[] {
                    "Wall Direct3D - " + g.Name, urls.ToArray(), mains.ToArray(), names.ToArray(), rects.ToArray(),
                    screen.Bounds, screen.DeviceName, dir, Math.Max(1, s.D3dMaxStreams), s.D3dFps <= 0 ? 15 : s.D3dFps, log, isRec, ptz });
            }
            catch (Exception ex)
            {
                Exception e = Inner(ex);
                Log.Write("Wall Direct3D: " + e);
                return "Direct3D wall failed to open: " + e.GetType().Name + ": " + e.Message;
            }
            f.Show();
            string key = Key(g, screen);
            lock (open) open[key] = f;
            Remember(g, screen, true);
            Log.Write("Direct3D wall opened: '" + g.Name + "' on " + screen.DeviceName + " (remembered for restart)");
            f.FormClosed += delegate(object so, FormClosedEventArgs ea)
            {
                lock (open) open.Remove(key);
                // hanya penutupan oleh pengguna (Esc / tombol tutup) yang menghapus catatan; penutupan karena proses berhenti, restart,
                // Windows shutdown atau Task Manager tetap dipulihkan saat aplikasi hidup lagi
                bool forget = !Exiting && ea.CloseReason == CloseReason.UserClosing;
                Log.Write("Direct3D wall closed: '" + g.Name + "' on " + screen.DeviceName + ", reason " + ea.CloseReason + (forget ? " (removed from restart list)" : " (kept in restart list)"));
                if (forget) Remember(g, screen, false);
            };
            return null;
        }

        static Exception Inner(Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }
    }
}
