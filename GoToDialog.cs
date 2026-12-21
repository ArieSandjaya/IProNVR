using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Dialog "Go to": kalender dan daftar jam selalu terlihat (tanpa klik dropdown), kotak teks untuk mengetik waktu persis,
    /// tombol Today / Time Now / Done. Pilih tanggal dan jam dengan dua klik, tanpa membuka popup.</summary>
    public static class GoToDialog
    {
        const string Fmt = "yyyy/MM/dd HH:mm:ss";
        const int StepMin = 10;

        /// <summary>true bila dikonfirmasi; result = waktu pilihan.</summary>
        public static bool Show(IWin32Window owner, string title, DateTime initial, out DateTime result)
        {
            DateTime cur = initial;
            bool busy = false;
            bool h24 = AppSettings.Current.Time24h;
            using (var f = new Form())
            {
                f.Text = title; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent;
                f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false;
                f.ClientSize = new Size(Asm.S(430), Asm.S(340));
                f.BackColor = Asm.Panel; f.ForeColor = Asm.Text;

                var tb = new TextBox();
                tb.SetBounds(Asm.S(10), Asm.S(10), Asm.S(410), Asm.S(26));
                tb.Font = Asm.F(11f, false); tb.BackColor = Asm.Panel; tb.ForeColor = Asm.Text; tb.BorderStyle = BorderStyle.FixedSingle; tb.Tag = "nostyle";
                f.Controls.Add(tb);

                var cal = new DarkCalendar();
                cal.SetBounds(Asm.S(10), Asm.S(46), Asm.S(265), Asm.S(237));
                f.Controls.Add(cal);

                var lst = new ListBox();
                lst.SetBounds(Asm.S(284), Asm.S(46), Asm.S(136), Asm.S(237));
                lst.Font = Asm.F(11f, false); lst.BackColor = Asm.Panel; lst.ForeColor = Asm.Text; lst.BorderStyle = BorderStyle.FixedSingle; lst.Tag = "nostyle";
                lst.IntegralHeight = false;
                for (int m = 0; m < 24 * 60; m += StepMin)
                {
                    int h = m / 60, mm = m % 60;
                    lst.Items.Add(h24 ? h.ToString("00") + ":" + mm.ToString("00") : (h % 12 == 0 ? 12 : h % 12) + ":" + mm.ToString("00") + " " + (h < 12 ? "AM" : "PM"));
                }
                f.Controls.Add(lst);

                var today = new Button { Text = "Today" }; var now = new Button { Text = "Time Now" }; var done = new Button { Text = "Done", DialogResult = DialogResult.OK };
                today.SetBounds(Asm.S(10), Asm.S(294), Asm.S(100), Asm.S(34));
                now.SetBounds(Asm.S(118), Asm.S(294), Asm.S(110), Asm.S(34));
                done.SetBounds(Asm.S(320), Asm.S(294), Asm.S(100), Asm.S(34));
                Asm.FlatButton(today); Asm.FlatButton(now); Asm.FlatButton(done);
                f.Controls.Add(today); f.Controls.Add(now); f.Controls.Add(done);
                f.AcceptButton = done;

                Action refresh = delegate
                {
                    busy = true;
                    if (!tb.Focused) tb.Text = cur.ToString(Fmt, CultureInfo.InvariantCulture);
                    cal.Value = cur.Date;
                    int idx = (cur.Hour * 60 + cur.Minute) / StepMin;
                    if (lst.SelectedIndex != idx) lst.SelectedIndex = idx;
                    busy = false;
                };
                refresh();
                cal.ValueChanged += delegate { if (busy) return; cur = cal.Value.Date + cur.TimeOfDay; refresh(); };
                lst.SelectedIndexChanged += delegate
                {
                    if (busy || lst.SelectedIndex < 0) return;
                    int m = lst.SelectedIndex * StepMin;
                    // jam/menit dari daftar; detik ikut daftar hanya bila menit berubah
                    if (cur.Hour * 60 + cur.Minute != m) cur = cur.Date.AddMinutes(m);
                    refresh();
                };
                tb.TextChanged += delegate
                {
                    if (busy) return;
                    DateTime t;
                    if (DateTime.TryParseExact(tb.Text.Trim(), Fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out t) || DateTime.TryParse(tb.Text.Trim(), out t))
                    {
                        cur = t; busy = true; cal.Value = cur.Date; lst.SelectedIndex = (cur.Hour * 60 + cur.Minute) / StepMin; busy = false;
                    }
                };
                tb.Leave += delegate { refresh(); };
                today.Click += delegate { cur = DateTime.Today + cur.TimeOfDay; tb.Parent.Focus(); refresh(); };
                now.Click += delegate { DateTime n = DateTime.Now; cur = cur.Date + n.TimeOfDay; tb.Parent.Focus(); refresh(); };
                f.Shown += delegate { lst.TopIndex = Math.Max(0, lst.SelectedIndex - 4); done.Focus(); };

                if (f.ShowDialog(owner) != DialogResult.OK) { result = initial; return false; }
                f.ActiveControl = null;
                result = cur;
                return true;
            }
        }
    }
}
