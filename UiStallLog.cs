using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace IproNvrTool
{
    /// <summary>Mencatat ke log setiap pesan Windows di thread UI yang diproses lebih dari ~300 ms (paint, timer, perintah BeginInvoke, klik),
    /// lengkap dengan jenis kontrol dan jumlah pesan lain yang sedang menunggu. Untuk mencari penyebab aplikasi terasa hang.</summary>
    public sealed class UiStallLog : IMessageFilter
    {
        const int ThresholdMs = 300;
        static UiStallLog inst;
        long lastTick; string lastDesc; bool idle = true;
        int logged; long window;

        public static void Install()
        {
            if (inst != null) return;
            inst = new UiStallLog();
            Application.AddMessageFilter(inst);
            Application.Idle += delegate { inst.OnIdle(); };
            Log.Write("UI stall log on: messages on the UI thread slower than " + ThresholdMs + " ms are logged as 'UI slow'.");
        }

        // antrian pesan kosong = pesan terakhir selesai sekarang
        void OnIdle()
        {
            if (!idle && lastDesc != null)
            {
                long d = Environment.TickCount - lastTick;
                if (d >= ThresholdMs) Report(d, lastDesc);
            }
            idle = true;
        }

        public bool PreFilterMessage(ref Message m)
        {
            long now = Environment.TickCount;
            if (!idle && lastDesc != null)
            {
                long d = now - lastTick;
                if (d >= ThresholdMs) Report(d, lastDesc);
            }
            idle = false;
            lastTick = now;
            lastDesc = Describe(m);
            return false;
        }

        static string Describe(Message m)
        {
            string ctl = "";
            try
            {
                Control c = Control.FromHandle(m.HWnd);
                if (c != null) ctl = c.GetType().Name + (string.IsNullOrEmpty(c.Name) ? "" : "#" + c.Name) + (c.Parent != null ? " in " + c.Parent.GetType().Name : "");
            }
            catch { }
            string name;
            switch (m.Msg)
            {
                case 0x000F: name = "WM_PAINT"; break;
                case 0x0113: name = "WM_TIMER"; break;
                case 0x0201: name = "WM_LBUTTONDOWN"; break;
                case 0x0202: name = "WM_LBUTTONUP"; break;
                case 0x0100: name = "WM_KEYDOWN"; break;
                case 0x0200: name = "WM_MOUSEMOVE"; break;
                case 0x0005: name = "WM_SIZE"; break;
                default: name = "0x" + m.Msg.ToString("X"); break;
            }
            if (m.Msg >= 0xC000) name += " (registered, e.g. BeginInvoke)";
            if (m.Msg == 0x0113) name += " id=" + m.WParam;
            return name + (ctl.Length > 0 ? " on " + ctl : " (no control: timer/hidden window)");
        }

        void Report(long ms, string desc)
        {
            // paling banyak 40 baris per menit agar log tidak penuh
            long w = Environment.TickCount / 60000;
            if (w != window) { window = w; logged = 0; }
            if (logged++ >= 40) return;
            try { Log.Write("UI slow: " + ms + " ms - " + desc); } catch { }
        }
    }
}
