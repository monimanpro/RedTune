// «Резонансы» (28.11, the user: a dynamic suppressor of spectral resonances for the microphone, in the manner of
// Soothe 2 / Curves Equator, set like an equalizer). It works on the spectrum of the 48 kHz path's frame (the one the
// reverb remover uses: 20 ms every 10 ms, 513 bins of 47 Hz), after the denoiser, the room and the tone, so it adds no
// delay. The method was tried on recordings first: RedTune-devtools\denoiser\resoproto.py (the same arithmetic; its
// `check` compares the two), the numbers are in RedTune-devtools\REPORT-2026-11-28-resonance.md.
// Two parts, the second working on what the first leaves:
//   learned: every bin's level is averaged in dB over the frames with speech (all alike for the first thirty seconds
//     of speech, then each new one a three-thousandth). Over a long time a voice's harmonics and formants spread out, a
//     resonance of the microphone or of the room stays where it is. What stands out of that long-time spectrum's own
//     broad mean by more than a voice with no fault does (RTR_TS, from 240 speakers) is a peak when it tops 2.5 times
//     what voices differ by at that frequency (RTR_SD); then all of it that stands over a quarter of that goes, as
//     far as it hangs together with the top (found by a high line, taken down to a low one);
//   at once: the frame's own power spectrum, a little smoothed in time (20 ms), averaged along the frequency finely
//     (never under 7 bins: wide enough to span the gap between two harmonics, so a harmonic is not taken for a
//     resonance) against its broad mean (1.5 octaves, made of the fine one with its peaks clipped 2 dB over a first
//     pass, so a peak does not lift the level it is measured against). Where the fine one stands out by more than a
//     faultless voice's frame does on average (RTR_TI) plus the threshold, a share of the excess is taken off through
//     a knee; the cut moves in the attack time and lets go in the release time.
//   Means are of POWER, not of dB: under the top edge of a band-limited voice a mean of dB would read the silence
//   above as "everything around is quiet" and cut the edge.
// The sensitivity curve (six points written like the equalizer's bands) is added to both excesses: up = caught sooner
// there, and by the part that works at once also deeper (the learned part takes off what really stands out for good,
// no more: the curve only decides how small a lasting peak it notices); where the curve is 12 dB down or more
// nothing is cut at all.
// What it cannot do (measured): tell a weak resonance (6..9 dB) from a voice's own shape more than about half the
// time, anything under ~500 Hz (a steady pitch's harmonics look like peaks there), a comb from a desk's reflection.
// Nothing here allocates, locks or waits.
#pragma once
#include <math.h>
#include <string.h>
#include <stdint.h>
#include "rtreso_typ.h"

#define RTR_BINS  513
#define RTR_FFT   1024
#define RTR_PTS   6             /* the sensitivity curve's points */
#define RTR_CELLS 64            /* the picture for the page: cells from 200 Hz to 16 kHz, even on a log scale */
#define RTR_HZ    (48000.0 / RTR_FFT)

/* a mean along the frequency over `width` octaves around each bin, at least `minb` bins, the edge bins by their part */
struct RtrBox
{
    short a[RTR_BINS], b[RTR_BINS]; float wa[RTR_BINS], wb[RTR_BINS], inv[RTR_BINS];
    void Make(double width, double minb)
    {
        for (int k = 0; k < RTR_BINS; k++)
        {
            double lo = k * pow(2.0, -width / 2), hi = k * pow(2.0, width / 2);
            if (hi - lo < minb) { lo = k - minb / 2; hi = k + minb / 2; }
            if (lo < 0.5) lo = 0.5; if (hi > RTR_BINS - 0.5) hi = RTR_BINS - 0.5;
            if (hi - lo < 1) hi = lo + 1;
            int ja = (int)floor(lo + 0.5), jb = (int)ceil(hi - 0.5);
            if (jb > RTR_BINS - 1) jb = RTR_BINS - 1; if (ja > jb) ja = jb;
            auto part = [&](int j) { double t = (j + 0.5 < hi ? j + 0.5 : hi) - (j - 0.5 > lo ? j - 0.5 : lo); return t > 0 ? t : 0.0; };
            a[k] = (short)ja; b[k] = (short)jb; wa[k] = (float)part(ja); wb[k] = jb > ja ? (float)part(jb) : 0.f;
            double sum = wa[k] + wb[k] + (jb - ja > 1 ? jb - ja - 1 : 0);
            inv[k] = (float)(1.0 / sum);
        }
    }
    /* c: room for RTR_BINS + 1 running sums */
    void Apply(const float* x, float* y, double* c) const
    {
        c[0] = 0; for (int j = 0; j < RTR_BINS; j++) c[j + 1] = c[j] + x[j];
        for (int k = 0; k < RTR_BINS; k++)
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
    float depth, sharp, attMs, relMs, learn; bool made;
    float S[RTR_BINS], gate[RTR_BINS], ti[RTR_BINS];
    float thr, slope, aa, ar, learnK;
    RtrBox fine, broad, one;
    /* the state */
    float Pd[RTR_BINS], r[RTR_BINS], m[RTR_BINS], Cs[RTR_BINS], CsTo[RTR_BINS], gs[RTR_BINS];
    double pk, nv, lvl, qCur, qRing[8]; int qCnt, qI, loud; bool first, quietSet; uint32_t frame;
    double amt;                             /* 0..1: gliding in and out when it is switched */
    /* for the page: the whole cut and the learned part of it by cell, dB (the whole: the deepest lately) */
    float cellCut[RTR_CELLS], cellLearn[RTR_CELLS]; short cellA[RTR_CELLS], cellB[RTR_CELLS];
    /* scratch */
    float P[RTR_BINS], F[RTR_BINS], T[RTR_BINS], B[RTR_BINS]; double C[RTR_BINS + 1];

    void Init()
    {
        memset(this, 0, sizeof(*this));
        broad.Make(1.5, 21); one.Make(0.0, 1.0);
        for (int c = 0; c < RTR_CELLS; c++)
        {
            double f0 = 200.0 * pow(80.0, (double)c / RTR_CELLS), f1 = 200.0 * pow(80.0, (double)(c + 1) / RTR_CELLS);
            int ka = (int)floor(f0 / RTR_HZ + 0.5), kb = (int)floor(f1 / RTR_HZ + 0.5);
            if (kb >= RTR_BINS) kb = RTR_BINS - 1; if (ka > kb) ka = kb;
            cellA[c] = (short)ka; cellB[c] = (short)kb;
        }
        for (int k = 0; k < RTR_BINS; k++) gs[k] = 1;
        first = true;
        float t[RTR_PTS] = { 4 + 256, 1, 1, 1, 1, 5 + 256 }, hz[RTR_PTS] = { 500, 1000, 2000, 4000, 8000, 12000 }, z[RTR_PTS] = { 0, 0, 0, 0, 0, 0 }, q[RTR_PTS] = { 0.7f, 1, 1, 1, 1, 0.7f };
        Set(t, hz, z, q, 50, 50, 10, 120, 100);
    }

    /* the path starts anew: what follows the sound from moment to moment is forgotten, what was learned stays */
    void Reset() { memset(Pd, 0, sizeof(Pd)); memset(r, 0, sizeof(r)); first = true; }
    void Forget() { memset(m, 0, sizeof(m)); memset(Cs, 0, sizeof(Cs)); memset(CsTo, 0, sizeof(CsTo)); for (int k = 0; k < RTR_BINS; k++) gs[k] = 1; pk = 0; nv = 0; quietSet = false; }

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

    /* depth, sharpness, learned part: 0..100; attack, release: ms. Called on the sound thread when a setting moved. */
    void Set(const float* type, const float* hz, const float* db, const float* q, float dep, float shp, float att, float rel, float lrn)
    {
        bool pts = !made || memcmp(type, ptType, sizeof(ptType)) || memcmp(hz, ptHz, sizeof(ptHz)) || memcmp(db, ptDb, sizeof(ptDb)) || memcmp(q, ptQ, sizeof(ptQ));
        if (pts)
        {
            memcpy(ptType, type, sizeof(ptType)); memcpy(ptHz, hz, sizeof(ptHz)); memcpy(ptDb, db, sizeof(ptDb)); memcpy(ptQ, q, sizeof(ptQ));
            for (int k = 0; k < RTR_BINS; k++)
            {
                S[k] = (float)Curve(type, hz, db, q, k * RTR_HZ);
                double g = 1 + S[k] / 12.0; gate[k] = (float)(g < 0 ? 0 : g > 1 ? 1 : g);
            }
        }
        if (!made || shp != sharp)
        {
            sharp = shp;
            const double t = 2.0 * (shp < 0 ? 0 : shp > 100 ? 100 : shp) / 100.0;      /* 0..2 along RTR_WFS */
            fine.Make(RTR_WFS[0] * pow(2.0, -t), 7);
            const int j = t >= 1 ? 1 : 0; const double u = t - j;
            for (int k = 0; k < RTR_BINS; k++) ti[k] = (float)(RTR_TI[j][k] + (RTR_TI[j + 1][k] - RTR_TI[j][k]) * u);
        }
        depth = dep; attMs = att; relMs = rel; learn = lrn;
        const double d = (dep < 0 ? 0 : dep > 100 ? 100 : dep) / 100.0;
        thr = (float)(11.0 - 8.0 * d); slope = (float)(0.4 + 0.6 * d);      /* 50 %: 7 dB and 0.7, the setting the user chose by ear */
        aa = att > 0 ? (float)exp(-10.0 / att) : 0.f; ar = rel > 0 ? (float)exp(-10.0 / rel) : 0.f;
        learnK = (float)(1.2 * (lrn < 0 ? 0 : lrn > 100 ? 100 : lrn) / 100.0);
        made = true;
    }

    static inline float Knee(float e, float kn) { return e <= -kn / 2 ? 0.f : e >= kn / 2 ? e : (e + kn / 2) * (e + kn / 2) / (2 * kn); }

    /* the fine mean of x over its broad mean, dB, into F (the fine mean) and e */
    void Excess(const float* x, const RtrBox* fineBox, float* e)
    {
        fineBox->Apply(x, F, C); const float* f = F;
        broad.Apply(f, T, C);
        const float clip = 1.5848932f;                                      /* 2 dB */
        for (int k = 0; k < RTR_BINS; k++) { float t = T[k] * clip; T[k] = f[k] < t ? f[k] : t; }
        broad.Apply(T, B, C);
        for (int k = 0; k < RTR_BINS; k++) e[k] = 10.f * log10f(f[k] / B[k]);
    }

    /* one frame's spectrum in place (re, im: RTR_FFT points, the upper half the mirror of the lower).
       to: 1 on, 0 off (it glides); listen: what is cut goes out instead of what is left. */
    void Process(float* re, float* im, double to, bool listen)
    {
        { const double d = to - amt; amt += d > 0.15 ? 0.15 : d < -0.15 ? -0.15 : d; }                  /* ~70 ms */
        if (amt <= 0 && to <= 0) { for (int c = 0; c < RTR_CELLS; c++) cellCut[c] = cellLearn[c] = 0; return; }
        for (int k = 0; k < RTR_BINS; k++) P[k] = re[k] * re[k] + im[k] * im[k] + 1e-14f;
        frame++;
        float E[RTR_BINS];
        if (learnK > 0)
        {
            double e = 0; for (int k = 6; k < 213; k++) e += P[k];           /* 300 Hz .. 10 kHz */
            /* Which frames are speech (rewritten 28.11, an hour after the first install: with the microphone silent
               the learned part held 12 dB at 8.9 kHz. The test was "within 20 dB of the loudest lately", the loudest
               falling 0.43 dB a second: after a minute of silence the noise floor itself counted, and a flat floor
               less the template of a voice reads as peaks). Now a frame counts when it is
                 - a sound at all (digital silence, a muted microphone, says nothing about the quiet either),
                 - within 30 dB of the loudest, which falls 0.02 dB a second (by the bench: 20 dB leaves too few frames),
                 - 15 dB over the quiet: the lowest level of the last four seconds (eight halves of a second), so a
                   steady sound, however loud, stops counting once it has lasted that long.
               And when, after all that, a sound far louder (35 dB over the mean level of what was learned) lasts
               80 ms, what was learned came from something else, quieter: it starts anew. A knock is too short. */
            if (!quietSet) { qCur = 1e300; for (int i = 0; i < 8; i++) qRing[i] = 1e300; qCnt = 0; qI = 0; loud = 0; quietSet = true; }
            const bool sound = e > 1e-9;
            if (sound && e < qCur) qCur = e;
            double quiet = qCur; for (int i = 0; i < 8; i++) if (qRing[i] < quiet) quiet = qRing[i];
            if (nv > 0 && e > 3162.0 * exp(lvl)) { if (++loud >= 8) { nv = 0; loud = 0; } } else loud = 0;
            pk = e > pk * 0.99995395 ? e : pk * 0.99995395;
            if (sound && e > 0.001 * pk && e > 31.6 * quiet)
            {
                nv += 1;
                const float w = (float)(1.0 / (nv < 1 ? 1 : nv > 3000 ? 3000 : nv));
                for (int k = 0; k < RTR_BINS; k++) m[k] += w * (logf(P[k]) - m[k]);
                lvl += w * (log(e) - lvl);
            }
            if (++qCnt >= 50) { qRing[qI] = qCur; qI = (qI + 1) & 7; qCur = 1e300; qCnt = 0; }
            /* (28.11, seen on the user's own takes: a few seconds after a cold start the long-time spectrum is that of
               a few words, and this part cut 5..9 dB where nothing was wrong; and the effect starts cold whenever a
               program opens the microphone. So it begins to act only after 5 s of speech, in full after 15 s, and its
               high line stands at 3.5 times the voices' difference at first, coming down to 2.5 as 30 s are heard.) */
            double sure = (nv - 500) / 1000.0; sure = sure < 0 ? 0 : sure > 1 ? 1 : sure;
            const float hiK = 2.5f + (nv < 3000 ? (float)(1.0 - nv / 3000.0) : 0.f);
            float L[RTR_BINS]; for (int k = 0; k < RTR_BINS; k++) L[k] = expf(m[k]);
            Excess(L, &one, E);
            int k = 0;
            while (k < RTR_BINS)
            {
                const float lo0 = 0.25f * RTR_SD[k];
                if (!(E[k] - RTR_TS[k] + S[k] > lo0)) { CsTo[k] = 0; k++; continue; }
                /* a run of bins over the low line: it counts when one of them tops the high one */
                int j = k; bool top = false;
                while (j < RTR_BINS && E[j] - RTR_TS[j] + S[j] > 0.25f * RTR_SD[j]) { if (E[j] - RTR_TS[j] + S[j] > hiK * RTR_SD[j]) top = true; j++; }
                for (int i = k; i < j; i++)
                {
                    /* (28.11, the user had pulled a point up by 9.5 dB and got a lasting cut of 12 dB over an octave:
                       the curve makes this part CATCH a peak sooner, it does not deepen the cut. What goes is what
                       really stands out for good, without the curve's dB.) */
                    float c = top ? learnK * (E[i] - RTR_TS[i] - 0.25f * RTR_SD[i]) : 0.f;
                    CsTo[i] = (float)((c < 0 ? 0 : c > 12 ? 12 : c) * sure);
                }
                k = j;
            }
        }
        else memset(CsTo, 0, sizeof(CsTo));
        for (int k = 0; k < RTR_BINS; k++)
        {
            Cs[k] += 0.12f * (CsTo[k] - Cs[k]);
            gs[k] = Cs[k] > 1e-4f ? expf(-0.23025851f * Cs[k]) : 1.f;
            const float p2 = P[k] * gs[k];
            Pd[k] = first ? p2 : 0.60653066f * Pd[k] + 0.39346934f * p2;     /* 20 ms */
        }
        first = false;
        Excess(Pd, &fine, E);
        for (int c = 0; c < RTR_CELLS; c++) { cellCut[c] *= 0.8f; cellLearn[c] = 0; }
        const float a = (float)amt;
        float tot[RTR_BINS];
        for (int k = 0; k < RTR_BINS; k++)
        {
            float want = slope * Knee(E[k] - ti[k] + S[k] - thr, 3.f); if (want > 15) want = 15;
            want *= gate[k];
            r[k] = want > r[k] ? aa * r[k] + (1 - aa) * want : ar * r[k] + (1 - ar) * want;
            tot[k] = (r[k] + Cs[k]) * a;
            float g = tot[k] > 1e-4f ? expf(-0.11512925f * tot[k]) : 1.f;
            if (listen) g = 1 - g;
            re[k] *= g; im[k] *= g;
            if (k > 0 && k < RTR_FFT / 2) { re[RTR_FFT - k] *= g; im[RTR_FFT - k] *= g; }
        }
        for (int c = 0; c < RTR_CELLS; c++)
            for (int k = cellA[c]; k <= cellB[c]; k++)
            {
                if (tot[k] > cellCut[c]) cellCut[c] = tot[k];
                if (Cs[k] * a > cellLearn[c]) cellLearn[c] = Cs[k] * a;
            }
    }
};
