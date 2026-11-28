using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RedTune
{
    // 28.11 (the user: «сделать пресет для микрофона ноута … чтобы получить эффект подкаста», then «мб этот пресет
    // подойдёт и для других ноутов?»): the microphone preset «Подкаст» for any microphone and voice. Its chain is fixed
    // (the own network: noise, room, tone; a first compressor that levels the voice, with the hum under 100 Hz turned
    // down before the gate; the gate; a plain equalizer; the de-esser; the main compressor with the tape's colour; the
    // limiter at -1 dB), and the numbers that depend on how loud this microphone gives this voice are worked out from
    // a short measuring take («Под мой голос» on the page): 2.5 s of silence, then 8 s of speech, heard through the
    // effect itself while it runs MeasureSettings (the network alone and a low cut), from its own meters.
    // The formulas were found on the user's laptop take and tried on 30 other voices through microphones the network
    // never heard, at levels 38 dB apart: -15.8 LUFS on average, 0.7 apart (RedTune-devtools\denoiser\fitproto.py holds
    // the same formulas over the effect's test chain: change both together).
    static class PodcastFit
    {
        public const string Net = "dn=1 dns=100 dnm=2 dr=1 drs=100 drm=1 tn=1 tns=100";
        // what the effect runs while the voice is measured: its output is the voice after the network, without the hum
        public const string MeasureSettings = "eq=1 comp=0 lim=0 gate=0 c2=0 " + Net + " b=4,100,0,0.7,4";
        public const double QuietSec = 2.5, TalkSec = 8.0;
        // the built-in preset: a microphone that gives a voice as the user's laptop does at arm's length
        public static string Nominal { get { return Settings(-52, -98, 0); } }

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

        // speech: the level the main compressor reads in typical speech after the network (dB); floor: the peaks the
        // silence leaves after the network and the low cut (dB); after: dB something adds after the effect (Windows'
        // own microphone volume on some devices), taken out of the gain
        public static string Settings(double speech, double floor, double after)
        {
            // the first compressor's part above 100 Hz: its threshold 8 dB under the typical speech, as deep as the effect lets it
            double c2thr = Clamp(speech - 8, -60, -20);
            double gr = Math.Max(0, 6.3 - 0.667 * Math.Max(0, c2thr - (speech - 8)));   // what it takes off the typical speech
            double c2mk = Clamp(-34 - speech + gr, -12, 24);
            double n = speech - gr + c2mk;                    // the typical speech after it: -34 when nothing ran into its limits
            double thr = Clamp(n - 3, -60, 0);
            // the gate stands 14 dB under the speech, and above what the pauses leave; a floor too close to the speech
            // gets a shallow gate instead of one that cuts into words
            double need = floor + c2mk + 6, gthr; int grange;
            if (need > n - 8) { gthr = n - 8; grange = -10; } else { gthr = Math.Max(n - 14, need); grange = -18; }
            double total = 29.5 + (-34 - n) - after;          // the gain after the gate: the pre-gain and the compressor's
            double mk = 19, pre = total - mk;
            if (pre > 24) { mk += pre - 24; pre = 24; }
            if (pre < -24) { mk += pre + 24; pre = -24; }
            mk = Clamp(mk, -12, 24);
            string top = R(c2thr) + ",3,10,150,10," + R(c2mk);
            return "eq=1 comp=1 lim=1 ceil=-1 pre=" + R(pre) + " thr=" + R0(thr) + " ratio=3.5 att=5 rel=80 knee=6 mk=" + R0(mk) + " cch=0 cauto=0 ctype=3 camt=30 "
                + "gate=1 gthr=" + R0(gthr) + " grange=" + grange + " grel=250 " + Net + " ds=1 dshz=5500 dsthr=-7 dsrange=-8 dshz2=11000 "
                + "c2=1 c2xo=100 c2thr=-60 c2ratio=1 c2att=10 c2rel=150 c2knee=0 c2mk=" + R(Math.Max(-12, c2mk - 36)) + " c2p2=" + top + " c2p3=" + top + " c2mix=100 c2ch=2 "
                + "b=4,90,0,0.7,3 b=1,350,-3,1.4 b=1,3300,3,0.8 b=5,16000,0,0.7";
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
