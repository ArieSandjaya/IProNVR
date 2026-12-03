using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Tab Download: httpdl.cgi - MP4 (dengan/tanpa audio), N3R (dengan/tanpa audio), dan LIST (N3N).
    /// Maks. 1 jam per permintaan; file yang terpecah ditangani lewat header X-Temp-Filename / X-Prev-Filename.</summary>
    public class DownloadTab : UserControl, IShutdown
    {
        NumericUpDown numCam;
        DateTimePicker dtpStart, dtpEnd;
        ComboBox cmbKind, cmbZone;
        TextBox txtFolder;
        Label lblStatus;
        Button btnGo;
        HttpWebRequest req;
        volatile bool cancel;
        volatile bool running;

        public DownloadTab()
        {
            Dock = DockStyle.Fill;

            var f = Ui.Flow();
            f.Dock = DockStyle.Top;
            numCam = Ui.Num(1, 256, 1, 55);
            dtpStart = MakePicker(DateTime.Now.AddMinutes(-30));
            dtpEnd = MakePicker(DateTime.Now.AddMinutes(-10));
            cmbKind = Ui.Combo(new string[]
            {
                "MP4 (with audio)", "MP4VO (no audio)", "N3 (N3R + N3A, proprietary)", "N3VO (N3R, no audio)", "LIST (N3N info)"
            }, 1, 190);
            // jam di pemilih waktu = jam lokal PC; secara default dikonversi ke UTC (sama seperti pengaturan download utama)
            cmbZone = Ui.Combo(new string[] { "UTC", "PC local time" }, AppSettings.Current.DownloadTimeUtc ? 1 : 0, 110);
            txtFolder = Ui.Txt(AppSettings.Current.ResolveDownloadFolder(), 320);
            btnGo = Ui.Btn("Download", delegate { Go(); });
            lblStatus = Ui.Lbl("Ready. Maximum range 1 hour; the start second is always 00.");

            f.Controls.Add(Ui.Lbl("Camera"));
            f.Controls.Add(numCam);
            f.Controls.Add(Ui.Lbl("Start"));
            f.Controls.Add(dtpStart);
            f.Controls.Add(Ui.Lbl("End"));
            f.Controls.Add(dtpEnd);
            f.Controls.Add(Ui.Lbl("Input time is treated as"));
            f.Controls.Add(cmbZone);
            f.Controls.Add(Ui.Lbl("Type"));
            f.Controls.Add(cmbKind);
            f.Controls.Add(Ui.Lbl("Save to"));
            f.Controls.Add(txtFolder);
            f.Controls.Add(Ui.Btn("...", delegate
            {
                string d = Ui.BrowseFolder(txtFolder.Text);
                if (d != null) txtFolder.Text = d;
            }));
            f.Controls.Add(btnGo);
            f.Controls.Add(Ui.Btn("Cancel", delegate { Cancel(); }));

            var note = new Label();
            note.AutoSize = true;
            note.Dock = DockStyle.Top;
            note.Padding = new Padding(8);
            note.Text = "Note: the spec does not state the STARTTIME/ENDTIME time zone for downloads (playback uses UTC). "
                + "If the result is wrong, try the other time zone option. N3R/N3A need the i-PRO viewer.";

            var status = new Panel();
            status.Dock = DockStyle.Top;
            status.Height = 70;
            lblStatus.AutoSize = false;   // pesan hasil bisa panjang (alasan + lokasi file): biarkan membungkus
            lblStatus.Dock = DockStyle.Fill;
            status.Controls.Add(lblStatus);

            Controls.Add(status);
            Controls.Add(note);
            Controls.Add(f);
        }

        static DateTimePicker MakePicker(DateTime v)
        {
            var d = new DateTimePicker();
            d.Format = DateTimePickerFormat.Custom;
            d.CustomFormat = "yyyy-MM-dd HH:mm:ss";
            d.Width = 160;
            d.Margin = new Padding(3, 5, 3, 3);
            d.Value = v;
            return d;
        }

        void SetStatus(string s)
        {
            Ui.Post(this, delegate { lblStatus.Text = s; });
        }

        void Cancel()
        {
            cancel = true;
            try { if (req != null) req.Abort(); } catch { }
        }

        void Go()
        {
            if (running) return;
            DateTime s = dtpStart.Value;
            DateTime e = dtpEnd.Value;
            if (e <= s) { MessageBox.Show("The end time must be after the start time."); return; }
            if ((e - s).TotalMinutes > 60.0) { MessageBox.Show("Rentang maksimal 1 jam per download (spec)."); return; }
            if (cmbZone.SelectedIndex == 1) { s = s.ToUniversalTime(); e = e.ToUniversalTime(); }

            string[] kinds = { "MP4", "MP4VO", "N3", "N3VO", "LIST" };
            string kind = kinds[cmbKind.SelectedIndex];
            int cam = (int)numCam.Value;
            string folder = txtFolder.Text;
            AppSettings.Current.DownloadFolder = folder;
            try { AppSettings.Current.Save(); } catch { }

            string st = s.ToString("yyMMddHHmm", CultureInfo.InvariantCulture) + "00";
            string en = e.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture);

            cancel = false;
            running = true;
            btnGo.Enabled = false;
            Task.Run(delegate
            {
                try { if (kind == "LIST") RunList(st, en, cam, folder); else Run(st, en, kind, cam, folder); }
                catch (Exception ex)
                {
                    if (!cancel) { Log.Write("Download: " + ex.Message); SetStatus("Error: " + ex.Message); }
                    else SetStatus("Cancelled.");
                }
                finally
                {
                    running = false;
                    Ui.Post(this, delegate { btnGo.Enabled = true; });
                }
            });
        }

        static string FileNameOf(string header)
        {
            if (string.IsNullOrEmpty(header)) return "";
            Match m = Regex.Match(header, "\"([^\"]*)\"");
            string name;
            if (m.Success) name = m.Groups[1].Value;
            else
            {
                int i = header.IndexOf('=');
                name = (i >= 0 ? header.Substring(i + 1) : header).Trim().Trim('"');
            }
            return Path.GetFileName(name); // cegah path traversal dari server
        }

        static bool Finish(ref FileStream cur, ref string curPath, string finalName, string folder)
        {
            if (cur == null) return false;
            cur.Dispose();
            cur = null;
            string dest = Path.Combine(folder, finalName);
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(curPath, dest);
            Log.Write("Download finished: " + dest);
            curPath = null;
            return true;
        }

        /// <summary>KIND=LIST: balasannya teks daftar rekaman (bukan multipart); disimpan sebagai .n3n dan diringkas di layar.</summary>
        void RunList(string st, string en, int cam, string folder)
        {
            Directory.CreateDirectory(folder);
            SetStatus("Requesting data...");
            req = Sessions.Util.Request("httpdl.cgi", "STARTTIME=" + st + "&ENDTIME=" + en + "&KIND=LIST&CAM=" + cam + "&PC=AS60", 60000);
            req.ReadWriteTimeout = 120000;
            byte[] body;
            string type;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (Stream net = resp.GetResponseStream())
            {
                type = "HTTP " + (int)resp.StatusCode + ", Content-Type: " + (string.IsNullOrEmpty(resp.ContentType) ? "(empty)" : resp.ContentType);
                body = RecList.ReadBody(net);
            }
            if (cancel) { SetStatus("Cancelled."); return; }
            Log.Write("Download LIST CAM " + cam + " " + st + " - " + en + " -> " + type + ", " + body.Length + " bytes");

            RecList.Result r = RecList.Parse(body);
            string msg;
            if (r.Error.Length > 0)
            {
                string rawPath = Path.Combine(folder, "respon_LIST_cam" + cam + "_" + st + ".bin");
                File.WriteAllBytes(rawPath, body);
                msg = r.Error + " " + type + ", received " + body.Length + " bytes.\nThe original NVR response was saved: " + rawPath;
            }
            else if (r.Segments.Count == 0)
                msg = "No recording in that time range. Try changing \"Input time is treated as\" (UTC / local) or pick a time that surely has a recording.";
            else
            {
                string path = Path.Combine(folder, "LIST_cam" + cam + "_" + st + ".n3n");
                File.WriteAllText(path, r.Text);
                r.Segments.Sort(delegate(RecSegment x, RecSegment y) { return x.StartUtc.CompareTo(y.StartUtc); });
                msg = "Finished: " + r.Segments.Count + " recording parts -> " + path + "\nPC local time: ";
                for (int i = 0; i < r.Segments.Count && i < 4; i++)
                {
                    RecSegment s = r.Segments[i];
                    msg += (i > 0 ? "; " : "") + s.StartUtc.ToLocalTime().ToString("dd/MM HH:mm:ss", CultureInfo.InvariantCulture)
                        + " - " + s.EndUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + s.Type;
                }
                if (r.Segments.Count > 4) msg += "; ... (lihat file)";
            }
            Log.Write("Download: " + msg);
            SetStatus(msg);
        }

        void Run(string st, string en, string kind, int cam, string folder)
        {
            Directory.CreateDirectory(folder);
            SetStatus("Requesting data...");
            req = Sessions.Util.Request("httpdl.cgi",
                "STARTTIME=" + st + "&ENDTIME=" + en + "&KIND=" + kind + "&CAM=" + cam + "&PC=AS60", 60000);
            req.ReadWriteTimeout = 120000;

            // Salinan bagian awal respon apa adanya; disimpan hanya bila tidak ada file yang dihasilkan.
            string rawPath = Path.Combine(folder, "respon_" + kind + "_cam" + cam + "_" + st + ".bin");

            FileStream cur = null;
            string curPath = null;
            long total = 0, received = 0;
            int files = 0;
            string reason = null, parseError = null, type = "";
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (Stream net = resp.GetResponseStream())
                using (var raw = new FileStream(rawPath, FileMode.Create, FileAccess.Write))
                using (var stream = new CaptureStream(net, raw, 64 * 1024))
                {
                    type = "HTTP " + (int)resp.StatusCode + ", Content-Type: " + (string.IsNullOrEmpty(resp.ContentType) ? "(empty)" : resp.ContentType);
                    Log.Write("Download " + kind + " CAM " + cam + " " + st + " - " + en + " -> " + type);
                    try
                    {
                        var mr = new MultipartReader(stream);
                        MultipartPart p;
                        while (!cancel && (p = mr.ReadPart()) != null)
                        {
                            string temp = FileNameOf(p.H("X-Temp-Filename"));
                            string prev = FileNameOf(p.H("X-Prev-Filename"));
                            string status = p.H("X-RecData-Satus");
                            if (status.Length == 0) status = p.H("X-RecData-Status");

                            if (status == "1") reason = "No recording in that time range. Try changing \"Input time is treated as\" (UTC / local) or pick a time that surely has a recording.";
                            if (status == "2") reason = "Incompatible codec (MP4 is not possible for JPEG). Choose N3.";
                            if (status == "3") reason = "NVR busy (too many simultaneous jobs). Try again later.";
                            if (reason != null) break;

                            if (prev.Length > 0 && temp.Length > 0 && Finish(ref cur, ref curPath, prev, folder)) files++;
                            if (temp.Length > 0 && cur == null)
                            {
                                curPath = Path.Combine(folder, temp);
                                cur = new FileStream(curPath, FileMode.Create, FileAccess.Write);
                            }
                            if (cur != null && p.Body.Length > 0)
                            {
                                cur.Write(p.Body, 0, p.Body.Length);
                                total += p.Body.Length;
                                SetStatus("Downloading... " + (total / 1024) + " KB");
                            }
                            if (prev.Length > 0 && temp.Length == 0 && Finish(ref cur, ref curPath, prev, folder)) files++;
                        }
                    }
                    catch (Exception ex)
                    {
                        parseError = ex.Message;
                        Log.Write("Download: " + ex.Message);
                    }
                    received = stream.Received;
                }
            }
            finally
            {
                if (cur != null)
                {
                    cur.Dispose();
                    Log.Write("Download incomplete, temporary file: " + curPath);
                }
            }
            if (cancel) { SetStatus("Cancelled."); return; }

            bool keepRaw = received > 0 && files == 0 && total == 0;
            if (!keepRaw) { try { File.Delete(rawPath); } catch { } }

            string msg;
            if (reason != null) msg = reason;
            else if (files == 0 && curPath == null) msg = "No file was produced. " + type + ", received " + received + " bytes.";
            else msg = files > 0 ? "Finished: " + files + " files, " + (total / 1024) + " KB -> " + folder : "Download not finished.";
            if (curPath != null) msg += " Temporary file (incomplete): " + curPath;
            if (parseError != null) msg += " Error: " + parseError;
            if (keepRaw) msg += "\nRespon asli NVR disimpan: " + rawPath;
            Log.Write("Download: " + msg);
            SetStatus(msg);
        }

        public void Shutdown()
        {
            Cancel();
        }
    }
}
