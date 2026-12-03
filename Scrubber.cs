using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace IproNvrTool
{
    public enum PbCommand { SkipBack, PrevFrame, Reverse, Pause, Play, NextFrame, SkipForward }

    /// <summary>Perintah dari bar playback (Scrubber) ke engine.</summary>
    public static class PbCommands
    {
        public static void Apply(PlaybackEngine e, PbCommand c, int skipSeconds)
        {
            switch (c)
            {
                case PbCommand.SkipBack: e.Skip(-skipSeconds); break;
                case PbCommand.PrevFrame: e.Step(false); break;
                case PbCommand.Reverse: e.Reverse(); break;
                case PbCommand.Pause: e.Pause(); break;
                case PbCommand.Play: e.Play(); break;
                case PbCommand.NextFrame: e.Step(true); break;
                case PbCommand.SkipForward: e.Skip(skipSeconds); break;
            }
        }

        /// <summary>Kecepatan pada tingkat shuttle 1..5; tingkat 6 = cepat maju / mundur oleh NVR.</summary>
        public static readonly double[] ShuttleSpeeds = { 0.5, 1, 2, 4, 8 };
        public const int ShuttleMax = 6;

        /// <summary>Shuttle: level &gt; 0 maju, &lt; 0 mundur, 0 = jeda.</summary>
        public static void Shuttle(PlaybackEngine e, int level)
        {
            if (level == 0) { e.Pause(); return; }
            bool forward = level > 0;
            int m = Math.Min(ShuttleMax, Math.Abs(level));
            if (m == ShuttleMax)
            {
                // FF / REW: tiap pengiriman ulang menaikkan STEP di NVR (maks. 8). Dipanggil saat masuk tingkat ini dan
                // diulang berkala selama shuttle ditahan di ujung.
                if (e.Mode == (forward ? "FF" : "REW") && e.FfStep >= 8) return;
                if (forward) e.FastForward(); else e.FastReverse();
                return;
            }
            e.SetSpeed(ShuttleSpeeds[m - 1]);
            if (forward) { if (e.Mode != "PLAY") e.Play(); }
            else if (e.Mode != "BPLAY") e.Reverse();
        }
    }

    /// <summary>Tombol PLAYBACK / LIVE di toolbar jendela live tambahan. Tombol mode yang aktif disorot.</summary>
    public class ModeButtons
    {
        public readonly AsmButton Playback, Live;
        bool playback;

        public ModeButtons(int height, Action toPlayback, Action toLive, bool compact = false)
        {
            Playback = Make("PLAYBACK", compact ? 66 : 92, height, "Playback (starts 5 minutes ago)", delegate { if (!playback) toPlayback(); });
            Live = Make("LIVE", compact ? 40 : 62, height, "Back to live", delegate { if (playback) toLive(); });
            if (compact) { Playback.Font = Live.Font = Asm.F(7.5f, true); Playback.IconPad = Live.IconPad = Asm.S(2); }
            Playback.Margin = new Padding(Asm.S(8), 0, 0, 0);
            Live.Margin = new Padding(Asm.S(1), 0, 0, 0);
            Live.Highlight = true;
        }

        static AsmButton Make(string label, int width, int height, string tip, EventHandler click)
        {
            var b = new AsmButton(AsmIcon.None, tip, click);
            b.Label = label;
            b.Font = Asm.F(9.5f, true);
            b.Size = new Size(Asm.S(width), height);
            return b;
        }

        public void SetState(bool isPlayback)
        {
            if (isPlayback == playback) return;
            playback = isPlayback;
            Playback.Highlight = isPlayback;
            Live.Highlight = !isPlayback;
            Playback.Invalidate();
            Live.Invalidate();
        }
    }

    /// <summary>Garis waktu playback gaya XProtect Smart Client di bawah area gambar: penanda biru tetap di tengah dengan tanggal
    /// dan jam; dua jalur rekaman (kamera terpilih dan semua kamera di view); satu baris kontrol (pilih rentang, kecepatan,
    /// gambar sebelumnya / berikutnya, putar mundur / maju, shuttle, urutan rekaman, rentang garis waktu); kolom Export di kanan.
    /// Seret = geser waktu, klik ganda = loncat, roda mouse = geser waktu, Ctrl + roda = zoom, klik kanan = menu.</summary>
    public class Scrubber : Control
    {
        static readonly int[] Spans = { 60, 300, 600, 1200, 1800, 3600, 10800, 21600, 43200, 86400 };   // detik yang terlihat
        static readonly int[] TickMajor = { 10, 60, 120, 300, 300, 600, 1800, 3600, 7200, 14400 };      // jarak label (detik)
        static readonly int[] TickMinor = { 2, 10, 30, 60, 60, 120, 300, 600, 1800, 3600 };
        static readonly string[] SpanText = { "1 minute", "5 minutes", "10 minutes", "20 minutes", "30 minutes", "1 hour", "3 hours", "6 hours", "12 hours", "24 hours" };
        static readonly double[] SpeedValues = { 0.25, 0.5, 1, 2, 4, 8, 16 };
        static readonly int[] SkipValues = { 10, 30, 60, 300, 600, 1800, 3600 };
        static readonly string[] SkipText = { "10 seconds", "30 seconds", "1 minute", "5 minutes", "10 minutes", "30 minutes", "1 hour" };

        static readonly Color Back = Color.FromArgb(14, 15, 16);
        static readonly Color RulerBack = Color.FromArgb(24, 26, 28);
        static readonly Color TrackBack = Color.FromArgb(46, 48, 50);
        static readonly Color RecColor = Color.FromArgb(200, 36, 22);
        static readonly Color Blue = Color.FromArgb(107, 174, 224);

        class Hit
        {
            public string Id;
            public Rectangle R;
            public string Tip;
            public bool On = true;
            public Action Act;
        }

        /// <summary>Letak semua bagian untuk lebar saat ini. Rectangle.Empty = disembunyikan (jendela sempit).</summary>
        class Lay
        {
            public int Tw;                  // lebar area garis waktu (kiri kolom Export)
            public Rectangle Sel, SelDlg, One, Speed, Prev, Rev, Shuttle, Pause, Play, Next, SkipB, SeqB, SeqF, SkipF, Span, SpanMinus, SpanPlus;
            public Rectangle SpeedMinus, SpeedPlus, Track1, Track2, Legend, Export, Quick;
            public int Div;                 // garis pemisah di antara tombol urutan
        }

        int spanIdx = 3;
        int skipIdx = 1;
        bool shown, playing;
        string mode = "STOP";
        double speed = 1;
        int step = 1;
        string camera = "";
        DateTime? pos;                  // posisi playback (waktu lokal) = waktu di bawah penanda tengah
        bool pressing, panned, pressOnTime;
        int pressX;
        DateTime pressPos, dragTime;
        DateTime? scrollTime;           // sedang digeser dengan roda mouse
        string sliderDrag = "";         // "speed", "span", "shuttle"
        int shuttleLevel, shuttlePending;
        float shuttlePos;               // -1..1
        bool shuttleUsed;
        double speedBeforeShuttle = 1;
        int holdUntil;                  // abaikan posisi lama dari engine sebentar setelah loncat
        DateTime? holdTarget;
        DateTime? selA, selB;           // rentang untuk ekspor
        int dragHandle;                 // 0 tidak ada, 1 = awal, 2 = akhir
        DateTime menuTime;
        string hotId = "", downId = "";
        bool seeking, seekForward;
        DateTime seekFrom;
        // bookmark kamera terpilih
        List<BookmarkRec> marks = new List<BookmarkRec>();
        long markNvr; int markCh;
        public IList<BookmarkRec> Bookmarks { get { return marks; } }
        public event Action BookmarksChanged;

        int seekStarted, jumpedAt;
        DateTime? jumpedTo;             // hasil lompatan urutan terakhir
        string notice = "";
        int noticeUntil;
        readonly ContextMenuStrip menu, speedMenu, skipMenu, legendMenu;
        ToolStripMenuItem miAddMark, miPrevMark, miNextMark, miMarks;
        readonly ToolTip tips = new ToolTip();
        readonly Timer scrollTimer = new Timer();
        readonly Timer shuttleTimer = new Timer();
        readonly Timer repeatTimer = new Timer();     // shuttle ditahan di ujung: FF / REW makin cepat
        readonly Timer seekTimer = new Timer();
        readonly RecordingTrack rec;    // blok merah = periode yang ada rekamannya

        /// <summary>Loncat ke waktu lokal ini.</summary>
        public event Action<DateTime> Seek;
        /// <summary>Tombol Export: rentang terpilih (waktu lokal awal, akhir).</summary>
        public event Action<DateTime, DateTime> ExportRange;
        /// <summary>Rentang terpilih berubah (panel Export ikut diperbarui).</summary>
        public event Action<DateTime, DateTime> RangeChanged;
        public event Action QuickExport;
        public event Action<PbCommand> Command;
        public event Action<double> SpeedChosen;
        /// <summary>Tingkat shuttle (-6..6, 0 = dilepas / jeda).</summary>
        public event Action<int> ShuttleChanged;

        public bool Dragging { get { return (pressing && panned) || dragHandle != 0 || scrollTime.HasValue; } }

        /// <summary>Lama lompatan tombol skip (detik).</summary>
        public int SkipSeconds { get { return SkipValues[skipIdx]; } }

        public Scrubber()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = Asm.S(134);
            Visible = false;
            Dock = DockStyle.Bottom;
            BackColor = Back;
            Tag = "nostyle";
            TabStop = false;
            rec = new RecordingTrack(RecordingChanged);

            skipMenu = Asm.Menu();
            AddSkipItems(skipMenu.Items);
            Asm.StyleMenu(skipMenu);

            menu = Asm.Menu();
            Asm.Item(menu, "Go to date/time...", delegate { GoTo(); });
            menu.Items.Add(new ToolStripSeparator());
            Asm.Item(menu, "Set range start here", delegate { SetSel(true); });
            Asm.Item(menu, "Set range end here", delegate { SetSel(false); });
            Asm.Item(menu, "Export selected range...", delegate { DoExport(); });
            Asm.Item(menu, "Clear range", delegate { ClearSel(); });
            menu.Items.Add(new ToolStripSeparator());
            miAddMark = Asm.Item(menu, "Add bookmark here...", delegate { AddBookmark(menuTime); });
            miPrevMark = Asm.Item(menu, "Previous bookmark", delegate { GoBookmark(false); });
            miNextMark = Asm.Item(menu, "Next bookmark", delegate { GoBookmark(true); });
            miMarks = Asm.Item(menu, "Bookmarks...", delegate { ManageBookmarks(); });
            menu.Opening += delegate
            {
                bool cam = markNvr > 0;
                miAddMark.Enabled = cam; miMarks.Enabled = cam;
                miPrevMark.Enabled = cam && marks.Count > 0; miNextMark.Enabled = cam && marks.Count > 0;
            };
            menu.Items.Add(new ToolStripSeparator());
            var skip = Asm.Item(menu, "Skip time", null);
            AddSkipItems(skip.DropDownItems);
            var zoom = Asm.Item(menu, "Time span", null);
            for (int i = 0; i < Spans.Length; i++)
            {
                int k = i;
                Asm.Sub(zoom, SpanText[i], delegate { SetSpan(k); });
            }
            Asm.StyleMenu(menu);

            speedMenu = Asm.Menu();
            foreach (double v0 in SpeedValues)
            {
                double v = v0;
                var it = Asm.Item(speedMenu, SpeedText(v), delegate { ChooseSpeed(v); });
                it.Tag = v;
            }
            Asm.StyleMenu(speedMenu);

            legendMenu = Asm.Menu();
            AddLegend(RecColor, "Recording (recording periods are shown for i-PRO NVRs)");
            AddLegend(TrackBack, "No recording, or not loaded yet");
            AddLegend(Blue, "Playback time");
            AddLegend(Color.White, "Selected time range");
            Asm.StyleMenu(legendMenu);

            scrollTimer.Interval = 350;
            scrollTimer.Tick += delegate
            {
                scrollTimer.Stop();
                if (!scrollTime.HasValue) return;
                DateTime t = scrollTime.Value;
                scrollTime = null;
                JumpTo(t);
            };
            shuttleTimer.Interval = 150;     // kirim perintah hanya bila tingkat shuttle bertahan sebentar
            shuttleTimer.Tick += delegate { shuttleTimer.Stop(); ApplyShuttle(); };
            repeatTimer.Interval = 2000;
            repeatTimer.Tick += delegate
            {
                Action<int> h = ShuttleChanged;
                if (sliderDrag == "shuttle" && Math.Abs(shuttleLevel) == PbCommands.ShuttleMax && h != null) h(shuttleLevel);
                else repeatTimer.Stop();
            };
            seekTimer.Interval = 200;
            seekTimer.Tick += delegate { CheckSeek(); };
        }

        void AddSkipItems(ToolStripItemCollection items)
        {
            for (int i = 0; i < SkipValues.Length; i++)
            {
                int k = i;
                var it = new ToolStripMenuItem("Skip " + SkipText[i]);
                it.Tag = "skip" + i;
                it.Checked = i == skipIdx;
                it.Click += delegate
                {
                    skipIdx = k;
                    CheckSkipItems(skipMenu.Items);
                    foreach (ToolStripItem m in menu.Items)
                    {
                        var sub = m as ToolStripMenuItem;
                        if (sub != null) CheckSkipItems(sub.DropDownItems);
                    }
                    Invalidate();
                };
                items.Add(it);
            }
        }

        void CheckSkipItems(ToolStripItemCollection items)
        {
            foreach (ToolStripItem m in items)
            {
                var it = m as ToolStripMenuItem;
                if (it != null && it.Tag is string && ((string)it.Tag).StartsWith("skip", StringComparison.Ordinal))
                    it.Checked = (string)it.Tag == "skip" + skipIdx;
            }
        }

        void AddLegend(Color c, string text)
        {
            var bmp = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(bmp))
            using (var b = new SolidBrush(c)) g.FillRectangle(b, 2, 4, 12, 8);
            var it = Asm.Item(legendMenu, text, null);
            it.Image = bmp;
        }

        // ---------- keadaan dari luar ----------

        /// <summary>Dipanggil berkala oleh tampilan: apakah garis waktu ditampilkan, apakah ada yang sedang diputar, mode engine,
        /// kecepatan, dan STEP FF/REW.</summary>
        public void SetState(bool show, bool isPlaying, string engineMode, double engineSpeed, int ffStep)
        {
            engineMode = engineMode ?? "STOP";
            if (show == shown && isPlaying == playing && engineMode == mode && engineSpeed == speed && ffStep == step) return;
            if (show != shown)
            {
                shown = show;
                Visible = show;
                ResetInput();
                if (!show) { pos = null; holdTarget = null; selA = selB = null; camera = ""; rec.SetCameras(null, null); }
            }
            playing = isPlaying; mode = engineMode; speed = engineSpeed; step = ffStep;
            Invalidate();
        }

        void ResetInput()
        {
            pressing = panned = false;
            scrollTime = null; scrollTimer.Stop();
            shuttleTimer.Stop(); repeatTimer.Stop(); shuttleLevel = shuttlePending = 0; shuttlePos = 0; shuttleUsed = false;
            sliderDrag = ""; dragHandle = 0; downId = "";
            seeking = false; seekTimer.Stop(); jumpedTo = null; rec.CancelSeek();
        }

        /// <summary>Kamera yang periode rekamannya ditampilkan: area terpilih (jalur atas) dan semua kamera di view (jalur bawah).</summary>
        public void SetCameras(ViewGrid grid)
        {
            if (!shown) return;
            RecCamera one = null;
            var all = new List<RecCamera>();
            string name = "";
            if (grid != null)
            {
                ViewCell sel = grid.Selected;
                if (sel != null && sel.HasCamera)
                {
                    name = Dir.Title(sel.NvrId, sel.Channel);
                    one = new RecCamera(Dir.Nvr(sel.NvrId), sel.Channel);
                }
                foreach (ViewCell c in grid.Cells)
                    if (c.HasCamera) all.Add(new RecCamera(Dir.Nvr(c.NvrId), c.Channel));
            }
            bool nameChanged = name != camera;
            camera = name;
            if (grid != null && grid.Selected != null && grid.Selected.HasCamera) LoadMarks(grid.Selected.NvrId, grid.Selected.Channel);
            else LoadMarks(0, 0);
            if (nameChanged && seeking) { seeking = false; seekTimer.Stop(); rec.CancelSeek(); }
            if (rec.SetCameras(one, all) || nameChanged) Invalidate();
        }

        void LoadMarks(long nvrId, int channel)
        {
            if (nvrId == markNvr && channel == markCh) return;        // tidak berubah
            markNvr = nvrId; markCh = channel;
            try { marks = nvrId > 0 ? AsmDb.ListBookmarks(nvrId, channel) : new List<BookmarkRec>(); }
            catch (Exception ex) { Log.Write("Bookmark: " + ex.Message); marks = new List<BookmarkRec>(); }
            Invalidate();
            Action h = BookmarksChanged; if (h != null) h();
        }

        void ReloadMarks() { long n = markNvr; int c = markCh; markNvr = -1; LoadMarks(n, c); }

        /// <summary>Tambah bookmark pada waktu (lokal) untuk kamera terpilih.</summary>
        public bool AddBookmark(DateTime local)
        {
            if (markNvr <= 0) return false;
            string name = Ui.Ask("Add bookmark", "Bookmark name:", "Bookmark " + local.ToString("HH:mm:ss"));
            if (name == null) return false;
            try { AsmDb.AddBookmark(markNvr, markCh, local.ToUniversalTime(), name.Trim()); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Bookmark"); return false; }
            ReloadMarks();
            return true;
        }

        /// <summary>Loncat ke bookmark berikutnya/sebelumnya dari waktu pada penanda biru.</summary>
        public bool GoBookmark(bool forward)
        {
            DateTime c = Center.ToUniversalTime();
            BookmarkRec pick = null;
            foreach (BookmarkRec m in marks)
            {
                if (forward && m.Utc > c.AddSeconds(1) && (pick == null || m.Utc < pick.Utc)) pick = m;
                if (!forward && m.Utc < c.AddSeconds(-10) && (pick == null || m.Utc > pick.Utc)) pick = m;   // 10 dtk: playback masih berjalan setelah loncat
            }
            if (pick == null) return false;
            JumpTo(pick.Utc.ToLocalTime());
            return true;
        }

        void ManageBookmarks()
        {
            using (var f = new Form())
            {
                f.Text = "Bookmarks - " + camera;
                f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MinimizeBox = false; f.MaximizeBox = false; f.ShowInTaskbar = false;
                f.ClientSize = new Size(Asm.S(520), Asm.S(300));
                f.BackColor = Asm.Panel; f.ForeColor = Asm.Text;
                var lv = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, Dock = DockStyle.Top, Height = Asm.S(240), BackColor = Asm.Panel2, ForeColor = Asm.Text };
                lv.Columns.Add("Time", Asm.S(170)); lv.Columns.Add("Name", Asm.S(320));
                Action fill = delegate
                {
                    lv.Items.Clear();
                    foreach (BookmarkRec m in marks)
                    {
                        var it = new ListViewItem(m.Utc.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss"));
                        it.SubItems.Add(m.Name); it.Tag = m;
                        lv.Items.Add(it);
                    }
                };
                fill();
                var go = new Button { Text = "Go to", Left = Asm.S(10), Top = Asm.S(252), Width = Asm.S(90), Height = Asm.S(32) };
                var ren = new Button { Text = "Rename", Left = Asm.S(106), Top = Asm.S(252), Width = Asm.S(90), Height = Asm.S(32) };
                var del = new Button { Text = "Delete", Left = Asm.S(202), Top = Asm.S(252), Width = Asm.S(90), Height = Asm.S(32) };
                var close = new Button { Text = "Close", Left = Asm.S(420), Top = Asm.S(252), Width = Asm.S(90), Height = Asm.S(32), DialogResult = DialogResult.Cancel };
                Func<BookmarkRec> cur = delegate { return lv.SelectedItems.Count == 0 ? null : (BookmarkRec)lv.SelectedItems[0].Tag; };
                go.Click += delegate { BookmarkRec m = cur(); if (m != null) { JumpTo(m.Utc.ToLocalTime()); f.Close(); } };
                lv.DoubleClick += delegate { BookmarkRec m = cur(); if (m != null) { JumpTo(m.Utc.ToLocalTime()); f.Close(); } };
                ren.Click += delegate
                {
                    BookmarkRec m = cur(); if (m == null) return;
                    string n = Ui.Ask("Rename bookmark", "Bookmark name:", m.Name);
                    if (n == null) return;
                    AsmDb.RenameBookmark(m.Id, n.Trim()); ReloadMarks(); fill();
                };
                del.Click += delegate
                {
                    BookmarkRec m = cur(); if (m == null) return;
                    if (MessageBox.Show("Delete bookmark \"" + m.Name + "\"?", "Bookmark", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    AsmDb.DeleteBookmark(m.Id); ReloadMarks(); fill();
                };
                f.Controls.Add(lv); f.Controls.Add(go); f.Controls.Add(ren); f.Controls.Add(del); f.Controls.Add(close);
                f.CancelButton = close;
                f.ShowDialog(FindForm());
            }
        }

        void RecordingChanged()
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)delegate { Invalidate(); }); }
            catch (InvalidOperationException) { }    // jendela sedang ditutup
        }

        /// <summary>Posisi playback terkini; diabaikan saat diseret atau sesaat setelah loncat. force = posisi tujuan loncat.</summary>
        public void SetPosition(DateTime local, bool force)
        {
            if (Dragging) return;
            if (force) Hold(local);
            else if (holdTarget.HasValue && unchecked(Environment.TickCount - holdUntil) < 0
                && Math.Abs((local - holdTarget.Value).TotalSeconds) > 10) return;   // masih posisi lama
            else holdTarget = null;
            if (pos == local) return;
            pos = local;
            Invalidate();
        }

        void Hold(DateTime target)
        {
            holdTarget = target;
            holdUntil = unchecked(Environment.TickCount + 4000);
        }

        // ---------- geometri ----------

        Lay Geometry()
        {
            var l = new Lay();
            int colW = Width >= Asm.S(640) ? Asm.S(146) : Asm.S(106);
            l.Tw = Math.Max(Asm.S(200), Width - colW);
            l.Track1 = new Rectangle(0, Asm.S(43), l.Tw, Asm.S(14));
            l.Track2 = new Rectangle(0, Asm.S(60), l.Tw, Asm.S(14));
            l.Legend = new Rectangle(l.Tw - Asm.S(18), l.Track1.Top, Asm.S(18), l.Track2.Bottom - l.Track1.Top);
            int bw = Width - l.Tw - Asm.S(20);
            l.Export = new Rectangle(l.Tw + Asm.S(10), Asm.S(10), bw, Asm.S(30));
            l.Quick = new Rectangle(l.Tw + Asm.S(10), Asm.S(48), bw, Asm.S(30));

            int y = Asm.S(80), h = Asm.S(30);
            l.Sel = new Rectangle(Asm.S(8), y, Asm.S(28), h);
            l.SelDlg = new Rectangle(Asm.S(40), y, Asm.S(28), h);
            int leftEnd = Asm.S(76);

            // jendela sempit: slider diperpendek, lalu slider kecepatan, tombol skip, dan slider rentang disembunyikan
            int spdW = 0, shW = 0, spanW = 0, group = 0, leftPart = 0;
            bool skip = true;
            for (int level = 0; level < 5; level++)
            {
                spdW = level == 0 ? Asm.S(120) : level == 1 ? Asm.S(84) : 0;
                shW = level == 0 ? Asm.S(130) : level < 3 ? Asm.S(90) : Asm.S(60);
                spanW = level == 0 ? Asm.S(130) : level < 3 ? Asm.S(96) : level == 3 ? Asm.S(52) : 0;
                skip = level < 3;
                leftPart = Asm.S(30) + Asm.S(4) + (spdW > 0 ? spdW + Asm.S(6) : 0) + Asm.S(26) + Asm.S(30);
                int rightPart = Asm.S(30) + Asm.S(30) + Asm.S(26) + Asm.S(8) + 2 * Asm.S(26) + Asm.S(8) + (skip ? 2 * Asm.S(26) : 0);
                group = leftPart + shW + rightPart;
                if (leftEnd + group + Asm.S(8) + spanW + Asm.S(8) <= l.Tw) break;
            }
            l.Span = new Rectangle(l.Tw - Asm.S(8) - spanW, y, spanW, h);
            int x = l.Tw / 2 - shW / 2 - leftPart;                  // shuttle tepat di bawah penanda waktu
            x = Math.Max(leftEnd, Math.Min(x, l.Span.Left - Asm.S(8) - group));
            Func<int, Rectangle> take = delegate(int w) { var r = new Rectangle(x, y, w, h); x += w; return r; };
            l.One = take(Asm.S(30)); x += Asm.S(4);
            if (spdW > 0) { l.Speed = take(spdW); x += Asm.S(6); }
            l.Prev = take(Asm.S(26));
            l.Rev = take(Asm.S(30));
            l.Shuttle = take(shW);
            l.Pause = take(Asm.S(30));
            l.Play = take(Asm.S(30));
            l.Next = take(Asm.S(26)); x += Asm.S(8);
            if (skip) l.SkipB = take(Asm.S(26));
            l.SeqB = take(Asm.S(26));
            l.Div = x + Asm.S(4); x += Asm.S(8);
            l.SeqF = take(Asm.S(26));
            if (skip) l.SkipF = take(Asm.S(26));

            int end = Asm.S(22);
            if (l.Speed.Width > 0)
            {
                l.SpeedMinus = new Rectangle(l.Speed.Left, y, end, h);
                l.SpeedPlus = new Rectangle(l.Speed.Right - end, y, end, h);
            }
            l.SpanMinus = new Rectangle(l.Span.Left, y, Math.Min(end, spanW / 2), h);
            l.SpanPlus = new Rectangle(l.Span.Right - l.SpanMinus.Width, y, l.SpanMinus.Width, h);
            return l;
        }

        /// <summary>Jalur geser tombol bundar di dalam slider.</summary>
        static Rectangle Rail(Rectangle slider, Rectangle minus)
        {
            int pad = minus.Width + Asm.S(8);
            return new Rectangle(slider.Left + pad, slider.Top, Math.Max(0, slider.Width - 2 * pad), slider.Height);
        }

        static int Middle(Lay l) { return l.Tw / 2; }

        double SecondsPerPixel { get { return (double)Spans[spanIdx] / Math.Max(1, Geometry().Tw); } }

        DateTime Center
        {
            get
            {
                if (scrollTime.HasValue) return scrollTime.Value;
                if (pressing && panned) return dragTime;
                return pos ?? DateTime.Now;
            }
        }

        int XOf(DateTime t, int tw, double spp)
        {
            double x = tw / 2 + (t - Center).TotalSeconds / spp;
            return (int)Math.Max(-10000, Math.Min(10000, x));
        }

        DateTime TimeAt(int x)
        {
            Lay l = Geometry();
            return Center.AddSeconds((x - Middle(l)) * SecondsPerPixel);
        }

        static DateTime NotFuture(DateTime t) { DateTime now = DateTime.Now; return t > now ? now : t; }

        // ---------- tombol ----------

        List<Hit> Hits(Lay l)
        {
            var list = new List<Hit>();
            Action<string, Rectangle, string, bool, Action> add = delegate(string id, Rectangle r, string tip, bool on, Action act)
            {
                if (r.Width <= 0) return;
                var h = new Hit(); h.Id = id; h.R = r; h.Tip = tip; h.On = on; h.Act = act; list.Add(h);
            };
            if (!shown) return list;

            bool revPause = playing && (mode == "BPLAY" || mode == "REW");
            bool playPause = playing && (mode == "PLAY" || mode == "FF");
            bool seq = rec.HasSelected;
            string noSeq = "Recording sequences are available for i-PRO NVRs only";
            string skipText = SkipText[skipIdx];

            add("sel", l.Sel, "Time selection mode", true, delegate { ToggleSel(); });
            add("seldlg", l.SelDlg, "Set start/end time", true, delegate { SelDialog(); });
            add("one", l.One, l.Speed.Width > 0 ? "Normal speed (1x)" : "Playback speed", true, delegate
            {
                if (l.Speed.Width > 0) ChooseSpeed(1);
                else ShowSpeedMenu(l.One);
            });
            add("spdminus", l.SpeedMinus, "Slower", true, delegate { StepSpeed(-1); });
            add("spdplus", l.SpeedPlus, "Faster", true, delegate { StepSpeed(1); });
            add("prevf", l.Prev, "Previous image", playing, delegate { Send(PbCommand.PrevFrame); });
            add("rev", l.Rev, "Play backward", playing, delegate { Send(PbCommand.Reverse); });
            add("pausebtn", l.Pause, "Pause", playing, delegate { Send(PbCommand.Pause); });
            add("play", l.Play, "Play forward", true, delegate
            {
                if (!playing) JumpTo(Center);           // belum memutar: mulai dari waktu pada penanda
                else Send(PbCommand.Play);
            });
            add("nextf", l.Next, "Next image", playing, delegate { Send(PbCommand.NextFrame); });
            add("skipb", l.SkipB, "Back " + skipText + " (right-click to change)", playing, delegate { Send(PbCommand.SkipBack); });
            add("seqb", l.SeqB, seq ? "Previous sequence" : noSeq, seq, delegate { StartSeek(false); });
            add("seqf", l.SeqF, seq ? "Next sequence" : noSeq, seq, delegate { StartSeek(true); });
            add("skipf", l.SkipF, "Forward " + skipText + " (right-click to change)", playing, delegate { Send(PbCommand.SkipForward); });
            add("zout", l.SpanMinus, "Longer time span", true, delegate { SetSpan(spanIdx + 1); });
            add("zin", l.SpanPlus, "Shorter time span", true, delegate { SetSpan(spanIdx - 1); });
            add("legend", l.Legend, "Legend", true, delegate { legendMenu.Show(this, new Point(l.Legend.Right, l.Legend.Top), ToolStripDropDownDirection.AboveLeft); });
            add("export", l.Export, "Export the selected time range", true, delegate { DoExport(); });
            add("quick", l.Quick, "Export a few minutes around the playback time", playing, delegate { Action h = QuickExport; if (h != null) h(); });
            add("time", TimeBox(l), "Go to date / time", true, delegate { GoTo(); });
            return list;
        }

        Rectangle TimeBox(Lay l) { return new Rectangle(Middle(l) - Asm.S(96), Asm.S(11), Asm.S(228), Asm.S(26)); }

        Hit HitAt(Point p)
        {
            foreach (Hit h in Hits(Geometry())) if (h.R.Contains(p)) return h;
            return null;
        }

        // ---------- aksi ----------

        void Send(PbCommand c) { Action<PbCommand> h = Command; if (h != null) h(c); }

        void ChooseSpeed(double v)
        {
            speed = v;
            Invalidate();
            Action<double> h = SpeedChosen;
            if (h != null) h(v);
        }

        static int SpeedIndex(double v)
        {
            int best = 2;
            for (int i = 0; i < SpeedValues.Length; i++)
                if (Math.Abs(SpeedValues[i] - v) < Math.Abs(SpeedValues[best] - v)) best = i;
            return best;
        }

        void StepSpeed(int d)
        {
            if (mode == "FF" || mode == "REW") return;   // kecepatan FF/REW diatur NVR (STEP)
            ChooseSpeed(SpeedValues[Math.Max(0, Math.Min(SpeedValues.Length - 1, SpeedIndex(speed) + d))]);
        }

        void ShowSpeedMenu(Rectangle r)
        {
            if (mode == "FF" || mode == "REW") return;
            foreach (ToolStripMenuItem it in speedMenu.Items) it.Checked = (double)it.Tag == speed;
            speedMenu.Show(this, new Point(r.Left, r.Top), ToolStripDropDownDirection.AboveRight);
        }

        void SetSpan(int idx)
        {
            spanIdx = Math.Max(0, Math.Min(Spans.Length - 1, idx));
            Invalidate();
        }

        void SliderTo(string which, int x)
        {
            Lay l = Geometry();
            Rectangle rail = which == "speed" ? Rail(l.Speed, l.SpeedMinus) : Rail(l.Span, l.SpanMinus);
            if (rail.Width <= 0) return;
            double f = Math.Max(0, Math.Min(1, (double)(x - rail.Left) / rail.Width));
            if (which == "speed")
            {
                if (mode == "FF" || mode == "REW") return;
                double v = SpeedValues[(int)Math.Round(f * (SpeedValues.Length - 1))];
                if (v != speed) ChooseSpeed(v);
            }
            else SetSpan((int)Math.Round(f * (Spans.Length - 1)));        // kanan = rentang lebih panjang
        }

        // ---------- shuttle ----------

        static int ShuttleLevelOf(float f)
        {
            float a = Math.Abs(f);
            if (a < 0.08f) return 0;
            int m = 1 + (int)((a - 0.08f) / 0.92f * PbCommands.ShuttleMax);
            return Math.Sign(f) * Math.Min(PbCommands.ShuttleMax, m);
        }

        void ShuttleTo(int x)
        {
            Rectangle r = Geometry().Shuttle;
            float half = Math.Max(1, r.Width / 2f - Asm.S(8));
            shuttlePos = Math.Max(-1, Math.Min(1, (x - (r.Left + r.Width / 2f)) / half));
            int level = ShuttleLevelOf(shuttlePos);
            if (level != shuttlePending)
            {
                shuttlePending = level;
                shuttleTimer.Stop();
                shuttleTimer.Start();
            }
            Invalidate();
        }

        void ApplyShuttle()
        {
            if (shuttlePending == shuttleLevel) return;
            shuttleLevel = shuttlePending;
            shuttleUsed = true;
            repeatTimer.Stop();
            if (Math.Abs(shuttleLevel) == PbCommands.ShuttleMax) repeatTimer.Start();
            Action<int> h = ShuttleChanged;
            if (h != null) h(shuttleLevel);
            Invalidate();
        }

        /// <summary>Shuttle dilepas: kembali ke tengah, jeda, dan kecepatan seperti sebelum shuttle dipakai.</summary>
        void ReleaseShuttle()
        {
            shuttleTimer.Stop();
            repeatTimer.Stop();
            bool used = shuttleUsed, atRest = shuttleLevel == 0;
            shuttleLevel = shuttlePending = 0;
            shuttlePos = 0;
            shuttleUsed = false;
            Invalidate();
            if (!used) return;
            Action<int> h = ShuttleChanged;
            if (h != null && !atRest) h(0);
            ChooseSpeed(speedBeforeShuttle);
        }

        // ---------- loncat / urutan rekaman ----------

        void JumpTo(DateTime t)
        {
            jumpedTo = null;
            t = NotFuture(t);
            Hold(t);
            pos = t;
            Invalidate();
            Action<DateTime> h = Seek;
            if (h != null) h(t);
        }

        void StartSeek(bool forward)
        {
            rec.CancelSeek();
            seeking = true;
            seekForward = forward;
            // klik "sebelumnya" berturut-turut: mundur satu urutan lagi, walaupun gambar sudah berjalan beberapa detik
            seekFrom = !forward && jumpedTo.HasValue && unchecked(Environment.TickCount - jumpedAt) < 5000 ? jumpedTo.Value : Center;
            seekStarted = Environment.TickCount;
            notice = "";
            CheckSeek();
            if (seeking) seekTimer.Start();
            Invalidate();
        }

        void CheckSeek()
        {
            if (!seeking) { seekTimer.Stop(); return; }
            DateTime t;
            SeekState s = rec.FindSequence(seekFrom, seekForward, out t);
            if (s == SeekState.Pending && unchecked(Environment.TickCount - seekStarted) < 60000) return;
            seeking = false;
            seekTimer.Stop();
            rec.CancelSeek();
            if (s == SeekState.Found) { JumpTo(t); jumpedTo = t; jumpedAt = Environment.TickCount; return; }
            Notice(s == SeekState.None ? (seekForward ? "No later recording" : "No earlier recording") : "Search failed");
        }

        void Notice(string text)
        {
            notice = text;
            noticeUntil = unchecked(Environment.TickCount + 4000);
            Invalidate();
        }

        // ---------- rentang ----------

        bool Range(out DateTime a, out DateTime b)
        {
            a = b = DateTime.MinValue;
            if (!selA.HasValue || !selB.HasValue) return false;
            a = selA.Value < selB.Value ? selA.Value : selB.Value;
            b = selA.Value < selB.Value ? selB.Value : selA.Value;
            return true;
        }

        void RaiseRange()
        {
            DateTime a, b;
            Action<DateTime, DateTime> h = RangeChanged;
            if (h != null && Range(out a, out b)) h(a, b);
        }

        void DefaultSel()
        {
            double q = Spans[spanIdx] * 0.15;
            selA = Center.AddSeconds(-q);
            selB = NotFuture(Center.AddSeconds(q));
        }

        void ToggleSel()
        {
            if (selA.HasValue) { ClearSel(); return; }
            DefaultSel();
            Invalidate();
            RaiseRange();
        }

        void ClearSel() { selA = selB = null; Invalidate(); }

        void SetSel(bool start)
        {
            DateTime t = NotFuture(menuTime);
            if (start) { selA = t; if (!selB.HasValue || selB.Value <= t) selB = NotFuture(t.AddMinutes(5)); }
            else { selB = t; if (!selA.HasValue || selA.Value >= t) selA = t.AddMinutes(-5); }
            Invalidate();
            RaiseRange();
        }

        /// <summary>Tombol Export: bila belum ada rentang, buat dulu di sekitar waktu penanda; panel Export diisi dengan rentang itu.</summary>
        void DoExport()
        {
            if (!selA.HasValue || !selB.HasValue) { DefaultSel(); Invalidate(); }
            DateTime a, b;
            Action<DateTime, DateTime> h = ExportRange;
            if (h != null && Range(out a, out b)) h(a, b);
        }

        static DateTimePicker Picker(Form f, int top, DateTime value)
        {
            var dt = new DateTimePicker();
            dt.Format = DateTimePickerFormat.Custom; dt.CustomFormat = "yyyy/MM/dd  HH:mm:ss";
            dt.Left = Asm.S(80); dt.Top = top; dt.Width = Asm.S(240);
            try { dt.Value = value; } catch { }
            f.Controls.Add(dt);
            return dt;
        }

        static Form Dialog(string title, int height, string okText)
        {
            var f = new Form();
            f.Text = title; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent;
            f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false; f.ClientSize = new Size(Asm.S(340), height);
            f.BackColor = Asm.Panel; f.ForeColor = Asm.Text;
            var ok = new Button(); ok.Text = okText; ok.DialogResult = DialogResult.OK; ok.SetBounds(Asm.S(160), height - Asm.S(44), Asm.S(76), Asm.S(30));
            var cancel = new Button(); cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(Asm.S(244), height - Asm.S(44), Asm.S(76), Asm.S(30));
            Asm.FlatButton(ok); Asm.FlatButton(cancel);
            f.Controls.Add(ok); f.Controls.Add(cancel);
            f.AcceptButton = ok; f.CancelButton = cancel;
            return f;
        }

        /// <summary>Dialog "Go to": pilih tanggal dan jam lalu loncat ke sana.</summary>
        void GoTo()
        {
            DateTime to;
            using (Form f = Dialog("Go to", Asm.S(110), "Go"))
            {
                DateTimePicker dt = Picker(f, Asm.S(18), pos ?? DateTime.Now);
                if (f.ShowDialog(FindForm()) != DialogResult.OK) return;
                to = dt.Value;
            }
            JumpTo(to);
        }

        void SelDialog()
        {
            using (Form f = Dialog("Set start/end time", Asm.S(150), "OK"))
            {
                var la = new Label(); la.Text = "Start"; la.SetBounds(Asm.S(14), Asm.S(20), Asm.S(60), Asm.S(22)); f.Controls.Add(la);
                var lb = new Label(); lb.Text = "End"; lb.SetBounds(Asm.S(14), Asm.S(58), Asm.S(60), Asm.S(22)); f.Controls.Add(lb);
                DateTimePicker a = Picker(f, Asm.S(18), selA ?? Center.AddMinutes(-1));
                DateTimePicker b = Picker(f, Asm.S(56), selB ?? Center);
                if (f.ShowDialog(FindForm()) != DialogResult.OK) return;
                if (b.Value <= a.Value) { MessageBox.Show("End time must be after start time."); return; }
                selA = a.Value; selB = b.Value;
            }
            Invalidate();
            RaiseRange();
        }

        // ---------- gambar ----------

        static string SpeedText(double v) { return v.ToString("0.##", CultureInfo.InvariantCulture) + "x"; }

        static void DrawLabel(Graphics g, string s, Font f, Rectangle r, Color c, TextFormatFlags align)
        {
            TextRenderer.DrawText(g, s, f, r, c, align | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Back);
            if (!shown) return;
            Lay l = Geometry();
            PaintTimeline(g, l);
            PaintControls(g, l);
            PaintColumn(g, l);
            using (var p = new Pen(Asm.Border)) g.DrawLine(p, 0, 0, Width, 0);
        }

        void PaintTimeline(Graphics g, Lay l)
        {
            int tw = l.Tw, cx = Middle(l);
            double spp = (double)Spans[spanIdx] / Math.Max(1, tw);
            DateTime c = Center;
            DateTime from = c.AddSeconds(-cx * spp), to = c.AddSeconds((tw - cx) * spp);
            g.SetClip(new Rectangle(0, 0, tw, l.Track2.Bottom + Asm.S(4)));

            using (var b = new SolidBrush(RulerBack)) g.FillRectangle(b, 0, 1, tw, l.Track1.Top - Asm.S(3));

            // tanda waktu
            long major = TickMajor[spanIdx] * TimeSpan.TicksPerSecond, minor = TickMinor[spanIdx] * TimeSpan.TicksPerSecond;
            Font tf = Asm.F(8.5f, false);        // font dari Asm.F dipakai bersama (cache): jangan di-Dispose
            using (var pen = new Pen(Asm.Muted))
            {
                for (long k = from.Ticks - from.Ticks % minor; k <= to.Ticks; k += minor)
                {
                    var t = new DateTime(k);
                    int x = XOf(t, tw, spp);
                    bool big = k % major == 0;
                    g.DrawLine(pen, x, 1, x, big ? Asm.S(9) : Asm.S(5));
                    if (!big) continue;
                    string fmt = t.TimeOfDay.Ticks == 0 ? "dd/MM"
                        : TickMajor[spanIdx] < 60 ? (AppSettings.Current.Time24h ? "HH:mm:ss" : "h:mm:ss tt")
                        : (AppSettings.Current.Time24h ? "HH:mm" : "h:mm tt");
                    DrawLabel(g, t.ToString(fmt, CultureInfo.InvariantCulture), tf, new Rectangle(x - Asm.S(40), Asm.S(14), Asm.S(80), Asm.S(20)), Asm.Text, TextFormatFlags.HorizontalCenter);
                }
            }

            // jalur rekaman
            List<RecordingTrack.Span> one, all;
            rec.Query(from, to, out one, out all);
            PaintTrack(g, l.Track1, one, tw, spp);
            PaintTrack(g, l.Track2, all, tw, spp);
            PaintMarks(g, l, tw, spp);

            // waktu yang belum terjadi
            int xNow = XOf(DateTime.Now, tw, spp);
            if (xNow < tw) using (var b = new SolidBrush(Back)) g.FillRectangle(b, Math.Max(0, xNow), l.Track1.Top, tw - Math.Max(0, xNow), l.Track2.Bottom - l.Track1.Top);

            string info = "";
            if (camera.Length > 0 && !rec.HasSelected) info = "Recording periods are shown for i-PRO NVRs only";
            else if (one.Count == 0 && rec.Error.Length > 0) info = "Recording list failed: " + rec.Error;
            if (info.Length > 0)
                DrawLabel(g, info, Asm.F(8f, false), new Rectangle(cx + Asm.S(8), l.Track1.Top, Math.Max(0, tw - cx - Asm.S(32)), l.Track1.Height), Asm.Muted, TextFormatFlags.Right | TextFormatFlags.EndEllipsis);

            PaintPill(g, l.Track1, camera.Length > 0 ? camera : "Selected camera", cx);
            PaintPill(g, l.Track2, "All cameras in view", cx);

            // rentang terpilih: tanda kurung putih
            DateTime a, bb;
            if (Range(out a, out bb))
            {
                int xa = XOf(a, tw, spp), xb = XOf(bb, tw, spp);
                int top = l.Track1.Top - Asm.S(3), bottom = l.Track2.Bottom + Asm.S(2), arm = Asm.S(6), th = Math.Max(2, Asm.S(3));
                using (var b = new SolidBrush(Color.FromArgb(70, Blue))) g.FillRectangle(b, xa, top, Math.Max(1, xb - xa), bottom - top);
                using (var b = new SolidBrush(Color.White))
                {
                    g.FillRectangle(b, xa - th, top, th, bottom - top);
                    g.FillRectangle(b, xa, top, arm, th); g.FillRectangle(b, xa, bottom - th, arm, th);
                    g.FillRectangle(b, xb, top, th, bottom - top);
                    g.FillRectangle(b, xb - arm, top, arm, th); g.FillRectangle(b, xb - arm, bottom - th, arm, th);
                }
            }

            // penanda tetap di tengah, tanggal di kiri dan jam di kanan
            bool moving = (pressing && panned) || scrollTime.HasValue;
            Rectangle date = new Rectangle(cx - Asm.S(96), Asm.S(11), Asm.S(88), Asm.S(26));
            Rectangle time = new Rectangle(cx + Asm.S(8), Asm.S(11), Asm.S(124), Asm.S(26));
            using (var b = new SolidBrush(RulerBack)) g.FillRectangle(b, Rectangle.FromLTRB(date.Left, date.Top, time.Right, date.Bottom));
            Color tc = hotId == "time" ? Color.White : Blue;
            bool have = pos.HasValue || moving;
            string df = AppSettings.Current.DateFormat ?? "yyyy/MM/dd";
            DrawLabel(g, have ? c.ToString(df, CultureInfo.InvariantCulture) : "", Asm.F(9f, false), date, tc, TextFormatFlags.Right);
            DrawLabel(g, have ? c.ToString(AppSettings.Current.Time24h ? "HH:mm:ss" : "h:mm:ss tt", CultureInfo.InvariantCulture) : "waiting...",
                Asm.F(have ? 12.5f : 9f, true), time, tc, TextFormatFlags.Left);
            using (var b = new SolidBrush(Blue)) g.FillRectangle(b, cx - Asm.S(2), Asm.S(6), Math.Max(2, Asm.S(4)), l.Track2.Bottom - Asm.S(4));
            g.ResetClip();

            // tombol legenda
            using (var b = new SolidBrush(hotId == "legend" ? Asm.BarHot : Asm.Bar)) g.FillRectangle(b, l.Legend);
            DrawLabel(g, "?", Asm.F(9f, true), l.Legend, Asm.Text, TextFormatFlags.HorizontalCenter);
        }

        static readonly Color MarkColor = Color.FromArgb(255, 200, 40);

        /// <summary>Bookmark: garis tipis di jalur kamera terpilih dengan bendera kecil di atasnya.</summary>
        void PaintMarks(Graphics g, Lay l, int tw, double spp)
        {
            if (marks.Count == 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(MarkColor, Math.Max(1, Asm.S(2))))
            using (var br = new SolidBrush(MarkColor))
                foreach (BookmarkRec m in marks)
                {
                    int x = XOf(m.Utc.ToLocalTime(), tw, spp);
                    if (x < -10 || x > tw + 10) continue;
                    g.DrawLine(pen, x, l.Track1.Top, x, l.Track1.Bottom);
                    int f = Asm.S(5);
                    g.FillPolygon(br, new[] { new Point(x, l.Track1.Top), new Point(x + f * 2, l.Track1.Top + f / 2), new Point(x, l.Track1.Top + f) });
                }
            g.SmoothingMode = SmoothingMode.Default;
        }

        BookmarkRec MarkAt(Point p)
        {
            Lay l = Geometry();
            if (marks.Count == 0 || p.Y < l.Track1.Top - Asm.S(2) || p.Y > l.Track1.Bottom + Asm.S(2)) return null;
            int tw = l.Tw; double spp = SecondsPerPixel;
            foreach (BookmarkRec m in marks)
                if (Math.Abs(XOf(m.Utc.ToLocalTime(), tw, spp) - p.X) <= Asm.S(5)) return m;
            return null;
        }

        void PaintTrack(Graphics g, Rectangle tr, List<RecordingTrack.Span> spans, int tw, double spp)
        {
            using (var b = new SolidBrush(TrackBack)) g.FillRectangle(b, tr);
            using (var b = new SolidBrush(RecColor))
                foreach (RecordingTrack.Span sp in spans)
                {
                    int x1 = XOf(sp.From, tw, spp), x2 = XOf(sp.To, tw, spp);
                    g.FillRectangle(b, x1, tr.Top + 1, Math.Max(1, x2 - x1), tr.Height - 2);
                }
        }

        static void PaintPill(Graphics g, Rectangle tr, string text, int cx)
        {
            Font f = Asm.F(8f, false);
            int w = Math.Min(TextRenderer.MeasureText(g, text, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + Asm.S(14), cx / 2);
            var r = new Rectangle(0, tr.Top, w, tr.Height);
            using (var b = new SolidBrush(Color.FromArgb(225, 92, 96, 100))) g.FillRectangle(b, r);
            DrawLabel(g, text, f, new Rectangle(r.X + Asm.S(6), r.Y, r.Width - Asm.S(8), r.Height), Color.White, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }

        void PaintControls(Graphics g, Lay l)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (Hit h in Hits(l))
            {
                if (h.Id == "time" || h.Id == "legend" || h.Id == "export" || h.Id == "quick") continue;
                if (h.Id == "spdminus" || h.Id == "spdplus" || h.Id == "zout" || h.Id == "zin") continue;    // bagian dari slider
                Color fg = h.On ? Asm.Text : Color.FromArgb(90, 92, 94);
                bool blue = h.Id == "one" || (h.Id == "sel" && selA.HasValue);
                if (blue)
                {
                    var box = Rectangle.Inflate(h.R, -Asm.S(2), -Asm.S(3));
                    bool lit = h.Id == "sel" || speed == 1;
                    using (var b = new SolidBrush(lit ? Asm.Accent : Asm.Bar)) g.FillRectangle(b, box);
                }
                else if (h.On && (h.Id == hotId || h.Id == downId))
                    using (var b = new SolidBrush(h.Id == downId ? Asm.TabBg : Asm.BarHot)) g.FillRectangle(b, Rectangle.Inflate(h.R, 0, -Asm.S(3)));
                PaintGlyph(g, h, fg);
            }
            using (var p = new Pen(Asm.Border)) g.DrawLine(p, l.Div, l.SeqB.Top + Asm.S(6), l.Div, l.SeqB.Bottom - Asm.S(6));

            // slider kecepatan, shuttle, slider rentang waktu
            int labelY = l.Rev.Bottom, labelH = Height - labelY - 1;
            bool ff = mode == "FF" || mode == "REW";
            if (l.Speed.Width > 0)
            {
                PaintSlider(g, l.Speed, l.SpeedMinus, l.SpeedPlus, (double)SpeedIndex(speed) / (SpeedValues.Length - 1), "spdminus", "spdplus");
                DrawLabel(g, ff ? mode + " step " + step : SpeedText(speed), Asm.F(8f, false), new Rectangle(l.Speed.Left, labelY, l.Speed.Width, labelH), Asm.Muted, TextFormatFlags.HorizontalCenter);
            }
            PaintShuttle(g, l.Shuttle);
            string sh = "";
            if (shuttleLevel != 0)
            {
                int m = Math.Abs(shuttleLevel);
                sh = (shuttleLevel > 0 ? "Forward " : "Backward ")
                    + (m == PbCommands.ShuttleMax ? (ff ? "fast, step " + step : "fast") : SpeedText(PbCommands.ShuttleSpeeds[m - 1]));
            }
            else if (ff && l.Speed.Width == 0) sh = mode + " step " + step;
            if (sh.Length > 0) DrawLabel(g, sh, Asm.F(8f, false), new Rectangle(l.Shuttle.Left - Asm.S(30), labelY, l.Shuttle.Width + Asm.S(60), labelH), Blue, TextFormatFlags.HorizontalCenter);

            if (l.Span.Width > 0)
            {
                PaintSlider(g, l.Span, l.SpanMinus, l.SpanPlus, (double)spanIdx / (Spans.Length - 1), "zout", "zin");
                DrawLabel(g, SpanText[spanIdx], Asm.F(8f, false), new Rectangle(l.Span.Left - Asm.S(20), labelY, l.Span.Width + Asm.S(28), labelH), Asm.Muted, TextFormatFlags.HorizontalCenter);
            }

            DateTime a, bb;
            if (Range(out a, out bb))
            {
                TimeSpan d = bb - a;
                string s = a.ToString("HH:mm:ss") + " - " + bb.ToString("HH:mm:ss") + "  (" + (int)d.TotalHours + ":" + d.Minutes.ToString("00") + ":" + d.Seconds.ToString("00") + ")";
                int right = (l.Speed.Width > 0 ? l.Speed.Left : l.Shuttle.Left - Asm.S(30)) - Asm.S(4);
                DrawLabel(g, s, Asm.F(8f, false), new Rectangle(Asm.S(8), labelY, Math.Max(0, right - Asm.S(8)), labelH), Color.White, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            }
            g.SmoothingMode = SmoothingMode.Default;
        }

        static void Triangle(Graphics g, Brush b, float x, float cy, float w, float h, bool left)
        {
            PointF[] p = left
                ? new[] { new PointF(x + w, cy - h / 2), new PointF(x + w, cy + h / 2), new PointF(x, cy) }
                : new[] { new PointF(x, cy - h / 2), new PointF(x, cy + h / 2), new PointF(x + w, cy) };
            g.FillPolygon(b, p);
        }

        void PaintGlyph(Graphics g, Hit h, Color fg)
        {
            Rectangle r = h.R;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            float u = Asm.S(100) / 100f;       // satu satuan tata letak dalam piksel
            using (var b = new SolidBrush(fg))
            using (var p = new Pen(fg, Math.Max(1f, 1.6f * u)))
            {
                switch (h.Id)
                {
                    case "sel":
                        DrawLabel(g, "[■]", Asm.F(9.5f, true), r, Color.White, TextFormatFlags.HorizontalCenter);
                        break;
                    case "seldlg":
                        g.DrawEllipse(p, cx - 7 * u, cy - 7 * u, 14 * u, 14 * u);
                        g.DrawLine(p, cx, cy, cx, cy - 4.5f * u); g.DrawLine(p, cx, cy, cx + 3.5f * u, cy);
                        break;
                    case "one":
                        DrawLabel(g, "1x", Asm.F(8.5f, true), r, Color.White, TextFormatFlags.HorizontalCenter);
                        break;
                    case "prevf":
                        Triangle(g, b, cx - 7 * u, cy, 8 * u, 10 * u, true);
                        g.FillRectangle(b, cx + 3 * u, cy - 5 * u, 2.5f * u, 10 * u);
                        break;
                    case "nextf":
                        g.FillRectangle(b, cx - 5.5f * u, cy - 5 * u, 2.5f * u, 10 * u);
                        Triangle(g, b, cx - 1 * u, cy, 8 * u, 10 * u, false);
                        break;
                    case "rev":
                        using (var ab = new SolidBrush(playing && (mode == "BPLAY" || mode == "REW") ? Asm.Accent : fg)) Triangle(g, ab, cx - 7 * u, cy, 12 * u, 14 * u, true);
                        break;
                    case "pausebtn":
                        using (var ab = new SolidBrush(mode == "PAUSE" ? Asm.Accent : fg)) PauseGlyph(g, ab, cx, cy, u);
                        break;
                    case "play":
                        using (var ab = new SolidBrush(playing && (mode == "PLAY" || mode == "FF") ? Asm.Accent : fg)) Triangle(g, ab, cx - 5 * u, cy, 12 * u, 14 * u, false);
                        break;
                    case "skipb":
                        Triangle(g, b, cx - 8 * u, cy, 8 * u, 10 * u, true); Triangle(g, b, cx, cy, 8 * u, 10 * u, true);
                        break;
                    case "skipf":
                        Triangle(g, b, cx - 8 * u, cy, 8 * u, 10 * u, false); Triangle(g, b, cx, cy, 8 * u, 10 * u, false);
                        break;
                    case "seqb":
                        g.FillRectangle(b, cx - 6 * u, cy - 5 * u, 2.5f * u, 10 * u);
                        Triangle(g, b, cx - 3 * u, cy, 8.5f * u, 10 * u, true);
                        break;
                    case "seqf":
                        Triangle(g, b, cx - 5.5f * u, cy, 8.5f * u, 10 * u, false);
                        g.FillRectangle(b, cx + 3.5f * u, cy - 5 * u, 2.5f * u, 10 * u);
                        break;
                }
            }
        }

        static void PauseGlyph(Graphics g, Brush b, float cx, float cy, float u)
        {
            g.FillRectangle(b, cx - 5 * u, cy - 6 * u, 3.5f * u, 12 * u);
            g.FillRectangle(b, cx + 1.5f * u, cy - 6 * u, 3.5f * u, 12 * u);
        }

        static void Pill(Graphics g, Rectangle r)
        {
            using (GraphicsPath gp = Asm.RoundRect(r, r.Height / 2))
            using (var b = new LinearGradientBrush(new Rectangle(r.X, r.Y - 1, r.Width, r.Height + 2), Color.FromArgb(18, 20, 22), Color.FromArgb(52, 56, 60), 90f))
            using (var p = new Pen(Color.FromArgb(62, 66, 70)))
            {
                g.FillPath(b, gp);
                g.DrawPath(p, gp);
            }
        }

        void PaintSlider(Graphics g, Rectangle r, Rectangle minus, Rectangle plus, double f, string idMinus, string idPlus)
        {
            if (r.Width <= 0) return;
            var pill = new Rectangle(r.X, r.Y + (r.Height - Asm.S(20)) / 2, r.Width, Asm.S(20));
            Pill(g, pill);
            Font font = Asm.F(10f, true);
            DrawLabel(g, "-", font, minus, hotId == idMinus ? Blue : Asm.Text, TextFormatFlags.HorizontalCenter);
            DrawLabel(g, "+", font, plus, hotId == idPlus ? Blue : Asm.Text, TextFormatFlags.HorizontalCenter);
            Rectangle rail = Rail(r, minus);
            if (rail.Width <= 0) return;
            int mid = r.Y + r.Height / 2;
            using (var p = new Pen(Color.FromArgb(60, 110, 145), 2)) g.DrawLine(p, rail.Left, mid, rail.Right, mid);
            int k = Asm.S(16);
            var knob = new Rectangle(rail.Left + (int)(f * rail.Width) - k / 2, mid - k / 2, k, k);
            using (var b = new LinearGradientBrush(Rectangle.Inflate(knob, 1, 1), Color.FromArgb(232, 234, 236), Color.FromArgb(110, 116, 122), 90f)) g.FillEllipse(b, knob);
        }

        void PaintShuttle(Graphics g, Rectangle r)
        {
            var pill = new Rectangle(r.X + Asm.S(2), r.Y + (r.Height - Asm.S(18)) / 2, r.Width - Asm.S(4), Asm.S(18));
            Pill(g, pill);
            int mid = r.Y + r.Height / 2;
            using (var p = new Pen(Color.FromArgb(60, 110, 145), 2)) g.DrawLine(p, pill.Left + Asm.S(12), mid, pill.Right - Asm.S(12), mid);
            int cx = r.X + r.Width / 2 + (int)(shuttlePos * Math.Max(1, r.Width / 2f - Asm.S(8)));
            var handle = new Rectangle(cx - Asm.S(3), r.Y + Asm.S(3), Asm.S(7), r.Height - Asm.S(6));
            using (var b = new LinearGradientBrush(Rectangle.Inflate(handle, 1, 1), playing ? Color.FromArgb(232, 234, 236) : Color.FromArgb(110, 112, 114),
                Color.FromArgb(90, 96, 102), 90f))
                g.FillRectangle(b, handle);
        }

        void PaintColumn(Graphics g, Lay l)
        {
            using (var b = new SolidBrush(Asm.Panel)) g.FillRectangle(b, l.Tw, 0, Width - l.Tw, Height);
            using (var p = new Pen(Asm.Border)) g.DrawLine(p, l.Tw, 0, l.Tw, Height);
            foreach (Hit h in Hits(l))
            {
                if (h.Id != "export" && h.Id != "quick") continue;
                Color top = h.Id == downId ? Asm.TabBottom : h.Id == hotId && h.On ? Color.FromArgb(104, 110, 116) : Color.FromArgb(82, 86, 90);
                Color bottom = h.Id == downId ? Asm.TabBg : Color.FromArgb(42, 46, 49);
                using (var b = new LinearGradientBrush(Rectangle.Inflate(h.R, 0, 1), top, bottom, 90f)) g.FillRectangle(b, h.R);
                using (var p = new Pen(Color.FromArgb(104, 108, 112))) g.DrawRectangle(p, h.R.X, h.R.Y, h.R.Width - 1, h.R.Height - 1);
                DrawLabel(g, h.Id == "export" ? "Export" : "Quick export", Asm.F(9f, false), h.R, h.On ? Color.White : Color.FromArgb(125, 128, 130), TextFormatFlags.HorizontalCenter);
            }
            string s = seeking ? "Searching..." : notice.Length > 0 && unchecked(Environment.TickCount - noticeUntil) < 0 ? notice : "";
            if (s.Length > 0)
                DrawLabel(g, s, Asm.F(8f, false), new Rectangle(l.Tw + Asm.S(4), Asm.S(86), Width - l.Tw - Asm.S(8), Asm.S(22)), Blue, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        }

        // ---------- mouse ----------

        bool InTimeArea(Lay l, Point p) { return shown && p.X < l.Tw && p.Y >= 0 && p.Y <= l.Track2.Bottom + Asm.S(3); }

        int HandleAt(Lay l, Point p)
        {
            DateTime a, b;
            if (!InTimeArea(l, p) || p.Y < l.Track1.Top - Asm.S(6) || !Range(out a, out b)) return 0;
            double spp = (double)Spans[spanIdx] / Math.Max(1, l.Tw);
            int xa = XOf(selA.Value, l.Tw, spp), xb = XOf(selB.Value, l.Tw, spp);
            int da = Math.Abs(p.X - xa), db = Math.Abs(p.X - xb);
            if (Math.Min(da, db) > Asm.S(8)) return 0;
            return da <= db ? 1 : 2;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!shown) return;
            Focus();                                   // agar roda mouse sampai ke garis waktu
            Lay l = Geometry();
            menuTime = TimeAt(e.X);
            if (e.Button != MouseButtons.Left) return;
            dragHandle = HandleAt(l, e.Location);
            if (dragHandle != 0) { Capture = true; return; }
            Hit h = HitAt(e.Location);
            // kotak tanggal/jam: klik = "Go to", tetapi tetap bisa dipakai untuk menyeret garis waktu
            pressOnTime = h != null && h.Id == "time";
            if (h != null && !pressOnTime) { if (h.On) { downId = h.Id; Invalidate(); } return; }
            if (l.Speed.Contains(e.Location)) { sliderDrag = "speed"; Capture = true; SliderTo(sliderDrag, e.X); return; }
            if (l.Span.Contains(e.Location)) { sliderDrag = "span"; Capture = true; SliderTo(sliderDrag, e.X); return; }
            if (l.Shuttle.Contains(e.Location))
            {
                if (!playing) return;
                sliderDrag = "shuttle"; Capture = true;
                speedBeforeShuttle = speed;
                ShuttleTo(e.X);
                return;
            }
            BookmarkRec mk = e.Button == MouseButtons.Left ? MarkAt(e.Location) : null;
            if (mk != null) { JumpTo(mk.Utc.ToLocalTime()); return; }
            if (InTimeArea(l, e.Location))
            {
                if (e.Clicks >= 2 && !pressOnTime) { JumpTo(TimeAt(e.X)); return; }
                pressPos = Center;
                dragTime = pressPos;
                pressX = e.X;
                pressing = true;
                panned = false;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!shown) return;
            if (dragHandle != 0)
            {
                DateTime t = NotFuture(TimeAt(e.X));
                if (dragHandle == 1) selA = t; else selB = t;
                Invalidate();
                return;
            }
            if (sliderDrag == "shuttle") { ShuttleTo(e.X); return; }
            if (sliderDrag.Length > 0) { SliderTo(sliderDrag, e.X); return; }
            if (pressing)
            {
                if (Math.Abs(e.X - pressX) >= Asm.S(4)) panned = true;
                if (panned) { dragTime = NotFuture(pressPos.AddSeconds((pressX - e.X) * SecondsPerPixel)); Invalidate(); }
                return;
            }
            Lay l = Geometry();
            Hit h = HitAt(e.Location);
            Cursor = HandleAt(l, e.Location) != 0 ? Cursors.SizeWE
                : h != null ? (h.On ? Cursors.Hand : Cursors.Default)
                : l.Speed.Contains(e.Location) || l.Span.Contains(e.Location) || (playing && l.Shuttle.Contains(e.Location)) ? Cursors.Hand
                : InTimeArea(l, e.Location) ? Cursors.SizeWE : Cursors.Default;
            BookmarkRec mk = h == null ? MarkAt(e.Location) : null;
            if (mk != null) Cursor = Cursors.Hand;
            string tip = mk != null ? "Bookmark: " + mk.Name + " (" + mk.Utc.ToLocalTime().ToString("HH:mm:ss") + ") - click to go there"
                : h != null ? h.Tip
                : l.Shuttle.Contains(e.Location) ? "Shuttle: drag right to play forward, left to play backward (hold at the end for faster); release to pause"
                : l.Speed.Contains(e.Location) ? "Playback speed"
                : l.Span.Contains(e.Location) ? "Time span of the timeline"
                : InTimeArea(l, e.Location) ? "Drag to move in time, double-click to go there, Ctrl + wheel to zoom" : "";
            string id = h != null ? h.Id : "";
            if (id != hotId) { hotId = id; Invalidate(); }
            if (tips.GetToolTip(this) != tip) tips.SetToolTip(this, tip);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hotId.Length > 0) { hotId = ""; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!shown) return;
            if (e.Button == MouseButtons.Right)
            {
                Hit r = HitAt(e.Location);
                menuTime = TimeAt(e.X);
                if (r != null && (r.Id == "skipb" || r.Id == "skipf")) skipMenu.Show(this, e.Location, ToolStripDropDownDirection.AboveRight);
                else menu.Show(this, e.Location);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (dragHandle != 0) { dragHandle = 0; Capture = false; Invalidate(); RaiseRange(); return; }
            if (sliderDrag.Length > 0)
            {
                bool shuttle = sliderDrag == "shuttle";
                sliderDrag = "";
                Capture = false;
                if (shuttle) ReleaseShuttle();
                return;
            }
            if (downId.Length > 0)
            {
                string id = downId;
                downId = "";
                Invalidate();
                Hit h = HitAt(e.Location);
                if (h != null && h.Id == id && h.On) h.Act();
                return;
            }
            if (pressing)
            {
                bool moved = panned;
                DateTime to = dragTime;
                pressing = false;
                panned = false;
                Capture = false;
                if (moved) JumpTo(to);
                else if (pressOnTime) GoTo();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            // dialog atau jendela lain mengambil mouse saat shuttle ditahan: jangan biarkan putar cepat terus
            if (!Capture && sliderDrag == "shuttle" && Control.MouseButtons == MouseButtons.None) { sliderDrag = ""; ReleaseShuttle(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!shown || pressing || dragHandle != 0 || e.Delta == 0) return;
            if ((ModifierKeys & Keys.Control) != 0) { SetSpan(spanIdx + (e.Delta > 0 ? -1 : 1)); return; }
            // geser waktu: ke atas = maju; perintah ke NVR dikirim setelah roda berhenti
            double d = Spans[spanIdx] / 20.0 * (e.Delta > 0 ? 1 : -1);
            scrollTime = NotFuture(Center.AddSeconds(d));
            scrollTimer.Stop();
            scrollTimer.Start();
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                scrollTimer.Dispose(); shuttleTimer.Dispose(); repeatTimer.Dispose(); seekTimer.Dispose();
                rec.Dispose();
                foreach (ToolStripItem it in legendMenu.Items) if (it.Image != null) it.Image.Dispose();
                menu.Dispose(); speedMenu.Dispose(); skipMenu.Dispose(); legendMenu.Dispose(); tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
