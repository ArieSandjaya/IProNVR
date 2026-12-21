using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Dialog "Go to": kalender dan daftar jam dan menit (terpisah) selalu terlihat (tanpa klik dropdown), kotak teks untuk mengetik waktu persis,
    /// tombol Today / Time Now / Done. Pilih tanggal dan jam dengan dua klik, tanpa membuka popup.</summary>
    public static class GoToDialog
    {
        const string Fmt = "yyyy/MM/dd HH:mm:ss";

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

                // jam dan menit dipilih terpisah: dua daftar yang selalu terlihat
                Func<string, ListBox> mk = delegate(string tag)
                {
                    var l = new ListBox();
                    l.Font = Asm.F(11f, false); l.BackColor = Asm.Panel; l.ForeColor = Asm.Text; l.BorderStyle = BorderStyle.FixedSingle; l.Tag = "nostyle";
                    l.IntegralHeight = false;
                    return l;
                };
                var lstH = mk("h"); var lstM = mk("m");
                lstH.SetBounds(Asm.S(310), Asm.S(70), Asm.S(52), Asm.S(213));
                lstM.SetBounds(Asm.S(368), Asm.S(70), Asm.S(52), Asm.S(213));
                for (int h = 0; h < 24; h++) lstH.Items.Add(h24 ? h.ToString("00") : (h % 12 == 0 ? 12 : h % 12) + (h < 12 ? " AM" : " PM"));
                for (int m = 0; m < 60; m++) lstM.Items.Add(m.ToString("00"));
                if (!h24) { lstH.SetBounds(Asm.S(298), Asm.S(70), Asm.S(70), Asm.S(213)); lstM.SetBounds(Asm.S(374), Asm.S(70), Asm.S(46), Asm.S(213)); }
                var hh = new Label { Text = "Hour", TextAlign = ContentAlignment.MiddleCenter, ForeColor = Asm.Muted, Tag = "nostyle" };
                var hm = new Label { Text = "Minute", TextAlign = ContentAlignment.MiddleCenter, ForeColor = Asm.Muted, Tag = "nostyle" };
                hh.SetBounds(lstH.Left, Asm.S(46), lstH.Width, Asm.S(22)); hm.SetBounds(lstM.Left, Asm.S(46), lstM.Width, Asm.S(22));
                f.Controls.Add(hh); f.Controls.Add(hm); f.Controls.Add(lstH); f.Controls.Add(lstM);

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
                    if (lstH.SelectedIndex != cur.Hour) lstH.SelectedIndex = cur.Hour;
                    if (lstM.SelectedIndex != cur.Minute) lstM.SelectedIndex = cur.Minute;
                    busy = false;
                };
                refresh();
                cal.ValueChanged += delegate { if (busy) return; cur = cal.Value.Date + cur.TimeOfDay; refresh(); };
                lstH.SelectedIndexChanged += delegate
                {
                    if (busy || lstH.SelectedIndex < 0) return;
                    cur = cur.Date.AddHours(lstH.SelectedIndex).AddMinutes(cur.Minute); refresh();
                };
                lstM.SelectedIndexChanged += delegate
                {
                    if (busy || lstM.SelectedIndex < 0) return;
                    cur = cur.Date.AddHours(cur.Hour).AddMinutes(lstM.SelectedIndex); refresh();
                };
                tb.TextChanged += delegate
                {
                    if (busy) return;
                    DateTime t;
                    if (DateTime.TryParseExact(tb.Text.Trim(), Fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out t) || DateTime.TryParse(tb.Text.Trim(), out t))
                    {
                        cur = t; busy = true; cal.Value = cur.Date; lstH.SelectedIndex = cur.Hour; lstM.SelectedIndex = cur.Minute; busy = false;
                    }
                };
                tb.Leave += delegate { refresh(); };
                today.Click += delegate { cur = DateTime.Today + cur.TimeOfDay; tb.Parent.Focus(); refresh(); };
                now.Click += delegate { DateTime n = DateTime.Now; cur = cur.Date + n.TimeOfDay; tb.Parent.Focus(); refresh(); };
                f.Shown += delegate { lstH.TopIndex = Math.Max(0, lstH.SelectedIndex - 4); lstM.TopIndex = Math.Max(0, lstM.SelectedIndex - 4); done.Focus(); };

                if (f.ShowDialog(owner) != DialogResult.OK) { result = initial; return false; }
                f.ActiveControl = null;
                result = cur;
                return true;
            }
        }
    }
}
