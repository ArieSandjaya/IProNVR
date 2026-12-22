using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Pengganti DateTimePicker: kotak waktu bergaya gelap; klik (atau Enter / F4 / Alt+Bawah) membuka dialog "Go to"
    /// (kalender + jam + menit terlihat sekaligus). API sama: Value, ValueChanged, CustomFormat.</summary>
    public class TimePicker : Control
    {
        DateTime val = DateTime.Now;
        bool hot;
        public string CustomFormat = "yyyy/MM/dd  HH:mm:ss";
        public string Title = "Select date and time";
        public event EventHandler ValueChanged;

        public TimePicker()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            TabStop = true;
            Tag = "nostyle";
            Cursor = Cursors.Hand;
            Font = Asm.F(10f, false);
            Height = Math.Max(Asm.S(26), Font.Height + 8);
            Width = Asm.S(200);
        }

        public DateTime Value
        {
            get { return val; }
            set { if (val == value) { Invalidate(); return; } val = value; Invalidate(); EventHandler h = ValueChanged; if (h != null) h(this, EventArgs.Empty); }
        }

        public void Open()
        {
            DateTime r;
            if (GoToDialog.Show(FindForm(), Title, val, out r)) Value = r;
            Invalidate();
        }

        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Open(); }
        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.F4 || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.F4 || e.KeyCode == Keys.Space || (e.Alt && e.KeyCode == Keys.Down)) { e.Handled = true; Open(); }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(hot ? Asm.BarHot : Asm.Panel2);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var p = new Pen(Focused ? Asm.Accent : Asm.BtnBorder)) g.DrawRectangle(p, r);
            string t = val.ToString(CustomFormat.Replace("  ", " "), CultureInfo.InvariantCulture);
            int iw = Height;
            TextRenderer.DrawText(g, t, Font, new Rectangle(Asm.S(6), 0, Width - iw - Asm.S(6), Height), Asm.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            // ikon kalender kecil
            int s = Math.Min(Height - 10, Asm.S(16)); int x = Width - iw + (iw - s) / 2, y = (Height - s) / 2;
            using (var p = new Pen(Asm.Text))
            {
                g.DrawRectangle(p, x, y + 2, s, s - 2);
                g.DrawLine(p, x, y + 6, x + s, y + 6);
                g.DrawLine(p, x + s / 3, y, x + s / 3, y + 3);
                g.DrawLine(p, x + 2 * s / 3, y, x + 2 * s / 3, y + 3);
            }
        }
    }
}
