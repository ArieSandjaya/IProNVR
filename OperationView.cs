using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Tampilan Live / Playback gaya Smart Client: toolbar workspace di atas, panel Views/Cameras di kiri, area gambar,
    /// status bar, dan panel bawah (Camera / HDD). Tab Live dan Playback di jendela utama memakai tampilan yang sama ini.</summary>
    public class OperationView : UserControl
    {
        // panel
        readonly FunctionPanel fp = new FunctionPanel();
        readonly CollapseHandle hBottom = new CollapseHandle(true);
        readonly Panel center = new Panel();
        readonly Panel toolbar = new Panel();
        readonly Panel leftCell = new Panel();                     // di atas panel kiri: tombol tutup/buka panel
        readonly FlowLayoutPanel toolFlow = new FlowLayoutPanel();
        readonly FlowLayoutPanel rightFlow = new FlowLayoutPanel();
        AsmButton btnCollapse, btnReload, btnLayout, btnSetup, btnFull;
        readonly ViewSelector viewSelect = new ViewSelector();
        GroupRec currentView;
        readonly Panel statusBar = new Panel();
        readonly Label lblLoad = new Label();
        readonly Panel opPanel = new Panel();
        readonly Scrubber scrub = new Scrubber();   // bar playback: hanya tampil saat playback
        public readonly ViewGrid Grid = new ViewGrid();

        // isi function panel
        DeviceTreePanel devTree;
        GroupPanel grpPanel;
        SequencePanel seqPanel;
        QuickPlaybackPanel qpPanel;
        DownloadPanel dlPanel;
        LogPanel almLog, devLog, netLog;

        // status bar
        readonly Label lblAlm = new Label();
        readonly Label lblErr = new Label();
        readonly Label lblMode = new Label();
        readonly Label lblStep = new Label();
        readonly Label lblSeq = new Label();
        readonly Label lblTime = new Label();
        readonly Label lblInfo = new Label();
        int almCount, errCount;

        // toolbar
        readonly List<AsmButton> shortcutBtns = new List<AsmButton>();
        FlowLayoutPanel shortcutHost;

        // operation panel
        VTabs opTabs;
        PtzPad pad;
        AsmButton btnCenter;
        TrackBar trkSpeed, trkZoom;
        NumericUpDown numPreset;
        ComboBox cmbAux;
        DateTimePicker dtpGo;
        ComboBox cmbSkip;
        readonly System.Windows.Forms.Timer holdTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer uiTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer seqTimer = new System.Windows.Forms.Timer();
        readonly SerialWorker ptz = new SerialWorker(200);
        int holdPan, holdTilt, holdZoom;
        NvrRecord holdNvr; int holdCh;   // sasaran PTZ dikunci saat tombol ditekan agar perintah stop sampai ke kamera yang sama
        readonly ToolTip tips = new ToolTip();

        // playback
        readonly Dictionary<long, PlaybackEngine> engines = new Dictionary<long, PlaybackEngine>();
        bool playbackTab;            // tab Playback terpilih (bisa belum memutar bila view masih kosong)
        bool autoPlayQueued;
        DateTime? resumeUtc;         // posisi terakhir, dipakai saat view diganti di tab Playback

        public bool PlaybackTab { get { return playbackTab; } }
        /// <summary>Tab Live/Playback perlu disorot ulang.</summary>
        public event Action TabModeChanged;

        // sequence
        SeqRec seq;
        int seqIndex;

        public OperationView()
        {
            Dock = DockStyle.Fill;
            BackColor = Asm.Bg;
            Tag = "nostyle";
            BuildLayout();
            BuildFunctionPanel();
            BuildToolbar();
            BuildStatusBar();
            BuildOperationPanel();
            WireGrid();

            holdTimer.Interval = 350;
            holdTimer.Tick += delegate
            {
                // tombol mouse sudah lepas tetapi MouseUp tidak sampai (kontrol di-disable/fokus pindah): hentikan agar kamera tidak jalan terus
                if (Control.MouseButtons == MouseButtons.None) { StopHold(); return; }
                if (holdPan != 0 || holdTilt != 0 || holdZoom != 0) SendMove(holdPan, holdTilt, holdZoom);
            };
            uiTimer.Interval = 500;
            uiTimer.Tick += delegate { UpdateStatus(); };
            uiTimer.Start();
            seqTimer.Tick += delegate
            {
                try { SeqNext(); }
                catch (Exception ex) { Log.Write("Sequence: " + ex.Message); }
            };
            IproNvrTool.Events.Added += OnEventAdded;

            string id = AppSettings.Current.OpLayout;
            Grid.SetLayout(ScreenLayout.ById(id));
            Grid.StateName = "op";
            UpdateShortcutState();
            UpdateOpPanelState();
        }

        // =============== susunan ===============

        void BuildLayout()
        {
            fp.Dock = DockStyle.Left;

            center.Dock = DockStyle.Fill;
            center.BackColor = Asm.Bg;
            center.Tag = "nostyle";

            toolbar.Dock = DockStyle.Top;
            toolbar.Height = Asm.S(46);
            toolbar.BackColor = Asm.ToolBar;
            toolbar.Tag = "nostyle";
            statusBar.Dock = DockStyle.Bottom;
            statusBar.Height = Asm.S(26);
            statusBar.BackColor = Asm.Panel;
            statusBar.Tag = "nostyle";
            opPanel.Dock = DockStyle.Bottom;
            opPanel.Height = Asm.S(181);
            opPanel.BackColor = Asm.Panel;
            opPanel.Tag = "nostyle";
            hBottom.Dock = DockStyle.Bottom;
            hBottom.Click += delegate { opPanel.Visible = !opPanel.Visible; hBottom.Collapsed = !opPanel.Visible; hBottom.Invalidate(); };

            Grid.Dock = DockStyle.Fill;

            center.Controls.Add(Grid);
            scrub.Seek += delegate(DateTime local) { if (Grid.PlaybackMode) PlayAtUtc(local.ToUniversalTime()); };
            scrub.Command += delegate(PbCommand c) { int sec = SkipSeconds(); Each(delegate(PlaybackEngine e) { PbCommands.Apply(e, c, sec); }); UpdateStatus(); };
            scrub.SpeedChosen += delegate(double v) { Each(delegate(PlaybackEngine e) { e.SetSpeed(v); }); UpdateStatus(); };
            scrub.ExportRange += delegate(DateTime a, DateTime b)
            {
                CamRef r = SelectedRef();
                if (r == null) { MessageBox.Show("Select the picture area that contains the camera first."); return; }
                ShowSection("dl");
                dlPanel.Range(r, a, b);
            };
            center.Controls.Add(scrub);
            center.Controls.Add(hBottom);
            center.Controls.Add(opPanel);
            center.Controls.Add(statusBar);

            Controls.Add(center);
            Controls.Add(fp);
            Controls.Add(toolbar);           // ditambah terakhir: selebar jendela, di atas panel kiri
        }

        void ToggleLeft()
        {
            fp.Visible = !fp.Visible;
            FitLeftCell();
        }

        void FitLeftCell()
        {
            if (btnCollapse == null) return;
            bool handle = AppSettings.Current.PanelHandle;
            btnCollapse.Icon = fp.Visible ? AsmIcon.ChevronLeft : AsmIcon.ChevronRight;
            btnCollapse.Visible = handle || !fp.Visible;
            btnCollapse.Invalidate();
            leftCell.Width = fp.Visible ? fp.Width : (btnCollapse.Visible ? Asm.S(46) : 0);
            leftCell.Invalidate();
        }

        void BuildFunctionPanel()
        {
            devTree = new DeviceTreePanel();
            devTree.CameraActivated += delegate(CamRef r) { PutCamera(r); };
            grpPanel = new GroupPanel();
            grpPanel.GroupChosen += delegate(GroupRec g) { LoadGroup(g); };
            seqPanel = new SequencePanel();
            seqPanel.StartRequested += delegate(SeqRec s) { StartSequence(s); };
            seqPanel.StopRequested += delegate { StopSequence(); };
            qpPanel = new QuickPlaybackPanel();
            qpPanel.CameraSource = SelectedRef;
            qpPanel.PlayRequested += delegate(CamRef r, DateTime t) { PlayCameraAt(r, t.ToUniversalTime()); };
            dlPanel = new DownloadPanel();
            dlPanel.CameraSource = SelectedRef;
            almLog = new LogPanel(IproNvrTool.Events.Alarm);
            devLog = new LogPanel(IproNvrTool.Events.Device);
            netLog = new LogPanel(IproNvrTool.Events.Net);
            almLog.EntryActivated += delegate(LogEntry e) { OpenLogEntry(e, true); };
            devLog.EntryActivated += delegate(LogEntry e) { OpenLogEntry(e, false); };
            netLog.EntryActivated += delegate(LogEntry e) { OpenLogEntry(e, false); };

            fp.AddSection("grp", "Views", AsmIcon.Layout, grpPanel, 0, 1);
            fp.AddSection("dev", "Cameras", AsmIcon.Camera, devTree, 0, 2);
            // panel Sequence disembunyikan dari side menu (objek tetap ada; sequence diatur di Setup)
            fp.AddSection("qpb", "Quick playback", AsmIcon.Search, qpPanel, 405, 0);
            fp.AddSection("dl", "Export", AsmIcon.Download, dlPanel, 430, 0);
            fp.AddSection("alm", "Alarms", AsmIcon.Alarm, almLog);
            fp.AddSection("derr", "Device errors", AsmIcon.Alarm, devLog);
            fp.AddSection("nerr", "Network errors", AsmIcon.Alarm, netLog);
            fp.SetShown("qpb", false);       // Quick playback dan Export hanya di tab Playback
            fp.SetShown("dl", false);
            fp.Open("grp");
            fp.Open("dev");
            fp.SearchTextChanged += OnSearch;
        }

        void OnSearch(string text)
        {
            bool dev = devTree.Filter(text);
            bool grp = grpPanel.Filter(text);
            fp.MarkMatch("dev", text.Length > 0 && dev);
            fp.MarkMatch("grp", text.Length > 0 && grp);
            if (text.Length == 0) return;
            if (dev && !fp.IsOpen("dev")) fp.Open("dev");
        }

        // =============== toolbar ===============

        static int ToolH { get { return Asm.S(30); } }

        AsmButton ToolBtn(AsmIcon icon, string tip, EventHandler click)
        {
            var b = new AsmButton();
            b.Icon = icon;
            b.Borderless = true;
            b.Size = new Size(Asm.S(36), ToolH);
            b.IconPad = Asm.S(5);
            b.Margin = new Padding(0, 0, Asm.S(2), 0);
            if (click != null) b.Click += click;
            tips.SetToolTip(b, tip);
            return b;
        }

        void BuildToolbar()
        {
            int top = (Asm.S(46) - ToolH) / 2;
            foreach (FlowLayoutPanel f in new[] { toolFlow, rightFlow })
            {
                f.WrapContents = false;
                f.Padding = new Padding(Asm.S(6), top, 0, 0);
                f.Tag = "nostyle";
                f.BackColor = Asm.ToolBar;
            }
            toolFlow.Dock = DockStyle.Fill;
            rightFlow.Dock = DockStyle.Right;

            leftCell.Dock = DockStyle.Left;
            leftCell.Tag = "nostyle";
            leftCell.BackColor = Asm.ToolBar;
            leftCell.Paint += delegate(object o, PaintEventArgs e)
            {
                using (var p = new Pen(Asm.Border)) e.Graphics.DrawLine(p, leftCell.Width - 1, 0, leftCell.Width - 1, leftCell.Height);
            };
            btnCollapse = ToolBtn(AsmIcon.ChevronLeft, "Show or hide the side panel", delegate { ToggleLeft(); });
            btnCollapse.IconPad = Asm.S(7);
            leftCell.Controls.Add(btnCollapse);
            leftCell.Resize += delegate { btnCollapse.Location = new Point(Math.Max(0, leftCell.Width - btnCollapse.Width - Asm.S(6)), top); };

            viewSelect.Text = "Select view";
            viewSelect.Size = new Size(Asm.S(260), ToolH);
            viewSelect.Margin = new Padding(0, 0, Asm.S(6), 0);
            viewSelect.Click += delegate { ShowViewMenu(); };
            toolFlow.Controls.Add(viewSelect);
            btnReload = ToolBtn(AsmIcon.Reload, "Reload view", delegate { ReloadView(); });
            btnReload.Enabled = false;
            toolFlow.Controls.Add(btnReload);
            toolFlow.Controls.Add(Spacer());

            shortcutHost = new FlowLayoutPanel();
            shortcutHost.AutoSize = true;
            shortcutHost.WrapContents = false;
            shortcutHost.Margin = new Padding(0);
            shortcutHost.Tag = "nostyle";
            toolFlow.Controls.Add(shortcutHost);
            BuildShortcuts();
            btnLayout = ToolBtn(AsmIcon.ChevronDown, "Screen layout", null);
            btnLayout.Size = new Size(Asm.S(22), ToolH); btnLayout.IconPad = Asm.S(4);
            btnLayout.Click += delegate { ShowLayoutMenu(btnLayout); };
            toolFlow.Controls.Add(btnLayout);
            toolFlow.Controls.Add(Spacer());
            toolFlow.Controls.Add(ToolBtn(AsmIcon.Camera, "Snapshot", delegate { DoStill(); }));
            toolFlow.Controls.Add(ToolBtn(AsmIcon.Print, "Print", delegate { DoPrint(); }));
            toolFlow.Controls.Add(ToolBtn(AsmIcon.Close, "Clear all view items", delegate { ClearView(); }));

            btnSetup = ToolBtn(AsmIcon.None, "Setup", delegate { if (AsmApp.OpenWindow != null) AsmApp.OpenWindow("setup"); });
            btnSetup.Label = "Setup";
            btnSetup.Font = Asm.F(10.5f, false);
            btnSetup.Size = new Size(Asm.S(84), ToolH);
            rightFlow.Controls.Add(btnSetup);
            var sep = new Panel(); sep.Tag = "nostyle"; sep.BackColor = Asm.Border; sep.Size = new Size(1, ToolH); sep.Margin = new Padding(Asm.S(6), 0, Asm.S(6), 0);
            rightFlow.Controls.Add(sep);
            btnFull = ToolBtn(AsmIcon.Full, "Full screen view (Esc to exit)", delegate { using (var f = new FullScreenForm(Grid)) f.ShowDialog(this); });
            rightFlow.Controls.Add(btnFull);
            int rw = rightFlow.Padding.Horizontal + Asm.S(6);
            foreach (Control c in rightFlow.Controls) rw += c.Width + c.Margin.Horizontal;
            rightFlow.Width = rw;

            // urutan Dock: yang ditambah terakhir mendapat tempat lebih dulu
            toolbar.Controls.Add(toolFlow);
            toolbar.Controls.Add(rightFlow);
            toolbar.Controls.Add(leftCell);
            FitLeftCell();
            toolFlow.SizeChanged += delegate { FitToolbar(); };
        }

        /// <summary>Jendela sempit: sembunyikan pintasan pola layar (tetap tersedia lewat tombol panah di sebelahnya),
        /// lalu persempit pemilih view, supaya tombol lain tidak terpotong.</summary>
        void FitToolbar()
        {
            if (btnLayout == null) return;
            int need = toolFlow.Padding.Horizontal;
            foreach (Control c in toolFlow.Controls)
                need += (c == shortcutHost ? shortcutHost.PreferredSize.Width : c == viewSelect ? Asm.S(260) : c.Width) + c.Margin.Horizontal;
            bool all = need <= toolFlow.ClientSize.Width;
            shortcutHost.Visible = all;
            int rest = need - Asm.S(260) - (all ? 0 : shortcutHost.PreferredSize.Width);
            viewSelect.Width = Math.Max(Asm.S(120), Math.Min(Asm.S(260), toolFlow.ClientSize.Width - rest));
        }

        static Control Spacer()
        {
            var p = new Panel();
            p.Width = Asm.S(14);
            p.Height = 1;
            p.Tag = "nostyle";
            return p;
        }

        // ---------- view ----------

        void ShowViewMenu()
        {
            ContextMenuStrip m = Asm.Menu();
            List<GroupRec> all;
            try { all = AsmDb.ListGroups(); }
            catch (Exception ex) { Log.Write("Views: " + ex.Message); all = new List<GroupRec>(); }
            var vis = all.Where(g => g.Owner.Length == 0 || g.Owner == AsmApp.UserKey).ToList();
            foreach (GroupTree.Node n in GroupTree.Flatten(vis, null))
            {
                GroupRec g = n.G;
                bool openable = !n.HasChildren || GroupTree.HasSlots(g);
                ToolStripMenuItem it = Asm.Item(m, new string(' ', n.Depth * 4) + g.Name.Replace("&", "&&"), delegate { LoadGroup(g); });
                it.Enabled = openable;
                it.Checked = currentView != null && currentView.Id == g.Id;
            }
            if (m.Items.Count == 0) Asm.Item(m, "No views yet (right-click an image area to save one)", delegate { }).Enabled = false;
            Asm.StyleMenu(m);
            m.Show(viewSelect, new Point(0, viewSelect.Height));
        }

        void SetView(GroupRec g)
        {
            currentView = g;
            viewSelect.Text = g == null ? "Select view" : g.Name;
            if (btnReload != null) btnReload.Enabled = g != null;
        }

        void ReloadView()
        {
            if (currentView == null) return;
            GroupRec g = null;
            try { g = AsmDb.GetGroup(currentView.Id); }
            catch (Exception ex) { Log.Write("Reload view: " + ex.Message); }
            if (g != null) LoadGroup(g);
            else SetView(null);
        }

        void ClearView()
        {
            StopSequence();
            ExitPlayback();
            Grid.ClearAll();
            SetView(null);
        }

        void BuildShortcuts()
        {
            shortcutHost.Controls.Clear();
            shortcutBtns.Clear();
            string[] ids = (AppSettings.Current.LayoutShortcuts ?? "").Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in ids)
            {
                string id = raw.Trim();
                if (!ScreenLayout.Exists(id)) continue;
                var b = new AsmButton();
                int cnt = ScreenLayout.ById(id).Count;
                b.GridN = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(cnt)));
                b.Borderless = true;
                b.Size = new Size(Asm.S(34), ToolH);
                b.IconPad = Asm.S(2);
                b.Margin = new Padding(0, 0, Asm.S(1), 0);
                b.Tag = id;
                tips.SetToolTip(b, "Layout " + id);
                string cap = id;
                b.Click += delegate { SetLayout(cap); };
                shortcutHost.Controls.Add(b);
                shortcutBtns.Add(b);
            }
            UpdateShortcutState();
            FitToolbar();
        }

        void UpdateShortcutState()
        {
            foreach (AsmButton b in shortcutBtns) b.Highlight = string.Equals(b.Tag as string, Grid.Layout.Id, StringComparison.OrdinalIgnoreCase);
            foreach (AsmButton b in shortcutBtns) b.Invalidate();
        }

        void ShowLayoutMenu(Control anchor)
        {
            LayoutPicker.Show(anchor, AppSettings.Current.OpMaxAreas, Grid.Layout.Id, delegate(ScreenLayout l) { SetLayout(l.Id); });
        }

        public void SetLayout(string id)
        {
            if (!ScreenLayout.Exists(id)) return;
            StopSequenceKeepIndicator();
            Grid.SetLayout(ScreenLayout.ById(id));
            SetView(null);
            AppSettings.Current.OpLayout = id;
            try { AppSettings.Current.Save(); } catch { }
            UpdateShortcutState();
        }

        void DoStill()
        {
            ViewCell c = Grid.Selected;
            if (c == null || c.CurrentImage == null) return;
            if (!AsmApp.Can(Perm.StillPrint)) { MessageBox.Show("You do not have permission to save or print images."); return; }
            string p = Stills.Save(c.CurrentImage, Dir.Title(c.NvrId, c.Channel));
            if (p != null) lblInfo.Text = "Saved: " + p;
        }

        void DoPrint()
        {
            ViewCell c = Grid.Selected;
            if (c == null || c.CurrentImage == null) return;
            if (!AsmApp.Can(Perm.StillPrint)) { MessageBox.Show("You do not have permission to save or print images."); return; }
            Stills.Print(c.CurrentImage, Dir.Title(c.NvrId, c.Channel));
        }

        // =============== status bar ===============

        Label SB(string text, int w, DockStyle d)
        {
            var l = new Label();
            l.Text = text;
            l.Width = Asm.S(w);
            l.Dock = d;
            l.TextAlign = ContentAlignment.MiddleCenter;
            l.ForeColor = Asm.Text;
            l.Font = Asm.F(8.5f, true);
            l.Tag = "nostyle";
            return l;
        }

        void BuildStatusBar()
        {
            lblInfo.Dock = DockStyle.Fill;
            lblInfo.ForeColor = Asm.Muted;
            lblInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblInfo.Font = Asm.F(8.5f, false);
            lblInfo.Tag = "nostyle";
            lblInfo.AutoEllipsis = true;

            Label[] ls = { lblTime, lblSeq, lblStep, lblMode, lblErr, lblAlm, lblLoad };
            string[] txt = { "", "", "", "LIVE", "ERR 0", "ALM 0", "" };
            int[] w = { 150, 50, 60, 70, 64, 64, 230 };
            statusBar.Controls.Add(lblInfo);
            for (int i = 0; i < ls.Length; i++)
            {
                Label l = ls[i];
                l.Text = txt[i];
                l.Width = Asm.S(w[i]);
                l.Dock = DockStyle.Right;
                l.TextAlign = ContentAlignment.MiddleCenter;
                l.ForeColor = Asm.Text;
                l.Font = Asm.F(8.5f, true);
                l.Tag = "nostyle";
                statusBar.Controls.Add(l);
            }
            lblAlm.Cursor = Cursors.Hand;
            lblErr.Cursor = Cursors.Hand;
            lblAlm.Click += delegate { almCount = 0; ShowSection("alm"); UpdateStatus(); };
            lblErr.Click += delegate { errCount = 0; ShowSection("derr"); UpdateStatus(); };
        }

        void OnEventAdded(string kind, LogEntry e)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed) return;
                    if (kind == IproNvrTool.Events.Alarm) almCount++;
                    else errCount++;
                    UpdateStatus();
                });
            }
            catch (InvalidOperationException) { }
        }

        void UpdateStatus()
        {
            lblAlm.Text = "ALM " + almCount;
            lblAlm.BackColor = almCount > 0 ? Asm.Danger : Asm.Panel;
            lblErr.Text = "ERR " + errCount;
            lblErr.BackColor = errCount > 0 ? Asm.Warn : Asm.Panel;
            bool pb = Grid.PlaybackMode;
            string mode = "LIVE";
            DateTime? t = null;
            int step = 1;
            if (pb)
            {
                mode = "PLAY";
                foreach (PlaybackEngine e in engines.Values)
                {
                    if (e.Mode == "PAUSE") mode = "PAUSE";
                    else if (e.Mode == "FF") mode = "FF";
                    else if (e.Mode == "REW") mode = "REW";
                    else if (e.Mode == "BPLAY") mode = "REV";
                    DateTime? shown = e.ShownUtc;
                    if (shown.HasValue && !t.HasValue) t = shown.Value.ToLocalTime();
                    step = Math.Max(step, e.FfStep);
                }
            }
            lblMode.Text = mode;
            lblMode.BackColor = pb ? Asm.BarOpen : Asm.Panel;
            double spd = 1;
            foreach (PlaybackEngine e2 in engines.Values) { spd = e2.Speed; break; }
            lblStep.Text = pb && step > 1 ? "x" + step : (pb && spd != 1 && (mode == "PLAY" || mode == "REV") ? "x" + spd.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "");
            lblSeq.Text = seq != null ? "SEQ" : "";
            lblSeq.BackColor = seq != null ? Asm.Ok : Asm.Panel;
            lblSeq.ForeColor = seq != null ? Color.Black : Asm.Text;
            lblTime.Text = Asm.FormatTime(pb ? (t.HasValue ? t.Value : DateTime.Now) : DateTime.Now);
            PlaybackEngine first = pb ? engines.Values.FirstOrDefault() : null;
            ViewCell sel = Grid.Selected;
            scrub.SetState(pb, first != null ? first.Mode : "STOP", first != null ? first.Speed : 1, first != null ? first.FfStep : 1,
                pb && sel != null && sel.HasCamera ? Dir.Title(sel.NvrId, sel.Channel) : "");
            if (pb && sel != null && sel.HasCamera) scrub.SetRecordingCamera(Dir.Nvr(sel.NvrId), sel.Channel);
            else scrub.SetRecordingCamera(null, 0);
            if (pb && t.HasValue) scrub.SetPosition(t.Value, false);
            lblLoad.Text = AppLifecycle.LoadText();
        }

        // =============== operation panel ===============

        AsmButton OpBtn(AsmIcon icon, string label, string tip, EventHandler click, int w)
        {
            var b = new AsmButton();
            b.Icon = icon;
            b.Label = label;
            b.Width = Asm.S(w);
            b.Height = Asm.S(28);
            b.Margin = new Padding(2);
            if (!string.IsNullOrEmpty(tip)) tips.SetToolTip(b, tip);
            if (click != null) b.Click += click;
            return b;
        }

        AsmButton HoldBtn(string label, string tip, int dz, string ctl)
        {
            var b = OpBtn(AsmIcon.None, label, tip, null, 54);
            b.MouseDown += delegate
            {
                if (ctl != null) { SendCtl(ctl); return; }
                holdZoom = dz * trkZoom.Value;
                holdPan = 0; holdTilt = 0;
                BeginHold();
                SendMove(0, 0, holdZoom);
                holdTimer.Start();
            };
            b.MouseUp += delegate { if (ctl == null) StopHold(); };
            return b;
        }

        static Label OpLab(string t)
        {
            var l = new Label();
            l.Text = t;
            l.ForeColor = Asm.Muted;
            l.AutoSize = true;
            l.Margin = new Padding(6, 8, 2, 0);
            l.Tag = "nostyle";
            return l;
        }

        void BuildOperationPanel()
        {
            opTabs = new VTabs();
            opTabs.Dock = DockStyle.Fill;
            var tCam = new Panel(); tCam.Tag = "nostyle";
            var tHdd = new Panel(); tHdd.Tag = "nostyle";
            tCam.BackColor = Asm.Bg;
            tHdd.BackColor = Asm.Panel2;
            opTabs.AddPage("Camera", tCam);
            opTabs.AddPage("HDD", tHdd);
            opPanel.Controls.Add(opTabs);
            // tab HDD memakai tombol kecil: panel dipendekkan supaya area gambar lebih luas
            opTabs.SelectedChanged += delegate { opPanel.Height = opTabs.SelectedIndex == 1 ? HddPage.PanelHeight : Asm.S(181); };

            // ---- Camera ----
            pad = new PtzPad();
            pad.Width = Asm.S(130);
            pad.Move += delegate(int dx, int dy, double frac)
            {
                int sp = Math.Max(1, (int)Math.Round(frac * trkSpeed.Maximum));
                holdPan = dx * sp; holdTilt = dy * sp; holdZoom = 0;
                BeginHold();
                SendMove(holdPan, holdTilt, 0);
                holdTimer.Start();
            };
            pad.Released += delegate { StopHold(); };

            var cp = new Panel();
            cp.Dock = DockStyle.Fill;
            cp.Tag = "nostyle";
            cp.BackColor = Asm.Bg;
            Action<string, int, int, int> cap = delegate(string t, int x, int y, int w)
            {
                var l = new CapLabel();
                l.Caption = t;
                l.SetBounds(Asm.S(x), Asm.S(y), Asm.S(w), Asm.S(18));
                cp.Controls.Add(l);
            };
            Func<AsmButton, int, int, int, int, AsmButton> put = delegate(AsmButton b, int x, int y, int bw, int bh)
            {
                b.SetBounds(Asm.S(x), Asm.S(y), Asm.S(bw), Asm.S(bh));
                b.Margin = new Padding(0);
                b.Font = Asm.F(11.5f, false);
                cp.Controls.Add(b);
                return b;
            };

            // Zoom / Focus
            put(HoldBtn("Wide -", "Zoom out (hold)", -1, null), 8, 11, 76, 56);
            btnCenter = OpBtn(AsmIcon.None, "Center", "Click the image to center the camera on that point", null, 76);
            btnCenter.Toggle = true;
            put(btnCenter, 88, 11, 76, 56);
            put(HoldBtn("Tele +", "Zoom in (hold)", 1, null), 168, 11, 76, 56);
            cap("Zoom", 8, 69, 236);
            put(HoldBtn("Auto", "Auto focus", 0, "CMD=FOCUS&CTRL=AUTO&CTRL=START"), 8, 104, 76, 56);
            put(HoldBtn("Near", "Focus near", 0, "CMD=FOCUS&CTRL=NEAR&CTRL=START"), 88, 104, 76, 56);
            put(HoldBtn("Far", "Focus far", 0, "CMD=FOCUS&CTRL=FAR&CTRL=START"), 168, 104, 76, 56);
            cap("Focus", 8, 161, 236);

            // Brightness + kecepatan
            put(HoldBtn("-", "Close iris", 0, "CMD=IRIS&CTRL=CLOSE&CTRL=START"), 262, 11, 76, 56);
            put(HoldBtn("Reset", "Iris reset", 0, "CMD=IRIS&CTRL=RESET&CTRL=START"), 342, 11, 76, 56);
            put(HoldBtn("+", "Open iris", 0, "CMD=IRIS&CTRL=OPEN&CTRL=START"), 422, 11, 76, 56);
            cap("Brightness", 262, 69, 236);
            var l1 = new Label(); l1.Text = "Speed"; l1.ForeColor = Asm.Muted; l1.Tag = "nostyle"; l1.SetBounds(Asm.S(262), Asm.S(108), Asm.S(70), Asm.S(20)); cp.Controls.Add(l1);
            trkSpeed = new TrackBar();
            trkSpeed.Minimum = 1; trkSpeed.Maximum = 16; trkSpeed.Value = 8; trkSpeed.TickStyle = TickStyle.None;
            trkSpeed.SetBounds(Asm.S(336), Asm.S(104), Asm.S(162), Asm.S(28)); cp.Controls.Add(trkSpeed);
            var l2 = new Label(); l2.Text = "Zoom spd"; l2.ForeColor = Asm.Muted; l2.Tag = "nostyle"; l2.SetBounds(Asm.S(262), Asm.S(138), Asm.S(70), Asm.S(20)); cp.Controls.Add(l2);
            trkZoom = new TrackBar();
            trkZoom.Minimum = 1; trkZoom.Maximum = 16; trkZoom.Value = 8; trkZoom.TickStyle = TickStyle.None;
            trkZoom.SetBounds(Asm.S(336), Asm.S(134), Asm.S(162), Asm.S(28)); cp.Controls.Add(trkZoom);

            // pad PTZ
            pad.Dock = DockStyle.None;
            pad.SetBounds(Asm.S(516), Asm.S(12), Asm.S(150), Asm.S(150));
            cp.Controls.Add(pad);

            // Preset
            numPreset = new NumericUpDown();
            numPreset.Minimum = 1; numPreset.Maximum = 256; numPreset.Value = 1;
            numPreset.BackColor = Asm.Panel; numPreset.ForeColor = Asm.Text;
            numPreset.SetBounds(Asm.S(682), Asm.S(8), Asm.S(168), Asm.S(26)); cp.Controls.Add(numPreset);
            put(OpBtn(AsmIcon.None, "Go", "Go to preset", delegate { SendCtl("CMD=PRESET&NO=" + (int)numPreset.Value); }, 80), 682, 38, 82, 36);
            put(OpBtn(AsmIcon.None, "Program", "Save the current position as this preset", delegate
            {
                if (MessageBox.Show("Save the current camera position as preset " + (int)numPreset.Value + "?", "Preset", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    SendCtl("CMD=PRESETPRG&NO=" + (int)numPreset.Value);
            }, 80), 768, 38, 82, 36);
            cap("Preset", 682, 76, 168);

            // AUX
            cmbAux = new ComboBox();
            cmbAux.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbAux.Items.AddRange(new object[] { "AUX1", "AUX2", "AUX3", "AUX4", "AUX5", "AUX6", "AUX7", "AUX8" });
            cmbAux.SelectedIndex = 0;
            cmbAux.BackColor = Asm.Panel; cmbAux.ForeColor = Asm.Text; cmbAux.FlatStyle = FlatStyle.Flat;
            cmbAux.SetBounds(Asm.S(682), Asm.S(100), Asm.S(168), Asm.S(26)); cp.Controls.Add(cmbAux);
            put(OpBtn(AsmIcon.None, "Open", "AUX open", delegate { SendCtl("CMD=" + cmbAux.SelectedItem + "&CTRL=OPEN"); }, 80), 682, 128, 82, 34);
            put(OpBtn(AsmIcon.None, "Close", "AUX close", delegate { SendCtl("CMD=" + cmbAux.SelectedItem + "&CTRL=CLOSE"); }, 80), 768, 128, 82, 34);
            cap("AUX", 682, 163, 168);
            tCam.Controls.Add(cp);

            // ---- HDD (kendali playback, tata letak ala ASM300; dibangun oleh HddPage, dipakai juga Live window) ----
            ComboBox cs; DateTimePicker dg;
            Panel h = HddPage.Build(tips, delegate(Action<PlaybackEngine> a) { Each(a); }, delegate(int d) { SkipBy(d); },
                delegate(DateTime u) { PlayAtUtc(u); }, delegate { GoLive(); }, delegate { QuickDownload(SelectedRef()); }, out cs, out dg);
            cmbSkip = cs; dtpGo = dg;
            tHdd.Controls.Add(h);
        }

        int SkipSeconds()
        {
            int[] s = { 10, 30, 60, 300, 600, 1800, 3600 };
            return s[Math.Max(0, cmbSkip.SelectedIndex)];
        }

        void SkipBy(int dir)
        {
            int sec = SkipSeconds() * dir;
            Each(delegate(PlaybackEngine e) { e.Skip(sec); });
        }

        void Each(Action<PlaybackEngine> a)
        {
            if (!Grid.PlaybackMode) return;
            foreach (PlaybackEngine e in new List<PlaybackEngine>(engines.Values)) a(e);
        }

        static void EnableExceptLabels(Control root, bool on)
        {
            foreach (Control k in root.Controls)
            {
                if (k is Label) continue;
                if (k is Panel) { k.Enabled = true; EnableExceptLabels(k, on); }
                else k.Enabled = on;
            }
        }

        void UpdateOpPanelState()
        {
            ViewCell c = Grid.Selected;
            bool cam = c != null && c.HasCamera && !c.Playback && AsmApp.Can(Perm.Camera);
            EnableExceptLabels(opTabs.Pages[0], cam);
            EnableExceptLabels(opTabs.Pages[1], AsmApp.Can(Perm.Playback));
        }

        // =============== PTZ ===============

        bool NeedCam(out NvrRecord nvr, out int ch)
        {
            nvr = null; ch = 0;
            ViewCell c = Grid.Selected;
            if (c == null || !c.HasCamera || c.Playback) return false;
            if (!AsmApp.Can(Perm.Camera)) return false;
            nvr = Dir.Nvr(c.NvrId);
            ch = c.Channel;
            return nvr != null;
        }

        void BeginHold()
        {
            NvrRecord n; int c;
            if (holdNvr == null && NeedCam(out n, out c)) { holdNvr = n; holdCh = c; }
        }

        void SendMove(int pan, int tilt, int zoom)
        {
            NvrRecord nvr; int ch;
            if (holdNvr != null) { nvr = holdNvr; ch = holdCh; }
            else if (!NeedCam(out nvr, out ch)) return;
            ptz.Post(delegate
            {
                NvrSession s = Pool.Control(nvr);
                s.EnsureLogin();
                s.Cmd("directctrl.cgi", "CH=" + ch + "&PAN=" + pan + "&TILT=" + tilt + "&ZOOM=" + zoom + "&PC=AS60");
            });
        }

        void SendCtl(string query)
        {
            NvrRecord nvr; int ch;
            if (!NeedCam(out nvr, out ch)) return;
            ptz.Post(delegate
            {
                NvrSession s = Pool.Control(nvr);
                s.EnsureLogin();
                s.Cmd("camctl.cgi", "CH=" + ch + "&" + query + "&PC=AS60");
            });
        }

        void StopHold()
        {
            holdTimer.Stop();
            holdPan = holdTilt = holdZoom = 0;
            SendMove(0, 0, 0);
            holdNvr = null;
        }

        // =============== grid ===============

        void WireGrid()
        {
            Grid.SelectionChanged += delegate
            {
                UpdateOpPanelState();
                qpPanel.RefreshCamera();
                dlPanel.RefreshCamera();
            };
            Grid.CamerasChanged += delegate
            {
                qpPanel.RefreshCamera(); dlPanel.RefreshCamera(); UpdateOpPanelState();
                if (playbackTab && !Grid.PlaybackMode) QueueAutoPlay();
            };
            Grid.MaximizedChanged += delegate { if (Grid.PlaybackMode) SyncEngines(true); };
            Grid.CellAssigned += delegate(int idx, long nid, int ch) { if (Grid.PlaybackMode) SyncEngines(true); };
            Grid.CellUnassigned += delegate(int idx) { if (Grid.PlaybackMode) SyncEngines(false); };
            Grid.QuickDownloadRequested += delegate(CamRef r) { QuickDownload(r); };
            Grid.RegisterLayoutRequested += delegate { RegisterLayout(); };
            Grid.CellImageClicked += delegate(ViewCell c, PointF p)
            {
                if (!btnCenter.Checked || c.Playback) return;
                int x = (int)Math.Round(p.X * 32);
                int y = (int)Math.Round(p.Y * 32);
                SendCtl("CMD=CENTERING&CTRL=START&X=" + x + "&Y=" + y);
            };
        }

        public CamRef SelectedRef()
        {
            ViewCell c = Grid.Selected;
            return c == null ? null : c.Ref;
        }

        /// <summary>Taruh kamera di area terpilih (pindah ke area kosong berikutnya setelahnya).</summary>
        public void PutCamera(CamRef r)
        {
            if (!AsmApp.Can(Perm.Live) && !Grid.PlaybackMode && !playbackTab) { MessageBox.Show("You do not have live permission."); return; }
            StopSequenceKeepIndicator();
            int i = Grid.SelectedIndex;
            if (i < 0) i = 0;
            // tab Playback dengan view kosong: kamera langsung diputar, tidak lewat live
            bool start = playbackTab && !Grid.PlaybackMode && AsmApp.Can(Perm.Playback);
            if (start) Grid.SetPlaybackMode(true);
            Grid.Assign(i, r.NvrId, r.Channel, true);
            int next = -1;
            for (int k = 1; k <= Grid.Cells.Count; k++)
            {
                int j = (i + k) % Grid.Cells.Count;
                if (!Grid.Cells[j].HasCamera) { next = j; break; }
            }
            if (next >= 0) Grid.Select(next);
            if (start) PlayAtUtc(resumeUtc ?? DateTime.UtcNow.AddMinutes(-5));
        }

        public void ShowCamera(NvrRecord nvr, CameraRecord cam)
        {
            GoLive();
            PutCamera(new CamRef(nvr.Id, cam.Channel));
        }

        public void PlayCameraAt(CamRef r, DateTime utc)
        {
            if (!AsmApp.Can(Perm.Playback)) { MessageBox.Show("You do not have playback permission."); return; }
            if (!Grid.Contains(r.NvrId, r.Channel))
            {
                int i = Grid.SelectedIndex;
                if (i < 0) i = 0;
                Grid.Assign(i, r.NvrId, r.Channel, true);
                Grid.Select(i);
            }
            PlayAtUtc(utc);
        }

        void OpenLogEntry(LogEntry e, bool playback)
        {
            if (e.NvrId == 0 || e.Channel <= 0) return;
            NvrRecord nvr = Dir.Nvr(e.NvrId);
            if (nvr == null) return;
            if (playback) PlayCameraAt(new CamRef(e.NvrId, e.Channel), e.Time.ToUniversalTime());
            else { GoLive(); PutCamera(new CamRef(e.NvrId, e.Channel)); }
        }

        void QuickDownload(CamRef r)
        {
            if (r == null) { MessageBox.Show("Select an image area that contains a camera."); return; }
            DateTime at = DateTime.Now;
            if (Grid.PlaybackMode)
            {
                PlaybackEngine e;
                if (engines.TryGetValue(r.NvrId, out e) && e.CurUtc.HasValue) at = e.CurUtc.Value.ToLocalTime();
            }
            ShowSection("dl");
            dlPanel.Quick(r, at, !Grid.PlaybackMode);
        }

        // =============== group / sequence ===============

        /// <summary>Buka view. Di tab Playback, view baru langsung diputar pada posisi waktu yang sama.</summary>
        void LoadGroup(GroupRec g)
        {
            bool keep = playbackTab;
            StopSequenceKeepIndicator();
            ExitPlayback();
            Grid.SetLayout(ScreenLayout.ById(g.Layout));
            bool play = keep && AsmApp.Can(Perm.Playback) && g.Slots.Any(x => x != null);
            if (play) Grid.SetPlaybackMode(true);       // langsung playback, tanpa membuka stream live
            Grid.LoadSlots(g.Slots);
            AppSettings.Current.OpLayout = g.Layout;
            UpdateShortcutState();
            SetView(g);
            lblInfo.Text = "View: " + g.Name;
            if (play) PlayAtUtc(resumeUtc ?? DateTime.UtcNow.AddMinutes(-5));
        }

        void RegisterLayout()
        {
            string name = Ui.Ask("Save view", "View name:", "");
            if (string.IsNullOrWhiteSpace(name)) return;
            var g = new GroupRec();
            g.Name = name.Trim();
            g.Layout = Grid.Layout.Id;
            g.Slots = Grid.Slots();
            g.Owner = AsmApp.User != null && AsmApp.User.UseGroup && !AsmApp.User.IsAdmin ? AsmApp.User.Name : "";
            try
            {
                AsmDb.SaveGroup(g);
                grpPanel.Reload();
                ShowSection("grp");
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Views"); }
        }

        public void StartSequence(SeqRec s)
        {
            if (s.Steps.Count == 0) { MessageBox.Show("This sequence has no steps yet."); return; }
            GoLive();              // sequence berjalan di tampilan live
            seq = s;
            seqIndex = -1;
            SeqNext();
        }

        void SeqNext()
        {
            if (seq == null || seq.Steps.Count == 0) { StopSequence(); return; }
            seqIndex = (seqIndex + 1) % seq.Steps.Count;
            SeqStep st = seq.Steps[seqIndex];
            GroupRec g = AsmDb.GetGroup(st.GroupId);
            if (g != null)
            {
                SeqRec keep = seq;
                if (Grid.PlaybackMode) ExitPlayback();
                Grid.SetLayout(ScreenLayout.ById(g.Layout));
                Grid.LoadSlots(g.Slots);
                UpdateShortcutState();
                SetView(g);
                lblInfo.Text = "Sequence " + keep.Name + ": " + g.Name;
            }
            seqTimer.Stop();
            seqTimer.Interval = Math.Max(1, st.Seconds) * 1000;
            seqTimer.Start();
        }

        public void StopSequence()
        {
            seqTimer.Stop();
            seq = null;
            UpdateStatus();
        }

        void StopSequenceKeepIndicator()
        {
            if (seq != null) StopSequence();
        }

        // =============== playback ===============

        void SetTab(bool pb)
        {
            playbackTab = pb;
            fp.SetShown("qpb", pb);
            fp.SetShown("dl", pb || (dlPanel != null && dlPanel.Busy));
            if (TabModeChanged != null) TabModeChanged();
        }

        /// <summary>Tab Playback: putar kamera di view mulai 5 menit lalu; view kosong menunggu kamera ditambahkan.</summary>
        public void GoPlayback()
        {
            if (!AsmApp.Can(Perm.Playback))
            {
                MessageBox.Show("You do not have playback permission.");
                if (TabModeChanged != null) TabModeChanged();
                return;
            }
            StopSequenceKeepIndicator();
            SetTab(true);
            if (Grid.PlaybackMode) return;
            if (Grid.Cells.Any(c => c.HasCamera)) PlayAtUtc(DateTime.UtcNow.AddMinutes(-5));
            else lblInfo.Text = "Add a camera to the view to start playback.";
        }

        /// <summary>Tab Live.</summary>
        public void GoLive()
        {
            SetTab(false);
            ExitPlayback();
            resumeUtc = null;
        }

        void QueueAutoPlay()
        {
            if (autoPlayQueued || !IsHandleCreated) return;
            autoPlayQueued = true;
            BeginInvoke((Action)delegate
            {
                autoPlayQueued = false;
                if (IsDisposed || !playbackTab || Grid.PlaybackMode || !Grid.Cells.Any(c => c.HasCamera)) return;
                PlayAtUtc(resumeUtc ?? DateTime.UtcNow.AddMinutes(-5));
            });
        }

        DateTime? CurrentUtc()
        {
            foreach (PlaybackEngine e in engines.Values) if (e.CurUtc.HasValue) return e.CurUtc;
            return null;
        }

        void SyncEngines(bool resume)
        {
            var byNvr = new Dictionary<long, List<int>>();
            int mx = Grid.MaximizedIndex;
            foreach (ViewCell c in Grid.Cells)
            {
                if (!c.HasCamera) continue;
                if (mx >= 0 && c.Index != mx) { if (!byNvr.ContainsKey(c.NvrId)) byNvr[c.NvrId] = new List<int>(); continue; }   // di-pause
                List<int> l;
                if (!byNvr.TryGetValue(c.NvrId, out l)) { l = new List<int>(); byNvr[c.NvrId] = l; }
                l.Add(c.Channel);
            }
            DateTime? at = CurrentUtc();
            foreach (long id in new List<long>(engines.Keys))
            {
                if (!byNvr.ContainsKey(id))
                {
                    engines[id].Dispose();
                    engines.Remove(id);
                }
            }
            foreach (KeyValuePair<long, List<int>> kv in byNvr)
            {
                PlaybackEngine e;
                bool isNew = false;
                if (!engines.TryGetValue(kv.Key, out e))
                {
                    NvrRecord nvr = Dir.Nvr(kv.Key);
                    if (nvr == null) continue;
                    if ((NvrDrivers.For(nvr).Capabilities & NvrCaps.Playback) == 0)
                    {
                        Log.Write("Playback belum didukung untuk merek " + NvrDrivers.For(nvr).BrandName + " (" + nvr.Name + ")");
                        continue;
                    }
                    e = PlaybackEngine.Create(nvr);
                    long nid = kv.Key;
                    e.Frame += delegate(int ch, byte[] jpg) { OnPlaybackFrame(nid, ch, jpg); };
                    e.ChannelStatus += delegate(int ch, string msg)
                    {
                        try
                        {
                            if (IsHandleCreated && !IsDisposed)
                                BeginInvoke((Action)delegate
                                {
                                    foreach (ViewCell c in Grid.Cells)
                                        if (c.Playback && c.NvrId == nid && c.Channel == ch) c.SetPlaybackMessage(msg);
                                });
                        }
                        catch { }
                    };
                    e.StatusChanged += delegate(string st)
                    {
                        try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)delegate { lblInfo.Text = "Playback: " + st; }); } catch { }
                    };
                    e.DecodeWidthProvider = delegate
                    {
                        int w = 0, mxi = Grid.MaximizedIndex;
                        foreach (ViewCell c in Grid.Cells) { if (mxi >= 0 && c.Index != mxi) continue; w = Math.Max(w, c.Width); }
                        if (w <= 0) w = 640;
                        return Math.Max(320, Math.Min(2560, w));
                    };
                    engines[kv.Key] = e;
                    isNew = true;
                }
                e.SetChannels(kv.Value);
                if (resume && !isNew && kv.Value.Count > 0 && e.Active && e.CurUtc.HasValue) e.Resume(e.CurUtc.Value);
                else if (resume && isNew && kv.Value.Count > 0 && at.HasValue) e.GotoUtc(at.Value);   // NVR lain ditambahkan saat playback: ikut waktu yang sama
            }
        }

        void OnPlaybackFrame(long nvrId, int ch, byte[] jpg)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    foreach (ViewCell c in Grid.Cells)
                        if (c.Playback && c.NvrId == nvrId && c.Channel == ch) c.ShowFrame(jpg);
                });
            }
            catch { }
        }

        void PlayAtUtc(DateTime utc)
        {
            if (!AsmApp.Can(Perm.Playback)) { MessageBox.Show("You do not have playback permission."); return; }
            StopSequenceKeepIndicator();
            if (!Grid.PlaybackMode)
            {
                Grid.SetPlaybackMode(true);
            }
            SyncEngines(false);
            if (engines.Count == 0) { Grid.SetPlaybackMode(false); UpdateStatus(); MessageBox.Show("There is no camera in the view that supports playback."); return; }
            SetTab(true);
            resumeUtc = utc;
            foreach (PlaybackEngine e in engines.Values) e.GotoUtc(utc);
            UpdateStatus();
            scrub.SetPosition(utc.ToLocalTime(), true);
            opTabs.SelectedIndex = 1;
            UpdateOpPanelState();
        }

        public void ExitPlayback()
        {
            if (!Grid.PlaybackMode) return;
            resumeUtc = CurrentUtc() ?? resumeUtc;
            foreach (PlaybackEngine e in engines.Values) e.Dispose();
            engines.Clear();
            Grid.SetPlaybackMode(false);
            lblInfo.Text = "";                        // jangan tinggalkan teks "Playback: ..." di tampilan live
            opTabs.SelectedIndex = 0;
            UpdateOpPanelState();
            UpdateStatus();
        }

        // =============== umum ===============

        public void ApplyStartup()
        {
            AppSettings s = AppSettings.Current;
            string g = s.OpStartGroup ?? "";
            string q = s.OpStartSequence ?? "";
            try
            {
                if (g.Length > 0)
                {
                    foreach (GroupRec x in AsmDb.ListGroups()) if (x.Name == g) { LoadGroup(x); return; }
                }
                if (q.Length > 0)
                {
                    foreach (SeqRec x in AsmDb.ListSequences()) if (x.Name == q) { StartSequence(x); return; }
                }
            }
            catch (Exception ex) { Log.Write("Startup group/sequence: " + ex.Message); return; }
            // tidak ada group/sequence awal: pulihkan tampilan terakhir sebelum aplikasi mati
            if (Grid.RestoreState())
            {
                AppSettings.Current.OpLayout = Grid.Layout.Id;
                UpdateShortcutState();
                lblInfo.Text = "Last view restored";
            }
        }

        public void RefreshFromSettings()
        {
            BuildShortcuts();
            FitLeftCell();
            devTree.Rebuild();
            grpPanel.Reload();
            seqPanel.Reload();
        }

        public void ShowSection(string key)
        {
            if (!fp.Visible) ToggleLeft();
            fp.Open(key);
        }

        public void ReloadLists()
        {
            devTree.Rebuild();
            grpPanel.Reload();
            seqPanel.Reload();
        }

        public void Shutdown()
        {
            uiTimer.Stop();
            seqTimer.Stop();
            holdTimer.Stop();
            foreach (PlaybackEngine e in engines.Values) e.Dispose();
            engines.Clear();
            Grid.StopAll();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                IproNvrTool.Events.Added -= OnEventAdded;
                Shutdown();
                holdTimer.Dispose(); uiTimer.Dispose(); seqTimer.Dispose();
                ptz.Close();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
