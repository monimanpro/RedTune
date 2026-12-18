using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RedTune
{
    // How many bytes went in and out through the network adapter the internet goes through (the one Windows would
    // send a packet to a public address by: with a VPN on that is the VPN's adapter, so nothing is counted twice).
    // Through .NET's own classes: the adapter is found by the local address Windows picks for a public one (a
    // datagram socket is only pointed there, nothing is sent), and looked for again every few seconds.
    static class NetSpeed
    {
        static System.Net.NetworkInformation.NetworkInterface best; static uint bestIndex; static int foundAt; static bool looked;

        static System.Net.NetworkInformation.NetworkInterface Find(out uint index)
        {
            index = 0;
            System.Net.IPAddress local;
            using (var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
            {
                s.Connect(new System.Net.IPAddress(new byte[] { 8, 8, 8, 8 }), 53); // no way out: an exception — no internet
                local = ((System.Net.IPEndPoint)s.LocalEndPoint).Address;
            }
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                var p = ni.GetIPProperties();
                if (!p.UnicastAddresses.Any(a => a.Address.Equals(local))) continue;
                try { index = (uint)p.GetIPv4Properties().Index; } catch { index = 1; }
                return ni;
            }
            return null;
        }

        public static bool Read(out uint index, out ulong rx, out ulong tx)
        {
            index = 0; rx = tx = 0;
            try
            {
                int now = Environment.TickCount;
                if (!looked || unchecked(now - foundAt) > 5000 || best == null && unchecked(now - foundAt) > 2000) { looked = true; foundAt = now; try { best = Find(out bestIndex); } catch { best = null; } }
                if (best == null) return false;
                var st = best.GetIPv4Statistics(); // read anew at every call
                index = bestIndex; rx = (ulong)st.BytesReceived; tx = (ulong)st.BytesSent;
                return true;
            }
            catch { best = null; return false; }
        }

        // bytes a second since the reading before; NaN until there are two readings of one adapter
        public sealed class Rate
        {
            uint index; ulong rx, tx; double atSec; bool have;
            public double Down = double.NaN, Up = double.NaN;

            public void Update()
            {
                uint i; ulong r, t;
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (!Read(out i, out r, out t)) { have = false; Down = Up = double.NaN; return; }
                Feed(i, r, t, now / (double)System.Diagnostics.Stopwatch.Frequency);
            }

            public void Feed(uint i, ulong r, ulong t, double seconds)
            {
                bool same = have && i == index && r >= rx && t >= tx;
                if (same && seconds <= atSec + 0.05) return; // the same moment again
                // another adapter (Wi-Fi to cable), or its counters began anew: this reading is only the new start
                if (same) { double dt = seconds - atSec; Down = (r - rx) / dt; Up = (t - tx) / dt; }
                else Down = Up = double.NaN;
                index = i; rx = r; tx = t; atSec = seconds; have = true;
            }
        }
    }

    // 18.12 (the user: «возможность отображения в панели задач температуру цпу, гпу, нагруженность, скорость загрузки
    // и передачи интернета, чтобы в настройках можно было настроить их отображение как в оверлее»): a small strip of
    // readings in Windows' taskbar, left of the icons by the clock. It is a window of ours placed inside the
    // taskbar's own window (the way such monitors are made): it hides with the taskbar, stays under full-screen
    // programs, and nothing has to keep it on top. Only its letters are solid, clicks go through to the taskbar.
    // Which readings it shows is picked in Settings like the overlay's values. The window lives on a thread of its
    // own that does nothing but draw it: a window inside another program's window ties the two threads' input
    // together, and the main window's thread is sometimes busy for a moment.
    static class TaskbarBar
    {
        public class Item { public string Key, Name, Sub; public Func<bool> Fits; }
        const string GpuAwake = "Пока показывается, дискретная видеокарта не засыпает";
        public static readonly Item[] Items =
        {
            new Item { Key = "ct", Name = "Процессор: температура", Fits = () => true },
            new Item { Key = "cl", Name = "Процессор: загрузка", Fits = () => true },
            // the card's temperature comes from Lenovo's firmware where there is one (no question to the card itself)
            new Item { Key = "gt", Name = "Видеокарта: температура", Sub = Hw.Features ? null : GpuAwake, Fits = () => Hw.Nvidia },
            new Item { Key = "gl", Name = "Видеокарта: загрузка", Sub = GpuAwake, Fits = () => Hw.Nvidia },
            new Item { Key = "nd", Name = "Интернет: скорость загрузки", Fits = () => true },
            new Item { Key = "nu", Name = "Интернет: скорость отдачи", Fits = () => true },
        };
        public const string DefaultItems = "ct,cl,gt,gl,nd,nu";

        public static bool Has(Settings s, string key) { return (s.TaskbarItems ?? DefaultItems).Split(',').Contains(key); }

        public static void SetItem(Settings s, string key, bool on)
        {
            var have = new HashSet<string>((s.TaskbarItems ?? DefaultItems).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            if (on) have.Add(key); else have.Remove(key);
            s.TaskbarItems = string.Join(",", Items.Select(i => i.Key).Where(have.Contains)); // kept in the order of the list
            Store.SaveSettings(s);
            Apply();
        }

        static Settings settings;
        static SynchronizationContext ui;
        static Bar bar;
        static readonly object gate = new object();

        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);

        public static void Init(Settings s)
        {
            settings = s;
            Application.ApplicationExit += (o, e) => { var u = ui; var b = bar; if (u != null && b != null) try { u.Send(_ => b.Close(), null); } catch { } };
            Apply();
        }

        // the switch or the list of values changed
        public static void Apply()
        {
            if (settings == null) return;
            if (settings.TaskbarOn)
                lock (gate)
                {
                    if (ui == null)
                    {
                        var ready = new ManualResetEvent(false);
                        var t = new Thread(() =>
                        {
                            // real pixels: the taskbar's window is one of real pixels on every monitor
                            try { SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch { }
                            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                            ui = SynchronizationContext.Current;
                            bar = new Bar(settings);
                            ready.Set();
                            Application.Run();
                        }) { IsBackground = true, Name = "taskbar" };
                        t.SetApartmentState(ApartmentState.STA);
                        t.Start();
                        ready.WaitOne(3000);
                    }
                }
            var c = ui; var w = bar;
            if (c != null && w != null) c.Post(_ => { try { w.Wake(); } catch (Exception ex) { Store.Log("панель задач: " + ex.Message); } }, null);
        }

        // ---------- the picture ----------
        // NaN or a negative number = not known
        public class Vals
        {
            public int CpuTemp = -1, GpuTemp = -1, GpuLoad = -1;
            public double CpuLoad = double.NaN, Down = double.NaN, Up = double.NaN;
            public bool Gpu;
        }

        // 1023 → «1 КБ/с», 1.5 million → «1,4 МБ/с»: kilobytes whole, megabytes with a tenth up to a hundred
        public static string Speed(double bytesPerSec, bool en)
        {
            if (double.IsNaN(bytesPerSec) || bytesPerSec < 0) return "—";
            double kb = bytesPerSec / 1024;
            if (kb < 999.5) return Math.Round(kb).ToString("0") + (en ? " KB/s" : " КБ/с");
            double mb = kb / 1024;
            var num = en ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo("ru-RU");
            return (mb < 99.95 ? mb.ToString("0.0", num) : Math.Round(mb).ToString("0")) + (en ? " MB/s" : " МБ/с");
        }

        // one reading on the strip: its text, its colour, the widest texts it can have, «|» between them (its place is
        // that wide, the text stands at the right end of it: the strip does not change its width with every number)
        sealed class Cell { public string Text, Widest; public Color Color; public float W; }

        // The strip: rows of cells in blocks. In a taskbar tall enough for two lines the processor stands over the
        // graphics card and the upload over the download, cells of one kind under each other; in a low one
        // everything goes in one line. h: the taskbar's height in pixels, k: its monitor's scaling.
        public static Bitmap Render(Vals v, Func<string, bool> on, int h, float k, bool light, bool en)
        {
            Color label = light ? Color.FromArgb(0x5a, 0x5a, 0x5a) : Color.FromArgb(0xb4, 0xb4, 0xb4), value = light ? Color.FromArgb(0x12, 0x12, 0x12) : Color.White,
                hot = light ? Color.FromArgb(0xc4, 0x56, 0x00) : Color.FromArgb(0xff, 0xa2, 0x40);
            Func<string, Color, string, Cell> cell = (t, c, widest) => new Cell { Text = t, Color = c, Widest = widest ?? t };
            var sys = new List<Cell[]>(); // a row: name, temperature, load (null: that value is not shown)
            if (on("ct") || on("cl"))
                sys.Add(new[] { cell("CPU", label, null), !on("ct") ? null : cell(v.CpuTemp > 0 ? v.CpuTemp + "°" : "—", v.CpuTemp >= 90 ? hot : value, "100°"),
                    !on("cl") ? null : cell(double.IsNaN(v.CpuLoad) ? "—" : Math.Round(Math.Max(0, Math.Min(100, v.CpuLoad))).ToString("0") + "%", value, "100%") });
            if (v.Gpu && (on("gt") || on("gl")))
                sys.Add(new[] { cell("GPU", label, null), !on("gt") ? null : cell(v.GpuTemp > 0 ? v.GpuTemp + "°" : "—", v.GpuTemp >= 85 ? hot : value, "100°"),
                    !on("gl") ? null : cell(v.GpuLoad >= 0 ? Math.Min(100, v.GpuLoad) + "%" : "—", value, "100%") });
            string widestSpeed = en ? "999 KB/s|99.9 MB/s|999 MB/s" : "999 КБ/с|99,9 МБ/с|999 МБ/с";
            var net = new List<Cell[]>(); // a row: the arrow, the speed
            if (on("nu")) net.Add(new[] { cell("↑", label, null), cell(Speed(v.Up, en), value, widestSpeed) });
            if (on("nd")) net.Add(new[] { cell("↓", label, null), cell(Speed(v.Down, en), value, widestSpeed) });
            if (sys.Count == 0 && net.Count == 0) return null;

            float px = (float)Math.Round(12 * k);
            using (var font = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var fmt = StringFormat.GenericTypographic;
                int lineH;
                using (var probe = new Bitmap(1, 1))
                using (var g = Graphics.FromImage(probe))
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    lineH = (int)Math.Ceiling(font.GetHeight(g));
                    foreach (var row in sys.Concat(net)) foreach (var c in row) if (c != null) c.W = c.Widest.Split('|').Concat(new[] { c.Text }).Max(t => g.MeasureString(t, font, 10000, fmt).Width);
                }
                bool two = h >= 2 * lineH + (int)Math.Round(2 * k);
                // the blocks: in two lines the system's rows are one block and the network's another; in one line every row is a block
                var blocks = new List<List<Cell[]>>();
                if (two) { if (sys.Count > 0) blocks.Add(sys); if (net.Count > 0) blocks.Add(net); }
                else { foreach (var r in sys) blocks.Add(new List<Cell[]> { r }); foreach (var r in Enumerable.Reverse(net)) blocks.Add(new List<Cell[]> { r }); } // in a line: download, then upload
                int pad = (int)Math.Round(6 * k), gap = (int)Math.Round(5 * k), between = (int)Math.Round(14 * k);
                // a block's columns: each as wide as its widest cell
                var cols = blocks.Select(b => Enumerable.Range(0, b[0].Length).Select(i => b.Max(r => r[i] != null ? r[i].W : 0f)).ToArray()).ToArray();
                Func<float[], float> width = c => { float t = 0; int n = 0; foreach (var w in c) if (w > 0) { t += w; n++; } return t + Math.Max(0, n - 1) * gap; };
                int W = 2 * pad + (int)Math.Ceiling(cols.Sum(c => width(c)) + (blocks.Count - 1) * between);
                var bmp = new Bitmap(Math.Max(1, W), Math.Max(1, h), PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    float x0 = pad;
                    for (int b = 0; b < blocks.Count; b++)
                    {
                        int rows = blocks[b].Count;
                        float y = (h - rows * lineH) / 2f - lineH * 0.04f; // the font keeps more room under its letters than over them
                        foreach (var row in blocks[b])
                        {
                            float x = x0;
                            for (int i = 0; i < row.Length; i++)
                            {
                                if (cols[b][i] <= 0) continue;
                                var c = row[i];
                                if (c != null)
                                {
                                    float tw = g.MeasureString(c.Text, font, 10000, fmt).Width;
                                    using (var br = new SolidBrush(c.Color)) g.DrawString(c.Text, font, br, i == 0 ? x : x + cols[b][i] - tw, y, fmt); // names from the left, numbers to the right
                                }
                                x += cols[b][i] + gap;
                            }
                            y += lineH;
                        }
                        x0 += width(cols[b]) + between;
                    }
                }
                return bmp;
            }
        }

        // Windows' own choice of a light or a dark taskbar
        public static bool LightTaskbar()
        {
            try { return Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) ?? 0) == 1; }
            catch { return false; }
        }

        // --taskbar-png <out.png> [--items a,b] [--h 40] [--scale 1.5] [--light]: the strip with made-up numbers on a
        // taskbar-coloured band (a check; the live one is a window inside the taskbar)
        public static void RenderTo(string file, string items, int h, float k, bool light, bool en)
        {
            var v = new Vals { CpuTemp = 67, CpuLoad = 8.4, Gpu = true, GpuTemp = 52, GpuLoad = 31, Down = 3.42e6, Up = 87e3 };
            var keys = (items ?? DefaultItems).Split(',');
            using (var strip = Render(v, key => keys.Contains(key), h, k, light, en))
            using (var pic = new Bitmap((strip != null ? strip.Width : 10) + 40, h))
            {
                using (var g = Graphics.FromImage(pic))
                {
                    g.Clear(light ? Color.FromArgb(0xee, 0xee, 0xee) : Color.FromArgb(0x1c, 0x1c, 0x1c));
                    if (strip != null) g.DrawImage(strip, 20, 0);
                }
                pic.Save(file, ImageFormat.Png);
            }
        }

        // --taskbar-check <file>: the speeds as text, the speed from two readings, the adapter's counters against
        // .NET's own, a strip that keeps its width; nothing is shown
        public static string Check()
        {
            var sb = new StringBuilder();
            Action<bool, string> line = (ok, what) => sb.AppendLine((ok ? "ok   " : "FAIL ") + what);
            line(Speed(0, false) == "0 КБ/с" && Speed(1023, false) == "1 КБ/с" && Speed(87e3, false) == "85 КБ/с" && Speed(999.4 * 1024, false) == "999 КБ/с", "kilobytes: " + Speed(87e3, false) + ", " + Speed(999.4 * 1024, false));
            line(Speed(999.6 * 1024, false) == "1,0 МБ/с" && Speed(3.42e6, false) == "3,3 МБ/с" && Speed(99.9 * 1048576, false) == "99,9 МБ/с" && Speed(250 * 1048576.0, false) == "250 МБ/с", "megabytes: " + Speed(3.42e6, false) + ", " + Speed(250 * 1048576.0, false));
            line(Speed(3.42e6, true) == "3.3 MB/s" && Speed(87e3, true) == "85 KB/s" && Speed(double.NaN, true) == "—", "the other languages: " + Speed(3.42e6, true) + ", " + Speed(87e3, true) + ", unknown «—»");

            var r = new NetSpeed.Rate();
            r.Feed(7, 1000000, 500000, 10.0);
            line(double.IsNaN(r.Down) && double.IsNaN(r.Up), "one reading: no speed yet");
            r.Feed(7, 1000000 + 2048000, 500000 + 102400, 11.0);
            line(Math.Abs(r.Down - 2048000) < 1 && Math.Abs(r.Up - 102400) < 1, "a second later: down " + Speed(r.Down, false) + ", up " + Speed(r.Up, false));
            r.Feed(7, 1000000 + 2048000 + 512000, 500000 + 102400, 11.5);
            line(Math.Abs(r.Down - 1024000) < 1 && r.Up == 0, "half a second later: down " + Speed(r.Down, false) + ", up " + Speed(r.Up, false));
            r.Feed(9, 50, 50, 12.5);
            line(double.IsNaN(r.Down), "another adapter: no jump, the speed starts anew");
            r.Feed(9, 1024 * 100 + 50, 50, 13.5);
            line(Math.Abs(r.Down - 102400) < 1, "and counts from there: " + Speed(r.Down, false));
            r.Feed(9, 10, 10, 14.5);
            line(double.IsNaN(r.Down), "counters that went back (the adapter was switched off and on): starts anew");

            try
            {
                uint idx, idx2; ulong rx, tx, rx2, tx2;
                if (!NetSpeed.Read(out idx, out rx, out tx)) sb.AppendLine("     no way to the internet here: the adapter's counters not read");
                else
                {
                    System.Threading.Thread.Sleep(300);
                    bool again = NetSpeed.Read(out idx2, out rx2, out tx2);
                    line(again && idx2 == idx && rx2 >= rx && tx2 >= tx && rx > 0, "the adapter of the internet (index " + idx + "): received " + rx + " then " + rx2 + ", sent " + tx + " then " + tx2);
                }
            }
            catch (Exception ex) { line(false, "the adapter's counters: " + ex.Message); }

            Func<string, bool> all = key => true;
            foreach (var hk in new[] { Tuple.Create(40, 1f), Tuple.Create(48, 1f), Tuple.Create(72, 1.5f), Tuple.Create(30, 1f) })
            {
                var a = new Vals { CpuTemp = 5, CpuLoad = 0, Gpu = true, GpuTemp = 9, GpuLoad = 0, Down = 0, Up = 0 };
                var b = new Vals { CpuTemp = 100, CpuLoad = 100, Gpu = true, GpuTemp = 100, GpuLoad = 100, Down = 99.9 * 1048576, Up = 999 * 1024 };
                var c = new Vals { Gpu = true };
                using (var pa = Render(a, all, hk.Item1, hk.Item2, false, false)) using (var pb = Render(b, all, hk.Item1, hk.Item2, false, false)) using (var pc = Render(c, all, hk.Item1, hk.Item2, false, false))
                    line(pa.Width == pb.Width && pa.Width == pc.Width && pa.Height == hk.Item1, "a taskbar " + hk.Item1 + " px tall at " + hk.Item2 * 100 + " %: the strip is " + pa.Width + " / " + pb.Width + " / " + pc.Width + " px wide with small, large and unknown numbers");
            }
            using (var p1 = Render(new Vals { Gpu = true }, all, 40, 1f, false, false)) using (var p2 = Render(new Vals { Gpu = true }, key => key == "ct", 40, 1f, false, false)) using (var p3 = Render(new Vals { Gpu = false }, all, 40, 1f, false, false))
            {
                line(p2.Width < p1.Width / 2, "one value picked: " + p2.Width + " px instead of " + p1.Width);
                line(p3.Width <= p1.Width && p3.Width > p1.Width - 6, "no NVIDIA card: its row is gone, the columns stay (" + p3.Width + " px)");
            }
            line(Render(new Vals(), key => false, 40, 1f, false, false) == null, "nothing picked: no strip");
            var s = new Settings();
            line(Has(s, "ct") && Has(s, "nd") && Items.All(i => Has(s, i.Key)), "a new install has every value picked (the strip itself is off)");
            return sb.ToString();
        }

        // ---------- the window in the taskbar ----------
        sealed class Bar : NativeWindow
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
            [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
            [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
            [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
            [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
            [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
            [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
            [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
            [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
            [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref Size psize, IntPtr hdcSrc, ref Point pprSrc, int crKey, ref Blend pblend, int flags);
            [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
            [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
            [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
            [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
            [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
            struct RECT { public int L, T, R, B; }

            readonly Settings s;
            readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
            Sensors sensors;
            readonly NetSpeed.Rate net = new NetSpeed.Rate();
            volatile bool reading;
            volatile Vals vals = new Vals();
            string shownKey = "", said = "";

            public Bar(Settings s) { this.s = s; timer.Tick += (o, e) => Tick(); }

            public void Wake() { shownKey = ""; if (s.TaskbarOn) { timer.Start(); Tick(); } else Close(); }

            public void Close() { timer.Stop(); shownKey = ""; if (Handle != IntPtr.Zero) try { DestroyHandle(); } catch { } }

            void Say(string what) { if (what == said) return; said = what; Store.Log("панель задач: " + what); }

            void Tick()
            {
                if (!s.TaskbarOn) { Close(); return; }
                try { Poll(); Draw(); }
                catch (Exception ex) { Say("показатели не нарисовались: " + ex.Message); }
            }

            // the sensors once a second, off this thread. The graphics card is asked itself (NVIDIA's driver, which
            // keeps a discrete card from sleeping) only for a value that has no other source
            void Poll()
            {
                if (reading) return;
                reading = true;
                bool wantGpuTemp = Hw.Nvidia && Has(s, "gt"), wantGpuLoad = Hw.Nvidia && Has(s, "gl"), wantNet = Has(s, "nd") || Has(s, "nu");
                bool wantCpu = Has(s, "ct") || Has(s, "cl");
                Task.Run(() =>
                {
                    try
                    {
                        var v = new Vals { Gpu = Hw.Nvidia };
                        if (wantCpu || wantGpuTemp || wantGpuLoad)
                        {
                            if (sensors == null) sensors = new Sensors { SkipRam = true, SkipFans = true };
                            bool card = wantGpuLoad || wantGpuTemp && !Hw.Features;
                            if (!card) { sensors.Gpu.Ok = false; sensors.Gpu.TempC = 0; } // not asked now: an old answer of the card does not stand for a fresh one
                            sensors.Update(card);
                            var c = sensors.Cpu; var g = sensors.Gpu;
                            v.CpuTemp = c.TempC; v.CpuLoad = c.LoadPct;
                            v.GpuTemp = g.TempC > 0 && (g.Ok || Hw.Features) ? (int)g.TempC : -1;
                            v.GpuLoad = g.Ok ? (int)g.LoadPct : -1;
                        }
                        if (wantNet) { net.Update(); v.Down = net.Down; v.Up = net.Up; }
                        vals = v;
                    }
                    catch { }
                    finally { reading = false; }
                });
            }

            void Draw()
            {
                IntPtr tb = FindWindow("Shell_TrayWnd", null);
                if (tb == IntPtr.Zero) { Say("панели задач Windows нет (Shell_TrayWnd не найден)"); return; } // Explorer is restarting: next second
                // Explorer started anew: the taskbar is another window, ours went with the old one
                if (Handle != IntPtr.Zero && (!IsWindow(Handle) || GetParent(Handle) != tb)) { try { DestroyHandle(); } catch { } shownKey = ""; }
                RECT tr, cr;
                if (!GetWindowRect(tb, out tr) || !GetClientRect(tb, out cr)) return;
                int w = cr.R - cr.L, h = cr.B - cr.T;
                if (h > w || h < 16) { if (Handle != IntPtr.Zero) ShowWindow(Handle, 0); Say("панель задач стоит вертикально: показатели на ней не показываются"); return; }
                // the icons by the clock: the strip ends where they begin
                int right = w;
                IntPtr tray = FindWindowEx(tb, IntPtr.Zero, "TrayNotifyWnd", null);
                RECT nr;
                if (tray != IntPtr.Zero && IsWindowVisible(tray) && GetWindowRect(tray, out nr) && nr.L > tr.L && nr.L < tr.R) right = nr.L - tr.L;
                float k = 1f;
                try { uint dpi = GetDpiForWindow(tb); if (dpi >= 96) k = dpi / 96f; } catch { }
                bool light = LightTaskbar(), en = L.En;
                var v = vals;
                string items = s.TaskbarItems ?? DefaultItems;
                string key = items + "|" + v.CpuTemp + "|" + (double.IsNaN(v.CpuLoad) ? "" : Math.Round(v.CpuLoad).ToString()) + "|" + v.GpuTemp + "|" + v.GpuLoad + "|" + Speed(v.Down, en) + "|" + Speed(v.Up, en)
                    + "|" + w + "x" + h + "|" + right + "|" + k + "|" + light + "|" + tb;
                if (key == shownKey && Handle != IntPtr.Zero) return; // nothing changed: the picture stays
                using (var bmp = Render(v, x => Has(s, x), h, k, light, en))
                {
                    if (bmp == null) { if (Handle != IntPtr.Zero) ShowWindow(Handle, 0); shownKey = key; return; } // every value is switched off
                    int x = Math.Max(0, right - bmp.Width - (int)Math.Round(4 * k));
                    if (Handle == IntPtr.Zero)
                    {
                        // a child of the taskbar's window; layered (its picture has its own transparency), lets the mouse
                        // through, never takes the keyboard, tells its parent nothing; disabled: a click on it is the taskbar's
                        CreateHandle(new CreateParams { Caption = "Red Tune — показатели", Parent = tb, X = x, Y = 0, Width = bmp.Width, Height = h, Style = unchecked((int)0x40000000) | 0x08000000, ExStyle = 0x80000 | 0x20 | 0x08000000 | 0x4 });
                        Say("показатели показаны (" + items + "), панель " + w + "×" + h + ", масштаб " + Math.Round(k * 100) + " %");
                    }
                    Push(bmp);
                    SetWindowPos(Handle, IntPtr.Zero, x, 0, bmp.Width, h, 0x0010 | 0x0040); // on top of the taskbar's own parts; NOACTIVATE, SHOWWINDOW
                }
                shownKey = key;
            }

            void Push(Bitmap pic)
            {
                IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hbmp = IntPtr.Zero, old = IntPtr.Zero;
                try
                {
                    hbmp = pic.GetHbitmap(Color.FromArgb(0));
                    old = SelectObject(mem, hbmp);
                    var size = pic.Size; var src = Point.Empty;
                    var blend = new Blend { Op = 0, Flags = 0, Alpha = 255, Format = 1 }; // AC_SRC_OVER, AC_SRC_ALPHA
                    if (!UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref blend, 2)) Say("Windows не приняла картинку показателей (ошибка " + Marshal.GetLastWin32Error() + ")");
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, screen);
                    if (hbmp != IntPtr.Zero) { SelectObject(mem, old); DeleteObject(hbmp); }
                    DeleteDC(mem);
                }
            }
        }
    }
}
