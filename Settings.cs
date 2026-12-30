using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Serialization;

namespace IproNvrTool
{
    /// <summary>Pengaturan aplikasi, disimpan di %AppData%\IproNvrTool\settings.xml.
    /// Password dienkripsi dengan DPAPI (hanya bisa dibuka oleh user Windows yang sama).</summary>
    /// <summary>Satu jendela Wall Direct3D yang terbuka: group + monitor (DeviceName Windows).</summary>
    public class D3dOpenRec
    {
        public long GroupId;
        public string GroupName = "";
        public string Screen = "";
    }

    /// <summary>Posisi satu jendela aplikasi (jendela utama, Live window, Map, Sequence Explorer), dipulihkan saat aplikasi hidup lagi.</summary>
    public class WinRec
    {
        public string Key = "";        // "main", "live1".."live4", "map", "search"
        public bool Detached;          // jendela lepas (true) atau tab di jendela utama
        public int X, Y, W, H;         // posisi/ukuran saat tidak maximize
        public bool Max;
        public bool Full;              // layar penuh (F11), hanya jendela utama
        public string Screen = "";     // DeviceName monitor Windows
    }

    public class AppSettings
    {
        public string Host = "192.168.1.100";
        public int Port = 80;
        public bool UseHttps = false;
        public bool IgnoreCertErrors = true;
        public string Username = "admin";
        public string PasswordProtected = "";
        public int MaxChannels = 16;          // jumlah digit MASK saat playback (jumlah kamera yang didukung NVR)
        public string LastCameras = "1,2,3,4";
        public string RecordFolder = "";
        public string DownloadFolder = "";
        public int PlaybackFetchMs = 1000;    // jeda ambil data playback tampilan ASM (spec NVR menyarankan >= 3000; naikkan bila NVR menolak)
        public int PlaybackIntervalMs = 3000; // spec: kirim perintah minimal tiap 3 detik
        public string FfmpegPath = "";        // untuk dekode live H.264/H.265 (kosong = cari di folder aplikasi / PATH)
        public int LiveFormat = 2;            // 2 H.264, 3 H.265 (nilai lain, mis. dari versi lama, dianggap H.264)
        public bool UseVlcDecoder = false;             // live RTSP lewat LibVLC (dekode GPU dalam proses); false = ffmpeg
        public string D3dFfmpegDir = "";        // folder DLL ffmpeg 9 shared (avcodec-63.dll dst) untuk Wall Direct3D; kosong = cari otomatis
        public int D3dMaxStreams = 4;           // batas jumlah stream Wall Direct3D (naikkan bertahap)
        public int D3dFps = 15;
        public System.Collections.Generic.List<string> FisheyeNoAuto = new System.Collections.Generic.List<string>();   // kamera yang fisheye-nya sengaja dimatikan pengguna (nvr:kanal): tidak dideteksi otomatis
        public bool AutoFisheye = true;         // deteksi otomatis lensa fisheye (gambar bulat) pada kamera tanpa pengaturan fisheye
        public bool AdaptiveStream = true;      // adaptive stream (seperti XProtect): stream utama bila kotak cukup besar, selain itu substream
        public bool D3dLive = true;             // Operation/Live window memakai dekode GPU + Direct3D bila modul dan DLL ffmpeg 9 tersedia
        public System.Collections.Generic.List<D3dOpenRec> D3dOpen = new System.Collections.Generic.List<D3dOpenRec>();   // Wall Direct3D yang terbuka (dipulihkan saat aplikasi dihidupkan)                 // fps gambar Wall Direct3D
        public System.Collections.Generic.List<D3dOpenRec> MosaicOpen = new System.Collections.Generic.List<D3dOpenRec>(); // Mosaic GPU yang terbuka
        public System.Collections.Generic.List<WinRec> OpenWindows = new System.Collections.Generic.List<WinRec>();       // susunan jendela terakhir
        public string MosaicGpu = "auto";       // GPU untuk Mosaic GPU: auto (NVIDIA lalu Intel), nvidia, intel
        public string RelayAddress = "";        // opsional: alamat relay MediaMTX bila di mesin lain, mis. 192.168.1.20 atau 192.168.1.20:8554 (kosong = ikut server)
        public bool UseRelay = false;           // live lewat relay RTSP di server (MediaMTX); cadangan: kamera langsung
        public bool UseBmpFrames = false;           // frame RTSP live dikirim ffmpeg sebagai BMP (tanpa kompresi JPEG): CPU lebih ringan
        public string HwAccel = "auto";       // akselerasi dekode GPU ffmpeg: auto, d3d11va, dxva2, cuda, qsv, none
        public int DecodeWidth = 640;         // lebar hasil dekode (px); 0 = ukuran asli

        // ---- tampilan ala ASM300 (Setup > System, Default screen, Event) ----
        // ---- operasi 24x7 ----
        public bool Supervise = true;           // proses induk menghidupkan ulang aplikasi bila crash/hang
        public bool KeepAwake = true;           // cegah PC tidur / layar mati
        public int MemLimitMb = 3000;           // restart terjadwal bila memori melewati batas (0 = mati)
        public int GpuStallSec = 120;           // pemulihan bila video GPU tidak menghasilkan frame sama sekali selama N detik: gambar dibangun ulang; thread render macet: restart (0 = mati)
        public bool DailyRestart = false;       // restart harian untuk membersihkan memori
        public string DailyRestartTime = "04:00";
        public bool AutoStart = false;          // jalankan saat login Windows
        public int AsmMagnification = 100;      // 75/100/125/150/175/200 (%)
        public string DateFormat = "yyyy/MM/dd";
        public bool Time24h = true;
        public string OpLayout = "16";          // pola layar Operation window
        public string LiveLayout = "4";         // pola layar Live window bila tidak memakai group
        public bool Max25Done;                  // migrasi sekali: batas area dinaikkan ke 25 (grid 5x5)
        public int OpMaxAreas = 25;             // jumlah area maksimum Operation window
        public int LiveMaxAreas = 25;           // jumlah area maksimum Live window
        public bool ResumePlayback = true;      // lanjut playback saat ganti kamera
        public string AppTitle = "IPRONVR Series";                     // judul besar di pojok kiri atas (bebas diisi)
        public string AppSubtitle = "Video Surveillance Software";     // baris kecil di atas judul
        public int WallFps = 0;                 // batas fps area kecil (multi-area); 0 = otomatis menurut jumlah stream aktif
        public int AutoLogoutMin = 0;           // 0 = mati
        public int QdPreSec = 5;                // quick download: mundur sekian detik
        public int QdMinutes = 10;              // quick download: lama (menit)
        public bool QdMp4 = false;              // false = n3r priority, true = mp4 priority
        public string QdFolder = "";
        public bool SetupTips = true;           // keterangan item setup (tooltip)
        public bool SeparateTab = true;         // tab boleh dipisah jadi jendela
        public bool DownloadTimeUtc = true;     // STARTTIME/ENDTIME download dianggap UTC (false = waktu lokal PC)
        public bool HikPlaybackUtc = false;     // waktu playback RTSP Hikvision dikirim sebagai UTC (false = jam lokal perangkat)
        public bool DahuaPlaybackRtsp = false;  // playback Dahua lewat RTSP (false = lewat HTTP loadfile.cgi)
        public bool PanelHandle = true;         // tombol buka/tutup function panel
        public bool ShowIconNames = true;       // nama ikon kamera di map
        public bool ConfirmBeforeLive = false;  // konfirmasi sebelum membuka Live/Map window
        public bool AutoDecodeWidth = true;     // lebar dekode otomatis menurut jumlah area
        public string LayoutShortcuts = "1,4,9,16,25"; // 5 ikon pola layar di toolbar
        public bool LiveAllRtsp = true;         // live semua lewat RTSP kamera (cadangan: stream NVR)
        public bool UseSubstreamMulti = true;   // multi-screen memakai substream (urutan StreamPlan)
        public int LiveWindowsOnStart = 0;      // jumlah Live window yang dibuka saat start (0-4)
        public bool MapOnStart = false;
        public string OpStartGroup = "";        // group/sequence yang dijalankan di Operation window saat start
        public string OpStartSequence = "";
        // ---- client-server: konfigurasi dikelola di IPRO NVR Server ----
        public bool ServerMode = false;         // true = NVR/kamera/group/sequence/user diambil dari server
        public string ServerUrl = "";           // mis. http://192.168.1.5:8470
        public string ServerUser = "";          // akun untuk sinkron otomatis (cukup operator, hanya baca)
        public string ServerPassEnc = "";       // password akun sinkron (DPAPI)
        public int ServerSyncMin = 5;           // sinkron otomatis ke server tiap N menit (0 = mati)
        public long ServerVersion = 0;          // nomor versi konfigurasi terakhir yang sudah disalin

        public string LiveStartItems = "";      // "1=g:Nama;2=s:Nama" per Live window
        public bool RequireLogin = false;       // tampilkan login saat aplikasi mulai
        public bool EventPopup = true;
        public bool EventBuzzer = true;
        public int EventPollSec = 30;           // 0 = mati
        public bool ErrLogPoll = true;
        public bool WriteLogs = true;           // false = tidak menulis file log / dump apa pun (hemat storage)
        public int LogKeepDays = 14;            // file di folder log yang lebih lama dari ini dihapus
        public bool ShowCamNames = true;        // (lama) judul kamera di area gambar
        public int CamInfoMode = 0;             // judul area: 0 = lengkap (NVR, kamera, fps), 1 = nama kamera saja, 2 = sembunyikan
        public bool CamInfoSet = false;         // CamInfoMode sudah diatur (bila belum, ikuti ShowCamNames lama)
        public int InfoMode { get { return CamInfoSet ? CamInfoMode : (ShowCamNames ? 0 : 2); } }

        [XmlIgnore]
        public string Password
        {
            get
            {
                if (string.IsNullOrEmpty(PasswordProtected)) return "";
                try
                {
                    byte[] raw = ProtectedData.Unprotect(Convert.FromBase64String(PasswordProtected), null, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(raw);
                }
                catch { return ""; }
            }
            set
            {
                if (string.IsNullOrEmpty(value)) { PasswordProtected = ""; return; }
                byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
                PasswordProtected = Convert.ToBase64String(enc);
            }
        }

        static string FilePath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IproNvrTool");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.xml");
            }
        }

        public static AppSettings Current = Load();

        static AppSettings Load()
        {
            // berkas utama, lalu cadangan (.bak) bila berkas utama rusak (mis. listrik mati saat menyimpan)
            foreach (string p in new string[] { FilePath, FilePath + ".bak" })
            {
                try
                {
                    if (File.Exists(p))
                    {
                        var ser = new XmlSerializer(typeof(AppSettings));
                        using (var fs = File.OpenRead(p))
                        {
                            var r = (AppSettings)ser.Deserialize(fs);
                            if (!r.Max25Done) { r.Max25Done = true; if (r.OpMaxAreas < 25) r.OpMaxAreas = 25; if (r.LiveMaxAreas < 25) r.LiveMaxAreas = 25; }
                            return r;
                        }
                    }
                }
                catch { }
            }
            return new AppSettings();
        }

        static readonly object SaveLock = new object();

        public void Save()
        {
            lock (SaveLock)
            {
                string path = FilePath;
                string tmp = path + ".tmp";
                var ser = new XmlSerializer(typeof(AppSettings));
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    ser.Serialize(fs, this);
                    fs.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
                else File.Move(tmp, path);
            }
        }

        public string ResolveRecordFolder()
        {
            if (!string.IsNullOrEmpty(RecordFolder)) return RecordFolder;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "IproNvrTool", "Rekaman");
        }

        public string ResolveDownloadFolder()
        {
            if (!string.IsNullOrEmpty(DownloadFolder)) return DownloadFolder;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "IproNvrTool", "Download");
        }
    }
}
