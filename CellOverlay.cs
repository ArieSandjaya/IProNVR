using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Toolbar kecil di atas gambar kamera (gaya Milestone): muncul saat mouse di atas area.
    /// Tombol: PTZ, zoom digital (+ / - / reset), snapshot, perbesar.</summary>
    public class CellToolbar : Control
    {
        public class Btn
        {
            public string Id, Tip, Text;
            public AsmIcon Icon;
            public bool Enabled = true, Checked, Hidden;
            public Rectangle R;
        }

        public readonly List<Btn> Buttons = new List<Btn>();
        public event Action<string> ButtonClicked;
        Btn hot;
        readonly ToolTip tip = new ToolTip();

        public CellToolbar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            Tag = "nostyle";
            BackColor = Asm.Bar;
            Visible = false;
            Add("ptz", AsmIcon.None, "PTZ", "PTZ controls");
            Add("zout", AsmIcon.Minus, null, "Digital zoom out");
            Add("zin", AsmIcon.Plus, null, "Digital zoom in");
            Add("zreset", AsmIcon.Reload, null, "Reset digital zoom");
            Add("ind", AsmIcon.None, "IND", "Independent playback: this item plays at its own time, controlled by the main timeline while selected");
            Add("snap", AsmIcon.Camera, null, "Snapshot");
            Add("max", AsmIcon.Full, null, "Maximize / restore this view item");
            Relayout();
        }

        void Add(string id, AsmIcon ic, string text, string t)
        {
            Buttons.Add(new Btn { Id = id, Icon = ic, Text = text, Tip = t });
        }

        public Btn Get(string id) { foreach (Btn b in Buttons) if (b.Id == id) return b; return null; }

        public void Set(string id, bool enabled, bool isChecked)
        {
            Btn b = Get(id);
            if (b == null || (b.Enabled == enabled && b.Checked == isChecked)) return;
            b.Enabled = enabled; b.Checked = isChecked;
            Invalidate();
        }

        public void Click(string id)
        {
            Btn b = Get(id);
            if (b != null && b.Enabled && !b.Hidden && ButtonClicked != null) ButtonClicked(id);
        }

        /// <summary>Sembunyikan/tampilkan tombol (susunan toolbar dihitung ulang).</summary>
        public void SetHidden(string id, bool hidden)
        {
            Btn b = Get(id);
            if (b == null || b.Hidden == hidden) return;
            b.Hidden = hidden;
            Relayout();
            Invalidate();
        }

        void Relayout()
        {
            int h = Asm.S(26), x = Asm.S(2);
            foreach (Btn b in Buttons)
            {
                if (b.Hidden) continue;
                int w = b.Text != null ? Asm.S(40) : Asm.S(26);
                b.R = new Rectangle(x, Asm.S(2), w, h);
                x += w + Asm.S(2);
            }
            Size = new Size(x + Asm.S(1), h + Asm.S(4));
        }

        Btn At(Point p) { foreach (Btn b in Buttons) if (!b.Hidden && b.R.Contains(p)) return b; return null; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Btn b = At(e.Location);
            if (b != hot) { hot = b; Invalidate(); if (b != null) tip.SetToolTip(this, b.Tip); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hot = null; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            Btn b = At(e.Location);
            if (e.Button == MouseButtons.Left && b != null) Click(b.Id);
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Asm.Bar);
            using (var pen = new Pen(Asm.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            foreach (Btn b in Buttons)
            {
                if (b.Hidden) continue;
                Color fg = b.Enabled ? Asm.Text : Color.FromArgb(95, 95, 95);
                if (b.Checked) { using (var br = new SolidBrush(Asm.Accent)) g.FillRectangle(br, b.R); fg = Color.White; }
                else if (b == hot && b.Enabled) { using (var br = new SolidBrush(Color.FromArgb(62, 66, 70))) g.FillRectangle(br, b.R); }
                if (b.Text != null)
                    TextRenderer.DrawText(g, b.Text, Asm.F(8.5f, true), b.R, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                else
                {
                    int p = Asm.S(5);
                    AsmIcons.Draw(g, b.Icon, new Rectangle(b.R.X + p, b.R.Y + p, b.R.Width - 2 * p, b.R.Height - 2 * p), fg);
                }
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>Kontrol PTZ di atas gambar kamera: pad arah, zoom lensa (Wide/Tele), preset, dan menu lain
    /// (fokus, iris, klik-pusatkan, AUX, simpan preset). Kamera sasaran = kamera di area ini.</summary>
    public class PtzPanel : Panel
    {
        readonly Func<ViewCell> cell;
        readonly PtzPad pad = new PtzPad();
        readonly NumericUpDown numPreset = new NumericUpDown();
        readonly System.Windows.Forms.Timer holdTimer = new System.Windows.Forms.Timer();
        readonly SerialWorker worker = new SerialWorker(200);
        readonly ToolTip tips = new ToolTip();
        readonly ContextMenuStrip more = Asm.Menu();
        int holdPan, holdTilt, holdZoom;
        NvrRecord holdNvr; int holdCh;
        public bool CenterMode;
        public AsmButton BtnWide, BtnTele, BtnGo, BtnMore, BtnClose;
        public event Action CloseRequested;
        readonly Dictionary<Control, Rectangle> orig = new Dictionary<Control, Rectangle>();
        Size fullSize;
        public double Scale = 1;

        /// <summary>Kecilkan panel (min 60%) agar muat di item yang kecil.</summary>
        public void Fit(int availW, int availH)
        {
            double k = Math.Max(0.6, Math.Min(1.0, Math.Min((double)availW / fullSize.Width, (double)availH / fullSize.Height)));
            if (Math.Abs(k - Scale) < 0.01) return;
            Scale = k;
            foreach (KeyValuePair<Control, Rectangle> kv in orig)
                kv.Key.Bounds = new Rectangle((int)(kv.Value.X * k), (int)(kv.Value.Y * k), (int)(kv.Value.Width * k), (int)(kv.Value.Height * k));
            Size = new Size((int)(fullSize.Width * k), (int)(fullSize.Height * k));
            Invalidate();
        }

        public PtzPanel(Func<ViewCell> cell)
        {
            this.cell = cell;
            Tag = "nostyle";
            BackColor = Asm.Bar;
            Visible = false;
            int w = Asm.S(168);
            pad.SetBounds(Asm.S(14), Asm.S(8), Asm.S(140), Asm.S(140));
            Controls.Add(pad);
            int y = Asm.S(154);
            BtnWide = Btn("Wide -", "Zoom out (hold)", Asm.S(6), y, Asm.S(76));
            BtnTele = Btn("Tele +", "Zoom in (hold)", Asm.S(86), y, Asm.S(76));
            BtnWide.MouseDown += delegate { StartZoom(-1); }; BtnWide.MouseUp += delegate { StopHold(); };
            BtnTele.MouseDown += delegate { StartZoom(1); }; BtnTele.MouseUp += delegate { StopHold(); };
            y += Asm.S(32);
            numPreset.Minimum = 1; numPreset.Maximum = 256; numPreset.Value = 1;
            numPreset.BackColor = Asm.Panel; numPreset.ForeColor = Asm.Text;
            numPreset.SetBounds(Asm.S(6), y + Asm.S(2), Asm.S(76), Asm.S(24));
            Controls.Add(numPreset);
            BtnGo = Btn("Go", "Go to preset", Asm.S(86), y, Asm.S(34));
            BtnGo.Click += delegate { Ctl("CMD=PRESET&NO=" + (int)numPreset.Value); };
            BtnMore = Btn("...", "Focus, iris, click to center, AUX, program preset", Asm.S(124), y, Asm.S(38));
            BtnMore.Click += delegate { ShowMore(); };
            Size = new Size(w, y + Asm.S(34));
            BtnClose = new AsmButton();
            BtnClose.Icon = AsmIcon.Close;
            BtnClose.Borderless = true;
            BtnClose.SetBounds(w - Asm.S(22) - Asm.S(2), Asm.S(2), Asm.S(22), Asm.S(22));
            tips.SetToolTip(BtnClose, "Close PTZ");
            BtnClose.Click += delegate { if (CloseRequested != null) CloseRequested(); };
            Controls.Add(BtnClose);
            BtnClose.BringToFront();
            fullSize = Size;
            foreach (Control c in Controls) orig[c] = c.Bounds;

            pad.Move += delegate(int dx, int dy, double frac)
            {
                int sp = Math.Max(1, (int)Math.Round(frac * 16));
                holdPan = dx * sp; holdTilt = dy * sp; holdZoom = 0;
                BeginHold(); Move(holdPan, holdTilt, 0); holdTimer.Start();
            };
            pad.Released += delegate { StopHold(); };
            holdTimer.Interval = 350;
            holdTimer.Tick += delegate { if (holdPan != 0 || holdTilt != 0 || holdZoom != 0) Move(holdPan, holdTilt, holdZoom); };
            Paint += delegate(object s, PaintEventArgs e) { using (var pen = new Pen(Asm.Border)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1); };
        }

        AsmButton Btn(string text, string tip, int x, int y, int w)
        {
            var b = new AsmButton();
            b.Label = text;
            b.SetBounds(x, y, w, Asm.S(28));
            b.Margin = new Padding(0);
            tips.SetToolTip(b, tip);
            Controls.Add(b);
            return b;
        }

        void StartZoom(int dir)
        {
            holdZoom = dir * 8; holdPan = 0; holdTilt = 0;
            BeginHold(); Move(0, 0, holdZoom); holdTimer.Start();
        }

        bool Need(out NvrRecord nvr, out int ch)
        {
            nvr = null; ch = 0;
            ViewCell c = cell();
            if (c == null || !c.HasCamera || c.Playback || !AsmApp.Can(Perm.Camera)) return false;
            nvr = Dir.Nvr(c.NvrId);
            ch = c.Channel;
            return nvr != null;
        }

        void BeginHold() { NvrRecord n; int c; if (holdNvr == null && Need(out n, out c)) { holdNvr = n; holdCh = c; } }

        void Move(int pan, int tilt, int zoom)
        {
            NvrRecord nvr; int ch;
            if (holdNvr != null) { nvr = holdNvr; ch = holdCh; }
            else if (!Need(out nvr, out ch)) return;
            if (zoom != 0 && worker.Pending > 0) return;       // jangan menumpuk perintah zoom saat tombol ditahan
            worker.Post(delegate
            {
                if (pan == 0 && tilt == 0)
                {
                    // kamera varifocal (lensa motor): zoom langsung ke kamera, bukan lewat PTZ NVR
                    string note;
                    bool done = LensZoom.Zoom(nvr, ch, Math.Sign(zoom), out note);
                    Say(note);
                    if (done) return;
                }
                NvrSession s = Pool.Control(nvr);
                s.EnsureLogin();
                s.Cmd("directctrl.cgi", "CH=" + ch + "&PAN=" + pan + "&TILT=" + tilt + "&ZOOM=" + zoom + "&PC=AS60");
            });
        }

        /// <summary>Pesan singkat di atas panel (dipanggil dari thread pekerja).</summary>
        void Say(string note)
        {
            if (note == null || !IsHandleCreated) return;
            try { BeginInvoke(new Action(delegate { if (Visible) tips.Show(note, this, Asm.S(6), Asm.S(4), 2500); })); }
            catch (InvalidOperationException) { }
        }

        void Ctl(string query)
        {
            NvrRecord nvr; int ch;
            if (!Need(out nvr, out ch)) return;
            worker.Post(delegate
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
            Move(0, 0, 0);
            holdNvr = null;
        }

        void ShowMore()
        {
            foreach (ToolStripItem oi in more.Items) { try { oi.Dispose(); } catch { } }
            more.Items.Clear();
            Action<string, string> cmd = delegate(string t, string q) { Asm.Item(more, t, delegate { Ctl(q); }); };
            cmd("Auto focus", "CMD=FOCUS&CTRL=AUTO&CTRL=START");
            cmd("Focus near", "CMD=FOCUS&CTRL=NEAR&CTRL=START");
            cmd("Focus far", "CMD=FOCUS&CTRL=FAR&CTRL=START");
            more.Items.Add(new ToolStripSeparator());
            cmd("Iris close (darker)", "CMD=IRIS&CTRL=CLOSE&CTRL=START");
            cmd("Iris reset", "CMD=IRIS&CTRL=RESET&CTRL=START");
            cmd("Iris open (brighter)", "CMD=IRIS&CTRL=OPEN&CTRL=START");
            more.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem ct = Asm.Item(more, "Click image to center", delegate { CenterMode = !CenterMode; });
            ct.Checked = CenterMode;
            ToolStripMenuItem aux = new ToolStripMenuItem("AUX");
            for (int i = 1; i <= 8; i++)
            {
                int n = i;
                ToolStripMenuItem a = new ToolStripMenuItem("AUX" + n);
                Asm.Sub(a, "Open", delegate { Ctl("CMD=AUX" + n + "&CTRL=OPEN"); });
                Asm.Sub(a, "Close", delegate { Ctl("CMD=AUX" + n + "&CTRL=CLOSE"); });
                aux.DropDownItems.Add(a);
            }
            more.Items.Add(aux);
            Asm.Item(more, "Save position as preset " + (int)numPreset.Value + "...", delegate
            {
                if (MessageBox.Show("Save the current camera position as preset " + (int)numPreset.Value + "?", "Preset", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    Ctl("CMD=PRESETPRG&NO=" + (int)numPreset.Value);
            });
            Asm.StyleMenu(more);
            more.Show(BtnMore, new Point(0, BtnMore.Height));
        }

        /// <summary>Klik gambar saat "Click image to center" aktif: pusatkan kamera ke titik (0..1, 0..1).</summary>
        public void Center(PointF p)
        {
            if (!CenterMode) return;
            Ctl("CMD=CENTERING&CTRL=START&X=" + (int)Math.Round(p.X * 32) + "&Y=" + (int)Math.Round(p.Y * 32));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                holdTimer.Stop(); holdTimer.Dispose();
                try { worker.Close(); } catch { }
                tips.Dispose(); more.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
