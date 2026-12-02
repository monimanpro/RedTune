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
#define RTR_HOP   480           /* the effect's block */
#define RTR_HW    12            /* the upper line: the highest of 2 * 12 + 1 lines */
#define RTR_MB    64.0          /* the usual level: never over fewer lines than this (02.12: 75 before; the neighbours now leave out the line's own 2 x 14 lines) */
#define RTR_LO    (50.0 / (48000.0 / RTR_N4))   /* 02.12: ...nor reaching under 60 Hz (a window there is moved up whole) */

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
    float gate[RTR_K4];                     /* 02.12: from how small a rise (dB) a line counts, by the sensitivity curve (a huge number: never) */
    float frac, aa, ar, spr;                /* frac: «Сила», the share of the rise taken off (0..1) */
    RtrBox4 broad;
    /* the long window's transform */
    float win[RTR_N4], cs[RTR_N4 / 2], sn[RTR_N4 / 2]; uint16_t rev[RTR_N4];
    /* the state: the last RTR_N4 samples that came into the frame (ring, pos: where the next goes), the cut per bin */
    float ring[RTR_N4]; int pos;
    float r[RTR_BINS];
    double amt;                             /* 0..1: gliding in and out when it is switched */
    /* for the page: the cut of every bin, dB, as it is applied (the deepest of the last few frames: it halves a frame) */
    float binCut[RTR_BINS];
    /* scratch */
    float re4[RTR_N4], im4[RTR_N4], P[RTR_K4], U[RTR_K4], T[RTR_K4], R[RTR_K4], G[RTR_K4]; double C[RTR_K4 + 1];

    void Init()
    {
        memset(this, 0, sizeof(*this));
        const double PI_ = 3.14159265358979323846;
        for (int i = 0; i < RTR_N4; i++) win[i] = (float)(0.5 - 0.5 * cos(2 * PI_ * i / RTR_N4));
        for (int j = 0; j < RTR_N4 / 2; j++) { cs[j] = (float)cos(2 * PI_ * j / RTR_N4); sn[j] = (float)sin(2 * PI_ * j / RTR_N4); }
        for (int i = 0; i < RTR_N4; i++) { int v = 0; for (int b = 0; b < 12; b++) if (i & (1 << b)) v |= 1 << (11 - b); rev[i] = (uint16_t)v; }
        float t[RTR_PTS] = { 4 + 256, 1, 1, 1, 1, 5 + 256 }, hz[RTR_PTS] = { 500, 1000, 2000, 4000, 8000, 12000 }, z[RTR_PTS] = { 0, 0, 0, 0, 0, 0 }, q[RTR_PTS] = { 0.7f, 1, 1, 1, 1, 0.7f };
        Set(t, hz, z, q, 50, 50, 10, 120, 0);
    }

    /* the path starts anew: what follows the sound from moment to moment is forgotten */
    void Reset() { memset(ring, 0, sizeof(ring)); pos = 0; memset(r, 0, sizeof(r)); }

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
    void Set(const float* type, const float* hz, const float* db, const float* q, float dep, float shp, float att, float rel, float)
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
                double th = 2.0 * pow(2.0, -sv / 6.0); if (th < 0.25) th = 0.25;
                gate[k] = sv <= -12 ? 1e9f : (float)th;
            }
        }
        if (!made || shp != sharp)
        {
            sharp = shp;
            const double t = (shp < 0 ? 0 : shp > 100 ? 100 : shp) / 100.0;
            broad.Make(pow(0.4, t), RTR_MB);
            spr = (float)(2.5 - 1.0 * t);   /* 30.11: lines to each side, narrower with the finer frame (a bin is two lines now) */
        }
        depth = dep; attMs = att; relMs = rel;
        const double d = (dep < 0 ? 0 : dep > 100 ? 100 : dep) / 100.0;
        /* 02.12: «Сила» is the share of a line's rise taken off: 100 % = level with its neighbours, never deeper */
        frac = (float)d;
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

    /* one frame's spectrum in place (re, im: RTR_FFT points, the upper half the mirror of the lower).
       to: 1 on, 0 off (it glides); listen: what is cut goes out instead of what is left. */
    void Process(float* re, float* im, double to, bool listen)
    {
        { const double d = to - amt; amt += d > 0.15 ? 0.15 : d < -0.15 ? -0.15 : d; }                  /* ~70 ms */
        if (amt <= 0 && to <= 0) { memset(binCut, 0, sizeof(binCut)); memset(r, 0, sizeof(r)); return; }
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
            for (int k = 0; k < RTR_K4; k++)
            {
                const int ex = Hw(k) + 2, ja = broad.a[k], jb = broad.b[k];
                const int l2 = k - ex - 1, r1 = k + ex + 1;
                const int nl = l2 >= ja ? l2 - ja + 1 : 0, nr = jb >= r1 ? jb - r1 + 1 : 0;
                double v;
                if (nl >= 2 && nr >= 2) v = 0.5 * ((C[l2 + 1] - C[ja]) / nl + (C[jb + 1] - C[r1]) / nr);
                else if (nr >= 2) { const int r2 = r1 + 19 < jb ? r1 + 19 : jb; v = (C[r2 + 1] - C[r1]) / (r2 - r1 + 1); }
                else { R[k] = 1e30f; continue; }
                R[k] = v > 1e-30 ? (float)v : 1e-30f;
            }
        }
        /* what every line is to lose, dB (T is free again) */
        float* W = T;
        for (int k = 0; k < RTR_K4; k++)
        {
            W[k] = 0;
            const float rise = 10.f * log10f(P[k] / R[k]), th = gate[k];   /* how much the line stands out of its neighbours, dB */
            if (rise <= th) continue;
            /* exactly the rise, times «Сила»; coming in over the first 1 dB past the threshold so it does not click */
            const float in = rise - th < 1.f ? rise - th : 1.f;
            W[k] = frac * rise * in;
        }
        /* a line is five bins wide through the window, and its sides stand lower than its top: all of it loses what
           its top is to lose (the most of the two bins to each side), or the sides would stay and the line with them */
        for (int k = 0; k < RTR_K4; k++)
        {
            float m = W[k];
            for (int d = 1; d <= 2; d++) { if (k - d >= 0 && W[k - d] > m) m = W[k - d]; if (k + d < RTR_K4 && W[k + d] > m) m = W[k + d]; }   /* 02.12: two to each side again, the whole of the line through the window (with one its sides stayed and a line 12 dB over the rest could lose only 6 at «Сила» 100) */
            G[k] = m > 1e-4f ? expf(-0.23025851f * m) : 1.f;
        }
        const float a = (float)amt; const int reach = (int)ceilf(spr) - 1;
        float tot[RTR_BINS], wb[RTR_BINS];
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
            r[k] = want > r[k] ? aa * r[k] + (1 - aa) * want : ar * r[k] + (1 - ar) * want;
            tot[k] = r[k] * a;
            float g = tot[k] > 1e-4f ? expf(-0.11512925f * tot[k]) : 1.f;
            if (listen) g = 1 - g;
            re[k] *= g; im[k] *= g;
            if (k > 0 && k < RTR_FFT / 2) { re[RTR_FFT - k] *= g; im[RTR_FFT - k] *= g; }
        }
        for (int k = 0; k < RTR_BINS; k++) { const float held = binCut[k] * 0.5f; binCut[k] = tot[k] > held ? tot[k] : held; }
    }
};
