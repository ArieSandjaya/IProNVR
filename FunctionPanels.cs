using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Pohon perangkat: folder -> kamera (atau NVR -> kamera bila belum ada folder). Seret kamera ke area gambar.</summary>
    public class DeviceTreePanel : Panel
    {
        readonly TreeView tv = new TreeView();
        string filter = "";
        public event Action<CamRef> CameraActivated;
        public event Action<CamRef> CameraSelected;

        public DeviceTreePanel()
        {
            Tag = "nostyle";
            BackColor = Asm.Panel;
            tv.Dock = DockStyle.Fill;
            tv.BackColor = Asm.Panel;
            tv.ForeColor = Asm.Text;
            tv.BorderStyle = BorderStyle.None;
            tv.Font = Asm.F(10f, false);
            tv.ShowLines = false;
            tv.ShowPlusMinus = false;           // segitiga buka/tutup digambar sendiri
            tv.ShowRootLines = false;
            tv.FullRowSelect = true;
            tv.HideSelection = false;
            tv.ItemHeight = Asm.S(32);
            tv.Indent = Asm.S(8);
            tv.DrawMode = TreeViewDrawMode.OwnerDrawAll;
            tv.DrawNode += OnDrawNode;
            tv.MouseDown += OnTreeMouseDown;
            tv.HandleCreated += delegate { try { SetWindowTheme(tv.Handle, "DarkMode_Explorer", null); } catch { } };
            tv.Tag = "nostyle";
            tv.ItemDrag += OnItemDrag;
            tv.NodeMouseDoubleClick += delegate(object s, TreeNodeMouseClickEventArgs e)
            {
                CamRef r = e.Node.Tag as CamRef;
                if (r != null && CameraActivated != null) CameraActivated(r);
            };
            tv.AfterSelect += delegate(object s, TreeViewEventArgs e)
            {
                CamRef r = e.Node.Tag as CamRef;
                if (r != null && CameraSelected != null) CameraSelected(r);
            };
            Controls.Add(tv);
            Rebuild();
            Dir.Changed += OnDirChanged;
            Dir.StatusChanged += OnStatusOnly;
        }

        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hWnd, string app, string idList);

        // ---------- gambar pohon gaya Smart Client: segitiga, ikon NVR / kamera, nama; baris terpilih terang ----------

        void OnTreeMouseDown(object sender, MouseEventArgs e)
        {
            TreeNode n = tv.GetNodeAt(e.X, e.Y);
            if (n == null || n.Level != 0 || n.Nodes.Count == 0) return;
            if (e.X < Asm.S(30)) { if (n.IsExpanded) n.Collapse(); else n.Expand(); }
        }

        void OnDrawNode(object sender, DrawTreeNodeEventArgs e)
        {
            TreeNode n = e.Node;
            if (n == null || e.Bounds.Height <= 0) return;
            Graphics g = e.Graphics;
            var row = new Rectangle(0, e.Bounds.Top, tv.ClientSize.Width, tv.ItemHeight);
            bool sel = (e.State & TreeNodeStates.Selected) != 0;
            using (var b = new SolidBrush(Asm.Panel)) g.FillRectangle(b, row);
            if (sel) using (var b = new SolidBrush(Asm.SelRow)) g.FillRectangle(b, Asm.S(6), row.Top + 1, Math.Max(0, row.Width - Asm.S(12)), row.Height - 2);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int cy = row.Top + row.Height / 2;
            CamRef r = n.Tag as CamRef;
            int xText;
            Color col = sel ? Asm.SelText : Asm.Text;
            if (n.Level == 0)
            {
                if (n.Nodes.Count > 0) DrawExpander(g, Asm.S(18), cy, n.IsExpanded, col);
                DrawNvrIcon(g, Asm.S(40), cy, col);
                xText = Asm.S(56);
            }
            else
            {
                xText = Asm.S(66);
                if (r != null)
                {
                    int st = Dir.Status(r.NvrId, r.Channel);
                    if (st == 2) col = sel ? Color.FromArgb(150, 30, 20) : Asm.Danger;
                    else if (st == 0) col = sel ? Color.FromArgb(90, 90, 90) : Asm.Muted;
                    CameraRecord cr = Dir.Cam(r.NvrId, r.Channel);
                    bool dome = cr == null || !string.IsNullOrWhiteSpace(cr.IpAddress);
                    DrawCamIcon(g, Asm.S(46), cy, col, dome);
                    if (Dir.IsRecording(r.NvrId, r.Channel))
                        using (var b = new SolidBrush(Color.FromArgb(220, 40, 30))) g.FillEllipse(b, tv.ClientSize.Width - Asm.S(24), cy - Asm.S(4), Asm.S(8), Asm.S(8));
                }
                else { col = Asm.Muted; xText = Asm.S(46); }      // keterangan (belum ada kamera, dll)
            }
            var rc = new Rectangle(xText, row.Top, Math.Max(10, tv.ClientSize.Width - xText - Asm.S(28)), row.Height);
            TextRenderer.DrawText(g, n.Text, tv.Font, rc, col, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        /// <summary>Segitiga buka/tutup seperti pohon Smart Client: miring penuh = terbuka, garis ke kanan = tertutup.</summary>
        internal static void DrawExpander(Graphics g, int cx, int cy, bool open, Color c)
        {
            int h = Math.Max(3, Asm.S(5));
            if (open)
                using (var b = new SolidBrush(c)) g.FillPolygon(b, new Point[] { new Point(cx + h - 1, cy - h + 1), new Point(cx + h - 1, cy + h - 1), new Point(cx - h + 1, cy + h - 1) });
            else
                using (var p = new Pen(c, 1.2f)) g.DrawPolygon(p, new Point[] { new Point(cx - h / 2, cy - h), new Point(cx + h / 2 + 1, cy), new Point(cx - h / 2, cy + h) });
        }

        static void DrawNvrIcon(Graphics g, int cx, int cy, Color c)
        {
            int w = Asm.S(18), h = Asm.S(7);
            var rc = new Rectangle(cx - w / 2, cy - h / 2, w, h);
            using (var path = new System.Drawing.Drawing2D.GraphicsPath())
            {
                int d = Asm.S(3);
                path.AddArc(rc.X, rc.Y, d, d, 180, 90); path.AddArc(rc.Right - d, rc.Y, d, d, 270, 90);
                path.AddArc(rc.Right - d, rc.Bottom - d, d, d, 0, 90); path.AddArc(rc.X, rc.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                using (var b = new SolidBrush(c)) g.FillPath(b, path);
            }
        }

        static void DrawCamIcon(Graphics g, int cx, int cy, Color c, bool dome)
        {
            using (var b = new SolidBrush(c))
            {
                if (dome)
                {
                    // dome: pelat atas + badan menyempit ke bawah
                    int w = Asm.S(14), top = cy - Asm.S(5);
                    g.FillRectangle(b, cx - w / 2, top, w, Asm.S(3));
                    g.FillPolygon(b, new Point[] { new Point(cx - Asm.S(5), top + Asm.S(4)), new Point(cx + Asm.S(5), top + Asm.S(4)),
                        new Point(cx + Asm.S(2), top + Asm.S(9)), new Point(cx - Asm.S(2), top + Asm.S(9)) });
                }
                else
                {
                    // box/bullet: badan memanjang + lensa di kiri
                    g.FillRectangle(b, cx - Asm.S(5), cy - Asm.S(3), Asm.S(11), Asm.S(6));
                    g.FillRectangle(b, cx - Asm.S(8), cy - Asm.S(2), Asm.S(3), Asm.S(4));
                }
            }
        }

        DateTime _lastPaint = DateTime.MinValue;
        /// <summary>Status koneksi/rekam hanya mengubah warna & titik REC (digambar saat paint): cukup repaint, tanpa bangun ulang pohon.</summary>
        void OnStatusOnly()
        {
            try
            {
                if (!IsHandleCreated || IsDisposed) return;
                if ((DateTime.UtcNow - _lastPaint).TotalMilliseconds < 1000) return;
                _lastPaint = DateTime.UtcNow;
                BeginInvoke((Action)delegate { if (!IsDisposed) tv.Invalidate(); });
            }
            catch { }
        }

        int _rebuildPending;
        /// <summary>Dir.StatusChanged bisa datang puluhan kali per detik (75 kamera): gabungkan jadi satu rebuild tiap ~1,5 dtk.</summary>
        void OnDirChanged()
        {
            if (System.Threading.Interlocked.Exchange(ref _rebuildPending, 1) != 0) return;
            try
            {
                if (!IsHandleCreated || IsDisposed) { _rebuildPending = 0; return; }
                BeginInvoke((Action)delegate
                {
                    var t = new System.Windows.Forms.Timer();
                    t.Interval = 1500;
                    t.Tick += delegate
                    {
                        t.Stop(); t.Dispose();
                        _rebuildPending = 0;
                        if (!IsDisposed) Rebuild();
                    };
                    t.Start();
                });
            }
            catch { _rebuildPending = 0; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Dir.Changed -= OnDirChanged; Dir.StatusChanged -= OnStatusOnly; }
            base.Dispose(disposing);
        }

        void OnItemDrag(object sender, ItemDragEventArgs e)
        {
            TreeNode n = e.Item as TreeNode;
            CamRef r = n == null ? null : n.Tag as CamRef;
            if (r == null) return;
            if (!AsmApp.Can(Perm.Live)) return;
            tv.DoDragDrop("asmcam:" + r.NvrId + ":" + r.Channel, DragDropEffects.Copy);
        }

        bool Match(long nvrId, int ch)
        {
            if (filter.Length == 0) return true;
            return Dir.Title(nvrId, ch).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        TreeNode CamNode(long nvrId, int ch)
        {
            var n = new TreeNode(Dir.CamName(nvrId, ch));
            n.Tag = new CamRef(nvrId, ch);
            int st = Dir.Status(nvrId, ch);
            n.ForeColor = st == 2 ? Asm.Danger : (st == 0 ? Asm.Muted : Asm.Text);
            return n;
        }

        public bool Filter(string text)
        {
            filter = text ?? "";
            return Rebuild();
        }

        /// <summary>Bangun ulang pohon; true bila ada kamera yang cocok dengan filter.</summary>
        public bool Rebuild()
        {
            var open = new HashSet<string>();
            foreach (TreeNode n in tv.Nodes) if (n.IsExpanded) open.Add(n.Text);
            bool any = false;
            string selKey = null;
            CamRef selRef = tv.SelectedNode == null ? null : tv.SelectedNode.Tag as CamRef;
            if (selRef != null) selKey = selRef.NvrId + ":" + selRef.Channel;
            TreeNode topNode = tv.TopNode;
            string topText = topNode == null ? null : topNode.Text;
            tv.BeginUpdate();
            try
            {
            tv.Nodes.Clear();
            List<FolderRec> folders;
            try { folders = AsmDb.ListFolders(); }
            catch { folders = new List<FolderRec>(); }
            if (folders.Count > 0)
            {
                foreach (FolderRec f in folders)
                {
                    var fn = new TreeNode(f.Name);
                    foreach (CamRef r in f.Cams)
                    {
                        if (Dir.Nvr(r.NvrId) == null || !Match(r.NvrId, r.Channel)) continue;
                        TreeNode cn = CamNode(r.NvrId, r.Channel);
                        cn.Text = Dir.Title(r.NvrId, r.Channel);
                        fn.Nodes.Add(cn);
                        any = true;
                    }
                    if (fn.Nodes.Count > 0 || filter.Length == 0) tv.Nodes.Add(fn);
                }
            }
            // NVR (semua) -> kamera. Bila sudah ada folder, hanya kamera yang belum masuk folder manapun yang ditampilkan di sini,
            // sehingga kamera dari NVR ke-2, ke-3, dst tidak hilang.
            var inFolder = new HashSet<string>();
            foreach (FolderRec f in folders) foreach (CamRef r in f.Cams) inFolder.Add(r.NvrId + ":" + r.Channel);
            foreach (NvrRecord nvr in Dir.Nvrs)
            {
                var nn = new TreeNode(nvr.Name);
                foreach (CameraRecord c in Dir.Registered(nvr.Id))
                {
                    if (inFolder.Contains(nvr.Id + ":" + c.Channel)) continue;
                    if (!Match(nvr.Id, c.Channel)) continue;
                    nn.Nodes.Add(CamNode(nvr.Id, c.Channel));
                    any = true;
                }
                if (nn.Nodes.Count == 0 && filter.Length == 0)
                {
                    // NVR tampil walau belum ada kamera (mis. menunggu pembacaan daftar kamera dari NVR)
                    bool allInFolders = Dir.Cameras(nvr.Id).Count > 0;
                    var ph = new TreeNode(allInFolders ? "(all cameras are in folders)" : "(no cameras yet)");
                    ph.ForeColor = Asm.Muted;
                    nn.Nodes.Add(ph);
                }
                if (nn.Nodes.Count > 0) tv.Nodes.Add(nn);
            }
            if (filter.Length > 0) tv.ExpandAll();
            else foreach (TreeNode n in tv.Nodes) if (open.Count == 0 || open.Contains(n.Text)) n.Expand();
            // pulihkan pilihan & posisi gulir agar daftar tidak "melompat" tiap pembaruan status
            if (selKey != null)
            {
                foreach (TreeNode n in tv.Nodes) foreach (TreeNode c in n.Nodes)
                {
                    CamRef cr = c.Tag as CamRef;
                    if (cr != null && (cr.NvrId + ":" + cr.Channel) == selKey) { tv.SelectedNode = c; break; }
                }
            }
            if (topText != null)
                foreach (TreeNode n in tv.Nodes) if (n.Text == topText) { try { tv.TopNode = n; } catch { } break; }
            }
            finally { tv.EndUpdate(); }
            return any;
        }
    }

    /// <summary>Daftar "Views" (group: pola layar + kamera per area). Klik sekali pada view = buka; klik ganda pada folder = buka / tutup.</summary>
    public class GroupPanel : Panel
    {
        readonly ListBox lb = new ListBox();
        List<GroupRec> groups = new List<GroupRec>();
        string filter = "";
        long lastChosen;
        DateTime lastChosenAt;
        public event Action<GroupRec> GroupChosen;

        // ---- mode Setup: kelola group dan view langsung di panel ----
        readonly FlowLayoutPanel setupBar = new FlowLayoutPanel();
        long newGroupId;                                  // group yang baru dibuat dan masih kosong dianggap folder
        public Func<string, bool> Confirm = delegate(string m) { return MessageBox.Show(m, "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes; };
        public Func<GroupRec> NewViewSource;              // isi view baru (layout + kamera) dari tampilan saat ini
        public event Action<GroupRec> ViewCreated;        // view baru dibuat: buka dan jadikan target edit
        public event Action<List<long>> GroupsDeleted;
        public event Action<GroupRec> GroupRenamed;
        public AsmButton BtnNewGroup, BtnNewView, BtnRename, BtnCopy, BtnDelete;

        public bool SetupMode
        {
            get { return setupBar.Visible; }
            set { setupBar.Visible = value; lb.Invalidate(); }
        }

        AsmButton SetupBtn(string text, string tip, Action click)
        {
            var b = new AsmButton();
            b.Label = text;
            b.Font = Asm.F(8.5f, false);
            b.Size = new Size(Asm.S(88), Asm.S(26));
            b.Margin = new Padding(Asm.S(2), Asm.S(3), 0, Asm.S(3));
            b.Click += delegate { click(); };
            new ToolTip().SetToolTip(b, tip);
            setupBar.Controls.Add(b);
            return b;
        }

        bool IsFolder(GroupRec g)
        {
            if (g == null) return false;
            foreach (GroupRec x in groups) if (x.ParentId == g.Id) return true;
            return g.Id == newGroupId && !GroupTree.HasSlots(g);
        }

        long ParentForNew()
        {
            GroupRec c = Current;
            if (c == null) return 0;
            return IsFolder(c) ? c.Id : c.ParentId;
        }

        static string OwnerForNew()
        {
            return AsmApp.User != null && AsmApp.User.UseGroup && !AsmApp.User.IsAdmin ? AsmApp.User.Name : "";
        }

        /// <summary>Pilih view/group berdasarkan id (membuka induk yang tertutup).</summary>
        public void SelectGroup(long id)
        {
            var byId = new Dictionary<long, GroupRec>();
            foreach (GroupRec g in groups) byId[g.Id] = g;
            GroupRec c; int guard = 0;
            if (byId.TryGetValue(id, out c))
                while (c != null && c.ParentId > 0 && guard++ < 50) { collapsed.Remove(c.ParentId); byId.TryGetValue(c.ParentId, out c); }
            Apply();
            for (int i = 0; i < shown.Count; i++) if (shown[i].Id == id) { lb.SelectedIndex = i; return; }
        }

        void CreateGroup()
        {
            string name = Ui.Ask("New group", "Group name:", "New Group");
            if (string.IsNullOrWhiteSpace(name)) return;
            var g = new GroupRec();
            g.Name = name.Trim(); g.Layout = "1"; g.Owner = OwnerForNew(); g.ParentId = ParentForNew();
            try { g.Id = AsmDb.SaveGroup(g); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Views"); return; }
            newGroupId = g.Id;
            Reload();
            SelectGroup(g.Id);
        }

        void CreateView()
        {
            string name = Ui.Ask("New view", "View name:", "New View");
            if (string.IsNullOrWhiteSpace(name)) return;
            GroupRec src = NewViewSource != null ? NewViewSource() : null;
            var g = new GroupRec();
            g.Name = name.Trim(); g.Owner = OwnerForNew(); g.ParentId = ParentForNew();
            g.Layout = src != null ? src.Layout : "4";
            g.Slots = src != null ? src.Slots : new CamRef[0];
            try { g.Id = AsmDb.SaveGroup(g); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Views"); return; }
            Reload();
            SelectGroup(g.Id);
            if (ViewCreated != null) ViewCreated(g);
        }

        /// <summary>Data terbaru dari database (isi view bisa berubah karena simpan otomatis di mode Setup).</summary>
        GroupRec Fresh(GroupRec g)
        {
            try { GroupRec f = AsmDb.GetGroup(g.Id); return f ?? g; }
            catch { return g; }
        }

        void RenameCurrent()
        {
            GroupRec g = Current;
            if (g == null) return;
            g = Fresh(g);
            string name = Ui.Ask("Rename", "New name:", g.Name);
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == g.Name) return;
            g.Name = name.Trim();
            try { AsmDb.SaveGroup(g); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Views"); return; }
            long id = g.Id;
            Reload();
            SelectGroup(id);
            if (GroupRenamed != null) GroupRenamed(g);
        }

        void CopyCurrent()
        {
            GroupRec g = Current;
            if (g == null) return;
            if (IsFolder(g)) { MessageBox.Show("Select a view to copy (groups cannot be copied).", "Views"); return; }
            g = Fresh(g);
            var c = new GroupRec();
            c.Name = g.Name + " (2)"; c.Layout = g.Layout; c.Owner = g.Owner; c.ParentId = g.ParentId;
            c.Slots = (CamRef[])g.Slots.Clone();
            try { c.Id = AsmDb.SaveGroup(c); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Views"); return; }
            Reload();
            SelectGroup(c.Id);
        }

        void DeleteCurrent()
        {
            GroupRec g = Current;
            if (g == null) return;
            HashSet<long> kids = GroupTree.Descendants(groups, g.Id);
            string msg = kids.Count > 0
                ? "Delete group \"" + g.Name + "\" with all " + kids.Count + " view(s) and group(s) inside it?"
                : "Delete \"" + g.Name + "\"?";
            if (!Confirm(msg)) return;
            var ids = new List<long>(kids);
            ids.Add(g.Id);
            try { foreach (long id in ids) AsmDb.DeleteGroup(id); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Views"); }
            Reload();
            if (GroupsDeleted != null) GroupsDeleted(ids);
        }

        /// <summary>Tombol mode Setup dapat dipakai bila ada pilihan.</summary>
        void UpdateSetupButtons()
        {
            bool has = Current != null;
            BtnRename.Enabled = has; BtnCopy.Enabled = has; BtnDelete.Enabled = has;
        }

        public GroupPanel()
        {
            Tag = "nostyle";
            BackColor = Asm.Panel;
            lb.Dock = DockStyle.Fill;
            lb.BackColor = Asm.Panel;
            lb.ForeColor = Asm.Text;
            lb.BorderStyle = BorderStyle.None;
            lb.Font = Asm.F(10f, false);
            lb.ItemHeight = Asm.S(32);
            lb.IntegralHeight = false;
            lb.DrawMode = DrawMode.OwnerDrawFixed;
            lb.Tag = "nostyle";
            lb.DrawItem += DrawRow;
            lb.MouseDown += delegate(object s, MouseEventArgs e)
            {
                int i = lb.IndexFromPoint(e.Location);
                if (e.Button == MouseButtons.Left && OnExpander(i, e.X)) Toggle(nodes[i].G.Id, i);
            };
            lb.MouseUp += delegate(object s, MouseEventArgs e)
            {
                int i = lb.IndexFromPoint(e.Location);
                if (e.Button != MouseButtons.Left || i < 0 || i >= shown.Count || OnExpander(i, e.X)) return;
                if (!lb.GetItemRectangle(i).Contains(e.Location) || !Openable(i)) return;
                Choose(shown[i]);
            };
            lb.DoubleClick += delegate
            {
                int i = lb.SelectedIndex;
                // folder (tanpa kamera): klik ganda = buka / tutup isinya
                if (i >= 0 && i < shown.Count && !Openable(i) && filter.Length == 0) Toggle(shown[i].Id, i);
            };
            Controls.Add(lb);
            setupBar.Dock = DockStyle.Top;
            setupBar.Height = Asm.S(40);
            setupBar.WrapContents = true;
            setupBar.Tag = "nostyle";
            setupBar.BackColor = Asm.Panel;
            setupBar.Visible = false;
            BtnNewGroup = SetupBtn("New group", "Create a group (folder) for views", CreateGroup);
            BtnNewView = SetupBtn("New view", "Create a view from the current layout and cameras", CreateView);
            BtnRename = SetupBtn("Rename", "Rename the selected view or group", RenameCurrent);
            BtnCopy = SetupBtn("Copy", "Copy the selected view", CopyCurrent);
            BtnDelete = SetupBtn("Delete", "Delete the selected view or group", DeleteCurrent);
            setupBar.Height = Asm.S(66);
            Controls.Add(setupBar);
            lb.SelectedIndexChanged += delegate { UpdateSetupButtons(); };
            UpdateSetupButtons();
            Reload();
        }

        bool Openable(int i) { return !nodes[i].HasChildren || GroupTree.HasSlots(shown[i]); }

        bool OnExpander(int i, int x)
        {
            if (i < 0 || i >= nodes.Count || !nodes[i].HasChildren || filter.Length > 0) return false;
            int ax = nodes[i].Depth * Asm.S(18) + Asm.S(8);
            return x >= ax && x < ax + Asm.S(22);
        }

        /// <summary>Buka view; klik kedua dari klik ganda diabaikan agar stream tidak dimulai dua kali.</summary>
        public void Choose(GroupRec g)
        {
            if (g.Id == lastChosen && (DateTime.UtcNow - lastChosenAt).TotalMilliseconds < SystemInformation.DoubleClickTime + 100) return;
            lastChosen = g.Id;
            lastChosenAt = DateTime.UtcNow;
            if (GroupChosen != null) GroupChosen(g);
        }

        void DrawRow(object s, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= shown.Count) return;
            Graphics g = e.Graphics;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(Asm.Panel)) g.FillRectangle(b, e.Bounds);
            if (sel) using (var b = new SolidBrush(Asm.SelRow)) g.FillRectangle(b, e.Bounds.X + Asm.S(6), e.Bounds.Y + 1, Math.Max(0, e.Bounds.Width - Asm.S(12)), e.Bounds.Height - 2);
            Color col = sel ? Asm.SelText : Asm.Text;
            GroupTree.Node n = nodes[e.Index];
            int indent = n.Depth * Asm.S(18);
            int cy = e.Bounds.Y + e.Bounds.Height / 2;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            if (n.HasChildren)
                DeviceTreePanel.DrawExpander(g, e.Bounds.X + Asm.S(18) + indent, cy, filter.Length > 0 || !collapsed.Contains(n.G.Id), col);
            var ir = new Rectangle(e.Bounds.X + Asm.S(32) + indent, cy - Asm.S(10), Asm.S(22), Asm.S(20));
            if (!Openable(e.Index))
            {
                // folder (hanya berisi view lain)
                using (var fb = new SolidBrush(sel ? Color.FromArgb(80, 96, 108) : Color.FromArgb(150, 165, 176)))
                {
                    g.FillRectangle(fb, ir.X, ir.Y + Asm.S(2), ir.Width * 2 / 5, Asm.S(4));
                    g.FillRectangle(fb, ir.X, ir.Y + Asm.S(5), ir.Width, ir.Height - Asm.S(7));
                }
            }
            else
            {
                // lencana jumlah area gambar view ini
                using (var bb = new SolidBrush(sel ? Color.FromArgb(105, 105, 105) : Color.FromArgb(96, 99, 102))) g.FillRectangle(bb, ir);
                TextRenderer.DrawText(g, AreaCount(shown[e.Index].Layout), Asm.F(8.5f, false), ir, Color.White,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            }
            var tr = new Rectangle(ir.Right + Asm.S(8), e.Bounds.Y, Math.Max(0, e.Bounds.Right - ir.Right - Asm.S(16)), e.Bounds.Height);
            TextRenderer.DrawText(g, Convert.ToString(lb.Items[e.Index]), lb.Font, tr, col,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        static string AreaCount(string layoutId)
        {
            try { return ScreenLayout.ById(layoutId).Count.ToString(); }
            catch { return ""; }
        }

        readonly List<GroupRec> shown = new List<GroupRec>();
        readonly List<GroupTree.Node> nodes = new List<GroupTree.Node>();
        readonly HashSet<long> collapsed = new HashSet<long>();

        void Toggle(long id, int keepIndex)
        {
            if (!collapsed.Remove(id)) collapsed.Add(id);
            Apply();
            if (keepIndex >= 0 && keepIndex < lb.Items.Count) lb.SelectedIndex = keepIndex;
        }

        public void Reload()
        {
            try { groups = AsmDb.ListGroups(); }
            catch { groups = new List<GroupRec>(); }
            Apply();
        }

        void Apply()
        {
            shown.Clear();
            nodes.Clear();
            lb.Items.Clear();
            var vis = new List<GroupRec>();
            foreach (GroupRec g in groups)
                if (g.Owner.Length == 0 || g.Owner == AsmApp.UserKey) vis.Add(g);
            // pohon group (group dalam group); saat mencari, semua dibuka dan yang tampil hanya yang cocok beserta induknya
            List<GroupTree.Node> all = GroupTree.Flatten(vis, filter.Length > 0 ? null : collapsed);
            HashSet<long> keep = null;
            if (filter.Length > 0)
            {
                keep = new HashSet<long>();
                var byId = new Dictionary<long, GroupRec>();
                foreach (GroupRec g in vis) byId[g.Id] = g;
                foreach (GroupRec g in vis)
                {
                    if (g.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    GroupRec c = g; int guard = 0;
                    while (c != null && keep.Add(c.Id) && guard++ < 50) { GroupRec p; c = c.ParentId > 0 && byId.TryGetValue(c.ParentId, out p) ? p : null; }
                }
            }
            foreach (GroupTree.Node n in all)
            {
                if (keep != null && !keep.Contains(n.G.Id)) continue;
                shown.Add(n.G);
                nodes.Add(n);
                lb.Items.Add(n.G.Name);
            }
        }

        public bool Filter(string t)
        {
            filter = t ?? "";
            Apply();
            return shown.Count > 0;
        }

        public GroupRec Current { get { int i = lb.SelectedIndex; return i >= 0 && i < shown.Count ? shown[i] : null; } }
    }

    /// <summary>Daftar sequence dengan tombol Start/Stop.</summary>
    public class SequencePanel : Panel
    {
        readonly ListBox lb = new ListBox();
        List<SeqRec> seqs = new List<SeqRec>();
        readonly List<SeqRec> shown = new List<SeqRec>();
        string filter = "";
        public event Action<SeqRec> StartRequested;
        public event Action StopRequested;

        public SequencePanel()
        {
            Tag = "nostyle";
            BackColor = Asm.Panel;
            lb.Dock = DockStyle.Fill;
            lb.BackColor = Asm.Panel;
            lb.ForeColor = Asm.Text;
            lb.BorderStyle = BorderStyle.None;
            lb.Font = Asm.F(9f, false);
            lb.Tag = "nostyle";
            lb.DoubleClick += delegate { StartCurrent(); };

            var row = new FlowLayoutPanel();
            row.Dock = DockStyle.Bottom;
            row.Height = Asm.S(36);
            row.Padding = new Padding(Asm.S(4));
            row.Tag = "nostyle";
            var b1 = new AsmButton(); b1.Icon = AsmIcon.Play; b1.Label = "Start"; b1.Width = Asm.S(80); b1.Click += delegate { StartCurrent(); };
            var b2 = new AsmButton(); b2.Icon = AsmIcon.Stop; b2.Label = "Stop"; b2.Width = Asm.S(80); b2.Click += delegate { if (StopRequested != null) StopRequested(); };
            row.Controls.Add(b1);
            row.Controls.Add(b2);
            Controls.Add(lb);
            Controls.Add(row);
            Reload();
        }

        void StartCurrent()
        {
            int i = lb.SelectedIndex;
            if (i >= 0 && i < shown.Count && StartRequested != null) StartRequested(shown[i]);
        }

        public void Reload()
        {
            try { seqs = AsmDb.ListSequences(); }
            catch { seqs = new List<SeqRec>(); }
            Apply();
        }

        void Apply()
        {
            shown.Clear();
            lb.Items.Clear();
            foreach (SeqRec s in seqs)
            {
                if (filter.Length > 0 && s.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown.Add(s);
                lb.Items.Add(s.Name + "   (" + s.Steps.Count + " steps)");
            }
        }

        public bool Filter(string t)
        {
            filter = t ?? "";
            Apply();
            return shown.Count > 0;
        }
    }

    /// <summary>Quick playback: pilih tanggal/jam lalu putar kamera terpilih di Operation window.</summary>
    public class QuickPlaybackPanel : Panel
    {
        readonly DarkCalendar cal = new DarkCalendar();
        readonly ComboBox cmbH = new ComboBox();
        readonly ComboBox cmbM = new ComboBox();
        readonly Label lblColon = new Label();
        readonly Label lblCam = new Label();
        readonly CheckBox chkSd = new CheckBox();
        readonly AsmButton btnDate = new AsmButton();
        readonly AsmButton btnLast = new AsmButton();
        public Func<CamRef> CameraSource;
        public event Action<CamRef, DateTime> PlayRequested;

        public QuickPlaybackPanel()
        {
            Tag = "nostyle";
            BackColor = Asm.Panel;
            Padding = new Padding(Asm.S(8));
            bool h24 = AppSettings.Current.Time24h;
            for (int h = 0; h < 24; h++)
                cmbH.Items.Add(h24 ? h.ToString("00") : (h < 12 ? "AM" : "PM") + (h % 12 == 0 ? 12 : h % 12));
            for (int m = 0; m < 60; m++) cmbM.Items.Add(m.ToString("00"));
            foreach (ComboBox c in new[] { cmbH, cmbM })
            {
                c.DropDownStyle = ComboBoxStyle.DropDownList;
                c.FlatStyle = FlatStyle.Flat;
                c.BackColor = Asm.Panel;
                c.ForeColor = Asm.Text;
                c.Font = Asm.F(12f, false);
                c.MaxDropDownItems = 12;
                c.Tag = "nostyle";
            }
            DateTime t = DateTime.Now;
            cal.Value = t.Date;
            cmbH.SelectedIndex = t.Hour;
            cmbM.SelectedIndex = t.Minute;
            lblColon.Text = ":"; lblColon.ForeColor = Asm.Text; lblColon.Font = Asm.F(13f, true);
            lblColon.TextAlign = ContentAlignment.MiddleCenter; lblColon.Tag = "nostyle";
            lblCam.ForeColor = Asm.Muted; lblCam.Tag = "nostyle"; lblCam.TextAlign = ContentAlignment.MiddleCenter;
            lblCam.Text = "Camera: (select an image area)";
            lblCam.AutoEllipsis = true;

            btnDate.Label = "Go to date"; btnLast.Label = "Go to last"; btnDate.Font = Asm.F(12f, false); btnLast.Font = Asm.F(12f, false);
            btnDate.Click += delegate { Go(Selected()); };
            btnLast.Click += delegate { GoLast(); };

            chkSd.Text = "SD memory rec."; chkSd.Enabled = false; chkSd.ForeColor = Asm.Muted; chkSd.Font = Asm.F(12f, false); chkSd.Tag = "nostyle";
            Controls.Add(chkSd);
            Controls.Add(cal); Controls.Add(cmbH); Controls.Add(cmbM); Controls.Add(lblColon);
            Controls.Add(lblCam); Controls.Add(btnDate); Controls.Add(btnLast);
        }

        DateTime Selected()
        {
            return cal.Value.Date.AddHours(Math.Max(0, cmbH.SelectedIndex)).AddMinutes(Math.Max(0, cmbM.SelectedIndex));
        }

        // "Go to last": cari rekaman terakhir kamera ini (i-PRO: daftar rekaman NVR, paling jauh 48 jam ke belakang) dan putar dari
        // 1 menit sebelum akhirnya; bila tidak ada daftar rekaman (merek lain / gagal) pakai 5 menit yang lalu.
        System.Windows.Forms.Timer lastTimer; RecordingTrack lastTrack; DateTime lastStart;
        void GoLast()
        {
            CamRef r = CameraSource == null ? null : CameraSource();
            if (r == null) { MessageBox.Show("Select an image area that contains a camera first.", "Quick playback"); return; }
            StopLast();
            NvrRecord nvr = Dir.Nvr(r.NvrId);
            lastTrack = new RecordingTrack(delegate { });
            if (nvr == null || !lastTrack.SetCameras(new RecCamera(nvr, r.Channel), null) || !lastTrack.HasSelected) { StopLast(); Go(DateTime.Now.AddMinutes(-5)); return; }
            lastStart = DateTime.Now;
            btnLast.Enabled = false;
            lastTimer = new System.Windows.Forms.Timer();
            lastTimer.Interval = 400;
            lastTimer.Tick += delegate { CheckLast(r); };
            lastTimer.Start();
            CheckLast(r);
        }

        void StopLast()
        {
            if (lastTimer != null) { lastTimer.Stop(); lastTimer.Dispose(); lastTimer = null; }
            if (lastTrack != null) { lastTrack.Dispose(); lastTrack = null; }
            btnLast.Enabled = true;
        }

        void CheckLast(CamRef r)
        {
            if (lastTrack == null) return;
            DateTime t;
            SeekState st = lastTrack.FindSequence(DateTime.Now, false, out t);
            if (st == SeekState.Pending && (DateTime.Now - lastStart).TotalSeconds < 30) return;
            DateTime at = DateTime.Now.AddMinutes(-5);
            if (st == SeekState.Found)
            {
                List<RecordingTrack.Span> one, all;
                lastTrack.Query(t.AddMinutes(-1), DateTime.Now, out one, out all);
                if (one.Count > 0)
                {
                    DateTime end = one[one.Count - 1].To;
                    at = end.AddMinutes(-1);
                    if (at < one[one.Count - 1].From) at = one[one.Count - 1].From;
                }
                else at = t;
            }
            StopLast();
            Go(at);
        }

        void Go(DateTime at)
        {
            CamRef r = CameraSource == null ? null : CameraSource();
            if (r == null) { MessageBox.Show("Select an image area that contains a camera first.", "Quick playback"); return; }
            if (PlayRequested != null) PlayRequested(r, at);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int cx = ClientSize.Width / 2;
            // posisi mengikuti ASM300 (sidebar 374 px): kalender 265 px di tengah, jam/menit, SD memory rec., dua tombol
            cal.SetBounds(cx - Asm.S(132), Asm.S(5), Asm.S(265), Asm.S(237));
            int y = Asm.S(254), ch = Asm.S(27);
            cmbH.SetBounds(cx - Asm.S(173), y, Asm.S(158), ch);
            lblColon.SetBounds(cx - Asm.S(15), y, Asm.S(30), ch);
            cmbM.SetBounds(cx + Asm.S(16), y, Asm.S(157), ch);
            chkSd.SetBounds(cx - Asm.S(70), Asm.S(292), Asm.S(150), Asm.S(24));
            int bw = Asm.S(133), bh = Asm.S(37);
            btnDate.SetBounds(cx - Asm.S(160), Asm.S(328), bw, bh);
            btnLast.SetBounds(cx + Asm.S(28), Asm.S(328), bw, bh);
            lblCam.SetBounds(Asm.S(10), Asm.S(378), ClientSize.Width - Asm.S(20), Asm.S(22));
        }

        public void RefreshCamera()
        {
            CamRef r = CameraSource == null ? null : CameraSource();
            lblCam.Text = r == null ? "Camera: (select an image area)" : "Camera: " + Dir.Title(r.NvrId, r.Channel);
        }
    }

    /// <summary>Download rekaman kamera terpilih (httpdl.cgi), termasuk Quick download.</summary>
    /// <summary>Grafik download: grafik kecepatan (MB/s) beberapa menit terakhir + bar aktivitas (jalan) / penuh (selesai).</summary>
    public class DlGraph : Control
    {
        readonly System.Collections.Generic.List<double> hist = new System.Collections.Generic.List<double>();
        bool running, done;
        int phase;
        long lastBytes;
        DateTime lastAt;

        public DlGraph()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top; Height = Asm.S(86); Tag = "nostyle"; BackColor = Asm.Panel;
        }

        public void Begin() { hist.Clear(); running = true; done = false; lastBytes = 0; lastAt = DateTime.Now; Invalidate(); }
        public void End() { running = false; done = true; Invalidate(); }

        public void Sample(long bytes)
        {
            DateTime n = DateTime.Now;
            double dt = Math.Max(0.1, (n - lastAt).TotalSeconds);
            hist.Add(Math.Max(0, (bytes - lastBytes) / 1048576.0 / dt));
            if (hist.Count > 120) hist.RemoveAt(0);
            lastBytes = bytes; lastAt = n; phase = (phase + 18) % 400;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Asm.Panel);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int bh = Asm.S(8);
            var chart = new Rectangle(0, 0, Width - 1, Height - bh - Asm.S(8));
            using (var gp = Asm.RoundRect(chart, Asm.S(6)))
            {
                using (var b = new SolidBrush(Asm.Input)) g.FillPath(b, gp);
                using (var p = new Pen(Asm.Border)) g.DrawPath(p, gp);
            }
            double max = 0.5;
            foreach (double v in hist) if (v > max) max = v;
            if (hist.Count > 1 && chart.Width > 4 && chart.Height > 4)
            {
                var pts = new System.Collections.Generic.List<PointF>();
                float stepX = (float)(chart.Width - 8) / 119f;
                float x0 = chart.Right - 4 - stepX * (hist.Count - 1);
                for (int i = 0; i < hist.Count; i++)
                    pts.Add(new PointF(x0 + stepX * i, (float)(chart.Bottom - 4 - (hist[i] / max) * (chart.Height - 8))));
                var area = new System.Collections.Generic.List<PointF>(pts);
                area.Add(new PointF(pts[pts.Count - 1].X, chart.Bottom - 4)); area.Add(new PointF(pts[0].X, chart.Bottom - 4));
                using (var lb = new System.Drawing.Drawing2D.LinearGradientBrush(chart, Color.FromArgb(120, Asm.Accent), Color.FromArgb(10, Asm.Accent), 90f))
                    g.FillPolygon(lb, area.ToArray());
                using (var p = new Pen(Asm.TabLine, 2f)) g.DrawLines(p, pts.ToArray());
            }
            Font f = Asm.F(8f, false);
            double cur = hist.Count > 0 ? hist[hist.Count - 1] : 0;
            using (var tb = new SolidBrush(Asm.Muted))
            {
                g.DrawString("speed (MB/s)", f, tb, 6, 3);
                string s = "now " + cur.ToString("0.0") + "   max " + max.ToString("0.0");
                SizeF sz = g.MeasureString(s, f);
                g.DrawString(s, f, tb, chart.Right - sz.Width - 6, 3);
            }
            var bar = new Rectangle(0, Height - bh - 1, Width - 1, bh);
            using (var gp = Asm.RoundRect(bar, bh / 2))
            {
                using (var b = new SolidBrush(Asm.Bar)) g.FillPath(b, gp);
                if (done || running)
                {
                    g.SetClip(gp);
                    if (done)
                        using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(bar, Asm.TabBg, Asm.TabLine, 0f)) g.FillRectangle(b, bar);
                    else
                    {
                        int w = Math.Max(Asm.S(40), bar.Width / 4);
                        int x = bar.Left - w + (int)((bar.Width + w) * (phase / 400.0));
                        using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(x, bar.Top, w, bar.Height), Asm.TabBg, Asm.TabLine, 0f)) g.FillRectangle(b, x, bar.Top, w, bar.Height);
                    }
                    g.ResetClip();
                }
            }
        }
    }

    public class DownloadPanel : Panel
    {
        readonly DateTimePicker dtS = new DateTimePicker();
        readonly DateTimePicker dtE = new DateTimePicker();
        readonly ComboBox cmbKind = new ComboBox();
        readonly Label lblCam = new Label();
        readonly Label lblStatus = new Label();
        readonly AsmButton btnGo = new AsmButton();
        readonly AsmButton btnCancel = new AsmButton();
        DownloadJob job;
        /// <summary>Sedang mengekspor (panel Export dibiarkan tampil walau pindah ke tab Live).</summary>
        public bool Busy { get { return job != null && !btnGo.Enabled; } }
        public Func<CamRef> CameraSource;
        /// <summary>Semua kamera di view (untuk Export beberapa kamera sekaligus).</summary>
        public Func<List<CamRef>> AllSource;
        readonly CheckBox chkAll = new CheckBox();
        volatile bool cancelAll;
        long doneBytes; int doneFiles;
        readonly Label lblTime = new Label();
        readonly DlGraph graph = new DlGraph();
        readonly System.Windows.Forms.Timer tmrTime = new System.Windows.Forms.Timer();
        DateTime dlStart;

        static string Dur(TimeSpan s) { return ((int)s.TotalMinutes).ToString("00") + ":" + s.Seconds.ToString("00"); }
        static string Size(long b) { return b >= 1048576 ? (b / 1048576.0).ToString("0.0") + " MB" : (b / 1024.0).ToString("0") + " KB"; }

        /// <summary>Informasi waktu download: lama berjalan, ukuran, kecepatan rata-rata; saat selesai menjadi ringkasan akhir.</summary>
        void ShowTime(bool done)
        {
            DownloadJob j = job;
            long bytes = doneBytes + (j != null ? j.Bytes : 0);
            int files = doneFiles + (j != null ? j.Files : 0);
            if (!done) graph.Sample(bytes); else graph.End();
            TimeSpan el = DateTime.Now - dlStart;
            double sec = Math.Max(0.5, el.TotalSeconds);
            string sp = bytes > 0 ? "  |  " + (bytes / 1048576.0 / sec).ToString("0.0") + " MB/s" : "";
            lblTime.Text = (done ? "Export time: " : "Elapsed: ") + Dur(el) + "  |  " + Size(bytes) + sp
                + (files > 0 ? "  |  " + files + " file(s)" : "")
                + (done ? "" : "\nStarted " + dlStart.ToString("HH:mm:ss"));
        }

        public DownloadPanel()
        {
            Tag = "nostyle";
            BackColor = Asm.Panel;
            Padding = new Padding(Asm.S(8));
            lblCam.Dock = DockStyle.Top; lblCam.Height = Asm.S(36); lblCam.ForeColor = Asm.Text; lblCam.Tag = "nostyle";
            lblCam.Text = "Camera: (select an image area)";
            dtS.Dock = DockStyle.Top; dtS.Format = DateTimePickerFormat.Custom; dtS.CustomFormat = "yyyy/MM/dd  HH:mm:ss";
            dtE.Dock = DockStyle.Top; dtE.Format = DateTimePickerFormat.Custom; dtE.CustomFormat = "yyyy/MM/dd  HH:mm:ss";
            dtS.Value = DateTime.Now.AddMinutes(-10);
            dtE.Value = DateTime.Now;
            cmbKind.Dock = DockStyle.Top;
            cmbKind.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbKind.Items.AddRange(new object[] { "N3R (original data)", "MP4", "N3R without audio", "MP4 without audio" });
            cmbKind.SelectedIndex = 0;
            var ls = Lab("Start:"); var le = Lab("End:"); var lk = Lab("Format:");
            lblStatus.Dock = DockStyle.Fill; lblStatus.ForeColor = Asm.Muted; lblStatus.Tag = "nostyle";
            var row = new FlowLayoutPanel();
            row.Dock = DockStyle.Top; row.Height = Asm.S(42); row.Tag = "nostyle"; row.Padding = new Padding(0, Asm.S(6), 0, 0);
            btnGo.Icon = AsmIcon.Download; btnGo.Label = "Export"; btnGo.Width = Asm.S(110);
            btnGo.Click += delegate { StartFromUi(); };
            btnCancel.Icon = AsmIcon.Close; btnCancel.Label = "Cancel"; btnCancel.Width = Asm.S(104); btnCancel.Enabled = false;
            btnCancel.Click += delegate { cancelAll = true; if (job != null) job.Abort(); };
            chkAll.Text = "All cameras in view"; chkAll.Dock = DockStyle.Top; chkAll.Height = Asm.S(26);
            chkAll.ForeColor = Asm.Text; chkAll.Tag = "nostyle"; chkAll.Enabled = false;
            chkAll.CheckedChanged += delegate { RefreshCamera(); };
            row.Controls.Add(btnGo);
            row.Controls.Add(btnCancel);
            // lokasi simpan
            var fp = new Panel(); fp.Dock = DockStyle.Top; fp.Height = Asm.S(28); fp.Tag = "nostyle";
            var bb = new Button(); bb.Text = "..."; bb.Dock = DockStyle.Right; bb.Width = Asm.S(34); bb.Tag = "nostyle";
            bb.FlatStyle = FlatStyle.Flat; bb.UseVisualStyleBackColor = false; bb.BackColor = Asm.Panel2; bb.ForeColor = Asm.Text; bb.FlatAppearance.BorderColor = Asm.BtnBorder;
            bb.Click += delegate
            {
                using (var d = new FolderBrowserDialog())
                {
                    d.Description = "Select folder to save downloads";
                    d.SelectedPath = txtFolder.Text;
                    if (d.ShowDialog(FindForm()) == DialogResult.OK) { txtFolder.Text = d.SelectedPath; SaveFolder(); }
                }
            };
            txtFolder.Dock = DockStyle.Fill;
            txtFolder.Text = AppSettings.Current.ResolveDownloadFolder().Length > 0 && string.IsNullOrWhiteSpace(AppSettings.Current.QdFolder)
                ? AppSettings.Current.ResolveDownloadFolder() : AppSettings.Current.QdFolder;
            txtFolder.Leave += delegate { SaveFolder(); };
            fp.Controls.Add(txtFolder); fp.Controls.Add(bb);
            var lf = Lab("Save to:");
            lblTime.Dock = DockStyle.Top; lblTime.Height = Asm.S(40); lblTime.ForeColor = Asm.Accent; lblTime.Tag = "nostyle"; lblTime.Font = Asm.F(8.5f, true);
            tmrTime.Interval = 500;
            tmrTime.Tick += delegate { ShowTime(false); };
            Controls.Add(lblStatus);
            Controls.Add(lblTime);
            Controls.Add(graph);
            Controls.Add(row);
            Controls.Add(fp); Controls.Add(lf);
            Controls.Add(cmbKind); Controls.Add(lk);
            Controls.Add(dtE); Controls.Add(le);
            Controls.Add(dtS); Controls.Add(ls);
            Controls.Add(chkAll);
            Controls.Add(lblCam);
        }

        /// <summary>Kamera yang akan diekspor: semua kamera di view (bila dicentang) atau kamera terpilih.</summary>
        public List<CamRef> Targets()
        {
            var list = new List<CamRef>();
            if (chkAll.Checked && AllSource != null) return AllSource();
            CamRef r = CameraSource == null ? null : CameraSource();
            if (r != null) list.Add(r);
            return list;
        }

        public bool AllChecked { get { return chkAll.Checked; } set { if (chkAll.Enabled || !value) chkAll.Checked = value; } }
        public bool AllEnabled { get { return chkAll.Enabled; } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { tmrTime.Stop(); tmrTime.Dispose(); }
            if (disposing && job != null) job.Abort();
            base.Dispose(disposing);
        }

        static Label Lab(string t)
        {
            var l = new Label();
            l.Text = t; l.ForeColor = Asm.Muted; l.Dock = DockStyle.Top; l.Height = Asm.S(20); l.Tag = "nostyle";
            return l;
        }

        public void RefreshCamera()
        {
            CamRef r = CameraSource == null ? null : CameraSource();
            int n = AllSource == null ? 0 : AllSource().Count;
            if (!Busy) chkAll.Enabled = n > 1;
            if (n <= 1 && chkAll.Checked && !Busy) chkAll.Checked = false;
            if (chkAll.Checked) lblCam.Text = "Cameras: all " + n + " in view";
            else lblCam.Text = r == null ? "Camera: (select an image area)" : "Camera: " + Dir.Title(r.NvrId, r.Channel);
        }

        readonly TextBox txtFolder = new TextBox();

        void SaveFolder()
        {
            AppSettings.Current.QdFolder = txtFolder.Text.Trim();
            try { AppSettings.Current.Save(); } catch { }
        }

        string KindCode(int i)
        {
            switch (i) { case 1: return "MP4"; case 2: return "N3VO"; case 3: return "MP4VO"; default: return "N3"; }
        }

        void StartFromUi()
        {
            if (!AsmApp.Can(Perm.Download)) { MessageBox.Show("You do not have permission to export."); return; }
            List<CamRef> list = Targets();
            if (list.Count == 0) { MessageBox.Show("Select an image area that contains a camera first.", "Export"); return; }
            if (dtE.Value <= dtS.Value) { MessageBox.Show("The end time must be after the start time."); return; }
            Start(list, dtS.Value, dtE.Value, KindCode(cmbKind.SelectedIndex));
        }

        /// <summary>Isi waktu awal dan akhir dari rentang yang dipilih di garis waktu; ekspor dimulai dengan tombol Export.</summary>
        public bool SetRange(DateTime a, DateTime b)
        {
            if (Busy) return false;
            DateTime last = DateTime.Now.AddSeconds(-5);
            if (b > last) b = last;
            if (b <= a) return false;
            dtS.Value = a;
            dtE.Value = b;
            RefreshCamera();
            return true;
        }

        /// <summary>Quick download: mulai (waktu playback - QdPreSec) selama QdMinutes menit dengan format di Setup.</summary>
        public void Quick(CamRef r, DateTime atLocal, bool live)
        {
            if (!AsmApp.Can(Perm.Download)) { MessageBox.Show("You do not have permission to export."); return; }
            AppSettings s = AppSettings.Current;
            DateTime a, b;
            if (live)
            {
                // dari tampilan live: ambil rekaman beberapa menit TERAKHIR (rentang tidak boleh melewati sekarang)
                b = DateTime.Now.AddSeconds(-5);
                a = b.AddMinutes(-Math.Max(1, s.QdMinutes));
            }
            else
            {
                a = atLocal.AddSeconds(-Math.Max(0, s.QdPreSec));
                b = a.AddMinutes(Math.Max(1, s.QdMinutes));
                if (b > DateTime.Now) b = DateTime.Now.AddSeconds(-5);
            }
            dtS.Value = a;
            dtE.Value = b;
            Start(new List<CamRef> { r }, a, b, s.QdMp4 ? "MP4" : "N3");
        }

        void Start(List<CamRef> cams, DateTime a, DateTime b, string kind)
        {
            if (job != null && !btnGo.Enabled) return;
            SaveFolder();
            string folder = AppSettings.Current.QdFolder;
            if (string.IsNullOrWhiteSpace(folder)) folder = AppSettings.Current.ResolveDownloadFolder();
            var list = new List<CamRef>(cams);
            cancelAll = false; doneBytes = 0; doneFiles = 0;
            job = new DownloadJob();
            btnGo.Enabled = false;
            btnCancel.Enabled = true;
            chkAll.Enabled = false;
            dlStart = DateTime.Now;
            graph.Begin();
            ShowTime(false);
            tmrTime.Start();
            Task.Run(delegate
            {
                // kamera diekspor satu per satu (rentang waktu sama); satu kamera gagal tidak menghentikan yang lain
                for (int i = 0; i < list.Count && !cancelAll; i++)
                {
                    CamRef r = list[i];
                    NvrRecord nvr = Dir.Nvr(r.NvrId);
                    if (nvr == null) continue;
                    string prefix = list.Count > 1 ? "[" + (i + 1) + "/" + list.Count + "] " + Dir.Title(r.NvrId, r.Channel) + ": " : "";
                    var j = new DownloadJob();
                    Ui.Post(this, delegate { job = j; });
                    try
                    {
                        NvrDrivers.For(nvr).Download(nvr, r.Channel, a, b, kind, folder, j, delegate(string t) { Ui.Post(this, delegate { lblStatus.Text = prefix + t; }); });
                    }
                    catch (Exception ex)
                    {
                        Ui.Post(this, delegate { lblStatus.Text = prefix + "Error: " + ex.Message; });
                    }
                    Ui.Post(this, delegate { doneBytes += j.Bytes; doneFiles += j.Files; });
                }
                Ui.Post(this, delegate { job = null; tmrTime.Stop(); ShowTime(true); btnGo.Enabled = true; btnCancel.Enabled = false; RefreshCamera(); });
            });
        }
    }

    /// <summary>Log alarm / device error / network error (Events).</summary>
    public class LogPanel : Panel
    {
        readonly ListView lv = new ListView();
        readonly string kind;
        public event Action<LogEntry> EntryActivated;

        public LogPanel(string kind)
        {
            this.kind = kind;
            Tag = "nostyle";
            BackColor = Asm.Panel;
            lv.Dock = DockStyle.Fill;
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            lv.BackColor = Asm.Panel;
            lv.ForeColor = Asm.Text;
            lv.BorderStyle = BorderStyle.None;
            lv.Font = Asm.F(8.5f, false);
            lv.Tag = "nostyle";
            lv.Columns.Add("Time", Asm.S(110));
            lv.Columns.Add("Source", Asm.S(70));
            lv.Columns.Add("Description", Asm.S(200));
            lv.DoubleClick += delegate
            {
                if (lv.SelectedItems.Count == 0) return;
                LogEntry e = lv.SelectedItems[0].Tag as LogEntry;
                if (e != null && EntryActivated != null) EntryActivated(e);
            };
            var row = new FlowLayoutPanel();
            row.Dock = DockStyle.Bottom; row.Height = Asm.S(34); row.Tag = "nostyle"; row.Padding = new Padding(Asm.S(4));
            var clr = new AsmButton(); clr.Label = "Clear log"; clr.Width = Asm.S(100);
            clr.Click += delegate { IproNvrTool.Events.Clear(kind); Reload(); };
            row.Controls.Add(clr);
            Controls.Add(lv);
            Controls.Add(row);
            Reload();
            IproNvrTool.Events.Added += OnAdded;
        }

        void OnAdded(string k, LogEntry e)
        {
            if (k != kind) return;
            if (System.Threading.Interlocked.Exchange(ref _reloadPending, 1) != 0) return;
            try
            {
                if (!IsHandleCreated || IsDisposed) { _reloadPending = 0; return; }
                BeginInvoke((Action)delegate { _reloadPending = 0; if (!IsDisposed) Reload(); });
            }
            catch { _reloadPending = 0; }
        }
        int _reloadPending;

        protected override void Dispose(bool disposing)
        {
            if (disposing) IproNvrTool.Events.Added -= OnAdded;
            base.Dispose(disposing);
        }

        public void Reload()
        {
            lv.BeginUpdate();
            lv.Items.Clear();
            List<LogEntry> l = IproNvrTool.Events.Get(kind);
            for (int i = l.Count - 1; i >= 0; i--)
            {
                LogEntry e = l[i];
                var it = new ListViewItem(Asm.FormatTime(e.Time));
                it.SubItems.Add(e.Source);
                it.SubItems.Add(e.Text);
                it.Tag = e;
                lv.Items.Add(it);
            }
            lv.EndUpdate();
        }
    }
}
