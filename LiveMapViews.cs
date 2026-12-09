using System.Linq;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Menjalankan sequence: pindah group tiap beberapa detik.</summary>
    public class SeqRunner
    {
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Action<GroupRec> apply;
        SeqRec seq;
        int idx;
        public bool Running { get { return seq != null; } }
        public string Name { get { return seq == null ? "" : seq.Name; } }

        public SeqRunner(Action<GroupRec> apply)
        {
            this.apply = apply;
            timer.Tick += delegate { Next(); };
        }

        public void Start(SeqRec s)
        {
            if (s.Steps.Count == 0) { MessageBox.Show("This sequence has no steps yet."); return; }
            seq = s;
            idx = -1;
            Next();
        }

        void Next()
        {
            if (seq == null) return;
            idx = (idx + 1) % seq.Steps.Count;
            SeqStep st = seq.Steps[idx];
            GroupRec g = AsmDb.GetGroup(st.GroupId);
            if (g != null) apply(g);
            timer.Stop();
            timer.Interval = Math.Max(1, st.Seconds) * 1000;
            timer.Start();
        }

        public void Stop()
        {
            timer.Stop();
            seq = null;
        }
    }

    /// <summary>Live window: gambar live + sidebar Quick playback/Download + panel Camera/Playback di bawah gambar, dengan Group dan Sequence di panel kiri.</summary>
    public class LiveView : UserControl
    {
        public readonly int Number;
        readonly ViewGrid grid = new ViewGrid();
        readonly FunctionPanel fp = new FunctionPanel();
        readonly Panel leftCell = new Panel();                     // di atas panel kiri: tombol tutup/buka panel
        AsmButton btnCollapse;
        readonly Panel toolbar = new Panel();
        readonly FlowLayoutPanel flow = new FlowLayoutPanel();
        readonly Label lblInfo = new Label();
        readonly Label lblSeq = new Label();
        readonly SeqRunner runner;
        DeviceTreePanel dev;
        GroupPanel grp;
        SequencePanel seqp;
        QuickPlaybackPanel qpp;
        DownloadPanel dlp;
        PlaybackController pbc;
        readonly Scrubber scrub = new Scrubber();
        ModeButtons modeButtons;
        readonly System.Windows.Forms.Timer pbTimer = new System.Windows.Forms.Timer();

        public LiveView(int number)
        {
            Number = number;
            Dock = DockStyle.Fill;
            BackColor = Asm.Bg;
            Tag = "nostyle";

            grid.Dock = DockStyle.Fill;
            grid.ReadOnlyMode = true;
            grid.AllowRegisterLayout = false;
            // saat satu area dipilih / diperbesar, playback dan download tetap bisa dipakai dari klik kanan
            grid.PlaybackRequested += delegate(CamRef r) { PlayCamera(r, DateTime.UtcNow.AddMinutes(-5)); };
            grid.QuickDownloadRequested += delegate(CamRef r) { QuickDownload(r); };

            toolbar.Dock = DockStyle.Top;
            toolbar.Height = Asm.S(38);
            toolbar.BackColor = Asm.Panel;
            toolbar.Tag = "nostyle";
            flow.Dock = DockStyle.Fill;
            flow.WrapContents = false;
            flow.Padding = new Padding(Asm.S(4), Asm.S(3), 0, 0);
            flow.Tag = "nostyle";
            var lay = new AsmButton(AsmIcon.Layout, "Screen layout", null);
            lay.Click += delegate { ShowLayoutMenu(lay); };
            flow.Controls.Add(lay);
            flow.Controls.Add(new AsmButton(AsmIcon.Full, "Full screen view (Esc to exit)", delegate { using (var f = new FullScreenForm(grid)) f.ShowDialog(this); }));
            flow.Controls.Add(new AsmButton(AsmIcon.Camera, "Snapshot", delegate
            {
                ViewCell c = grid.Selected;
                if (c != null && c.CurrentImage != null && AsmApp.Can(Perm.StillPrint)) lblInfo.Text = "Saved: " + Stills.Save(c.CurrentImage, Dir.Title(c.NvrId, c.Channel));
            }));
            flow.Controls.Add(new AsmButton(AsmIcon.Play, "Playback selected view item (5 minutes ago)", delegate
            {
                ViewCell c = grid.Selected;
                if (c != null && c.HasCamera && AsmApp.Can(Perm.Playback)) grid.RaisePlayback(c.Ref);
            }));
            flow.Controls.Add(new AsmButton(AsmIcon.Download, "Quick export of the selected view item", delegate
            {
                ViewCell c = grid.Selected;
                if (c != null && c.HasCamera) QuickDownload(c.Ref);
            }));
            flow.Controls.Add(new AsmButton(AsmIcon.Close, "Clear all view items", delegate { StopSeq(); if (pbc != null) pbc.Exit(); grid.ClearAll(); }));
            modeButtons = new ModeButtons(Asm.S(30), delegate { StopSeq(); PlayAll(DateTime.UtcNow.AddMinutes(-5)); }, delegate { pbc.Exit(); });
            modeButtons.Playback.Margin = new Padding(Asm.S(8), 3, 0, 3);   // sejajar dengan tombol toolbar lain
            modeButtons.Live.Margin = new Padding(Asm.S(1), 3, 3, 3);
            flow.Controls.Add(modeButtons.Playback);
            flow.Controls.Add(modeButtons.Live);
            lblInfo.AutoSize = false;
            lblInfo.Width = Asm.S(500);
            lblInfo.Height = Asm.S(30);
            lblInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblInfo.ForeColor = Asm.Muted;
            lblInfo.Tag = "nostyle";
            lblSeq.Text = "";
            lblSeq.AutoSize = false;
            lblSeq.Width = Asm.S(50);
            lblSeq.Height = Asm.S(26);
            lblSeq.Margin = new Padding(8, 2, 0, 0);
            lblSeq.TextAlign = ContentAlignment.MiddleCenter;
            lblSeq.Font = Asm.F(9f, true);
            lblSeq.Tag = "nostyle";
            flow.Controls.Add(lblSeq);
            flow.Controls.Add(lblInfo);
            toolbar.Controls.Add(flow);
            leftCell.Dock = DockStyle.Left;
            leftCell.Tag = "nostyle";
            leftCell.BackColor = Asm.Panel;
            leftCell.Paint += delegate(object o, PaintEventArgs e)
            {
                using (var p = new Pen(Asm.Border)) e.Graphics.DrawLine(p, leftCell.Width - 1, 0, leftCell.Width - 1, leftCell.Height);
            };
            btnCollapse = new AsmButton(AsmIcon.ChevronLeft, "Show or hide the side panel", delegate { SetPanelVisible(!fp.Visible); });
            leftCell.Controls.Add(btnCollapse);
            leftCell.Resize += delegate { btnCollapse.Location = new Point(Math.Max(0, leftCell.Width - btnCollapse.Width - Asm.S(6)), Asm.S(3)); };
            toolbar.Controls.Add(leftCell);

            runner = new SeqRunner(delegate(GroupRec g) { ApplyGroup(g); lblInfo.Text = "Sequence " + runner.Name + " : " + g.Name; });

            dev = new DeviceTreePanel();
            dev.CameraActivated += delegate(CamRef r)
            {
                StopSeq();
                if (pbc.Active) pbc.Exit();
                int i = grid.SelectedIndex < 0 ? 0 : grid.SelectedIndex;
                grid.Assign(i, r.NvrId, r.Channel, true);
                int n = grid.FirstEmpty();
                if (n >= 0) grid.Select(n);
            };
            grp = new GroupPanel();
            grp.GroupChosen += delegate(GroupRec g) { StopSeq(); ApplyGroup(g); lblInfo.Text = "View: " + g.Name; };
            seqp = new SequencePanel();
            seqp.StartRequested += delegate(SeqRec s) { runner.Start(s); UpdateSeq(); };
            seqp.StopRequested += delegate { StopSeq(); };
            fp.AddSection("grp", "Views", AsmIcon.Layout, grp, 0, 1);
            qpp = new QuickPlaybackPanel();
            qpp.CameraSource = delegate { ViewCell sc = grid.Selected; return sc != null && sc.HasCamera ? sc.Ref : null; };
            qpp.PlayRequested += delegate(CamRef r, DateTime t) { PlayCamera(r, t.ToUniversalTime()); };
            dlp = new DownloadPanel();
            dlp.CameraSource = qpp.CameraSource;
            dlp.AllSource = delegate { return grid.Cells.Where(c => c.HasCamera).Select(c => c.Ref).ToList(); };
            fp.AddSection("dev", "Cameras", AsmIcon.Camera, dev, 0, 2);
            fp.AddSection("qpb", "Quick playback", AsmIcon.Search, qpp, 405, 0);
            fp.AddSection("dl", "Export", AsmIcon.Download, dlp, 430, 0);
            fp.Open("grp");
            fp.Open("dev");
            fp.SearchTextChanged += delegate(string t)
            {
                bool a = grp.Filter(t), c = dev.Filter(t);
                if (t.Length == 0) return;
                if (c && !fp.IsOpen("dev")) fp.Open("dev");
            };
            fp.Dock = DockStyle.Left;
            SetPanelVisible(true);

            pbc = new PlaybackController(grid, this);
            pbc.Info += delegate(string t) { lblInfo.Text = t; };
            pbc.ModeChanged += OnPlaybackModeChanged;
            scrub.Dock = DockStyle.Bottom;
            scrub.Seek += delegate(DateTime local) { if (pbc.Active) PlayAll(local.ToUniversalTime()); };
            scrub.Command += delegate(PbCommand c) { int sec = scrub.SkipSeconds; pbc.Each(delegate(PlaybackEngine e) { PbCommands.Apply(e, c, sec); }); UpdateScrub(); };
            scrub.ShuttleChanged += delegate(int level) { pbc.Each(delegate(PlaybackEngine e) { PbCommands.Shuttle(e, level); }); UpdateScrub(); };
            scrub.RangeChanged += delegate(DateTime ra, DateTime rb) { if (fp.IsOpen("dl")) dlp.SetRange(ra, rb); };
            scrub.QuickExport += delegate { ViewCell qc = grid.Selected; if (qc != null && qc.HasCamera) QuickDownload(qc.Ref); else MessageBox.Show("Select an image area that contains a camera."); };
            scrub.SpeedChosen += delegate(double v) { pbc.Each(delegate(PlaybackEngine e) { e.SetSpeed(v); }); UpdateScrub(); };
            scrub.ExportRange += delegate(DateTime ra, DateTime rb)
            {
                CamRef rc = grid.Selected != null ? qpp.CameraSource() : null;
                if (rc == null) { MessageBox.Show("Select the picture area that contains the camera first."); return; }
                SetPanelVisible(true);
                fp.Open("dl");
                if (!dlp.SetRange(ra, rb) && !dlp.Busy) MessageBox.Show("The selected range is empty or too close to the present.", "Export");
            };
            pbTimer.Interval = 500;
            pbTimer.Tick += delegate { PlaybackTick(); };
            pbTimer.Start();
            grid.SelectionChanged += delegate { qpp.RefreshCamera(); dlp.RefreshCamera(); };
            grid.CamerasChanged += delegate { qpp.RefreshCamera(); dlp.RefreshCamera(); };

            var center = new Panel();
            center.Dock = DockStyle.Fill;
            center.Controls.Add(grid);
            center.Controls.Add(scrub);
            Controls.Add(center);
            Controls.Add(fp);
            Controls.Add(toolbar);           // ditambah terakhir: selebar jendela, di atas panel kiri

            grid.SetLayout(ScreenLayout.ById(AppSettings.Current.LiveLayout));
            grid.StateName = "live" + Number;
        }

        /// <summary>Tampilkan / sembunyikan panel kiri; tombol di toolbar tetap ada (seperti Operation window).</summary>
        void SetPanelVisible(bool visible)
        {
            fp.Visible = visible;
            btnCollapse.Icon = visible ? AsmIcon.ChevronLeft : AsmIcon.ChevronRight;
            btnCollapse.Invalidate();
            leftCell.Width = visible ? fp.Width : Asm.S(46);
            leftCell.Invalidate();
        }

        /// <summary>Playback di tampilan ini juga (kamera tidak pindah ke Operation window).</summary>
        void PlayCamera(CamRef r, DateTime utc)
        {
            StopSeq();
            PlayAll(utc);
        }

        /// <summary>Putar semua kamera di tampilan dari waktu ini dan pindahkan bar playback ke sana.</summary>
        bool PlayAll(DateTime utc)
        {
            if (!pbc.PlayAtUtc(utc)) return false;
            UpdateScrub();
            scrub.SetPosition(utc.ToLocalTime(), true);
            return true;
        }

        void UpdateScrub()
        {
            PlaybackEngine e = pbc.First;
            modeButtons.SetState(pbc.Active);
            scrub.SetState(pbc.Active, e != null, e != null ? e.Mode : "STOP", e != null ? e.Speed : 1, e != null ? e.FfStep : 1);
            scrub.SetCameras(grid);
        }

        void OnPlaybackModeChanged()
        {
            bool pb = pbc.Active;
            UpdateScrub();
            if (!pb) lblInfo.Text = "Live";
        }

        void PlaybackTick()
        {
            UpdateScrub();
            if (!pbc.Active) return;
            DateTime? t = pbc.ShownLocal();
            if (t.HasValue)
            {
                scrub.SetPosition(t.Value, false);
                lblInfo.Text = pbc.ModeText() + "   " + Asm.FormatTime(t.Value);
            }
        }

        /// <summary>Quick download kamera terpilih: dari posisi playback bila sedang playback, bila live = beberapa menit terakhir.</summary>
        void QuickDownload(CamRef r)
        {
            if (r == null) return;
            DateTime at = DateTime.Now;
            if (pbc.Active) { DateTime? t = pbc.ShownLocal(); if (t.HasValue) at = t.Value; }
            if (!fp.Visible) SetPanelVisible(true);
            fp.Open("dl");
            dlp.Quick(r, at, !pbc.Active);
        }

        void ApplyGroup(GroupRec g)
        {
            if (pbc != null && pbc.Active) pbc.Exit();
            grid.SetLayout(ScreenLayout.ById(g.Layout));
            grid.LoadSlots(g.Slots);
        }

        void UpdateSeq()
        {
            lblSeq.Text = runner.Running ? "SEQ" : "";
            lblSeq.BackColor = runner.Running ? Asm.Ok : Asm.Panel;
            lblSeq.ForeColor = runner.Running ? Color.Black : Asm.Text;
        }

        void StopSeq()
        {
            runner.Stop();
            UpdateSeq();
        }

        void ShowLayoutMenu(Control anchor)
        {
            LayoutPicker.Show(anchor, AppSettings.Current.LiveMaxAreas, grid.Layout.Id, delegate(ScreenLayout lay)
            {
                StopSeq();
                grid.SetLayout(lay);
                AppSettings.Current.LiveLayout = lay.Id;
                try { AppSettings.Current.Save(); } catch { }
            });
        }

        /// <summary>Jalankan item awal dari pengaturan: "1=g:Nama;2=s:Nama".</summary>
        public void ApplyStartup()
        {
            string spec = AppSettings.Current.LiveStartItems ?? "";
            bool configured = false;
            foreach (string part in spec.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                if (part.StartsWith(Number + "=", StringComparison.Ordinal)) configured = true;
            if (!configured) { if (grid.RestoreState()) lblInfo.Text = "Last view restored"; return; }
            foreach (string part in spec.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq < 0) continue;
                int n;
                if (!int.TryParse(part.Substring(0, eq), out n) || n != Number) continue;
                string v = part.Substring(eq + 1);
                if (v.Length < 3) continue;
                string name = v.Substring(2);
                try
                {
                    if (v.StartsWith("g:"))
                    {
                        foreach (GroupRec g in AsmDb.ListGroups()) if (g.Name == name) { ApplyGroup(g); lblInfo.Text = "View: " + g.Name; }
                    }
                    else if (v.StartsWith("s:"))
                    {
                        foreach (SeqRec s in AsmDb.ListSequences()) if (s.Name == name) { runner.Start(s); UpdateSeq(); }
                    }
                }
                catch (Exception ex) { Log.Write("Live start item: " + ex.Message); }
            }
        }

        public void ReloadLists()
        {
            dev.Rebuild();
            grp.Reload();
            seqp.Reload();
        }

        public void Shutdown()
        {
            runner.Stop();
            pbTimer.Stop();
            if (pbc != null) pbc.Dispose();
            grid.StopAll();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Shutdown();
            base.Dispose(disposing);
        }
    }

    /// <summary>Kanvas map: gambar denda + ikon kamera/ikon map. Mode edit: seret ikon, lepas kamera dari pohon untuk menambah.</summary>
    public class MapCanvas : Control
    {
        MapRec map;
        Image img;
        public bool EditMode;
        MapIconRec dragIcon;
        MapIconRec hoverIcon;
        public event Action<MapIconRec> IconActivated;
        public event Action<MapIconRec, Point> IconContext;
        public event Action Changed;
        public event Action<MapIconRec> IconSelected;
        public MapIconRec Selected;

        public MapCanvas()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Asm.Bg;
            Tag = "nostyle";
            AllowDrop = true;
            Dir.StatusChanged += OnStatus;
        }

        void OnStatus()
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Dir.StatusChanged -= OnStatus; if (img != null) img.Dispose(); }
            base.Dispose(disposing);
        }

        public MapRec Map
        {
            get { return map; }
            set
            {
                map = value;
                if (img != null) { img.Dispose(); img = null; }
                if (map != null && map.Image != null && map.Image.Length > 0)
                {
                    try { using (var ms = new MemoryStream(map.Image)) img = new Bitmap(ms); }
                    catch { img = null; }
                }
                Selected = null;
                Invalidate();
            }
        }

        RectangleF ImageRect()
        {
            float w = Width, h = Height;
            if (img == null) return new RectangleF(0, 0, w, h);
            float k = Math.Min(w / img.Width, h / img.Height);
            float iw = img.Width * k, ih = img.Height * k;
            return new RectangleF((w - iw) / 2f, (h - ih) / 2f, iw, ih);
        }

        PointF Pos(MapIconRec i)
        {
            RectangleF r = ImageRect();
            return new PointF(r.X + (float)i.X * r.Width, r.Y + (float)i.Y * r.Height);
        }

        MapIconRec Hit(Point p)
        {
            if (map == null) return null;
            int rad = Asm.S(14);
            for (int k = map.Icons.Count - 1; k >= 0; k--)
            {
                PointF c = Pos(map.Icons[k]);
                if ((p.X - c.X) * (p.X - c.X) + (p.Y - c.Y) * (p.Y - c.Y) <= rad * rad) return map.Icons[k];
            }
            return null;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Asm.Bg);
            if (map == null)
            {
                TextRenderer.DrawText(g, "Select a map in the list.", Asm.F(10f, false), ClientRectangle, Asm.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            RectangleF r = ImageRect();
            if (img != null) g.DrawImage(img, r);
            else TextRenderer.DrawText(g, "(this map has no image yet)", Asm.F(10f, false), ClientRectangle, Asm.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            int rad = Asm.S(13);
            foreach (MapIconRec i in map.Icons)
            {
                PointF c = Pos(i);
                Color col;
                if (i.Kind == 1) col = Asm.Accent;
                else
                {
                    int st = Dir.Status(i.NvrId, i.Channel);
                    col = st == 2 ? Asm.Danger : (st == 0 ? Asm.Muted : Asm.Ok);
                }
                var rect = new RectangleF(c.X - rad, c.Y - rad, rad * 2, rad * 2);
                using (var b = new SolidBrush(Color.FromArgb(230, col))) g.FillEllipse(b, rect);
                using (var p = new Pen(i == Selected ? Asm.Yellow : Color.Black, i == Selected ? 3 : 1)) g.DrawEllipse(p, rect);
                AsmIcons.Draw(g, i.Kind == 1 ? AsmIcon.Map : AsmIcon.Camera,
                    new Rectangle((int)(c.X - rad + 4), (int)(c.Y - rad + 4), rad * 2 - 8, rad * 2 - 8), Color.Black);
                if (AppSettings.Current.ShowIconNames)
                {
                    string name = i.Kind == 1 ? MapName(i.TargetMapId) : Dir.CamName(i.NvrId, i.Channel);
                    Size ts = TextRenderer.MeasureText(name, Asm.F(8f, false));
                    var tr = new Rectangle((int)c.X - ts.Width / 2 - 2, (int)c.Y + rad + 1, ts.Width + 4, ts.Height);
                    using (var b = new SolidBrush(Color.FromArgb(190, 0, 0, 0))) g.FillRectangle(b, tr);
                    TextRenderer.DrawText(g, name, Asm.F(8f, false), tr, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                }
            }
        }

        static string MapName(long id)
        {
            try { MapRec m = AsmDb.GetMap(id); return m == null ? "?" : m.Name; }
            catch { return "?"; }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            MapIconRec h = Hit(e.Location);
            Selected = h;
            Invalidate();
            if (h != null && IconSelected != null) IconSelected(h);
            if (e.Button == MouseButtons.Left && EditMode) dragIcon = h;
            if (e.Button == MouseButtons.Right && h != null && IconContext != null) IconContext(h, e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (EditMode && dragIcon != null && (e.Button & MouseButtons.Left) != 0)
            {
                RectangleF r = ImageRect();
                dragIcon.X = Math.Max(0, Math.Min(1, (e.X - r.X) / r.Width));
                dragIcon.Y = Math.Max(0, Math.Min(1, (e.Y - r.Y) / r.Height));
                Invalidate();
            }
            else
            {
                MapIconRec h = Hit(e.Location);
                if (h != hoverIcon) { hoverIcon = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragIcon != null) { dragIcon = null; if (Changed != null) Changed(); }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            MapIconRec h = Hit(e.Location);
            if (h != null && IconActivated != null) IconActivated(h);
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            e.Effect = EditMode && e.Data.GetDataPresent(DataFormats.StringFormat) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            if (!EditMode || map == null) return;
            string t = e.Data.GetData(DataFormats.StringFormat) as string;
            if (t == null || !t.StartsWith("asmcam:", StringComparison.Ordinal)) return;
            string[] p = t.Split(':');
            long nid; int ch;
            if (p.Length < 3 || !long.TryParse(p[1], out nid) || !int.TryParse(p[2], out ch)) return;
            Point pt = PointToClient(new Point(e.X, e.Y));
            AddIcon(0, nid, ch, 0, pt);
        }

        public void AddIcon(int kind, long nvrId, int channel, long targetMap, Point at)
        {
            if (map == null) return;
            RectangleF r = ImageRect();
            var i = new MapIconRec();
            i.Kind = kind; i.NvrId = nvrId; i.Channel = channel; i.TargetMapId = targetMap;
            i.X = Math.Max(0, Math.Min(1, (at.X - r.X) / r.Width));
            i.Y = Math.Max(0, Math.Min(1, (at.Y - r.Y) / r.Height));
            map.Icons.Add(i);
            Selected = i;
            Invalidate();
            if (Changed != null) Changed();
        }

        public void RemoveSelected()
        {
            if (map == null || Selected == null) return;
            map.Icons.Remove(Selected);
            Selected = null;
            Invalidate();
            if (Changed != null) Changed();
        }
    }

    /// <summary>Map window: daftar map di kiri, kanvas di tengah; klik ganda ikon kamera = tampilkan live, ikon map = pindah map.</summary>
    public class MapView : UserControl
    {
        readonly FunctionPanel fp = new FunctionPanel();
        readonly ListBox lb = new ListBox();
        readonly MapCanvas canvas = new MapCanvas();
        List<MapRec> maps = new List<MapRec>();
        readonly Label lblInfo = new Label();

        public MapView()
        {
            Dock = DockStyle.Fill;
            BackColor = Asm.Bg;
            Tag = "nostyle";
            lb.Dock = DockStyle.Fill;
            lb.BackColor = Asm.Panel;
            lb.ForeColor = Asm.Text;
            lb.BorderStyle = BorderStyle.None;
            lb.Font = Asm.F(9f, false);
            lb.Tag = "nostyle";
            lb.SelectedIndexChanged += delegate { ShowSelected(); };
            fp.AddSection("map", "Maps", AsmIcon.Map, lb);
            fp.SearchHint = "Search maps...";
            fp.Open("map");
            fp.Dock = DockStyle.Left;
            fp.SearchTextChanged += delegate(string t) { Reload(t); };

            lblInfo.Dock = DockStyle.Top;
            lblInfo.Height = Asm.S(26);
            lblInfo.ForeColor = Asm.Muted;
            lblInfo.BackColor = Asm.Panel;
            lblInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblInfo.Tag = "nostyle";
            lblInfo.Text = "  Double-click a camera icon to view it live. Right-click for the menu (Live / Playback / AUX).";

            canvas.Dock = DockStyle.Fill;
            canvas.IconActivated += OnActivate;
            canvas.IconContext += OnContext;
            var host = new Panel();
            host.Dock = DockStyle.Fill;
            host.Controls.Add(canvas);
            host.Controls.Add(lblInfo);
            Controls.Add(host);
            Controls.Add(fp);
            Reload("");
        }

        public void Reload(string filter)
        {
            long keep = CurrentId();
            try { maps = AsmDb.ListMaps(true); }
            catch { maps = new List<MapRec>(); }
            lb.Items.Clear();
            var shown = new List<MapRec>();
            foreach (MapRec m in maps)
            {
                if (!string.IsNullOrEmpty(filter) && m.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown.Add(m);
                lb.Items.Add(m.Name);
            }
            maps = shown;
            int sel = 0;
            for (int i = 0; i < maps.Count; i++) if (maps[i].Id == keep) sel = i;
            if (maps.Count > 0) lb.SelectedIndex = sel;
            else canvas.Map = null;
        }

        long CurrentId()
        {
            int i = lb.SelectedIndex;
            return i >= 0 && i < maps.Count ? maps[i].Id : 0;
        }

        void ShowSelected()
        {
            int i = lb.SelectedIndex;
            canvas.Map = i >= 0 && i < maps.Count ? maps[i] : null;
        }

        void OnActivate(MapIconRec i)
        {
            if (i.Kind == 1)
            {
                for (int k = 0; k < maps.Count; k++) if (maps[k].Id == i.TargetMapId) { lb.SelectedIndex = k; return; }
                MessageBox.Show("The linked map was not found.");
                return;
            }
            NvrRecord nvr = Dir.Nvr(i.NvrId);
            CameraRecord cam = Dir.Cam(i.NvrId, i.Channel);
            if (nvr == null) return;
            if (cam == null) { cam = new CameraRecord(); cam.NvrId = nvr.Id; cam.Channel = i.Channel; }
            if (AsmApp.ShowCamera != null) AsmApp.ShowCamera(nvr, cam);
        }

        void OnContext(MapIconRec i, Point at)
        {
            if (i.Kind != 0) return;
            NvrRecord nvr = Dir.Nvr(i.NvrId);
            if (nvr == null) return;
            ContextMenuStrip m = Asm.Menu();
            Asm.Item(m, "Live", delegate { OnActivate(i); });
            ToolStripMenuItem pb = Asm.Item(m, "Playback (5 minutes ago)", delegate
            {
                CameraRecord cam = Dir.Cam(i.NvrId, i.Channel);
                if (cam == null) { cam = new CameraRecord(); cam.NvrId = nvr.Id; cam.Channel = i.Channel; }
                if (AsmApp.PlayCameraAt != null) AsmApp.PlayCameraAt(nvr, cam, DateTime.UtcNow.AddMinutes(-5));
            });
            pb.Enabled = AsmApp.Can(Perm.Playback);
            if (AsmApp.Can(Perm.Camera))
            {
                m.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem aux = new ToolStripMenuItem("AUX");
                for (int k = 1; k <= 8; k++)
                {
                    string a = "AUX" + k;
                    ToolStripMenuItem sub = new ToolStripMenuItem(a);
                    Asm.Sub(sub, "Open", delegate { SendAux(nvr, i.Channel, a, "OPEN"); });
                    Asm.Sub(sub, "Close", delegate { SendAux(nvr, i.Channel, a, "CLOSE"); });
                    aux.DropDownItems.Add(sub);
                }
                m.Items.Add(aux);
                Asm.StyleMenu(m);
            }
            m.Show(canvas, at);
        }

        static void SendAux(NvrRecord nvr, int ch, string aux, string ctrl)
        {
            System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    NvrSession s = Pool.Control(nvr);
                    s.EnsureLogin();
                    s.Cmd("camctl.cgi", "CH=" + ch + "&CMD=" + aux + "&CTRL=" + ctrl + "&PC=AS60");
                }
                catch (Exception ex) { Log.Write("AUX: " + ex.Message); }
            });
        }
    }
}
