using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Search window: Thumbnail search (gambar diam tiap interval waktu) dan Recording info (status HDD recorder).
    /// Pencarian berdasarkan event REC/VMD/wajah/heat map tidak tersedia karena CGI NVR tidak menyediakannya.</summary>
    public class SearchView : UserControl
    {
        readonly AsmTabControl tabs = new AsmTabControl();
        // thumbnail
        ComboBox cmbCam, cmbInterval, cmbCount;
        DateTimePicker dtp;
        FlowLayoutPanel thumbs;
        Label lblStatus;
        AsmButton btnGo, btnCancel;
        volatile bool cancel;
        readonly List<CamRef> camList = new List<CamRef>();
        // recording info
        ComboBox cmbNvr;
        ListView lvRec;
        Label lblRec;

        public SearchView()
        {
            Dock = DockStyle.Fill;
            BackColor = Asm.Panel;
            Tag = "nostyle";
            tabs.Dock = DockStyle.Fill;
            var t0 = new TabPage("Sequences");
            var t1 = new TabPage("Thumbnail search");
            var t2 = new TabPage("Recording info");
            t0.BackColor = Asm.Panel2;
            t1.BackColor = Asm.Panel2;
            t2.BackColor = Asm.Panel2;
            tabs.TabPages.Add(t0);
            tabs.TabPages.Add(t1);
            tabs.TabPages.Add(t2);
            Controls.Add(tabs);
            BuildSeq(t0);
            BuildThumb(t1);
            BuildRec(t2);
            Dir.Changed += OnDir;
            FillCameras();
            FillSeqCameras();
        }

        void OnDir()
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)delegate { if (!IsDisposed) { FillCameras(); FillSeqCameras(); FillNvrs(); } });
            }
            catch (InvalidOperationException) { }
        }

        /// <summary>Buang semua thumbnail beserta bitmap-nya (Controls.Clear saja tidak membebaskan gambar).</summary>
        void ClearThumbs()
        {
            if (thumbs == null) return;
            var old = new List<Control>();
            foreach (Control c in thumbs.Controls) old.Add(c);
            thumbs.Controls.Clear();
            foreach (Control c in old)
            {
                foreach (Control ch in c.Controls)
                {
                    PictureBox pb = ch as PictureBox;
                    if (pb != null && pb.Image != null) { Image im = pb.Image; pb.Image = null; im.Dispose(); }
                }
                c.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Dir.Changed -= OnDir; cancel = true; SeqShutdown(); ClearThumbs(); }
            base.Dispose(disposing);
        }

        static Label L(string t)
        {
            var l = new Label();
            l.Text = t;
            l.AutoSize = true;
            l.ForeColor = Asm.Muted;
            l.Margin = new Padding(8, 9, 2, 0);
            l.Tag = "nostyle";
            return l;
        }

        void BuildThumb(TabPage p)
        {
            var bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top;
            bar.Height = Asm.S(80);
            bar.Padding = new Padding(Asm.S(6));
            bar.BackColor = Asm.Panel2;
            bar.Tag = "nostyle";

            bar.Controls.Add(L("Camera"));
            cmbCam = new ComboBox();
            cmbCam.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbCam.Width = Asm.S(260);
            cmbCam.Margin = new Padding(2, 6, 2, 0);
            bar.Controls.Add(cmbCam);
            bar.Controls.Add(L("Start"));
            dtp = new DateTimePicker();
            dtp.Format = DateTimePickerFormat.Custom;
            dtp.CustomFormat = "yyyy/MM/dd  HH:mm:ss";
            dtp.Width = Asm.S(170);
            dtp.Margin = new Padding(2, 6, 2, 0);
            dtp.Value = DateTime.Now.AddHours(-1);
            bar.Controls.Add(dtp);
            bar.Controls.Add(L("Interval"));
            cmbInterval = new ComboBox();
            cmbInterval.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbInterval.Items.AddRange(new object[] { "10 seconds", "30 seconds", "1 minute", "5 minutes", "10 minutes", "30 minutes", "1 hour" });
            cmbInterval.SelectedIndex = 3;
            cmbInterval.Width = Asm.S(90);
            cmbInterval.Margin = new Padding(2, 6, 2, 0);
            bar.Controls.Add(cmbInterval);
            bar.Controls.Add(L("Count"));
            cmbCount = new ComboBox();
            cmbCount.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbCount.Items.AddRange(new object[] { "6", "8", "12", "16", "20" });
            cmbCount.SelectedIndex = 2;
            cmbCount.Width = Asm.S(60);
            cmbCount.Margin = new Padding(2, 6, 2, 0);
            bar.Controls.Add(cmbCount);
            btnGo = new AsmButton(); btnGo.Icon = AsmIcon.Search; btnGo.Label = "Search"; btnGo.Width = Asm.S(80); btnGo.Margin = new Padding(10, 3, 2, 0);
            btnGo.Click += delegate { StartSearch(); };
            btnCancel = new AsmButton(); btnCancel.Icon = AsmIcon.Close; btnCancel.Label = "Cancel"; btnCancel.Width = Asm.S(80); btnCancel.Margin = new Padding(2, 3, 2, 0); btnCancel.Enabled = false;
            btnCancel.Click += delegate { cancel = true; };
            bar.Controls.Add(btnGo);
            bar.Controls.Add(btnCancel);
            lblStatus = new Label();
            lblStatus.AutoSize = true;
            lblStatus.ForeColor = Asm.Muted;
            lblStatus.Margin = new Padding(8, 9, 2, 0);
            lblStatus.Tag = "nostyle";
            lblStatus.Text = "Double-click a picture = play the recording from that time.";
            bar.Controls.Add(lblStatus);

            thumbs = new FlowLayoutPanel();
            thumbs.Dock = DockStyle.Fill;
            thumbs.AutoScroll = true;
            thumbs.BackColor = Asm.Bg;
            thumbs.Tag = "nostyle";
            p.Controls.Add(thumbs);
            p.Controls.Add(bar);
        }

        void FillCameras()
        {
            if (cmbCam == null) return;
            CamRef keep = cmbCam.SelectedIndex >= 0 && cmbCam.SelectedIndex < camList.Count ? camList[cmbCam.SelectedIndex] : null;
            camList.Clear();
            cmbCam.Items.Clear();
            foreach (NvrRecord n in Dir.Nvrs)
                foreach (CameraRecord c in Dir.Registered(n.Id))
                {
                    camList.Add(new CamRef(n.Id, c.Channel));
                    cmbCam.Items.Add(Dir.Title(n.Id, c.Channel));
                }
            int sel = 0;
            for (int i = 0; i < camList.Count; i++) if (keep != null && camList[i].Key == keep.Key) sel = i;
            if (cmbCam.Items.Count > 0) cmbCam.SelectedIndex = sel;
        }

        void StartSearch()
        {
            if (!AsmApp.Can(Perm.Playback)) { MessageBox.Show("You do not have playback permission."); return; }
            if (cmbCam.SelectedIndex < 0 || cmbCam.SelectedIndex >= camList.Count) { MessageBox.Show("Select a camera."); return; }
            CamRef r = camList[cmbCam.SelectedIndex];
            NvrRecord nvr = Dir.Nvr(r.NvrId);
            if (nvr == null) return;
            int[] secs = { 10, 30, 60, 300, 600, 1800, 3600 };
            int step = secs[cmbInterval.SelectedIndex];
            int count = int.Parse((string)cmbCount.SelectedItem);
            DateTime start = dtp.Value;
            ClearThumbs();
            cancel = false;
            btnGo.Enabled = false;
            btnCancel.Enabled = true;
            lblStatus.Text = "Searching...";
            Task.Run(delegate
            {
                try
                {
                    for (int i = 0; i < count && !cancel; i++)
                    {
                        DateTime t = start.AddSeconds((double)step * i);
                        byte[] jpg = null;
                        try { jpg = NvrDrivers.For(nvr).Snapshot(nvr, r.Channel, t.ToUniversalTime(), 480); }
                        catch (Exception ex) { Log.Write("Thumbnail: " + ex.Message); }
                        int idx = i;
                        Ui.Post(this, delegate { AddThumb(r, nvr, t, jpg); lblStatus.Text = "Done " + (idx + 1) + " / " + count; });
                        for (int w = 0; w < 10 && !cancel; w++) Thread.Sleep(AppSettings.Current.PlaybackIntervalMs > 3000 ? 300 : 100);
                    }
                }
                finally
                {
                Ui.Post(this, delegate
                {
                    btnGo.Enabled = true;
                    btnCancel.Enabled = false;
                    lblStatus.Text = cancel ? "Cancelled." : "Done. Double-click a picture = play.";
                });
                }
            });
        }

        void AddThumb(CamRef r, NvrRecord nvr, DateTime t, byte[] jpg)
        {
            var host = new Panel();
            host.Width = Asm.S(240);
            host.Height = Asm.S(170);
            host.Margin = new Padding(6);
            host.BackColor = Asm.Panel;
            host.Tag = "nostyle";
            var pic = new PictureBox();
            pic.Dock = DockStyle.Fill;
            pic.SizeMode = PictureBoxSizeMode.Zoom;
            pic.BackColor = Color.Black;
            if (jpg != null)
            {
                try { pic.Image = Ui.DecodeImage(jpg); } catch { }
            }
            var lbl = new Label();
            lbl.Dock = DockStyle.Bottom;
            lbl.Height = Asm.S(20);
            lbl.ForeColor = jpg != null ? Asm.Text : Asm.Danger;
            lbl.Text = Asm.FormatTime(t) + (jpg == null ? "  (no recording)" : "");
            lbl.TextAlign = ContentAlignment.MiddleCenter;
            lbl.Tag = "nostyle";
            host.Controls.Add(pic);
            host.Controls.Add(lbl);
            pic.DoubleClick += delegate
            {
                CameraRecord cam = Dir.Cam(r.NvrId, r.Channel);
                if (cam == null) { cam = new CameraRecord(); cam.NvrId = nvr.Id; cam.Channel = r.Channel; }
                if (AsmApp.PlayCameraAt != null) AsmApp.PlayCameraAt(nvr, cam, t.ToUniversalTime());
            };
            thumbs.Controls.Add(host);
        }

        // ---------- recording info ----------

        void BuildRec(TabPage p)
        {
            var bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top;
            bar.Height = Asm.S(46);
            bar.Padding = new Padding(Asm.S(6));
            bar.BackColor = Asm.Panel2;
            bar.Tag = "nostyle";
            bar.Controls.Add(L("NVR"));
            cmbNvr = new ComboBox();
            cmbNvr.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbNvr.Width = Asm.S(260);
            cmbNvr.Margin = new Padding(2, 6, 2, 0);
            bar.Controls.Add(cmbNvr);
            var go = new AsmButton(); go.Icon = AsmIcon.Search; go.Label = "Get info"; go.Width = Asm.S(110); go.Margin = new Padding(10, 3, 2, 0);
            go.Click += delegate { LoadRec(); };
            bar.Controls.Add(go);
            lblRec = new Label();
            lblRec.AutoSize = true; lblRec.ForeColor = Asm.Muted; lblRec.Margin = new Padding(8, 9, 2, 0); lblRec.Tag = "nostyle";
            bar.Controls.Add(lblRec);

            lvRec = new ListView();
            lvRec.Dock = DockStyle.Fill;
            lvRec.View = View.Details;
            lvRec.FullRowSelect = true;
            lvRec.BackColor = Asm.Panel;
            lvRec.ForeColor = Asm.Text;
            lvRec.BorderStyle = BorderStyle.None;
            lvRec.Tag = "nostyle";
            lvRec.Columns.Add("Disk", Asm.S(80));
            lvRec.Columns.Add("Status", Asm.S(90));
            lvRec.Columns.Add("Capacity (GB)", Asm.S(110));
            lvRec.Columns.Add("Free (GB)", Asm.S(90));
            lvRec.Columns.Add("Oldest recording", Asm.S(180));
            lvRec.Columns.Add("Newest recording", Asm.S(180));
            p.Controls.Add(lvRec);
            p.Controls.Add(bar);
            FillNvrs();
        }

        void FillNvrs()
        {
            if (cmbNvr == null) return;
            long keep = 0;
            int i0 = cmbNvr.SelectedIndex;
            List<NvrRecord> l = Dir.Nvrs;
            if (i0 >= 0 && i0 < l.Count) keep = l[i0].Id;
            cmbNvr.Items.Clear();
            int sel = 0;
            for (int i = 0; i < l.Count; i++) { cmbNvr.Items.Add(l[i].Name + "  (" + l[i].Host + ")"); if (l[i].Id == keep) sel = i; }
            if (l.Count > 0) cmbNvr.SelectedIndex = sel;
        }

        void LoadRec()
        {
            List<NvrRecord> l = Dir.Nvrs;
            int i = cmbNvr.SelectedIndex;
            if (i < 0 || i >= l.Count) return;
            NvrRecord nvr = l[i];
            lblRec.Text = "Fetching...";
            lvRec.Items.Clear();
            Task.Run(delegate
            {
                try
                {
                    NvrEndpoint ep = nvr.ToEndpoint();
                    string text;
                    try { text = NvrSession.DownloadText(ep, "/cgi-bin/recordedtime.cgi", 15000); }
                    catch (Exception) { text = NvrSession.DownloadText(ep, "/cgi-bin//cgi-bin/recordedtime.cgi", 15000); }
                    List<DiskRecord> disks = HddParser.Parse(text);
                    Ui.Post(this, delegate
                    {
                        foreach (DiskRecord d in disks)
                        {
                            var it = new ListViewItem(d.Disk);
                            it.SubItems.Add(d.Recording ? "Recording (R)" : "Standby");
                            it.SubItems.Add(d.CapacityGb.HasValue ? d.CapacityGb.Value.ToString() : "");
                            it.SubItems.Add(d.RemainGb.HasValue ? d.RemainGb.Value.ToString() : "");
                            it.SubItems.Add(d.Oldest ?? "");
                            it.SubItems.Add(d.Newest ?? "");
                            lvRec.Items.Add(it);
                        }
                        lblRec.Text = disks.Count == 0 ? "No HDD could be read." : disks.Count + " HDD.";
                    });
                }
                catch (Exception ex)
                {
                    Ui.Post(this, delegate { lblRec.Text = "Failed: " + ex.Message; });
                }
            });
        }
    
        // ---------- Sequence explorer: urutan rekaman kontinu dengan thumbnail, klik ganda = putar ----------

        class SeqCard
        {
            public RecordingTrack.Span Span;
            public Panel Host;
            public PictureBox Pic;
            public Label Lbl;
            public bool HasThumb, Queued;
        }

        ComboBox seqCam, seqSpan;
        DateTimePicker seqTo;
        FlowLayoutPanel seqCards;
        Label seqStatus;
        AsmButton seqGo;
        RecordingTrack seqTrack;
        System.Windows.Forms.Timer seqTimer;
        readonly List<CamRef> seqCamList = new List<CamRef>();
        readonly Dictionary<long, SeqCard> seqMap = new Dictionary<long, SeqCard>();
        readonly Queue<SeqCard> seqQueue = new Queue<SeqCard>();
        CamRef seqRef;
        DateTime seqFrom, seqUntil, seqLastChange;
        string seqSig = "";
        int seqGen;
        bool seqWorker;
        SeqCard seqSelected;
        static readonly int[] SeqHours = { 1, 3, 6, 12, 24 };

        void BuildSeq(TabPage p)
        {
            var bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top;
            bar.Height = Asm.S(80);
            bar.Padding = new Padding(Asm.S(6));
            bar.BackColor = Asm.Panel2;
            bar.Tag = "nostyle";
            bar.Controls.Add(L("Camera"));
            seqCam = new ComboBox();
            seqCam.DropDownStyle = ComboBoxStyle.DropDownList;
            seqCam.Width = Asm.S(260);
            seqCam.Margin = new Padding(2, 6, 2, 0);
            bar.Controls.Add(seqCam);
            bar.Controls.Add(L("Until"));
            seqTo = new DateTimePicker();
            seqTo.Format = DateTimePickerFormat.Custom;
            seqTo.CustomFormat = "yyyy/MM/dd  HH:mm:ss";
            seqTo.Width = Asm.S(170);
            seqTo.Margin = new Padding(2, 6, 2, 0);
            seqTo.Value = DateTime.Now;
            bar.Controls.Add(seqTo);
            bar.Controls.Add(L("Span"));
            seqSpan = new ComboBox();
            seqSpan.DropDownStyle = ComboBoxStyle.DropDownList;
            seqSpan.Items.AddRange(new object[] { "1 hour", "3 hours", "6 hours", "12 hours", "24 hours" });
            seqSpan.SelectedIndex = 1;
            seqSpan.Width = Asm.S(90);
            seqSpan.Margin = new Padding(2, 6, 2, 0);
            bar.Controls.Add(seqSpan);
            seqGo = new AsmButton(); seqGo.Icon = AsmIcon.Search; seqGo.Label = "Load"; seqGo.Width = Asm.S(80); seqGo.Margin = new Padding(10, 3, 2, 0);
            seqGo.Click += delegate { StartSeq(); };
            bar.Controls.Add(seqGo);
            seqStatus = new Label();
            seqStatus.AutoSize = true;
            seqStatus.ForeColor = Asm.Muted;
            seqStatus.Margin = new Padding(8, 9, 2, 0);
            seqStatus.Tag = "nostyle";
            seqStatus.Text = "Each picture is one continuous recording. Double-click = play from its start.";
            bar.Controls.Add(seqStatus);

            seqCards = new FlowLayoutPanel();
            seqCards.Dock = DockStyle.Fill;
            seqCards.AutoScroll = true;
            seqCards.BackColor = Asm.Bg;
            seqCards.Tag = "nostyle";
            p.Controls.Add(seqCards);
            p.Controls.Add(bar);

            seqTimer = new System.Windows.Forms.Timer();
            seqTimer.Interval = 700;
            seqTimer.Tick += delegate { SeqTick(); };
        }

        void FillSeqCameras()
        {
            if (seqCam == null) return;
            CamRef keep = seqCam.SelectedIndex >= 0 && seqCam.SelectedIndex < seqCamList.Count ? seqCamList[seqCam.SelectedIndex] : null;
            seqCamList.Clear();
            seqCam.Items.Clear();
            foreach (NvrRecord n in Dir.Nvrs)
            {
                if (NvrDrivers.For(n).BrandId != "ipro") continue;      // daftar rekaman hanya tersedia untuk i-PRO
                foreach (CameraRecord c in Dir.Registered(n.Id))
                {
                    seqCamList.Add(new CamRef(n.Id, c.Channel));
                    seqCam.Items.Add(Dir.Title(n.Id, c.Channel));
                }
            }
            int sel = 0;
            for (int i = 0; i < seqCamList.Count; i++) if (keep != null && seqCamList[i].Key == keep.Key) sel = i;
            if (seqCam.Items.Count > 0) seqCam.SelectedIndex = sel;
        }

        void SeqShutdown()
        {
            seqGen++;
            if (seqTimer != null) seqTimer.Stop();
            if (seqTrack != null) { seqTrack.Dispose(); seqTrack = null; }
            ClearSeqCards();
        }

        void ClearSeqCards()
        {
            seqQueue.Clear();
            seqMap.Clear();
            seqSelected = null;
            seqSig = "";
            if (seqCards == null) return;
            var old = new List<Control>();
            foreach (Control c in seqCards.Controls) old.Add(c);
            seqCards.Controls.Clear();
            foreach (Control c in old)
            {
                foreach (Control ch in c.Controls)
                {
                    PictureBox pb = ch as PictureBox;
                    if (pb != null && pb.Image != null) { Image im = pb.Image; pb.Image = null; im.Dispose(); }
                }
                c.Dispose();
            }
        }

        void StartSeq()
        {
            if (!AsmApp.Can(Perm.Playback)) { MessageBox.Show("You do not have playback permission."); return; }
            if (seqCam.SelectedIndex < 0 || seqCam.SelectedIndex >= seqCamList.Count) { MessageBox.Show("Select an i-PRO camera."); return; }
            CamRef r = seqCamList[seqCam.SelectedIndex];
            NvrRecord nvr = Dir.Nvr(r.NvrId);
            if (nvr == null) return;
            seqGen++;
            ClearSeqCards();
            if (seqTrack != null) { seqTrack.Dispose(); seqTrack = null; }
            seqTrack = new RecordingTrack(delegate { seqLastChange = DateTime.UtcNow; });
            var rc = new RecCamera(nvr, r.Channel);
            seqTrack.SetCameras(rc, new List<RecCamera> { rc });
            seqRef = r;
            seqUntil = seqTo.Value;
            seqFrom = seqUntil.AddHours(-SeqHours[Math.Max(0, seqSpan.SelectedIndex)]);
            seqLastChange = DateTime.UtcNow;
            seqStatus.Text = "Loading recording list...";
            seqTimer.Start();
            SeqTick();
        }

        void SeqTick()
        {
            if (seqTrack == null || IsDisposed) return;
            List<RecordingTrack.Span> one, all;
            seqTrack.Query(seqFrom, seqUntil, out one, out all);
            var sb = new System.Text.StringBuilder();
            foreach (RecordingTrack.Span sp in one) sb.Append(sp.From.Ticks).Append('-').Append(sp.To.Ticks).Append(';');
            string sig = sb.ToString();
            if (sig != seqSig)
            {
                seqSig = sig;
                SeqRebuild(one);
            }
            string err = seqTrack.Error;
            bool idle = (DateTime.UtcNow - seqLastChange).TotalSeconds > 3;
            TimeSpan total = TimeSpan.Zero;
            foreach (RecordingTrack.Span sp in one) total += sp.To - sp.From;
            if (err.Length > 0) seqStatus.Text = "Failed: " + err;
            else if (!idle) seqStatus.Text = "Loading recording list... " + one.Count + " found";
            else
            {
                seqStatus.Text = one.Count == 0 ? "No recordings in this period." : one.Count + " recordings, " + SeqDur(total) + ". Double-click = play.";
                seqTimer.Stop();
            }
        }

        static string SeqDur(TimeSpan d)
        {
            if (d.TotalHours >= 1) return (int)d.TotalHours + " h " + d.Minutes + " m";
            if (d.TotalMinutes >= 1) return d.Minutes + " m " + d.Seconds + " s";
            return d.Seconds + " s";
        }

        void SeqRebuild(List<RecordingTrack.Span> spans)
        {
            var keep = new Dictionary<long, bool>();
            seqCards.SuspendLayout();
            try
            {
                foreach (RecordingTrack.Span sp in spans)
                {
                    long k = sp.From.Ticks;
                    keep[k] = true;
                    SeqCard c;
                    if (!seqMap.TryGetValue(k, out c)) { c = MakeSeqCard(sp); seqMap[k] = c; seqCards.Controls.Add(c.Host); }
                    else { c.Span = sp; }
                    c.Lbl.Text = sp.From.ToString("HH:mm:ss") + " - " + sp.To.ToString("HH:mm:ss") + "   (" + SeqDur(sp.To - sp.From) + ")";
                }
                foreach (long k in new List<long>(seqMap.Keys))
                {
                    if (keep.ContainsKey(k)) continue;
                    SeqCard old = seqMap[k];
                    seqMap.Remove(k);
                    if (seqSelected == old) seqSelected = null;
                    seqCards.Controls.Remove(old.Host);
                    if (old.Pic.Image != null) { Image im = old.Pic.Image; old.Pic.Image = null; im.Dispose(); }
                    old.Host.Dispose();
                }
                // urut waktu naik (rekaman lama di kiri atas)
                int idx = 0;
                foreach (RecordingTrack.Span sp in spans) { SeqCard c; if (seqMap.TryGetValue(sp.From.Ticks, out c)) seqCards.Controls.SetChildIndex(c.Host, idx++); }
            }
            finally { seqCards.ResumeLayout(); }
            SeqKickThumbs();
        }

        SeqCard MakeSeqCard(RecordingTrack.Span sp)
        {
            var c = new SeqCard();
            c.Span = sp;
            c.Host = new Panel();
            c.Host.Width = Asm.S(240);
            c.Host.Height = Asm.S(170);
            c.Host.Margin = new Padding(6);
            c.Host.Padding = new Padding(2);
            c.Host.BackColor = Asm.Panel;
            c.Host.Tag = "nostyle";
            c.Pic = new PictureBox();
            c.Pic.Dock = DockStyle.Fill;
            c.Pic.SizeMode = PictureBoxSizeMode.Zoom;
            c.Pic.BackColor = Color.Black;
            c.Lbl = new Label();
            c.Lbl.Dock = DockStyle.Bottom;
            c.Lbl.Height = Asm.S(20);
            c.Lbl.ForeColor = Asm.Text;
            c.Lbl.TextAlign = ContentAlignment.MiddleCenter;
            c.Lbl.Tag = "nostyle";
            c.Host.Controls.Add(c.Pic);
            c.Host.Controls.Add(c.Lbl);
            SeqCard cc = c;
            EventHandler pick = delegate { SeqSelect(cc); };
            c.Pic.Click += pick;
            c.Lbl.Click += pick;
            EventHandler play = delegate { SeqPlay(cc); };
            c.Pic.DoubleClick += play;
            c.Lbl.DoubleClick += play;
            return c;
        }

        void SeqSelect(SeqCard c)
        {
            if (seqSelected != null && seqSelected.Host != null && !seqSelected.Host.IsDisposed) seqSelected.Host.BackColor = Asm.Panel;
            seqSelected = c;
            c.Host.BackColor = Asm.Accent;
            if (!c.HasThumb && !c.Queued) { c.Queued = true; seqQueue.Enqueue(c); SeqKickThumbs(); }
        }

        public bool SeqPlayCard(int index)
        {
            var l = new List<SeqCard>(seqMap.Values);
            l.Sort(delegate(SeqCard a, SeqCard b) { return a.Span.From.CompareTo(b.Span.From); });
            if (index < 0 || index >= l.Count) return false;
            SeqPlay(l[index]);
            return true;
        }

        void SeqPlay(SeqCard c)
        {
            if (seqRef == null) return;
            SeqSelect(c);
            NvrRecord nvr = Dir.Nvr(seqRef.NvrId);
            if (nvr == null) return;
            CameraRecord cam = Dir.Cam(seqRef.NvrId, seqRef.Channel);
            if (cam == null) { cam = new CameraRecord(); cam.NvrId = nvr.Id; cam.Channel = seqRef.Channel; }
            if (AsmApp.PlayCameraAt != null) AsmApp.PlayCameraAt(nvr, cam, c.Span.From.ToUniversalTime());
        }

        void SeqKickThumbs()
        {
            // tiap thumbnail = satu login ke NVR: otomatis hanya 48 pertama, sisanya saat kartu diklik
            var ordered = new List<SeqCard>(seqMap.Values);
            ordered.Sort(delegate(SeqCard a, SeqCard b) { return a.Span.From.CompareTo(b.Span.From); });
            for (int i = 0; i < ordered.Count && i < 48; i++)
                if (!ordered[i].HasThumb && !ordered[i].Queued) { ordered[i].Queued = true; seqQueue.Enqueue(ordered[i]); }
            if (seqWorker || seqQueue.Count == 0 || seqRef == null) return;
            NvrRecord nvr = Dir.Nvr(seqRef.NvrId);
            if (nvr == null) return;
            seqWorker = true;
            int gen = seqGen, ch = seqRef.Channel;
            Task.Run(delegate
            {
                try
                {
                    while (gen == seqGen)
                    {
                        SeqCard c = null;
                        ManualResetEventSlim got = new ManualResetEventSlim(false);
                        DateTime at = DateTime.MinValue;
                        Ui.Post(this, delegate
                        {
                            if (gen == seqGen && seqQueue.Count > 0) { c = seqQueue.Dequeue(); at = c.Span.From.AddSeconds(Math.Min(3.0, (c.Span.To - c.Span.From).TotalSeconds / 2)); }
                            got.Set();
                        });
                        got.Wait(5000);
                        if (c == null) break;
                        byte[] jpg = null;
                        try { jpg = NvrDrivers.For(nvr).Snapshot(nvr, ch, at.ToUniversalTime(), 320); }
                        catch (Exception ex) { Log.Write("Sequence thumbnail: " + ex.Message); }
                        SeqCard cd = c;
                        Ui.Post(this, delegate
                        {
                            if (gen != seqGen || cd.Host == null || cd.Host.IsDisposed) return;
                            cd.HasThumb = true;
                            if (jpg != null) { try { cd.Pic.Image = Ui.DecodeImage(jpg); } catch { } }
                        });
                        Thread.Sleep(80);
                    }
                }
                finally { Ui.Post(this, delegate { seqWorker = false; if (gen == seqGen) SeqKickThumbs(); }); }
            });
        }
    }
}
