using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Tombol jendela (minimize / restore / close), digambar sendiri.</summary>
    public class WinButton : Control
    {
        public enum Kind { Min, Max, Restore, Close }
        public Kind K;
        bool hot;
        public WinButton(Kind k)
        {
            K = k;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            Tag = "nostyle";
            Size = new Size(Asm.S(46), Asm.S(40));
            Cursor = Cursors.Hand;
        }
        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(hot ? (K == Kind.Close ? Color.FromArgb(196, 43, 28) : Asm.BarHot) : Asm.Chrome);
            using (var p = new Pen(Asm.Text, Math.Max(1.5f, Asm.S(2) * 0.75f)))
            {
                int cx = Width / 2, cy = Height / 2, d = Asm.S(6);
                switch (K)
                {
                    case Kind.Min: g.DrawLine(p, cx - d, cy + d / 2, cx + d, cy + d / 2); break;
                    case Kind.Max: g.DrawRectangle(p, cx - d, cy - d, 2 * d, 2 * d); break;
                    case Kind.Restore:
                        g.DrawRectangle(p, cx - d, cy - d + Asm.S(3), 2 * d - Asm.S(3), 2 * d - Asm.S(3));
                        g.DrawLines(p, new[] { new Point(cx - d + Asm.S(3), cy - d + Asm.S(3)), new Point(cx - d + Asm.S(3), cy - d), new Point(cx + d, cy - d), new Point(cx + d, cy + d - Asm.S(3)), new Point(cx + d - Asm.S(3), cy + d - Asm.S(3)) });
                        break;
                    case Kind.Close:
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        g.DrawLine(p, cx - d, cy - d, cx + d, cy + d); g.DrawLine(p, cx - d, cy + d, cx + d, cy - d); break;
                }
            }
        }
    }

    /// <summary>MaximizedBounds untuk form tanpa bingkai. Lokasinya harus RELATIF terhadap sudut monitor tempat form berada
    /// (bukan koordinat layar mutlak), kalau tidak, di monitor ke-2 jendela ter-maximize di luar layar (hilang).</summary>
    public static class AsmScreen
    {
        public static Rectangle MaxBounds(Screen sc, bool full)
        {
            Rectangle area = full ? sc.Bounds : sc.WorkingArea;
            return new Rectangle(area.X - sc.Bounds.X, area.Y - sc.Bounds.Y, area.Width, area.Height);
        }
    }

    /// <summary>Baris judul gaya Smart Client: ikon dan nama aplikasi di kiri, tanggal/jam di tengah.</summary>
    public class TitleStrip : Control
    {
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        Image appIcon;

        public TitleStrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            Tag = "nostyle";
            try { Icon ic = AppIcon.Get(); if (ic != null) using (var small = new Icon(ic, 16, 16)) appIcon = small.ToBitmap(); }
            catch { }
            timer.Interval = 1000;
            timer.Tick += delegate { Invalidate(); };
            timer.Start();
        }

        public static string Title
        {
            get { return string.IsNullOrWhiteSpace(AppSettings.Current.AppTitle) ? "IPRONVR" : AppSettings.Current.AppTitle; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Asm.Chrome);
            int x = Asm.S(10);
            if (appIcon != null) { g.DrawImage(appIcon, x, (Height - 16) / 2, 16, 16); x += 16 + Asm.S(8); }
            string sub = AppSettings.Current.AppSubtitle ?? "";
            string t = Title + (sub.Trim().Length > 0 ? "  -  " + sub.Trim() : "");
            string clock = Asm.FormatTime(DateTime.Now);
            Size cs = TextRenderer.MeasureText(g, clock, Asm.F(9.5f, false));
            int cx = (Width - cs.Width) / 2;
            TextRenderer.DrawText(g, t, Asm.F(9.5f, false), new Rectangle(x, 0, Math.Max(0, cx - x - Asm.S(12)), Height), Asm.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, clock, Asm.F(9.5f, false), new Rectangle(cx, 0, cs.Width, Height), Asm.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); if (appIcon != null) { appIcon.Dispose(); appIcon = null; } }
            base.Dispose(disposing);
        }
    }

    public class LoginForm : Form
    {
        readonly TextBox txtName = new TextBox();
        readonly TextBox txtPass = new TextBox();
        public UserRec User;

        public LoginForm()
        {
            Text = "Login";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Asm.S(320), Asm.S(170));
            BackColor = Asm.Panel;
            var l1 = new Label(); l1.Text = "User name"; l1.Left = Asm.S(16); l1.Top = Asm.S(16); l1.AutoSize = true; l1.ForeColor = Asm.Text;
            txtName.Left = Asm.S(16); txtName.Top = Asm.S(38); txtName.Width = Asm.S(286);
            var l2 = new Label(); l2.Text = "Password"; l2.Left = Asm.S(16); l2.Top = Asm.S(68); l2.AutoSize = true; l2.ForeColor = Asm.Text;
            txtPass.Left = Asm.S(16); txtPass.Top = Asm.S(90); txtPass.Width = Asm.S(286); txtPass.UseSystemPasswordChar = true;
            var ok = new Button(); ok.Text = "Login"; ok.Left = Asm.S(16); ok.Top = Asm.S(124); ok.Width = Asm.S(110);
            ok.Click += delegate { Try(); };
            var cancel = new Button(); cancel.Text = "Exit"; cancel.Left = Asm.S(140); cancel.Top = Asm.S(124); cancel.Width = Asm.S(110);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.AddRange(new Control[] { l1, txtName, l2, txtPass, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
            Theme.ApplyTo(this, true);
        }

        void Try()
        {
            UserRec u = null;
            try { u = AsmDb.Login(txtName.Text.Trim(), txtPass.Text); }
            catch (Exception ex) { MessageBox.Show(ex.Message); return; }
            if (u == null) { MessageBox.Show("Incorrect user name or password.", "Login"); txtPass.Text = ""; return; }
            User = u;
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>Popup notifikasi kecil di pojok kanan bawah layar.</summary>
    public class NotifyForm : Form
    {
        static readonly List<NotifyForm> open = new List<NotifyForm>();

        public NotifyForm(string kind, LogEntry e)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(Asm.S(340), Asm.S(92));
            bool alarm = kind == IproNvrTool.Events.Alarm;
            BackColor = alarm ? Asm.Danger : Asm.Warn;
            var t = new Label();
            t.Dock = DockStyle.Fill;
            t.ForeColor = Color.Black;
            t.Padding = new Padding(Asm.S(10), Asm.S(6), Asm.S(30), 0);
            t.Font = Asm.F(9f, false);
            t.Text = (alarm ? "ALARM" : (kind == IproNvrTool.Events.Device ? "DEVICE ERROR" : "NETWORK ERROR")) + "   " + Asm.FormatTime(e.Time) + "\r\n" + e.Source + "\r\n" + e.Text;
            var x = new AsmButton(AsmIcon.Close, "Close", delegate { Close(); });
            x.Size = new Size(Asm.S(24), Asm.S(24));
            x.Location = new Point(Width - Asm.S(28), Asm.S(4));
            x.Borderless = true;
            x.IconColor = Color.Black;
            Controls.Add(x);
            Controls.Add(t);
            x.BringToFront();
            t.Click += delegate { Close(); };
        }

        public static void Show(string kind, LogEntry e)
        {
            var f = new NotifyForm(kind, e);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int n = open.Count;
            f.Location = new Point(wa.Right - f.Width - 8, wa.Bottom - (f.Height + 6) * (n + 1) - 6);
            open.Add(f);
            f.FormClosed += delegate
            {
                open.Remove(f);
                if (open.Count == 0) Buzzer.Stop();
            };
            f.Show();
            Buzzer.Start();
            f.Opacity = 0.96;
            if (open.Count > 6) open[0].Close();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public static void CloseAll()
        {
            foreach (NotifyForm f in new List<NotifyForm>(open)) f.Close();
            Buzzer.Stop();
        }
    }

    /// <summary>Jendela utama gaya XProtect Smart Client: baris judul, baris tab (Live, Playback, Sequence Explorer, Map, lalu Setup /
    /// jendela live tambahan), tombol Help / Log out / More di kanan.</summary>
    public class AsmMainForm : Form
    {
        const string TabLive = "opLive", TabPlayback = "opPlayback";
        readonly Panel tabRow = new Panel();
        readonly Panel host = new Panel();
        readonly AsmTabStrip strip = new AsmTabStrip();
        readonly Label lblUser = new Label();
        string current = "operation";
        readonly Dictionary<string, Control> views = new Dictionary<string, Control>();
        readonly Dictionary<string, Form> detached = new Dictionary<string, Form>();
        OperationView op;
        readonly System.Windows.Forms.Timer idleTimer = new System.Windows.Forms.Timer();
        DateTime lastInput = DateTime.Now;
        bool fullScreen;
        FormBorderStyle oldStyle;
        bool loggingOut;
        readonly System.Windows.Forms.Timer layoutTimer = new System.Windows.Forms.Timer();
        bool layoutReady;       // susunan jendela lama sudah dipulihkan, baru boleh dicatat lagi
        bool layoutFrozen;      // aplikasi sedang ditutup: jendela yang ikut tertutup jangan menghapus catatan
        string layoutSaved = "";

        class InputFilter : IMessageFilter
        {
            readonly AsmMainForm f;
            public InputFilter(AsmMainForm f) { this.f = f; }
            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg == 0x200 || m.Msg == 0x201 || m.Msg == 0x100 || m.Msg == 0x20A) f.lastInput = DateTime.Now;
                return false;
            }
        }

        public AsmMainForm()
        {
            Text = TitleStrip.Title;
            FormBorderStyle = FormBorderStyle.None;      // baris judul digambar sendiri (TitleStrip)
            if (AppIcon.Get() != null) base.Icon = AppIcon.Get();
            Width = 1480;
            Height = 900;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizedBounds = AsmScreen.MaxBounds(Screen.FromPoint(Cursor.Position), false);
            BackColor = Asm.Bg;
            KeyPreview = true;
            UiSmooth.Attach(this);

            host.Dock = DockStyle.Fill;
            host.BackColor = Asm.Bg;
            host.Tag = "nostyle";

            // ---- baris judul: nama aplikasi, jam, tombol jendela ----
            var title = new TitleStrip();
            title.Dock = DockStyle.Top;
            title.Height = Asm.S(32);
            topBar = title;
            var wClose = new WinButton(WinButton.Kind.Close); wClose.Dock = DockStyle.Right; wClose.Width = Asm.S(44);
            wClose.Click += delegate { Close(); };
            wMax = new WinButton(WinButton.Kind.Max); wMax.Dock = DockStyle.Right; wMax.Width = Asm.S(44);
            wMax.Click += delegate { ToggleMaximize(); };
            var wMin = new WinButton(WinButton.Kind.Min); wMin.Dock = DockStyle.Right; wMin.Width = Asm.S(44);
            wMin.Click += delegate { WindowState = FormWindowState.Minimized; };
            // urutan Dock kanan: yang ditambah terakhir paling kanan
            title.Controls.Add(wMin); title.Controls.Add(wMax); title.Controls.Add(wClose);
            MouseEventHandler dragDown = delegate(object o, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (e.Clicks == 2) { ToggleMaximize(); return; }
                if (WindowState == FormWindowState.Maximized) return;
                NativeMove(Handle);
            };
            title.MouseDown += dragDown;
            SetupView.SettingsApplied += delegate { OnUi(delegate { title.Invalidate(); Text = TitleStrip.Title; }); };

            // ---- baris tab, dengan nama user, Help, Log out, More di kanan ----
            tabRow.Dock = DockStyle.Top;
            tabRow.Height = Asm.S(40);
            tabRow.BackColor = Asm.Chrome;
            tabRow.Tag = "nostyle";
            strip.Dock = DockStyle.Fill;
            var right = new Panel(); right.Dock = DockStyle.Right; right.Tag = "nostyle"; right.BackColor = Asm.Border;
            right.Padding = new Padding(0, 0, 0, 1);              // garis bawah menyambung dengan baris tab
            right.Width = Asm.S(130 + 3 * 40 + 8);
            lblUser.Dock = DockStyle.Fill;
            lblUser.ForeColor = Asm.Text;
            lblUser.Font = Asm.F(9.5f, false);
            lblUser.TextAlign = ContentAlignment.MiddleRight;
            lblUser.Tag = "nostyle";
            lblUser.BackColor = Asm.Chrome;
            lblUser.AutoEllipsis = true;
            var icons = new FlowLayoutPanel(); icons.Dock = DockStyle.Right; icons.Width = Asm.S(3 * 40 + 8); icons.WrapContents = false;
            icons.Padding = new Padding(Asm.S(4), Asm.S(4), 0, 0); icons.Tag = "nostyle"; icons.BackColor = Asm.Chrome;
            icons.Controls.Add(TopIcon(AsmIcon.Help, "Help", delegate { ShowHelp(); }));
            icons.Controls.Add(TopIcon(AsmIcon.Key, "Log out", delegate
            {
                if (AsmApp.User != null && MessageBox.Show(this, "Log out " + AsmApp.User.Name + "?", "Log out", MessageBoxButtons.YesNo) == DialogResult.Yes) Logout();
            }));
            AsmButton more = null;
            more = TopIcon(AsmIcon.ChevronDown, "More", delegate { ShowMenu(more); });
            icons.Controls.Add(more);
            right.Controls.Add(lblUser);
            right.Controls.Add(icons);
            lblUser.MouseDown += dragDown;
            tabRow.Controls.Add(strip);
            tabRow.Controls.Add(right);

            Controls.Add(host);
            Controls.Add(tabRow);
            Controls.Add(title);          // ditambah terakhir: paling atas

            AddTab(TabLive, "Live", false, false);
            AddTab(TabPlayback, "Playback", false, false);
            AddTab("search", "Sequence Explorer", false, AppSettings.Current.SeparateTab);
            AddTab("map", "Map", false, AppSettings.Current.SeparateTab);
            strip.TabSelected += delegate(string k) { OnTab(k); };
            strip.TabClosed += delegate(string k) { CloseView(k); };
            strip.TabDetach += delegate(string k) { Detach(k); };

            op = new OperationView();
            views["operation"] = op;
            op.Dock = DockStyle.Fill;
            host.Controls.Add(op);
            op.TabModeChanged += delegate { if (current == "operation") strip.Select(OpTab); };
            ShowOperation();

            AsmApp.ShowCamera = delegate(NvrRecord nvr, CameraRecord cam)
            {
                OnUi(delegate { Activate("operation"); op.ShowCamera(nvr, cam); });
            };
            AsmApp.PlayCameraAt = delegate(NvrRecord nvr, CameraRecord cam, DateTime utc)
            {
                OnUi(delegate { Activate("operation"); op.PlayCameraAt(new CamRef(nvr.Id, cam.Channel), utc); });
            };
            AsmApp.OpenWindow = delegate(string k) { OnUi(delegate { OpenWindow(k); }); };
            SetupView.SettingsApplied += delegate { OnUi(delegate { op.RefreshFromSettings(); UpdateUser(); }); };
            ServerLink.AutoSynced += delegate { OnUi(delegate { op.RefreshFromSettings(); }); };
            IproNvrTool.Events.Added += OnEvent;

            idleTimer.Interval = 15000;
            idleTimer.Tick += delegate { CheckIdle(); };
            idleTimer.Start();
            Application.AddMessageFilter(new InputFilter(this));

            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.F11) ToggleFull();
            };
            FormClosing += OnClosing;
            Shown += delegate { BeginInvoke((Action)OnShown); };
            UpdateUser();
        }

        /// <summary>Menu group bertingkat (group dalam group): group besar menjadi submenu; group biasa memilih layar bila monitor lebih dari satu.</summary>
        static void AddGroupMenus(ToolStripMenuItem root, List<GroupRec> all, Screen[] screens, Action<GroupRec, Screen> open)
        {
            var vis = new List<GroupRec>();
            foreach (GroupRec g in all) if (g.Owner.Length == 0 || g.Owner == AsmApp.UserKey) vis.Add(g);
            var stack = new Dictionary<int, ToolStripMenuItem>();   // kedalaman -> submenu induk
            stack[-1] = root;
            List<GroupTree.Node> nodes = GroupTree.Flatten(vis, null);
            for (int i = 0; i < nodes.Count; i++)
            {
                GroupTree.Node n = nodes[i];
                GroupRec g = n.G;
                ToolStripMenuItem parent = stack.ContainsKey(n.Depth - 1) ? stack[n.Depth - 1] : root;
                bool openable = !n.HasChildren || GroupTree.HasSlots(g);
                var item = new ToolStripMenuItem(g.Name + (n.HasChildren ? "  \u25B8" : ""));
                parent.DropDownItems.Add(item);
                if (n.HasChildren) stack[n.Depth] = item;
                if (!openable) continue;
                // grup yang bisa dibuka: langsung (1 monitor) atau pilih layar; untuk group besar bersama kamera, bukanya sebagai butir pertama submenu
                ToolStripItemCollection target = n.HasChildren ? item.DropDownItems : null;
                GroupRec gg = g;
                if (screens.Length <= 1)
                {
                    if (n.HasChildren) { var oi = new ToolStripMenuItem("Open this view"); oi.Click += delegate { open(gg, Screen.PrimaryScreen); }; target.Add(oi); target.Add(new ToolStripSeparator()); }
                    else item.Click += delegate { open(gg, Screen.PrimaryScreen); };
                }
                else
                {
                    ToolStripMenuItem holder = n.HasChildren ? new ToolStripMenuItem("Open this view") : item;
                    for (int si = 0; si < screens.Length; si++)
                    {
                        Screen sc = screens[si];
                        var li = new ToolStripMenuItem("Screen " + (si + 1) + (sc.Primary ? " (primary)" : ""));
                        li.Click += delegate { open(gg, sc); };
                        holder.DropDownItems.Add(li);
                    }
                    if (n.HasChildren) { target.Add(holder); target.Add(new ToolStripSeparator()); }
                }
            }
        }

        void OpenMosaic(GroupRec g, Screen sc)
        {
            string r = null;
            try { r = MosaicWall.Open(g, sc); }
            catch (Exception ex) { r = ex.Message; Log.Write("Mosaic GPU: " + ex); }
            if (!string.IsNullOrEmpty(r)) MessageBox.Show(this, r, "Mosaic GPU");
        }

        void OpenD3d(GroupRec g, Screen sc)
        {
            string r = null;
            try { r = D3dWall.Open(g, sc); }
            catch (Exception ex) { r = ex.Message; Log.Write("Wall Direct3D: " + ex); }
            if (!string.IsNullOrEmpty(r)) MessageBox.Show(this, r, "Wall Direct3D");
        }

        void OnUi(Action a)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(a); else a();
        }

        AsmButton TopIcon(AsmIcon ic, string tip, EventHandler click)
        {
            var b = new AsmButton(ic, tip, click);
            b.Size = new Size(Asm.S(38), Asm.S(32));
            b.IconPad = Asm.S(8);
            b.Borderless = true;
            b.Margin = new Padding(0, 0, Asm.S(2), 0);
            return b;
        }

        void UpdateUser()
        {
            lblUser.Text = AsmApp.User == null ? "" : AsmApp.User.Name + "  ";
        }

        // ---------- tab / view ----------

        string OpTab { get { return op.PlaybackTab ? TabPlayback : TabLive; } }

        void AddTab(string key, string title, bool closable, bool detachable)
        {
            var t = new AsmTab();
            t.Key = key; t.Title = title; t.Closable = closable; t.Detachable = detachable;
            strip.Add(t);
        }

        void OnTab(string key)
        {
            if (key == TabLive) { ShowOperation(); op.GoLive(); }
            else if (key == TabPlayback) { ShowOperation(); op.GoPlayback(); }
            else OpenWindow(key);
        }

        void ShowOperation()
        {
            ShowView("operation");
            strip.Select(OpTab);
        }

        void AddView(string key, string title, Control view, bool closable)
        {
            views[key] = view;
            view.Dock = DockStyle.Fill;
            view.Visible = false;
            host.Controls.Add(view);
            if (!strip.Has(key)) AddTab(key, title, closable, closable && AppSettings.Current.SeparateTab);
            strip.Select(key);
            ShowView(key);
        }

        void ShowView(string key)
        {
            current = key;
            foreach (KeyValuePair<string, Control> kv in views)
                if (kv.Value.Parent == host) kv.Value.Visible = kv.Key == key;
            Control v;
            if (views.TryGetValue(key, out v) && v.Parent == host) v.BringToFront();
        }

        void Activate(string key)
        {
            if (key == "operation") { ShowOperation(); return; }
            if (detached.ContainsKey(key)) { detached[key].Activate(); return; }
            if (!views.ContainsKey(key)) return;
            strip.Select(key);
            ShowView(key);
        }

        static bool IsFixedTab(string key) { return key == TabLive || key == TabPlayback || key == "search" || key == "map"; }

        void CloseView(string key)
        {
            Control v;
            if (!views.TryGetValue(key, out v) || key == "operation" || IsFixedTab(key)) return;
            strip.Remove(key);
            views.Remove(key);
            host.Controls.Remove(v);
            v.Dispose();
            ShowOperation();
        }

        void Detach(string key, WinRec at = null)
        {
            if (key == TabLive || key == TabPlayback) return;
            if ((key == "search" || key == "map") && !views.ContainsKey(key) && !detached.ContainsKey(key)) OpenWindow(key);
            Control v;
            if (!views.TryGetValue(key, out v) || detached.ContainsKey(key)) return;
            string title = "";
            foreach (AsmTab t in strip.Tabs) if (t.Key == key) title = t.Title;
            if (!IsFixedTab(key)) strip.Remove(key);       // tab tetap (Sequence Explorer, Map) tinggal di baris tab
            host.Controls.Remove(v);
            var f = new AsmWindow(title + " - AMAN 300", AppIcon.Get());
            v.Visible = true;
            f.Body.Controls.Add(v);
            detached[key] = f;
            // ditutup Windows shutdown / Task Manager (bukan oleh pengguna): susunan jendela tetap dipertahankan
            f.FormClosing += delegate(object o, FormClosingEventArgs e) { if (e.CloseReason != CloseReason.UserClosing) layoutFrozen = true; };
            f.FormClosed += delegate
            {
                detached.Remove(key);
                views.Remove(key);
                v.Dispose();
            };
            if (at != null) Place(f, at);
            f.Show();
            if (at != null && at.Max) f.ToggleMax();
            ShowOperation();
        }

        public void OpenWindow(string key)
        {
            AppSettings s = AppSettings.Current;
            if (key == "operation") { Activate("operation"); return; }
            if (key == "live")
            {
                if (!AsmApp.Can(Perm.Live)) { MessageBox.Show("You do not have live permission."); return; }
                for (int i = 1; i <= 4; i++)
                {
                    string k = "live" + i;
                    if (views.ContainsKey(k)) continue;
                    if (s.ConfirmBeforeLive && MessageBox.Show("Open another live window?", "Live", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    var lv = new LiveView(i);
                    AddView(k, "Window " + i, lv, true);
                    lv.ApplyStartup();
                    return;
                }
                MessageBox.Show("You can open up to 4 live windows.");
                return;
            }
            if (views.ContainsKey(key) || detached.ContainsKey(key)) { Activate(key); return; }
            if (key == "map")
            {
                if (s.ConfirmBeforeLive && MessageBox.Show("Open the map?", "Map", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                AddView("map", "Map", new MapView(), false);
            }
            else if (key == "search")
            {
                if (!AsmApp.Can(Perm.Playback)) { MessageBox.Show("You do not have playback permission."); return; }
                AddView("search", "Sequence Explorer", new SearchView(), false);
            }
            else if (key == "setup")
            {
                if (!AsmApp.Can(Perm.Setup)) { MessageBox.Show("You do not have setup permission."); return; }
                AddView("setup", "Setup", new SetupView(), true);
            }
        }

        // ---------- menu ----------

        void ShowMenu(Control anchor)
        {
            ContextMenuStrip m = Asm.Menu();
            Asm.Item(m, "New live window", delegate { OpenWindow("live"); });
            Asm.Item(m, "System settings", delegate { OpenWindow("setup"); });
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem mag = new ToolStripMenuItem("Display magnification");
            foreach (int pct in new int[] { 75, 100, 125, 150, 175, 200 })
            {
                int p = pct;
                ToolStripMenuItem it = Asm.Sub(mag, p + "%", delegate
                {
                    AppSettings.Current.AsmMagnification = p;
                    try { AppSettings.Current.Save(); } catch { }
                    MessageBox.Show("Display size " + p + "% applies after you restart the application.");
                });
                it.Checked = AppSettings.Current.AsmMagnification == p;
            }
            Asm.Sub(mag, "Other...", delegate
            {
                string v = Ui.Ask("Display magnification", "Percent (50 - 400)", AppSettings.Current.AsmMagnification.ToString());
                int n;
                if (v == null || !int.TryParse(v.Trim().TrimEnd('%', ' '), out n)) return;
                n = Math.Max(50, Math.Min(400, n));
                AppSettings.Current.AsmMagnification = n;
                try { AppSettings.Current.Save(); } catch { }
                MessageBox.Show("Display size " + n + "% applies after you restart the application.");
            });
            m.Items.Add(mag);
            if (ServerLink.Enabled)
                Asm.Item(m, "Check for updates from server", delegate
                {
                    System.Threading.Tasks.Task.Run(delegate { bool ch; string r = ServerLink.CheckNow(out ch); return new KeyValuePair<bool, string>(ch, r); })
                        .ContinueWith(t => OnUi(delegate
                        {
                            if (t.IsFaulted) { MessageBox.Show(t.Exception.GetBaseException().Message, "Configuration server"); return; }
                            if (t.Result.Key) op.RefreshFromSettings();
                            MessageBox.Show(t.Result.Value, "Configuration server");
                        }));
                });
            Asm.Item(m, fullScreen ? "Exit full screen (F11)" : "Full screen (F11)", delegate { ToggleFull(); });
            m.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem mz = new ToolStripMenuItem("Mosaic GPU (NVIDIA / Intel, experimental)");
            List<GroupRec> mgroups;
            try { mgroups = AsmDb.ListGroups(); } catch { mgroups = new List<GroupRec>(); }
            Screen[] mscreens = Screen.AllScreens;
            AddGroupMenus(mz, mgroups, mscreens, OpenMosaic);
            if (mgroups.Count == 0) Asm.Sub(mz, "(no views yet)", delegate { });
            m.Items.Add(mz);

            ToolStripMenuItem mv = new ToolStripMenuItem("Classic multiview (separate window, CPU decoding)");
            Asm.Sub(mv, "New multiview...", delegate { MultiviewForm.CreateNew(); });
            foreach (string nm in MultiviewForm.ListNames())
            {
                string n = nm;
                Asm.Sub(mv, n + (MultiviewForm.IsOpen(n) ? "   (open)" : ""), delegate { MultiviewForm.OpenNamed(n); });
            }
            Asm.Sub(mv, "Close all multiviews", delegate { MultiviewForm.CloseAll(); });
            m.Items.Add(mv);
            ToolStripMenuItem md = new ToolStripMenuItem("Direct3D wall (GPU decoding)");
            AddGroupMenus(md, mgroups, mscreens, OpenD3d);
            if (mgroups.Count == 0) Asm.Sub(md, "(no views yet)", delegate { });
            m.Items.Add(md);

            Asm.Item(m, "Classic tools", delegate
            {
                var f = new MainForm();
                f.Show();
            });
            m.Items.Add(new ToolStripSeparator());
            Asm.Item(m, "Close all notifications", delegate { NotifyForm.CloseAll(); });
            Asm.Item(m, "Version", delegate
            {
                MessageBox.Show("AMAN 300 - XProtect Smart Client style interface\nBackend: i-PRO CGI Interface v1.3R1, Dahua, Hikvision", "Version");
            });
            Asm.Item(m, "Help", delegate { ShowHelp(); });
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem lo = Asm.Item(m, "Log out", delegate { Logout(); });
            lo.Enabled = AsmApp.User != null;
            Asm.Item(m, "Exit", delegate { Close(); });
            Asm.StyleMenu(m);
            m.Show(anchor, new Point(0, anchor.Height));
        }

        void ShowHelp()
        {
            string readme = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "README.md");
            try { if (System.IO.File.Exists(readme)) System.Diagnostics.Process.Start(readme); else MessageBox.Show("README.md was not found."); }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        }

        Control topBar;
        WinButton wMax;

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        static void NativeMove(IntPtr h)
        {
            try { ReleaseCapture(); SendMessage(h, 0xA1, (IntPtr)2, IntPtr.Zero); } catch { }   // WM_NCLBUTTONDOWN, HTCAPTION
        }

        void ToggleMaximize()
        {
            MaximizedBounds = AsmScreen.MaxBounds(Screen.FromControl(this), false);
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            if (wMax != null) { wMax.K = WindowState == FormWindowState.Maximized ? WinButton.Kind.Restore : WinButton.Kind.Max; wMax.Invalidate(); }
        }

        /// <summary>Ubah ukuran jendela tanpa bingkai lewat tepi (WM_NCHITTEST).</summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84 && WindowState == FormWindowState.Normal && !fullScreen)   // WM_NCHITTEST
            {
                base.WndProc(ref m);
                if ((int)m.Result == 1)    // HTCLIENT
                {
                    int lp = (int)(long)m.LParam;
                    Point pt = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                    int e = Asm.S(6);
                    bool l = pt.X < e, r = pt.X >= Width - e, t = pt.Y < e, b = pt.Y >= Height - e;
                    if (t && l) m.Result = (IntPtr)13; else if (t && r) m.Result = (IntPtr)14;
                    else if (b && l) m.Result = (IntPtr)16; else if (b && r) m.Result = (IntPtr)17;
                    else if (l) m.Result = (IntPtr)10; else if (r) m.Result = (IntPtr)11;
                    else if (t) m.Result = (IntPtr)12; else if (b) m.Result = (IntPtr)15;
                }
                return;
            }
            base.WndProc(ref m);
        }

        FullScreenBar fsBar;

        void ToggleFull()
        {
            if (fsBar == null)
            {
                fsBar = new FullScreenBar(this);
                fsBar.Visible = false;
                fsBar.ExitClicked += delegate { if (fullScreen) ToggleFull(); };
                fsBar.MinimizeClicked += delegate { WindowState = FormWindowState.Minimized; };
                Controls.Add(fsBar);
            }
            if (!fullScreen)
            {
                fsBar.Visible = true; fsBar.BringToFront();
                MaximizedBounds = AsmScreen.MaxBounds(Screen.FromControl(this), true);
                topBar.Visible = false;
                WindowState = FormWindowState.Normal;
                WindowState = FormWindowState.Maximized;
                fullScreen = true;
            }
            else
            {
                fsBar.Visible = false;
                topBar.Visible = true;
                MaximizedBounds = AsmScreen.MaxBounds(Screen.FromControl(this), false);
                WindowState = FormWindowState.Normal;
                fullScreen = false;
            }
        }

        // ---------- notifikasi & login ----------

        void OnEvent(string kind, LogEntry e)
        {
            // error (device/jaringan) hanya dicatat di log & penghitung ERR di status bar; popup hanya untuk alarm
            if (kind != IproNvrTool.Events.Alarm) return;
            if (!AppSettings.Current.EventPopup) { OnUi(delegate { Buzzer.Start(); }); return; }
            OnUi(delegate { NotifyForm.Show(kind, e); });
        }

        void CheckIdle()
        {
            int min = AppSettings.Current.AutoLogoutMin;
            if (min <= 0 || AsmApp.User == null || loggingOut) return;
            if ((DateTime.Now - lastInput).TotalMinutes >= min) Logout();
        }

        void Logout()
        {
            if (loggingOut) return;
            loggingOut = true;
            try
            {
                op.StopSequence();
                op.GoLive();
                AsmApp.User = null;
                UpdateUser();
                if (!AppSettings.Current.RequireLogin) return;
                Hide();
                NotifyForm.CloseAll();
                using (var lf = new LoginForm())
                {
                    if (lf.ShowDialog() == DialogResult.OK)
                    {
                        AsmApp.User = lf.User;
                        lastInput = DateTime.Now;
                        UpdateUser();
                        Show();
                    }
                    else
                    {
                        Close();
                    }
                }
            }
            finally { loggingOut = false; }
        }

        // ---------- mulai / tutup ----------

        void OnShown()
        {
            AppSettings s = AppSettings.Current;
            var recs = new List<WinRec>(s.OpenWindows);
            RestoreMain(recs);
            op.ApplyStartup();
            RestoreWindows(recs);
            int live = 0;
            foreach (string k in views.Keys) if (k.StartsWith("live")) live++;
            for (int i = live; i < s.LiveWindowsOnStart && i < 4; i++) OpenWindow("live");
            if (s.MapOnStart) OpenWindow("map");
            Activate("operation");
            // mulai mencatat susunan jendela (tiap 2 dtk, hanya ditulis bila berubah); tetap tercatat walau aplikasi mati mendadak
            layoutReady = true;
            layoutTimer.Interval = 2000;
            layoutTimer.Tick += delegate { SaveLayout(); };
            layoutTimer.Start();
            BeginInvoke(new Action(delegate
            {
                try { D3dWall.RestoreOpen(); } catch { }
                try { MosaicWall.RestoreOpen(); } catch { }
                try { MultiviewForm.RestoreOpenWindows(); } catch { }
            }));
        }

        // ---------- susunan jendela ----------

        /// <summary>Jendela utama kembali ke monitor, ukuran dan mode (maximize / layar penuh) terakhir.</summary>
        void RestoreMain(List<WinRec> recs)
        {
            try
            {
                WinRec r = recs.Find(delegate(WinRec x) { return x.Key == "main"; });
                if (r == null || r.W <= 0) return;
                Place(this, r);
                if (r.Full) ToggleFull();
                else if (r.Max) ToggleMaximize();
            }
            catch (Exception ex) { Log.Write("Window restore (main): " + ex.Message); }
        }

        /// <summary>Buka lagi Live window, Map dan Sequence Explorer yang terbuka sebelumnya, di tab atau monitor yang sama.</summary>
        void RestoreWindows(List<WinRec> recs)
        {
            Log.Write("Window restore: " + recs.FindAll(delegate(WinRec x) { return x.Key != "main"; }).Count + " window(s) recorded");
            foreach (WinRec r in recs)
            {
                try
                {
                    LiveView lv = null;
                    int n;
                    if (r.Key.StartsWith("live") && int.TryParse(r.Key.Substring(4), out n) && n >= 1 && n <= 4)
                    {
                        if (!AsmApp.Can(Perm.Live) || views.ContainsKey(r.Key)) continue;
                        lv = new LiveView(n);
                        AddView(r.Key, "Window " + n, lv, true);
                    }
                    else if (r.Key == "map") { if (!views.ContainsKey(r.Key)) AddView(r.Key, "Map", new MapView(), false); }
                    else if (r.Key == "search")
                    {
                        if (!AsmApp.Can(Perm.Playback)) continue;
                        if (!views.ContainsKey(r.Key)) AddView(r.Key, "Sequence Explorer", new SearchView(), false);
                    }
                    else continue;
                    if (r.Detached) Detach(r.Key, r);
                    if (lv != null) lv.ApplyStartup();      // kamera dan layout terakhir window ini
                    Log.Write("Window restore: " + r.Key + (r.Detached ? " on " + r.Screen : " (tab)"));
                }
                catch (Exception ex) { Log.Write("Window restore (" + r.Key + "): " + ex.Message); }
            }
        }

        /// <summary>Tempatkan jendela pada posisi tersimpan; bila monitor lama tidak ada atau posisinya di luar layar, di tengah monitor.</summary>
        static void Place(Form f, WinRec r)
        {
            Screen sc = null;
            foreach (Screen x in Screen.AllScreens) if (x.DeviceName == r.Screen) sc = x;
            if (sc == null) { sc = Screen.PrimaryScreen; Log.Write("Window restore: monitor " + r.Screen + " not present, " + r.Key + " placed on the primary monitor"); }
            Rectangle area = sc.WorkingArea;
            int w = Math.Max(f.MinimumSize.Width, Math.Min(r.W, area.Width)), h = Math.Max(f.MinimumSize.Height, Math.Min(r.H, area.Height));
            var b = new Rectangle(r.X, r.Y, w, h);
            if (!sc.Bounds.Contains(new Point(b.X + w / 2, b.Y + h / 2))) b.Location = new Point(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2);
            f.StartPosition = FormStartPosition.Manual;
            f.Bounds = b;
        }

        WinRec Snapshot(string key, Form f, bool detach, List<WinRec> previous)
        {
            WinRec old = previous.Find(delegate(WinRec x) { return x.Key == key; });
            // saat minimize posisi tidak bisa dibaca: pakai catatan sebelumnya
            if (f.WindowState == FormWindowState.Minimized && old != null && old.Detached == detach) return old;
            Rectangle b = f.WindowState == FormWindowState.Normal ? f.Bounds : f.RestoreBounds;
            if (b.Width <= 0 || b.Height <= 0) b = f.Bounds;
            bool full = f == this && fullScreen;
            return new WinRec
            {
                Key = key, Detached = detach, X = b.X, Y = b.Y, W = b.Width, H = b.Height,
                Max = !full && f.WindowState == FormWindowState.Maximized, Full = full, Screen = Screen.FromControl(f).DeviceName
            };
        }

        void SaveLayout()
        {
            if (!layoutReady || layoutFrozen) return;
            try
            {
                List<WinRec> previous = AppSettings.Current.OpenWindows;
                var list = new List<WinRec>();
                list.Add(Snapshot("main", this, false, previous));
                foreach (string key in views.Keys)
                {
                    if (!(key.StartsWith("live") || key == "map" || key == "search")) continue;
                    Form f;
                    if (detached.TryGetValue(key, out f)) list.Add(Snapshot(key, f, true, previous));
                    else list.Add(new WinRec { Key = key });
                }
                var sig = new System.Text.StringBuilder();
                foreach (WinRec r in list) sig.Append(r.Key + "," + r.Detached + "," + r.X + "," + r.Y + "," + r.W + "," + r.H + "," + r.Max + "," + r.Full + "," + r.Screen + ";");
                if (sig.ToString() == layoutSaved) return;
                AppSettings.Current.OpenWindows = list;     // daftar baru, tidak diubah di tempat (aman bila thread lain sedang menyimpan)
                AppSettings.Current.Save();
                layoutSaved = sig.ToString();
            }
            catch (Exception ex) { Log.Write("Save window layout: " + ex.Message); }
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            SaveLayout();               // catat dulu, sebelum jendela lain ditutup satu per satu
            layoutFrozen = true;
            layoutTimer.Stop();
            IproNvrTool.Events.Added -= OnEvent;
            try { D3dWall.CloseAll(); } catch { }
            idleTimer.Stop();
            NotifyForm.CloseAll();
            try { EventMonitor.Stop(); } catch { }
            try { MultiviewForm.ShutdownAll(); } catch { }
            foreach (Form f in new List<Form>(detached.Values)) { try { f.Close(); } catch { } }
            try { op.Shutdown(); } catch { }
            foreach (Control v in new List<Control>(views.Values))
            {
                LiveView lv = v as LiveView;
                if (lv != null) { try { lv.Shutdown(); } catch { } }
            }
            try { Task.Run(delegate { Pool.LogoutAll(); Sessions.LogoutAll(); }).Wait(5000); } catch { }
        }
    }
}

namespace IproNvrTool
{
    /// <summary>Jendela lepas (tab yang di-detach): tanpa bingkai Windows, bilah judul gelap bergaya ASM300
    /// (ikon, judul, minimize/maximize/tutup, seret, klik ganda = maximize, ubah ukuran dari tepi).</summary>
    public class AsmWindow : Form
    {
        readonly Panel bar = new Panel();
        readonly Label lbl = new Label();
        readonly Panel body = new Panel();
        WinButton wMax;
        Image appIcon;

        public Control Body { get { return body; } }

        public AsmWindow(string title, Icon icon)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Asm.Bg;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1200, 760);
            MinimumSize = new Size(Asm.S(500), Asm.S(320));
            if (icon != null) { Icon = icon; try { appIcon = new Icon(icon, 16, 16).ToBitmap(); } catch { } }

            bar.Dock = DockStyle.Top;
            bar.Height = Asm.S(36);
            bar.BackColor = Asm.Bg;
            bar.Tag = "nostyle";

            var wClose = new WinButton(WinButton.Kind.Close); wClose.Dock = DockStyle.Right; wClose.Width = Asm.S(44);
            wClose.Click += delegate { Close(); };
            wMax = new WinButton(WinButton.Kind.Max); wMax.Dock = DockStyle.Right; wMax.Width = Asm.S(44);
            wMax.Click += delegate { ToggleMax(); };
            var wMin = new WinButton(WinButton.Kind.Min); wMin.Dock = DockStyle.Right; wMin.Width = Asm.S(44);
            wMin.Click += delegate { WindowState = FormWindowState.Minimized; };

            var drag = new Panel(); drag.Dock = DockStyle.Fill; drag.BackColor = Asm.Bg; drag.Tag = "nostyle";
            drag.Paint += delegate(object o, PaintEventArgs e)
            {
                int x = Asm.S(10);
                if (appIcon != null) { e.Graphics.DrawImage(appIcon, x, (drag.Height - 16) / 2, 16, 16); x += 16 + Asm.S(8); }
                TextRenderer.DrawText(e.Graphics, Text, Asm.F(10f, false), new Rectangle(x, 0, drag.Width - x, drag.Height), Asm.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            drag.MouseDown += delegate(object o, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (e.Clicks == 2) { ToggleMax(); return; }
                if (WindowState == FormWindowState.Maximized) return;
                NativeMove(Handle);
            };
            TextChanged += delegate { drag.Invalidate(); };

            bar.Controls.Add(drag);
            bar.Controls.Add(wMin);
            bar.Controls.Add(wMax);
            bar.Controls.Add(wClose);

            var line = new Panel(); line.Dock = DockStyle.Top; line.Height = 1; line.BackColor = Asm.Border; line.Tag = "nostyle";
            body.Dock = DockStyle.Fill;
            body.BackColor = Asm.Bg;
            body.Tag = "nostyle";
            Controls.Add(body);
            Controls.Add(line);
            Controls.Add(bar);
            UiSmooth.Attach(this);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        static void NativeMove(IntPtr h)
        {
            try { ReleaseCapture(); SendMessage(h, 0xA1, (IntPtr)2, IntPtr.Zero); } catch { }
        }

        public void ToggleMax()
        {
            MaximizedBounds = AsmScreen.MaxBounds(Screen.FromControl(this), false);
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            wMax.K = WindowState == FormWindowState.Maximized ? WinButton.Kind.Restore : WinButton.Kind.Max;
            wMax.Invalidate();
        }

        protected override void OnLoad(EventArgs e)
        {
            MaximizedBounds = AsmScreen.MaxBounds(Screen.FromControl(this), false);
            base.OnLoad(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84 && WindowState == FormWindowState.Normal)   // WM_NCHITTEST: ubah ukuran dari tepi
            {
                base.WndProc(ref m);
                if ((int)m.Result == 1)
                {
                    int lp = (int)(long)m.LParam;
                    Point pt = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                    int e = Asm.S(6);
                    bool l = pt.X < e, r = pt.X >= Width - e, t = pt.Y < e, b = pt.Y >= Height - e;
                    if (t && l) m.Result = (IntPtr)13; else if (t && r) m.Result = (IntPtr)14;
                    else if (b && l) m.Result = (IntPtr)16; else if (b && r) m.Result = (IntPtr)17;
                    else if (l) m.Result = (IntPtr)10; else if (r) m.Result = (IntPtr)11;
                    else if (t) m.Result = (IntPtr)12; else if (b) m.Result = (IntPtr)15;
                }
                return;
            }
            base.WndProc(ref m);
        }
    }
}
