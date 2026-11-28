// Red Tune's own denoiser: a small recurrent network trained by us (RedTune-devtools\denoiser), run by this code.
// 27.11.2026. Plain C++ with nothing of Windows in it; nothing here allocates, locks or waits, so it runs on the
// sound thread. The weights come from rtnet_weights.h, written by the training folder's export.py.
//
// How it works, one block (480 samples, 10 ms at 48 kHz) at a time:
//   - the block and the one before make a frame of 960 under a square-root Hann window, padded to 1024 and transformed
//     (the reverb remover's framing in rtdsp.h: with all gains at 1 the sound comes out exactly as it went in);
//   - the frame's power is gathered into RTN_NB bands (triangles between the centres RTN_CENTRE: two bins wide up to
//     about 1.7 kHz, on the ear's scale above), each band's level in dB is measured against its own running mean of
//     one second: the picture is the same on a quiet microphone and on a loud one;
//   - the network sees three frames of that picture (the one before, the one in question, the one after: 10 ms of
//     look-ahead), remembers what the noise has been like in two recurrent layers and answers with a gain 0..1 for
//     every band of the frame in question;
//   - the gains slide linearly from one band's centre to the next across the bins of that frame's spectrum, which is
//     transformed back, windowed again and overlap-added.
// What comes out of Process() is the block from two calls before (one for the overlap, one for the look-ahead): the
// same delay RNNoise has in rtdsp.h.
// 27.11, stage 2 (weights with RTN_ROOM): the network answers twice. The first gain takes the noise off and leaves the
// voice as the room gave it; the second, the room's gain, takes off the room's tail as well (it was trained against
// the voice with only the direct sound and the first 50 ms of the room). Each has a strength of its own, dn and rm,
// 0..1: a band goes out times (1 + dn (noise gain - 1)) (1 + rm (room gain - 1)). With both at 0 the network is not
// asked at all and the sound comes out exactly as it went in, two blocks late.
// 28.11, stage 3 (weights with RTN_TONE): a third answer, the microphone's tone: a gain 0..4 (up to +12 dB) per band
// that brings the voice of a poor microphone towards what a studio one would have recorded. It is not used frame by
// frame: a microphone's tone does not change from word to word, and a gain that may lift 12 dB must not move with the
// sound. The frames that hold the voice (their power between 280 Hz and 4 kHz, the noise taken off, within 15 dB of
// the loudest lately) are averaged in dB: all alike for the first hundred (a second of speech), then each new one a
// hundredth (model.tone_hold does the same sums). A band goes out times (1 + tn (tone - 1)) as well, tn 0..1.
// 28.11, 04:00 (weights with RTN_TONE 2, r19): the first such answer was weak, and for a plain reason: the network is
// fed every band against its own running mean, so it never sees the long-time tilt of the spectrum, the very thing a
// microphone's tone is. The third answer now reads that tilt too (voiceDb: every band's level with the noise taken
// off, averaged over the same frames with the voice, less its mean over the voice's bands, model.tone_shape), beside
// the network's memory, through a hidden layer of its own (RTN_OUT3A).
// The PyTorch side (rtn\dsp.py, rtn\model.py) does the same sums; RedTune-devtools\denoiser\cpp\netcheck.cpp runs both on
// one recording and compares them sample for sample.
#pragma once
#include <math.h>
#include <stdint.h>
#include <string.h>
#include <immintrin.h>
#include "rtnet_weights.h"

#define RTN_BLOCK 480
#define RTN_WIN   960
#define RTN_FFT   1024
#define RTN_BINS  513

struct RtNet
{
    /* tables, made by Init (off the sound thread) */
    float win[RTN_WIN], cosT[RTN_FFT / 2], sinT[RTN_FFT / 2]; uint16_t rev[RTN_FFT];
    /* the sound: the block before, the half frame waiting for its other half, the spectrum waiting for its gains */
    float prev[RTN_BLOCK], olap[RTN_BLOCK], heldRe[RTN_BINS], heldIm[RTN_BINS];
    float re[RTN_FFT], im[RTN_FFT];
    /* the picture: three frames of it (oldest first), the bands' running means */
    float feat[3 * RTN_NB], mean[RTN_NB];
    /* the network's memory */
    float h1[RTN_H], h2[RTN_H];
    float gain[RTN_NB];             /* the last answer (for meters and the bench) */
    float room[RTN_NB];             /* the last answer about the room (1 everywhere without RTN_ROOM or with rm 0) */
    float tone[RTN_NB];             /* the tone's answer as it is used: the slow one (1 everywhere before any voice) */
    float toneLog[RTN_NB], tonePk, toneN;   /* its mean in natural logs, the voice's peak power lately, the frames counted */
    float dbHeld[RTN_NB];           /* the bands' levels of the frame waiting for its gains, dB */
    float voiceDb[RTN_NB];          /* the voice's long-time spectrum: those levels with the noise's answer on them, averaged as the tone is */
    float bandE;                    /* the power of the frame that went out, 280 Hz .. 4 kHz, the noise taken off and the room
                                       left: what the reverb remover reads the room's time from (rtdsp.h, RoomTime) */
    bool idle;                      /* the network was not asked for the last frame: its memory is of older sound */
    uint32_t frames;

    void Init()
    {
        memset(this, 0, sizeof(*this));
        const double pi = 3.14159265358979323846;
        for (int j = 0; j < RTN_WIN; j++) win[j] = (float)sqrt(0.5 - 0.5 * cos(2 * pi * j / RTN_WIN));
        for (int j = 0; j < RTN_FFT / 2; j++) { cosT[j] = (float)cos(2 * pi * j / RTN_FFT); sinT[j] = (float)sin(2 * pi * j / RTN_FFT); }
        for (int b = 0; b < RTN_NB; b++) tone[b] = 1;
        for (int i = 0; i < RTN_FFT; i++) { int r = 0; for (int b = 0; b < 10; b++) if (i & (1 << b)) r |= 1 << (9 - b); rev[i] = (uint16_t)r; }
    }

    /* the sound starts anew (the tables stay) */
    void Reset()
    {
        memset(prev, 0, sizeof(prev)); memset(olap, 0, sizeof(olap)); memset(heldRe, 0, sizeof(heldRe)); memset(heldIm, 0, sizeof(heldIm));
        memset(feat, 0, sizeof(feat)); memset(mean, 0, sizeof(mean)); memset(h1, 0, sizeof(h1)); memset(h2, 0, sizeof(h2));
        memset(gain, 0, sizeof(gain)); for (int b = 0; b < RTN_NB; b++) room[b] = 1; bandE = 0; idle = false; frames = 0;
        for (int b = 0; b < RTN_NB; b++) tone[b] = 1; memset(toneLog, 0, sizeof(toneLog)); tonePk = toneN = 0;
        memset(dbHeld, 0, sizeof(dbHeld)); memset(voiceDb, 0, sizeof(voiceDb));
    }

    void Fft(float* r, float* i, bool inverse) const
    {
        for (int a = 0; a < RTN_FFT; a++) { int b = rev[a]; if (a < b) { float t = r[a]; r[a] = r[b]; r[b] = t; t = i[a]; i[a] = i[b]; i[b] = t; } }
        for (int len = 2; len <= RTN_FFT; len <<= 1)
        {
            int half = len >> 1, step = RTN_FFT / len;
            for (int a = 0; a < RTN_FFT; a += len)
                for (int j = 0; j < half; j++)
                {
                    float wr = cosT[j * step], wi = inverse ? sinT[j * step] : -sinT[j * step];
                    float* ar = r + a + j; float* ai = i + a + j; float* br = ar + half; float* bi = ai + half;
                    float xr = *br * wr - *bi * wi, xi = *br * wi + *bi * wr;
                    *br = *ar - xr; *bi = *ai - xi; *ar += xr; *ai += xi;
                }
        }
    }

    /* y = W x + b, W row by row (rows x cols). Eight products at a time (AVX2 with FMA: every Ryzen has both). */
    static void MatVec(const float* w, const float* b, const float* x, int rows, int cols, float* y)
    {
        for (int r = 0; r < rows; r++, w += cols)
        {
            __m256 s0 = _mm256_setzero_ps(), s1 = _mm256_setzero_ps();
            int c = 0;
            for (; c + 16 <= cols; c += 16)
            {
                s0 = _mm256_fmadd_ps(_mm256_loadu_ps(w + c), _mm256_loadu_ps(x + c), s0);
                s1 = _mm256_fmadd_ps(_mm256_loadu_ps(w + c + 8), _mm256_loadu_ps(x + c + 8), s1);
            }
            for (; c + 8 <= cols; c += 8) s0 = _mm256_fmadd_ps(_mm256_loadu_ps(w + c), _mm256_loadu_ps(x + c), s0);
            s0 = _mm256_add_ps(s0, s1);
            __m128 q = _mm_add_ps(_mm256_castps256_ps128(s0), _mm256_extractf128_ps(s0, 1));
            q = _mm_add_ps(q, _mm_movehl_ps(q, q)); q = _mm_add_ss(q, _mm_shuffle_ps(q, q, 1));
            float s = _mm_cvtss_f32(q);
            for (; c < cols; c++) s += w[c] * x[c];
            y[r] = s + b[r];
        }
        _mm256_zeroupper();
    }

    static inline float Sig(float v) { return 1.0f / (1.0f + expf(-v)); }

    /* one step of a recurrent layer (a GRU as PyTorch counts it: reset, update, new) */
    static void Gru(const float* wi, const float* wh, const float* bi, const float* bh, const float* x, int nx, float* h)
    {
        float a[3 * RTN_H], b[3 * RTN_H];
        MatVec(wi, bi, x, 3 * RTN_H, nx, a);
        MatVec(wh, bh, h, 3 * RTN_H, RTN_H, b);
        for (int i = 0; i < RTN_H; i++)
        {
            float r = Sig(a[i] + b[i]), z = Sig(a[RTN_H + i] + b[RTN_H + i]);
            float n = tanhf(a[2 * RTN_H + i] + r * b[2 * RTN_H + i]);
            h[i] = (1.0f - z) * n + z * h[i];
        }
    }

    /* one block in, the block from two calls before out (in and out may be the same buffer); dn, rm, tn: the strengths
       of the three answers, 0..1 (see the top of the file) */
    void Process(const float* in, float* out, float dn = 1.0f, float rm = 0.0f, float tn = 0.0f)
    {
        /* the frame and its spectrum */
        for (int j = 0; j < RTN_BLOCK; j++) { re[j] = prev[j] * win[j]; re[RTN_BLOCK + j] = in[j] * win[RTN_BLOCK + j]; }
        for (int j = RTN_WIN; j < RTN_FFT; j++) re[j] = 0;
        memset(im, 0, sizeof(im));
        memcpy(prev, in, sizeof(prev));
        Fft(re, im, false);

        /* the picture of this frame, behind the two before it */
        memmove(feat, feat + RTN_NB, 2 * RTN_NB * sizeof(float));
        float* x = feat + 2 * RTN_NB;
        float dbNow[RTN_NB];
        {
            double e[RTN_NB]; for (int b = 0; b < RTN_NB; b++) e[b] = 0;
            for (int b = 0; b + 1 < RTN_NB; b++)
            {
                const int lo = RTN_CENTRE[b], hi = RTN_CENTRE[b + 1];
                for (int k = lo; k < hi; k++)
                {
                    const float t = (float)((double)(k - lo) / (hi - lo));
                    const double p = (double)re[k] * re[k] + (double)im[k] * im[k];
                    e[b] += (1.0f - t) * p; e[b + 1] += t * p;
                }
            }
            e[RTN_NB - 1] += (double)re[RTN_BINS - 1] * re[RTN_BINS - 1] + (double)im[RTN_BINS - 1] * im[RTN_BINS - 1];
            for (int b = 0; b < RTN_NB; b++)
            {
                float db = (float)(10.0 * log10(e[b] + 1e-20)); if (db < RTN_FLOOR_DB) db = RTN_FLOOR_DB;
                if (!frames) mean[b] = db;
                dbNow[b] = db;
                mean[b] = RTN_MEAN_KEEP * mean[b] + (1.0f - RTN_MEAN_KEEP) * db;
                x[b] = (db - mean[b]) * (1.0f / 40.0f);
            }
        }

        if (frames)
        {
            /* the network's answer for the frame before this one. Not asked while all strengths are 0; asked again, it
               starts from an empty memory (what it remembers is of sound long gone) */
            float gn[RTN_NB], gr[RTN_NB];       /* what each answer does to a band at its strength (gr: the room and the tone) */
#ifndef RTN_TONE
            tn = 0;
#endif
            if (dn > 0 || rm > 0 || tn > 0)
            {
                if (idle) { memset(h1, 0, sizeof(h1)); memset(h2, 0, sizeof(h2)); idle = false; }
                float cat[3 * RTN_H];
                MatVec(RTN_IN_W, RTN_IN_B, feat, RTN_H, 3 * RTN_NB, cat);
                for (int i = 0; i < RTN_H; i++) cat[i] = tanhf(cat[i]);
                Gru(RTN_G1_WI, RTN_G1_WH, RTN_G1_BI, RTN_G1_BH, cat, RTN_H, h1);
                Gru(RTN_G2_WI, RTN_G2_WH, RTN_G2_BI, RTN_G2_BH, h1, RTN_H, h2);
                memcpy(cat + RTN_H, h1, sizeof(h1)); memcpy(cat + 2 * RTN_H, h2, sizeof(h2));
                MatVec(RTN_OUT_W, RTN_OUT_B, cat, RTN_NB, 3 * RTN_H, gain);
                for (int b = 0; b < RTN_NB; b++) { gain[b] = Sig(gain[b]); gn[b] = 1.0f + dn * (gain[b] - 1.0f); gr[b] = 1.0f; room[b] = 1.0f; }
#ifdef RTN_ROOM
                if (rm > 0)
                {
                    MatVec(RTN_OUT2_W, RTN_OUT2_B, cat, RTN_NB, 3 * RTN_H, room);
                    for (int b = 0; b < RTN_NB; b++) { room[b] = Sig(room[b]); gr[b] = 1.0f + rm * (room[b] - 1.0f); }
                }
#endif
#ifdef RTN_TONE
                if (tn > 0)
                {
                    /* does this frame hold the voice? its power in the voice's bins with the whole first answer on it */
                    float ev = 0;
                    for (int b = 0; b + 1 < RTN_NB && RTN_CENTRE[b] <= 85; b++)
                    {
                        const int lo = RTN_CENTRE[b], hi = RTN_CENTRE[b + 1];
                        for (int k = lo < 6 ? 6 : lo; k < hi && k <= 85; k++)
                        {
                            const float t = (float)((double)(k - lo) / (hi - lo));
                            const float g = (1.0f - t) * gain[b] + t * gain[b + 1];
                            const float xr = heldRe[k] * g, xi = heldIm[k] * g;
                            ev += xr * xr + xi * xi;
                        }
                    }
                    tonePk = ev > tonePk * 0.999f ? ev : tonePk * 0.999f;
                    if (ev > 0.03f * tonePk)
                    {
                        float t3[RTN_NB];
                        toneN += 1.0f;
                        const float a = 1.0f / toneN > 0.01f ? 1.0f / toneN : 0.01f;
#if RTN_TONE >= 2
                        {
                            float in3[3 * RTN_H + RTN_NB], hid[RTN_TH];
                            memcpy(in3, cat, sizeof(cat));
                            float m = 0; int nm = 0;
                            for (int b = 0; b < RTN_NB; b++)
                            {
                                const float g = gain[b] < 1e-3f ? 1e-3f : gain[b];
                                voiceDb[b] += a * (dbHeld[b] + 20.0f * log10f(g) - voiceDb[b]);
                                if (RTN_CENTRE[b] >= 6 && RTN_CENTRE[b] <= 85) { m += voiceDb[b]; nm++; }
                            }
                            m /= (float)nm;
                            for (int b = 0; b < RTN_NB; b++)
                            {
                                float v = (voiceDb[b] - m) * (1.0f / 20.0f);
                                in3[3 * RTN_H + b] = v < -3.0f ? -3.0f : v > 3.0f ? 3.0f : v;
                            }
                            MatVec(RTN_OUT3A_W, RTN_OUT3A_B, in3, RTN_TH, 3 * RTN_H + RTN_NB, hid);
                            for (int i = 0; i < RTN_TH; i++) if (hid[i] < 0) hid[i] = 0;
                            MatVec(RTN_OUT3_W, RTN_OUT3_B, hid, RTN_NB, RTN_TH, t3);
                        }
#else
                        MatVec(RTN_OUT3_W, RTN_OUT3_B, cat, RTN_NB, 3 * RTN_H, t3);
#endif
                        for (int b = 0; b < RTN_NB; b++)
                        {
                            float v = RTN_TONE_MAX * Sig(t3[b]); if (v < 1e-3f) v = 1e-3f;
                            toneLog[b] += a * (logf(v) - toneLog[b]);
                            tone[b] = expf(toneLog[b]);
                        }
                    }
                    for (int b = 0; b < RTN_NB; b++) gr[b] *= 1.0f + tn * (tone[b] - 1.0f);
                }
#endif
            }
            else { idle = true; for (int b = 0; b < RTN_NB; b++) { gain[b] = 0; room[b] = 1.0f; gn[b] = gr[b] = 1.0f; } }

            /* onto that frame's spectrum, and back to sound */
            float wr[RTN_FFT], wi[RTN_FFT];
            double e = 0;
            for (int b = 0; b + 1 < RTN_NB; b++)
            {
                const int lo = RTN_CENTRE[b], hi = RTN_CENTRE[b + 1];
                for (int k = lo; k < hi; k++)
                {
                    const float t = (float)((double)(k - lo) / (hi - lo));
                    const float g = (1.0f - t) * gn[b] + t * gn[b + 1];
                    const float r = (1.0f - t) * gr[b] + t * gr[b + 1];
                    wr[k] = heldRe[k] * g; wi[k] = heldIm[k] * g;
                    if (k >= 6 && k <= 85) e += (double)wr[k] * wr[k] + (double)wi[k] * wi[k];
                    wr[k] *= r; wi[k] *= r;
                }
            }
            bandE = (float)e;
            wr[RTN_BINS - 1] = heldRe[RTN_BINS - 1] * gn[RTN_NB - 1] * gr[RTN_NB - 1]; wi[RTN_BINS - 1] = heldIm[RTN_BINS - 1] * gn[RTN_NB - 1] * gr[RTN_NB - 1];
            for (int k = 1; k < RTN_FFT / 2; k++) { wr[RTN_FFT - k] = wr[k]; wi[RTN_FFT - k] = -wi[k]; }
            Fft(wr, wi, true);
            for (int j = 0; j < RTN_BLOCK; j++)
            {
                const float a = wr[j] * (1.0f / RTN_FFT) * win[j] + olap[j];
                olap[j] = wr[RTN_BLOCK + j] * (1.0f / RTN_FFT) * win[RTN_BLOCK + j];
                out[j] = a;
            }
        }
        else memset(out, 0, RTN_BLOCK * sizeof(float));

        memcpy(heldRe, re, sizeof(heldRe)); memcpy(heldIm, im, sizeof(heldIm)); memcpy(dbHeld, dbNow, sizeof(dbHeld));
        frames++;
    }
};
