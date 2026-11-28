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
        public const string Net = "dn=1 dns=100 dnm=2 dr=1 drs=100 drm=1 tn=1 tns=100";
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
        const string LowCut = "lc=1 lchz=100 lcs=3";
        const string Reso = "rs=1 rsd=50 rss=100 rsa=10 rsr=120";
        const string Tone = "b=1,42,0,1 b=1,84,0,1 b=1,125,-8,3.5 b=1,235,4.5,2 b=1,330,-3.5,2 b=1,600,0,1 b=1,950,2.5,1.2 b=1,1800,0,1 b=1,3300,0,0.8 b=1,5300,0,1 b=1,8500,-5,1 b=5,16000,0,0.7";
        // the built-in preset: the user's laptop at arm's length (the main compressor reads -53 / -52 dB in the speech
        // of the two takes), its microphone's volume in Windows at 0 dB: at 100 % Windows adds +20 dB AFTER the effect,
        // where the limiter cannot hold them («Под мой голос» takes that out of the gain, the page offers «0 дБ»)
        public static string Nominal { get { return Settings(-53, -98, 0); } }

        public class Heard
        {
            public bool Ok;
            public double Floor, Top, Speech, After;   // dB: the silence's peaks, the speech's loud peaks, its typical level; what is added after the effect
            public string Text;                        // the settings, as sound.txt keeps them
        }

        static string R(double v) { return (Math.Round(v * 2) / 2).ToString("0.#", CultureInfo.InvariantCulture); }
        // whole dB where the page has a slider in whole dB (the main compressor's threshold and gain, the gate's threshold)
        static string R0(double v) { return Math.Round(v).ToString("0", CultureInfo.InvariantCulture); }
        static double Clamp(double v, double lo, double hi) { return Math.Max(lo, Math.Min(hi, v)); }

        // speech: the level the main compressor reads in typical speech after the network and the low cut (dB);
        // floor: the peaks the silence leaves there (dB); after: dB something adds after the effect (Windows'
        // own microphone volume on some devices), taken out of the gain
        public static string Settings(double speech, double floor, double after)
        {
            // the gate reads the microphone itself (after the network and the low cut): 20 dB under the typical speech
            // and above what the pauses leave; a floor too close to the speech gets a shallow gate instead of one
            // that cuts into words
            double need = floor + 6, gthr; int grange;
            if (need > speech - 13) { gthr = speech - 13; grange = -10; } else { gthr = Math.Max(speech - 20, need); grange = -18; }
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
            return "eq=1 comp=1 lim=1 ceil=-1 pre=" + R(pre) + " thr=" + R0(thr) + " ratio=3.5 att=5 rel=80 knee=6 mk=" + R0(mk) + " cch=0 cauto=0 ctype=3 camt=30 "
                + "gate=1 gthr=" + R0(gthr) + " grange=" + grange + " grel=250 " + Net + " ds=1 dshz=5500 dsthr=-7 dsrange=-8 dshz2=11000 "
                + "c2=1 c2thr=" + R(c2thr) + " c2ratio=3 c2att=10 c2rel=150 c2knee=10 c2mk=" + R(c2mk) + " c2mix=100 c2ch=2 " + LowCut + " " + Reso + " "
                + Tone;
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
        public static Heard Fit(IList<double> silOut, IList<double> spOut, IList<double> spLv, IList<double> spHeard, double volumeDb)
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
            h.Text = Settings(h.Speech, h.Floor, h.After); h.Ok = true;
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
