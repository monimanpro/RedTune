using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace RedTune
{
    // 28.11 (the user: «динамический подавитель спектральных резонансов … настраивать как эквалайзер»): the picture of
    // the resonance suppressor («Звук → Микрофон → Резонансы»; the effect's side is native\apo\rtreso.h). A curve over a
    // frequency axis with six points, handled like the equalizer's: a point is dragged (frequency, and how much sooner
    // and deeper resonances are caught there), the wheel over it changes its width (a cut's or a shelf's slope), a right
    // click picks its kind, a press of the wheel puts it back. Beyond a cut nothing is touched: that part is shaded.
    // (A point pulled up makes the part that works at once cut sooner and deeper; the learned part only notices a
    // lasting peak sooner and still takes off no more than really stands out: see rtreso.h.)
    // From the top hangs what is being cut right now (on the same scale: a line of the grid is 6 dB), the learned part
    // of it as a line. Behind, the spectrum of what the microphone gives. Right of the plot two dials: attack, release.
    class ResoGraph : Painted
    {
        public SoundParams P = SoundParams.Start();
        public double Rate = 48000;
        public bool Dim;
        public event EventHandler Changed;
        const double MinF = 100, MaxF = 20000;
        const float Range = 18, GainMax = 12;   // 03.12: Soothe's bands go ±12 dB
        enum Part { None, Attack, Release }
        int hot = -1, drag = -1; bool armed; Part hotPart, dragPart; int dragY; float dragFrom; int wheelAcc;
        float[] spec; bool specOn;
        bool demo;              // the off-screen render's made-up cut stays (Demo)
        float[] cut;            // point by point (SoundMeters.RsCut, at SoundMeters.RsBinHz: a log scale), dB >= 0; null: nothing to show

        public ResoGraph() { BackColor = Theme.Window; Height = Theme.S(250); }

        Rectangle Plot { get { return new Rectangle(Theme.S(46), Theme.S(14), Math.Max(10, Width - Theme.S(46) - Theme.S(86)), Height - Theme.S(72)); } }
        Rectangle LiveArea { get { return Rectangle.Inflate(Plot, 1, 1); } }
        int DialX { get { return Plot.Right + Theme.S(44); } }
        int DialY(Part p) { return Plot.Y + Theme.S(p == Part.Attack ? 40 : 124); }

        float X(double f) { var r = Plot; return (float)(r.X + r.Width * Math.Log(f / MinF) / Math.Log(MaxF / MinF)); }
        double FreqAt(float x) { var r = Plot; return MinF * Math.Pow(MaxF / MinF, Math.Max(0, Math.Min(1, (x - r.X) / (double)r.Width))); }
        float Y(double db) { var r = Plot; return (float)(r.Y + r.Height * (0.5 - Math.Max(-Range - 2, Math.Min(Range + 2, db)) / (2 * Range))); }
        double DbAt(float y) { var r = Plot; return (0.5 - (y - r.Y) / (double)r.Height) * 2 * Range; }
        float CutY(double db) { var r = Plot; return (float)(r.Y + r.Height * Math.Max(0, Math.Min(2 * Range, db)) / (2 * Range)); }
        PointF Knob(int i) { var b = P.ResoPts[i]; return new PointF(X(b.Freq), Y(b.HasGain ? b.Gain : 0)); }
        static double RoundHz(double f) { return f < 1000 ? Math.Round(f / 5) * 5 : f < 10000 ? Math.Round(f / 50) * 50 : Math.Round(f / 500) * 500; }
        static string Gain(double g) { return (g > 0.04 ? "+" : g < -0.04 ? "−" : "") + Math.Abs(g).ToString("0.0", CultureInfo.InvariantCulture) + " " + L.T("дБ"); }

        int Hit(Point m)
        {
            int best = -1; float bd = Theme.S(15) * Theme.S(15);
            for (int i = 0; i < P.ResoPts.Count; i++) { var k = Knob(i); float d = (k.X - m.X) * (k.X - m.X) + (k.Y - m.Y) * (k.Y - m.Y); if (d < bd) { bd = d; best = i; } }
            return best;
        }
        Part HitDial(Point m)
        {
            if (Math.Abs(m.X - DialX) > Theme.S(26)) return Part.None;
            return Math.Abs(m.Y - DialY(Part.Attack)) <= Theme.S(24) ? Part.Attack : Math.Abs(m.Y - DialY(Part.Release)) <= Theme.S(24) ? Part.Release : Part.None;
        }

        // painted at once, as the equalizer's (EqGraph.Fire): a fast mouse leaves Windows no pause to paint in
        void Fire() { Invalidate(); var h = Changed; if (h != null) h(this, EventArgs.Empty); Update(); }

        static void SetKind(EqBand b, int type)
        {
            b.Type = type; if (!b.HasGain) b.Gain = 0;
            if (b.IsCut) { if (b.Slope < 1) b.Slope = 2; b.Q = 0.7f; } else if (type == 1 && b.Q < 0.3f) b.Q = 1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            armed = true;
            if (Dim) { base.OnMouseDown(e); return; }
            var part = HitDial(e.Location); int h = part == Part.None ? Hit(e.Location) : -1;
            if (e.Button == MouseButtons.Middle)
            {
                // back to where it is at rest
                if (part == Part.Attack) { P.ResoAttack = 10; Fire(); }
                else if (part == Part.Release) { P.ResoRelease = 120; Fire(); }
                else if (h >= 0) { var b = P.ResoPts[h]; var d = SoundParams.ResoStart()[h]; b.Gain = 0; b.Q = b.Type == d.Type ? d.Q : b.IsCut ? 0.7f : 1; Fire(); }
            }
            else if (e.Button == MouseButtons.Left)
            {
                if (part != Part.None) { dragPart = part; dragY = e.Y; dragFrom = part == Part.Attack ? P.ResoAttack : P.ResoRelease; Invalidate(); }
                else drag = h;
            }
            else if (e.Button == MouseButtons.Right && part == Part.None) Menu(h, e.Location);
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { drag = -1; dragPart = Part.None; Invalidate(); base.OnMouseUp(e); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragPart != Part.None)
            {
                double turn = (dragY - e.Y) / (double)Theme.S(160);
                if (dragPart == Part.Attack) P.ResoAttack = (float)Math.Max(0, Math.Min(100, Math.Round(dragFrom + turn * 100)));
                else P.ResoRelease = (float)Math.Max(20, Math.Min(1000, Math.Round(dragFrom * Math.Pow(50, turn) / 10) * 10));
                Fire(); base.OnMouseMove(e); return;
            }
            if (drag >= 0 && drag < P.ResoPts.Count)
            {
                var b = P.ResoPts[drag];
                b.Freq = (float)Math.Max(MinF, Math.Min(MaxF, RoundHz(FreqAt(e.X))));
                if (b.HasGain) { double gdb = Math.Round(DbAt(e.Y) * 2) / 2; if (Math.Abs(gdb) < 0.4) gdb = 0; b.Gain = (float)Math.Max(-GainMax, Math.Min(GainMax, gdb)); }
                Fire(); base.OnMouseMove(e); return;
            }
            var part = Dim ? Part.None : HitDial(e.Location);
            int ht = Dim || part != Part.None ? -1 : Hit(e.Location);
            Cursor = part != Part.None ? Cursors.SizeNS : ht >= 0 ? Cursors.SizeAll : Cursors.Default;
            if (ht != hot || part != hotPart) { hot = ht; hotPart = part; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            armed = false;
            if (drag < 0 && dragPart == Part.None && (hot >= 0 || hotPart != Part.None)) { hot = -1; hotPart = Part.None; Invalidate(); }
            base.OnMouseLeave(e);
        }

        // the wheel works only over a point or a dial and after a click on the picture; otherwise the page scrolls
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            bool dial = hotPart != Part.None, pt = hot >= 0 && hot < P.ResoPts.Count;
            if (!armed || Dim || (!dial && !pt)) { base.OnMouseWheel(e); return; }
            var he = e as HandledMouseEventArgs; if (he != null) he.Handled = true;
            int n = Theme.WheelNotches(ref wheelAcc, e.Delta);
            for (int i = 0; i < Math.Abs(n); i++)
            {
                bool up = n > 0;
                if (hotPart == Part.Attack) P.ResoAttack = Math.Max(0, Math.Min(100, P.ResoAttack + (up ? 1 : -1)));
                else if (hotPart == Part.Release) P.ResoRelease = Math.Max(20, Math.Min(1000, (float)Math.Round(P.ResoRelease / 10) * 10 + (up ? 10 : -10)));
                else
                {
                    var b = P.ResoPts[hot];
                    if (b.Type == 1) b.Q = (float)Math.Max(0.2, Math.Min(12, Math.Round(b.Q * (up ? 1.15 : 1 / 1.15) * 100) / 100));
                    else b.Slope = Math.Max(1, Math.Min(EqBand.MaxSlope, b.Slope + (up ? 1 : -1)));
                }
            }
            if (n != 0) Fire();
        }

        void Menu(int pt, Point at)
        {
            var m = Page.Menu();
            if (pt >= 0)
            {
                var b = P.ResoPts[pt];
                for (int t = 1; t <= 5; t++)
                {
                    int type = t;
                    var it = new ToolStripMenuItem(EqGraph.Kinds[t]) { Checked = b.Type == t };
                    it.Click += (s, e) => { SetKind(b, type); Fire(); };
                    m.Items.Add(it);
                }
                m.Items.Add(new ToolStripSeparator());
                var reset = new ToolStripMenuItem("Сбросить точку"); reset.Click += (s, e) => { var d = SoundParams.ResoStart()[pt]; b.Type = d.Type; b.Gain = 0; b.Q = d.Q; b.Slope = d.Slope; Fire(); }; m.Items.Add(reset);
            }
            else
            {
                var even = new ToolStripMenuItem("Сбросить все точки"); even.Click += (s, e) => { P.ResoPts = SoundParams.ResoStart(); hot = -1; Fire(); }; m.Items.Add(even);
            }
            m.Show(this, at);
        }

        // a moment of the sound: the spectrum of what plays (dB per bin of AudioFx.Spectrum, null = nothing), what is cut
        // now and the learned part of it, by cell
        public void Feed(double[] db, float[] cutNow)
        {
            if (demo) return;
            bool was = specOn || cut != null;
            cut = cutNow;
            if (db == null) { specOn = false; if (was || cut != null) LiveInvalidate(LiveArea); return; }
            var r = Plot; int n = Math.Max(1, r.Width);
            if (spec == null || spec.Length != n) { spec = new float[n]; for (int i = 0; i < n; i++) spec[i] = -120; }
            double binHz = Rate / AudioFx.SpectrumSize;
            for (int px = 0; px < n; px++)
            {
                double f0 = FreqAt(r.X + px - 0.5f), f1 = FreqAt(r.X + px + 0.5f);
                int b0 = (int)Math.Floor(f0 / binHz), b1 = (int)Math.Ceiling(f1 / binHz);
                double v;
                if (b1 - b0 <= 1)
                {
                    double pos = (f0 + f1) / 2 / binHz; int a = Math.Max(1, Math.Min(db.Length - 2, (int)Math.Floor(pos))); double t = Math.Max(0, Math.Min(1, pos - a));
                    v = db[a] + (db[a + 1] - db[a]) * t;
                }
                else { v = -200; for (int b = Math.Max(1, b0); b <= b1 && b < db.Length; b++) if (db[b] > v) v = db[b]; }
                v += 3 * Math.Log((f0 + f1) / 2 / 1000, 2);     // tilted as the equalizer's picture is
                float now = (float)v;
                spec[px] = now > spec[px] ? spec[px] + (now - spec[px]) * 0.6f : spec[px] + (now - spec[px]) * 0.12f;
            }
            specOn = true;
            LiveInvalidate(LiveArea);
        }

        // for the off-screen render: a cut as a voice with a resonance at 2.1 kHz would show
        public void Demo()
        {
            demo = true; cut = new float[SoundParams.ResoBins];
            for (int k = 0; k < cut.Length; k++)
            {
                // narrow cuts here and there, a deeper one at 2.1 kHz
                double f = SoundMeters.RsBinHz(k), x = (f - 2100) / 70;
                cut[k] = (float)(7 * Math.Exp(-x * x)) + (float)(f > 500 && f < 9000 && k % 11 == 3 ? 1.5 + 2.5 * Math.Abs(Math.Sin(k * 0.9)) : 0);
            }
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var card = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.Fill(g, card, Theme.S(8), Theme.Card);
            Theme.Stroke(g, card, Theme.S(8), Theme.Border);
            var r = Plot;
            if (r.Width < 20 || r.Height < 20) return;
            Color line = Dim ? Theme.Muted : Theme.Accent;
            var want = e.ClipRectangle;
            bool words = want.X < r.X - Theme.S(4) || want.Bottom > r.Bottom + Theme.S(2) || want.Right > r.Right + Theme.S(4);

            using (var pen = new Pen(Theme.Border))
            using (var zeroPen = new Pen(Theme.BorderStrong))
            {
                for (int db = -(int)Range; db <= Range; db += 6)
                {
                    float y = Y(db);
                    g.DrawLine(db == 0 ? zeroPen : pen, r.X, y, r.Right, y);
                    if (words) Theme.Text1(g, (db > 0 ? "+" : db < 0 ? "−" : "") + Math.Abs(db), Theme.Small, new Rectangle(0, (int)y - Theme.S(10), r.X - Theme.S(8), Theme.S(20)), Theme.Muted, TextFormatFlags.Right);
                }
                foreach (var f in new[] { 100, 200, 500, 1000, 2000, 5000, 10000, 20000 })
                {
                    float x = X(f);
                    g.DrawLine(pen, x, r.Y, x, r.Bottom);
                    if (words) Theme.Text1(g, f >= 1000 ? f / 1000 + "k" : f.ToString(), Theme.Small, new Rectangle((int)x - Theme.S(30), r.Bottom + Theme.S(4), Theme.S(60), Theme.S(18)), Theme.Muted, TextFormatFlags.HorizontalCenter);
                }
            }

            int steps = Math.Max(40, r.Width / 2);
            var curve = new PointF[steps + 1]; var sens = new double[steps + 1];
            for (int i = 0; i <= steps; i++) { double f = MinF * Math.Pow(MaxF / MinF, i / (double)steps); sens[i] = SoundParams.ResoCurve(P.ResoPts, f); curve[i] = new PointF(X(f), Y(sens[i])); }

            var clip = g.Clip; g.SetClip(r);
            if (specOn && spec != null && spec.Length == r.Width)
            {
                var pts = new List<PointF> { new PointF(r.X, r.Bottom) };
                for (int px = 0; px < spec.Length; px += 2) pts.Add(new PointF(r.X + px, r.Bottom - r.Height * Math.Max(0f, Math.Min(1f, (spec[px] + 84f) / 84f))));
                pts.Add(new PointF(r.Right, r.Bottom));
                using (var b = new SolidBrush(Color.FromArgb(34, Theme.Text))) g.FillPolygon(b, pts.ToArray());
            }
            using (var path = new GraphicsPath())
            {
                path.AddLines(curve);
                path.AddLine(curve[steps], new PointF(curve[steps].X, Y(0))); path.AddLine(new PointF(curve[steps].X, Y(0)), new PointF(curve[0].X, Y(0))); path.CloseFigure();
                using (var b = new SolidBrush(Color.FromArgb(Dim ? 14 : 30, line))) g.FillPath(b, path);
            }
            // where the curve is 12 dB down or more nothing is touched: shaded
            using (var shade = new SolidBrush(Color.FromArgb(Dim ? 90 : 150, Theme.Window)))
            {
                int a = -1;
                for (int i = 0; i <= steps + 1; i++)
                {
                    bool off = i <= steps && sens[i] <= -12;
                    if (off && a < 0) a = i;
                    else if (!off && a >= 0) { float x0 = a == 0 ? r.X : curve[a].X, x1 = i > steps ? r.Right : curve[i - 1].X; g.FillRectangle(shade, x0, r.Y, Math.Max(1, x1 - x0), r.Height); a = -1; }
                }
            }
            // what is cut now, hanging from the top: the cut of every bin as the effect applies it (29.11, the user of the
            // picture by cells: «ты не можешь показывать именно то, что убираешь?»), a point per bin joined by lines
            if (!Dim && cut != null)
            {
                var top = new List<PointF> { new PointF(r.X, r.Y) }; bool any = false;
                for (int k = 0; k < cut.Length; k++)
                {
                    double f = SoundMeters.RsBinHz(k); if (f < 80 || f > 20500) continue;
                    top.Add(new PointF(X(f), CutY(cut[k]))); if (cut[k] > 0.15f) any = true;
                }
                top.Add(new PointF(r.Right, r.Y));
                if (any)
                {
                    using (var b = new SolidBrush(Color.FromArgb(110, Theme.Warning))) g.FillPolygon(b, top.ToArray());
                    using (var pen = new Pen(Theme.Warning, Theme.S(1.2f)) { LineJoin = LineJoin.Round }) g.DrawLines(pen, top.ToArray());
                }
            }
            using (var pen = new Pen(line, Theme.S(2)) { LineJoin = LineJoin.Round }) g.DrawLines(pen, curve);
            g.Clip = clip;
            for (int i = 0; i < P.ResoPts.Count; i++)
            {
                var k = Knob(i); bool h = i == hot || i == drag;
                float size = Theme.S(h ? 19 : 16);
                int a = 0, b = curve.Length - 1;
                while (a + 1 < curve.Length && curve[a + 1].X < k.X - size) a++;
                while (b - 1 >= 0 && curve[b - 1].X > k.X + size) b--;
                var piece = new PointF[Math.Max(0, b - a + 1)]; if (piece.Length > 0) Array.Copy(curve, a, piece, 0, piece.Length);
                Theme.GlassKnob(g, k.X, k.Y, size, 1f, h ? Theme.AccentHover : line, Theme.S(4.5f), Dim, 180f, null, -1f, piece);
            }
            if (!words) return;

            // the two dials
            foreach (var part in new[] { Part.Attack, Part.Release })
            {
                bool h = !Dim && (hotPart == part || dragPart == part); int cy = DialY(part);
                float frac = part == Part.Attack ? P.ResoAttack / 100f : (float)(Math.Log(Math.Max(20, P.ResoRelease) / 20.0) / Math.Log(50));
                EqGraph.Dial(g, DialX, cy, frac, Dim ? Theme.Muted : h ? Theme.AccentHover : line, h, Dim, 13f);
                Theme.Text1(g, part == Part.Attack ? "Атака" : "Возврат", Theme.Small, new Rectangle(DialX - Theme.S(40), cy - Theme.S(36), Theme.S(80), Theme.S(18)), Dim ? Theme.Muted : Theme.Text2, TextFormatFlags.HorizontalCenter);
                Theme.Text1(g, ((int)Math.Round(part == Part.Attack ? P.ResoAttack : P.ResoRelease)).ToString(CultureInfo.InvariantCulture) + " " + L.T("мс"), Theme.Small,
                    new Rectangle(DialX - Theme.S(40), cy + Theme.S(17), Theme.S(80), Theme.S(18)), Dim ? Theme.Muted : h ? Theme.Text : Theme.Text2, TextFormatFlags.HorizontalCenter);
            }

            string hint;
            if (Dim) hint = "Подавитель резонансов выключен";
            else if (hotPart == Part.Attack || dragPart == Part.Attack) hint = "Атака: за сколько срез набирает глубину, когда резонанс зазвучал";
            else if (hotPart == Part.Release || dragPart == Part.Release) hint = "Возврат: за сколько срез отпускает, когда резонанс стих";
            else if (hot >= 0 && hot < P.ResoPts.Count)
            {
                var b = P.ResoPts[hot];
                hint = L.T(EqGraph.Kinds[Math.Max(1, Math.Min(5, b.Type))]) + " · " + EqGraph.Hz(b.Freq) + (b.HasGain ? " · " + Gain(b.Gain) : "") + " · "
                    + (b.Type == 1 ? L.T("ширина Q ") + b.Q.ToString("0.##", CultureInfo.InvariantCulture) : EqGraph.SlopeText(b)) + " · " + L.T("колесо меняет ширину, правая кнопка — вид фильтра");
            }
            else hint = "Точка вверх — жмёт там сильнее, вниз — слабее; за срезом ничего не трогается. Сверху — что срезается сейчас";
            Theme.Text1(g, hint, Theme.Small, new Rectangle(r.X, r.Bottom + Theme.S(28), Width - r.X - Theme.S(14), Theme.S(22)), Theme.Text2);
        }
    }
}
