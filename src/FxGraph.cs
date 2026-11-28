using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace RedTune
{
    // 29.11 (the user: «сделаем 1 и 2, и с эквалайзера уберём его, так как они уже отдельные … и для среза низких частот
    // тоже добавим визуализацию»): the picture of a microphone effect that is set by a slider or two, not by points —
    // the de-esser and the low cut. It shows what the sliders mean and what the effect does (29.11, the user: «го
    // добавим в срезе низа управление с графики»: the low cut's point is dragged left and right for the frequency, the
    // wheel over the picture turns its slope, a press of the wheel puts both back; the de-esser's picture only shows):
    // the spectrum of what plays (grey, as in the other pictures), and
    //   the low cut: its curve (the filter's own formula: a Butterworth high-pass of 12..48 dB/oct), what lies above
    //     the curve shaded: that much is taken off;
    //   the de-esser: its band between two dashed lines, and hanging from the top what it takes off right now, in the
    //     shape the crossovers give it (all of the cut inside the band, fading over the edges).
    class FxGraph : Painted
    {
        public enum Kind { LowCut, DeEss }
        readonly Kind kind;
        public SoundParams P = SoundParams.Start();
        public double Rate = 48000;
        public bool Dim;
        float[] spec; bool specOn;
        float cutDb;            // the de-esser: what it takes off now, dB <= 0
        bool demo;
        public event EventHandler Changed;      // the low cut's frequency or slope set in the picture (written into P)
        bool drag, hotKnob; int wheelAcc;
        PointF Knob { get { return new PointF(X(P.LowCutHz), Y(3.01)); } }      // where the curve is 3 dB down: the frequency itself
        bool OnKnob(Point m) { var k = Knob; float d = Theme.S(16); return (k.X - m.X) * (k.X - m.X) + (k.Y - m.Y) * (k.Y - m.Y) < d * d; }
        // painted at once, as the equalizer's (EqGraph.Fire): a fast mouse leaves Windows no pause to paint in
        void Fire() { Invalidate(); var h = Changed; if (h != null) h(this, EventArgs.Empty); Update(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (kind != Kind.LowCut || Dim) return;
            if (e.Button == MouseButtons.Left && (OnKnob(e.Location) || Plot.Contains(e.Location))) { drag = true; SetHz(e.X); }
            else if (e.Button == MouseButtons.Middle) { P.LowCutHz = 80; P.LowCutSlope = 2; Fire(); }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (kind != Kind.LowCut) return;
            if (drag) { SetHz(e.X); return; }
            bool h = !Dim && OnKnob(e.Location);
            if (h != hotKnob) { hotKnob = h; Cursor = h ? Cursors.SizeWE : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = false; }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hotKnob) { hotKnob = false; Cursor = Cursors.Default; Invalidate(); } }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (kind != Kind.LowCut || Dim || !Plot.Contains(e.Location)) { base.OnMouseWheel(e); return; }
            var he = e as HandledMouseEventArgs; if (he != null) he.Handled = true;      // the page does not scroll under it
            int n = Theme.WheelNotches(ref wheelAcc, e.Delta); if (n == 0) return;
            int was = P.LowCutSlope; P.LowCutSlope = Math.Max(1, Math.Min(4, was + Math.Sign(n)));
            if (P.LowCutSlope != was) Fire();
        }
        void SetHz(int x)
        {
            double f = FreqAt(x); f = Math.Round(f / 5) * 5; f = Math.Max(20, Math.Min(400, f));
            if (Math.Abs(f - P.LowCutHz) < 0.5) return;
            P.LowCutHz = (float)f; Fire();
        }

        public FxGraph(Kind kind) { this.kind = kind; BackColor = Theme.Window; Height = Theme.S(186); }

        double MinF { get { return kind == Kind.LowCut ? 20 : 500; } }
        const double MaxF = 20000;
        float Span { get { return kind == Kind.LowCut ? 48 : 18; } }       // dB from the top of the plot to its bottom
        Rectangle Plot { get { return new Rectangle(Theme.S(46), Theme.S(14), Math.Max(10, Width - Theme.S(46) - Theme.S(18)), Height - Theme.S(64)); } }
        Rectangle LiveArea { get { return Rectangle.Inflate(Plot, 1, 1); } }
        float X(double f) { var r = Plot; return (float)(r.X + r.Width * Math.Log(Math.Max(MinF, Math.Min(MaxF, f)) / MinF) / Math.Log(MaxF / MinF)); }
        double FreqAt(float x) { var r = Plot; return MinF * Math.Pow(MaxF / MinF, Math.Max(0, Math.Min(1, (x - r.X) / (double)r.Width))); }
        float Y(double down) { var r = Plot; return (float)(r.Y + r.Height * Math.Max(0, Math.Min(Span, down)) / Span); }    // down: dB under the top

        // the low cut's level at f, dB (<= 0): n sections of a Butterworth high-pass, as the effect makes it
        public static double LowCutDb(double f, double hz, int slope)
        {
            int n = Math.Max(1, Math.Min(4, slope)); if (f < 1) f = 1;
            return -10 * Math.Log10(1 + Math.Pow(hz / f, 4.0 * n));
        }
        // how much of the de-esser's cut reaches f (0..1): the band between its two crossovers (Linkwitz-Riley, 24 dB/oct)
        public static double DeEssShare(double f, double lo, double hi)
        {
            double a = Math.Pow(f / lo, 4), w = a / (1 + a);
            if (hi < 19999) w *= 1 / (1 + Math.Pow(f / hi, 4));
            return w;
        }

        // a moment of the sound: the spectrum of what plays (dB per bin of AudioFx.Spectrum, null = nothing) and, for the
        // de-esser, what it takes off now (dB <= 0)
        public void Feed(double[] db, float cutNow)
        {
            if (!demo) cutDb = cutNow;
            if (db == null) { bool was = specOn; specOn = false; if (was || !demo) LiveInvalidate(LiveArea); return; }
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

        // for the off-screen render: the de-esser shown at work
        public void Demo() { demo = true; cutDb = -6; Invalidate(); }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Invalidate(); }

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

            using (var pen = new Pen(Theme.Border))
            using (var zeroPen = new Pen(Theme.BorderStrong))
            {
                int step = kind == Kind.LowCut ? 12 : 6;
                for (int db = 0; db <= Span; db += step)
                {
                    float y = Y(db);
                    g.DrawLine(db == 0 ? zeroPen : pen, r.X, y, r.Right, y);
                    Theme.Text1(g, (db > 0 ? "−" : "") + db, Theme.Small, new Rectangle(0, (int)y - Theme.S(10), r.X - Theme.S(8), Theme.S(20)), Theme.Muted, TextFormatFlags.Right);
                }
                foreach (var f in new[] { 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 })
                {
                    if (f < MinF) continue;
                    float x = X(f);
                    g.DrawLine(pen, x, r.Y, x, r.Bottom);
                    Theme.Text1(g, f >= 1000 ? f / 1000 + "k" : f.ToString(), Theme.Small, new Rectangle((int)x - Theme.S(30), r.Bottom + Theme.S(4), Theme.S(60), Theme.S(18)), Theme.Muted, TextFormatFlags.HorizontalCenter);
                }
            }

            var clip = g.Clip; g.SetClip(r);
            if (specOn && spec != null && spec.Length == r.Width)
            {
                var pts = new List<PointF> { new PointF(r.X, r.Bottom) };
                for (int px = 0; px < spec.Length; px += 2) pts.Add(new PointF(r.X + px, r.Bottom - r.Height * Math.Max(0f, Math.Min(1f, (spec[px] + 84f) / 84f))));
                pts.Add(new PointF(r.Right, r.Bottom));
                using (var b = new SolidBrush(Color.FromArgb(34, Theme.Text))) g.FillPolygon(b, pts.ToArray());
            }
            int steps = Math.Max(40, r.Width / 2);
            if (kind == Kind.LowCut)
            {
                // the curve, and above it what is taken off
                var curve = new PointF[steps + 1];
                for (int i = 0; i <= steps; i++) { double f = MinF * Math.Pow(MaxF / MinF, i / (double)steps); curve[i] = new PointF(X(f), Y(-LowCutDb(f, P.LowCutHz, P.LowCutSlope))); }
                using (var path = new GraphicsPath())
                {
                    path.AddLines(curve);
                    path.AddLine(curve[steps], new PointF(r.Right, r.Y)); path.AddLine(new PointF(r.Right, r.Y), new PointF(r.X, r.Y)); path.CloseFigure();
                    using (var b = new SolidBrush(Color.FromArgb(Dim ? 16 : 44, line))) g.FillPath(b, path);
                }
                using (var pen = new Pen(line, Theme.S(2)) { LineJoin = LineJoin.Round }) g.DrawLines(pen, curve);
                // the frequency itself: a dashed line and its number
                float fx = X(P.LowCutHz);
                using (var pen = new Pen(Color.FromArgb(Dim ? 50 : 110, Theme.Text), Theme.S(1)) { DashStyle = DashStyle.Dash }) g.DrawLine(pen, fx, r.Y, fx, r.Bottom);
                Theme.Text1(g, Math.Round(P.LowCutHz).ToString(CultureInfo.InvariantCulture) + " " + L.T("Гц") + " · " + (12 * Math.Max(1, Math.Min(4, P.LowCutSlope))) + " " + L.T("дБ/окт"), Theme.Small,
                    new Rectangle((int)fx + Theme.S(6), r.Bottom - Theme.S(22), Theme.S(140), Theme.S(18)), Dim ? Theme.Muted : Theme.Text2);
                // the point that is dragged
                g.Clip = clip;
                { var k = Knob; bool h = hotKnob || drag; Theme.GlassKnob(g, k.X, k.Y, Theme.S(h ? 19 : 16), 1f, h ? Theme.AccentHover : line, Theme.S(4.5f), Dim); }
                g.SetClip(r);
            }
            else
            {
                double lo = P.DeEssHz, hi = P.DeEssHz2;
                float a = X(lo), b = X(Math.Min(MaxF, hi));
                using (var fill = new SolidBrush(Color.FromArgb(Dim ? 10 : 22, Theme.Text))) g.FillRectangle(fill, a, r.Y, Math.Max(1, b - a), r.Height);
                using (var pen = new Pen(Color.FromArgb(Dim ? 40 : 100, Theme.Text), Theme.S(1)) { DashStyle = DashStyle.Dash })
                { g.DrawLine(pen, a, r.Y, a, r.Bottom); if (hi < 19999) g.DrawLine(pen, b, r.Y, b, r.Bottom); }
                // what it takes off now, in the crossovers' shape
                if (!Dim && cutDb < -0.2f)
                {
                    double keep = Math.Pow(10, cutDb / 20.0);
                    var top = new List<PointF> { new PointF(r.X, r.Y) };
                    for (int i = 0; i <= steps; i++)
                    {
                        double f = MinF * Math.Pow(MaxF / MinF, i / (double)steps), w = DeEssShare(f, lo, hi);
                        top.Add(new PointF(X(f), Y(-20 * Math.Log10(Math.Max(1e-3, 1 - w * (1 - keep))))));
                    }
                    top.Add(new PointF(r.Right, r.Y));
                    using (var br = new SolidBrush(Color.FromArgb(110, Theme.Warning))) g.FillPolygon(br, top.ToArray());
                    using (var pen = new Pen(Theme.Warning, Theme.S(1.2f)) { LineJoin = LineJoin.Round }) g.DrawLines(pen, top.ToArray());
                }
            }
            g.Clip = clip;
            Theme.Text1(g, kind == Kind.LowCut ? "Точку тяни влево-вправо — частота, колесо — крутизна. Всё, что выше кривой, срезается"
                                               : "Между пунктирами — полоса, где он ищет шипящие. Сверху — сколько снимает сейчас",
                Theme.Small, new Rectangle(r.X, r.Bottom + Theme.S(24), r.Width, Theme.S(20)), Theme.Text2);
        }
    }
}
