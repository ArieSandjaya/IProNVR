using System;
using System.Drawing;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Panel "Properties" di mode Setup: info view dan area terpilih, tampilan fisheye, hapus kamera.</summary>
    public class PropertiesPanel : Panel
    {
        readonly Label lblView = new Label(), lblArea = new Label(), lblNote = new Label(), lblFish = new Label();
        readonly ComboBox cmbFish = new ComboBox();
        public readonly AsmButton BtnRemove = new AsmButton(), BtnClear = new AsmButton();
        ViewGrid grid;
        GroupRec view;
        bool updating;

        public PropertiesPanel()
        {
            Tag = "nostyle";
            BackColor = Asm.Panel;
            Label[] ls = { lblView, lblArea, lblNote, lblFish };
            foreach (Label l in ls)
            {
                l.AutoSize = false; l.ForeColor = Asm.Text; l.BackColor = Asm.Panel; l.Tag = "nostyle";
                l.Font = Asm.F(9.5f, false); l.UseMnemonic = false;
                Controls.Add(l);
            }
            lblNote.ForeColor = Asm.Warn;
            lblFish.Text = "Fisheye view";
            cmbFish.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbFish.Items.AddRange(new object[] { "Off", "Panorama", "Quad", "PTZ", "Dual panorama" });
            cmbFish.SelectedIndexChanged += delegate
            {
                if (updating || grid == null) return;
                ViewCell c = grid.Selected;
                if (c != null && c.HasCamera) c.SetFishMode((FishMode)cmbFish.SelectedIndex);
            };
            Controls.Add(cmbFish);
            BtnRemove.Label = "Remove camera"; BtnClear.Label = "Clear all areas";
            foreach (AsmButton b in new[] { BtnRemove, BtnClear }) { b.Font = Asm.F(9f, false); Controls.Add(b); }
            BtnRemove.Click += delegate { if (grid != null && grid.Selected != null && grid.Selected.HasCamera) grid.Unassign(grid.SelectedIndex); };
            BtnClear.Click += delegate
            {
                if (grid == null) return;
                if (MessageBox.Show("Remove all cameras from this view?", "Clear", MessageBoxButtons.YesNo) == DialogResult.Yes) grid.ClearAll();
            };
            Resize += delegate { DoLay(); };
            DoLay();
        }

        void DoLay()
        {
            int m = Asm.S(12), w = Math.Max(10, Width - 2 * m), y = Asm.S(8), lh = Asm.S(22);
            lblView.SetBounds(m, y, w, lh * 2); y += lh * 2 + Asm.S(4);
            lblArea.SetBounds(m, y, w, lh * 2); y += lh * 2 + Asm.S(2);
            lblFish.SetBounds(m, y, w, lh); y += lh;
            cmbFish.SetBounds(m, y, w, Asm.S(26)); y += Asm.S(34);
            BtnRemove.SetBounds(m, y, (w - Asm.S(6)) / 2, Asm.S(30));
            BtnClear.SetBounds(m + (w - Asm.S(6)) / 2 + Asm.S(6), y, (w - Asm.S(6)) / 2, Asm.S(30)); y += Asm.S(36);
            lblNote.SetBounds(m, y, w, lh * 3);
        }

        /// <summary>Perbarui isi sesuai view dan area terpilih.</summary>
        public void Bind(ViewGrid g, GroupRec v)
        {
            grid = g; view = v;
            ViewCell c = g == null ? null : g.Selected;
            int used = 0;
            if (g != null) foreach (ViewCell x in g.Cells) if (x.HasCamera) used++;
            lblView.Text = v == null ? "No view selected" : "View: " + v.Name + "\n" + (g == null ? "" : "Layout " + g.Layout.Id + " - " + used + " of " + g.Cells.Count + " areas used");
            if (c == null) lblArea.Text = "";
            else lblArea.Text = "Area " + (c.Index + 1) + (c.HasCamera ? ":\n" + Dir.Title(c.NvrId, c.Channel) : ":\n(empty - drag a camera here)");
            updating = true;
            bool cam = c != null && c.HasCamera;
            cmbFish.Enabled = cam;
            cmbFish.SelectedIndex = cam && c.FMode != FishMode.Off ? (int)c.FMode : 0;
            updating = false;
            BtnRemove.Enabled = cam;
            BtnClear.Enabled = used > 0;
            lblNote.Text = v == null ? "Select or create a view in the Views pane. Changes are saved to the selected view automatically." : "Changes are saved to this view automatically.";
        }
    }
}
