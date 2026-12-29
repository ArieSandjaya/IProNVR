using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Dialog pilih kamera (NVR -> kamera).</summary>
    public class CameraPicker : Form
    {
        readonly TreeView tv = new TreeView();
        public CamRef Result;

        public CameraPicker()
        {
            Text = "Select camera";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(Asm.S(360), Asm.S(480));
            tv.Dock = DockStyle.Fill;
            var cmbNvr = new ComboBox(); cmbNvr.Dock = DockStyle.Top; cmbNvr.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbNvr.Items.Add("All NVRs");
            foreach (NvrRecord n0 in Dir.Nvrs) cmbNvr.Items.Add(n0.Name);
            cmbNvr.SelectedIndex = 0;
            var txtQ = new TextBox(); txtQ.Dock = DockStyle.Top;
            Action fill = delegate
            {
                string q = txtQ.Text.Trim();
                int sel = cmbNvr.SelectedIndex - 1;      // -1 = semua NVR
                var nvrs = new List<NvrRecord>(Dir.Nvrs);
                tv.BeginUpdate();
                tv.Nodes.Clear();
                for (int k = 0; k < nvrs.Count; k++)
                {
                    if (sel >= 0 && k != sel) continue;
                    NvrRecord n = nvrs[k];
                    var nn = new TreeNode(n.Name);
                    foreach (CameraRecord c in Dir.Registered(n.Id))
                    {
                        string title = c.Channel + " : " + Dir.CamName(n.Id, c.Channel);
                        if (q.Length > 0 && title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var cn = new TreeNode(title);
                        cn.Tag = new CamRef(n.Id, c.Channel);
                        nn.Nodes.Add(cn);
                    }
                    if (nn.Nodes.Count == 0 && q.Length > 0) continue;
                    tv.Nodes.Add(nn);
                }
                tv.ExpandAll();
                tv.EndUpdate();
            };
            cmbNvr.SelectedIndexChanged += delegate { fill(); };
            txtQ.TextChanged += delegate { fill(); };
            fill();
            tv.NodeMouseDoubleClick += delegate(object s, TreeNodeMouseClickEventArgs e) { Pick(e.Node); };
            var ok = new Button();
            ok.Text = "OK";
            ok.Dock = DockStyle.Bottom;
            ok.Height = Asm.S(32);
            ok.Click += delegate { Pick(tv.SelectedNode); };
            Controls.Add(tv);
            Controls.Add(txtQ);
            Controls.Add(cmbNvr);
            Controls.Add(ok);
            Theme.ApplyTo(this, true);
        }

        void Pick(TreeNode n)
        {
            if (n == null) return;
            CamRef r = n.Tag as CamRef;
            if (r == null) return;
            Result = r;
            DialogResult = DialogResult.OK;
        }

        public static CamRef Choose(IWin32Window owner)
        {
            using (var f = new CameraPicker())
            {
                return f.ShowDialog(owner) == DialogResult.OK ? f.Result : null;
            }
        }
    }

    /// <summary>Halaman pengaturan berbaris label+kontrol dengan tombol Set (menyimpan semua sekaligus).</summary>
    public class SettingsPage : Panel
    {
        readonly TableLayoutPanel table = new TableLayoutPanel();
        readonly List<Action> appliers = new List<Action>();
        readonly Label lblMsg = new Label();
        public event Action Applied;

        public SettingsPage()
        {
            Dock = DockStyle.Fill;
            Tag = "nostyle";
            BackColor = Asm.Panel2;
            table.Dock = DockStyle.Top;
            table.AutoSize = true;
            table.ColumnCount = 2;
            table.Padding = new Padding(Asm.S(12));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Asm.S(300)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.Tag = "nostyle";
            table.BackColor = Asm.Panel2;
            var scroll = new Panel();
            scroll.Dock = DockStyle.Fill;
            scroll.AutoScroll = true;
            scroll.Tag = "nostyle";
            scroll.Controls.Add(table);

            var bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = Asm.S(44);
            bottom.Tag = "nostyle";
            bottom.BackColor = Asm.Panel;
            var set = new AsmButton();
            set.Label = "Set";
            set.Icon = AsmIcon.Setting;
            set.Width = Asm.S(110);
            set.Height = Asm.S(30);
            set.Location = new Point(Asm.S(12), Asm.S(7));
            set.Click += delegate { Apply(); };
            lblMsg.Location = new Point(Asm.S(140), Asm.S(12));
            lblMsg.AutoSize = true;
            lblMsg.ForeColor = Asm.Muted;
            lblMsg.Tag = "nostyle";
            bottom.Controls.Add(set);
            bottom.Controls.Add(lblMsg);
            Controls.Add(scroll);
            Controls.Add(bottom);
        }

        void Row(string label, Control c, string tip)
        {
            var l = new Label();
            l.Text = label;
            l.ForeColor = Asm.Text;
            l.AutoSize = true;
            l.Margin = new Padding(0, 8, 8, 4);
            l.Tag = "nostyle";
            c.Margin = new Padding(0, 4, 0, 4);
            if (tip != null && AppSettings.Current.SetupTips) new ToolTip().SetToolTip(c, tip);
            int r = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(l, 0, r);
            table.Controls.Add(c, 1, r);
        }

        public void Heading(string text)
        {
            var l = new Label();
            l.Text = text;
            l.ForeColor = Asm.Accent;
            l.Font = Asm.F(9.5f, true);
            l.AutoSize = true;
            l.Margin = new Padding(0, 14, 0, 2);
            l.Tag = "nostyle";
            int r = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(l, 0, r);
            table.SetColumnSpan(l, 2);
        }

        public void Check(string label, bool value, Action<bool> set, string tip)
        {
            var c = new CheckBox();
            c.Checked = value;
            c.AutoSize = true;
            c.ForeColor = Asm.Text;
            Row(label, c, tip);
            appliers.Add(delegate { set(c.Checked); });
        }

        public void Num(string label, int min, int max, int value, Action<int> set, string tip)
        {
            var n = new NumericUpDown();
            n.Minimum = min; n.Maximum = max;
            n.Value = Math.Max(min, Math.Min(max, value));
            n.Width = Asm.S(90);
            Row(label, n, tip);
            appliers.Add(delegate { set((int)n.Value); });
        }

        public void Text(string label, string value, Action<string> set, string tip)
        {
            var t = new TextBox();
            t.Text = value ?? "";
            t.Width = Asm.S(320);
            Row(label, t, tip);
            appliers.Add(delegate { set(t.Text.Trim()); });
        }

        public void Combo(string label, string[] items, string value, Action<string> set, string tip)
        {
            var c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Items.AddRange(items);
            int i = Array.IndexOf(items, value);
            c.SelectedIndex = i >= 0 ? i : 0;
            c.Width = Asm.S(200);
            Row(label, c, tip);
            appliers.Add(delegate { if (c.SelectedItem != null) set((string)c.SelectedItem); });
        }

        /// <summary>Daftar pilihan yang boleh juga diketik bebas.</summary>
        public void ComboFree(string label, string[] items, string value, Action<string> set, string tip)
        {
            var c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDown;
            c.Items.AddRange(items);
            c.Text = value;
            c.Width = Asm.S(200);
            Row(label, c, tip);
            appliers.Add(delegate { set(c.Text.Trim()); });
        }

        public void Button(string label, string text, EventHandler click)
        {
            var b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.Click += click;
            Row(label, b, null);
        }

        public void Apply()
        {
            foreach (Action a in appliers) a();
            try { AppSettings.Current.Save(); lblMsg.Text = "Saved."; }
            catch (Exception ex) { lblMsg.Text = "Failed to save: " + ex.Message; }
            if (Applied != null) Applied();
        }
    }

    /// <summary>Setup window: System, Device setting, User mng., Folder, Group, Sequence, Default screen, Map, Event, Maintenance.</summary>
    public class SetupView : UserControl
    {
        public static event Action SettingsApplied;
        readonly AsmTabControl tabs = new AsmTabControl();

        public SetupView()
        {
            Dock = DockStyle.Fill;
            BackColor = Asm.Panel;
            Tag = "nostyle";
            tabs.Dock = DockStyle.Fill;
            tabs.ItemSize = new Size(Asm.S(120), Asm.S(30));
            Controls.Add(tabs);
            AddPage("System", BuildSystem());
            AddPage("Device setting", BuildDevice());
            AddPage("User mng.", BuildUsers());
            AddPage("Folder", BuildFolder());
            AddPage("Group", BuildGroup());
            AddPage("Sequence", BuildSequence());
            AddPage("Default screen", BuildDefaultScreen());
            AddPage("Map", BuildMap());
            AddPage("Event", BuildEvent());
            AddPage("Maintenance", BuildMaintenance());
        }

        void AddPage(string title, Control c)
        {
            var p = new TabPage(title);
            p.BackColor = Asm.Panel2;
            c.Dock = DockStyle.Fill;
            p.Controls.Add(c);
            tabs.TabPages.Add(p);
        }

        static void Notify()
        {
            if (SettingsApplied != null) SettingsApplied();
        }

        // ================= System =================

        Control BuildSystem()
        {
            AppSettings s = AppSettings.Current;
            var p = new SettingsPage();
            p.Heading("Display");
            p.Text("Application title", s.AppTitle, delegate(string v) { s.AppTitle = v.Trim(); }, "Large text in the top-left corner and the window title. Empty = IPRONVR Series.");
            p.Text("Subtitle", s.AppSubtitle, delegate(string v) { s.AppSubtitle = v.Trim(); }, "Small text above the title. May be left empty.");
            p.ComboFree("Display magnification (%)", new string[] { "75", "100", "125", "150", "175", "200" }, s.AsmMagnification.ToString(),
                delegate(string v)
                {
                    int n;
                    if (int.TryParse(v.TrimEnd('%', ' '), out n)) s.AsmMagnification = Math.Max(50, Math.Min(400, n));
                }, "Pick a value or type any number from 50 to 400. Takes effect after the application is reopened.");
            p.Combo("Date format", new string[] { "yyyy/MM/dd", "dd/MM/yyyy", "MM/dd/yyyy" }, s.DateFormat, delegate(string v) { s.DateFormat = v; }, null);
            p.Check("24-hour clock", s.Time24h, delegate(bool v) { s.Time24h = v; }, null);
            p.Combo("Title in image area", new string[] { "Full (NVR, camera, fps)", "Camera name only", "Hidden" },
                new string[] { "Full (NVR, camera, fps)", "Camera name only", "Hidden" }[Math.Max(0, Math.Min(2, s.InfoMode))],
                delegate(string v) { s.CamInfoSet = true; s.CamInfoMode = v.StartsWith("Camera") ? 1 : (v.StartsWith("Hidden") ? 2 : 0); ViewCell.RaiseInfoMode(); },
                "Applies globally to all image areas.");
            p.Check("Open/close button for the function panel", s.PanelHandle, delegate(bool v) { s.PanelHandle = v; }, null);
            p.Check("Setup item descriptions (tooltips)", s.SetupTips, delegate(bool v) { s.SetupTips = v; }, null);
            p.Check("Tabs may be detached into windows (right-click a tab)", s.SeparateTab, delegate(bool v) { s.SeparateTab = v; }, null);
            p.Heading("Operation");
            p.Check("Confirm before opening Live/Map windows", s.ConfirmBeforeLive, delegate(bool v) { s.ConfirmBeforeLive = v; }, null);
            p.Num("Auto logout (minutes, 0 = off)", 0, 600, s.AutoLogoutMin, delegate(int v) { s.AutoLogoutMin = v; }, "Only applies when login is used.");
            p.Check("Show login when the application starts", s.RequireLogin, delegate(bool v)
            {
                if (v && !AsmDb.HasAdmin())
                {
                    MessageBox.Show("Create an admin user in the 'User mng.' tab first. Login was not enabled.");
                    return;
                }
                s.RequireLogin = v;
            }, "Enable after the user has been created.");
            p.Heading("Operasi 24x7");
            p.Check("Supervisor: restart automatically if the application crashes/hangs", s.Supervise, delegate(bool v) { s.Supervise = v; }, "Takes effect after the application is reopened.");
            p.Check("Prevent the PC from sleeping / screen off", s.KeepAwake, delegate(bool v) { s.KeepAwake = v; AppLifecycle.ApplyKeepAwake(); }, null);
            p.Check("Start automatically at Windows login", s.AutoStart, delegate(bool v) { s.AutoStart = v; AppLifecycle.SetAutoStart(v); }, "Use the Windows account that auto-logs in on the wall PC.");
            p.Num("Recover frozen GPU video (seconds, 0 = off)", 0, 3600, s.GpuStallSec, delegate(int v) { s.GpuStallSec = v; }, "If camera pictures are open but the GPU decoder produces no frame at all for this long, the GPU pictures are rebuilt in place (windows stay open). If the GPU drawing thread itself stops (60 seconds at most), a dump is written and the application restarts. 0 turns both off. Checked every 10 seconds.");
            p.Num("Restart when memory exceeds (MB, 0 = off)", 0, 32000, s.MemLimitMb, delegate(int v) { s.MemLimitMb = v; }, "Measured as physical memory in use (working set), checked every 10 seconds; it must be over the limit 3 times in a row.");
            p.Check("Scheduled daily restart", s.DailyRestart, delegate(bool v) { s.DailyRestart = v; }, null);
            p.Text("Daily restart time (HH:mm)", s.DailyRestartTime, delegate(string v) { s.DailyRestartTime = v; }, null);
            p.Num("Playback data fetch interval (ms)", 300, 10000, s.PlaybackFetchMs, delegate(int v) { s.PlaybackFetchMs = v; }, "Smaller = smoother playback but more load on the NVR. The NVR spec recommends at least 3000; raise it if the NVR rejects/closes the connection.");
            p.Heading("Log files");
            p.Check("Write log files (turn off to save disk space)", s.WriteLogs, delegate(bool v) { s.WriteLogs = v; D3dWall.ApplyLogging(); }, "Off: the application log, d3d.log, mosaic log, playback dumps and crash dumps are not written. Keep it on while a problem is being investigated.");
            p.Num("Keep log files (days)", 1, 365, s.LogKeepDays, delegate(int v) { s.LogKeepDays = v; }, "Files in the logs folder older than this are deleted (checked once a day).");
            p.Heading("Configuration server (client-server)");
            p.Check("Use server: NVRs, cameras, groups, sequences and users are taken from the server", s.ServerMode, delegate(bool v) { s.ServerMode = v; },
                "NVR/camera registration is done on the server admin page. The configuration is fetched when the application starts, automatically every few minutes (see the setting below), and when you choose the 'Check for updates from server' menu. The first time, the local database is backed up automatically and the local NVRs/cameras/groups are replaced by the server data. It keeps running with the last data if the server is down.");
            p.Num("Auto sync every (minutes, 0 = off)", 0, 1440, s.ServerSyncMin, delegate(int v) { s.ServerSyncMin = v; ServerLink.StartAuto(); },
                "The application checks the configuration version on the server every so many minutes and pulls new data when there is any. Only applies when 'Use server' is on. 0 = only when the application starts / via the menu.");
            p.Text("Server address", s.ServerUrl, delegate(string v) { s.ServerUrl = ServerLink.NormalizeUrl(v) ?? v; }, "Contoh: http://192.168.1.5:8470 (tanpa port relay)");
            p.Text("Sync account: user", s.ServerUser, delegate(string v) { s.ServerUser = v; }, "Server account for automatic data pull (an operator / read-only account is enough).");
            p.Text("Sync account: password", Secret.Unprotect(s.ServerPassEnc), delegate(string v) { s.ServerPassEnc = Secret.Protect(v); }, null);
            p.Button("Test connection", "Test connection and sync now", delegate
            {
                p.Apply();
                System.Threading.Tasks.Task.Run(delegate { string r = ServerLink.TestAndSync(); return r; })
                    .ContinueWith(t => Ui.Post(this, delegate { MessageBox.Show(t.IsFaulted ? t.Exception.GetBaseException().Message : t.Result, "Configuration server"); }));
            });
            p.Button("Test relay", "Test relay (MediaMTX)", delegate
            {
                p.Apply();
                System.Threading.Tasks.Task.Run(delegate { return ServerRelay.Diagnose(); })
                    .ContinueWith(t => Ui.Post(this, delegate { MessageBox.Show(t.IsFaulted ? t.Exception.GetBaseException().Message : t.Result, "Relay server"); }));
            });
            p.Check("Hikvision playback: time is sent as UTC (off = NVR local time)", s.HikPlaybackUtc, delegate(bool v) { s.HikPlaybackUtc = v; },
                "Enable if the Hikvision recordings shown are shifted by the time zone difference (e.g. 7 hours).");
            p.Check("Playback Dahua lewat RTSP (matikan = lewat HTTP)", s.DahuaPlaybackRtsp, delegate(bool v) { s.DahuaPlaybackRtsp = v; },
                "HTTP (loadfile.cgi) is used for devices that do not serve RTSP playback.");
            p.Heading("Download");
            p.Check("Download time is treated as UTC (off = PC local time)", s.DownloadTimeUtc, delegate(bool v) { s.DownloadTimeUtc = v; }, "The NVR spec uses UTC.");
            p.Num("Quick download: go back (seconds)", 0, 3600, s.QdPreSec, delegate(int v) { s.QdPreSec = v; }, null);
            p.Num("Quick download: duration (minutes)", 1, 60, s.QdMinutes, delegate(int v) { s.QdMinutes = v; }, "Maximum 60 minutes per request (spec).");
            p.Check("Quick download: MP4 (matikan = N3R)", s.QdMp4, delegate(bool v) { s.QdMp4 = v; }, null);
            p.Text("Download destination folder (empty = default)", s.QdFolder, delegate(string v) { s.QdFolder = v; }, null);
            p.Applied += Notify;
            return p;
        }

        // ================= Device =================

        Control BuildDevice()
        {
            var inner = new AsmTabControl();
            inner.Dock = DockStyle.Fill;
            var a = new TabPage("Initial setup (NVR & camera list)");
            var b = new TabPage("Connection, ffmpeg & GPU");
            a.BackColor = Asm.Panel2; b.BackColor = Asm.Panel2;
            inner.ItemSize = new Size(Asm.S(240), Asm.S(28));
            var reg = new NvrRegTab();
            reg.Dock = DockStyle.Fill;
            a.Controls.Add(reg);
            var conn = new ConnectionTab();
            conn.Dock = DockStyle.Fill;
            b.Controls.Add(conn);
            inner.TabPages.Add(a);
            inner.TabPages.Add(b);
            Theme.ApplyTo(reg, true);
            Theme.ApplyTo(conn, true);
            return inner;
        }

        // ================= helper daftar kiri + editor kanan =================

        static Panel Split(out ListBox lb, out Panel right, int leftWidth)
        {
            var root = new Panel();
            root.Dock = DockStyle.Fill;
            root.Tag = "nostyle";
            root.BackColor = Asm.Panel2;
            lb = new ListBox();
            lb.Dock = DockStyle.Left;
            lb.Width = Asm.S(leftWidth);
            lb.BackColor = Asm.Panel;
            lb.ForeColor = Asm.Text;
            lb.BorderStyle = BorderStyle.None;
            lb.Font = Asm.F(9f, false);
            lb.Tag = "nostyle";
            right = new Panel();
            right.Dock = DockStyle.Fill;
            right.Padding = new Padding(Asm.S(10));
            right.Tag = "nostyle";
            right.BackColor = Asm.Panel2;
            root.Controls.Add(right);
            root.Controls.Add(lb);
            return root;
        }

        static Label Lab(string t, DockStyle d)
        {
            var l = new Label();
            l.Text = t;
            l.ForeColor = Asm.Muted;
            l.Dock = d;
            l.Height = Asm.S(22);
            l.Tag = "nostyle";
            return l;
        }

        static FlowLayoutPanel Buttons(params AsmButton[] b)
        {
            var f = new FlowLayoutPanel();
            f.Dock = DockStyle.Bottom;
            f.Height = Asm.S(40);
            f.Tag = "nostyle";
            foreach (AsmButton x in b) { x.Height = Asm.S(30); f.Controls.Add(x); }
            return f;
        }

        static AsmButton B(string text, int w, EventHandler click)
        {
            var b = new AsmButton();
            b.Label = text;
            b.Width = Asm.S(w);
            b.Click += click;
            b.Margin = new Padding(0, 4, 6, 0);
            return b;
        }

        // ================= User =================

        Control BuildUsers()
        {
            ListBox lb; Panel right;
            Panel root = Split(out lb, out right, 200);
            List<UserRec> users = new List<UserRec>();
            var txtName = new TextBox(); txtName.Dock = DockStyle.Top;
            var txtPass = new TextBox(); txtPass.Dock = DockStyle.Top; txtPass.UseSystemPasswordChar = true;
            var cmbLevel = new ComboBox(); cmbLevel.Dock = DockStyle.Top; cmbLevel.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbLevel.Items.AddRange(new object[] { "0 (administrator)", "1", "2", "3", "4", "5" });
            cmbLevel.SelectedIndex = 5;
            var chkGroup = new CheckBox(); chkGroup.Text = "May create own groups"; chkGroup.Dock = DockStyle.Top; chkGroup.Checked = true; chkGroup.ForeColor = Asm.Text;
            var clb = new CheckedListBox(); clb.Dock = DockStyle.Fill; clb.CheckOnClick = true;
            string[] pn = { "Live", "Camera control", "Playback", "Download", "Still / Print", "Setup" };
            Perm[] pv = { Perm.Live, Perm.Camera, Perm.Playback, Perm.Download, Perm.StillPrint, Perm.Setup };
            foreach (string s in pn) clb.Items.Add(s);
            var cmbPermLevel = new ComboBox(); cmbPermLevel.Dock = DockStyle.Top; cmbPermLevel.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbPermLevel.Items.AddRange(new object[] { "0", "1", "2", "3", "4", "5" });
            cmbPermLevel.SelectedIndex = 1;
            Action loadPerm = delegate
            {
                Perm cur;
                try { cur = AsmDb.GetPerm(cmbPermLevel.SelectedIndex); } catch { cur = Perm.Live; }
                for (int i = 0; i < pv.Length; i++) clb.SetItemChecked(i, (cur & pv[i]) == pv[i]);
            };
            cmbPermLevel.SelectedIndexChanged += delegate { loadPerm(); };
            loadPerm();

            Action reload = delegate
            {
                try { users = AsmDb.ListUsers(); } catch { users = new List<UserRec>(); }
                lb.Items.Clear();
                foreach (UserRec u in users) lb.Items.Add(u.Name + (u.IsAdmin ? "   (admin)" : "   (level " + u.Level + ")"));
            };
            reload();
            UserRec editing = null;
            lb.SelectedIndexChanged += delegate
            {
                int i = lb.SelectedIndex;
                editing = i >= 0 && i < users.Count ? users[i] : null;
                if (editing == null) return;
                txtName.Text = editing.Name;
                txtPass.Text = "";
                cmbLevel.SelectedIndex = editing.IsAdmin ? 0 : Math.Max(1, Math.Min(5, editing.Level));
                chkGroup.Checked = editing.UseGroup;
            };

            var bar = Buttons(
                B("New", 70, delegate { editing = null; lb.ClearSelected(); txtName.Text = ""; txtPass.Text = ""; cmbLevel.SelectedIndex = 5; }),
                B("Save user", 110, delegate
                {
                    if (txtName.Text.Trim().Length == 0) { MessageBox.Show("Enter the user name."); return; }
                    string pw = txtPass.Text;
                    if (editing == null || pw.Length > 0)
                    {
                        string err = AsmDb.CheckPassword(pw);
                        if (err != null) { MessageBox.Show(err); return; }
                    }
                    var u = editing ?? new UserRec();
                    u.Name = txtName.Text.Trim();
                    int lv = cmbLevel.SelectedIndex;
                    u.Level = lv;
                    if (editing == null) u.IsAdmin = lv == 0;
                    u.UseGroup = chkGroup.Checked;
                    try { AsmDb.SaveUser(u, editing == null ? pw : (pw.Length > 0 ? pw : null)); }
                    catch (Exception ex) { MessageBox.Show(ex.Message); return; }
                    reload();
                }),
                B("Delete", 70, delegate
                {
                    if (editing == null || editing.IsAdmin) { MessageBox.Show("The admin user cannot be deleted."); return; }
                    if (MessageBox.Show("Delete user " + editing.Name + "?", "User", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    AsmDb.DeleteUser(editing.Id);
                    editing = null;
                    reload();
                }));
            var permBar = Buttons(B("Save level rights", 130, delegate
            {
                Perm p = Perm.None;
                for (int i = 0; i < pv.Length; i++) if (clb.GetItemChecked(i)) p |= pv[i];
                AsmDb.SetPerm(cmbPermLevel.SelectedIndex, p);
                MessageBox.Show("Level " + cmbPermLevel.SelectedIndex + " rights saved.");
            }));

            right.Controls.Add(clb);
            right.Controls.Add(permBar);
            right.Controls.Add(cmbPermLevel);
            right.Controls.Add(Lab("Access rights per level (admin always has full access):", DockStyle.Top));
            right.Controls.Add(bar);
            right.Controls.Add(chkGroup);
            right.Controls.Add(cmbLevel);
            right.Controls.Add(Lab("Level:", DockStyle.Top));
            right.Controls.Add(txtPass);
            right.Controls.Add(Lab("Password (8-32, at least 3 character types; empty = unchanged):", DockStyle.Top));
            right.Controls.Add(txtName);
            right.Controls.Add(Lab("User name:", DockStyle.Top));
            return root;
        }

        // ================= Folder =================

        Control BuildFolder()
        {
            ListBox lb; Panel right;
            Panel root = Split(out lb, out right, 220);
            List<FolderRec> folders = new List<FolderRec>();
            var txt = new TextBox(); txt.Dock = DockStyle.Top;
            var clb = new CheckedListBox(); clb.Dock = DockStyle.Fill; clb.CheckOnClick = true;
            var refs = new List<CamRef>();
            Action fillCams = delegate
            {
                clb.Items.Clear(); refs.Clear();
                foreach (NvrRecord n in Dir.Nvrs)
                    foreach (CameraRecord c in Dir.Registered(n.Id))
                    { refs.Add(new CamRef(n.Id, c.Channel)); clb.Items.Add(Dir.Title(n.Id, c.Channel)); }
            };
            fillCams();
            FolderRec cur = null;
            Action reload = delegate
            {
                try { folders = AsmDb.ListFolders(); } catch { folders = new List<FolderRec>(); }
                lb.Items.Clear();
                foreach (FolderRec f in folders) lb.Items.Add(f.Name);
            };
            reload();
            lb.SelectedIndexChanged += delegate
            {
                int i = lb.SelectedIndex;
                cur = i >= 0 && i < folders.Count ? folders[i] : null;
                if (cur == null) return;
                txt.Text = cur.Name;
                for (int k = 0; k < refs.Count; k++)
                {
                    bool on = false;
                    foreach (CamRef c in cur.Cams) if (c.Key == refs[k].Key) on = true;
                    clb.SetItemChecked(k, on);
                }
            };
            var bar = Buttons(
                B("New", 70, delegate { cur = null; lb.ClearSelected(); txt.Text = ""; fillCams(); }),
                B("Save", 80, delegate
                {
                    if (txt.Text.Trim().Length == 0) { MessageBox.Show("Enter the folder name."); return; }
                    var f = cur ?? new FolderRec();
                    f.Name = txt.Text.Trim();
                    f.Cams = new List<CamRef>();
                    for (int k = 0; k < refs.Count; k++) if (clb.GetItemChecked(k)) f.Cams.Add(refs[k]);
                    AsmDb.SaveFolder(f);
                    reload();
                }),
                B("Delete", 70, delegate
                {
                    if (cur == null) return;
                    if (MessageBox.Show("Delete folder " + cur.Name + "?", "Folder", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    AsmDb.DeleteFolder(cur.Id); cur = null; reload();
                }),
                B("Up", 60, delegate { MoveFolder(lb, folders, -1, reload); }),
                B("Down", 60, delegate { MoveFolder(lb, folders, 1, reload); }));
            right.Controls.Add(clb);
            right.Controls.Add(bar);
            right.Controls.Add(Lab("Cameras in folder:", DockStyle.Top));
            right.Controls.Add(txt);
            right.Controls.Add(Lab("Folder name (shown in the Device tree):", DockStyle.Top));
            dirHandler = delegate { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)fillCams); } catch { } };
            Dir.Changed += dirHandler;
            return root;
        }

        Action dirHandler;

        protected override void Dispose(bool disposing)
        {
            if (disposing && dirHandler != null) { Dir.Changed -= dirHandler; dirHandler = null; }
            base.Dispose(disposing);
        }

        static void MoveFolder(ListBox lb, List<FolderRec> list, int d, Action reload)
        {
            int i = lb.SelectedIndex, j = i + d;
            if (i < 0 || j < 0 || j >= list.Count) return;
            FolderRec t = list[i]; list[i] = list[j]; list[j] = t;
            var ids = new List<long>();
            foreach (FolderRec f in list) ids.Add(f.Id);
            AsmDb.ReorderFolders(ids);
            reload();
            lb.SelectedIndex = j;
        }

        // ================= Group =================

        Control BuildGroup()
        {
            ListBox lb; Panel right;
            Panel root = Split(out lb, out right, 220);
            List<GroupRec> groups = new List<GroupRec>();
            var txt = new TextBox(); txt.Dock = DockStyle.Top;
            var cmbLay = new ComboBox(); cmbLay.Dock = DockStyle.Top; cmbLay.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (ScreenLayout l in ScreenLayout.All) cmbLay.Items.Add(l.Id);
            cmbLay.SelectedItem = "4";
            var cmbParent = new ComboBox(); cmbParent.Dock = DockStyle.Top; cmbParent.DropDownStyle = ComboBoxStyle.DropDownList;
            var parentIds = new List<long>();
            var lv = new ListView(); lv.Dock = DockStyle.Fill; lv.View = View.Details; lv.FullRowSelect = true; lv.HideSelection = false;
            lv.Columns.Add("Area", Asm.S(60)); lv.Columns.Add("Camera", Asm.S(300));
            var slots = new List<CamRef>();
            Action drawSlots = delegate
            {
                ScreenLayout l = ScreenLayout.ById((string)cmbLay.SelectedItem);
                while (slots.Count < l.Count) slots.Add(null);
                while (slots.Count > l.Count) slots.RemoveAt(slots.Count - 1);
                lv.Items.Clear();
                for (int i = 0; i < slots.Count; i++)
                {
                    var it = new ListViewItem((i + 1).ToString());
                    it.SubItems.Add(slots[i] == null ? "" : Dir.Title(slots[i].NvrId, slots[i].Channel));
                    lv.Items.Add(it);
                }
            };
            cmbLay.SelectedIndexChanged += delegate { drawSlots(); };
            drawSlots();
            GroupRec cur = null;
            // induk: group lain yang bukan dirinya dan bukan turunannya (group dalam group)
            Action fillParents = delegate
            {
                cmbParent.Items.Clear(); parentIds.Clear();
                cmbParent.Items.Add("(tingkat atas)"); parentIds.Add(0);
                HashSet<long> banned = cur != null ? GroupTree.Descendants(groups, cur.Id) : new HashSet<long>();
                foreach (GroupTree.Node n in GroupTree.Flatten(groups, null))
                {
                    if (cur != null && (n.G.Id == cur.Id || banned.Contains(n.G.Id))) continue;
                    cmbParent.Items.Add(new string(' ', n.Depth * 3) + n.G.Name);
                    parentIds.Add(n.G.Id);
                }
                int pi = cur != null ? parentIds.IndexOf(cur.ParentId) : 0;
                cmbParent.SelectedIndex = pi >= 0 ? pi : 0;
            };
            Action reload = delegate
            {
                List<GroupRec> raw;
                try { raw = AsmDb.ListGroups(); } catch { raw = new List<GroupRec>(); }
                groups = new List<GroupRec>();
                lb.Items.Clear();
                foreach (GroupTree.Node n in GroupTree.Flatten(raw, null))
                {
                    groups.Add(n.G);
                    lb.Items.Add(new string(' ', n.Depth * 4) + (n.HasChildren ? "\u25BE " : "") + n.G.Name + (n.G.Owner.Length > 0 ? "   (" + n.G.Owner + ")" : ""));
                }
                fillParents();
            };
            reload();
            lb.SelectedIndexChanged += delegate
            {
                int i = lb.SelectedIndex;
                cur = i >= 0 && i < groups.Count ? groups[i] : null;
                if (cur == null) return;
                txt.Text = cur.Name;
                cmbLay.SelectedItem = ScreenLayout.Exists(cur.Layout) ? cur.Layout : "4";
                fillParents();
                slots.Clear();
                foreach (CamRef r in cur.Slots) slots.Add(r);
                drawSlots();
            };
            Action pick = delegate
            {
                if (lv.SelectedIndices.Count == 0) return;
                int i = lv.SelectedIndices[0];
                CamRef r = CameraPicker.Choose(this);
                if (r != null) { slots[i] = r; drawSlots(); lv.Items[i].Selected = true; }
            };
            lv.DoubleClick += delegate { pick(); };
            var bar = Buttons(
                B("New", 70, delegate { cur = null; lb.ClearSelected(); txt.Text = ""; slots.Clear(); drawSlots(); fillParents(); }),
                B("Choose camera...", 120, delegate { pick(); }),
                B("Clear area", 120, delegate { if (lv.SelectedIndices.Count > 0) { slots[lv.SelectedIndices[0]] = null; drawSlots(); } }),
                B("Save", 80, delegate
                {
                    if (txt.Text.Trim().Length == 0) { MessageBox.Show("Enter the group name."); return; }
                    var g = cur ?? new GroupRec();
                    g.Name = txt.Text.Trim();
                    g.Layout = (string)cmbLay.SelectedItem;
                    g.Slots = slots.ToArray();
                    g.ParentId = cmbParent.SelectedIndex >= 0 && cmbParent.SelectedIndex < parentIds.Count ? parentIds[cmbParent.SelectedIndex] : 0;
                    AsmDb.SaveGroup(g);
                    reload();
                }),
                B("Delete", 70, delegate
                {
                    if (cur == null) return;
                    if (MessageBox.Show("Delete group " + cur.Name + "?", "Group", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    AsmDb.DeleteGroup(cur.Id); cur = null; reload();
                }));
            right.Controls.Add(lv);
            right.Controls.Add(bar);
            right.Controls.Add(Lab("Area (double-click = choose camera):", DockStyle.Top));
            right.Controls.Add(cmbLay);
            right.Controls.Add(Lab("Screen layout:", DockStyle.Top));
            right.Controls.Add(cmbParent);
            right.Controls.Add(Lab("Put in a parent group. A parent group is a group without cameras that contains other groups:", DockStyle.Top));
            right.Controls.Add(txt);
            right.Controls.Add(Lab("Group name:", DockStyle.Top));
            return root;
        }

        // ================= Sequence =================

        Control BuildSequence()
        {
            ListBox lb; Panel right;
            Panel root = Split(out lb, out right, 220);
            List<SeqRec> seqs = new List<SeqRec>();
            var txt = new TextBox(); txt.Dock = DockStyle.Top;
            var lv = new ListView(); lv.Dock = DockStyle.Fill; lv.View = View.Details; lv.FullRowSelect = true; lv.HideSelection = false;
            lv.Columns.Add("No", Asm.S(40)); lv.Columns.Add("Group", Asm.S(240)); lv.Columns.Add("Seconds", Asm.S(70));
            var steps = new List<SeqStep>();
            Action draw = delegate
            {
                lv.Items.Clear();
                for (int i = 0; i < steps.Count; i++)
                {
                    var it = new ListViewItem((i + 1).ToString());
                    it.SubItems.Add(steps[i].GroupName);
                    it.SubItems.Add(steps[i].Seconds.ToString());
                    lv.Items.Add(it);
                }
            };
            var cmbG = new ComboBox(); cmbG.DropDownStyle = ComboBoxStyle.DropDownList; cmbG.Width = Asm.S(220);
            var gl = new List<GroupRec>();
            Action fillG = delegate
            {
                try { gl = AsmDb.ListGroups(); } catch { gl = new List<GroupRec>(); }
                cmbG.Items.Clear();
                foreach (GroupRec g in gl) cmbG.Items.Add(g.Name);
                if (cmbG.Items.Count > 0) cmbG.SelectedIndex = 0;
            };
            fillG();
            var numSec = new NumericUpDown(); numSec.Minimum = 1; numSec.Maximum = 3600; numSec.Value = 10; numSec.Width = Asm.S(70);
            SeqRec cur = null;
            Action reload = delegate
            {
                try { seqs = AsmDb.ListSequences(); } catch { seqs = new List<SeqRec>(); }
                lb.Items.Clear();
                foreach (SeqRec s in seqs) lb.Items.Add(s.Name);
            };
            reload();
            lb.SelectedIndexChanged += delegate
            {
                int i = lb.SelectedIndex;
                cur = i >= 0 && i < seqs.Count ? seqs[i] : null;
                if (cur == null) return;
                txt.Text = cur.Name;
                steps = new List<SeqStep>(cur.Steps);
                draw();
            };
            var addRow = new FlowLayoutPanel(); addRow.Dock = DockStyle.Bottom; addRow.Height = Asm.S(36); addRow.Tag = "nostyle";
            addRow.Controls.Add(cmbG);
            addRow.Controls.Add(numSec);
            addRow.Controls.Add(B("Add step", 120, delegate
            {
                if (cmbG.SelectedIndex < 0) return;
                var st = new SeqStep();
                st.GroupId = gl[cmbG.SelectedIndex].Id;
                st.GroupName = gl[cmbG.SelectedIndex].Name;
                st.Seconds = (int)numSec.Value;
                steps.Add(st);
                draw();
            }));
            addRow.Controls.Add(B("Delete", 70, delegate { if (lv.SelectedIndices.Count > 0) { steps.RemoveAt(lv.SelectedIndices[0]); draw(); } }));
            addRow.Controls.Add(B("Up", 60, delegate { MoveStep(lv, steps, -1, draw); }));
            addRow.Controls.Add(B("Down", 60, delegate { MoveStep(lv, steps, 1, draw); }));
            var bar = Buttons(
                B("New", 70, delegate { cur = null; lb.ClearSelected(); txt.Text = ""; steps.Clear(); draw(); fillG(); }),
                B("Save", 80, delegate
                {
                    if (txt.Text.Trim().Length == 0) { MessageBox.Show("Enter the sequence name."); return; }
                    var s = cur ?? new SeqRec();
                    s.Name = txt.Text.Trim();
                    s.Steps = new List<SeqStep>(steps);
                    AsmDb.SaveSequence(s);
                    reload();
                }),
                B("Delete", 70, delegate
                {
                    if (cur == null) return;
                    if (MessageBox.Show("Delete sequence " + cur.Name + "?", "Sequence", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    AsmDb.DeleteSequence(cur.Id); cur = null; reload();
                }),
                B("Reload groups", 130, delegate { fillG(); }));
            right.Controls.Add(lv);
            right.Controls.Add(addRow);
            right.Controls.Add(bar);
            right.Controls.Add(Lab("Steps (the group changes every N seconds, repeating):", DockStyle.Top));
            right.Controls.Add(txt);
            right.Controls.Add(Lab("Sequence name:", DockStyle.Top));
            return root;
        }

        static void MoveStep(ListView lv, List<SeqStep> steps, int d, Action draw)
        {
            if (lv.SelectedIndices.Count == 0) return;
            int i = lv.SelectedIndices[0], j = i + d;
            if (j < 0 || j >= steps.Count) return;
            SeqStep t = steps[i]; steps[i] = steps[j]; steps[j] = t;
            draw();
            lv.Items[j].Selected = true;
        }

        // ================= Default screen =================

        Control BuildDefaultScreen()
        {
            AppSettings s = AppSettings.Current;
            var p = new SettingsPage();
            var lays = new List<string>();
            foreach (ScreenLayout l in ScreenLayout.All) lays.Add(l.Id);
            string[] la = lays.ToArray();
            var gnames = new List<string>(); gnames.Add("");
            var snames = new List<string>(); snames.Add("");
            try
            {
                foreach (GroupRec g in AsmDb.ListGroups()) gnames.Add(g.Name);
                foreach (SeqRec q in AsmDb.ListSequences()) snames.Add(q.Name);
            }
            catch { }
            p.Heading("Operation window");
            p.Combo("Initial screen layout", la, s.OpLayout, delegate(string v) { s.OpLayout = v; }, null);
            p.Num("Maximum number of areas", 1, 25, s.OpMaxAreas, delegate(int v) { s.OpMaxAreas = v; }, "Screen layouts with more areas are hidden from the menu.");
            p.Text("Screen layout icons in the toolbar (comma separated)", s.LayoutShortcuts, delegate(string v) { s.LayoutShortcuts = v; }, "Contoh: 1,4,9,16,25");
            p.Combo("Group at start", gnames.ToArray(), s.OpStartGroup ?? "", delegate(string v) { s.OpStartGroup = v; }, null);
            p.Combo("Sequence at start", snames.ToArray(), s.OpStartSequence ?? "", delegate(string v) { s.OpStartSequence = v; }, "Used when Group is empty.");
            p.Check("Resume playback when changing camera", s.ResumePlayback, delegate(bool v) { s.ResumePlayback = v; }, null);
            p.Heading("Live window");
            p.Combo("Initial screen layout", la, s.LiveLayout, delegate(string v) { s.LiveLayout = v; }, null);
            p.Num("Maximum number of areas", 1, 25, s.LiveMaxAreas, delegate(int v) { s.LiveMaxAreas = v; }, null);
            p.Num("Number of Live windows at start (0-4)", 0, 4, s.LiveWindowsOnStart, delegate(int v) { s.LiveWindowsOnStart = v; }, null);
            p.Text("Contents of Live windows at start", s.LiveStartItems, delegate(string v) { s.LiveStartItems = v; }, "Format: 1=g:NamaGroup;2=s:NamaSequence");
            p.Check("Open Map window at start", s.MapOnStart, delegate(bool v) { s.MapOnStart = v; }, null);
            p.Check("Camera icon names on the map", s.ShowIconNames, delegate(bool v) { s.ShowIconNames = v; }, null);
            p.Heading("Decode & stream");
            p.Check("Decode width automatic by number of areas", s.AutoDecodeWidth, delegate(bool v) { s.AutoDecodeWidth = v; }, null);
            p.Num("Manual decode width (px)", 0, 3840, s.DecodeWidth, delegate(int v) { s.DecodeWidth = v; }, "Used when automatic is off. 0 = original size.");
            p.Check("Live via RTSP (all cameras)", s.LiveAllRtsp, delegate(bool v) { s.LiveAllRtsp = v; }, "Live uses RTSP directly to the camera: the substream in multi-area, the main stream in 1 area. If the RTSP URL is not set, the NVR stream is used as a fallback.");
            p.Check("Live decoder: LibVLC (experimental, off by default)", s.UseVlcDecoder, delegate(bool v) { s.UseVlcDecoder = v; }, "Status: " + Vlc.Describe() + ". Decodes inside the application and draws straight into the area window without ffmpeg. Fisheye/virtual PTZ automatically use ffmpeg. Turn off to go back to ffmpeg. Takes effect after the stream is reopened.");
            p.Text("ffmpeg 9 DLL folder (Direct3D wall)", s.D3dFfmpegDir, delegate(string v) { s.D3dFfmpegDir = v.Trim(); }, "Folder containing avcodec-63.dll, avformat-63.dll, avutil-61.dll, swscale-10.dll, swresample-7.dll, avfilter-12.dll, avdevice-63.dll (ffmpeg 9.0 'shared'). Empty = search automatically in the ffmpeg9 folder next to the application.");
            p.Check("Round fisheye camera: rotate the picture with the mouse", s.AutoFisheye, delegate(bool v) { s.AutoFisheye = v; }, "For cameras whose picture is round (fisheye lens, dark corners) and not yet dewarped: drag with the mouse to rotate the picture freely through 360 degrees (GPU tile). Right-click > Fisheye > Reset rotation. For dewarping choose a mode via right-click > Fisheye.");
            p.Check("Adaptive stream (choose sub / main by tile size)", s.AdaptiveStream, delegate(bool v) { s.AdaptiveStream = v; }, "Like XProtect: a tile whose width exceeds the substream resolution automatically uses the main stream, a small tile uses the substream. Applies to the Direct3D wall (when opened) and GPU tiles in Operation/Live (automatically when the size changes).");
            p.Check("Operation / Live window uses the GPU (Direct3D)", s.D3dLive, delegate(bool v) { s.D3dLive = v; }, "Decodes H.264/H.265 on the GPU and draws with Direct3D. Needs IproD3D.dll and the ffmpeg 9 DLLs (ffmpeg9 folder next to the application). If missing, the old decoder is used automatically. Fisheye/dewarp still use the old decoder. Takes effect after the stream is reopened.");
            p.Num("Wall Direct3D: batas stream", 1, 96, s.D3dMaxStreams, delegate(int v) { s.D3dMaxStreams = v; }, "Raise gradually (4, 16, 32, ...) while watching the GPU/CPU load. Streams above the limit are not opened.");
            p.Num("Wall Direct3D: fps", 5, 30, s.D3dFps, delegate(int v) { s.D3dFps = v; }, "Frames per second drawn in each tile.");
            p.Combo("GPU mosaic", new string[] { "auto", "nvidia", "intel" }, s.MosaicGpu, delegate(string v) { s.MosaicGpu = v; }, "Used by the 'GPU mosaic' menu: auto = try NVIDIA then Intel Quick Sync. On a laptop/PC with two GPUs, choose the GPU the wall monitor is connected to.");
            p.Check("Live via relay server (MediaMTX)", s.UseRelay, delegate(bool v) { s.UseRelay = v; if (v) System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { ServerLink.RefreshRelayNow(); } catch { } }); }, "Status: " + ServerRelay.Status + ". The server pulls each camera once and shares it with all clients (the camera/NVR is not loaded by duplicate connections). This does not reduce the decode load on this PC. If the relay is unavailable, the camera is opened directly. Takes effect after the stream is reopened.");
            p.Text("MediaMTX relay address (optional)", s.RelayAddress, delegate(string v) { s.RelayAddress = v.Trim(); }, "Empty = follow the server (host from 'Server address' + port from the server). Fill in if MediaMTX runs on another machine, e.g. 192.168.1.20 or 192.168.1.20:8554. The read-only login is still taken from the server.");
            p.Check("BMP frames for RTSP live (experimental, off by default)", s.UseBmpFrames, delegate(bool v) { s.UseBmpFrames = v; }, "Reduces CPU: ffmpeg does not encode JPEG and the application does not decode JPEG (slightly more pipe/RAM use). Turn off if the picture is corrupted. Takes effect after the stream is reopened.");
            p.Num("Small area fps limit (0 = automatic)", 0, 30, s.WallFps, delegate(int v) { s.WallFps = v; },
                "Frame rate limit per area when there are many areas/windows. Automatic: >40 streams 15 fps, >16 streams 20 fps, >6 streams 25 fps. Raise it if the CPU still has headroom (see 'Stream .. CPU ..' below), lower it if the picture stutters. Takes effect after the stream is reopened.");
            p.Check("Multi-area uses the substream", s.UseSubstreamMulti, delegate(bool v) { s.UseSubstreamMulti = v; }, "Order: NVR substream -> camera RTSP substream -> main stream.");
            p.Applied += Notify;
            return p;
        }

        // ================= Map =================

        Control BuildMap()
        {
            ListBox lb; Panel right;
            Panel root = Split(out lb, out right, 200);
            List<MapRec> maps = new List<MapRec>();
            MapRec cur = null;
            var txt = new TextBox(); txt.Dock = DockStyle.Top;
            var canvas = new MapCanvas(); canvas.Dock = DockStyle.Fill; canvas.EditMode = true;
            var tree = new DeviceTreePanel(); tree.Dock = DockStyle.Left; tree.Width = Asm.S(220);
            Action reload = delegate
            {
                try { maps = AsmDb.ListMaps(true); } catch { maps = new List<MapRec>(); }
                lb.Items.Clear();
                foreach (MapRec m in maps) lb.Items.Add(m.Name);
            };
            reload();
            lb.SelectedIndexChanged += delegate
            {
                int i = lb.SelectedIndex;
                cur = i >= 0 && i < maps.Count ? maps[i] : null;
                if (cur == null) return;
                txt.Text = cur.Name;
                canvas.Map = cur;
            };
            var bar = Buttons(
                B("New", 70, delegate
                {
                    cur = new MapRec();
                    cur.Name = "New map";
                    lb.ClearSelected();
                    txt.Text = cur.Name;
                    canvas.Map = cur;
                }),
                B("Choose picture...", 120, delegate
                {
                    if (cur == null) return;
                    using (var d = new OpenFileDialog())
                    {
                        d.Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp";
                        if (d.ShowDialog(this) != DialogResult.OK) return;
                        try
                        {
                            byte[] b = File.ReadAllBytes(d.FileName);
                            if (b.Length > 8 * 1024 * 1024) { MessageBox.Show("The image is too large (max. 8 MB)."); return; }
                            cur.Image = b;
                            canvas.Map = cur;
                        }
                        catch (Exception ex) { MessageBox.Show(ex.Message); }
                    }
                }),
                B("Map icons...", 100, delegate
                {
                    if (cur == null) return;
                    ContextMenuStrip m = Asm.Menu();
                    foreach (MapRec t in maps)
                    {
                        if (t.Id == cur.Id) continue;
                        MapRec tt = t;
                        Asm.Item(m, tt.Name, delegate { canvas.AddIcon(1, 0, 0, tt.Id, new Point(canvas.Width / 2, canvas.Height / 2)); });
                    }
                    if (m.Items.Count == 0) { MessageBox.Show("There is no other map yet (save the target map first)."); return; }
                    m.Show(Cursor.Position);
                }),
                B("Delete icon", 90, delegate { canvas.RemoveSelected(); }),
                B("Save", 80, delegate
                {
                    if (cur == null) return;
                    if (txt.Text.Trim().Length == 0) { MessageBox.Show("Enter the map name."); return; }
                    cur.Name = txt.Text.Trim();
                    try { AsmDb.SaveMap(cur); } catch (Exception ex) { MessageBox.Show(ex.Message); return; }
                    reload();
                }),
                B("Delete map", 90, delegate
                {
                    if (cur == null || cur.Id == 0) return;
                    if (MessageBox.Show("Delete map " + cur.Name + "?", "Map", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    AsmDb.DeleteMap(cur.Id); cur = null; canvas.Map = null; reload();
                }));
            right.Controls.Add(canvas);
            right.Controls.Add(tree);
            right.Controls.Add(bar);
            right.Controls.Add(Lab("Drag cameras from the tree onto the map; drag icons to move them. Click an icon then 'Delete icon'.", DockStyle.Top));
            right.Controls.Add(txt);
            right.Controls.Add(Lab("Map name:", DockStyle.Top));
            return root;
        }

        // ================= Event =================

        Control BuildEvent()
        {
            AppSettings s = AppSettings.Current;
            var p = new SettingsPage();
            p.Check("Popup notification on events", s.EventPopup, delegate(bool v) { s.EventPopup = v; }, null);
            p.Check("Buzzer on notifications", s.EventBuzzer, delegate(bool v) { s.EventBuzzer = v; }, "Sounds until the notification is closed.");
            p.Num("NVR status check interval (seconds, 0 = off)", 0, 3600, s.EventPollSec, delegate(int v) { s.EventPollSec = v; }, "as_getinfo.cgi: camera connection status.");
            p.Check("Fetch NVR error log (loglist.cgi)", s.ErrLogPoll, delegate(bool v) { s.ErrLogPoll = v; }, null);
            p.Applied += delegate { EventMonitor.Poke(); Notify(); };
            return p;
        }

        // ================= Export / Import database =================

        void ExportDb()
        {
            DialogResult r = MessageBox.Show(
                "Include the NVR/camera passwords in the export file?\n\nYes = encrypted with the passphrase you enter (needed when importing).\n" +
                "No = passwords are cleared; enter the NVR passwords again after the import.",
                "Export database", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return;
            string pass = null;
            if (r == DialogResult.Yes)
            {
                pass = PassphraseDialog.Ask(this, "Passphrase export", "Enter a passphrase to encrypt the NVR/camera passwords in this file. Keep it safe; without the passphrase the passwords cannot be recovered.", true);
                if (pass == null) return;
            }
            using (var d = new SaveFileDialog())
            {
                d.Filter = "Database AMAN 300 (*.iprodb)|*.iprodb";
                d.FileName = "iprotool_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".iprodb";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Cursor = Cursors.WaitCursor;
                    DbTransfer.Export(d.FileName, pass);
                    MessageBox.Show("Database exported to:\n" + d.FileName, "Export database");
                }
                catch (Exception ex) { MessageBox.Show("Export failed: " + ex.Message, "Export database"); }
                finally { Cursor = Cursors.Default; }
            }
        }

        void ImportDb()
        {
            using (var d = new OpenFileDialog())
            {
                d.Filter = "AMAN 300 database (*.iprodb;*.db)|*.iprodb;*.db|All files|*.*";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                bool needs;
                string err = DbTransfer.Inspect(d.FileName, out needs);
                if (err != null) { MessageBox.Show(err, "Import database"); return; }
                if (MessageBox.Show("Import will REPLACE all current data (NVRs, cameras, folders, groups, sequences, maps, users, fisheye) with the contents of the file.\n" +
                    "The current database is backed up automatically, and the application will restart.\n\nContinue?", "Import database",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                string pass = null;
                if (needs)
                {
                    pass = PassphraseDialog.Ask(this, "Passphrase import", "This file contains encrypted NVR/camera passwords. Enter the passphrase used at export.", false);
                    if (pass == null) return;
                }
                try
                {
                    Cursor = Cursors.WaitCursor;
                    string backup = DbTransfer.Import(d.FileName, pass);
                    MessageBox.Show("Import finished." + (backup.Length > 0 ? "\nBackup of the old database:\n" + backup : "") + "\n\nThe application will restart.", "Import database");
                    AppLifecycle.RequestRestart();
                }
                catch (Exception ex) { MessageBox.Show("Import failed (old data unchanged): " + ex.Message, "Import database"); }
                finally { Cursor = Cursors.Default; }
            }
        }

        // ================= Maintenance =================

        Control BuildMaintenance()
        {
            var p = new SettingsPage();
            p.Heading("Maintenance");
            p.Button("Clear logs in panel", "Clear Alarm / Device / Network logs", delegate
            {
                IproNvrTool.Events.Clear(IproNvrTool.Events.Alarm);
                IproNvrTool.Events.Clear(IproNvrTool.Events.Device);
                IproNvrTool.Events.Clear(IproNvrTool.Events.Net);
            });
            p.Button("Reload NVR/camera list", "Reload from database", delegate { Dir.Reload(); });
            p.Button("Log out all NVR sessions", "Log out UID", delegate
            {
                System.Threading.Tasks.Task.Run(delegate { Pool.LogoutAll(); Sessions.LogoutAll(); });
            });
            p.Button("Check NVR status now", "Poll now", delegate { EventMonitor.Poke(); });
            p.Button("Application log folder", "Open folder", delegate
            {
                try { System.Diagnostics.Process.Start(Log.Directory); } catch (Exception ex) { MessageBox.Show(ex.Message); }
            });
            p.Heading("Database (NVRs, cameras, folders, groups, sequences, maps, users, fisheye)");
            p.Button("Export database", "Export to file...", delegate { ExportDb(); });
            p.Button("Import database", "Import from file...", delegate { ImportDb(); });
            p.Button("Data folder (database)", "Open folder", delegate
            {
                try { System.Diagnostics.Process.Start(Path.GetDirectoryName(Db.FilePath)); } catch (Exception ex) { MessageBox.Show(ex.Message); }
            });
            return p;
        }
    }
}
