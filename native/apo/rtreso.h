// «Резонансы»: a dynamic suppressor of spectral resonances for the microphone, in the manner of Soothe 2, set like an
// equalizer. It turns down the lines of the spectrum that stand out at the moment, each on its own, and leaves what
// is beside them alone.
//
// 29.11, the second method (the user, looking at the first one's picture: «резонаторы работают слишком широко, даже
// если выставить остроту 100 … разве они не должны подавлять именно резонансы?», then: «просто нормальный занижатор
// резонансов, а не всю частоту», and no part that learns anything: «она нахуй не нужна тут»).
// The first method read the frame the effect works in (20 ms, bins of 47 Hz). That is too coarse to tell which
// harmonic of a voice stands out, so it could only press a whole stretch of the spectrum: one cut was 375 Hz wide in
// the middle on the user's own take, a third of an octave at the widest, and «Острота» changed nothing of it. A second
// part that learned the voice's long-time spectrum was added for the narrow, lasting peaks; the user never asked for
// it and wanted it gone. Both are gone.
// Now the sound is READ through a long window and still CUT in the effect's own frame, so nothing is added to the delay:
//   - the last 4096 samples of what comes into the frame (85 ms; lines of 12 Hz, every harmonic a line of its own)
//     through a Hann window, their power spectrum P;
//   - U = the upper line of P: the highest of every 25 bins (about one harmonic's spacing), so it runs through the
//     harmonics' tops;
//   - R = what is usual around: U averaged over `wb` octaves (never under 75 bins; a first pass is clipped 2 dB over
//     itself, so a peak does not lift what it is measured against);
//   - a line that tops R by more than the threshold (less the sensitivity curve there) is too loud by that much: a
//     share of the excess is taken off it through a knee, 15 dB at most. The valleys between the harmonics never top
//     R, so only the lines that stand out are touched;
//   - a bin of the effect's frame is cut by what the lines inside it lose together (by power; a triangle `spr` lines
//     to each side), and that cut moves in the attack time and lets go in the release time.
// «Сила» (depth 0..100): the threshold from +5 dB down to 0 and the share from 0.7 to 1.2. (The first evening it ran
// from +3 to -3: at 0 dB half of all the harmonics' tops "stand out", and on the user's take a fifth of the band was
// under a cut at every moment at «Сила» 50, a half with his curve pulled up — the picture a wide stretch again. At
// +3 dB it is 3..6 % of the band, the cuts 94 Hz wide in the middle; +6 at rest was too meek, a line 12 dB over the
// rest lost 2.7 dB.) «Острота» (0..100): how narrow
// a thing must be to count, wb from 1 octave down to 0.4, and how narrow the cut is, spr from 7 lines down to 4.
// The sensitivity curve (six points written like the equalizer's bands) scales the cut of what stands out: every
// 6 dB up doubles it, every 6 dB down halves it; where the curve is 12 dB down or more nothing is cut at all.
// (The first evening the curve was ADDED to the excess, as in the first method. With two points pulled up by 6.5 dB
// the user got 98 % of 3..10 kHz under a cut at every moment, a band cut again («а отображается не по остроте?»): a
// raised point made every harmonic's top "stand out". Now it never decides WHAT stands out, only how hard that is pressed.)
// The method was tried on recordings first: RedTune-devtools\denoiser\resoproto.py (v2=1, suppress2; the same
// arithmetic, its `check` compares the two). On the user's take: one cut 94 Hz wide in the middle, 90 % of them under
// a tenth of an octave. What it does not do: it works in the moment, so a lasting resonance is taken only while it
// stands out of the voice around it (about a sixth of an added narrow peak at «Сила» 50 on the bench).
// 30.11 (the user: «повысим до уровня soothe», measured against Soothe 2 on his own take: the same idea, the same share of
// the voice under a cut, but over 2 kHz Soothe's cuts were three times narrower, 0.007 octaves against 0.021, our
// 47 Hz bins being the limit, and a point of the curve raised by 6 dB cut about three times deeper there, ours twice):
// the effect cuts in a frame of its own, 1920 samples overlapping by three quarters, padded to 2048 (bins of 23 Hz;
// 20 ms more of the path's delay), the triangle and the spread of a line narrower with it; the curve scales the cut
// x3 per 6 dB; «Сила» 50 = about Soothe's depth 3, 100 its depth 6. On the take: 50 takes -0.19 dB (Soothe d3 -0.23),
// 100 takes -0.31 (d6 -0.33). What stays different, on purpose: a raised point of Soothe's also lowers what counts as
// standing out, so it cuts there even what does not stand out (-2.6 dB at 5 kHz at d3, ours -0.9) — the band cut the
// user turned down on 28.11 («просто нормальный занижатор резонансов, а не всю частоту»; the bench holds it: TestReso);
// and ours moves 0.44 dB a frame where it cuts, Soothe's 0.24 (its attack and release by its own «fast»).
// 02.12 (the user: «убирать ровно те резонансы, которые торчат, ровно на столько, не больше и не меньше … не весь звук, а
// именно те частоты»): until then the cut was the excess times a factor from «Сила» (0.7..1.6) times one from the curve
// (x3 per 6 dB, up to x6): a line 2 dB over its neighbours lost 12 dB under a point raised by 18 dB. Now a line that
// stands out loses exactly what it stands out by, times «Сила» (0..100 % = that share of it: 100 % brings it level with
// its neighbours), never more; the curve no longer scales the cut, it only says from how small a rise a line counts
// (2 dB at 0, halved per 6 dB up, doubled per 6 dB down, nothing where it is 12 dB down). And the level a low line is
// measured against: its window was at least 75 lines (879 Hz) and was cut off at the bottom, so at 100..160 Hz it took
// in the near-silence under the voice and the voice's own lowest harmonics stood out all the time (on his take with his
// curve: cut 89..99 % of the time by 10..14 dB). Now at least 30 lines (350 Hz), moved up as a whole where it would
// reach under 60 Hz.
// 02.12, night (the user, with an audit of Soothe 2 by its manual, lessons and presets: «прочитай его и поправь наш»).
// Measured against what the audit says of Soothe, and against Soothe's own renders of his voice (30.11):
//   - its «sharpness» is how narrow a cut is, like the Q of an equalizer: on his voice Soothe's cuts are about 0.03
//     octaves wide at any frequency. Ours were one width in Hz everywhere (a tone's five bins of the frame, 94 Hz):
//     the same 0.03 octaves at 3..6 kHz, but 0.26 octaves at 400..800 Hz and nearly an octave at 150 Hz (a noise peak
//     7.5 Hz wide there got a cut 98 Hz wide, and lost 3.6 dB of its 12); and «Острота» changed nothing (a cut at
//     1 kHz 171 Hz wide at 100, 173 at 0): it moved the window the neighbours are taken from, not the cut;
//   - its accuracy at low frequencies is a setting of its own (the filter's resolution): the frame cannot do it, a cut
//     narrower than 94 Hz needs a filter longer than the frame.
// So, with what stands out and how much of it is taken left exactly as they were:
//   - under RTR_FX a cut is made by a narrow filter on the sound itself (a bell, as an equalizer's, tuned to the line
//     and following it: RtrNotch, twelve of them, the deepest cuts first), after the frame, so the path is no later:
//     as narrow as 18 Hz at the bottom and a 25th of the frequency higher up (a voice's harmonic moves: a narrower
//     one would miss it); over RTR_FX the frame cuts as before; across RTR_FXW to each side the two share a line's cut;
//   - «Острота» is the width of the cut, at every frequency: 100 the narrowest there is (the above), 0 a cut 1 / 2.5 of
//     its frequency wide (half an octave), the way between by (1 - t)^2, so the middle is still close to the narrowest;
//     the window of the neighbours no longer moves with it (it stays where «Острота» 100 had it);
//   - the long window takes in the block that has just come (RtDsp::Dereverb feeds it first): what it reads is 10 ms
//     fresher, and under the narrow filters' sound by 8 ms only;
//   - the picture: cells on a log scale (cellCut, 80 Hz .. 20.5 kHz), the narrow filters drawn as they are — a cell of
//     the frame's bins is 47 Hz, at 150 Hz a third of an octave, which is how the bottom came to look like a block.
// Nothing here allocates, locks or waits.
#pragma once
#include <math.h>
#include <string.h>
#include <stdint.h>

#define RTR_BINS  1025          /* 30.11 (the user: «повысим до уровня soothe»): cut in a frame of 2048 (23 Hz), was 1024 (47 Hz) */
#define RTR_FFT   2048
#define RTR_PTS   6             /* the sensitivity curve's points */
#define RTR_HZ    (48000.0 / RTR_FFT)
#define RTR_N4    4096          /* the long window */
#define RTR_K4    (RTR_N4 / 2 + 1)
#define RTR_LINE  (48000.0 / RTR_N4)
#define RTR_HOP   480           /* the effect's block */
#define RTR_HW    12            /* the upper line: the highest of 2 * 12 + 1 lines */
#define RTR_MB    64.0          /* the usual level: never over fewer lines than this (02.12: 75 before; the neighbours now leave out the line's own 2 x 14 lines) */
#define RTR_LO    (50.0 / (48000.0 / RTR_N4))   /* 02.12: ...nor reaching under 60 Hz (a window there is moved up whole) */
#define RTR_FRAC3 0.12          /* 03.12: the share of a line's rise taken at depth 3, and how much the curve weighs: fitted on Soothe's */
#define RTR_SENSW 2.5           /* renders of his voice (factory preset, depth 3 and 6): every band 400 Hz..12.8 kHz within 0.35 dB */
#define RTR_NN    12            /* 02.12, night: the narrow filters */
#define RTR_FX    2000.0        /* ...make the cuts under this, the frame over it */
#define RTR_FXW   150.0         /* ...handed over across this much to each side */
#define RTR_BMIN  18.0          /* the narrowest a narrow filter gets, Hz (the long window tells lines 12 Hz apart) */
#define RTR_QN    25.0          /* ...and never narrower than this part of its frequency */
#define RTR_QWIDE 2.5           /* «Острота» 0: a cut this part of its frequency wide */
#define RTR_CELLS 512           /* the picture: cells on a log scale */
#define RTR_CLO   80.0
#define RTR_CHI   20500.0

/* one narrow filter: where it is and how deep (cut, dB >= 0, gliding to `to`); f0, g0: where and how deep it was at
   the start of the block it is working through, g1 at its end (with the suppressor's own fade); s1, s2: its memory */
struct RtrNotch { float f, fTo, cut, to, f0, g0, g1; double s1, s2; uint8_t used, dying; };

/* a mean along the lines over `width` octaves around each, at least `minb` of them, the edge lines by their part */
struct RtrBox4
{
    short a[RTR_K4], b[RTR_K4]; float wa[RTR_K4], wb[RTR_K4], inv[RTR_K4];
    void Make(double width, double minb)
    {
        for (int k = 0; k < RTR_K4; k++)
        {
            double lo = k * pow(2.0, -width / 2), hi = k * pow(2.0, width / 2);
            if (hi - lo < minb) { lo = k - minb / 2; hi = k + minb / 2; }
            if (lo < RTR_LO) lo = RTR_LO;   /* 02.12: nothing under 60 Hz counts as a neighbour (the silence under the voice) */
            if (lo < 0.5) lo = 0.5; if (hi > RTR_K4 - 0.5) hi = RTR_K4 - 0.5;
            if (hi - lo < 1) hi = lo + 1;
            int ja = (int)floor(lo + 0.5), jb = (int)ceil(hi - 0.5);
            if (jb > RTR_K4 - 1) jb = RTR_K4 - 1; if (ja > jb) ja = jb;
            auto part = [&](int j) { double t = (j + 0.5 < hi ? j + 0.5 : hi) - (j - 0.5 > lo ? j - 0.5 : lo); return t > 0 ? t : 0.0; };
            a[k] = (short)ja; b[k] = (short)jb; wa[k] = (float)part(ja); wb[k] = jb > ja ? (float)part(jb) : 0.f;
            double sum = wa[k] + wb[k] + (jb - ja > 1 ? jb - ja - 1 : 0);
            inv[k] = (float)(1.0 / sum);
        }
    }
    /* c: room for RTR_K4 + 1 running sums */
    void Apply(const float* x, float* y, double* c) const
    {
        c[0] = 0; for (int j = 0; j < RTR_K4; j++) c[j + 1] = c[j] + x[j];
        for (int k = 0; k < RTR_K4; k++)
        {
            const int ja = a[k], jb = b[k];
            double v = (double)wa[k] * x[ja];
            if (jb > ja) v += (c[jb] - c[ja + 1]) + (double)wb[k] * x[jb];
            v *= inv[k];
            y[k] = v > 1e-30 ? (float)v : 1e-30f;
        }
    }
};

struct RtReso
{
    /* the settings as they came (Set), and what is made of them */
    float ptType[RTR_PTS], ptHz[RTR_PTS], ptDb[RTR_PTS], ptQ[RTR_PTS];
    float depth, sharp, attMs, relMs; bool made;
    float gate[RTR_K4];                     /* 02.12: from how small a rise (dB) a line counts (a huge number: never) */
    float sens[RTR_K4];                     /* 03.12: the sensitivity curve there, dB: added to how much a line stands out, as in Soothe */
    float frac, aa, ar, spr, selTh, broadW;   /* broadW: 03.12, how much the broad humps count (1 - selectivity / 10) */                /* frac: «Сила», the share of the rise taken off (0..1) */
    float wexp;                             /* «Острота»: 0 the narrowest cut there is .. 1 the widest ((1 - t)^2) */
    float zone[RTR_K4];                     /* the frame's share of a line's cut: 0 under the hand-over, 1 over it */
    float tap[RTR_BINS];                    /* over how many bins past a tone's own a cut of the frame tapers out, by «Острота» */
    RtrNotch nn[RTR_NN];
    float cellHz[RTR_CELLS]; short cellA[RTR_CELLS], cellB[RTR_CELLS];   /* a cell's frequency, the frame's bins inside it */
    RtrBox4 broad;
    /* the long window's transform */
    float win[RTR_N4], cs[RTR_N4 / 2], sn[RTR_N4 / 2]; uint16_t rev[RTR_N4];
    /* the state: the last RTR_N4 samples that came into the frame (ring, pos: where the next goes), the cut per bin */
    float ring[RTR_N4]; int pos;
    float r[RTR_BINS];
    double amt;                             /* 0..1: gliding in and out when it is switched */
    float lpk;                              /* 03.12: the level of the loudest sound lately, dB (falls 1 dB a second) */
    /* for the page: the cut at every cell's frequency, dB, as it is applied by the frame and by the narrow filters
       together (the deepest of the last few frames: it halves a frame) */
    float cellCut[RTR_CELLS];
    /* scratch */
    float re4[RTR_N4], im4[RTR_N4], P[RTR_K4], U[RTR_K4], T[RTR_K4], R[RTR_K4], G[RTR_K4]; double C[RTR_K4 + 1], LC[RTR_K4 + 1], LE[RTR_K4 + 1], NE[RTR_K4 + 1], NP[RTR_K4 + 1];

    void Init()
    {
        memset(this, 0, sizeof(*this));
        const double PI_ = 3.14159265358979323846;
        for (int i = 0; i < RTR_N4; i++) win[i] = (float)(0.5 - 0.5 * cos(2 * PI_ * i / RTR_N4));
        for (int j = 0; j < RTR_N4 / 2; j++) { cs[j] = (float)cos(2 * PI_ * j / RTR_N4); sn[j] = (float)sin(2 * PI_ * j / RTR_N4); }
        for (int i = 0; i < RTR_N4; i++) { int v = 0; for (int b = 0; b < 12; b++) if (i & (1 << b)) v |= 1 << (11 - b); rev[i] = (uint16_t)v; }
        for (int k = 0; k < RTR_K4; k++) { const double z = (k * RTR_LINE - (RTR_FX - RTR_FXW)) / (2 * RTR_FXW); zone[k] = (float)(z < 0 ? 0 : z > 1 ? 1 : z); }
        const double step = pow(RTR_CHI / RTR_CLO, 1.0 / (RTR_CELLS - 1));
        for (int c = 0; c < RTR_CELLS; c++)
        {
            const double f = RTR_CLO * pow(step, c); cellHz[c] = (float)f;
            int a = (int)floor(f / sqrt(step) / RTR_HZ + 0.5), b = (int)floor(f * sqrt(step) / RTR_HZ + 0.5);
            if (a > RTR_BINS - 1) a = RTR_BINS - 1; if (b > RTR_BINS - 1) b = RTR_BINS - 1; if (b < a) b = a;
            cellA[c] = (short)a; cellB[c] = (short)b;
        }
        broad.Make(0.4, RTR_MB);            /* the neighbours' window: as «Острота» 100 had it */
        spr = 1.5f;                         /* ...and the lines to each side that make a bin's cut */
        float t[RTR_PTS] = { 4 + 256, 1, 1, 1, 1, 5 + 256 }, hz[RTR_PTS] = { 500, 1000, 2000, 4000, 8000, 12000 }, z[RTR_PTS] = { 0, 0, 0, 0, 0, 0 }, q[RTR_PTS] = { 0.7f, 1, 1, 1, 1, 0.7f };
        lpk = -120.f;
        Set(t, hz, z, q, 3, 4.6f, 10, 120, 3.6f);   /* Soothe's factory start */
    }

    /* the path starts anew: what follows the sound from moment to moment is forgotten */
    void Reset() { memset(ring, 0, sizeof(ring)); pos = 0; memset(r, 0, sizeof(r)); memset(nn, 0, sizeof(nn)); lpk = -120.f; }

    /* how wide a cut is at a frequency, Hz (at half its depth): from the narrowest there is (bmin) at «Острота» 100 to
       1 / RTR_QWIDE of the frequency at 0 */
    static inline double Width(double f, double bmin, double e) { const double wide = f / RTR_QWIDE; return wide > bmin ? bmin * pow(wide / bmin, e) : bmin; }
    /* a narrow filter's Q at a frequency */
    inline double NotchQ(double f) const { const double q = f / RTR_QN, bmin = q > RTR_BMIN ? q : RTR_BMIN; return f / Width(f, bmin, wexp); }

    /* the sensitivity at a frequency, dB: a point is type (1 bell, 2 low shelf, 3 high shelf, 4 low cut, 5 high cut;
       the slope 1..4 in bits 8..15 less one, as RtaBand), Hz, dB, Q. The same formulas draw the curve on the page
       (src\AudioFx.cs ResoCurve) and in resoproto.py (curve). */
    static double Curve(const float* type, const float* hz, const float* db, const float* q, double f)
    {
        double s = 0; if (f < 1) f = 1;
        for (int i = 0; i < RTR_PTS; i++)
        {
            const int kind = (int)type[i] & 0xFF, n = (((int)type[i] >> 8) & 0xFF) + 1; const double f0 = hz[i];
            if (f0 <= 0) continue;
            if (kind == 1) { double x = (f / f0 - f0 / f) * q[i]; s += db[i] / (1 + x * x); }
            else if (kind == 2) s += db[i] / (1 + pow(f / f0, 2.0 * n));
            else if (kind == 3) s += db[i] / (1 + pow(f0 / f, 2.0 * n));
            else if (kind == 4) s -= 10 * log10(1 + pow(f0 / f, 4.0 * n));
            else if (kind == 5) s -= 10 * log10(1 + pow(f / f0, 4.0 * n));
        }
        return s < -60 ? -60 : s > 24 ? 24 : s;
    }

    /* depth, sharpness: 0..100; attack, release: ms; the last number (the learned part of the first method) is not
       used any more. Called on the sound thread when a setting moved. */
    void Set(const float* type, const float* hz, const float* db, const float* q, float dep, float shp, float att, float rel, float sel)
    {
        bool pts = !made || memcmp(type, ptType, sizeof(ptType)) || memcmp(hz, ptHz, sizeof(ptHz)) || memcmp(db, ptDb, sizeof(ptDb)) || memcmp(q, ptQ, sizeof(ptQ));
        if (pts)
        {
            memcpy(ptType, type, sizeof(ptType)); memcpy(ptHz, hz, sizeof(ptHz)); memcpy(ptDb, db, sizeof(ptDb)); memcpy(ptQ, q, sizeof(ptQ));
            for (int k = 0; k < RTR_K4; k++)
            {
                const double sv = Curve(type, hz, db, q, k * 48000.0 / RTR_N4);
                /* 02.12: the curve says only from how small a rise a line counts: 2 dB at 0, halved per 6 dB up (at least
                   0.25), doubled per 6 dB down; 12 dB down or more, never */
                /* 03.12 (the user: «делай как soothe»): as in Soothe the curve moves the sensitivity: a point up by N dB makes
                   what sounds there count as standing out by N dB more, so it is pressed by N x «Сила» even when it is no
                   louder than the rest (until now the curve only lowered the threshold, and under his points of +16 dB the
                   voice was left alone). Down by 12 dB or more: nothing is touched there */
                sens[k] = (float)sv;
                gate[k] = sv <= -12 ? 1e9f : 0.f;   /* (the threshold itself: selectivity, selTh) */
            }
        }
        if (!made || shp != sharp)
        {
            sharp = shp;
            const double t = (shp < 0 ? 0 : shp > 10 ? 10 : shp) / 10.0;   /* 03.12: Soothe's sharpness, 0..10 */
            /* 02.12, night: «Острота» is the width of the cut (until then it moved the neighbours' window and changed
               next to nothing). In the frame a tone is its own two bins to each side; a wider cut tapers out past them */
            wexp = (float)((1 - t) * (1 - t));
            for (int k = 0; k < RTR_BINS; k++)
            {
                const double hw = Width(k * RTR_HZ, 4 * RTR_HZ, wexp) / 2 / RTR_HZ;
                tap[k] = hw > 2 ? (float)(2 * (hw - 2)) : 0.f;
            }
        }
        depth = dep; attMs = att; relMs = rel;
        /* 03.12 (the user: «делай как сутх», «бери значения из аудита»): the dials are Soothe 2's, by its manual:
           depth -18..+18 (at -18 nothing is done, at the top a cut reaches 60 dB), sharpness 0..10, selectivity 0..10
           (high: only the most prominent peaks; 0: everything is smoothed). How deep a depth cuts is in no manual: it is
           set by Soothe's own renders of the user's voice (30.11, factory preset, depth 3 and depth 6): there a peak's
           share taken roughly doubles from 3 to 6, so the share doubles every 3 of depth (and at +18 it is 32 times that
           of 3: Soothe's «up to 60 dB»); RTR_FRAC3 is the share at depth 3 */
        frac = dep <= -18 ? 0.f : (float)(RTR_FRAC3 * pow(2.0, ((dep > 18 ? 18 : dep) - 3) / 3.0));
        /* selectivity: from how much a line must stand out to count, dB (the factory 3.6: 3.6 dB) */
        selTh = (float)(0.5 + (sel < 0 ? 0 : sel > 10 ? 10 : sel) * 0.86);
        broadW = (float)(1.0 - (sel < 0 ? 0 : sel > 10 ? 10 : sel) / 10.0);
        aa = att > 0 ? (float)exp(-10.0 / att) : 0.f; ar = rel > 0 ? (float)exp(-10.0 / rel) : 0.f;
        made = true;
    }

    /* 02.12: the upper line's half stretch at a line: 5 at the bottom, a quarter of the line's number, 12 at most */
    static inline int Hw(int k) { int h = k / 4; return h < 5 ? 5 : h > RTR_HW ? RTR_HW : h; }

    static inline float Knee(float e, float kn) { return e <= -kn / 2 ? 0.f : e >= kn / 2 ? e : (e + kn / 2) * (e + kn / 2) / (2 * kn); }

    /* the block that has just gone into the frame (RTR_HOP samples): into the long window's memory. Called after
       Process for the frame, every block, whether the suppressor is on or not: switched on, it knows the sound already. */
    void Feed(const float* blk)
    {
        for (int i = 0; i < RTR_HOP; i++) { ring[pos] = blk[i]; pos = (pos + 1) & (RTR_N4 - 1); }
    }

    /* the transform of the long window: complex, in place, forward */
    void Fft4()
    {
        float* re = re4; float* im = im4;
        for (int i = 0; i < RTR_N4; i++) { int j = rev[i]; if (i < j) { float t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; } }
        for (int len = 2; len <= RTR_N4; len <<= 1)
        {
            const int half = len >> 1, step = RTR_N4 / len;
            for (int i = 0; i < RTR_N4; i += len)
                for (int j = 0; j < half; j++)
                {
                    const float wr = cs[j * step], wi = -sn[j * step];
                    float* ar_ = re + i + j; float* ai = im + i + j; float* br = ar_ + half; float* bi = ai + half;
                    const float xr = *br * wr - *bi * wi, xi = *br * wi + *bi * wr;
                    *br = *ar_ - xr; *bi = *ai - xi; *ar_ += xr; *ai += xi;
                }
        }
    }

    /* 02.12, night: the narrow filters' work for the block to come. wn: what every line under the hand-over is to lose
       by them, dB; kx: the first line that is the frame's alone; a: the suppressor's own fade (0..1).
       A filter is put on each line that tops its neighbours among those (its place between two lines by the parabola
       through three), the deepest first and none nearer to a deeper one than its own width; a filter that has a line
       within reach follows it, one that has lost its line lets go in the release time, a new line takes a free one. */
    void Notches(const float* wn, int kx, float a)
    {
        float cf[128], cc[128]; int n = 0;
        for (int k = 2; k < kx && n < 128; k++)
        {
            if (wn[k] < 0.25f || P[k] < P[k - 1] || P[k] <= P[k + 1]) continue;
            const float la = logf(P[k - 1]), lb = logf(P[k]), lc = logf(P[k + 1]), den = la - 2 * lb + lc;
            float d = den < -1e-6f ? 0.5f * (la - lc) / den : 0.f; if (d > 0.5f) d = 0.5f; if (d < -0.5f) d = -0.5f;
            cf[n] = (float)((k + d) * RTR_LINE); cc[n] = wn[k]; n++;
        }
        float pf[RTR_NN], pc[RTR_NN]; int np = 0; bool seen[128] = { false };
        while (np < RTR_NN)
        {
            int best = -1; for (int i = 0; i < n; i++) if (!seen[i] && (best < 0 || cc[i] > cc[best])) best = i;
            if (best < 0) break;
            seen[best] = true; bool nearby = false;
            for (int j = 0; j < np; j++) { double sep = pf[j] / NotchQ(pf[j]); if (sep < 30) sep = 30; if (fabs(pf[j] - cf[best]) < sep) nearby = true; }
            if (!nearby) { pf[np] = cf[best]; pc[np] = cc[best]; np++; }
        }
        bool got[RTR_NN] = { false };
        for (int i = 0; i < np; i++)
        {
            int bj = -1; float bd = 0.025f * pf[i]; if (bd < 28) bd = 28;
            for (int j = 0; j < RTR_NN; j++) if (nn[j].used && !nn[j].dying && !got[j]) { const float d = fabsf(nn[j].fTo - pf[i]); if (d < bd) { bd = d; bj = j; } }
            if (bj >= 0) { got[bj] = true; nn[bj].fTo = pf[i]; nn[bj].to = pc[i]; pc[i] = -1; }
        }
        for (int j = 0; j < RTR_NN; j++) if (nn[j].used && !got[j]) nn[j].to = 0;
        for (int i = 0; i < np; i++)
        {
            if (pc[i] < 0) continue;
            for (int j = 0; j < RTR_NN; j++) if (!nn[j].used)
            {
                RtrNotch& q = nn[j]; memset(&q, 0, sizeof(q));
                q.used = 1; q.f = q.fTo = q.f0 = pf[i]; q.to = pc[i]; got[j] = true; break;
            }
        }
        for (int j = 0; j < RTR_NN; j++)
        {
            RtrNotch& q = nn[j]; if (!q.used) continue;
            q.f0 = q.f; q.g0 = q.g1; q.f = q.fTo;
            q.cut = q.to > q.cut ? aa * q.cut + (1 - aa) * q.to : ar * q.cut + (1 - ar) * q.to;
            if (q.to <= 0 && q.cut < 0.03f) { q.cut = 0; q.dying = 1; }
            q.g1 = q.cut * a;
        }
    }

    /* the block that has just come out of the frame (RTR_HOP samples) through the narrow filters, in place; took (may be
       null): what they take off it. Each is an equalizer's bell turned down (Q as RBJ's: the width at half the depth),
       in the form that stands having its frequency and depth moved while it runs; both glide across the block. */
    bool Narrow(float* x, float* took)
    {
        bool any = false; for (int j = 0; j < RTR_NN; j++) if (nn[j].used) any = true;
        if (!any) { if (took) memset(took, 0, RTR_HOP * sizeof(float)); return false; }
        if (took) memcpy(took, x, RTR_HOP * sizeof(float));
        const double PI_ = 3.14159265358979323846;
        for (int j = 0; j < RTR_NN; j++)
        {
            RtrNotch& q = nn[j]; if (!q.used) continue;
            if (q.g0 > 0 || q.g1 > 0)
            {
                const double A0 = pow(10.0, -q.g0 / 40.0), A1 = pow(10.0, -q.g1 / 40.0);
                const double w0 = tan(PI_ * q.f0 / 48000.0), w1 = tan(PI_ * q.f / 48000.0);
                const double k0 = 1 / (NotchQ(q.f0) * A0), k1 = 1 / (NotchQ(q.f) * A1), m0 = k0 * (A0 * A0 - 1), m1 = k1 * (A1 * A1 - 1);
                const double dw = (w1 - w0) / RTR_HOP, dk = (k1 - k0) / RTR_HOP, dm = (m1 - m0) / RTR_HOP;
                double w = w0, k = k0, m = m0, s1 = q.s1, s2 = q.s2;
                for (int i = 0; i < RTR_HOP; i++)
                {
                    w += dw; k += dk; m += dm;
                    const double a1 = 1 / (1 + w * (w + k)), a2 = w * a1, a3 = w * a2;
                    const double v3 = x[i] - s2, v1 = a1 * s1 + a2 * v3, v2 = s2 + a2 * s1 + a3 * v3;
                    s1 = 2 * v1 - s1; s2 = 2 * v2 - s2;
                    x[i] = (float)(x[i] + m * v1);
                }
                q.s1 = s1; q.s2 = s2;
            }
            if (q.dying) q.used = 0;
        }
        if (took) for (int i = 0; i < RTR_HOP; i++) took[i] -= x[i];
        return true;
    }

    /* one frame's spectrum in place (re, im: RTR_FFT points, the upper half the mirror of the lower).
       to: 1 on, 0 off (it glides); dre, dim (may be null): what the frame cuts, beside what it leaves (to listen to).
       Narrow() is to follow on the block the frame gives out: the cuts under RTR_FX are made there. */
    void Process(float* re, float* im, double to, float* dre, float* dim)
    {
        { const double d = to - amt; amt += d > 0.15 ? 0.15 : d < -0.15 ? -0.15 : d; }                  /* ~70 ms */
        if (amt <= 0 && to <= 0)
        {
            memset(cellCut, 0, sizeof(cellCut)); memset(r, 0, sizeof(r)); for (int j = 0; j < RTR_NN; j++) nn[j].used = 0;
            if (dre) { memset(dre, 0, RTR_FFT * sizeof(float)); memset(dim, 0, RTR_FFT * sizeof(float)); }
            return;
        }
        /* the long window: the last RTR_N4 samples, the oldest first */
        for (int i = 0; i < RTR_N4; i++) { re4[i] = ring[(pos + i) & (RTR_N4 - 1)] * win[i]; im4[i] = 0; }
        Fft4();
        for (int k = 0; k < RTR_K4; k++) P[k] = re4[k] * re4[k] + im4[k] * im4[k] + 1e-14f;
        /* the upper line, and the usual level around it */
        /* 02.12: the upper line over a stretch that grows with the frequency: 5 lines to each side at the bottom (half
           a male voice's harmonic spacing: still a top in every stretch), 12 from about 600 Hz up */
        for (int k = 0; k < RTR_K4; k++)
        {
            const int hw = Hw(k);
            const int a = k - hw < 0 ? 0 : k - hw, b = k + hw > RTR_K4 - 1 ? RTR_K4 - 1 : k + hw;
            float m = P[a]; for (int j = a + 1; j <= b; j++) if (P[j] > m) m = P[j];
            U[k] = m;
        }
        /* 02.12: the level of the NEIGHBOURS: the mean of the upper line over the window, without the line's own stretch
           (the upper line is the peak's own height for RTR_HW lines to each side of it, a third of the window: with it in,
           a line 12 dB over the rest read as 6.5 over its "neighbours" and «Сила» 100 took only half of what stood out) */
        /* ...the MEAN of the two sides, below and above the line's own stretch (02.12, second take: the louder of the two
           hid every hump over the loud low end — 380..400 Hz on his take was never cut — and nothing under ~230 Hz had
           a lower side at all, so the low end was never cut). A straight slope gives its middle, so it is not a rise. At
           the bottom, where there is no lower side, the line is measured against the next few harmonics over it only
           (20 lines past its stretch, not the whole window, whose far end is the voice's much quieter top) */
        {
            C[0] = 0; for (int j = 0; j < RTR_K4; j++) C[j + 1] = C[j] + U[j];
            /* 03.12: a side's level over the lines where there is sound only (within 50 dB of the loudest): the voice's top
               against the silence over it read as a rise of 20..30 dB and was cut so */
            double um = 1e-30; for (int j = (int)RTR_LO; j < RTR_K4; j++) if (U[j] > um) um = U[j];
            const float uf = (float)(um * 1e-5);
            LC[0] = 0; NP[0] = 0;
            for (int j = 0; j < RTR_K4; j++) { const bool on = U[j] > uf; LC[j + 1] = LC[j] + (on ? log((double)U[j]) : 0); NP[j + 1] = NP[j] + (on ? 1 : 0); }
            for (int k = 0; k < RTR_K4; k++)
            {
                int ex = Hw(k) + 2; int ja = broad.a[k], jb = broad.b[k];
                /* 03.12 (the user: «должен убирать все что выпирает … ровно на столько»; measured: a resonance added to his
                   voice, Q 8, was taken 87 % at 300 Hz but 43 % at 2.5 kHz and 21 % at 5 kHz at «Сила» 100): a resonance
                   is as wide as a part of its frequency, our neighbours were a fixed number of lines away, so high up the
                   resonance's own skirts counted as its neighbours. Where the width «Острота» sets (one and a half times
                   it: the skirts) reaches past the line's own stretch, the neighbours are taken past it, each side at least
                   a stretch long; the window is never narrower than it was (at the bottom it was right) */
                {
                    const double f = k * RTR_LINE, wl = Width(f, f / RTR_QN > RTR_BMIN ? f / RTR_QN : RTR_BMIN, wexp) / RTR_LINE;
                    const int e2 = (int)ceil(1.5 * wl);
                    if (e2 > ex)
                    {
                        ex = e2;
                        const int sp = Hw(k) > ex / 2 ? Hw(k) : ex / 2;
                        int na = k - ex - 1 - sp, nb = k + ex + 1 + sp;
                        if (na < ja) ja = na; if (nb > jb) jb = nb;
                        if (ja < (int)RTR_LO) ja = (int)RTR_LO; if (jb > RTR_K4 - 1) jb = RTR_K4 - 1;
                    }
                }
                const int l2 = k - ex - 1, r1 = k + ex + 1;
                const int nl = l2 >= ja ? l2 - ja + 1 : 0, nr = jb >= r1 ? jb - r1 + 1 : 0;
                double v;
                /* 02.12, night (the user: «как это в soothe2?»): the two sides' middle in dB, not their mean by power. By
                   power the level sat by the louder side (12 dB apart: 3 dB under it, not 6), so a line on a slope was held
                   against the bass beside it: one 10 dB over a slope of 6 dB an octave at 440 Hz lost 1 dB. Soothe's own
                   renders of his voice (30.11): the harmonics that stand out only by the middle in dB it takes down nearly
                   as the ones that stand out both ways (500 Hz..1.6 kHz, depth 6: -0.8 against -1.1 dB; the rest -0.1),
                   ours passed them by (median -0.4 against -4.9). A straight slope gives exactly its middle now */
                /* 03.12: ...and each side's level is its mean in dB too, not by power (by power a side sat by its loudest
                   part: a harmonic of 440 Hz held against the fundamental in its lower side read 4.8 dB over its
                   neighbours where it stood 8.6) */
                const double pl = nl >= 2 ? NP[l2 + 1] - NP[ja] : 0, pr = nr >= 2 ? NP[jb + 1] - NP[r1] : 0;
                const bool okl = nl >= 2 && pl * 2 >= nl, okr = nr >= 2 && pr * 2 >= nr;   /* a side counts if half of it has sound */
                if (okl && okr) v = exp(0.5 * ((LC[l2 + 1] - LC[ja]) / pl + (LC[jb + 1] - LC[r1]) / pr));
                else if (okl && nr >= 2) v = exp((LC[l2 + 1] - LC[ja]) / pl);   /* over the sound's top: the side under it alone */
                else if (nl >= 2 && !okl && okr) v = exp((LC[jb + 1] - LC[r1]) / pr);
                else if (nl >= 2) { R[k] = 1e30f; continue; }
                else if (nr >= 2 && okr) { const int r2 = r1 + 19 < jb ? r1 + 19 : jb; v = (C[r2 + 1] - C[r1]) / (r2 - r1 + 1); }
                else { R[k] = 1e30f; continue; }
                R[k] = v > 1e-30 ? (float)v : 1e-30f;
            }
        }
        /* what every line is to lose, dB (T is free again) */
        float* W = T;
        /* 03.12 (the user, of the picture in a pause: «почему в тишине … срезают даже то чего нет?»): in silence nothing
           stands out. With the curve adding to the rise, the noise floor under a raised point counted as standing out
           (+16 dB x 2.5) and was cut by up to 16 dB between words. Now a moment 30 dB or more under the loudest sound of
           late (that level falls 1 dB a second), or under -80 dB of full scale, is left alone */
        bool quiet;
        {
            double e = 0; for (int k = 4; k < 1400; k++) e += P[k];   /* 50 Hz .. 16 kHz */
            const float L = (float)(10.0 * log10(e + 1e-30) - 60.0);   /* dB of full scale (a full sine through the window: 60 dB) */
            lpk = L > lpk ? L : lpk - 0.01f;
            quiet = L < -80.f || L < lpk - 30.f;
        }
        for (int k = 0; k < RTR_K4; k++)
        {
            W[k] = 0;
            if (quiet) continue;
            const float rise = 10.f * log10f(P[k] / R[k]) + (float)RTR_SENSW * sens[k], th = gate[k] + selTh;   /* how much the line stands out of its neighbours, dB, and the curve there */
            if (rise <= th) continue;
            /* exactly the rise, times «Сила»; coming in over the first 1 dB past the threshold so it does not click */
            const float in = rise - th < 1.f ? rise - th : 1.f;
            W[k] = frac * rise * in; if (W[k] > 60.f) W[k] = 60.f;   /* Soothe: at the top a cut reaches 60 dB */
        }
        /* 03.12 (the user: «ссс шш всё равно пиздец громкие … делай через сутх»): the broad humps, as Soothe's low
           selectivity takes them («низкая — выравнивается всё подряд»). The lines above only see a peak against the sound
           a fifth of an octave away, so an «s» — noise over 4..11 kHz, a hump of an octave — never stood out, and a raised
           curve there only pressed the vowels' top as an equalizer would (+12 dB: the sibilants -1.2 dB, the vowels -4).
           The envelope (the upper line, the narrow peaks clipped to their neighbours' level) averaged over a third, two
           thirds and a whole octave around each line, against the same averaged over as much to each side, the middle in
           dB; the most of the three, times «Сила» and times 1 - selectivity / 10. It goes to the frame (a broad cut needs no
           narrow filter) on top of the narrow cut */
        float* WB = R;   /* (R is not needed past here) */
        {
            /* only the lines where there is sound count (within 50 dB of the loudest): a side reaching into the silence
               over the voice's top (the microphone's own, over 12 kHz) made the whole top of the voice a «hump» */
            double umax = 1e-30; for (int j = (int)RTR_LO; j < RTR_K4; j++) if (U[j] > umax) umax = U[j];
            const double floorL = log(umax) - 11.513;
            LE[0] = 0; NE[0] = 0;
            for (int j = 0; j < RTR_K4; j++)
            {
                double e = log((double)U[j]); const double r = R[j] < 1e29f ? log((double)R[j]) + 0.23 : e; if (r < e) e = r;
                const bool on = e > floorL; LE[j + 1] = LE[j] + (on ? e : 0); NE[j + 1] = NE[j] + (on ? 1 : 0);
            }
            static const double oct[3] = { 1.0 / 3, 2.0 / 3, 1.0 };
            for (int k = 0; k < RTR_K4; k++)
            {
                float best = 0;
                if (!quiet && broadW > 0)
                    for (int s = 0; s < 3; s++)
                    {
                        const int h = (int)(k * (pow(2.0, oct[s] / 2) - 1) + 0.5);
                        if (h < Hw(k) + 3 || k - 3 * h < (int)RTR_LO || k + 3 * h > RTR_K4 - 1) continue;
                        const double no = NE[k + h + 1] - NE[k - h], nl = NE[k - h] - NE[k - 3 * h], nh = NE[k + 3 * h + 1] - NE[k + h + 1];
                        if (no < h || nl < h || nh < h) continue;   /* less than half of a stretch has sound: the edge of the sound, not a hump */
                        const double own2 = (LE[k + h + 1] - LE[k - h]) / no, lo2 = (LE[k - h] - LE[k - 3 * h]) / nl, hi2 = (LE[k + 3 * h + 1] - LE[k + h + 1]) / nh;
                        if (own2 - lo2 > 6.9 || own2 - hi2 > 6.9) continue;   /* a side 30 dB or more under it: an edge too */
                        const float ex = (float)(4.3429448 * (own2 - 0.5 * (lo2 + hi2)));
                        if (ex > best) best = ex;
                    }
                /* the curve says how hard: x2 per 6 dB up, /2 per 6 dB down, nothing from 12 dB down (it is pressed only
                   while the hump is there: an «s», not the vowels under a raised point) */
                WB[k] = best > selTh && gate[k] < 1e8f ? (float)(frac * broadW * best * pow(2.0, sens[k] / 6.0)) : 0.f;
            }
        }
        const float a = (float)amt;
        /* 02.12, night: under the hand-over a line's cut is the narrow filters' (Narrow), over it the frame's, across it
           shared so that the two together take what the line is to lose */
        {
            const int kx = (int)((RTR_FX + RTR_FXW) / RTR_LINE) + 2;
            float wn[256];
            for (int k = 0; k < kx; k++) { wn[k] = W[k] * (1 - zone[k]); W[k] *= zone[k]; }
            Notches(wn, kx, a);
        }
        for (int k = 0; k < RTR_K4; k++) { W[k] += WB[k]; if (W[k] > 60.f) W[k] = 60.f; }   /* 03.12: the broad humps, through the frame */
        /* a line is five bins wide through the window, and its sides stand lower than its top: all of it loses what
           its top is to lose (the most of the two bins to each side), or the sides would stay and the line with them */
        for (int k = 0; k < RTR_K4; k++)
        {
            float m = W[k];
            for (int d = 1; d <= 2; d++) { if (k - d >= 0 && W[k - d] > m) m = W[k - d]; if (k + d < RTR_K4 && W[k + d] > m) m = W[k + d]; }   /* 02.12: two to each side again, the whole of the line through the window (with one its sides stayed and a line 12 dB over the rest could lose only 6 at «Сила» 100) */
            G[k] = m > 1e-4f ? expf(-0.23025851f * m) : 1.f;
        }
        const int reach = (int)ceilf(spr) - 1;
        float tot[RTR_BINS], wb[RTR_BINS], core[RTR_BINS];
        for (int k = 0; k < RTR_BINS; k++)
        {
            /* what the lines inside this bin lose together */
            double num = 0, den = 0; const int mid = k * (RTR_N4 / RTR_FFT);
            for (int d = -reach; d <= reach; d++)
            {
                const int j = mid + d; if (j < 0 || j >= RTR_K4) continue;
                const float w = 1.f - (float)(d < 0 ? -d : d) / spr; if (w <= 0) continue;
                num += (double)w * P[j] * G[j]; den += (double)w * P[j];
            }
            wb[k] = den > 0 && num < den ? (float)(-10.0 * log10(num / den)) : 0.f;
        }
        for (int k = 0; k < RTR_BINS; k++)
        {
            /* 02.12: in this frame one tone is spread over the two bins to each side of its own (its window), so the cut
               of a bin reaches them too: with the centre alone, the tone's sides stayed and a line 12 dB over the rest
               could lose only 6 dB at «Сила» 100 */
            float want = wb[k];
            for (int d = 1; d <= 2; d++) { if (k - d >= 0 && wb[k - d] > want) want = wb[k - d]; if (k + d < RTR_BINS && wb[k + d] > want) want = wb[k + d]; }
            core[k] = want;
        }
        /* 02.12, night: «Острота» under 100 widens the cut past the tone's own bins: it tapers out over tap bins more */
        memcpy(wb, core, sizeof(wb));
        for (int k = 0; k < RTR_BINS; k++)
        {
            if (core[k] < 0.01f || tap[k] < 1) continue;
            const int n = (int)tap[k]; const float inv = 1.f / (tap[k] + 1);
            for (int d = 1; d <= n; d++)
            {
                const float u = d * inv, w = (1 - u * u) * (1 - u * u), v = core[k] * w;
                if (k - d >= 0 && v > wb[k - d]) wb[k - d] = v;
                if (k + d < RTR_BINS && v > wb[k + d]) wb[k + d] = v;
            }
        }
        for (int k = 0; k < RTR_BINS; k++)
        {
            const float want = wb[k];
            r[k] = want > r[k] ? aa * r[k] + (1 - aa) * want : ar * r[k] + (1 - ar) * want;
            tot[k] = r[k] * a;
            const float g = tot[k] > 1e-4f ? expf(-0.11512925f * tot[k]) : 1.f;
            if (dre)
            {
                dre[k] = re[k] * (1 - g); dim[k] = im[k] * (1 - g);
                if (k > 0 && k < RTR_FFT / 2) { dre[RTR_FFT - k] = re[RTR_FFT - k] * (1 - g); dim[RTR_FFT - k] = im[RTR_FFT - k] * (1 - g); }
            }
            re[k] *= g; im[k] *= g;
            if (k > 0 && k < RTR_FFT / 2) { re[RTR_FFT - k] *= g; im[RTR_FFT - k] *= g; }
        }
        /* the picture: at every cell's frequency what the frame takes (the deepest of the bins inside the cell) and what
           the narrow filters take there (each one's own curve), together */
        float now[RTR_CELLS];
        for (int c = 0; c < RTR_CELLS; c++) { float v = 0; for (int b = cellA[c]; b <= cellB[c]; b++) if (tot[b] > v) v = tot[b]; now[c] = v; }
        const double perOct = (RTR_CELLS - 1) / log2(RTR_CHI / RTR_CLO);
        for (int j = 0; j < RTR_NN; j++)
        {
            const RtrNotch& q = nn[j]; if (!q.used || q.g1 < 0.02f || q.f < 1) continue;
            const double A = pow(10.0, -q.g1 / 40.0), Q = NotchQ(q.f), up = (A / Q) * (A / Q), dn = 1 / (A * Q * A * Q);
            const double at = log2(q.f / RTR_CLO) * perOct;
            int c0 = (int)(at - 0.75 * perOct), c1 = (int)(at + 0.75 * perOct) + 1; if (c0 < 0) c0 = 0; if (c1 > RTR_CELLS - 1) c1 = RTR_CELLS - 1;
            for (int c = c0; c <= c1; c++) { const double x = cellHz[c] / q.f - q.f / cellHz[c]; now[c] += (float)(-10.0 * log10((x * x + up) / (x * x + dn))); }
        }
        for (int c = 0; c < RTR_CELLS; c++) { const float held = cellCut[c] * 0.5f; cellCut[c] = now[c] > held ? now[c] : held; }
    }
};
