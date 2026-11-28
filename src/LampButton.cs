using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RedTune
{
    // 29.11 (the user, with a picture of «CCD1» from «Кривая»: «свитчеры, где нужно слушать то, что срезано в де-эссере и
    // резонаторе, заменим на кнопки, как в кривых, и также заменим на кнопку "слышать с микрофона"»): one round lamp
    // button (Theme.LensButton, the one the cores' switches of CoreToggles are made of) that stays in when pressed:
    // dark while off, burning red while on, the light fading in and out, the lens going in under the mouse button.
    // It answers as a Toggle does (Checked, Set without the event, CheckedChanged), so it stands in a row in its place.
    // For what is listened to for a while, not for a setting: a lamp says «it is on NOW» louder than a switch.
    class LampButton : Painted
    {
        bool on, held, hot;
        float glow, push;
        public Color Light = Color.FromArgb(0xe2, 0x30, 0x38);
        public event EventHandler CheckedChanged;
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        readonly Timer fade = new Timer { Interval = 15 };

        public LampButton()
        {
            Size = new Size(Theme.S(44), Theme.S(44)); Cursor = Cursors.Hand; BackColor = Theme.Card;
            fade.Tick += (s, e) =>
            {
                // by the time passed, not by the tick: timer messages wait while a picture repaints
                float step = Math.Min(1f, clock.ElapsedMilliseconds / 130f); clock.Restart();
                bool moving = false;
                float want = on ? 1f : hot ? 0.22f : 0f;
                if (Math.Abs(want - glow) > 0.01f) { glow += Math.Sign(want - glow) * Math.Min(step, Math.Abs(want - glow)); moving = true; } else glow = want;
                float pw = held ? 1f : 0f;
                if (Math.Abs(pw - push) > 0.01f) { push += Math.Sign(pw - push) * Math.Min(step * (pw > push ? 2.6f : 1.1f), Math.Abs(pw - push)); moving = true; } else push = pw;
                if (!moving) fade.Stop();
                Invalidate(); Update();
            };
        }

        void Go() { clock.Restart(); fade.Start(); }

        public bool Checked
        {
            get { return on; }
            set { if (value == on) return; on = value; Go(); var h = CheckedChanged; if (h != null) h(this, EventArgs.Empty); }
        }

        // without the event: for loading saved values, no fade
        public void Set(bool value) { if (value == on) return; on = value; glow = on ? 1f : 0f; Invalidate(); }

        protected override void Dispose(bool disposing) { if (disposing) fade.Dispose(); base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Back(g);
            // what stands under the button is the row's own card, with its shine along the top: in a row one line tall the
            // button reaches into that shine, and a flat background showed as a darker square around the lamp. The row
            // paints its piece here itself (the card only: its text does not follow the shift).
            var row = Parent as Row;
            if (row != null && !OnGlass)
            {
                var st = g.Save();
                g.TranslateTransform(-Left, -Top);
                row.PaintCard(g);
                g.Restore(st);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // (a button that cannot be pressed now keeps a faint light when it is on: dark would read as «off»)
            Theme.LensButton(g, Width / 2f, Height / 2f, Theme.S(28), Enabled ? glow : glow * 0.3f, Light, push);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Go(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Go(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            held = true; push = Math.Max(push, 0.75f);   // most of the way in at once, so that a quick click shows too
            Invalidate(); Go();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool was = held; held = false; Go();
            if (was && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location)) Checked = !on;
        }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    }
}
