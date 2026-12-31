using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Simpan gambar diam dan cetak (menu klik kanan area gambar ASM300: Still picture / Print).</summary>
    public static class Stills
    {
        public static string Save(Image img, string title)
        {
            if (img == null) return null;
            string folder = AppSettings.Current.ResolveRecordFolder();
            try { Directory.CreateDirectory(folder); } catch { }
            string safe = title;
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            string path = Path.Combine(folder, safe + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".jpg");
            using (var bmp = new Bitmap(img)) bmp.Save(path, ImageFormat.Jpeg);
            Log.Write("Still picture: " + path);
            return path;
        }

        public static void Print(Image img, string title)
        {
            if (img == null) return;
            Image copy = new Bitmap(img);
            var doc = new PrintDocument();
            doc.DocumentName = title;
            doc.PrintPage += delegate(object s, PrintPageEventArgs e)
            {
                Rectangle m = e.MarginBounds;
                float k = Math.Min((float)m.Width / copy.Width, (m.Height - 40f) / copy.Height);
                float w = copy.Width * k, h = copy.Height * k;
                using (var f = new Font("Segoe UI", 11f))
                {
                    e.Graphics.DrawString(title + "   " + Asm.FormatTime(DateTime.Now), f, Brushes.Black, m.Left, m.Top);
                }
                e.Graphics.DrawImage(copy, m.Left, m.Top + 30, w, h);
            };
            using (var dlg = new PrintDialog())
            {
                dlg.Document = doc;
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    try { doc.Print(); }
                    catch (Exception ex) { MessageBox.Show(ex.Message, "Print"); }
                }
            }
            copy.Dispose();
        }
    }

    /// <summary>Mencatat STOP yang masih berjalan per kamera, agar START berikutnya untuk kamera yang sama tidak mendahului STOP
    /// (maximize / kembali ke multiview berulang cepat) dan tidak melanggar jeda perintah NVR.</summary>
    static class StopGate
    {
        static readonly object lk = new object();
        static readonly Dictionary<string, KeyValuePair<Task, int>> map = new Dictionary<string, KeyValuePair<Task, int>>();

        public static void Set(long nvr, int ch, Task t)
        {
            lock (lk)
            {
                map[nvr + ":" + ch] = new KeyValuePair<Task, int>(t, Environment.TickCount);
                if (map.Count > 256)
                {
                    var del = new List<string>();
                    foreach (var kv in map) if (kv.Value.Key.IsCompleted && unchecked(Environment.TickCount - kv.Value.Value) > 10000) del.Add(kv.Key);
                    foreach (string k in del) map.Remove(k);
                }
            }
        }

        /// <summary>task = null bila tidak ada STOP yang perlu ditunggu (sudah lewat > 3,2 dtk).</summary>
        public static void Get(long nvr, int ch, out Task task, out int tick)
        {
            task = null; tick = 0;
            lock (lk)
            {
                KeyValuePair<Task, int> e;
                if (!map.TryGetValue(nvr + ":" + ch, out e)) return;
                if (e.Key.IsCompleted && unchecked(Environment.TickCount - e.Value) >= 3200) { map.Remove(nvr + ":" + ch); return; }
                task = e.Key; tick = e.Value;
            }
        }
    }

    /// <summary>PictureBox playback dengan zoom digital: saat di-zoom hanya bagian gambar di sekitar titik (cx, cy) yang digambar memenuhi
    /// kotak. Image tidak diubah, jadi snapshot tetap utuh. Batas 1x-8x, sama dengan zoom live.</summary>
    public class ZoomPicture : PictureBox
    {
        float zoom = 1f, cx = 0.5f, cy = 0.5f;
        public float Zoom { get { return zoom; } }
        public bool Zoomed { get { return zoom > 1.01f; } }

        /// <summary>Kalikan zoom; titik (u, v) pada kotak (0..1) tetap di tempatnya.</summary>
        public void ZoomAt(float f, float u, float v)
        {
            float z1 = Math.Max(1f, Math.Min(8f, zoom * f));
            if (z1 < 1.02f) z1 = 1f;
            float sx = cx + (u - 0.5f) / zoom, sy = cy + (v - 0.5f) / zoom;
            zoom = z1;
            cx = sx - (u - 0.5f) / z1; cy = sy - (v - 0.5f) / z1;
            Clamp();
        }

        /// <summary>Geser tampilan sejauh (dx, dy) piksel layar.</summary>
        public void Pan(int dx, int dy)
        {
            if (!Zoomed) return;
            cx -= dx / (zoom * Math.Max(1, Width)); cy -= dy / (zoom * Math.Max(1, Height));
            Clamp();
        }

        public void ResetZoom() { zoom = 1f; cx = cy = 0.5f; Invalidate(); }

        void Clamp()
        {
            float half = 0.5f / zoom;
            cx = Math.Max(half, Math.Min(1f - half, cx));
            cy = Math.Max(half, Math.Min(1f - half, cy));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Image img = Image;
            if (!Zoomed || img == null) { base.OnPaint(e); return; }
            float w = img.Width / zoom, h = img.Height / zoom;
            e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            e.Graphics.DrawImage(img, ClientRectangle, new RectangleF(cx * img.Width - w / 2, cy * img.Height - h / 2, w, h), GraphicsUnit.Pixel);
        }
    }

    /// <summary>Satu area gambar: live (LiveTile) atau playback (PictureBox).</summary>
    public class ViewCell : Panel
    {
        public int Index;
        public long NvrId;
        public int Channel;
        public bool Playback;
        public LiveTile Tile;
        public PictureBox Pic;
        public byte[] LastJpeg;
        public bool Selected;
        public string StatusText = "";

        // fisheye
        public FisheyeRec Fish;
        public FishMode FMode = FishMode.Off;
        double fYaw, fPitch, fHfov = 80;
        volatile int outW = 960, outH = 540;
        Point ptzLast;
        public event Action<ViewCell> FishReload;
        public bool SoftFish { get { FisheyeRec r = Fish; return r != null && r.Enabled && !r.CamStream && FMode != FishMode.Off; } }
        /// <summary>Ada pemrosesan gambar: dewarp di aplikasi, atau susun ulang stream 2x2 dari kamera (mode panorama ganda).</summary>
        public bool FishFilter { get { FisheyeRec r = Fish; return r != null && r.Enabled && FMode != FishMode.Off && (!r.CamStream || FMode == FishMode.Dual); } }
        /// <summary>Geser (drag) memutar tampilan dan roda mouse zoom pada semua mode dewarp di aplikasi (Panorama, Quad, Panorama ganda, PTZ virtual).</summary>
        public bool PtzActive { get { return SoftFish; } }
        public byte[] RawJpeg { get { return Tile != null && Tile.LastJpeg != null ? Tile.LastJpeg : LastJpeg; } }

        NvrSession sess;
        readonly Label lblName = new Label();
        readonly Label lblRec = new Label();   // tanda rekam: ● R
        readonly Label lblEmpty = new Label();
        readonly Label lblInd = new Label();   // indikator di judul: PLAYBACK, zoom digital, PTZ
        readonly CellToolbar bar = new CellToolbar();   // toolbar hover
        bool wasOver, overlayOn;
        PtzPanel ptzp;                                  // kontrol PTZ di atas gambar (dibuat saat pertama dibuka)
        readonly System.Windows.Forms.Timer hoverTimer = new System.Windows.Forms.Timer();
        bool placed;

        public event Action<ViewCell> CellSelected;
        public bool Independent;                                   // playback independen (diatur OperationView)
        public event Action<ViewCell> IndependentToggled;
        public event Action<ViewCell> CellDoubleClicked;
        public event Action<ViewCell, ViewCell> CellDropped;          // sumber, tujuan (sumber null = dari tree)
        public event Action<ViewCell, string> ExternalDrop;           // tujuan, "asmcam:nvr:ch"
        public event Action<ViewCell, PointF> ImageClicked;

        public bool HasCamera { get { return NvrId != 0 && Channel > 0; } }
        public CamRef Ref { get { return HasCamera ? new CamRef(NvrId, Channel) : null; } }

        public ViewCell()
        {
            InfoModeChanged += OnInfoMode;
            BackColor = Asm.CellFrame;
            Padding = new Padding(1);
            AllowDrop = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); // Selectable: agar roda mouse (zoom PTZ virtual) sampai ke sel

            lblEmpty.Dock = DockStyle.Fill;
            lblEmpty.ForeColor = Asm.Muted;
            lblEmpty.BackColor = Color.Black;
            lblEmpty.TextAlign = ContentAlignment.MiddleCenter;
            lblEmpty.Tag = "nostyle";
            Controls.Add(lblEmpty);

            lblName.Dock = DockStyle.Top;
            lblName.Height = Asm.S(18);
            lblName.ForeColor = Color.White;
            lblName.BackColor = Asm.Bar;
            lblName.Font = Asm.F(8.5f, false);
            lblName.TextAlign = ContentAlignment.MiddleLeft;
            lblName.AutoEllipsis = true;
            lblName.Tag = "nostyle";
            lblName.Visible = false;
            lblRec.Dock = DockStyle.Right;
            lblRec.Width = Asm.S(22);
            lblRec.AutoSize = false;
            lblRec.UseMnemonic = false;
            lblRec.Text = "\u25CF";
            lblRec.Font = Asm.F(11f, false);
            lblRec.ForeColor = Color.FromArgb(235, 30, 30);   // ikon rekam: bulat merah, tanpa latar
            lblRec.BackColor = Asm.Bar;
            lblRec.TextAlign = ContentAlignment.MiddleCenter;
            lblRec.Tag = "nostyle";
            lblRec.Visible = false;
            lblName.Controls.Add(lblRec);
            lblInd.Dock = DockStyle.Right;
            lblInd.AutoSize = false;
            lblInd.UseMnemonic = false;
            lblInd.Font = Asm.F(8f, true);
            lblInd.ForeColor = Color.FromArgb(240, 170, 60);
            lblInd.BackColor = Asm.Bar;
            lblInd.TextAlign = ContentAlignment.MiddleCenter;
            lblInd.Tag = "nostyle";
            lblInd.Visible = false;
            lblName.Controls.Add(lblInd);
            lblInd.BringToFront();   // di kiri tanda rekam
            Controls.Add(lblName);
            bar.ButtonClicked += OnBarButton;
            Controls.Add(bar);
            hoverTimer.Interval = 250;
            hoverTimer.Tick += delegate { PollHover(); };
            ImageClicked += delegate(ViewCell c, PointF p) { if (ptzp != null) ptzp.Center(p); };

            HookMouse(this);
            HookMouse(lblEmpty);
            HookMouse(lblName);
            HookMouse(lblInd);
            SizeChanged += delegate { UpdateOut(); };
            UpdateOut();
        }

        void UpdateOut()
        {
            int w = Math.Max(64, ClientSize.Width - Padding.Horizontal);
            int h = Math.Max(64, ClientSize.Height - Padding.Vertical - (lblName.Visible ? lblName.Height : 0));
            if (w > 1280) { h = h * 1280 / w; w = 1280; }
            outW = w & ~7;
            outH = h & ~7;
        }

        void LoadFish()
        {
            Fish = Fisheye.Get(NvrId, Channel);
            FMode = Fish != null && Fish.Enabled ? Fish.FMode : FishMode.Off;
            if (Fish == null || !Fish.Enabled) ScheduleFishProbe();
            ResetView();
        }

        void ResetView()
        {
            fYaw = 0;
            fPitch = Fisheye.DefaultPitch(Fish == null ? 0 : Fish.Mount);
            fHfov = 80;
        }

        // ---- gambar fisheye bulat (mentah): dapat diputar bebas 360 derajat dengan mouse (kotak GPU) ----
        static readonly Dictionary<string, bool> roundCams = new Dictionary<string, bool>();   // hasil deteksi per kamera (sesi ini)
        static readonly Dictionary<string, float> roundAngle = new Dictionary<string, float>();
        System.Windows.Forms.Timer fishProbeTimer;
        bool rawRound; float rawAngle; double rawLast;

        /// <summary>Gambar mentah berbentuk bulat (lensa fisheye) dan dekode GPU: tarik dengan mouse untuk memutar gambar bebas 360 derajat.</summary>
        public bool RawRotatable { get { return rawRound && d3d != null && d3dPic == null && !(Fish != null && Fish.Enabled && FMode != FishMode.Off); } }

        void ApplyRaw()
        {
            string key = NvrId + ":" + Channel;
            rawRound = true;
            float a; lock (roundCams) { if (!roundAngle.TryGetValue(key, out a)) a = 0; }
            rawAngle = a;
            if (d3d != null) D3dWall.SetRotation(d3d, a);
        }

        public void ResetRawRotation()
        {
            rawAngle = 0;
            lock (roundCams) roundAngle[NvrId + ":" + Channel] = 0;
            if (d3d != null) D3dWall.SetRotation(d3d, 0);
        }

        /// <summary>Kamera tanpa dewarp aktif: setelah gambar pertama, periksa apakah gambarnya bulat (lensa fisheye) - sekali per kamera per sesi.</summary>
        void ScheduleFishProbe()
        {
            if (Playback || !HasCamera || !AppSettings.Current.AutoFisheye) return;
            string key = NvrId + ":" + Channel;
            bool known, isRound = false;
            lock (roundCams) { known = roundCams.TryGetValue(key, out isRound); }
            if (known) { if (isRound) ApplyRaw(); return; }
            if (fishProbeTimer != null) { fishProbeTimer.Stop(); fishProbeTimer.Dispose(); }
            int tries = 0;
            long nv = NvrId; int ch = Channel;
            fishProbeTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            fishProbeTimer.Tick += delegate
            {
                if (IsDisposed || NvrId != nv || Channel != ch || (Fish != null && Fish.Enabled) || Playback) { fishProbeTimer.Stop(); return; }
                if (++tries > 6) { fishProbeTimer.Stop(); return; }
                Image img = null;
                try { img = CurrentImage; } catch { }
                Bitmap bmp = img as Bitmap;
                if (bmp == null) { if (img != null && d3d != null) img.Dispose(); return; }
                fishProbeTimer.Stop();
                FisheyeRec r = null;
                try { r = Fisheye.Detect(bmp); } catch (Exception ex) { Log.Write("Deteksi fisheye: " + ex.Message); }
                if (d3d != null && d3dPic == null) bmp.Dispose();
                lock (roundCams) roundCams[key] = r != null;
                if (r == null) return;
                Log.Write("Fisheye (round) image detected: " + Dir.Title(nv, ch) + " - drag with the mouse to rotate");
                ApplyRaw();
            };
            fishProbeTimer.Start();
        }

        public void RequestFishReload()
        {
            if (FishReload != null) FishReload(this);
        }

        /// <summary>Ubah tampilan fisheye (Off/Panorama/Quad/PTZ virtual) dan simpan sebagai bawaan kamera ini.</summary>
        public void SetFishMode(FishMode m)
        {
            if (!HasCamera) return;
            FisheyeRec r = Fisheye.Get(NvrId, Channel);
            if (r == null)
            {
                if (m == FishMode.Off) return;
                r = new FisheyeRec();
                r.NvrId = NvrId;
                r.Channel = Channel;
            }
            r.Enabled = m != FishMode.Off;
            if (m != FishMode.Off) { r.Mode = (int)m; if (m != FishMode.Dual) r.CamStream = false; }   // panorama ganda boleh dipakai pada stream 2x2 dari kamera
            try { Fisheye.Save(r); } catch (Exception ex) { Log.Write("Fisheye save: " + ex.Message); }
            RequestFishReload();
        }

        /// <summary>Dipanggil dari thread dekode: kembalikan gambar hasil dewarp atau null bila tidak aktif.</summary>
        public Image FilterFrame(Image img)
        {
            FisheyeRec r = Fish;
            FishMode m = FMode;
            if (r == null || !r.Enabled || m == FishMode.Off || (r.CamStream && m != FishMode.Dual)) return null;
            Bitmap b = img as Bitmap;
            if (b == null) return null;
            return Fisheye.Render(b, r, m, fYaw, fPitch, fHfov, outW, outH);
        }

        /// <summary>Gambar ulang frame terakhir (mis. setelah geser/zoom PTZ virtual).</summary>
        void Rerender()
        {
            byte[] raw = RawJpeg;
            PictureBox pb = Playback ? Pic : (d3dPic != null ? d3dPic : (Tile == null ? null : Tile.Picture));
            if (raw == null || pb == null) return;
            Bitmap b;
            try { using (var ms = new MemoryStream(raw)) b = new Bitmap(ms); }
            catch { return; }
            Image res = null;
            try { res = FilterFrame(b); } catch { }
            Image show = res ?? b;
            if (res != null) b.Dispose();
            Image old = pb.Image;
            pb.Image = show;
            if (old != null) old.Dispose();
        }

        void OnWheel(object s, MouseEventArgs e)
        {
            if (!PtzActive)
            {
                // playback: roda = zoom digital di sekitar kursor (kotak live GPU menangani zoom di kontrolnya sendiri)
                var z = Pic as ZoomPicture;
                if (!Playback || z == null || z.Image == null || e.Delta == 0) return;
                var h = e as HandledMouseEventArgs;
                if (h != null) h.Handled = true;        // jangan diteruskan ke induk (zoom jadi dua langkah)
                Point p = z.PointToClient(Control.MousePosition);
                z.ZoomAt(e.Delta > 0 ? 1.25f : 0.8f, Math.Max(0f, Math.Min(1f, p.X / (float)Math.Max(1, z.Width))), Math.Max(0f, Math.Min(1f, p.Y / (float)Math.Max(1, z.Height))));
                UpdateIndicators();
                return;
            }
            fHfov = Math.Max(25, Math.Min(120, fHfov - e.Delta / 120.0 * 5));
            Rerender();
        }

        public void SetNumber(int n)
        {
            lblEmpty.Text = n.ToString();
            lblEmpty.Font = Asm.F(18f, true);
        }

        // ---------- mouse / drag & drop ----------

        Point down;
        bool dragReady;
        bool panning;          // geser gambar playback yang sedang di-zoom
        Point panLast;

        void HookMouse(Control c)
        {
            c.AllowDrop = true;
            c.MouseDown += OnDown;
            c.MouseMove += OnMove;
            c.MouseUp += delegate { dragReady = false; };
            c.MouseWheel += OnWheel;
            c.DragEnter += OnDragEnter;
            c.DragDrop += OnDragDrop;
            c.DoubleClick += delegate { if (CellDoubleClicked != null) CellDoubleClicked(this); };
        }

        void OnDown(object s, MouseEventArgs e)
        {
            Focus();
            if (CellSelected != null) CellSelected(this);
            panning = false;
            ZoomPicture zp = Playback ? Pic as ZoomPicture : null;
            if (e.Button == MouseButtons.Middle && zp != null && !PtzActive) ZoomReset();   // sama dengan live: klik tengah = 1x
            if (e.Button == MouseButtons.Left && HasCamera)
            {
                if (PtzActive) ptzLast = Control.MousePosition;
                else if (zp != null && zp.Zoomed) { panning = true; panLast = Control.MousePosition; dragReady = false; }
                else if (RawRotatable && !D3dWall.IsZoomed(d3d)) { dragReady = false; rawLast = RawAngleAt(s as Control, e.Location); }
                else if (d3d != null && D3dWall.IsZoomed(d3d)) dragReady = false;
                else { dragReady = true; down = Control.MousePosition; }
            }
            if (e.Button == MouseButtons.Right && ContextMenuStrip != null) { }
        }

        /// <summary>Sudut kursor terhadap titik tengah kotak (ternormalisasi: lingkaran yang ditarik ke kotak tetap konsisten), searah jarum jam.</summary>
        static double RawAngleAt(Control c, Point p)
        {
            if (c == null || c.Width < 2 || c.Height < 2) return 0;
            return Math.Atan2((p.Y - c.Height / 2.0) / c.Height, (p.X - c.Width / 2.0) / c.Width);
        }

        void OnMove(object s, MouseEventArgs e)
        {
            if (panning)
            {
                var zp = Pic as ZoomPicture;
                if (zp != null && (Control.MouseButtons & MouseButtons.Left) != 0)
                {
                    Point m = Control.MousePosition;
                    zp.Pan(m.X - panLast.X, m.Y - panLast.Y);
                    panLast = m;
                    return;
                }
                panning = false;
            }
            if (PtzActive && (Control.MouseButtons & MouseButtons.Left) != 0)
            {
                Point cur = Control.MousePosition;
                double k = fHfov / Math.Max(100.0, (double)outW);
                fYaw -= (cur.X - ptzLast.X) * k;
                fPitch -= (cur.Y - ptzLast.Y) * k;
                int mt = Fish == null ? 0 : Fish.Mount;
                fPitch = mt == 1 ? Math.Max(-80, Math.Min(80, fPitch)) : Math.Max(-10, Math.Min(89, fPitch));
                ptzLast = cur;
                Rerender();
                return;
            }
            if (RawRotatable && (Control.MouseButtons & MouseButtons.Left) != 0 && !D3dWall.IsZoomed(d3d))
            {
                double a = RawAngleAt(s as Control, e.Location);
                double dl = a - rawLast;
                while (dl > Math.PI) dl -= 2 * Math.PI;
                while (dl < -Math.PI) dl += 2 * Math.PI;
                rawLast = a;
                rawAngle = (float)((rawAngle + dl * 180.0 / Math.PI) % 360.0);
                D3dWall.SetRotation(d3d, rawAngle);
                lock (roundCams) roundAngle[NvrId + ":" + Channel] = rawAngle;
                return;
            }
            if (!dragReady || (Control.MouseButtons & MouseButtons.Left) == 0) { dragReady = false; return; }
            Point p = Control.MousePosition;
            if (Math.Abs(p.X - down.X) + Math.Abs(p.Y - down.Y) < 8) return;
            dragReady = false;
            DoDragDrop("asmcell:" + Index, DragDropEffects.Move);
        }

        void OnDragEnter(object s, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.StringFormat)) { e.Effect = DragDropEffects.None; return; }
            // drag antar-area dimulai dengan AllowedEffects=Move: efek Copy akan ditolak OLE (kursor "dilarang", drop tidak terjadi)
            DragDropEffects eff = (e.AllowedEffect & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : (e.AllowedEffect & DragDropEffects.Move);
            string t = e.Data.GetData(DataFormats.StringFormat) as string;
            if (t != null && t.StartsWith("asmcell:", StringComparison.Ordinal) && (e.AllowedEffect & DragDropEffects.Move) != 0) eff = DragDropEffects.Move;
            e.Effect = eff;
        }

        void OnDragDrop(object s, DragEventArgs e)
        {
            string t = e.Data.GetData(DataFormats.StringFormat) as string;
            if (t == null) return;
            if (t.StartsWith("asmcam:", StringComparison.Ordinal))
            {
                if (ExternalDrop != null) ExternalDrop(this, t);
            }
            else if (t.StartsWith("asmcell:", StringComparison.Ordinal))
            {
                int idx;
                if (int.TryParse(t.Substring(8), out idx) && CellDropped != null)
                {
                    ViewCell src = Parent == null ? null : FindSibling(idx);
                    if (src != null && src != this) CellDropped(src, this);
                }
            }
        }

        ViewCell FindSibling(int idx)
        {
            foreach (Control c in Parent.Controls)
            {
                ViewCell v = c as ViewCell;
                if (v != null && v.Index == idx) return v;
            }
            return null;
        }

        public void SetSelected(bool sel)
        {
            Selected = sel;
            ApplyFrame();
        }

        bool setupFrame;
        /// <summary>Mode Setup: semua item berbingkai oranye (terpilih = terang).</summary>
        public bool SetupFrame { get { return setupFrame; } set { setupFrame = value; ApplyFrame(); } }

        void ApplyFrame()
        {
            if (setupFrame) BackColor = Selected ? Asm.SetupOrange : Asm.SetupFrameDim;
            else BackColor = Selected ? Asm.Accent : Asm.CellFrame;   // area terpilih: bingkai emas; lainnya abu-abu tipis
        }

        // ---------- isi ----------

        string TitleText()
        {
            return Dir.Title(NvrId, Channel);
        }

        public static event Action InfoModeChanged;
        public static void RaiseInfoMode() { if (InfoModeChanged != null) InfoModeChanged(); }
        void OnInfoMode() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)SetName); } catch { } }

        void SetName()
        {
            int mode = AppSettings.Current.InfoMode;
            if (mode == 1) lblName.Text = " " + Dir.CamName(NvrId, Channel);
            else lblName.Text = " " + TitleText() + (StatusText.Length > 0 ? "  -  " + StatusText : "") + (d3dRelay ? "  [Relay]" : "") + RelayOffText();
            lblName.Visible = mode != 2 && HasCamera;
            RefreshRec();
            hoverTimer.Enabled = HasCamera && !IsDisposed;
            if (!HasCamera) { ShowOverlay(false); if (ptzp != null) ptzp.Visible = false; }
            UpdateOut();
            UpdateIndicators();
        }

        // ---------- toolbar hover, zoom digital, PTZ ----------

        /// <summary>Zoom digital tersedia: kotak GPU, gambar playback, atau dewarp fisheye di aplikasi (sudut pandang).</summary>
        public bool CanDigitalZoom
        {
            get
            {
                if (!HasCamera) return false;
                if (PtzActive) return true;
                if (Playback) return Pic is ZoomPicture && Pic.Image != null;
                return d3d != null && d3dPic == null && D3dWall.CanZoom(d3d);
            }
        }
        /// <summary>Beberapa kamera tampil sekaligus (bukan satu item atau item diperbesar): pad PTZ tidak ditawarkan.</summary>
        public bool MultiView { get { ViewGrid g = Parent as ViewGrid; return g != null && g.Layout.Count > 1 && g.MaximizedIndex < 0; } }
        public bool PtzOpen { get { return ptzp != null && ptzp.Visible; } }
        public bool ToolbarShown { get { return overlayOn; } }
        public CellToolbar Toolbar { get { return bar; } }
        public PtzPanel PtzControl { get { return ptzp; } }

        /// <summary>Pembesaran zoom digital saat ini (1 = tanpa zoom).</summary>
        public double ZoomFactor
        {
            get
            {
                if (PtzActive) return 80.0 / fHfov;
                if (Playback) return Pic is ZoomPicture ? ((ZoomPicture)Pic).Zoom : 1.0;
                return d3d != null && d3dPic == null ? D3dWall.ZoomLevel(d3d) : 1.0;
            }
        }

        public void ZoomStep(double f)
        {
            if (!CanDigitalZoom) return;
            if (PtzActive) { fHfov = Math.Max(25, Math.Min(120, fHfov / f)); Rerender(); }
            else if (Playback) ((ZoomPicture)Pic).ZoomAt((float)f, 0.5f, 0.5f);
            else D3dWall.ZoomBy(d3d, (float)f);
            UpdateIndicators();
        }

        public void ZoomReset()
        {
            if (PtzActive) { fHfov = 80; Rerender(); }
            else if (Playback) { if (Pic is ZoomPicture) ((ZoomPicture)Pic).ResetZoom(); }
            else if (d3d != null && d3dPic == null) D3dWall.ResetZoom(d3d);
            UpdateIndicators();
        }

        /// <summary>Tampilkan/sembunyikan toolbar hover (otomatis saat mouse masuk/keluar area).</summary>
        public void ShowOverlay(bool on)
        {
            on = on && HasCamera && Visible;
            if (overlayOn == on) { if (on) PlaceOverlay(); return; }
            overlayOn = on;
            if (!on) bar.Visible = false;
            else { UpdateBar(); PlaceOverlay(); }
        }

        void PlaceOverlay()
        {
            int top = Padding.Top + (lblName.Visible ? lblName.Height : 0) + Asm.S(3);
            int g = Asm.S(3);
            int right = ClientSize.Width - Padding.Right - g;
            bool pz = ptzp != null && ptzp.Visible;
            if (pz) ptzp.Fit(ClientSize.Width - Padding.Horizontal - 2 * g, ClientSize.Height - Padding.Vertical - (top - Padding.Top) - g);
            bool fitsBelow = pz && top + bar.Height + g + ptzp.Height <= ClientSize.Height - Padding.Bottom - g;
            bar.Location = new Point(Math.Max(Padding.Left, right - bar.Width), top);
            // PTZ di bawah toolbar bila muat; bila item terlalu kecil, PTZ menggantikan toolbar (ditutup lewat tombol X di PTZ)
            bar.Visible = overlayOn && (!pz || fitsBelow);
            if (bar.Visible) bar.BringToFront();
            if (pz)
            {
                ptzp.Location = new Point(Math.Max(Padding.Left, right - ptzp.Width), fitsBelow ? top + bar.Height + g : top);
                ptzp.BringToFront();
            }
        }

        // ---------- zoom lensa kamera (tombol + / - pada toolbar) ----------

        static readonly SerialWorker LensWorker = new SerialWorker(150);

        /// <summary>Kamera live berlensa motor: tombol + / - menggerakkan lensanya (roda mouse tetap zoom digital).
        /// loginNote: pesan bila kamera menolak login, selain itu null.</summary>
        bool LensReady(out NvrRecord nvr, out string loginNote)
        {
            nvr = null; loginNote = null;
            if (Playback || !HasCamera || !AsmApp.Can(Perm.Camera)) return false;
            nvr = Dir.Nvr(NvrId);
            return nvr != null && LensZoom.IsMotor(nvr, Channel, out loginNote);
        }

        /// <summary>Tombol + (dir 1) / - (dir -1): zoom lensa bila kamera punya lensa motor, selain itu zoom digital.</summary>
        public void ZoomButton(int dir)
        {
            NvrRecord nvr; string loginNote;
            if (!LensReady(out nvr, out loginNote))
            {
                ZoomStep(dir > 0 ? 1.25 : 0.8);
                bar.Say(loginNote);
                return;
            }
            if (LensWorker.Pending >= 4) return;       // klik beruntun: cukup beberapa langkah yang antre
            long nv = NvrId; int ch = Channel;
            LensWorker.Post(delegate
            {
                string note;
                LensZoom.Zoom(nvr, ch, dir, out note);
                if (note == null || !IsHandleCreated) return;
                try { BeginInvoke(new Action(delegate { if (NvrId == nv && Channel == ch) bar.Say(note); })); }
                catch (InvalidOperationException) { }
            });
        }

        void UpdateBar()
        {
            bool zoom = CanDigitalZoom;
            NvrRecord lensNvr; string loginNote;
            bool lens = LensReady(out lensNvr, out loginNote);
            bar.Get("zout").Tip = lens ? "Camera zoom out (lens)" : "Digital zoom out";
            bar.Get("zin").Tip = lens ? "Camera zoom in (lens)" : "Digital zoom in";
            bar.Set("zout", lens || zoom || loginNote != null, false);
            bar.Set("zin", lens || zoom || loginNote != null, false);
            bar.Set("zreset", zoom && ZoomFactor > 1.02, false);
            bar.Set("snap", CurrentImageAvailable && AsmApp.Can(Perm.StillPrint), false);
            bar.Set("max", true, false);
            bar.SetHidden("ind", !(Playback && HasCamera));
            bar.Set("ind", Playback && HasCamera, Independent);
            bar.SetHidden("ptz", MultiView);
            bar.Set("ptz", !Playback && !MultiView && AsmApp.Can(Perm.Camera), PtzOpen);
            if (overlayOn) PlaceOverlay();
        }

        bool CurrentImageAvailable { get { return Playback ? (Pic != null && Pic.Image != null) : (d3d != null || Tile != null || d3dPic != null); } }

        void PollHover()
        {
            if (IsDisposed || !IsHandleCreated) return;
            bool over = false;
            try
            {
                Form f = FindForm();
                ViewGrid vg = Parent as ViewGrid;
                over = f != null && (vg == null || !vg.SetupMode) && (Form.ActiveForm == f || f.ContainsFocus) && Visible && ClientRectangle.Contains(PointToClient(Control.MousePosition));
            }
            catch { }
            if ((Playback || MultiView) && ptzp != null && ptzp.Visible) { ptzp.Visible = false; ptzp.CenterMode = false; PlaceOverlay(); }
            if (!over && ptzp != null && ptzp.Visible && ptzp.ContainsFocus) over = true;
            if (over != wasOver) { wasOver = over; ShowOverlay(over); }   // hanya saat mouse masuk/keluar
            if (bar.Visible) UpdateBar();
            UpdateIndicators();
        }

        void OnBarButton(string id)
        {
            switch (id)
            {
                case "ptz": TogglePtz(); break;
                case "zin": ZoomButton(1); break;
                case "zout": ZoomButton(-1); break;
                case "zreset": ZoomReset(); break;
                case "snap":
                    {
                        Image im = CurrentImage;
                        string p = im == null ? null : Stills.Save(im, Dir.Title(NvrId, Channel));
                        if (p != null) MessageBox.Show("Image saved:\n" + p, "Snapshot");
                        break;
                    }
                case "ind": if (IndependentToggled != null) IndependentToggled(this); break;
                case "max": if (CellDoubleClicked != null) CellDoubleClicked(this); break;
            }
            UpdateBar();
        }

        public void TogglePtz()
        {
            if (!HasCamera || Playback || MultiView || !AsmApp.Can(Perm.Camera)) return;
            if (ptzp == null)
            {
                ptzp = new PtzPanel(delegate { return this; });
                ptzp.CloseRequested += TogglePtz;
                Controls.Add(ptzp);
                HookMouse(ptzp);
            }
            ptzp.Visible = !ptzp.Visible;
            if (!ptzp.Visible) ptzp.CenterMode = false;
            if (!overlayOn && ptzp.Visible) overlayOn = true;
            PlaceOverlay();
            UpdateBar();
            UpdateIndicators();
        }

        void UpdateIndicators()
        {
            var sb = new System.Text.StringBuilder();
            if (HasCamera && Playback) sb.Append(Independent ? "INDEPENDENT  " : "PLAYBACK  ");
            if (HasCamera && CanDigitalZoom && ZoomFactor > 1.02) sb.Append("x" + ZoomFactor.ToString("0.0") + "  ");
            if (PtzOpen) sb.Append("PTZ  ");
            string t = sb.ToString().TrimEnd();
            if (lblInd.Text != t)
            {
                lblInd.Text = t;
                lblInd.Width = t.Length == 0 ? 0 : TextRenderer.MeasureText(t, lblInd.Font).Width + Asm.S(14);
            }
            lblInd.Visible = t.Length > 0 && lblName.Visible;
        }

        /// <summary>Tanda ● R di judul area bila kamera ini sedang direkam NVR.</summary>
        public void RefreshRec()
        {
            lblRec.Visible = HasCamera && Dir.IsRecording(NvrId, Channel);
        }

        public void ClearContent()
        {
            StopLive();
            if (Pic != null) { Controls.Remove(Pic); if (Pic.Image != null) Pic.Image.Dispose(); Pic.Dispose(); Pic = null; }
            NvrId = 0;
            Channel = 0;
            LastJpeg = null;
            StatusText = "";
            if (lblMsg != null) lblMsg.Visible = false;
            lblEmpty.Visible = true;
            lblName.Visible = false;
            ShowOverlay(false);
            if (ptzp != null) { ptzp.Visible = false; ptzp.CenterMode = false; }
            hoverTimer.Stop();
            UpdateIndicators();
        }

        Control d3d;   // kotak kamera berdekode GPU (Direct3D) sebagai pengganti Tile
        System.Windows.Forms.Timer swapTimer;   // menunggu stream utama punya gambar sebelum menggantikan substream
        PictureBox d3dPic;                       // fisheye + GPU: gambar hasil dewarp (frame diambil dari GPU)
        System.Windows.Forms.Timer fishTimer;
        bool fishBusy; int fishTick;
        Control _stashD3d;   // kotak GPU substream yang ditahan (tetap tersambung) saat area menampilkan stream utama
        LiveTile _stash; NvrSession _stashSess; long _stashNvr; int _stashCh;

        /// <summary>Hanya RTSP langsung (tanpa sesi push NVR) yang bisa ditahan tanpa reconnect.</summary>
        public bool RtspLive
        {
            get
            {
                if (d3d != null) return d3dPic == null;   // kotak GPU: RTSP langsung, aman ditahan tanpa reconnect (kecuali fisheye)
                if (Tile == null || NvrId == 0) return false;
                NvrRecord n = Dir.Nvr(NvrId);
                return n != null && (AppSettings.Current.LiveAllRtsp || NvrDrivers.For(n).BrandId != "ipro");
            }
        }

        /// <summary>Tahan stream area ini (tetap tersambung, tidak digambar).</summary>
        public bool Suspend()
        {
            if (!RtspLive) return false;
            if (d3d != null) return true;   // tetap tersambung; kotak yang disembunyikan tidak digambar
            Tile.Suspended = true;
            return true;
        }

        /// <summary>Lanjutkan stream yang ditahan. Mengembalikan false bila tidak ada yang ditahan.</summary>
        public bool Resume()
        {
            if (d3d != null) return true;
            if (Tile == null || !Tile.Suspended) return false;
            Tile.Suspended = false;
            return true;
        }

        /// <summary>Simpan tile substream (tetap hidup) agar area bisa menampilkan stream utama tanpa mematikannya.</summary>
        public bool Stash()
        {
            if (d3d != null && d3dPic == null)
            {
                if (_stashD3d != null) return false;
                _stashD3d = d3d; _stashNvr = NvrId; _stashCh = Channel;
                _stashD3d.Visible = false;
                Controls.Remove(_stashD3d);
                d3d = null; sess = null;
                return true;
            }
            if (!RtspLive || _stash != null) return false;
            _stash = Tile; _stashSess = sess; _stashNvr = NvrId; _stashCh = Channel;
            Tile.Suspended = true;
            Controls.Remove(Tile);
            Tile = null; sess = null;
            return true;
        }

        /// <summary>Buang stream utama dan pasang kembali tile substream yang disimpan. False bila tidak ada simpanan.</summary>
        public bool Unstash()
        {
            if (_stashD3d != null)
            {
                Control sd = _stashD3d; _stashD3d = null;
                StopCurrent();   // buang stream utama
                NvrId = _stashNvr; Channel = _stashCh;
                d3d = sd;
                ScheduleAdapt();
                ScheduleFishProbe();   // StopCurrent mereset status gambar bulat: pulihkan (putaran per kamera tersimpan)
                if (!Controls.Contains(sd)) Controls.Add(sd);
                sd.Visible = true;
                lblName.SendToBack();
                sd.BringToFront();
                SetName();
                return true;
            }
            if (_stash == null) return false;
            LiveTile st = _stash; NvrSession ss = _stashSess; long sn = _stashNvr; int sc = _stashCh;
            _stash = null; _stashSess = null;
            StopCurrent();
            NvrId = sn; Channel = sc;
            Tile = st; sess = ss;
            Tile.Suspended = false;
            Controls.Add(Tile);
            lblName.SendToBack();
            Tile.BringToFront();
            SetName();
            return true;
        }

        void DropStash()
        {
            if (_stashD3d != null) { Control sd = _stashD3d; _stashD3d = null; try { sd.Dispose(); } catch { } }
            if (_stash == null) return;
            LiveTile t = _stash; NvrSession s = _stashSess; long nid = _stashNvr; int ch = _stashCh;
            _stash = null; _stashSess = null;
            t.Halt();
            t.Dispose();
            if (s != null)
            {
                Pool.BeginRelease(nid, s, ch);
                Task.Run(delegate { try { t.SendStop(); } catch { } Pool.EndRelease(nid, s); });
            }
        }

        public void StopLive()
        {
            DropStash();
            StopCurrent();
        }

        void StopCurrent()
        {
            StopSwapTimer();
            if (fishTimer != null) { fishTimer.Stop(); fishTimer.Dispose(); fishTimer = null; }
            if (adaptTimer != null) { adaptTimer.Stop(); adaptTimer.Dispose(); adaptTimer = null; }
            if (fishProbeTimer != null) { fishProbeTimer.Stop(); fishProbeTimer.Dispose(); fishProbeTimer = null; }
            d3dMain = false; rawRound = false; rawAngle = 0;
            if (d3dPic != null) { Controls.Remove(d3dPic); if (d3dPic.Image != null) d3dPic.Image.Dispose(); d3dPic.Dispose(); d3dPic = null; }
            if (d3d != null)
            {
                Control dc = d3d; d3d = null;
                Controls.Remove(dc);
                dc.Dispose();
            }
            LiveTile t = Tile;
            NvrSession s = sess;
            long nid = NvrId;
            int ch = Channel;
            Tile = null;
            sess = null;
            if (t != null)
            {
                Controls.Remove(t);
                t.Halt();
                t.Dispose();
                if (s != null)
                {
                    bool push = t.UsesPush;
                    Pool.BeginRelease(nid, s, ch);
                    Task done = Task.Run(delegate
                    {
                        try { t.SendStop(); } catch { }
                        Pool.EndRelease(nid, s);
                    });
                    if (push) StopGate.Set(nid, ch, done);
                }
            }
        }

        /// <summary>Tandai kamera di area ini tanpa memulai stream (di-pause).</summary>
        public void MarkCamera(NvrRecord nvr, int channel)
        {
            StopLive();
            Playback = false;
            NvrId = nvr.Id;
            Channel = channel;
            lblEmpty.Visible = false;
            SetName();
        }

        /// <summary>Tampilkan kamera secara live. useSub: pakai substream bila ada (multi-area).</summary>
        public void ShowLive(NvrRecord nvr, int channel, bool useSub, int decodeWidth, int delayMs)
        {
            if ((_stash != null || _stashD3d != null) && (_stashNvr != nvr.Id || _stashCh != channel)) DropStash();
            StopCurrent();
            if (Pic != null) { Controls.Remove(Pic); if (Pic.Image != null) Pic.Image.Dispose(); Pic.Dispose(); Pic = null; }
            Playback = false;
            NvrId = nvr.Id;
            Channel = channel;
            LastJpeg = null;
            lblEmpty.Visible = false;
            LoadFish();
            if (SoftFish)
            {
                // dewarp butuh gambar besar: pakai stream utama dan lebar dekode minimal 1280
                useSub = false;
                if (decodeWidth > 0 && decodeWidth < 1280) decodeWidth = 1280;
            }
            if (ShowLiveD3d(nvr, channel, useSub)) return;
            sess = Pool.Acquire(nvr, channel);
            Task gate; int gateTick;
            StopGate.Get(nvr.Id, channel, out gate, out gateTick);
            Tile = new LiveTile(channel, sess, LiveFormats.FromStored(AppSettings.Current.LiveFormat), decodeWidth);
            Tile.Caption = TitleText();
            if (AppSettings.Current.LiveAllRtsp || NvrDrivers.For(nvr).BrandId != "ipro") Tile.Sources = StreamPlan.ForLive(nvr, Dir.Cam(nvr.Id, channel), useSub);
            else if (useSub) Tile.Sources = StreamPlan.ForMultiview(nvr, Dir.Cam(nvr.Id, channel));
            if (Fish != null && Fish.Enabled && Fish.CamStream) Tile.Sources = CamStreamSources(nvr, channel);
            Tile.FrameFilter = FilterFrame;
            Tile.NeedsFrames = delegate { return FishFilter; };
            Tile.HideHeader();
            Tile.FillCell();
            Tile.Dock = DockStyle.Fill;
            Tile.BackColor = Color.Black;
            Tile.AllowDrop = true;
            Tile.Picture.AllowDrop = true;
            Tile.Picture.DragEnter += OnDragEnter;
            Tile.Picture.DragDrop += OnDragDrop;
            Tile.Picture.MouseDown += OnDown;
            Tile.Picture.MouseMove += OnMove;
            Tile.Picture.MouseUp += delegate { dragReady = false; };
            Tile.Picture.MouseWheel += OnWheel;
            Tile.Picture.DoubleClick += delegate { if (CellDoubleClicked != null) CellDoubleClicked(this); };
            Tile.ImageClicked += delegate(LiveTile t, PointF p) { if (ImageClicked != null) ImageClicked(this, p); };
            Tile.StatusChanged += delegate(LiveTile t, string text)
            {
                string st = text;
                int i = text.IndexOf(" - ", StringComparison.Ordinal);
                if (i >= 0) st = text.Substring(i + 3);
                StatusText = st;
                // dipanggil dari thread tile: sel bisa saja sudah dibuang -> jangan sampai melempar exception di thread itu
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)SetName); } catch { }
            };
            if (ContextMenuStrip != null) Tile.SetMenu(ContextMenuStrip);
            Controls.Add(Tile);
            // urutan dock: judul (Top) dilayout lebih dulu, gambar (Fill) mengisi sisa -> judul tidak menutupi bagian atas gambar (tanggal/jam)
            lblName.SendToBack();
            Tile.BringToFront();
            SetName();
            if (gate != null) { Tile.StartAfter = gate; Tile.StartAfterTick = gateTick; }
            Tile.Start(delayMs);
        }

        /// <summary>Coba tampilkan kamera lewat dekode GPU + Direct3D. False bila tidak tersedia (dipakai dekoder lama).
        /// Fisheye yang butuh dewarp di aplikasi: frame didekode GPU lalu diambil (Snapshot), di-dewarp, dan ditampilkan di PictureBox.</summary>
        bool d3dRelay;

        /// <summary>Shown when "Live via relay" is ticked but the relay is not usable, so the reason is visible on the tile.</summary>
        string RelayOffText()
        {
            if (Playback || !AppSettings.Current.UseRelay || ServerRelay.Ready || !HasCamera) return "";
            return "  [Relay off: " + ServerRelay.Status + "]";
        }

        bool ShowLiveD3d(NvrRecord nvr, int channel, bool useSub)
        {
            bool fishOn = Fish != null && Fish.Enabled && FMode != FishMode.Off;
            bool headless = fishOn && FishFilter;
            string url = null;
            try
            {
                if (fishOn && Fish.CamStream)
                {
                    foreach (StreamSource x in CamStreamSources(nvr, channel))
                        if (x.Rtsp && !string.IsNullOrEmpty(x.Url)) { url = x.Url; break; }
                }
                else url = MosaicWall.FirstRtsp(nvr, Dir.Cam(nvr.Id, channel), useSub);
            }
            catch { return false; }
            if (string.IsNullOrEmpty(url)) return false;
            string murl = null;
            if (!fishOn && AppSettings.Current.AdaptiveStream)
            {
                try { murl = MosaicWall.FirstRtsp(nvr, Dir.Cam(nvr.Id, channel), false); } catch { }
                if (murl == url) murl = null;
            }
            Control c = D3dWall.CreateCell(TitleText(), url, murl);
            if (c == null) return false;
            d3dRelay = ServerRelay.IsRelayUrl(url);
            Log.Write("CAM " + channel + " (GPU): source " + (d3dRelay ? "Relay" : "direct") + " " + StreamSource.MaskUrl(url));
            d3d = c;
            d3dMain = false;
            if (murl != null) { ScheduleAdapt(); if (!adaptHooked) { adaptHooked = true; SizeChanged += delegate { ScheduleAdapt(); }; } }
            c.BackColor = Color.Black;
            var ev = c.GetType().GetEvent("StatusChanged");
            if (ev != null)
            {
                Action<string> h = delegate(string st)
                {
                    StatusText = st;
                    try { if (IsHandleCreated && !IsDisposed) SetName(); } catch { }
                };
                ev.AddEventHandler(c, h);
            }
            if (!headless)
            {
                c.Dock = DockStyle.Fill;
                HookMouse(c);
                if (ContextMenuStrip != null) c.ContextMenuStrip = ContextMenuStrip;
                Controls.Add(c);
                lblName.SendToBack();
                c.BringToFront();
                SetName();
                return true;
            }
            // mode fisheye: kotak GPU kecil tanpa gambar (hanya dekode), PictureBox menampilkan hasil dewarp
            D3dWall.SetHeadless(c);
            c.Dock = DockStyle.None;
            c.SetBounds(0, 0, 1, 1);
            Controls.Add(c);
            var pb = new PictureBox();
            d3dPic = pb;
            pb.Dock = DockStyle.Fill;
            pb.SizeMode = PictureBoxSizeMode.Zoom;
            pb.BackColor = Color.Black;
            pb.AllowDrop = true;
            pb.DragEnter += OnDragEnter;
            pb.DragDrop += OnDragDrop;
            pb.MouseDown += OnDown;
            pb.MouseMove += OnMove;
            pb.MouseUp += delegate { dragReady = false; };
            pb.MouseWheel += OnWheel;
            pb.DoubleClick += delegate { if (CellDoubleClicked != null) CellDoubleClicked(this); };
            if (ContextMenuStrip != null) pb.ContextMenuStrip = ContextMenuStrip;
            Controls.Add(pb);
            lblName.SendToBack();
            pb.BringToFront();
            fishBusy = false; fishTick = 0;
            fishTimer = new System.Windows.Forms.Timer { Interval = 100 };
            fishTimer.Tick += delegate { FishTick(pb, c); };
            fishTimer.Start();
            SetName();
            return true;
        }

        bool d3dMain, adaptHooked;
        System.Windows.Forms.Timer adaptTimer;

        /// <summary>Adaptive stream: ukuran kotak berubah (layout/full view) -> tunggu sebentar lalu pilih sub atau utama.</summary>
        void ScheduleAdapt()
        {
            if (IsDisposed) return;
            if (adaptTimer == null)
            {
                adaptTimer = new System.Windows.Forms.Timer { Interval = 1200 };
                adaptTimer.Tick += delegate { adaptTimer.Stop(); AdaptCheck(); };
            }
            adaptTimer.Stop(); adaptTimer.Start();
        }

        void AdaptCheck()
        {
            Control c = d3d;
            if (IsDisposed || c == null || d3dPic != null || _stashD3d != null || swapTimer != null || !HasCamera || !c.Visible) return;
            if (!D3dWall.HasMain(c)) return;
            bool cur = D3dWall.IsMain(c);
            bool want = D3dWall.WantMain(c.Width, Dir.Cam(NvrId, Channel), cur);
            if (want == cur) return;
            d3dMain = want;
            D3dWall.SetMain(c, want);
        }

        void StopSwapTimer()
        {
            if (swapTimer != null) { swapTimer.Stop(); swapTimer.Dispose(); swapTimer = null; }
        }

        /// <summary>Full view tanpa layar kosong: substream yang sedang tampil tetap ditampilkan (diperbesar) sementara stream utama
        /// disambung di belakangnya; begitu stream utama punya gambar, keduanya ditukar. Substream ditahan untuk kembali ke multiview.
        /// False bila tidak berlaku (kotak bukan GPU / tanpa URL utama): pemanggil memakai cara biasa.</summary>
        public bool UpgradeToMain()
        {
            if (d3d == null || d3dPic != null || _stashD3d != null || !HasCamera) return false;
            // stream dewarp dari kamera dipakai (cara 2): stream utamanya gambar fisheye bulat, jadi gambar yang tampil cukup diperbesar
            if (Fish != null && Fish.Enabled && Fish.CamStream && FMode != FishMode.Off) return true;
            NvrRecord nvr = Dir.Nvr(NvrId);
            if (nvr == null) return false;
            string url;
            try { url = MosaicWall.FirstRtsp(nvr, Dir.Cam(NvrId, Channel), false); } catch { return false; }
            if (string.IsNullOrEmpty(url)) return false;
            Control nc = D3dWall.CreateCell(TitleText(), url);
            if (nc == null) return false;
            Control oldC = d3d;
            _stashD3d = oldC; _stashNvr = NvrId; _stashCh = Channel;
            d3d = nc;
            if (rawRound) D3dWall.SetRotation(nc, rawAngle);   // full view: gambar bulat tetap pada putaran terakhir dan tetap bisa diputar
            nc.Dock = DockStyle.Fill;
            nc.BackColor = Color.Black;
            HookMouse(nc);
            if (ContextMenuStrip != null) nc.ContextMenuStrip = ContextMenuStrip;
            var ev = nc.GetType().GetEvent("StatusChanged");
            if (ev != null)
            {
                Action<string> h = delegate(string st)
                {
                    if (d3d != nc) return;
                    StatusText = st;
                    try { if (IsHandleCreated && !IsDisposed) SetName(); } catch { }
                };
                ev.AddEventHandler(nc, h);
            }
            Controls.Add(nc);
            oldC.BringToFront();   // substream tetap di depan sampai stream utama siap
            lblName.SendToBack();
            int ticks = 0;
            StopSwapTimer();
            swapTimer = new System.Windows.Forms.Timer { Interval = 100 };
            swapTimer.Tick += delegate
            {
                ticks++;
                if (d3d != nc || IsDisposed) { StopSwapTimer(); return; }
                if (D3dWall.HasPicture(nc) || ticks > 200)
                {
                    StopSwapTimer();
                    nc.BringToFront();
                    lblName.SendToBack();
                    oldC.Visible = false;
                    Controls.Remove(oldC);
                }
            };
            swapTimer.Start();
            return true;
        }

        void FishTick(PictureBox pb, Control ctl)
        {
            if (fishBusy || IsDisposed || d3dPic != pb || !Visible) return;
            fishBusy = true;
            bool wantJpeg = (fishTick++ % 5) == 0;
            Task.Run(delegate
            {
                Bitmap bmp = null; Image res = null; byte[] jpg = null;
                try
                {
                    bmp = D3dWall.Snapshot(ctl, 1280);
                    if (bmp != null)
                    {
                        if (wantJpeg) { using (var ms = new MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg); jpg = ms.ToArray(); } }
                        try { res = FilterFrame(bmp); } catch { }
                    }
                }
                catch { }
                Action apply = delegate
                {
                    fishBusy = false;
                    Image show = res ?? bmp;
                    if (IsDisposed || d3dPic != pb || show == null) { if (res != null) res.Dispose(); if (bmp != null) bmp.Dispose(); return; }
                    if (res != null && bmp != null) bmp.Dispose();
                    Image old = pb.Image;
                    pb.Image = show;
                    if (old != null) old.Dispose();
                    if (jpg != null) LastJpeg = jpg;
                };
                try { BeginInvoke(apply); }
                catch { fishBusy = false; if (res != null) res.Dispose(); if (bmp != null) bmp.Dispose(); }
            });
        }

        List<StreamSource> CamStreamSources(NvrRecord nvr, int channel)
        {
            var l = new List<StreamSource>();
            string url = Fish.CamUrl ?? "";
            if (url.Length > 0)
            {
                var s = new StreamSource();
                s.Rtsp = true; s.Url = url; s.Label = "Camera dewarp RTSP";
                l.Add(s);
            }
            else
            {
                foreach (StreamSource x in StreamPlan.ForMultiview(nvr, Dir.Cam(nvr.Id, channel)))
                    if (x.Rtsp) { x.Label = "Camera dewarp RTSP"; l.Add(x); break; }
            }
            var main = new StreamSource();
            main.Label = "NVR main";
            l.Add(main);
            return l;
        }

        /// <summary>Tandai area ini sebagai area playback untuk kamera tertentu (gambar datang dari PlaybackEngine).</summary>
        public void ShowPlaybackFor(long nvrId, int channel)
        {
            if (Pic is ZoomPicture && (NvrId != nvrId || Channel != channel)) ((ZoomPicture)Pic).ResetZoom();   // kamera lain: mulai 1x
            StopLive();
            Playback = true;
            NvrId = nvrId;
            Channel = channel;
            lblEmpty.Visible = false;
            LoadFish();
            if (PtzActive && Pic is ZoomPicture) ((ZoomPicture)Pic).ResetZoom();   // dewarp di aplikasi punya zoom sendiri
            if (Pic == null)
            {
                Pic = new ZoomPicture();
                Pic.Dock = DockStyle.Fill;
                Pic.SizeMode = PictureBoxSizeMode.StretchImage;   // sama dengan live: video memenuhi seluruh kotak (FillCell / kotak GPU)
                Pic.BackColor = Color.Black;
                Pic.AllowDrop = true;
                Pic.DragEnter += OnDragEnter;
                Pic.DragDrop += OnDragDrop;
                Pic.MouseDown += OnDown;
                Pic.MouseMove += OnMove;
                Pic.MouseUp += delegate { dragReady = false; };
                Pic.MouseWheel += OnWheel;
                Pic.DoubleClick += delegate { if (CellDoubleClicked != null) CellDoubleClicked(this); };
                if (ContextMenuStrip != null) Pic.ContextMenuStrip = ContextMenuStrip;
                Controls.Add(Pic);
                lblName.SendToBack();
                Pic.BringToFront();
            }
            StatusText = "playback";
            SetName();
        }

        /// <summary>Terima frame JPEG playback (panggil dari UI thread).</summary>
        Label lblMsg;
        /// <summary>Pesan di tengah area playback (menunggu / gagal / tidak ada rekaman); null = sembunyikan.</summary>
        public void SetPlaybackMessage(string text)
        {
            if (Pic == null) return;
            if (string.IsNullOrEmpty(text))
            {
                if (lblMsg != null) lblMsg.Visible = false;
                return;
            }
            if (lblMsg == null)
            {
                lblMsg = new Label();
                lblMsg.Dock = DockStyle.Fill;
                lblMsg.TextAlign = ContentAlignment.MiddleCenter;
                lblMsg.ForeColor = Color.Gainsboro;
                lblMsg.BackColor = Color.Transparent;
                lblMsg.UseMnemonic = false;
                lblMsg.Tag = "nostyle";
                lblMsg.Font = new Font(Font.FontFamily, 9f);
                Controls.Add(lblMsg);
            }
            lblMsg.Text = text;
            lblMsg.Visible = true;
            lblName.SendToBack();
            lblMsg.BringToFront();
        }

        public void ShowFrame(byte[] jpg) { ShowFrame(jpg, null); }

        /// <summary>pre = gambar yang sudah di-decode di thread lain (milik sel ini mulai sekarang); null = decode di sini.</summary>
        public void ShowFrame(byte[] jpg, Image pre)
        {
            if (Pic == null || jpg == null) { if (pre != null) pre.Dispose(); return; }
            if (lblMsg != null && lblMsg.Visible) lblMsg.Visible = false;
            LastJpeg = jpg;
            Image img = pre;
            if (img == null)
            {
                try { img = Ui.DecodeImage(jpg); } // salinan mandiri: Bitmap dari MemoryStream yang ditutup bisa gagal digambar
                catch { return; }
            }
            if (FishFilter)
            {
                Image d = null;
                try { d = FilterFrame(img); } catch { }
                if (d != null) { img.Dispose(); img = d; }
            }
            Image old = Pic.Image;
            Pic.Image = img;
            if (old != null) old.Dispose();
        }

        public Image CurrentImage
        {
            get
            {
                if (Playback) return Pic == null ? null : Pic.Image;
                if (d3dPic != null) return d3dPic.Image;
                if (d3d != null) return D3dWall.Snapshot(d3d, 0);   // kotak GPU: baca balik frame dari GPU
                return Tile == null ? null : Tile.CurrentImage;
            }
        }

        public void SetContextMenu(ContextMenuStrip m)
        {
            ContextMenuStrip = m;
            lblEmpty.ContextMenuStrip = m;
            lblName.ContextMenuStrip = m;
            if (Tile != null) Tile.SetMenu(m);
            if (d3d != null) d3d.ContextMenuStrip = m;
            if (d3dPic != null) d3dPic.ContextMenuStrip = m;
            if (Pic != null) Pic.ContextMenuStrip = m;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                InfoModeChanged -= OnInfoMode;
                hoverTimer.Stop(); hoverTimer.Dispose();
                StopLive();
                if (Pic != null && Pic.Image != null) { Image im = Pic.Image; Pic.Image = null; im.Dispose(); }
                if (lblMsg != null && lblMsg.Font != null) { try { lblMsg.Font.Dispose(); } catch { } }
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Area gambar bertata letak (Operation window / Live window): sel-sel mengikuti pola layar ScreenLayout.</summary>
    public class ViewGrid : Panel
    {
        ScreenLayout layout = ScreenLayout.ById("4");
        readonly List<ViewCell> cells = new List<ViewCell>();
        int selected = -1;
        int maximized = -1;
        bool playbackMode;
        readonly ContextMenuStrip menu;

        public event Action SelectionChanged;
        public event Action MaximizedChanged;
        public event Action<ViewCell> CellIndependentToggled;

        // ---- status terakhir: layout + kamera disimpan ke database lokal (tertunda 1,5 dtk agar tidak menulis terus) ----
        string stateName;
        System.Windows.Forms.Timer stateTimer;

        /// <summary>Nama kunci penyimpanan status (mis. "op", "live1"); null = tidak disimpan.</summary>
        public string StateName
        {
            get { return stateName; }
            set
            {
                stateName = value;
                if (value == null) return;
                if (stateTimer == null)
                {
                    stateTimer = new System.Windows.Forms.Timer();
                    stateTimer.Interval = 1500;
                    stateTimer.Tick += delegate { stateTimer.Stop(); SaveState(); };
                    CamerasChanged += delegate { if (stateName != null && stateTimer != null) { stateTimer.Stop(); stateTimer.Start(); } };
                }
            }
        }

        public void SaveState()
        {
            if (stateName == null || cells.Count == 0) return;
            try { AsmDb.SaveViewState(stateName, layout.Id, Slots()); }
            catch (Exception ex) { Log.Write("Save view state: " + ex.Message); }
        }

        /// <summary>Pulihkan layout dan kamera terakhir. False bila belum ada status tersimpan.</summary>
        public bool RestoreState()
        {
            if (stateName == null) return false;
            try
            {
                CamRef[] slots;
                string lay = AsmDb.LoadViewState(stateName, out slots);
                if (lay == null || !ScreenLayout.Exists(lay)) return false;
                SetLayout(ScreenLayout.ById(lay));
                LoadSlots(slots);
                return true;
            }
            catch (Exception ex) { Log.Write("Restore view state: " + ex.Message); return false; }
        }
        public event Action CamerasChanged;
        bool setupMode;
        /// <summary>Mode Setup (edit view di tempat): bingkai oranye, toolbar hover mati.</summary>
        public bool SetupMode
        {
            get { return setupMode; }
            set
            {
                setupMode = value;
                foreach (ViewCell c in cells) { c.SetupFrame = value; if (value) { c.ShowOverlay(false); if (c.PtzOpen) c.TogglePtz(); } }
            }
        }
        public event Action<CamRef> QuickDownloadRequested;
        /// <summary>Menu "Playback" pada klik kanan (hanya tampil bila ada yang berlangganan, mis. Live window).</summary>
        public event Action<CamRef> PlaybackRequested;
        public void RaisePlayback(CamRef r) { if (PlaybackRequested != null && r != null) PlaybackRequested(r); }
        public event Action<ViewCell, PointF> CellImageClicked;
        public event Action RegisterLayoutRequested;
        public bool AllowRegisterLayout = true;
        public bool ReadOnlyMode;      // Live window: tidak ada menu playback

        public ScreenLayout Layout { get { return layout; } }
        public List<ViewCell> Cells { get { return cells; } }
        public bool PlaybackMode { get { return playbackMode; } }
        public int MaximizedIndex { get { return maximized; } }

        void OnDirStatus()
        {
            Ui.Post(this, delegate { foreach (ViewCell c in cells) c.RefreshRec(); });
        }

        public ViewGrid()
        {
            Dir.StatusChanged += OnDirStatus;
            BackColor = Asm.CellFrame;
            DoubleBuffered = true;
            menu = Asm.Menu();
            menu.Opening += OnMenuOpening;
            SetLayout(layout);
        }

        public ViewCell Selected { get { return selected >= 0 && selected < cells.Count ? cells[selected] : null; } }
        public int SelectedIndex { get { return selected; } }

        // ---------- tata letak ----------

        public void SetLayout(ScreenLayout l)
        {
            // simpan isi lama
            var old = new List<CamRef>();
            foreach (ViewCell c in cells) old.Add(c.Ref);
            maximized = -1;
            StopAll();
            foreach (ViewCell c in cells) { Controls.Remove(c); c.Dispose(); }
            cells.Clear();
            layout = l;
            for (int i = 0; i < l.Count; i++)
            {
                var c = new ViewCell();
                c.Index = i;
                c.SetNumber(i + 1);
                c.CellSelected += OnCellSelected;
                c.IndependentToggled += delegate(ViewCell vc) { if (CellIndependentToggled != null) CellIndependentToggled(vc); };
                c.CellDoubleClicked += OnCellDouble;
                c.CellDropped += OnCellDropped;
                c.ExternalDrop += OnExternalDrop;
                c.ImageClicked += delegate(ViewCell vc, PointF p) { if (CellImageClicked != null) CellImageClicked(vc, p); };
                c.FishReload += delegate(ViewCell vc) { if (vc.HasCamera) Assign(vc.Index, vc.NvrId, vc.Channel, false); };
                c.SetContextMenu(menu);
                cells.Add(c);
                Controls.Add(c);
            }
            DoLayout();
            selected = cells.Count > 0 ? 0 : -1;
            if (selected >= 0) cells[0].SetSelected(true);
            foreach (ViewCell sc in cells) sc.SetupFrame = setupMode;
            // pulihkan kamera ke area yang sama
            for (int i = 0; i < old.Count && i < cells.Count; i++)
                if (old[i] != null) Assign(i, old[i].NvrId, old[i].Channel, false);
            if (SelectionChanged != null) SelectionChanged();
            if (CamerasChanged != null) CamerasChanged();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            DoLayout();
        }

        void DoLayout()
        {
            if (cells.Count == 0) return;
            SuspendLayout();
            int W = Math.Max(1, ClientSize.Width - 2), H = Math.Max(1, ClientSize.Height - 2);   // 1 px tepi abu-abu di sekeliling
            for (int i = 0; i < cells.Count; i++)
            {
                ViewCell c = cells[i];
                if (maximized >= 0)
                {
                    c.Visible = (i == maximized);
                    if (i == maximized) c.Bounds = new Rectangle(1, 1, W, H);
                    continue;
                }
                Rectangle r = layout.Cells[i];
                int x0 = r.X * W / layout.Cols, x1 = (r.X + r.Width) * W / layout.Cols;
                int y0 = r.Y * H / layout.Rows, y1 = (r.Y + r.Height) * H / layout.Rows;
                c.Bounds = new Rectangle(x0 + 1, y0 + 1, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
                c.Visible = true;
            }
            ResumeLayout();
        }

        // ---------- pilih / drop ----------

        void OnCellSelected(ViewCell c)
        {
            Select(c.Index);
        }

        public void Select(int idx)
        {
            if (idx < 0 || idx >= cells.Count) return;
            if (selected >= 0 && selected < cells.Count) cells[selected].SetSelected(false);
            selected = idx;
            cells[idx].SetSelected(true);
            if (SelectionChanged != null) SelectionChanged();
        }

        void OnCellDouble(ViewCell c)
        {
            bool restoring = maximized >= 0;
            if (restoring) { maximized = -1; }
            else if (layout.Count > 1 && c.HasCamera) { maximized = c.Index; }
            else return;
            DoLayout();
            Select(c.Index);
            if (!playbackMode)
            {
                if (!restoring)
                {
                    // kamera lain di-pause (stream dihentikan) selama satu kamera dipilih
                    // RTSP langsung: stream lain hanya ditahan (tetap tersambung) sehingga kembali ke multiview tanpa reconnect
                    for (int i = 0; i < cells.Count; i++)
                        if (i != c.Index && !cells[i].Suspend()) cells[i].StopLive();
                    if (c.HasCamera && !c.UpgradeToMain())   // GPU: substream tetap tampil sampai stream utama siap
                    {
                        c.Stash();   // substream area ini ikut ditahan, area menampilkan stream utama
                        Assign(c.Index, c.NvrId, c.Channel, false);   // stream utama
                    }
                }
                else
                {
                    // kembali ke multiview: semua kamera jalan lagi (substream)
                    for (int i = 0; i < cells.Count; i++)
                        if (cells[i].HasCamera && !cells[i].Unstash() && !cells[i].Resume()) Assign(i, cells[i].NvrId, cells[i].Channel, false);
                }
            }
            if (MaximizedChanged != null) MaximizedChanged();
        }

        void OnCellDropped(ViewCell src, ViewCell dst)
        {
            CamRef a = src.Ref, b = dst.Ref;
            if (a == null) return;
            Assign(dst.Index, a.NvrId, a.Channel, false);
            if (b != null) Assign(src.Index, b.NvrId, b.Channel, false);
            else Unassign(src.Index);
            Select(dst.Index);
            if (CamerasChanged != null) CamerasChanged();
        }

        void OnExternalDrop(ViewCell dst, string data)
        {
            string[] p = data.Split(':');
            long nid; int ch;
            if (p.Length >= 3 && long.TryParse(p[1], out nid) && int.TryParse(p[2], out ch))
            {
                if (!AsmApp.Can(Perm.Live) && !playbackMode) return;
                Assign(dst.Index, nid, ch, true);
                Select(dst.Index);
            }
        }

        // ---------- isi kamera ----------

        int DecodeW()
        {
            AppSettings s = AppSettings.Current;
            if (!s.AutoDecodeWidth) return s.DecodeWidth;
            if (maximized >= 0 || layout.Count == 1) return 1280;
            if (layout.Count <= 4) return 960;
            if (layout.Count <= 9) return 640;
            if (layout.Count <= 16) return 480;
            return 320;
        }

        public event Action<int, long, int> CellAssigned;    // idx, nvr, ch (mode playback: dipakai Operation window)
        public event Action<int> CellUnassigned;

        /// <summary>Taruh kamera di area idx. Bila mode playback, hanya menandai (gambar dari PlaybackEngine).</summary>
        public void Assign(int idx, long nvrId, int channel, bool raise)
        {
            if (idx < 0 || idx >= cells.Count) return;
            NvrRecord nvr = Dir.Nvr(nvrId);
            if (nvr == null) return;
            // satu kamera tidak boleh dobel dalam satu tampilan (batasan NVR per UID)
            for (int i = 0; i < cells.Count; i++)
                if (i != idx && cells[i].NvrId == nvrId && cells[i].Channel == channel) Unassign(i);
            ViewCell c = cells[idx];
            if (playbackMode)
            {
                c.ShowPlaybackFor(nvrId, channel);
            }
            else if (maximized >= 0 && idx != maximized)
            {
                c.MarkCamera(nvr, channel);   // di-pause sampai kembali ke multiview
            }
            else
            {
                bool multi = layout.Count > 1 && maximized < 0 && AppSettings.Current.UseSubstreamMulti;
                int delay = 150 * (idx % 25);
                c.ShowLive(nvr, channel, multi, DecodeW(), delay);
            }
            if (CellAssigned != null) CellAssigned(idx, nvrId, channel);
            if (raise && CamerasChanged != null) CamerasChanged();
        }

        public void Unassign(int idx)
        {
            if (idx < 0 || idx >= cells.Count) return;
            cells[idx].ClearContent();
            if (CellUnassigned != null) CellUnassigned(idx);
            if (CamerasChanged != null) CamerasChanged();
        }

        public void ClearAll()
        {
            for (int i = 0; i < cells.Count; i++) { cells[i].ClearContent(); if (CellUnassigned != null) CellUnassigned(i); }
            if (CamerasChanged != null) CamerasChanged();
        }

        public void StopAll()
        {
            foreach (ViewCell c in cells) c.StopLive();
        }

        /// <summary>Isi area menurut urutan slot (null = kosong).</summary>
        public void LoadSlots(CamRef[] slots)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                CamRef r = slots != null && i < slots.Length ? slots[i] : null;
                if (r == null) { cells[i].ClearContent(); if (CellUnassigned != null) CellUnassigned(i); }
                else Assign(i, r.NvrId, r.Channel, false);
            }
            if (CamerasChanged != null) CamerasChanged();
        }

        public CamRef[] Slots()
        {
            var a = new CamRef[cells.Count];
            for (int i = 0; i < a.Length; i++) a[i] = cells[i].Ref;
            return a;
        }

        public int FirstEmpty()
        {
            for (int i = 0; i < cells.Count; i++) if (!cells[i].HasCamera) return i;
            return -1;
        }

        public bool Contains(long nvrId, int ch)
        {
            foreach (ViewCell c in cells) if (c.NvrId == nvrId && c.Channel == ch) return true;
            return false;
        }

        /// <summary>Ganti seluruh area antara mode live dan playback (tanpa mengubah penempatan kamera).</summary>
        public void SetPlaybackMode(bool pb)
        {
            if (playbackMode == pb) return;
            playbackMode = pb;
            CamRef[] slots = Slots();
            for (int i = 0; i < cells.Count; i++)
            {
                CamRef r = slots[i];
                cells[i].ClearContent();
                if (r != null) Assign(i, r.NvrId, r.Channel, false);
            }
        }

        // ---------- menu klik kanan ----------

        void OnMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            var oldItems = new ToolStripItem[menu.Items.Count];
            menu.Items.CopyTo(oldItems, 0);
            menu.Items.Clear();
            foreach (ToolStripItem oi in oldItems) { try { oi.Dispose(); } catch { } }
            ViewCell c = null;
            Control src = menu.SourceControl;
            while (src != null && c == null) { c = src as ViewCell; src = src.Parent; }
            if (c == null) c = Selected;
            if (c == null) { e.Cancel = true; return; }
            Select(c.Index);
            ViewCell cell = c;
            bool has = cell.HasCamera;
            ToolStripMenuItem it;
            it = Asm.Item(menu, "Snapshot", delegate
            {
                string p = Stills.Save(cell.CurrentImage, Dir.Title(cell.NvrId, cell.Channel));
                if (p != null) MessageBox.Show("Image saved:\n" + p, "Snapshot");
            });
            it.Enabled = has && cell.CurrentImage != null && AsmApp.Can(Perm.StillPrint);
            it = Asm.Item(menu, "Print", delegate { Stills.Print(cell.CurrentImage, Dir.Title(cell.NvrId, cell.Channel)); });
            it.Enabled = has && cell.CurrentImage != null && AsmApp.Can(Perm.StillPrint);
            if (PlaybackRequested != null && !playbackMode)
            {
                it = Asm.Item(menu, "Playback (5 minutes ago)", delegate { if (PlaybackRequested != null) PlaybackRequested(cell.Ref); });
                it.Enabled = has && AsmApp.Can(Perm.Playback);
            }
            if (QuickDownloadRequested != null)
            {
                it = Asm.Item(menu, "Quick export", delegate { QuickDownloadRequested(cell.Ref); });
                it.Enabled = has && AsmApp.Can(Perm.Download);
            }
            menu.Items.Add(new ToolStripSeparator());
            it = Asm.Item(menu, maximized >= 0 ? "Restore view item" : "Maximize view item", delegate { OnCellDouble(cell); });
            it.Enabled = has && (layout.Count > 1);
            if (has)
            {
                ToolStripMenuItem fe = new ToolStripMenuItem("Fisheye");
                string[] names = { "Off (round image)", "Panorama", "Quad (4 corners)", "Virtual PTZ (drag, wheel = zoom)", "Double panorama (2 x 180\u00B0)" };
                for (int k = 0; k < 5; k++)
                {
                    FishMode fm = (FishMode)k;
                    ToolStripMenuItem sub = Asm.Sub(fe, names[k], delegate { cell.SetFishMode(fm); });
                    sub.Checked = cell.FMode == fm && (fm == FishMode.Dual || !(cell.Fish != null && cell.Fish.CamStream));
                }
                if (cell.RawRotatable) Asm.Sub(fe, "Reset round image rotation", delegate { cell.ResetRawRotation(); });
                fe.DropDownItems.Add(new ToolStripSeparator());
                Asm.Sub(fe, "Lens calibration and stream source...", delegate
                {
                    using (var d = new FisheyeDialog(cell)) d.ShowDialog(FindForm());
                });
                menu.Items.Add(fe);
                Asm.StyleMenu(menu);
            }
            it = Asm.Item(menu, "Remove camera", delegate { Unassign(cell.Index); });
            it.Enabled = has;
            if (AllowRegisterLayout)
            {
                menu.Items.Add(new ToolStripSeparator());
                Asm.Item(menu, "Save view...", delegate { if (RegisterLayoutRequested != null) RegisterLayoutRequested(); });
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Dir.StatusChanged -= OnDirStatus; if (stateTimer != null) { stateTimer.Stop(); SaveState(); stateTimer.Dispose(); stateTimer = null; } StopAll(); menu.Opening -= OnMenuOpening; }
            base.Dispose(disposing);
        }
    }

    /// <summary>Bilah kecil di tengah atas layar penuh (pin, minimize, keluar); otomatis tersembunyi seperti bilah koneksi Remote Desktop.</summary>
    public class FullScreenBar : Control
    {
        public event Action ExitClicked;
        public event Action MinimizeClicked;
        public string Caption = "AMAN 300";
        readonly Control host;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        bool pinned, shown = true;
        int hotBtn = -1;
        DateTime leaveAt = DateTime.Now.AddSeconds(3);

        public FullScreenBar(Control host)
        {
            this.host = host;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            Tag = "nostyle";
            Size = new Size(Asm.S(300), Asm.S(32));
            Cursor = Cursors.Default;
            host.Resize += delegate { Place(); };
            host.HandleCreated += delegate { Place(); };
            timer.Interval = 120;
            timer.Tick += delegate { Tick(); };
            timer.Start();
            Place();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }

        void Place()
        {
            Left = (host.ClientSize.Width - Width) / 2;
            Top = shown ? 0 : -Height + Asm.S(3);
        }

        void Tick()
        {
            if (IsDisposed || !host.IsHandleCreated) return;
            Point c = host.PointToClient(Cursor.Position);
            bool nearTop = c.Y <= Asm.S(3) && c.X >= Left - Asm.S(40) && c.X <= Right + Asm.S(40);
            bool onBar = c.Y >= 0 && c.Y <= Height && c.X >= Left && c.X <= Right && shown;
            if (nearTop || onBar) leaveAt = DateTime.Now.AddSeconds(1.2);
            bool want = pinned || nearTop || onBar || DateTime.Now < leaveAt;
            if (want != shown) { shown = want; Place(); BringToFront(); }
        }

        Rectangle Btn(int i) { int w = Asm.S(40); return new Rectangle(Width - Asm.S(8) - (3 - i) * w, 0, w, Height); }

        int Hit(Point p) { for (int i = 0; i < 3; i++) if (Btn(i).Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != hotBtn) { hotBtn = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hotBtn = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (e.Button == MouseButtons.Left)
            {
                if (h == 0) { pinned = !pinned; Invalidate(); }
                else if (h == 1 && MinimizeClicked != null) MinimizeClicked();
                else if (h == 2 && ExitClicked != null) ExitClicked();
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Black);
            Rectangle r = new Rectangle(0, -Asm.S(10), Width - 1, Height + Asm.S(10) - 1);
            using (var gp = AsmUi.RoundRect(r, Asm.S(8)))
            {
                using (var b = new SolidBrush(Asm.Panel)) g.FillPath(b, gp);
                using (var p = new Pen(Asm.TabLine)) g.DrawPath(p, gp);
            }
            TextRenderer.DrawText(g, Caption, Asm.F(10.5f, false), new Rectangle(Asm.S(14), 0, Width - Asm.S(14) - 3 * Asm.S(40) - Asm.S(8), Height), Asm.Label,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            using (var p = new Pen(Asm.Text, 1.6f))
            {
                for (int i = 0; i < 3; i++)
                {
                    Rectangle b = Btn(i);
                    if (i == hotBtn) using (var hb = new SolidBrush(i == 2 ? Color.FromArgb(196, 43, 28) : Asm.BarHot)) g.FillRectangle(hb, b.X, 0, b.Width, Height - 1);
                    int cx = b.X + b.Width / 2, cy = Height / 2, d = Asm.S(6);
                    if (i == 0)
                    {
                        // pin: kepala + jarum; terisi bila terkunci
                        if (pinned) using (var br = new SolidBrush(Asm.Text)) g.FillEllipse(br, cx - d / 2, cy - d, d, d);
                        else g.DrawEllipse(p, cx - d / 2, cy - d, d, d);
                        g.DrawLine(p, cx, cy, cx, cy + d);
                    }
                    else if (i == 1) g.DrawLine(p, cx - d, cy + d / 2, cx + d, cy + d / 2);
                    else
                    {
                        g.DrawRectangle(p, cx - d, cy - d + Asm.S(3), 2 * d - Asm.S(3), 2 * d - Asm.S(3));
                        g.DrawLines(p, new[] { new Point(cx - d + Asm.S(3), cy - d + Asm.S(3)), new Point(cx - d + Asm.S(3), cy - d), new Point(cx + d, cy - d), new Point(cx + d, cy + d - Asm.S(3)), new Point(cx + d - Asm.S(3), cy + d - Asm.S(3)) });
                    }
                }
            }
        }
    }

    /// <summary>Jendela layar penuh yang menampung ViewGrid (menu "Full screen"); tutup dengan Esc.</summary>
    public class FullScreenForm : Form
    {
        readonly Control content;
        readonly Control oldParent;
        readonly int oldIndex;
        readonly DockStyle oldDock;
        public FullScreenForm(Control c)
        {
            content = c;
            oldParent = c.Parent;
            oldDock = c.Dock;
            oldIndex = oldParent.Controls.GetChildIndex(c);
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
            BackColor = Color.Black;
            KeyPreview = true;
            ShowInTaskbar = false;
            oldParent.Controls.Remove(c);
            c.Dock = DockStyle.Fill;
            Controls.Add(c);
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
            // bilah koneksi ala Remote Desktop: muncul di tengah atas saat mouse ke tepi atas
            var bar = new FullScreenBar(this);
            bar.ExitClicked += delegate { Close(); };
            bar.MinimizeClicked += delegate { WindowState = FormWindowState.Minimized; };
            Controls.Add(bar);
            bar.BringToFront();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Controls.Remove(content);
            content.Dock = oldDock;
            oldParent.Controls.Add(content);
            oldParent.Controls.SetChildIndex(content, Math.Min(oldIndex, oldParent.Controls.Count - 1));
            base.OnFormClosed(e);
        }
    }
}
