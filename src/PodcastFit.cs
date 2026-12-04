using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RedTune
{
    // 28.11 (the user: «сделать пресет для микрофона ноута … чтобы получить эффект подкаста», then «мб этот пресет
    // подойдёт и для других ноутов?»): the microphone preset «Подкаст» for any microphone and voice. Its chain is fixed
    // (the own network: noise, room, tone; the low cut; the gate; a plain equalizer whose pre-gain brings the voice to one
    // level; the de-esser; a second compressor that levels the voice; the main compressor with the tape's colour; the
    // limiter at -1 dB — the microphone's order of 29.11, see native\apo\rtdsp.h), and the numbers that depend on how
    // loud this microphone gives this voice are worked out from
    // a short measuring take («Под мой голос» on the page): 2.5 s of silence, then 8 s of speech, heard through the
    // effect itself while it runs MeasureSettings (the network alone and the low cut), from its own meters.
    // The formulas were found on the user's laptop take and tried on 30 other voices through microphones the network
    // never heard, at levels 38 dB apart: -15.8 LUFS on average, 0.6 apart; the user's take with its level moved from
    // -18 to +20 dB comes out within 0.6 dB (RedTune-devtools\denoiser\fitproto.py holds the same formulas over the
    // effect's test chain: change both together).
    static class PodcastFit
    {
        // 30.11 (the user: «чтобы он делал уже актуальную звуковую сборку»): the chain as it was tuned on his Volt microphone
        // and liked — no «Тембр», the room at 70 %, the tube colour at 40 %, a softer gate, the ceiling at -1.5 dB, the low cut
        // at 70 Hz, and the equalizer fitted to the voice from the same take (FitEq) instead of the laptop's fixed one
        public const string Net = "dn=1 dns=100 dnm=2 dr=1 drs=70 drm=1 tn=0 tns=100";
        // what the effect runs while the voice is measured: its output is the voice after the network, without the hum
        public const string MeasureSettings = "eq=0 comp=0 lim=0 gate=0 c2=0 " + Net + " " + LowCut;
        const double Level = -34, After2 = -23.5;   // where the pre-gain puts the typical speech, and where the second compressor leaves it
        public const double QuietSec = 2.5, TalkSec = 8.0;
        // 28.11 evening (the user: «удалим пресеты, которые есть в микрофоне, и создай новый под актуальные настройки,
        // как для подкаста под мой ноут и его микрофон»): the fixed part made anew on the chain as it stands (the low
        // cut ahead of everything, the resonance suppressor that takes single lines) over two takes of the laptop's
        // microphone, a quiet room and one with the fans (D:\RedTune-denoiser\own\chain30): the low cut at 100 Hz
        // 36 dB/oct, the suppressor at half depth and full sharpness (it moves the long-time spectrum by under 1 dB),
        // and an equalizer that brings the voice to the studio voices' with the compressors off: the boom at 125 Hz
        // down, the hole at 200-250 filled, 330 down, 950 up, the hiss of 6-10 kHz down, nothing above 16 kHz.
        // Measured through it: -15.7 / -15.4 LUFS, peaks -4.3 dB, the microphone 8 dB quieter / louder -17.0 / -14.5;
        // 30 other voices -15.9 on average, 0.5 apart.
        const string LowCut = "lc=1 lchz=100 lcs=3";       // while measuring: the hum out before the meters
        const string PresetCut = "lc=1 lchz=75 lcs=3";     // in the preset: lower, the voice keeps its body (05.12: 75 as in «текст»)
        // 03.12: Soothe's factory values; 05.12: selectivity 0 and the curve of «текст» (+12 at 5 and 8 kHz)
        const string Reso = "rs=1 rsdp=3 rssp=4.6 rssel=0 rsa=10 rsr=120 rsp=4,450,0,0.7,2 rsp=1,1000,0,1,1 rsp=1,2500,0,1,1 rsp=1,5000,12,1,1 rsp=1,8000,12,1,1 rsp=5,12000,0,0.7,2";
        // the built-in preset: the user's laptop at arm's length (the main compressor reads -53 / -52 dB in the speech
        // of the two takes), its microphone's volume in Windows at 0 dB: at 100 % Windows adds +20 dB AFTER the effect,
        // where the limiter cannot hold them («Под мой голос» takes that out of the gain, the page offers «0 дБ»)
        public static string Nominal { get { return Settings(-53, -98, 0, null); } }

        public class Heard
        {
            public bool Ok;
            public double Floor, Top, Speech, After;   // dB: the silence's peaks, the speech's loud peaks, its typical level; what is added after the effect
            public string Text;                        // the settings, as sound.txt keeps them
            public double[] Eq;                        // the equalizer's gains fitted to the voice (EqHz), or null
        }

        static string R(double v) { return (Math.Round(v * 2) / 2).ToString("0.#", CultureInfo.InvariantCulture); }
        // whole dB where the page has a slider in whole dB (the main compressor's threshold and gain, the gate's threshold)
        static string R0(double v) { return Math.Round(v).ToString("0", CultureInfo.InvariantCulture); }
        static double Clamp(double v, double lo, double hi) { return Math.Max(lo, Math.Min(hi, v)); }

        // speech: the level the main compressor reads in typical speech after the network and the low cut (dB);
        // floor: the peaks the silence leaves there (dB); after: dB something adds after the effect (Windows'
        // own microphone volume on some devices), taken out of the gain
        public static string Settings(double speech, double floor, double after, double[] eq)
        {
            // the gate reads the microphone itself (after the network and the low cut): 20 dB under the typical speech
            // and above what the pauses leave; a floor too close to the speech gets a shallow gate instead of one
            // that cuts into words
            double need = floor + 6, gthr; int grange;
            if (need > speech - 13) { gthr = speech - 13; grange = -10; } else { gthr = Math.Max(speech - 20, need); grange = -12; } // 30.11: -12 (was -18): a little of the room stays in the pauses
            gthr = Clamp(gthr, -90, 0);
            // the pre-gain brings the typical speech to one level, so everything after it is the same for any microphone
            double pre = Clamp(Level - speech, -24, 24), s2 = speech + pre;
            // the second compressor: its threshold 8 dB under the typical speech, as deep as the effect lets it
            double c2thr = Clamp(s2 - 8, -60, -20);
            double gr = Math.Max(0, 6.3 - 0.667 * Math.Max(0, c2thr - (s2 - 8)));   // what it takes off the typical speech
            double c2mk = Clamp(After2 - s2 + gr, -12, 24);
            double n = s2 - gr + c2mk;                        // the typical speech after it: After2 when nothing ran into its limits
            double thr = Clamp(n - 3, -60, 0);
            double mk = Clamp(18 + (After2 - n) - after, -12, 24);
            return "eq=1 comp=1 lim=1 ceil=-1.5 pre=" + R(pre) + " thr=" + R0(thr) + " ratio=3.5 att=5 rel=80 knee=6 mk=" + R0(mk) + " cch=0 cauto=0 ctype=0 camt=40 "   // 05.12: no colour, as «текст»
                + "gate=1 gthr=" + R0(gthr) + " grange=" + grange + " grel=250 " + Net + " ds=0 dshz=4500 dsthr=-6 dsrange=-10 dshz2=11000 "   // 05.12: the de-esser as «текст» keeps it (off)
                + "c2=1 c2thr=" + R(c2thr) + " c2ratio=3 c2att=10 c2rel=150 c2knee=10 c2mk=" + R(c2mk) + " c2mix=100 c2ch=2 " + PresetCut + " " + Reso + " "
                + EqText(eq ?? DefaultEq);
        }

        // ---------- 30.11, step 2: the equalizer fitted to the voice ----------
        // The take's long-time spectrum (thirds of an octave, the speech only, through the measuring chain: the network and
        // the low cut) against a target: the 46 studio male voices' average with the user's taste laid over it broad (his
        // liked Volt preset over the studio voices, smoothed over about an octave twice: less boom, a little 250 Hz, more
        // air) — no one voice's formants, so it corrects the microphone, not the person. Gains at fixed places solved by
        // damped least squares through the effect's own curve (AudioFx.Response). The same in
        // RedTune-devtools\denoiser\eqfitproto.py (eqfit-target.npy): change both together. Measured there: the Volt take
        // 2.8 → 0.5 dB off the target (it gives back the liked equalizer within ~1 dB), the laptop 3.0 → 1.2, the laptop
        // with the fans' hum 3.5 → 0.8 (rms 125 Hz..10 kHz, smoothed); badly coloured bench microphones 11 → 7, held by the limits.
        public static readonly double[] Thirds = { 80, 100, 125, 160, 200, 250, 315, 400, 500, 630, 800, 1000, 1250, 1600, 2000, 2500, 3150, 4000, 5000, 6300, 8000, 10000, 12500, 16000 };
        // 05.12 (the user: «пресет текст вроде бы норм, можно ли сделать, чтобы при записи через измеритель получить такой
        // же звук»): the taste is now his «Подкаст Volt (текст)» — what its equalizer makes of his read take
        // (D:\RedTune-denoiser\own\read-0312) over the studio voices, smoothed over about an octave twice. On that take
        // the fit gives back «текст»'s tone within 0.9 dB rms (2.7 at worst: its narrow 350 Hz cut is a formant, not
        // taste); less boom and body, +6..+8.5 dB from 3 kHz up against the 30.11 target
        static readonly double[] Target = { -27.92, -13.72, -7.08, -4.15, 1.99, 2.10, 3.08, 5.14, 5.31, 2.07, -3.26, -4.13, -2.12, -1.75, -1.88, 0.26, 3.22, 4.81, 9.09, 10.05, 9.56, 7.81, 6.40, 4.25 };
        static readonly double[] Weight = { 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.6, 0.4, 0.2 };
        // one broad band at the bottom: two narrow ones there fought each other on 8 s of speech and flipped sign; held
        // harder at the bottom too. On 8 s pieces of the takes (the page's way: 4096-sample windows at its ticks) the
        // fitted curve stays within 3 dB of the full-minute fit on the median, 5 dB at worst (mostly the top shelf: the
        // sibilants of a short take)
        public static readonly int[] EqHz = { 140, 250, 350, 500, 800, 1300, 2200, 3600, 6000, 9000 };
        static readonly int[] EqKind = { 1, 1, 1, 1, 1, 1, 1, 1, 1, 3 };
        static readonly double[] EqQ = { 1.2, 2.0, 2.5, 2.0, 1.6, 1.6, 1.5, 1.4, 1.5, 0.7 };
        static readonly double[] EqLo = { -10, -10, -10, -10, -10, -10, -10, -10, -10, -6 };
        static readonly double[] EqHi = { 5, 5, 5, 5, 5, 5, 5, 5, 5, 14 };   // 05.12: the shelf up to +14, as «текст» has it
        static readonly double[] Ridge = { 0.25, 0.15, 0.1, 0.08, 0.06, 0.06, 0.06, 0.06, 0.08, 0.1 };
        // the built-in preset (no take): the taste on an average microphone, mild
        static readonly double[] DefaultEq = { -3, 0, -1, 0, 0, 0, 0, 0, 1.5, 5 };

        static string EqText(double[] g, bool exact = false)
        {
            var sb = new System.Text.StringBuilder("b=1,42,0,1 b=5,18000,0,0.7"); // 12 points as the page keeps them
            for (int i = 0; i < EqHz.Length; i++)
                sb.Append(" b=").Append(EqKind[i]).Append(',').Append(EqHz[i]).Append(',').Append(exact ? g[i].ToString("0.###", CultureInfo.InvariantCulture) : R(g[i])).Append(',').Append(EqQ[i].ToString("0.#", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        // the curve of these bands at the thirds, dB, by the effect's own formulas
        static double[] Curve(double[] g)
        {
            var p = SoundParams.Parse("eq=1 pre=0 " + EqText(g, true).Replace("b=5,18000,0,0.7", "b=1,18000,0,0.7"));
            var r = new double[Thirds.Length];
            for (int k = 0; k < Thirds.Length; k++) r[k] = AudioFx.Response(p, Thirds[k], 48000);
            return r;
        }

        static double[] Smooth(double[] x)
        {
            double[] w = { 1, 2, 3, 2, 1 }; var r = new double[x.Length];
            for (int i = 0; i < x.Length; i++)
            {
                double s = 0, n = 0;
                for (int j = -2; j <= 2; j++) { int k = Math.Max(0, Math.Min(x.Length - 1, i + j)); s += w[j + 2] * x[k]; n += w[j + 2]; }
                r[i] = s / n;
            }
            return r;
        }

        // heard: the voice's spectrum at Thirds (dB, any level); the gains for EqHz
        public static double[] FitEq(double[] heard)
        {
            if (heard == null || heard.Length != Thirds.Length || heard.Any(v => double.IsNaN(v) || double.IsInfinity(v))) return null;
            // level out over 300 Hz .. 3 kHz, as the target is
            double mid = Enumerable.Range(0, Thirds.Length).Where(k => Thirds[k] >= 300 && Thirds[k] <= 3000).Average(k => heard[k]);
            var want = Smooth(Enumerable.Range(0, Thirds.Length).Select(k => Target[k] - (heard[k] - mid)).ToArray()).Select(v => Clamp(v, -14, 12)).ToArray();
            int n = EqHz.Length, m = Thirds.Length;
            var g = new double[n];
            for (int it = 0; it < 12; it++)
            {
                var r = Curve(g);
                var J = new double[m, n];
                for (int j = 0; j < n; j++)
                {
                    var d = (double[])g.Clone(); d[j] += 0.25;
                    var rj = Curve(d);
                    for (int k = 0; k < m; k++) J[k, j] = (rj[k] - r[k]) / 0.25 * Math.Sqrt(Weight[k]);
                }
                // (JᵀJ + λI) δ = Jᵀe − λg
                var A = new double[n, n]; var b = new double[n];
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++) { double s = 0; for (int k = 0; k < m; k++) s += J[k, i] * J[k, j]; A[i, j] = s + (i == j ? Ridge[i] : 0); }
                    double t = 0; for (int k = 0; k < m; k++) t += J[k, i] * (want[k] - r[k]) * Math.Sqrt(Weight[k]);
                    b[i] = t - Ridge[i] * g[i];
                }
                var delta = Solve(A, b);
                if (delta == null) break;
                for (int i = 0; i < n; i++) g[i] = Clamp(g[i] + delta[i], EqLo[i], EqHi[i]);
            }
            return g.Select(v => Math.Round(v * 2) / 2).ToArray();
        }

        static double[] Solve(double[,] a, double[] b)
        {
            int n = b.Length; var m = (double[,])a.Clone(); var x = (double[])b.Clone();
            for (int c = 0; c < n; c++)
            {
                int p = c; for (int r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[p, c])) p = r;
                if (Math.Abs(m[p, c]) < 1e-12) return null;
                if (p != c) { for (int k = 0; k < n; k++) { var t = m[c, k]; m[c, k] = m[p, k]; m[p, k] = t; } var tt = x[c]; x[c] = x[p]; x[p] = tt; }
                for (int r = c + 1; r < n; r++) { double f = m[r, c] / m[c, c]; for (int k = c; k < n; k++) m[r, k] -= f * m[c, k]; x[r] -= f * x[c]; }
            }
            for (int c = n - 1; c >= 0; c--) { double s = x[c]; for (int k = c + 1; k < n; k++) s -= m[c, k] * x[k]; x[c] = s / m[c, c]; }
            return x;
        }

        // the long-time spectrum from the measuring take's pieces: power per FFT bin (dB re full scale, as AudioFx.Spectrum
        // gives them) of the moments of speech, rate of the device → dB at Thirds
        public static double[] ThirdsOf(IList<double[]> spectra, double rate)
        {
            if (spectra.Count < 10 || rate < 8000) return null;
            int bins = spectra[0].Length; double hz = rate / (2.0 * bins);
            var p = new double[bins];
            foreach (var s in spectra) for (int i = 0; i < bins && i < s.Length; i++) p[i] += Math.Pow(10, s[i] / 10);
            var r = new double[Thirds.Length];
            for (int k = 0; k < Thirds.Length; k++)
            {
                double lo = Thirds[k] / Math.Pow(2, 1 / 6.0), hi = Thirds[k] * Math.Pow(2, 1 / 6.0), sum = 0;
                for (int i = 1; i < bins; i++) { double f = i * hz; if (f >= lo && f < hi) sum += p[i]; }
                r[k] = 10 * Math.Log10(Math.Max(1e-20, sum / spectra.Count));
            }
            return r;
        }

        // --eq-fit-check <file>: the fit on the measuring takes of eqfitproto.py (Volt, laptop, laptop with hum) against its gains
        public static string EqCheck()
        {
            var sb = new System.Text.StringBuilder();
            Action<bool, string> line = (ok, t) => sb.AppendLine((ok ? "ok    " : "FAIL  ") + t);
            var takes = new[]
            {
                // 05.12: the prototype's gains on the «текст» target
                Tuple.Create("Volt", new[] { -30.50, -10.12, 9.17, 12.57, 6.89, 3.60, 12.34, 10.08, 7.32, 0.12, -3.96, -5.69, -4.98, -5.89, -6.28, -3.07, -2.06, -4.94, -1.84, -2.48, -1.16, -2.24, -9.05, -10.52 }, new double[] { -9.5, -3, -2.5, -1.5, 1, 2, 2, 4.5, 5, 13 }),
                Tuple.Create("laptop", new[] { -20.99, -0.04, 14.33, 2.23, -5.10, -2.90, 5.32, 3.31, 7.32, 7.19, -7.14, -8.25, -0.13, -2.10, -3.99, -1.53, -0.95, -4.69, -1.35, -1.76, -3.20, -5.92, -8.94, -9.93 }, new double[] { -9, 5, 0.5, -1.5, 0.5, 0.5, -0.5, 4.5, 5, 13 }),
                Tuple.Create("laptop + hum", new[] { -20.89, -2.89, 13.77, 5.35, 3.51, -0.79, 8.94, 11.70, 6.32, 3.48, -1.82, -5.66, -3.02, -3.47, -7.98, -8.48, -7.59, -8.75, -4.78, -2.50, -1.32, -5.02, -10.70, -6.85 }, new double[] { -10, 1, -1.5, -2, -0.5, 0, 3.5, 5, 5, 12.5 }),
            };
            foreach (var t in takes)
            {
                var g = FitEq(t.Item2);
                double worst = g == null ? 99 : g.Zip(t.Item3, (a, b) => Math.Abs(a - b)).Max();
                line(worst <= 1.5, t.Item1 + ": " + (g == null ? "no fit" : string.Join(" ", g.Select(v => v.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)))) + " (prototype " + string.Join(" ", t.Item3.Select(v => v.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture))) + "; worst " + worst.ToString("0.0", CultureInfo.InvariantCulture) + " dB)");
            }
            line(FitEq(new double[3]) == null, "a spectrum of the wrong length gives no fit");
            var flat = Enumerable.Range(0, Thirds.Length).Select(k => Target[k]).ToArray();
            var gf = FitEq(flat);
            line(gf != null && gf.All(v => Math.Abs(v) <= 1.5), "a voice already at the target gets an almost flat equalizer: " + (gf == null ? "-" : string.Join(" ", gf)));
            line(Nominal.Contains("drs=70") && Nominal.Contains("tn=0") && Nominal.Contains("ctype=0 camt=40") && Nominal.Contains("ceil=-1.5") && Nominal.Contains("lchz=75") && Nominal.Contains(" ds=0 ") && Nominal.Contains("rssel=0") && Nominal.Contains("rsp=1,8000,12,1,1"), "the built-in «Подкаст» has the fixed part of «текст»");
            return sb.ToString();
        }

        static double Pct(IEnumerable<double> v, double p)
        {
            var s = v.OrderBy(x => x).ToArray(); if (s.Length == 0) return -140;
            double at = p / 100.0 * (s.Length - 1); int i = (int)Math.Floor(at), j = Math.Min(s.Length - 1, i + 1);
            return s[i] + (s[j] - s[i]) * (at - i);
        }

        // silOut: the effect's output peaks in the silence (dB); spOut, spLv: its output peaks and the level its main
        // compressor reads in the speech; spHeard: the peaks of what Windows hands to programs at the same moments (or
        // null: not known); volumeDb: the microphone's volume in Windows (NaN: not known)
        // thirds: the voice's long-time spectrum over the speech of the take (Thirds, dB; null: not measured — the default tone)
        public static Heard Fit(IList<double> silOut, IList<double> spOut, IList<double> spLv, IList<double> spHeard, double volumeDb, double[] thirds = null)
        {
            var h = new Heard();
            if (silOut.Count < 5 || spOut.Count < 20 || spLv.Count != spOut.Count) return h;
            h.Floor = Pct(silOut, 50); h.Top = Pct(spOut, 95);
            if (h.Top - h.Floor < 12 || h.Top < -85) return h;      // no voice over the silence
            var busy = Enumerable.Range(0, spOut.Count).Where(i => spOut[i] > h.Top - 25).ToArray();
            h.Speech = Pct(busy.Select(i => spLv[i]), 50);
            if (spHeard != null && spHeard.Count == spOut.Count)
            {
                // what a program gets against what the effect puts out, over the same moments of speech; the two meters
                // fall at their own pace, so a few dB mean nothing, and Windows' own number is taken when it fits
                double d = Pct(busy.Select(i => spHeard[i] - spOut[i]), 50);
                if (Math.Abs(d) >= 4) h.After = !double.IsNaN(volumeDb) && Math.Abs(d - volumeDb) < 4 ? volumeDb : Math.Round(d);
            }
            h.Eq = thirds != null ? FitEq(thirds) : null;
            h.Text = Settings(h.Speech, h.Floor, h.After, h.Eq); h.Ok = true;
            return h;
        }

        // --podcast-fit <tsv> <file>: the formulas over a measuring take run through RedTune-devtools\denoiser\cpp\out\
        // chain.exe (its meters every 10 ms: every third line is taken, as the page polls), a check against fitproto.py
        public static string Check(string tsv)
        {
            var lines = System.IO.File.ReadAllLines(tsv); var head = lines[0].Split('\t').ToList();
            int ct = head.IndexOf("t"), co = head.IndexOf("out"), cl = head.IndexOf("lv");
            var sil = new List<double>(); var so = new List<double>(); var sl = new List<double>();
            for (int i = 1; i < lines.Length; i += 3)
            {
                var x = lines[i].Split('\t'); if (x.Length <= Math.Max(co, cl)) continue;
                double t = double.Parse(x[ct], CultureInfo.InvariantCulture), o = double.Parse(x[co], CultureInfo.InvariantCulture), l = double.Parse(x[cl], CultureInfo.InvariantCulture);
                if (t > 0.8 && t < QuietSec - 0.2) sil.Add(o); else if (t > QuietSec + 0.3) { so.Add(o); sl.Add(l); }
            }
            var h = Fit(sil, so, sl, null, double.NaN);
            Func<double, string> f = v => v.ToString("0.0", CultureInfo.InvariantCulture);
            return "ok " + h.Ok + ", floor " + f(h.Floor) + ", top " + f(h.Top) + ", speech " + f(h.Speech) + "\r\n" + (h.Text ?? "") + "\r\nnominal: " + Nominal + "\r\n";
        }
    }
}
