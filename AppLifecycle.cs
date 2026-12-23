using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Pengaman operasi 24x7: satu instance, supervisor (restart otomatis bila crash/hang), keep-awake, batas memori, restart harian, auto-start Windows.</summary>
    public static class AppLifecycle
    {
        public const int ExitRestart = 3;
        public static bool IsChild;
        static Mutex _mutex;
        static volatile int _uiBeat = Environment.TickCount;
        static System.Windows.Forms.Timer _beatTimer;
        static Thread _watchThread;
        static DateTime _started = DateTime.Now;
        static DateTime _lastDailyCheck = DateTime.Now;

        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint f);
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 1, ES_DISPLAY_REQUIRED = 2;

        public static bool AcquireSingleInstance()
        {
            bool created;
            try { _mutex = new Mutex(true, "IproNvrTool_SingleInstance_" + Environment.UserName, out created); }
            catch { return true; }
            if (!created)
            {
                // dijalankan ulang oleh proses lama yang sedang keluar: tunggu mutex dilepas
                bool restarted = false;
                foreach (string a in Environment.GetCommandLineArgs())
                    if (string.Equals(a, "--restarted", StringComparison.OrdinalIgnoreCase)) restarted = true;
                if (restarted)
                {
                    try { created = _mutex.WaitOne(15000); }
                    catch (AbandonedMutexException) { created = true; }
                    catch { created = false; }
                }
            }
            return created;
        }

        public static void InstallCrashHandlers()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                try { Log.Write("Unhandled UI ERROR: " + e.Exception); } catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                try { Log.Write("Unhandled FATAL: " + e.ExceptionObject); } catch { }
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += delegate(object s, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
            {
                try { Log.Write("Task error: " + e.Exception.GetBaseException().Message); } catch { }
                e.SetObserved();
            };
        }

        public static void ApplyKeepAwake()
        {
            try
            {
                SetThreadExecutionState(AppSettings.Current.KeepAwake
                    ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED
                    : ES_CONTINUOUS);
            }
            catch { }
        }

        /// <summary>Dipanggil dari thread UI setelah form utama dibuat: detak jantung UI + pengawas di thread terpisah.</summary>
        public static void StartMonitors()
        {
            ApplyKeepAwake();
            _beatTimer = new System.Windows.Forms.Timer();
            _beatTimer.Interval = 2000;
            _beatTimer.Tick += delegate { _uiBeat = Environment.TickCount; };
            _beatTimer.Start();
            _watchThread = new Thread(WatchLoop);
            _watchThread.IsBackground = true;
            _watchThread.Name = "AppWatch";
            _watchThread.Start();
        }

        static void WatchLoop()
        {
            int memHigh = 0;
            long lastProg = -1; DateTime progAt = DateTime.Now; bool progMoved = false;
            while (true)
            {
                Thread.Sleep(10000);
                try
                {
                    AppSettings s = AppSettings.Current;
                    // UI macet > 2 menit -> matikan paksa agar supervisor menghidupkan ulang
                    if (unchecked(Environment.TickCount - _uiBeat) > 120000)
                    {
                        Log.Write("WATCHDOG: UI not responding for > 120 s, process killed for restart.");
                        Kill();
                    }
                    LogHealth();
                    // thread render GPU tersangkut (tidak bisa dipulihkan dari dalam) -> minidump lalu restart
                    string rwhere;
                    double rage = D3dWall.RenderStallSec(out rwhere);
                    if (rage > 0 && s.GpuStallSec > 0 && (DateTime.Now - _started).TotalMinutes > 5 && rage > Math.Min(s.GpuStallSec, 60))
                    {
                        Log.Write("WATCHDOG: GPU render thread stuck for " + (int)rage + " s at [" + rwhere + "] - minidump written, restart scheduled.");
                        WriteStallDump();
                        RequestRestart();
                    }
                    long prog = D3dWall.DecodeProgress();
                    if (prog >= 0)
                    {
                        if (prog != lastProg) { if (lastProg >= 0) progMoved = true; lastProg = prog; progAt = DateTime.Now; }
                        // ada gambar kamera GPU tetapi tidak satu pun frame baru didekode -> bangun ulang di tempat (jendela tetap terbuka).
                        // Kotak GPU tidak dihitung oleh LiveTile.ActiveStreams, jadi jumlahnya ditanyakan ke modul GPU.
                        else if (s.GpuStallSec > 0 && progMoved && D3dWall.ActiveVideo() > 0 && (DateTime.Now - progAt).TotalSeconds > s.GpuStallSec)
                        {
                            int secs = (int)(DateTime.Now - progAt).TotalSeconds;
                            Log.Write("WATCHDOG: GPU video produced no frames for " + secs + " s (" + D3dWall.ActiveVideo() + " pictures, total frames " + prog + "), rebuilding GPU video.");
                            if (!D3dWall.Rebuild("tidak ada frame " + secs + " dtk")) Log.Write("WATCHDOG: IproD3D.dll has no rebuild support (old DLL).");
                            progMoved = false;   // sekali per kejadian: baru bertindak lagi setelah frame sempat jalan
                            progAt = DateTime.Now;
                        }
                    }
                    // batas memori (3 kali berturut-turut agar lonjakan sesaat tidak memicu)
                    if (s.MemLimitMb > 0)
                    {
                        // yang diukur = memori fisik yang benar-benar terpakai (working set), bukan "private bytes": jendela live GPU (Direct3D)
                        // memesan ruang alamat/commit sangat besar (3 GB+ dengan beberapa live view) tanpa memakai RAM sebanyak itu.
                        long mb, priv;
                        using (Process me = Process.GetCurrentProcess()) { mb = me.WorkingSet64 / (1024 * 1024); priv = me.PrivateMemorySize64 / (1024 * 1024); }
                        if (mb > s.MemLimitMb) memHigh++; else memHigh = 0;
                        if (memHigh >= 3)
                        {
                            Log.Write("WATCHDOG: memori fisik (working set) " + mb + " MB melebihi batas " + s.MemLimitMb + " MB (privat " + priv + " MB), restart terjadwal.");
                            RequestRestart();
                        }
                    }
                    // restart harian
                    if (s.DailyRestart && !string.IsNullOrEmpty(s.DailyRestartTime))
                    {
                        DateTime now = DateTime.Now;
                        TimeSpan t;
                        if (TimeSpan.TryParse(s.DailyRestartTime, out t))
                        {
                            DateTime at = now.Date + t;
                            if (_lastDailyCheck < at && now >= at && (now - _started).TotalMinutes > 5)
                            {
                                Log.Write("Scheduled daily restart (" + s.DailyRestartTime + ").");
                                RequestRestart();
                            }
                        }
                        _lastDailyCheck = now;
                    }
                }
                catch { }
            }
        }

        [System.Runtime.InteropServices.DllImport("dbghelp.dll", SetLastError = true)]
        static extern bool MiniDumpWriteDump(IntPtr hProcess, uint pid, IntPtr hFile, uint type, IntPtr ex, IntPtr user, IntPtr cb);

        /// <summary>Tulis minidump (tumpukan semua thread) ke folder log sebelum restart karena macet, supaya bisa diperiksa di mana thread tersangkut.
        /// Catatan: dump bisa memuat teks di memori (mis. alamat stream); jangan dibagikan ke tempat umum.</summary>
        static void WriteStallDump()
        {
            if (!AppSettings.Current.WriteLogs) return;
            try
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IproNvrTool", "logs");
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, "stall-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".dmp");
                var th = new Thread(delegate()
                {
                    try
                    {
                        using (var fs = new System.IO.FileStream(path, System.IO.FileMode.Create))
                        using (Process me = Process.GetCurrentProcess())
                            MiniDumpWriteDump(me.Handle, (uint)me.Id, fs.SafeFileHandle.DangerousGetHandle(), 0x1000 /* Normal | WithThreadInfo */, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                        Log.Write("Stall minidump: " + path);
                    }
                    catch { }
                });
                th.IsBackground = true;
                th.Start();
                th.Join(20000);
            }
            catch { }
        }

        static void Kill()
        {
            try { using (Process me = Process.GetCurrentProcess()) me.Kill(); } catch { Environment.Exit(9); }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr hProcess, uint flags);
        static DateTime _healthAt = DateTime.MinValue;

        /// <summary>Tiap ~2 menit tulis ke log: memori privat/terkelola, jumlah GC, objek GDI/USER, handle, thread, proses ffmpeg dan CPU-nya.
        /// Dipakai untuk melihat tren (mis. fps turun lama-lama / restart sendiri): apa yang naik terus.</summary>
        static void LogHealth()
        {
            if ((DateTime.Now - _healthAt).TotalSeconds < 120) return;
            _healthAt = DateTime.Now;
            try
            {
                using (Process me = Process.GetCurrentProcess())
                {
                    int nf = 0; double fcpu = 0; long fmem = 0;
                    foreach (Process f in Process.GetProcessesByName("ffmpeg"))
                    {
                        try { nf++; fcpu += f.TotalProcessorTime.TotalSeconds; fmem += f.WorkingSet64; } catch { }
                        f.Dispose();
                    }
                    Log.Write("HEALTH: stream " + LiveTile.ActiveStreams + ", fisik " + (me.WorkingSet64 >> 20) + " MB, privat " + (me.PrivateMemorySize64 >> 20) + " MB, terkelola " + (GC.GetTotalMemory(false) >> 20)
                        + " MB, GC " + GC.CollectionCount(0) + "/" + GC.CollectionCount(1) + "/" + GC.CollectionCount(2)
                        + ", GDI " + GetGuiResources(me.Handle, 0) + ", USER " + GetGuiResources(me.Handle, 1)
                        + ", handle " + me.HandleCount + ", thread " + me.Threads.Count + GpuMemoryText(me.Id)
                        + ", ffmpeg " + nf + " proses (" + (fmem >> 20) + " MB, CPU " + fcpu.ToString("0") + " s)");
                }
            }
            catch { }
        }

        /// <summary>Memori video (VRAM) yang dipakai proses ini, dari penghitung kinerja Windows 10+; "" bila tidak tersedia.</summary>
        static string GpuMemoryText(int pid)
        {
            try
            {
                const string cat = "GPU Process Memory";
                long dedicated = 0, shared = 0; bool found = false;
                foreach (string inst in new PerformanceCounterCategory(cat).GetInstanceNames())
                {
                    if (!inst.StartsWith("pid_" + pid + "_", StringComparison.OrdinalIgnoreCase)) continue;
                    using (var d = new PerformanceCounter(cat, "Dedicated Usage", inst, true))
                    using (var h = new PerformanceCounter(cat, "Shared Usage", inst, true)) { dedicated += d.RawValue; shared += h.RawValue; }
                    found = true;
                }
                return found ? ", vram " + (dedicated >> 20) + " MB (shared " + (shared >> 20) + " MB)" : "";
            }
            catch { return ""; }
        }

        /// <summary>Restart aplikasi: logout sesi NVR, lalu keluar dengan kode 3 (supervisor menghidupkan lagi) atau jalankan proses baru.</summary>
        public static void RequestRestart()
        {
            D3dWall.Exiting = true;   // wall yang terbuka tetap dipulihkan setelah restart
            try { Pool.LogoutAll(); Sessions.LogoutAll(); } catch { }
            try { AppSettings.Current.Save(); } catch { }
            if (IsChild) { Environment.Exit(ExitRestart); return; }
            try
            {
                // mutex dimiliki thread UI sehingga tidak bisa dilepas dari sini; proses baru menunggu sampai proses ini keluar
                Process.Start(Application.ExecutablePath, "--restarted");
            }
            catch { }
            Environment.Exit(0);
        }

        /// <summary>Induk: jalankan aplikasi sebagai proses anak; hidupkan lagi bila crash/hang/restart terjadwal, berhenti bila keluar normal (kode 0).</summary>
        public static int Supervise(string[] args)
        {
            int quick = 0;
            while (true)
            {
                DateTime t0 = DateTime.Now;
                int code;
                try
                {
                    var psi = new ProcessStartInfo(Application.ExecutablePath, "--child " + string.Join(" ", Array.ConvertAll(args, QuoteArg)));
                    psi.UseShellExecute = false;
                    using (Process p = Process.Start(psi))
                    {
                        p.WaitForExit();
                        code = p.ExitCode;
                    }
                }
                catch (Exception ex)
                {
                    try { Log.Write("Supervisor failed to start the application: " + ex.Message); } catch { }
                    return 1;
                }
                if (code == 0) return 0;
                try { Log.Write("Supervisor: application exited with code " + code + ", restarting."); } catch { }
                // crash berulang cepat -> tunggu lebih lama agar tidak memenuhi CPU/log
                quick = (DateTime.Now - t0).TotalSeconds < 30 ? quick + 1 : 0;
                Thread.Sleep(Math.Min(60, 3 + quick * 5) * 1000);
            }
        }

        static string QuoteArg(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0) return a;
            return "\"" + a.Replace("\"", "\\\"") + "\"";
        }

        static DateTime _cpuAt = DateTime.MinValue;
        static TimeSpan _cpuPrev;
        static string _loadText = "";

        /// <summary>Ringkasan beban: stream aktif, CPU total (aplikasi + ffmpeg), memori total. Dihitung paling sering tiap 3 dtk.</summary>
        public static string LoadText()
        {
            DateTime now = DateTime.Now;
            if ((now - _cpuAt).TotalSeconds < 3) return _loadText;
            try
            {
                TimeSpan cpu = TimeSpan.Zero; long mem = 0;
                using (Process me = Process.GetCurrentProcess())
                { cpu += me.TotalProcessorTime; mem += me.WorkingSet64; }
                foreach (Process f in Process.GetProcessesByName("ffmpeg"))
                {
                    try { cpu += f.TotalProcessorTime; mem += f.WorkingSet64; } catch { }
                    f.Dispose();
                }
                double pct = 0;
                if (_cpuAt != DateTime.MinValue)
                    pct = (cpu - _cpuPrev).TotalMilliseconds / ((now - _cpuAt).TotalMilliseconds * Environment.ProcessorCount) * 100.0;
                _cpuPrev = cpu; _cpuAt = now;
                _loadText = "Stream " + LiveTile.ActiveStreams + "  CPU " + Math.Max(0, Math.Min(100, pct)).ToString("0") + "%  RAM " + (mem / (1024 * 1024)) + " MB";
            }
            catch { }
            return _loadText;
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static void SetAutoStart(bool on)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (on) k.SetValue("IproNvrTool", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("IproNvrTool", false);
                }
            }
            catch (Exception ex) { Log.Write("Auto-start: " + ex.Message); }
        }
    }
}
