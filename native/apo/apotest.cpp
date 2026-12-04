// The test bench of the sound effect. Part 1 runs the processing (rtdsp.h) on sines and noise and compares it with
// what the formulas say. Part 2 loads RedTuneApo.dll the way Windows does (class factory, Initialize, LockForProcess,
// APOProcess) with a shared file of its own, without installing anything.
//   apotest.exe [RedTuneApo.dll] [scratch folder]      exit code = the number of failed checks
#include <windows.h>
#include <mmdeviceapi.h>
#include <audioenginebaseapo.h>
#include <audiomediatype.h>
#include <xmmintrin.h>
#include <stdio.h>
#include <stdlib.h>
#include <complex>
#include <vector>
#include "rtdsp.h"
#pragma comment(lib, "winmm.lib")   // timeBeginPeriod: the real-pace run of DeepFilterNet

static int g_fail = 0;
static void Check(bool ok, const char* what, const char* fmt = "", ...)
{
    char more[256] = ""; va_list va; va_start(va, fmt); vsnprintf(more, sizeof(more), fmt, va); va_end(va);
    printf("%s  %s  %s\n", ok ? "ok  " : "FAIL", what, more);
    if (!ok) g_fail++;
}

// 22.11: how much of a core something takes depends on the machine: on GitHub Actions' runner (slower, shared) the
// figure is printed but not judged — v0.4.8's first build failed on «dfn: 10.2 % of one core» against a 10 % limit
// that this laptop meets with room to spare. The same rule as the paint-time limits of the program's own checks.
static void CheckCost(bool ok, const char* what, const char* fmt, double v)
{
    char ci[8] = ""; GetEnvironmentVariableA("GITHUB_ACTIONS", ci, sizeof(ci));
    if (!ok && lstrcmpiA(ci, "true") == 0) { printf("note  %s  ", what); printf(fmt, v); printf("  (not judged on the CI runner)\n"); return; }
    Check(ok, what, fmt, v);
}

static const double PI = 3.14159265358979323846;

// the same curve the page draws (src\AudioFx.cs, Response): each band as its analogue prototype, frequency warped
static double Analytic(const RtaParams& p, double f, double rate)
{
    std::complex<double> h = rtd_db2lin(p.preampDb);
    for (int i = 0; i < RTA_BANDS; i++)
    {
        const RtaBand& b = p.bands[i];
        if (b.type == RTA_OFF) continue;
        /* 21.11: the band's sections by its slope (rtd_plan) */
        RtdSec sec[RTD_STAGES]; int n = rtd_plan(b.type, b.freq, b.gainDb, b.q, rate, sec);
        for (int j = 0; j < n; j++)
        {
        double q = sec[j].q;
        double A = pow(10.0, sec[j].g / 40.0), g = tan(PI * sec[j].f / rate), k = 1.0 / q, m0 = 1, m1 = 0, m2 = 0;
        switch (sec[j].type)
        {
        case RTA_BELL: k = 1.0 / (q * A); m1 = k * (A * A - 1); break;
        case RTA_LOWSHELF: g /= sqrt(A); m1 = k * (A - 1); m2 = A * A - 1; break;
        case RTA_HIGHSHELF: g *= sqrt(A); m0 = A * A; m1 = k * (1 - A) * A; m2 = 1 - A * A; break;
        case RTA_HIGHPASS: m1 = -k; m2 = -1; break;
        case RTA_LOWPASS: m0 = 0; m2 = 1; break;
        case RTA_NOTCH: m1 = -k; break;
        }
        std::complex<double> s(0, tan(PI * f / rate) / g), d = s * s + k * s + 1.0;
        h *= m0 + (m1 * s + m2) / d;
        }
    }
    return 20 * log10(abs(h));
}

static RtaParams Blank()
{
    RtaParams p; memset(&p, 0, sizeof(p));
    p.ratio = 1; p.mixPct = 100; p.attackMs = 10; p.releaseMs = 150; p.ceilDb = -0.1f; p.kneeDb = 0;
    p.chrAmt = p.c2ChrAmt = 100;   /* 02.12: the models' own harmonics as the page starts them */
    for (int i = 0; i < RTA_BANDS; i++) { p.bands[i].freq = 1000; p.bands[i].q = 0.707f; }
    for (int i = 0; i < 2; i++) { p.cb[i].ratio = 1; p.cb[i].attackMs = 10; p.cb[i].releaseMs = 150; }
    return p;
}

// every part of the compressor gets the settings of the first (the two-part compressor as it was before the parts had their own)
static RtaParams Alike(RtaParams p)
{
    for (int i = 0; i < 2; i++) { RtaCompBand b = { p.thrDb, p.ratio, p.attackMs, p.releaseMs, p.kneeDb, p.makeupDb }; p.cb[i] = b; }
    return p;
}

// the level of a tone of frequency f in the last second of a stereo recording, dB
static double ToneDb(const std::vector<float>& buf, int n, double f)
{
    double re = 0, im = 0; for (int i = n - 48000; i < n; i++) { double ph = 2 * PI * f * i / 48000.0; re += buf[2 * i] * cos(ph); im += buf[2 * i] * sin(ph); }
    return 20 * log10(sqrt(re * re + im * im) / 24000 + 1e-12);
}

static void Band(RtaParams& p, int i, uint32_t type, float f, float g, float q) { p.bands[i].type = type; p.bands[i].freq = f; p.bands[i].gainDb = g; p.bands[i].q = q; }

// steady level of a sine through the effect, dB re the input level (stereo, both channels alike)
static double SineGain(RtDsp& d, double f, double amp, double seconds, double* outPeakDb = NULL)
{
    int n = (int)(d.rate * seconds), settle = n / 2;
    std::vector<float> buf(2 * 512);
    double sum = 0, peak = 0; int count = 0, t = 0;
    while (t < n)
    {
        int k = n - t < 512 ? n - t : 512;
        for (int i = 0; i < k; i++) { float v = (float)(amp * sin(2 * PI * f * (t + i) / d.rate)); buf[2 * i] = buf[2 * i + 1] = v; }
        d.Process(buf.data(), buf.data(), k);
        for (int i = 0; i < k; i++) if (t + i >= settle) { sum += (double)buf[2 * i] * buf[2 * i]; count++; if (fabs(buf[2 * i]) > peak) peak = fabs(buf[2 * i]); }
        t += k;
    }
    if (outPeakDb) *outPeakDb = 20 * log10(peak > 1e-12 ? peak : 1e-12);
    return 10 * log10(sum / count * 2 / (amp * amp));
}

static unsigned g_rng = 12345;
static float Noise() { g_rng = g_rng * 1664525u + 1013904223u; return (float)((int)(g_rng >> 8) - 8388608) / 8388608.f; }

static void TestDsp()
{
    printf("--- the processing ---\n");
    const double rates[] = { 44100, 48000, 96000, 192000 };
    const double freqs[] = { 20, 50, 100, 200, 500, 1000, 2000, 3000, 5000, 8000, 12000, 16000 };
    RtaParams eq = Blank(); eq.flags = RTA_ON | RTA_EQ; eq.preampDb = -3;
    Band(eq, 0, RTA_HIGHPASS, 30, 0, 0.707f); Band(eq, 1, RTA_LOWSHELF, 100, 6, 0.7f); Band(eq, 2, RTA_BELL, 1000, -8, 2);
    Band(eq, 3, RTA_BELL, 3000, 5, 1); Band(eq, 4, RTA_HIGHSHELF, 8000, 4, 0.7f); Band(eq, 5, RTA_NOTCH, 5000, 0, 8);
    for (double rate : rates)
    {
        double worst = 0;
        for (double f : freqs)
        {
            RtDsp* d = new RtDsp; d->Init(rate, 2); d->Set(&eq);
            double got = SineGain(*d, f, 0.05, 1.0), want = Analytic(eq, f, rate);
            if (want > -60 && fabs(got - want) > worst) worst = fabs(got - want);
            if (rate == 48000) printf("      %6.0f Hz  measured %7.2f dB  formula %7.2f dB\n", f, got, want);
            delete d;
        }
        char name[64]; sprintf(name, "equalizer vs formula at %.0f Hz", rate);
        Check(worst < 0.05, name, "(worst %.3f dB)", worst);
    }

    // 21.11, the slopes of the cuts: 12..48 dB/oct against the formula, and an 8th-order Butterworth where it must be
    {
        double worst = 0, at500 = 0, at1k = 0, lp = 0;
        for (int n = 1; n <= 4; n++)
            for (double f : freqs)
            {
                uint32_t sl = (uint32_t)(n - 1) << 8;
                RtaParams c = Blank(); c.flags = RTA_ON | RTA_EQ; Band(c, 0, RTA_HIGHPASS | sl, 1000, 0, 0.707f); Band(c, 1, RTA_LOWPASS | sl, 12000, 0, 0.707f);
                Band(c, 2, RTA_LOWSHELF | sl, 150, 6, 0.707f); Band(c, 3, RTA_BELL | sl, 2500, -7, 1.2f); Band(c, 4, RTA_HIGHSHELF | sl, 6000, 4, 0.707f); Band(c, 5, RTA_NOTCH | sl, 400, 0, 6);
                RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&c);
                double got = SineGain(*d, f, 0.05, 1.0), want = Analytic(c, f, 48000);
                if (want > -70 && fabs(got - want) > worst) worst = fabs(got - want);
                delete d;
            }
        RtaParams c = Blank(); Band(c, 0, RTA_HIGHPASS | (3u << 8), 1000, 0, 0.707f);
        at500 = Analytic(c, 500, 48000); at1k = Analytic(c, 1000, 48000);
        Band(c, 0, RTA_LOWPASS | (2u << 8), 1000, 0, 0.707f); lp = Analytic(c, 2000, 48000);
        Check(worst < 0.05, "slopes 1..4 of every kind vs formula (cuts, shelves, a bell, a notch)", "(worst %.3f dB)", worst);
        Check(fabs(at500 + 48.2) < 0.3 && fabs(at1k + 3.01) < 0.05 && fabs(lp + 36.1) < 0.3, "cut slopes: Butterworth shapes",
              "48 dB/oct: %.1f dB an octave under, %.2f dB at the frequency; 36 dB/oct low cut %.1f dB an octave over", at500, at1k, lp);
        /* a slope changed while sound plays: no NaN, no burst */
        /* the straight bell: the frequency keeps the gain, the top is flatter and the sides steeper than the smooth bell's */
        {
            bool ok = true; double worstPeak = 0, edgeS = 0, edgeT = 0, farS = 0, farT = 0;
            for (int n = 2; n <= 4; n++) for (int gs = -1; gs <= 1; gs += 2)
            {
                RtaParams b = Blank(); Band(b, 0, RTA_BELL | ((uint32_t)(n - 1) << 8), 1000, 12.f * gs, 1.f);
                double pk = Analytic(b, 1000, 48000); if (fabs(pk - 12 * gs) > worstPeak) worstPeak = fabs(pk - 12 * gs);
                if (n == 3 && gs == 1)
                {
                    RtaParams sm = Blank(); Band(sm, 0, RTA_BELL, 1000, 12, 1.f);
                    edgeS = Analytic(sm, 1000 * pow(2, 0.4), 48000); edgeT = Analytic(b, 1000 * pow(2, 0.4), 48000);
                    farS = Analytic(sm, 1000 * pow(2, 2.0), 48000); farT = Analytic(b, 1000 * pow(2, 2.0), 48000);
                }
            }
            ok = worstPeak < 0.6 && edgeT > edgeS + 1 && farT < farS - 0.5;
            Check(ok, "straight bell: the gain at the frequency, a flat top, steep sides", "peak off by %.2f dB at most; 0.4 oct out %.1f vs %.1f dB (smooth); 2 oct out %.1f vs %.1f dB", worstPeak, edgeT, edgeS, farT, farS);
        }
        RtaParams s = Blank(); s.flags = RTA_ON | RTA_EQ; Band(s, 0, RTA_HIGHPASS, 200, 0, 0.707f);
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&s); double pk = 0;
        std::vector<float> buf(2 * 480); g_rng = 3;
        for (int t = 0; t < 100; t++)
        {
            if (t % 20 == 10) { s.bands[0].type = RTA_HIGHPASS | ((uint32_t)((t / 20) % 4) << 8); d->Set(&s); }
            for (int i = 0; i < 480; i++) buf[2 * i] = buf[2 * i + 1] = 0.25f * Noise();
            d->Process(buf.data(), buf.data(), 480);
            for (float v : buf) { if (!(v == v)) pk = 1e9; else if (fabs(v) > pk) pk = fabs(v); }
        }
        delete d;
        Check(pk < 1.0, "cut slopes: switching the slope while noise plays stays in range", "peak %.2f", pk);
    }

    // compressor: the level that comes out for the level that goes in
    for (int kneeCase = 0; kneeCase < 2; kneeCase++)
    {
        RtaParams c = Blank(); c.flags = RTA_ON | RTA_COMP; c.thrDb = -20; c.ratio = 4; c.kneeDb = kneeCase ? 6.f : 0.f; c.attackMs = 1; c.releaseMs = 800; c.makeupDb = 3;
        double worst = 0;
        for (int in = -40; in <= 0; in += 5)
        {
            RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&c);
            double outPeak; SineGain(*d, 1000, pow(10.0, in / 20.0), 3.0, &outPeak);
            double over = in - c.thrDb, gr;
            if (2 * over < -c.kneeDb) gr = 0; else if (c.kneeDb > 0 && 2 * over <= c.kneeDb) gr = (1 / c.ratio - 1) * (over + c.kneeDb / 2) * (over + c.kneeDb / 2) / (2 * c.kneeDb); else gr = (1 / c.ratio - 1) * over;
            double want = in + gr + c.makeupDb;
            if (fabs(outPeak - want) > worst) worst = fabs(outPeak - want);
            if (!kneeCase) printf("      in %4d dB  out %7.2f dB  expected %7.2f dB\n", in, outPeak, want);
            delete d;
        }
        Check(worst < 0.6, kneeCase ? "compressor curve, knee 6 dB" : "compressor curve, hard knee", "(worst %.2f dB)", worst);
    }

    // limiter: a +15 dB boost on full-scale noise and on single spikes never leaves above the ceiling
    {
        RtaParams l = Blank(); l.flags = RTA_ON | RTA_EQ | RTA_LIMIT; l.preampDb = 15; l.ceilDb = -1; Band(l, 0, RTA_BELL, 100, 12, 1);
        const double ceil = pow(10.0, -1 / 20.0);
        for (double rate : rates)
        {
            RtDsp* d = new RtDsp; d->Init(rate, 2); d->Set(&l);
            std::vector<float> buf(2 * 480); double top = 0; long over = 0;
            const int total = (int)(rate * 6 / 480);
            for (int blk = 0; blk < total; blk++)
            {
                for (int i = 0; i < 480; i++)
                {
                    float v = blk < total / 2 ? Noise() : ((blk * 480 + i) % 997 == 0 ? 1.f : 0.001f * Noise());
                    buf[2 * i] = v; buf[2 * i + 1] = blk % 2 ? -v : Noise();
                }
                d->Process(buf.data(), buf.data(), 480);
                if (blk * 480 > rate * 0.5) for (float v : buf) { if (fabs(v) > top) top = fabs(v); if (fabs(v) > ceil * 1.00001) over++; }
            }
            char name[64]; sprintf(name, "limiter ceiling at %.0f Hz", rate);
            Check(over == 0 && top > ceil * 0.7, name, "(top %.5f, ceiling %.5f, over %ld)", top, ceil, over);
            delete d;
        }
    }

    // 02.12 (was 19.11's «the compressor's level is taken before the equalizer», copied from Nahimic: with a raised bass
    // the limiter got what the compressor never saw, the user's speakers rasped): an output device's compressor reads the
    // sound it squeezes, after the equalizer, with no flag sent
    {
        RtaParams c = Blank(); c.flags = RTA_ON | RTA_EQ | RTA_COMP; c.thrDb = -30; c.ratio = 2; c.kneeDb = 0; c.attackMs = 5; c.releaseMs = 1000;
        Band(c, 0, RTA_LOWSHELF, 400, 12, 0.7f);
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&c);
        double outPeak; SineGain(*d, 100, 0.1, 3.0, &outPeak);
        double eq = Analytic(c, 100, 48000), lv = -20 + eq, want = lv - (lv + 30) / 2; // the equalized level over the threshold, half of it off at 2:1
        Check(fabs(outPeak - want) < 0.15, "the equalizer drives the compressor (it reads what it squeezes)", "(out %.2f dB, expected %.2f dB, equalizer %+.2f dB)", outPeak, want, eq);
        delete d;
    }

    // 02.12 (the clean compressor is a plain one now: no look-ahead, the attack and the release as the dials say): a jump
    // from quiet to loud is caught at the attack (3 ms: within 10 ms the sound is near the settled level), and a steady
    // 50 Hz tone stays clean under a release long against its period (a short release moves the gain within each wave
    // and bends low notes, as in any compressor that follows peaks: that is the dial's to choose)
    {
        RtaParams c = Blank(); c.flags = RTA_ON | RTA_COMP; c.thrDb = -36; c.ratio = 2; c.kneeDb = 0; c.attackMs = 3; c.releaseMs = 40;
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&c);
        const int n = 48000 * 2; std::vector<float> buf(2 * n);
        for (int i = 0; i < n; i++) { double a = i < 48000 ? 0.01 : 0.316; buf[2 * i] = buf[2 * i + 1] = (float)(a * sin(2 * PI * 1000 * i / 48000.0)); }
        d->Process(buf.data(), buf.data(), n);
        int lat = d->Latency(); double top = 0, settled = 0;
        for (int i = n - 4800; i < n; i++) if (fabs(buf[2 * i]) > settled) settled = fabs(buf[2 * i]);
        for (int i = 48000 + lat + 480; i < 48000 + lat + 4800; i++) if (fabs(buf[2 * i]) > top) top = fabs(buf[2 * i]);   /* from 10 ms after the jump */
        double first = 0; for (int i = 48000 + lat; i < 48000 + lat + 48; i++) if (fabs(buf[2 * i]) > first) first = fabs(buf[2 * i]);   /* its first millisecond */
        double over = 20 * log10(top / settled), level = 20 * log10(settled), burst = 20 * log10(first / settled);
        Check(over < 2.0 && burst > 6 && fabs(level - (-10 - 13)) < 1.0, "a jump to loud: caught at the attack, no look-ahead", "(the first ms %.1f dB over the settled %.2f dB, from 10 ms on %.2f dB over)", burst, level, over);
        delete d;

        c.releaseMs = 2000;
        d = new RtDsp; d->Init(48000, 2); d->Set(&c);
        const int m = 48000 * 3; std::vector<float> low(2 * m);
        for (int i = 0; i < m; i++) low[2 * i] = low[2 * i + 1] = (float)(0.2 * sin(2 * PI * 50 * i / 48000.0));
        d->Process(low.data(), low.data(), m);
        // the tone and its 3rd harmonic over the last second (a whole number of periods)
        double amp[2];
        for (int h = 0; h < 2; h++) { double re = 0, im = 0, f = h ? 150 : 50; for (int i = m - 48000; i < m; i++) { double p = 2 * PI * f * i / 48000.0; re += low[2 * i] * cos(p); im += low[2 * i] * sin(p); } amp[h] = sqrt(re * re + im * im) / 24000; }
        double h3 = 20 * log10(amp[1] / amp[0]);
        Check(h3 < -50, "a 50 Hz tone under compression stays clean with a long release", "(3rd harmonic %.0f dB, release 2 s)", h3);
        delete d;
    }

    // 19.11: the compressor in two parts (the bass apart)
    {
        RtaParams c = Blank(); c.flags = RTA_ON | RTA_COMP; c.thrDb = 0; c.ratio = 2; c.kneeDb = 0; c.splitHz = 280; c = Alike(c);
        double worst = 0;
        for (double f : { 40.0, 100.0, 200.0, 280.0, 400.0, 1000.0, 5000.0, 15000.0 })
        {
            RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&c);
            double g = SineGain(*d, f, 0.05, 1.0); if (fabs(g) > worst) worst = fabs(g);
            delete d;
        }
        Check(worst < 0.02, "in two parts: the halves add back to an even level", "(worst %.4f dB)", worst);

        for (int parts = 1; parts <= 2; parts++)
        {
            RtaParams p = Blank(); p.flags = RTA_ON | RTA_COMP; p.thrDb = -36; p.ratio = 2; p.kneeDb = 0; p.attackMs = 3; p.releaseMs = 2000; p.splitHz = parts == 2 ? 280.f : 0.f; p = Alike(p);
            RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&p);
            const int n = 48000 * 3; std::vector<float> buf(2 * n);
            for (int i = 0; i < n; i++) buf[2 * i] = buf[2 * i + 1] = (float)(0.1 * sin(2 * PI * 1000 * i / 48000.0) + 0.5 * sin(2 * PI * 60 * i / 48000.0));
            d->Process(buf.data(), buf.data(), n);
            double lvl[2];
            for (int h = 0; h < 2; h++) { double re = 0, im = 0, f = h ? 60 : 1000; for (int i = n - 48000; i < n; i++) { double ph = 2 * PI * f * i / 48000.0; re += buf[2 * i] * cos(ph); im += buf[2 * i] * sin(ph); } lvl[h] = 20 * log10(sqrt(re * re + im * im) / 24000); }
            // one part: both tones under one gain, set by the peak of their sum (0.6: -4.44 dB -> 15.78 dB off). Two parts: 1 kHz at -20 loses 8 dB, 60 Hz at -6.02 loses 14.99 dB
            double want1k = parts == 2 ? -28.0 : -20 - 15.78, want60 = parts == 2 ? -6.02 - 14.99 : -6.02 - 15.78;
            Check(fabs(lvl[0] - want1k) < 0.3 && fabs(lvl[1] - want60) < 0.3, parts == 2 ? "in two parts: a loud bass note leaves the 1 kHz tone alone" : "in one part: the bass note turns the 1 kHz tone down too",
                "(1 kHz %.2f dB, expected %.2f; 60 Hz %.2f dB, expected %.2f)", lvl[0], want1k, lvl[1], want60);
            delete d;
        }
    }

    // 02.12 (was 19.11's «the bass part keeps under the ceiling by itself», a hidden cap copied from Nahimic, removed on the
    // user's word): in two parts the bass is squeezed by its own curve and nothing else, and a 1 kHz tone beside it is not
    // turned down with it
    {
        RtaParams p = Blank(); p.flags = RTA_ON | RTA_EQ | RTA_COMP; p.thrDb = -10; p.ratio = 2; p.kneeDb = 0; p.attackMs = 3; p.releaseMs = 2000; p.splitHz = 280; p.ceilDb = -1; p = Alike(p);
        Band(p, 0, RTA_LOWSHELF, 300, 12, 0.7f);
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&p);
        const int n = 48000 * 12; std::vector<float> buf(2 * n);
        for (int i = 0; i < n; i++) buf[2 * i] = buf[2 * i + 1] = (float)(0.05 * sin(2 * PI * 1000 * i / 48000.0) + 0.5 * sin(2 * PI * 60 * i / 48000.0));
        d->Process(buf.data(), buf.data(), n);
        double lvl[2];
        for (int h = 0; h < 2; h++) { double re = 0, im = 0, f = h ? 60 : 1000; for (int i = n - 48000; i < n; i++) { double ph = 2 * PI * f * i / 48000.0; re += buf[2 * i] * cos(ph); im += buf[2 * i] * sin(ph); } lvl[h] = 20 * log10(sqrt(re * re + im * im) / 24000); }
        double eq1k = Analytic(p, 1000, 48000);
        // 60 Hz: -6 dB + the equalizer's gain there, then 2:1 over -10 dB. 1 kHz at -26 dB is under the threshold: only the equalizer's own change
        const double in60 = -6.02 + Analytic(p, 60, 48000), want60 = in60 - (in60 + 10) / 2;
        Check(fabs(lvl[1] - want60) < 0.4 && fabs(lvl[0] - (-26.02 + eq1k)) < 0.3, "in two parts: the bass squeezed by its own curve only",
            "(60 Hz %.2f dB, expected %.2f; 1 kHz %.2f dB, expected %.2f)", lvl[1], want60, lvl[0], -26.02 + eq1k);
        delete d;
    }

    // 19.11: three parts with settings of their own
    {
        // with nothing to squeeze the three parts add back to the whole sound at an even level, the splits included
        RtaParams c = Blank(); c.flags = RTA_ON | RTA_COMP; c.splitHz = 250; c.split2Hz = 4000;
        double worst = 0;
        for (double f : { 40.0, 120.0, 250.0, 500.0, 1000.0, 2500.0, 4000.0, 6000.0, 15000.0 })
        {
            RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&c);
            double g = SineGain(*d, f, 0.05, 1.0); if (fabs(g) > worst) worst = fabs(g);
            delete d;
        }
        Check(worst < 0.02, "in three parts: they add back to an even level", "(worst %.4f dB)", worst);

        // three tones, one in each part, each part with its own threshold and ratio (no knee, a sine reads as its peak):
        //   (tones well away from the splits, and 100 Hz fits the 20 ms window a whole number of times)
        //   100 Hz at -6.02: bass -20, 4:1 -> 13.98 over, 10.49 off;  1 kHz at -20: middle -30, 2:1 -> 10 over, 5 off, +3 after;
        //   12 kHz at -26.02: top -40, 3:1 -> 13.98 over, 9.32 off
        RtaParams p = Blank(); p.flags = RTA_ON | RTA_COMP; p.splitHz = 300; p.split2Hz = 4000; p.attackMs = 1; p.releaseMs = 2000;
        p.thrDb = -20; p.ratio = 4; p.kneeDb = 0;
        RtaCompBand mid = { -30, 2, 1, 2000, 0, 3 }, top = { -40, 3, 1, 2000, 0, 0 }; p.cb[0] = mid; p.cb[1] = top;
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&p);
        const int n = 48000 * 3; std::vector<float> buf(2 * n);
        for (int i = 0; i < n; i++) buf[2 * i] = buf[2 * i + 1] = (float)(0.5 * sin(2 * PI * 100 * i / 48000.0) + 0.1 * sin(2 * PI * 1000 * i / 48000.0) + 0.05 * sin(2 * PI * 11000 * i / 48000.0));
        d->Process(buf.data(), buf.data(), n);
        double l60 = ToneDb(buf, n, 100), l1k = ToneDb(buf, n, 1000), l9k = ToneDb(buf, n, 11000);
        Check(fabs(l60 - (-6.02 - 10.49)) < 0.3 && fabs(l1k - (-20 - 5 + 3)) < 0.3 && fabs(l9k - (-26.02 - 9.32)) < 0.3, "in three parts: each part by its own settings",
            "(100 Hz %.2f dB, expected -16.51; 1 kHz %.2f dB, expected -22.00; 12 kHz %.2f dB, expected -35.34)", l60, l1k, l9k);
        // the meters per part: what each part takes off and the level it reads
        Check(fabs(d->bandGr[0] + 10.49) < 0.4 && fabs(d->bandGr[1] + 5) < 0.4 && fabs(d->bandGr[2] + 9.32) < 0.4 && fabs(d->bandLv[0] + 6.02) < 0.4 && fabs(d->bandLv[1] + 20) < 0.4 && fabs(d->bandLv[2] + 26.02) < 0.4,
            "in three parts: the meters of each part", "(gain %.2f / %.2f / %.2f dB, level %.2f / %.2f / %.2f dB)", d->bandGr[0], d->bandGr[1], d->bandGr[2], d->bandLv[0], d->bandLv[1], d->bandLv[2]);
        delete d;

        // two parts: the half above the split goes by the top's settings, the middle's are not used
        RtaParams q = Blank(); q.flags = RTA_ON | RTA_COMP; q.splitHz = 250; q.attackMs = 1; q.releaseMs = 2000; q.thrDb = -20; q.ratio = 4; q.kneeDb = 0;
        RtaCompBand unused = { -60, 20, 3, 2000, 0, 0 }; q.cb[0] = unused; q.cb[1] = mid;
        d = new RtDsp; d->Init(48000, 2); d->Set(&q);
        for (int i = 0; i < n; i++) buf[2 * i] = buf[2 * i + 1] = (float)(0.5 * sin(2 * PI * 60 * i / 48000.0) + 0.1 * sin(2 * PI * 1000 * i / 48000.0));
        d->Process(buf.data(), buf.data(), n);
        l60 = ToneDb(buf, n, 60); l1k = ToneDb(buf, n, 1000);
        Check(fabs(l60 - (-6.02 - 10.49)) < 0.3 && fabs(l1k - (-20 - 5 + 3)) < 0.3, "in two parts: the upper half by the top's settings",
            "(60 Hz %.2f dB, expected -16.51; 1 kHz %.2f dB, expected -22.00)", l60, l1k);
        delete d;

        // 19.11, listening to the parts. Two parts, the top silent: the bass as before, of the 1 kHz tone only what the
        // crossover lets into the bass part (two octaves above the split: about 48 dB down)
        RtaParams qm = q; qm.mute = 4;
        d = new RtDsp; d->Init(48000, 2); d->Set(&qm);
        for (int i = 0; i < n; i++) buf[2 * i] = buf[2 * i + 1] = (float)(0.5 * sin(2 * PI * 60 * i / 48000.0) + 0.1 * sin(2 * PI * 1000 * i / 48000.0));
        d->Process(buf.data(), buf.data(), n);
        l60 = ToneDb(buf, n, 60); l1k = ToneDb(buf, n, 1000);
        Check(fabs(l60 - (-16.51)) < 0.3 && l1k < -60, "listening, two parts: the top silent, the bass as before", "(60 Hz %.2f dB, expected -16.51; 1 kHz %.2f dB, under -60 expected)", l60, l1k);
        delete d;

        // three parts with the three tones of before: the middle silent (mute), then only the top left (solo of the top)
        for (int pass = 0; pass < 2; pass++)
        {
            RtaParams pm = p; pm.mute = pass == 0 ? 2u : 3u;
            d = new RtDsp; d->Init(48000, 2); d->Set(&pm);
            for (int i = 0; i < n; i++) buf[2 * i] = buf[2 * i + 1] = (float)(0.5 * sin(2 * PI * 100 * i / 48000.0) + 0.1 * sin(2 * PI * 1000 * i / 48000.0) + 0.05 * sin(2 * PI * 11000 * i / 48000.0));
            d->Process(buf.data(), buf.data(), n);
            double a = ToneDb(buf, n, 100), b = ToneDb(buf, n, 1000), c9 = ToneDb(buf, n, 11000);
            if (pass == 0) Check(fabs(a - (-16.51)) < 0.3 && b < -55 && fabs(c9 - (-35.34)) < 0.3 && fabs(d->bandLv[1] + 20) < 0.4, "listening, three parts: the middle silent, the bass and the top as before, the middle's meter lives on",
                "(100 Hz %.2f dB, expected -16.51; 1 kHz %.2f dB, under -55 expected; 12 kHz %.2f dB, expected -35.34; the middle reads %.2f dB)", a, b, c9, d->bandLv[1]);
            else Check(a < -80 && b < -55 && fabs(c9 - (-35.34)) < 0.3, "listening, three parts: only the top left",
                "(100 Hz %.2f dB, under -80 expected; 1 kHz %.2f dB, under -55 expected; 12 kHz %.2f dB, expected -35.34)", a, b, c9);
            delete d;
        }

        // one part: there is nothing to make silent, whatever the bits say
        {
            RtaParams one = Blank(); one.flags = RTA_ON | RTA_COMP; one.mute = 7;
            RtDsp* d1 = new RtDsp; d1->Init(48000, 2); d1->Set(&one);
            double g = SineGain(*d1, 1000, 0.05, 1.0);
            Check(fabs(g) < 0.02, "listening, one part: the bits change nothing", "(1 kHz %.4f dB)", g);
            delete d1;
        }

        // switching a part off while the sound plays: no click — the 1 kHz tone goes down smoothly (no step between two
        // samples larger than the tone's own steepest slope)
        {
            RtaParams on = p; on.thrDb = 0; on.cb[0].thrDb = 0; on.cb[1].thrDb = 0; on.cb[0].makeupDb = 0;
            RtDsp* d2 = new RtDsp; d2->Init(48000, 2); d2->Set(&on);
            const int half = 48000; std::vector<float> t(2 * 2 * half);
            for (int i = 0; i < 2 * half; i++) t[2 * i] = t[2 * i + 1] = (float)(0.5 * sin(2 * PI * 1000 * i / 48000.0));
            d2->Process(t.data(), t.data(), half);
            on.mute = 2; d2->Set(&on);
            d2->Process(t.data() + 2 * half, t.data() + 2 * half, half);
            double step = 0; for (int i = half - 2000; i < 2 * half - 1; i++) { double s2 = fabs(t[2 * (i + 1)] - t[2 * i]); if (s2 > step) step = s2; }
            // (what is left: the part of the tone the crossovers let into the bass and the top, about 40 dB under it)
            double slope = 0.5 * 2 * PI * 1000 / 48000.0, tail = 0; for (int i = 2 * half - 4800; i < 2 * half; i++) if (fabs(t[2 * i]) > tail) tail = fabs(t[2 * i]);
            Check(step < slope * 1.1 && tail < 0.008, "listening: a part switched off while it plays goes down without a click",
                "(the largest step %.4f, the tone's own %.4f; what is left of it %.5f)", step, slope, tail);
            delete d2;
        }
    }

    // off: the same samples, late by the look-ahead
    {
        RtDsp* d = new RtDsp; d->Init(48000, 2); RtaParams off = Blank(); d->Set(&off);
        int n = 4800, lat = d->Latency(); std::vector<float> in(2 * n), out(2 * n);
        for (auto& v : in) v = Noise();
        d->Process(in.data(), out.data(), n);
        bool same = true; for (int i = lat; i < n && same; i++) same = out[2 * i] == in[2 * (i - lat)] && out[2 * i + 1] == in[2 * (i - lat) + 1];
        Check(same, "switched off: bit for bit", "(late by %d samples)", lat);
        delete d;
    }

    // settings that move while the sound plays: no step bigger than the sine's own steepest step, with a margin
    {
        RtDsp* d = new RtDsp; d->Init(48000, 2);
        RtaParams a = Blank(); a.flags = RTA_ON | RTA_EQ | RTA_COMP | RTA_LIMIT; d->Set(&a);
        const double f = 100, amp = 0.2; std::vector<float> buf(2 * 480); double prev = 0, worst = 0; bool first = true; long t = 0;
        // steepest step of the loudest the sine gets (+12 dB): 2*pi*f/rate*amp*4
        double steady = 2 * PI * f / 48000 * amp * 4;
        for (int blk = 0; blk < 300; blk++)
        {
            RtaParams p = Blank(); p.flags = RTA_ON | RTA_EQ | RTA_COMP | RTA_LIMIT;
            int phase = blk / 30;
            if (phase % 2) Band(p, 0, RTA_BELL, 100, 12, 1);
            if (phase % 3 == 1) Band(p, 1, RTA_LOWSHELF, 200, -9, 0.7f);
            if (phase == 5) p.flags = 0; if (phase == 7) p.flags = RTA_ON | RTA_EQ;
            if (phase == 8) { p.preampDb = 6; Band(p, 2, RTA_HIGHSHELF, 4000, 8, 0.7f); }
            if (phase == 2 || phase == 3 || phase == 9) { p.splitHz = phase == 3 ? 400.f : 250.f; p.thrDb = -30; p.ratio = 3; p = Alike(p); }
            // 19.11: the third part comes, moves and goes while the sound plays, with settings of its own
            if (phase == 3 || phase == 4) { p.splitHz = 250; p.split2Hz = phase == 3 ? 3000.f : 5000.f; p.thrDb = -30; p.ratio = 3; p.cb[0].thrDb = -40; p.cb[0].ratio = 4; p.cb[1].thrDb = -20; p.cb[1].ratio = 2; p.cb[1].makeupDb = 3; }
            d->Set(&p);
            for (int i = 0; i < 480; i++, t++) buf[2 * i] = buf[2 * i + 1] = (float)(amp * sin(2 * PI * f * t / 48000));
            d->Process(buf.data(), buf.data(), 480);
            for (int i = 0; i < 480; i++) { if (!first && fabs(buf[2 * i] - prev) > worst) worst = fabs(buf[2 * i] - prev); prev = buf[2 * i]; first = false; }
        }
        Check(worst < steady * 1.5, "moving settings: no clicks", "(biggest step %.5f, a plain sine's %.5f)", worst, steady);
        delete d;
    }

    // a bad number in the input does not stay
    {
        RtDsp* d = new RtDsp; d->Init(48000, 2); RtaParams p = Blank(); p.flags = RTA_ON | RTA_EQ | RTA_COMP | RTA_LIMIT; Band(p, 0, RTA_BELL, 500, 6, 1); d->Set(&p);
        std::vector<float> buf(2 * 480); bool finite = true;
        for (int blk = 0; blk < 50; blk++)
        {
            for (auto& v : buf) v = 0.1f * Noise();
            if (blk == 10) { buf[100] = (float)NAN; buf[201] = (float)INFINITY; }
            d->Process(buf.data(), buf.data(), 480);
            for (float v : buf) if (!(v == v) || fabs(v) > 4) finite = false;
        }
        double g = SineGain(*d, 500, 0.05, 1.0);
        Check(finite && d->faults >= 1 && fabs(g - 6) < 0.1, "a broken sample: silence, then back to work", "(faults %u, gain after %.2f dB)", d->faults, g);
        delete d;
    }

    // bad settings from the file
    {
        RtaParams p; memset(&p, 0xFF, sizeof(p)); p.flags = RTA_ON | RTA_EQ | RTA_COMP | RTA_LIMIT;
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&p);
        std::vector<float> buf(2 * 480); bool finite = true;
        for (int blk = 0; blk < 20; blk++) { for (auto& v : buf) v = 0.5f * Noise(); d->Process(buf.data(), buf.data(), 480); for (float v : buf) if (!(v == v) || fabs(v) > 1.001f) finite = false; }
        Check(finite, "garbage settings: still sane sound");
        delete d;
    }

    // how much of one core it takes
    {
        RtDsp* d = new RtDsp; d->Init(48000, 2); RtaParams p = Blank(); p.flags = RTA_ON | RTA_EQ | RTA_COMP | RTA_LIMIT; p.thrDb = -24; p.ratio = 4;
        for (int i = 0; i < 10; i++) Band(p, i, RTA_BELL, 50.f * (float)pow(2.0, i), (i % 2 ? 4.f : -4.f), 1.4f);
        d->Set(&p);
        std::vector<float> buf(2 * 480); for (auto& v : buf) v = 0.3f * Noise();
        LARGE_INTEGER f, t0, t1; QueryPerformanceFrequency(&f); QueryPerformanceCounter(&t0);
        const int blocks = 6000; // 60 s of sound
        for (int blk = 0; blk < blocks; blk++) { buf[0] = 0.3f * Noise(); d->Process(buf.data(), buf.data(), 480); }
        QueryPerformanceCounter(&t1);
        double sec = (double)(t1.QuadPart - t0.QuadPart) / f.QuadPart;
        CheckCost(sec < 6, "speed: 10 bands + compressor + limiter, stereo 48 kHz", "(%.2f%% of one core)", sec / 60 * 100);
        p.splitHz = 250; p.split2Hz = 4000; p = Alike(p); d->Set(&p);
        QueryPerformanceCounter(&t0);
        for (int blk = 0; blk < blocks; blk++) { buf[0] = 0.3f * Noise(); d->Process(buf.data(), buf.data(), 480); }
        QueryPerformanceCounter(&t1);
        sec = (double)(t1.QuadPart - t0.QuadPart) / f.QuadPart;
        CheckCost(sec < 6, "speed: the same with the compressor in three parts", "(%.2f%% of one core)", sec / 60 * 100);
        delete d;
    }
}

// How clean the limiter is, in numbers (19.11). A limiter is heard when its gain moves with the wave itself: a bass
// note pushed over the ceiling comes out bent (harmonics), and everything else playing with it gets a rough edge
// (the bass note's rhythm printed on a high tone: side tones around it). And a ceiling kept only at the samples lets
// the real wave between them go over it, which the converter then clips.
static double Level(const std::vector<float>& x, int from, int to, double f, double rate)
{
    double re = 0, im = 0; for (int i = from; i < to; i++) { double p = 2 * PI * f * i / rate; re += x[2 * i] * cos(p); im += x[2 * i] * sin(p); }
    return sqrt(re * re + im * im) / (to - from) * 2;
}

// the highest point of the real wave (16 points per sample, a long windowed sinc), left channel, samples [from, to)
static double TruePeak(const std::vector<float>& x, int from, int to)
{
    const int half = 32; double top = 0;
    for (int i = from + half; i < to - half; i++)
        for (int p = 0; p < 16; p++)
        {
            double s = 0, frac = p / 16.0;
            for (int k = -half + 1; k <= half; k++)
            {
                double d = k - frac, w = 0.5 + 0.5 * cos(PI * d / half), sinc = fabs(d) < 1e-9 ? 1 : sin(PI * d) / (PI * d);
                s += x[2 * (i + k)] * sinc * w;
            }
            if (fabs(s) > top) top = fabs(s);
        }
    return top;
}

static void TestLimiterQuality()
{
    printf("--- how clean the limiter is ---\n");
    const double rate = 48000, ceilDb = -1, ceil = pow(10.0, ceilDb / 20);
    RtaParams l = Blank(); l.flags = RTA_ON | RTA_LIMIT; l.ceilDb = (float)ceilDb;
    const int n = 48000 * 4;

    // a 50 Hz note 6 dB over the ceiling: its harmonics 2..12 against the note
    {
        RtDsp* d = new RtDsp; d->Init(rate, 2); d->Set(&l);
        std::vector<float> buf(2 * n); for (int i = 0; i < n; i++) buf[2 * i] = buf[2 * i + 1] = (float)(2.0 * ceil * sin(2 * PI * 50 * i / rate));
        d->Process(buf.data(), buf.data(), n);
        double f1 = Level(buf, n - 48000, n, 50, rate), h = 0; for (int k = 2; k <= 12; k++) { double a = Level(buf, n - 48000, n, 50.0 * k, rate); h += a * a; }
        double thd = 20 * log10(sqrt(h) / f1);
        Check(thd < -55, "a bass note 6 dB over the ceiling comes out unbent", "(harmonics %.1f dB under the note, the note at %.2f dB)", -thd, 20 * log10(f1));
        delete d;
    }
    // the same note with a quiet 3 kHz tone beside it: the side tones the limiter prints around the 3 kHz
    {
        RtDsp* d = new RtDsp; d->Init(rate, 2); d->Set(&l);
        std::vector<float> buf(2 * n); for (int i = 0; i < n; i++) buf[2 * i] = buf[2 * i + 1] = (float)(1.8 * ceil * sin(2 * PI * 50 * i / rate) + 0.1 * sin(2 * PI * 3000 * i / rate));
        d->Process(buf.data(), buf.data(), n);
        double f1 = Level(buf, n - 48000, n, 3000, rate), s = 0; for (int k = 1; k <= 6; k++) for (int sg = -1; sg <= 1; sg += 2) { double a = Level(buf, n - 48000, n, 3000 + sg * 50.0 * k, rate); s += a * a; }
        double side = 20 * log10(sqrt(s) / f1);
        Check(side < -50, "a tone beside that bass note keeps a clean edge", "(side tones %.1f dB under the tone)", -side);
        delete d;
    }
    // the real wave between the samples: a tone at a quarter of the rate whose samples miss its tops by 3 dB, and loud noise
    {
        RtDsp* d = new RtDsp; d->Init(rate, 2); d->Set(&l);
        std::vector<float> buf(2 * n); for (int i = 0; i < n; i++) buf[2 * i] = buf[2 * i + 1] = (float)(1.5 * sin(2 * PI * 12000 * i / rate + PI / 4));
        d->Process(buf.data(), buf.data(), n);
        double tp = 20 * log10(TruePeak(buf, n - 9600, n));
        double tpn[2];
        for (int white = 0; white < 2; white++)
        {
            RtaParams q = l; if (!white) { q.flags |= RTA_EQ; Band(q, 0, RTA_LOWPASS, 16000, 0, 0.54f); Band(q, 1, RTA_LOWPASS, 16000, 0, 1.31f); }
            RtDsp* e = new RtDsp; e->Init(rate, 2); e->Set(&q);
            std::vector<float> nz(2 * n); for (int i = 0; i < n; i++) { nz[2 * i] = 3 * Noise(); nz[2 * i + 1] = 3 * Noise(); }
            e->Process(nz.data(), nz.data(), n);
            tpn[white] = 20 * log10(TruePeak(nz, n - 24000, n));
            delete e;
        }
        Check(tp < ceilDb + 0.1 && tpn[0] < ceilDb + 0.3, "the wave between the samples stays under the ceiling too", "(ceiling %.1f dB; tone at a quarter of the rate %.2f dB, loud noise up to 16 kHz %.2f dB; white noise up to 24 kHz %.2f dB)", ceilDb, tp, tpn[0], tpn[1]);
        delete d;
    }
    // two seconds of a bass note 6 dB over the ceiling, then quiet sound: the limiter lets go of it
    {
        RtDsp* d = new RtDsp; d->Init(rate, 2); d->Set(&l);
        const int m = 48000 * 10; std::vector<float> buf(2 * m);
        for (int i = 0; i < m; i++) buf[2 * i] = buf[2 * i + 1] = (float)(i < 96000 ? 2.0 * ceil * sin(2 * PI * 50 * i / rate) : 0.1 * sin(2 * PI * 1000 * i / rate));
        d->Process(buf.data(), buf.data(), m);
        double a1 = 20 * log10(Level(buf, 96000 + 48000, 96000 + 48000 + 4800, 1000, rate) / 0.1), a6 = 20 * log10(Level(buf, 96000 + 6 * 48000, 96000 + 6 * 48000 + 4800, 1000, rate) / 0.1);
        Check(a1 > -4.0 && a6 > -0.2, "the limiter lets go after a loud passage", "(the quiet sound is %.2f dB down 1 s after it, %.2f dB after 6 s)", a1, a6);
        delete d;
    }
    // one loud hit in quiet sound: how soon the quiet sound is back
    {
        RtDsp* d = new RtDsp; d->Init(rate, 2); d->Set(&l);
        std::vector<float> buf(2 * n);
        for (int i = 0; i < n; i++) { double a = (i >= 96000 && i < 96240) ? 3.0 : 0.1; buf[2 * i] = buf[2 * i + 1] = (float)(a * sin(2 * PI * 1000 * i / rate)); }
        d->Process(buf.data(), buf.data(), n);
        int lat = d->Latency();
        double a50 = 20 * log10(Level(buf, 96240 + lat + 2400 - 240, 96240 + lat + 2400 + 240, 1000, rate) / 0.1);
        double a200 = 20 * log10(Level(buf, 96240 + lat + 9600 - 240, 96240 + lat + 9600 + 240, 1000, rate) / 0.1);
        Check(a50 > -3.5 && a200 > -1.3, "after one loud hit the quiet sound is back at once", "(%.2f dB after 50 ms, %.2f dB after 200 ms)", a50, a200);
        delete d;
    }
}

// {E4B6C2A1-7F3D-4C58-9B1E-5A2D8C6F0E37}
static const GUID CLSID_RedTuneApo = { 0xe4b6c2a1, 0x7f3d, 0x4c58, { 0x9b, 0x1e, 0x5a, 0x2d, 0x8c, 0x6f, 0x0e, 0x37 } };
static const GUID kTestEndpoint = { 0x11112222, 0x3333, 0x4444, { 1, 2, 3, 4, 5, 6, 7, 8 } };

static void WriteParams(RtaSlot* s, const RtaParams& p)
{
    InterlockedIncrement(&s->seq); s->p = p; InterlockedIncrement(&s->seq);
}

static void TestApo(const wchar_t* dll, const wchar_t* dir)
{
    printf("--- the effect as Windows loads it ---\n");
    HMODULE m = LoadLibraryW(dll);
    if (!m) { Check(false, "RedTuneApo.dll loads", "(error %lu)", GetLastError()); return; }
    typedef HRESULT(__stdcall* GetClass)(REFCLSID, REFIID, void**);
    typedef void(__stdcall* Hook)(const wchar_t*, const GUID*);
    GetClass getClass = (GetClass)GetProcAddress(m, "DllGetClassObject"); Hook hook = (Hook)GetProcAddress(m, "RtaTestHook");
    Check(getClass && hook, "exports");
    if (!getClass || !hook) return;

    // the shared file, as the program makes it
    wchar_t path[MAX_PATH]; swprintf(path, MAX_PATH, L"%s\\audio-test.bin", dir);
    HANDLE file = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, CREATE_ALWAYS, 0, NULL);
    HANDLE map = file != INVALID_HANDLE_VALUE ? CreateFileMappingW(file, NULL, PAGE_READWRITE, 0, sizeof(RtaShared), NULL) : NULL;
    RtaShared* sh = map ? (RtaShared*)MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(RtaShared)) : NULL;
    Check(sh != NULL, "shared file", "(%u bytes, slot %u)", (unsigned)sizeof(RtaShared), (unsigned)sizeof(RtaSlot));
    if (!sh) return;
    memset(sh, 0, sizeof(*sh)); sh->magic = RTA_MAGIC; sh->layout = RTA_LAYOUT; sh->slotSize = sizeof(RtaSlot); sh->slotCount = RTA_SLOTS;
    RtaSlot* slot = &sh->slots[3]; memcpy(slot->endpoint, &kTestEndpoint, 16);
    RtaParams p = Blank(); p.flags = RTA_ON | RTA_EQ | RTA_COMP | RTA_LIMIT; p.thrDb = -18; p.ratio = 3; Band(p, 0, RTA_BELL, 1000, 6, 1); Band(p, 1, RTA_LOWSHELF, 120, 4, 0.7f);
    WriteParams(slot, p);
    hook(path, &kTestEndpoint);

    IClassFactory* cf = NULL; HRESULT hr = getClass(CLSID_RedTuneApo, __uuidof(IClassFactory), (void**)&cf);
    Check(SUCCEEDED(hr) && cf, "class factory", "(0x%08lX)", hr); if (!cf) return;
    IAudioProcessingObject* apo = NULL; hr = cf->CreateInstance(NULL, __uuidof(IAudioProcessingObject), (void**)&apo);
    Check(SUCCEEDED(hr) && apo, "the object", "(0x%08lX)", hr); if (!apo) return;
    IAudioProcessingObjectRT* rt = NULL; IAudioProcessingObjectConfiguration* cfg = NULL; IAudioSystemEffects2* fx = NULL; IUnknown* unk = NULL;
    apo->QueryInterface(__uuidof(IAudioProcessingObjectRT), (void**)&rt); apo->QueryInterface(__uuidof(IAudioProcessingObjectConfiguration), (void**)&cfg);
    apo->QueryInterface(__uuidof(IAudioSystemEffects2), (void**)&fx); apo->QueryInterface(__uuidof(IUnknown), (void**)&unk);
    Check(rt && cfg && fx && unk, "interfaces");
    if (!rt || !cfg) return;
    LPGUID ids = (LPGUID)1; UINT count = 9; if (fx) fx->GetEffectsList(&ids, &count, NULL);
    Check(ids == NULL && count == 0, "effects list is empty");

    APO_REG_PROPERTIES* reg = NULL; hr = apo->GetRegistrationProperties(&reg);
    Check(SUCCEEDED(hr) && reg && reg->clsid == CLSID_RedTuneApo, "registration properties", reg ? "(\"%ls\", flags 0x%X)" : "", reg ? reg->szFriendlyName : L"", reg ? reg->Flags : 0);
    if (reg) CoTaskMemFree(reg);

    APOInitSystemEffects2 init; memset(&init, 0, sizeof(init)); init.APOInit.cbSize = sizeof(init); init.APOInit.clsid = CLSID_RedTuneApo;
    hr = apo->Initialize(sizeof(init), (BYTE*)&init);
    Check(SUCCEEDED(hr), "Initialize", "(0x%08lX)", hr);

    UNCOMPRESSEDAUDIOFORMAT f; memset(&f, 0, sizeof(f)); f.guidFormatType = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT; f.dwSamplesPerFrame = 2; f.dwBytesPerSampleContainer = 4; f.dwValidBitsPerSample = 32; f.fFramesPerSecond = 48000; f.dwChannelMask = 3;
    IAudioMediaType* mt = NULL; hr = CreateAudioMediaTypeFromUncompressedAudioFormat(&f, &mt);
    Check(SUCCEEDED(hr) && mt, "media type", "(0x%08lX)", hr); if (!mt) return;
    IAudioMediaType* sup = NULL; hr = apo->IsInputFormatSupported(NULL, mt, &sup);
    Check(hr == S_OK, "float 48 kHz stereo is accepted", "(0x%08lX)", hr); if (sup) sup->Release(); sup = NULL;
    hr = apo->IsOutputFormatSupported(mt, mt, &sup);
    Check(hr == S_OK, "the same format out", "(0x%08lX)", hr); if (sup) sup->Release(); sup = NULL;
    UNCOMPRESSEDAUDIOFORMAT pcm = f; pcm.guidFormatType = KSDATAFORMAT_SUBTYPE_PCM; pcm.dwBytesPerSampleContainer = 2; pcm.dwValidBitsPerSample = 16;
    IAudioMediaType* mt16 = NULL; CreateAudioMediaTypeFromUncompressedAudioFormat(&pcm, &mt16);
    if (mt16) { hr = apo->IsInputFormatSupported(NULL, mt16, &sup); Check(hr == S_FALSE && sup, "16-bit integer is refused with a float offer", "(0x%08lX)", hr); if (sup) sup->Release(); sup = NULL; mt16->Release(); }
    HNSTIME lat = 0; apo->GetLatency(&lat);
    Check(lat > 55000 && lat < 63000, "latency", "(%.2f ms; 02.12: the compressors without a look-ahead line; 04.12: the limiter looks 5 ms ahead)", lat / 10000.0);

    const int N = 480;
    float* inBuf = (float*)_aligned_malloc(sizeof(float) * 2 * N, 32); float* outBuf = (float*)_aligned_malloc(sizeof(float) * 2 * N, 32);
    APO_CONNECTION_DESCRIPTOR din, dout; memset(&din, 0, sizeof(din)); memset(&dout, 0, sizeof(dout));
    din.Type = APO_CONNECTION_BUFFER_TYPE_EXTERNAL; din.pBuffer = (UINT_PTR)inBuf; din.u32MaxFrameCount = N; din.pFormat = mt; din.u32Signature = APO_CONNECTION_DESCRIPTOR_SIGNATURE;
    dout = din; dout.pBuffer = (UINT_PTR)outBuf;
    APO_CONNECTION_DESCRIPTOR* pin = &din; APO_CONNECTION_DESCRIPTOR* pout = &dout;
    hr = cfg->LockForProcess(1, &pin, 1, &pout);
    Check(SUCCEEDED(hr), "LockForProcess", "(0x%08lX)", hr); if (FAILED(hr)) return;

    // the same sound through the object and through the processing called directly: equal to the bit
    RtDsp* ref = new RtDsp; ref->Init(48000, 2); ref->Set(&p);
    APO_CONNECTION_PROPERTY cin, cout; memset(&cin, 0, sizeof(cin)); memset(&cout, 0, sizeof(cout));
    cin.pBuffer = (UINT_PTR)inBuf; cin.u32Signature = APO_CONNECTION_PROPERTY_SIGNATURE; cout.pBuffer = (UINT_PTR)outBuf; cout.u32Signature = APO_CONNECTION_PROPERTY_SIGNATURE;
    APO_CONNECTION_PROPERTY* pcin = &cin; APO_CONNECTION_PROPERTY* pcout = &cout;
    std::vector<float> want(2 * N); bool same = true; unsigned beat0 = slot->m.beat;
    unsigned csr = _mm_getcsr(); _mm_setcsr(csr | 0x8040);
    for (int blk = 0; blk < 200; blk++)
    {
        for (int i = 0; i < 2 * N; i++) inBuf[i] = 0.4f * Noise();
        ref->Process(inBuf, want.data(), N);
        cin.u32ValidFrameCount = N; cin.u32BufferFlags = BUFFER_VALID; cout.u32BufferFlags = BUFFER_INVALID; cout.u32ValidFrameCount = 0;
        rt->APOProcess(1, &pcin, 1, &pcout);
        if (cout.u32BufferFlags != BUFFER_VALID || cout.u32ValidFrameCount != N || memcmp(outBuf, want.data(), sizeof(float) * 2 * N) != 0) same = false;
    }
    Check(same, "APOProcess = the processing, bit for bit");
    Check(slot->m.beat - beat0 == 200 && slot->m.rate == 48000 && slot->m.channels == 2 && slot->m.pid == GetCurrentProcessId(), "meters come back", "(beat +%u, in %.3f, out %.3f, comp %.1f dB, limiter %.1f dB)", slot->m.beat - beat0, slot->m.inPeak, slot->m.outPeak, slot->m.grDb, slot->m.limDb);
    bool ring = false; for (int i = 0; i < RTA_RING; i++) if (slot->ring[i] != 0) ring = true;
    Check(ring && slot->m.ringPos == 200u * N, "the output for the spectrum is written");

    // new settings while it runs, in place (one buffer for in and out)
    RtaParams q = p; q.flags = RTA_ON | RTA_EQ; Band(q, 0, RTA_BELL, 1000, -12, 2); WriteParams(slot, q); ref->Set(&q);
    same = true; cout.pBuffer = cin.pBuffer;
    for (int blk = 0; blk < 100; blk++)
    {
        for (int i = 0; i < 2 * N; i++) inBuf[i] = 0.4f * Noise();
        ref->Process(inBuf, want.data(), N);
        cin.u32ValidFrameCount = N; cin.u32BufferFlags = BUFFER_VALID;
        rt->APOProcess(1, &pcin, 1, &pcout);
        if (memcmp(inBuf, want.data(), sizeof(float) * 2 * N) != 0) same = false;
    }
    Check(same, "new settings are picked up; in-place buffers");

    // silence coming in: the tail plays out, then the effect reports silence itself
    int validBlocks = 0, silentBlocks = 0;
    for (int blk = 0; blk < 100; blk++)
    {
        for (int i = 0; i < 2 * N; i++) inBuf[i] = 123.f; // rubbish that must not be played
        cin.u32ValidFrameCount = N; cin.u32BufferFlags = BUFFER_SILENT;
        rt->APOProcess(1, &pcin, 1, &pcout);
        if (cout.u32BufferFlags == BUFFER_VALID) { validBlocks++; for (int i = 0; i < 2 * N; i++) if (fabs(inBuf[i]) > 1.f) same = false; } else silentBlocks++;
    }
    Check(same && validBlocks >= 40 && validBlocks <= 60 && silentBlocks > 0, "silence in: the tail, then silence out", "(%d blocks of tail, %d silent)", validBlocks, silentBlocks);
    _mm_setcsr(csr);

    // the device's slot is taken away: the sound goes through untouched
    memset(slot->endpoint, 0, 16);
    same = true; int lat0 = ref->Latency(); std::vector<float> hist;
    for (int blk = 0; blk < 300; blk++)
    {
        for (int i = 0; i < 2 * N; i++) inBuf[i] = 0.4f * Noise();
        hist.insert(hist.end(), inBuf, inBuf + 2 * N);
        cin.u32ValidFrameCount = N; cin.u32BufferFlags = BUFFER_VALID;
        rt->APOProcess(1, &pcin, 1, &pcout);
        if (blk >= 250) for (int i = 0; i < N; i++) { size_t at = (size_t)blk * N + i - lat0; if (inBuf[2 * i] != hist[2 * at]) same = false; }
    }
    Check(same, "slot removed: untouched sound");

    hr = cfg->UnlockForProcess(); Check(SUCCEEDED(hr), "UnlockForProcess");
    delete ref;
    if (unk) unk->Release(); if (fx) fx->Release(); cfg->Release(); rt->Release();
    ULONG left = apo->Release();
    Check(left == 0, "released", "(%lu references left)", left);
    typedef HRESULT(__stdcall* CanUnload)(); CanUnload can = (CanUnload)GetProcAddress(m, "DllCanUnloadNow");
    Check(can && can() == S_OK, "DllCanUnloadNow");
    mt->Release(); _aligned_free(inBuf); _aligned_free(outBuf);
    UnmapViewOfFile(sh); CloseHandle(map); CloseHandle(file); DeleteFileW(path);
}

// 21.11, the noise gate: noise at about -50 dB, a -20 dB tone over it, the noise again. The noise must go down by the
// range, the tone pass as it is, from its very first milliseconds (the detector reads 10 ms ahead), and the gate must
// close again after the hold and the release.
static void TestGate()
{
    RtDsp d; d.Init(48000, 2);
    RtaParams p = Blank(); p.flags = RTA_ON | RTA_GATE; p.gateThrDb = -35; p.gateRangeDb = -40; p.gateReleaseMs = 100;
    d.Set(&p);
    const int R = 48000, n1 = R, n2 = R / 2, n3 = R, N = n1 + n2 + n3, L = d.Latency();
    std::vector<float> in(2 * N), out(2 * N);
    g_rng = 777;
    for (int i = 0; i < N; i++)
    {
        float v = 0.003f * Noise();
        if (i >= n1 && i < n1 + n2) v += (float)(0.1 * sin(2 * PI * 1000.0 * (i - n1) / R));
        in[2 * i] = in[2 * i + 1] = v;
    }
    for (int t = 0; t < N; t += 480) { int k = N - t < 480 ? N - t : 480; memcpy(&out[2 * t], &in[2 * t], k * 2 * sizeof(float)); d.Process(&out[2 * t], &out[2 * t], k); }
    // the level of out against in over [a, b) of the input's time (out is L samples late)
    auto gain = [&](int a, int b) { double si = 0, so = 0; for (int i = a; i < b && i + L < N; i++) { si += (double)in[2 * i] * in[2 * i]; so += (double)out[2 * (i + L)] * out[2 * (i + L)]; } return 10 * log10((so + 1e-20) / (si + 1e-20)); };
    double gNoise = gain(R / 2, n1 - R / 20);
    Check(gNoise < -36 && gNoise > -44, "gate: the noise under the threshold goes down by the range", "%.1f dB (range -40)", gNoise);
    double gTone = gain(n1 + R / 10, n1 + n2 - R / 10);
    Check(fabs(gTone) < 0.3, "gate: the tone over the threshold passes as it is", "%.2f dB", gTone);
    double gOnset = gain(n1, n1 + R / 200);
    /* (02.12: every device runs in the microphone's order, where the gate reads the sound in hand and opens in 1 ms:
       the first 5 ms of a word lose about 1.5 dB, as measured 28.11) */
    Check(gOnset > -2.5, "gate: the first 5 ms of the tone lose little (it opens in 1 ms)", "%.2f dB", gOnset);
    double gHold = gain(n1 + n2 + R / 50, n1 + n2 + R / 10);
    Check(gHold > -6, "gate: right after the tone it is still open (the hold)", "%.1f dB", gHold);
    double gAfter = gain(n1 + n2 + R * 7 / 10, N - R / 20);
    Check(gAfter < -36, "gate: closed again after the hold and the release", "%.1f dB", gAfter);
    // switched off: the noise passes
    RtDsp e; e.Init(48000, 2); RtaParams q = p; q.flags = RTA_ON; e.Set(&q);
    std::vector<float> o2(in.begin(), in.begin() + 2 * n1);
    for (int t = 0; t < n1; t += 480) e.Process(&o2[2 * t], &o2[2 * t], 480);
    double si = 0, so = 0; int L2 = e.Latency();
    for (int i = R / 2; i < n1 - L2; i++) { si += (double)in[2 * i] * in[2 * i]; so += (double)o2[2 * (i + L2)] * o2[2 * (i + L2)]; }
    double gOff = 10 * log10(so / si);
    Check(fabs(gOff) < 0.1, "gate off: the noise passes as it is", "%.2f dB", gOff);
    Check(d.gateMin < -30, "gate: its meter shows what it takes off", "%.1f dB", d.gateMin);
}

// 21.11, the denoiser (29.11: the own network, the only model left): steady noise must go down a lot at full strength,
// pass as it is at strength 0 (only late), work at 44.1 kHz through the resampling without running dry, and cost little
// (it runs in Windows' sound process)
static double NsRun(double rate, int strength, double seconds, int kind, double* cpuShare, uint32_t* under, float* vadOut, uint32_t extra = 0)
{
    RtDsp d; d.Init(rate, 2);
    RtaParams p = Blank(); p.flags = RTA_ON | RTA_DENOISE | extra; p.mute = (uint32_t)strength << 8; d.Set(&p);
    int N = (int)(rate * seconds), from = (int)(rate * 1.0);
    std::vector<float> buf(2 * 480);
    double si = 0, so = 0; g_rng = 4242;
    LARGE_INTEGER f0, t0, t1; QueryPerformanceFrequency(&f0); QueryPerformanceCounter(&t0);
    for (int t = 0; t < N; t += 480)
    {
        int k = N - t < 480 ? N - t : 480;
        for (int i = 0; i < k; i++)
        {
            double tt = (t + i) / rate, v;
            if (kind == 0) v = 0.05 * Noise();
            else
            {
                /* something like a voice: a 140 Hz buzz with two formants, in syllables, over quiet noise */
                double env = 0.5 + 0.5 * sin(2 * PI * 3.0 * tt); env *= env;
                double h = 0; for (int n = 1; n < 30; n++) { double fr = 140.0 * n; double a = exp(-pow((fr - 700) / 250, 2)) + 0.6 * exp(-pow((fr - 1200) / 300, 2)) + 0.05; h += a * sin(2 * PI * fr * tt) / n; }
                v = 0.2 * env * h + 0.003 * Noise();
            }
            buf[2 * i] = buf[2 * i + 1] = (float)v;
            if (t + i >= from) si += v * v;
        }
        d.Process(buf.data(), buf.data(), k);
        for (int i = 0; i < k; i++) if (t + i >= from) so += (double)buf[2 * i] * buf[2 * i];
    }
    QueryPerformanceCounter(&t1);
    if (cpuShare) *cpuShare = (double)(t1.QuadPart - t0.QuadPart) / f0.QuadPart / seconds;
    if (under) *under = d.nsUnder;
    if (vadOut) *vadOut = d.vadMeter;
    return 10 * log10((so + 1e-20) / (si + 1e-20));
}


// 27.11, the own network as the denoiser (29.11: the only model left)
#ifdef RTD_OWN
static void TestOwn()
{
    double cpu; uint32_t under; float vad;
    double g48 = NsRun(48000, 100, 4, 0, &cpu, &under, &vad, RTA_OWN);
    Check(g48 < -15, "own network: steady noise at full strength goes down a lot (48 kHz)", "%.1f dB", g48);
    CheckCost(cpu < 0.10, "own network: it costs little", "%.1f %% of one core, the whole effect", cpu * 100);
    double g0 = NsRun(48000, 0, 3, 0, NULL, NULL, NULL, RTA_OWN);
    Check(fabs(g0) < 0.1, "own network: at strength 0 the noise passes as it is", "%.2f dB", g0);
    double g44 = NsRun(44100, 100, 4, 0, NULL, &under, NULL, RTA_OWN);
    Check(g44 < -15, "own network: works at 44.1 kHz through the resampling", "%.1f dB", g44);
    Check(under == 0, "own network: at 44.1 kHz the cleaned sound never runs dry", "%u gaps", under);
    /* The made-up «voice» (a buzz with two formants, the old RNNoise check's) is noise to this network, which was trained
       on real speech (-24 dB). A real voice instead: testvoice.f32 beside this file (5 s, 48 kHz, mono floats; a
       held-back speaker of the training's test), alone and in steady noise. Without the file the two checks are skipped. */
    std::string path = __FILE__; path = path.substr(0, path.find_last_of("\\/") + 1) + "testvoice.f32";
    std::vector<float> voice;
    if (FILE* f = fopen(path.c_str(), "rb")) { voice.resize(5 * 48000); voice.resize(fread(voice.data(), 4, voice.size(), f)); fclose(f); }
    if (voice.size() < 3 * 48000) { printf("skip  own network: a real voice is kept (no %s)\n", path.c_str()); return; }
    for (int pass = 0; pass < 2; pass++)
    {
        RtDsp d; d.Init(48000, 2);
        RtaParams p = Blank(); p.flags = RTA_ON | RTA_DENOISE | RTA_OWN; p.mute = 100u << 8; d.Set(&p);
        const double noise = pass ? 0.02 : 0;       /* the second pass: steady noise under the voice */
        std::vector<float> buf(2 * 480); double sv = 0, sm = 0, so = 0; float top = 0; g_rng = 99;
        const int N = (int)voice.size() / 480 * 480, from = 48000;
        for (int t = 0; t < N; t += 480)
        {
            for (int i = 0; i < 480; i++)
            {
                double v = voice[t + i], m = v + noise * Noise();
                buf[2 * i] = buf[2 * i + 1] = (float)m;
                if (t + i >= from) { sv += v * v; sm += m * m; }
            }
            d.Process(buf.data(), buf.data(), 480);
            for (int i = 0; i < 480; i++) if (t + i >= from) so += (double)buf[2 * i] * buf[2 * i];
            if (d.vadMeter > top) top = d.vadMeter;
        }
        const double kept = 10 * log10((so + 1e-20) / (sv + 1e-20)), mixed = 10 * log10((sm + 1e-20) / (sv + 1e-20));
        if (!pass) Check(kept > -1.5 && kept < 0.5 && top > 0.5, "own network: a real voice alone is kept", "%.2f dB against what went in, the most it lets through %.2f", kept, top);
        else Check(kept > -2.5 && kept < mixed * 0.5, "own network: a real voice in steady noise comes out near its own level", "out %.2f dB against the voice alone (the mix was %+.2f dB)", kept, mixed);
    }
}
#endif

// 21.11, the 48 kHz path and the reverb remover.
// Something like a voice at 48 kHz: a 140 Hz buzz with two formants; in words of 150 ms with 300 ms of quiet between
// (words=true), or in syllables without pauses
static double Voice(double tt, bool words)
{
    double env;
    if (words) { double ph = fmod(tt, 0.45); env = ph < 0.15 ? sin(PI * ph / 0.15) : 0; env = sqrt(env); }
    else { env = 0.5 + 0.5 * sin(2 * PI * 3.0 * tt); env *= env; }
    if (env == 0) return 0;
    double h = 0; for (int n = 1; n < 30; n++) { double fr = 140.0 * n; double a = exp(-pow((fr - 700) / 250, 2)) + 0.6 * exp(-pow((fr - 1200) / 300, 2)) + 0.05; h += a * sin(2 * PI * fr * tt) / n; }
    return 0.2 * env * h;
}

// a room: Schroeder's reverb (four combs, two all-passes) with a reverb time of t60 seconds, at rate
struct Room
{
    std::vector<float> c[4], a[2]; int ci[4], ai[2]; double g[4];
    void Init(double rate, double t60)
    {
        const double cd[4] = { 0.0297, 0.0371, 0.0411, 0.0437 }, ad[2] = { 0.005, 0.0017 };
        for (int i = 0; i < 4; i++) { c[i].assign((size_t)(cd[i] * rate), 0.f); ci[i] = 0; g[i] = pow(10.0, -3.0 * cd[i] / t60); }
        for (int i = 0; i < 2; i++) { a[i].assign((size_t)(ad[i] * rate), 0.f); ai[i] = 0; }
    }
    double Run(double x)
    {
        double s = 0;
        for (int i = 0; i < 4; i++) { float& d = c[i][ci[i]]; double o = d; d = (float)(x + g[i] * o); s += o; if (++ci[i] >= (int)c[i].size()) ci[i] = 0; }
        s *= 0.25;
        for (int i = 0; i < 2; i++) { float& d = a[i][ai[i]]; double o = d; double v = s + 0.7 * o; d = (float)v; s = o - 0.7 * v; if (++ai[i] >= (int)a[i].size()) ai[i] = 0; }
        return s;
    }
};

// the whole effect with only the path on: the mono output; fills lat with the path's delay at that rate
static float g_toneLo, g_toneHi;     /* 28.11: the tone's meters at the end of the last PathRun */
static const RtaBand* g_rsPts = NULL;    /* 29.11: the resonance suppressor's curve for the next PathRun (NULL: at rest) */
static float g_rsDepth = 9.2f;           /* 02.12: ...and its depth (03.12: Soothe's scale, -18..+18; 9.2 takes half of what stands out, 12.2 all of it) */
static float g_rsSharp = 10;             /* 02.12, night: ...and its sharpness (03.12: 0..10, 10 the narrowest cut) */
static std::vector<float> PathRun(double rate, const std::vector<float>& x, uint32_t flags, int dn, int dr, bool noNet, int* lat, double* t60, double* cpu, int tn = 0)
{
    RtDsp d; d.Init(rate, 2); d.nsNoNet = noNet;
    RtaParams p = Blank(); p.flags = RTA_ON | flags; p.mute = ((uint32_t)dn << 8) | ((uint32_t)dr << 16) | ((uint32_t)tn << 24);
    {
        /* the suppressor: the curve at rest unless a test gives one; depth, sharpness as set; selectivity 1.75 (a threshold of 2 dB,
           as the checks were written for) */
        static const RtaBand rest[RTA_RSPTS] = { { RTA_HIGHPASS | 256u, 500.f, 0.f, 0.7f }, { RTA_BELL, 1000.f, 0.f, 1.f }, { RTA_BELL, 2000.f, 0.f, 1.f },
                                                 { RTA_BELL, 4000.f, 0.f, 1.f }, { RTA_BELL, 8000.f, 0.f, 1.f }, { RTA_LOWPASS | 256u, 12000.f, 0.f, 0.7f } };
        memcpy(p.rsPts, g_rsPts ? g_rsPts : rest, sizeof(p.rsPts)); p.rsDepth = g_rsDepth; p.rsSharp = g_rsSharp; p.rsAttackMs = 10; p.rsReleaseMs = 120; p.rsLearn = 1.75f;
    }
    d.Set(&p);
    int N = (int)x.size(); std::vector<float> y(N), buf(2 * 480);
    LARGE_INTEGER f0, t0, t1; QueryPerformanceFrequency(&f0); QueryPerformanceCounter(&t0);
    for (int t = 0; t < N; t += 480)
    {
        int k = N - t < 480 ? N - t : 480;
        for (int i = 0; i < k; i++) buf[2 * i] = buf[2 * i + 1] = x[t + i];
        d.Process(buf.data(), buf.data(), k);
        for (int i = 0; i < k; i++) y[t + i] = buf[2 * i];
    }
    QueryPerformanceCounter(&t1);
    if (cpu) *cpu = (double)(t1.QuadPart - t0.QuadPart) / f0.QuadPart / (N / rate);
    if (lat) *lat = d.nsLat + d.Latency();   /* the path, then the look-aheads of the compressor and the limiter */
    if (t60) *t60 = d.drTn >= 3 ? d.drT60 : 0;
    g_toneLo = d.toneLoNow; g_toneHi = d.toneHiNow;
    return y;
}

// y against x delayed by lag, from "from" on: what differs, dB under x
static double DiffDb(const std::vector<float>& x, const std::vector<float>& y, int lag, int from)
{
    double e = 0, s = 0;
    for (int i = from; i < (int)y.size(); i++) { double r = x[i - lag]; e += (y[i] - r) * (y[i] - r); s += r * r; }
    return 10 * log10((e + 1e-20) / (s + 1e-20));
}

static int BestLag(const std::vector<float>& x, const std::vector<float>& y, int lo, int hi, int from)
{
    int best = lo; double bv = -1e30;
    for (int L = lo; L <= hi; L++) { double c = 0; for (int i = from; i < (int)y.size(); i++) c += (double)y[i] * x[i - L]; if (c > bv) { bv = c; best = L; } }
    return best;
}

static void TestPath()
{
    /* the path without the network is a pure delay of nsLat: the untouched sound and the processed one meet exactly */
    {
        int N = 48000 * 2; std::vector<float> x(N); g_rng = 5;
        for (int i = 0; i < N; i++) x[i] = (float)(Voice(i / 48000.0, false) + 0.01 * Noise());
        int lat; std::vector<float> y = PathRun(48000, x, RTA_DENOISE, 50, 0, true, &lat, NULL, NULL);
        double e = DiffDb(x, y, lat, 24000);
        Check(e < -100, "path: at 48 kHz it is exactly its delay, the strength mix in line", "%d samples, the rest %.0f dB", lat, e);
        y = PathRun(48000, x, RTA_DEREVERB, 0, 0, true, &lat, NULL, NULL);
        e = DiffDb(x, y, lat, 24000);
        Check(e < -90, "path: the room remover at strength 0 gives the sound back as it was", "the rest %.0f dB", e);
    }
    {
        double r = 44100; int N = (int)r * 2; std::vector<float> x(N);
        for (int i = 0; i < N; i++) x[i] = (float)(0.3 * sin(2 * PI * 300 * i / r) + 0.2 * sin(2 * PI * 1100 * i / r));
        int lat; std::vector<float> y = PathRun(r, x, RTA_DENOISE, 50, 0, true, &lat, NULL, NULL);
        int L = BestLag(x, y, lat - 20, lat + 20, 22050);
        double e = DiffDb(x, y, lat, 22050);
        Check(L == lat && e < -20, "path: at 44.1 kHz the delay it counts on is the real one (the rest: the linear resampling)", "counted %d, real %d, the rest %.0f dB", lat, L, e);
    }
}


#ifdef RTD_ROOMNET
// 27.11, the reverb remover by the own network (RTA_ROOMNET: its second answer). A real voice (testvoice.f32: the
// made-up one is noise to the network) in a room; the output at full strength against the output at strength 0, where
// the dry voice is quiet (the room's tail: 20 ms pieces 40 dB under the voice's loudest, from 60 ms after it fell
// there) and where it is loud (within 10 dB of its loudest piece).
static bool RoomNetMeasure(double rate, uint32_t flags, int dn, double t60, double* tailDb, double* wordDb, double* heard, double* cpu)
{
    std::string path = __FILE__; path = path.substr(0, path.find_last_of("\\/") + 1) + "testvoice.f32";
    std::vector<float> v;
    if (FILE* f = fopen(path.c_str(), "rb")) { v.resize(5 * 48000); v.resize(fread(v.data(), 4, v.size(), f)); fclose(f); }
    if (v.size() < 3 * 48000) return false;
    /* the voice twice over (10 s: the room's time is heard from decays after words), with half a second of quiet between */
    const int one = (int)v.size(), N = (2 * one + 24000) / 480 * 480;
    std::vector<float> dry(N, 0.f), x(N); Room room; room.Init(rate, t60 > 0 ? t60 : 0.3); g_rng = 31;
    for (int i = 0; i < N; i++) { int j = i < one ? i : i - one - 24000; dry[i] = j >= 0 && j < one ? v[j] : 0.f; }
    for (int i = 0; i < N; i++) x[i] = (float)(dry[i] + (t60 > 0 ? 1.2 * room.Run(dry[i]) : 0) + 0.0001 * Noise());
    int lat; double t;
    std::vector<float> y1 = PathRun(rate, x, flags, dn, 100, false, &lat, &t, cpu);
    std::vector<float> y0 = PathRun(rate, x, flags, dn, 0, false, NULL, NULL, NULL);
    const int k = (int)(rate * 0.020), pieces = N / k; std::vector<double> pw(pieces); double top = 0;
    for (int p = 0; p < pieces; p++) { double e = 0; for (int i = 0; i < k; i++) e += (double)dry[p * k + i] * dry[p * k + i]; pw[p] = e; if (e > top) top = e; }
    double tw0 = 0, tw1 = 0, ww0 = 0, ww1 = 0; int quiet = 0;
    for (int p = (int)(1.0 * rate) / k; p < pieces; p++)
    {
        quiet = pw[p] < top * 1e-4 ? quiet + 1 : 0;
        const bool tail = quiet > 3, word = pw[p] > top * 0.1;
        if (!tail && !word) continue;
        for (int i = 0; i < k; i++)
        {
            int o = p * k + i + lat; if (o >= N) break;
            if (tail) { tw0 += (double)y0[o] * y0[o]; tw1 += (double)y1[o] * y1[o]; } else { ww0 += (double)y0[o] * y0[o]; ww1 += (double)y1[o] * y1[o]; }
        }
    }
    *tailDb = 10 * log10((tw1 + 1e-20) / (tw0 + 1e-20)); *wordDb = 10 * log10((ww1 + 1e-20) / (ww0 + 1e-20)); if (heard) *heard = t;
    return true;
}

static void TestRoomNet()
{
    /* at strength 0 of both answers the path on the own network is exactly its delay, with the network itself in it */
    {
        int N = 48000 * 2; std::vector<float> x(N); g_rng = 5;
        for (int i = 0; i < N; i++) x[i] = (float)(Voice(i / 48000.0, false) + 0.01 * Noise());
        int lat; std::vector<float> y = PathRun(48000, x, RTA_DENOISE | RTA_OWN | RTA_DEREVERB | RTA_ROOMNET, 0, 0, false, &lat, NULL, NULL);
        double e = DiffDb(x, y, lat, 24000);
        Check(e < -90, "room by the network: at strength 0 of both the sound comes back as it was", "%d samples late, the rest %.0f dB", lat, e);
    }
    double tail, word, heard, cpu;
    if (!RoomNetMeasure(48000, RTA_DENOISE | RTA_OWN | RTA_DEREVERB | RTA_ROOMNET, 100, 0.6, &tail, &word, &heard, &cpu))
    { printf("skip  room by the network: no testvoice.f32\n"); return; }
    printf("      room 0.6 s, with the own denoiser: tail %.1f dB, words %.1f dB, heard %.2f s\n", tail, word, heard);
    Check(tail < -6, "room by the network: the room's tail after words goes down (0.6 s room)", "%.1f dB", tail);
    Check(word > -3, "room by the network: the words themselves stay", "%.1f dB", word);
    Check(heard > 0.3 && heard < 1.0, "room by the network: the room's time is still heard", "%.2f s for 0.6 s", heard);
    CheckCost(cpu < 0.10, "room by the network: one pass for both answers costs little", "%.1f %% of one core, the whole effect", cpu * 100);
    RoomNetMeasure(48000, RTA_DEREVERB | RTA_ROOMNET, 0, 0.6, &tail, &word, NULL, NULL);
    Check(tail < -6 && word > -3, "room by the network: works with the denoiser off", "tail %.1f dB, words %.1f dB", tail, word);
    RoomNetMeasure(48000, RTA_DEREVERB, 0, 0.6, &tail, &word, NULL, NULL);
    Check(tail < -6 && word > -3, "room: the reverb remover alone is the network now (the plain one is gone, 29.11)", "tail %.1f dB, words %.1f dB", tail, word);
    RoomNetMeasure(48000, RTA_DEREVERB | RTA_ROOMNET, 0, 0, &tail, &word, NULL, NULL);
    printf("      dry: words %.1f dB\n", word);
    Check(word > -1.5, "room by the network: a dry voice is left almost alone", "%.1f dB", word);
    RoomNetMeasure(44100, RTA_DENOISE | RTA_OWN | RTA_DEREVERB | RTA_ROOMNET, 100, 0.6, &tail, &word, NULL, NULL);
    Check(tail < -6 && word > -3, "room by the network: works at 44.1 kHz", "tail %.1f dB, words %.1f dB", tail, word);
}
#endif

#ifdef RTD_TONE
// 28.11, the microphone's tone mended by the own network (RTA_TONE: its third answer). The real voice (testvoice.f32)
// through a poor microphone (everything under 250 Hz and everything above 3 kHz 12 dB down); the output with the tone
// at full strength against the output at strength 0: where the bottom (under 250 Hz) and the top (above 4 kHz) stand
// against the middle (500 Hz .. 2 kHz).
/* by what the weights of r19 do (28.11): the poor microphone below gets its top lifted by 6.1 dB and its bottom by
   1.9 dB against the middle; the same voice as it was recorded, 4.5 and 1.5 dB (the network finds it dull too) */
#define TONE_HI_MIN 4.0
#define TONE_LO_MIN 1.0
#define TONE_GOOD_MAX 7.0
#define TONE_MORE_MIN 1.0
static void Bands3(const std::vector<float>& y, int from, double rate, double* lo, double* mid, double* hi)
{
    auto pole = [&](double hz) { return 1.0 - exp(-2 * 3.14159265358979 * hz / rate); };
    const double a250 = pole(250), a500 = pole(500), a2k = pole(2000), a4k = pole(4000);
    double l1 = 0, l2 = 0, m1 = 0, m2 = 0, m3 = 0, m4 = 0, h1 = 0, h2 = 0, el = 0, em = 0, eh = 0;
    for (int i = 0; i < (int)y.size(); i++)
    {
        const double x = y[i];
        l1 += a250 * (x - l1); l2 += a250 * (l1 - l2);
        h1 += a4k * (x - h1); double hp = x - h1; h2 += a4k * (hp - h2); hp -= h2;
        m1 += a500 * (x - m1); double b = x - m1; m2 += a500 * (b - m2); b -= m2; m3 += a2k * (b - m3); m4 += a2k * (m3 - m4);
        if (i >= from) { el += l2 * l2; eh += hp * hp; em += m4 * m4; }
    }
    *lo = 10 * log10(el + 1e-20); *mid = 10 * log10(em + 1e-20); *hi = 10 * log10(eh + 1e-20);
}

static bool ToneMeasure(double rate, uint32_t flags, int dn, bool poor, double* loDb, double* hiDb, double* cpu)
{
    std::string path = __FILE__; path = path.substr(0, path.find_last_of("\\/") + 1) + "testvoice.f32";
    std::vector<float> v;
    if (FILE* f = fopen(path.c_str(), "rb")) { v.resize(5 * 48000); v.resize(fread(v.data(), 4, v.size(), f)); fclose(f); }
    if (v.size() < 3 * 48000) return false;
    const int one = (int)v.size(), N = (2 * one + 24000) / 480 * 480;
    std::vector<float> x(N); g_rng = 31;
    const double a250 = 1.0 - exp(-2 * 3.14159265358979 * 250 / 48000.0), a3k = 1.0 - exp(-2 * 3.14159265358979 * 3000 / 48000.0), cut = 1.0 - pow(10.0, -12 / 20.0);
    double l = 0, h = 0;
    for (int i = 0; i < N; i++)
    {
        int j = i < one ? i : i - one - 24000; double s = j >= 0 && j < one ? v[j] : 0.0;
        if (poor) { l += a250 * (s - l); s -= cut * l; h += a3k * (s - h); s -= cut * (s - h); }
        x[i] = (float)(s + 0.0001 * Noise());
    }
    int lat;
    std::vector<float> y1 = PathRun(rate, x, flags | RTA_TONE, dn, 100, false, &lat, NULL, cpu, 100);
    const float mlo = g_toneLo, mhi = g_toneHi;
    std::vector<float> y0 = PathRun(rate, x, flags | RTA_TONE, dn, 100, false, NULL, NULL, NULL, 0);
    g_toneLo = mlo; g_toneHi = mhi;
    double lo1, mid1, hi1, lo0, mid0, hi0;
    Bands3(y1, (int)(2 * rate), rate, &lo1, &mid1, &hi1); Bands3(y0, (int)(2 * rate), rate, &lo0, &mid0, &hi0);
    *loDb = (lo1 - mid1) - (lo0 - mid0); *hiDb = (hi1 - mid1) - (hi0 - mid0);
    return true;
}

static void TestTone()
{
    {
        /* at strength 0 the path is exactly its delay */
        int N = 48000 * 2; std::vector<float> x(N); g_rng = 5;
        for (int i = 0; i < N; i++) x[i] = (float)(Voice(i / 48000.0, false) + 0.01 * Noise());
        int lat; std::vector<float> y = PathRun(48000, x, RTA_TONE, 0, 0, false, &lat, NULL, NULL, 0);
        double e = DiffDb(x, y, lat, 24000);
        Check(e < -90, "tone: at strength 0 the sound comes back as it was", "%d samples late, the rest %.0f dB", lat, e);
    }
    double lo, hi, cpu;
    if (!ToneMeasure(48000, RTA_DENOISE | RTA_OWN, 100, true, &lo, &hi, &cpu)) { printf("skip  tone: no testvoice.f32\n"); return; }
    printf("      a poor microphone (-12 dB under 250 Hz and above 3 kHz), with the own denoiser: the bottom %+.1f dB, the top %+.1f dB against the middle; the meters %+.1f / %+.1f dB\n", lo, hi, g_toneLo, g_toneHi);
    Check(hi > TONE_HI_MIN, "tone: a dull top is lifted", "%+.1f dB against the middle", hi);
    Check(lo > TONE_LO_MIN, "tone: a thin bottom is lifted", "%+.1f dB against the middle", lo);
    const double hiPoor = hi;
    Check(g_toneHi > 1, "tone: the meters say what it does", "the bottom %+.1f dB, the top %+.1f dB", g_toneLo, g_toneHi);
    CheckCost(cpu < 0.10, "tone: one pass for all the answers costs little", "%.1f %% of one core, the whole effect", cpu * 100);
    ToneMeasure(48000, 0, 0, true, &lo, &hi, NULL);
    Check(hi > TONE_HI_MIN, "tone: works with the denoiser off", "the bottom %+.1f dB, the top %+.1f dB", lo, hi);
    ToneMeasure(48000, RTA_DENOISE | RTA_OWN, 100, false, &lo, &hi, NULL);
    printf("      the voice as it was recorded: the bottom %+.1f dB, the top %+.1f dB\n", lo, hi);
    Check(fabs(lo) < TONE_GOOD_MAX && fabs(hi) < TONE_GOOD_MAX && hiPoor - hi > TONE_MORE_MIN, "tone: the voice as it was recorded is mended less than through the poor microphone", "the bottom %+.1f dB, the top %+.1f dB (%.1f dB less)", lo, hi, hiPoor - hi);
    ToneMeasure(44100, RTA_DENOISE | RTA_OWN, 100, true, &lo, &hi, NULL);
    Check(hi > TONE_HI_MIN - 1, "tone: works at 44.1 kHz", "the bottom %+.1f dB, the top %+.1f dB", lo, hi);
}
#endif

// 28.11, the resonance suppressor (RTA_RESO, rtreso.h); 29.11: its second method, which turns down the lines that
// stand out, each on its own (the user: «чтобы убирал именно резонирующие, а не всю её полосу»).
//  - A made-up voice with nothing uncertain in it: harmonics of 150 Hz, all alike, one of them (2100 Hz) 12 dB louder.
//    That one must go down, the two beside it (150 Hz away) must stay: this is the narrowness the first method lacked.
//  - The real voice (testvoice.f32) with a resonance added, a peak of +12 dB at 2 kHz, Q 8: the level in the peak's
//    band and overall against the same through the path alone.
/* by what the build of 29.11 does: see the printed lines; the limits leave room */
struct Bq { double b0, b1, b2, a1, a2, z1, z2; double Run(double x) { double y = b0 * x + z1; z1 = b1 * x - a1 * y + z2; z2 = b2 * x - a2 * y; return y; } };
static Bq PeakBq(double w0, double db, double q) { double A = pow(10.0, db / 40), al = sin(w0) / (2 * q), a0 = 1 + al / A; Bq f = { (1 + al * A) / a0, -2 * cos(w0) / a0, (1 - al * A) / a0, -2 * cos(w0) / a0, (1 - al / A) / a0, 0, 0 }; return f; }
static Bq BandBq(double w0, double q) { double al = sin(w0) / (2 * q), a0 = 1 + al; Bq f = { al / a0, 0, -al / a0, -2 * cos(w0) / a0, (1 - al) / a0, 0, 0 }; return f; }
static double BandDb(const std::vector<float>& y, int from, double w0, double q)
{
    Bq f = BandBq(w0, q); double e = 0;
    for (int i = 0; i < (int)y.size(); i++) { double v = f.Run(y[i]); if (i >= from) e += v * v; }
    return 10 * log10(e + 1e-20);
}
static double AllDb(const std::vector<float>& y, int from) { double e = 0; for (int i = from; i < (int)y.size(); i++) e += (double)y[i] * y[i]; return 10 * log10(e + 1e-20); }

static bool ResoVoice(bool peak, std::vector<float>& x, int* last)
{
    std::string path = __FILE__; path = path.substr(0, path.find_last_of("\\/") + 1) + "testvoice.f32";
    std::vector<float> v;
    if (FILE* f = fopen(path.c_str(), "rb")) { v.resize(5 * 48000); v.resize(fread(v.data(), 4, v.size(), f)); fclose(f); }
    if (v.size() < 3 * 48000) return false;
    const int one = (int)v.size(), step = one + 24000, N = (6 * step) / 480 * 480;   /* six times over, the last one measured */
    x.resize(N); g_rng = 41;
    Bq pk = PeakBq(2 * PI * 2000 / 48000.0, 12, 8);
    for (int i = 0; i < N; i++)
    {
        int j = i % step; double s = j < one ? v[j] : 0.0;
        if (peak) s = 0.5 * pk.Run(s);
        x[i] = (float)(s + 0.0001 * Noise());
    }
    *last = 5 * step;
    return true;
}

static bool ResoMeasure(double rate, bool peak, double* bandDb, double* allDb, double* cpu)
{
    std::vector<float> x; int last;
    if (!ResoVoice(peak, x, &last)) return false;
    std::vector<float> y1 = PathRun(rate, x, RTA_RESO, 0, 0, false, NULL, NULL, cpu);
    std::vector<float> y0 = PathRun(rate, x, RTA_DEREVERB, 0, 0, false, NULL, NULL, NULL);   /* the path alone: the reverb remover at strength 0 */
    const double w0 = 2 * PI * 2000 / 48000.0;
    *bandDb = BandDb(y1, last, w0, 8) - BandDb(y0, last, w0, 8); *allDb = AllDb(y1, last) - AllDb(y0, last);
    return true;
}

// the level of one tone in y over [from, from + n), dB
static double LineDb(const std::vector<float>& y, int from, int n, double hz)
{
    double re = 0, im = 0;
    for (int i = from; i < from + n && i < (int)y.size(); i++) { const double ph = 2 * PI * hz * i / 48000.0; re += y[i] * cos(ph); im += y[i] * sin(ph); }
    return 20 * log10(sqrt(re * re + im * im) / (n / 2.0) + 1e-12);
}

static void TestReso()
{
    {
        /* harmonics of 150 Hz up to 6 kHz, all alike; the fourteenth 12 dB louder */
        const int N = 4 * 48000, from = 2 * 48000, n = 48000;
        std::vector<float> x(N);
        for (int i = 0; i < N; i++)
        {
            double v = 0;
            for (int h = 1; h <= 40; h++) v += (h == 14 ? 3.98 : 1.0) * sin(2 * PI * 150.0 * h * i / 48000.0 + h * h * 0.37);
            x[i] = (float)(0.004 * v);
        }
        int lat, lat0;
        std::vector<float> y1 = PathRun(48000, x, RTA_RESO, 0, 0, false, &lat, NULL, NULL), y0 = PathRun(48000, x, RTA_DEREVERB, 0, 0, false, &lat0, NULL, NULL);
        auto took = [&](int h) { return LineDb(y1, from, n, 150.0 * h) - LineDb(y0, from, n, 150.0 * h); };
        double loud = took(14), below = took(13), above = took(15), rest = 0;
        for (int h = 4; h <= 34; h++) if (h < 12 || h > 16)   /* (the first and the last ones stand at the edge of the voice: nothing beside them) */
            { double t = took(h); if (t < rest) rest = t; }
        printf("      one harmonic of forty 12 dB louder (2100 Hz): it goes %+.1f dB, the two beside it %+.1f / %+.1f dB, the most any other loses %+.1f dB\n", loud, below, above, rest);
        Check(loud < -3, "resonance: the line that stands out is taken down", "%+.1f dB", loud);
        Check(below > -1.5 && above > -1.5 && rest > -1.0, "resonance: the lines beside it are left alone", "150 Hz away %+.1f / %+.1f dB, the rest %+.1f dB at the most", below, above, rest);
        /* 02.12 (the user: «убирать ровно те резонансы, которые торчат, ровно на столько»): at «Сила» 100 the loud line
           comes down to its neighbours (it stood 12 dB over them), never under them; the others are left alone */
        static const RtaBand rest0[RTA_RSPTS] = { { RTA_HIGHPASS | 256u, 500.f, 0.f, 0.7f }, { RTA_BELL, 1000.f, 0.f, 1.f }, { RTA_BELL, 2000.f, 0.f, 1.f },
                                                  { RTA_BELL, 4000.f, 0.f, 1.f }, { RTA_BELL, 8000.f, 0.f, 1.f }, { RTA_LOWPASS | 256u, 12000.f, 0.f, 0.7f } };
        g_rsPts = rest0; g_rsDepth = 12.2f; y1 = PathRun(48000, x, RTA_RESO, 0, 0, false, &lat, NULL, NULL); g_rsPts = NULL; g_rsDepth = 9.2f;
        double full = took(14), restF = 0, nb = took(13) < took(15) ? took(13) : took(15);
        for (int h = 4; h <= 34; h++) if (h < 12 || h > 16) { double t = took(h); if (t < restF) restF = t; }
        printf("      strength 100: the loud line %+.1f dB (it stood +12.0 over the rest), the ones beside it %+.1f dB, the rest %+.1f dB at the most\n", full, nb, restF);
        Check(full < -8 && full > -14 && nb > -2.0 && restF > -1.0, "resonance: strength 100 brings what stands out level with the rest, not under it", "the loud line %+.1f dB of its 12, the rest %+.1f dB", full, restF);
        /* 02.12, night (the user, with an audit of Soothe 2: its sharpness is how narrow a cut is; ours changed nothing):
           «Острота» is the width of the cut. At 100 (above) the lines 150 Hz from the loud one stay; at 0 the cut is
           1 / 2.5 of its frequency wide and they go down with it */
        g_rsPts = rest0; g_rsDepth = 12.2f; g_rsSharp = 0.f; y1 = PathRun(48000, x, RTA_RESO, 0, 0, false, &lat, NULL, NULL); g_rsPts = NULL; g_rsDepth = 9.2f; g_rsSharp = 10;
        double wide = took(14), nbw = took(13) > took(15) ? took(13) : took(15);
        printf("      sharpness 0: the loud line %+.1f dB, the ones beside it %+.1f dB at the least (at 100: %+.1f dB at the most)\n", wide, nbw, nb);
        Check(wide < -8 && nbw < -3, "resonance: sharpness is the width of the cut (0: the lines beside go down too, 100: they stay)", "at 0 the lines beside lose %+.1f dB at the least, at 100 %+.1f dB at the most", nbw, nb);
        /* the curve pulled up by 8 dB over the middle: it only makes smaller rises count; the loud line is not cut deeper
           than it stands out, and nothing else is cut as a band (the user's picture of 28.11) */
        static const RtaBand up[RTA_RSPTS] = { { RTA_HIGHPASS | 256u, 300.f, 0.f, 0.7f }, { RTA_BELL, 1000.f, 0.f, 1.f }, { RTA_BELL, 2000.f, 8.f, 0.5f },
                                               { RTA_BELL, 4000.f, 0.f, 1.f }, { RTA_BELL, 8000.f, 0.f, 1.f }, { RTA_LOWPASS | 256u, 12000.f, 0.f, 0.7f } };
        /* 03.12 (the user: «делай как soothe»): as in Soothe, a point up makes what sounds under it count as standing out
           by that much more. A narrow point (+8 dB, Q 4) at 1200 Hz: the plain line there (the 8th) is pressed by about
           its height x the curve's weight x the share (8 dB x 2.5 x 0.5: the weight fitted on Soothe's renders), the lines where the curve is flat are left alone, the loud one as at rest */
        static const RtaBand up2[RTA_RSPTS] = { { RTA_HIGHPASS | 256u, 300.f, 0.f, 0.7f }, { RTA_BELL, 1200.f, 8.f, 4.f }, { RTA_BELL, 2000.f, 0.f, 1.f },
                                                { RTA_BELL, 4000.f, 0.f, 1.f }, { RTA_BELL, 8000.f, 0.f, 1.f }, { RTA_LOWPASS | 256u, 12000.f, 0.f, 0.7f } };
        g_rsPts = up2; y1 = PathRun(48000, x, RTA_RESO, 0, 0, false, &lat, NULL, NULL); g_rsPts = NULL;
        double loud2 = took(14), under = took(8), farOff = 0;
        for (int h = 4; h <= 34; h++) if (h <= 4 || (h >= 18 && h != 14)) { double t = took(h); if (t < farOff) farOff = t; }
        printf("      a point up by 8 dB at 1200 Hz: the plain line under it %+.1f dB, the loud line %+.1f dB (%+.1f at rest), where the curve is flat %+.1f dB at the most%c", under, loud2, loud, farOff, 10);
        Check(under < -7 && under > -12 && fabs(loud2 - loud) < 1.5 && farOff > -1.0, "resonance: a point up presses what sounds under it, as Soothe's sensitivity, and nothing where the curve is flat", "under the point %+.1f dB, the loud line %+.1f (%+.1f at rest), flat %+.1f dB", under, loud2, loud, farOff);
    }
    {
        /* 02.12, night: under 2 kHz a narrow filter on the sound makes the cut (the frame's cut is 94 Hz wide wherever it
           is: nearly an octave at 150 Hz, the user's «режет блоком»). Harmonics of 110 Hz up to 3 kHz, all alike, the
           third (330 Hz) 12 dB louder, a faint noise under them: at «Сила» 100 the loud one comes down to the rest, the
           ones beside it stay, and so does the noise 30..40 Hz to each side of it (the frame took that as deep as the line) */
        const int N = 4 * 48000, from = 2 * 48000, n = 48000;
        std::vector<float> x(N); g_rng = 91;
        for (int i = 0; i < N; i++)
        {
            double v = 0;
            for (int h = 1; h <= 27; h++) v += (h == 3 ? 3.98 : 1.0) * sin(2 * PI * 110.0 * h * i / 48000.0 + h * h * 0.37);
            x[i] = (float)(0.004 * v + 0.0002 * Noise());
        }
        static const RtaBand low[RTA_RSPTS] = { { RTA_HIGHPASS | 256u, 100.f, 0.f, 0.7f }, { RTA_BELL, 1000.f, 0.f, 1.f }, { RTA_BELL, 2000.f, 0.f, 1.f },
                                                { RTA_BELL, 4000.f, 0.f, 1.f }, { RTA_BELL, 8000.f, 0.f, 1.f }, { RTA_LOWPASS | 256u, 12000.f, 0.f, 0.7f } };
        g_rsPts = low; g_rsDepth = 12.2f;
        std::vector<float> y1 = PathRun(48000, x, RTA_RESO, 0, 0, false, NULL, NULL, NULL), y0 = PathRun(48000, x, RTA_DEREVERB, 0, 0, false, NULL, NULL, NULL);
        g_rsPts = NULL; g_rsDepth = 9.2f;
        auto took = [&](int h) { return LineDb(y1, from, n, 110.0 * h) - LineDb(y0, from, n, 110.0 * h); };
        /* the noise between two whole frequencies, dB: a second of it, a line per Hz (the harmonics fall on lines of their own) */
        auto band = [&](const std::vector<float>& y, int lo, int hi)
        {
            double e = 0;
            for (int hz = lo; hz <= hi; hz++) { double re = 0, im = 0; for (int i = 0; i < n; i++) { const double ph = 2 * PI * hz * (double)i / 48000.0; re += y[from + i] * cos(ph); im += y[from + i] * sin(ph); } e += re * re + im * im; }
            return 10 * log10(e + 1e-30);
        };
        const double l3 = took(3), l2 = took(2), l4 = took(4), under = band(y1, 290, 300) - band(y0, 290, 300), over = band(y1, 360, 370) - band(y0, 360, 370);
        printf("      a low line 12 dB over the rest (330 Hz), strength 100: it goes %+.1f dB, the lines beside it %+.1f / %+.1f dB, the sound 30..40 Hz under / over it %+.1f / %+.1f dB\n", l3, l2, l4, under, over);
        Check(l3 < -8 && l3 > -14 && l2 > -1.5 && l4 > -1.5, "resonance: a low line that stands out comes down to the rest, the ones beside it stay", "330 Hz %+.1f dB of its 12, 220 / 440 Hz %+.1f / %+.1f dB", l3, l2, l4);
        Check(under > -2.5 && over > -2.5, "resonance: a low cut is as narrow as the line, not a block", "30..40 Hz under it %+.1f dB, over it %+.1f dB (the line itself %+.1f)", under, over, l3);
    }
    {
        /* 02.12, night (the user: «как это в soothe2?» — its renders of his voice take down a harmonic that stands out of a
           slope nearly as any other that stands out): harmonics of 110 Hz falling by 6 dB an octave, as a voice's low
           end does. As they are, none stands out (the first two aside: nothing under them to hold them against). With
           the fourth (440 Hz) 10 dB louder, that one comes down and the ones beside it stay. Held against the two
           sides' mean by power (until now) it lost 1 dB: the bass beside it counted as its neighbour */
        const int N = 4 * 48000, from = 2 * 48000, n = 48000;
        static const RtaBand low[RTA_RSPTS] = { { RTA_HIGHPASS | 256u, 100.f, 0.f, 0.7f }, { RTA_BELL, 1000.f, 0.f, 1.f }, { RTA_BELL, 2000.f, 0.f, 1.f },
                                                { RTA_BELL, 4000.f, 0.f, 1.f }, { RTA_BELL, 8000.f, 0.f, 1.f }, { RTA_LOWPASS | 256u, 12000.f, 0.f, 0.7f } };
        std::vector<float> x(N), y1, y0; double plain = 0, loud = 0, beside = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            g_rng = 93;
            for (int i = 0; i < N; i++)
            {
                double v = 0;
                for (int h = 1; h <= 100; h++) v += (pass == 1 && h == 4 ? 3.16 : 1.0) / h * sin(2 * PI * 110.0 * h * i / 48000.0 + h * h * 0.37);
                x[i] = (float)(0.05 * v + 0.00005 * Noise());
            }
            g_rsPts = low; g_rsDepth = 12.2f;
            y1 = PathRun(48000, x, RTA_RESO, 0, 0, false, NULL, NULL, NULL); y0 = PathRun(48000, x, RTA_DEREVERB, 0, 0, false, NULL, NULL, NULL);
            g_rsPts = NULL; g_rsDepth = 9.2f;
            auto took = [&](int h) { return LineDb(y1, from, n, 110.0 * h) - LineDb(y0, from, n, 110.0 * h); };
            if (pass == 0) { for (int h = 3; h <= 40; h++) { const double t = took(h); if (t < plain) plain = t; } }
            else { loud = took(4); beside = took(3) < took(5) ? took(3) : took(5); }
        }
        printf("      a slope of 6 dB an octave: as it is, the most a harmonic loses %+.1f dB; the fourth 10 dB louder: it goes %+.1f dB, the ones beside it %+.1f dB\n", plain, loud, beside);
        Check(plain > -1.5, "resonance: a plain slope is not a resonance", "the most a harmonic loses %+.1f dB", plain);
        Check(loud < -3 && beside > -1.5, "resonance: a harmonic that stands out of a slope is taken down, the ones beside it stay", "440 Hz %+.1f dB of its 10, the ones beside %+.1f dB", loud, beside);
    }
    double band, all, cpu;
    if (!ResoMeasure(48000, true, &band, &all, &cpu)) { printf("skip  resonance: no testvoice.f32\n"); return; }
    printf("      a peak of +12 dB at 2 kHz on the real voice: %+.1f dB in its band, %+.1f dB overall\n", band, all);
    Check(band < -0.8, "resonance: an added peak on a real voice is taken down", "%+.1f dB in its band", band);
    CheckCost(cpu < 0.06, "resonance: it costs little", "%.2f %% of one core, the whole effect", cpu * 100);
    const double bandPeak = band;
    ResoMeasure(48000, false, &band, &all, NULL);
    printf("      the voice as it was recorded: %+.1f dB in that band, %+.1f dB overall\n", band, all);
    Check(all > -1.5 && band - bandPeak > 0.5, "resonance: the voice as it was recorded is taken less from", "%+.1f dB overall, %+.1f dB in the band (%.1f dB less)", all, band, band - bandPeak);
    ResoMeasure(44100, true, &band, &all, NULL);
    Check(band < -0.7, "resonance: works at 44.1 kHz", "%+.1f dB in its band", band);
    {
        /* digital silence and the quietest hiss: nothing breaks, nothing is not a number */
        std::vector<float> x(3 * 48000, 0.f); g_rng = 43;
        for (size_t i = 48000; i < x.size(); i++) x[i] = (float)(0.00002 * Noise());
        std::vector<float> y = PathRun(48000, x, RTA_RESO, 0, 0, false, NULL, NULL, NULL);
        bool fine = true; double pk = 0;
        for (size_t i = 0; i < y.size(); i++) { if (!(y[i] == y[i]) || fabs(y[i]) > 1) fine = false; if (fabs(y[i]) > pk) pk = fabs(y[i]); }
        Check(fine && pk < 0.001, "resonance: silence and hiss pass quietly", "peak %.6f", pk);
    }
    {
        /* what is left and what is cut add up to the sound as it came; and the path is no later with the suppressor in it */
        std::vector<float> x; int last, lat, lat0; ResoVoice(true, x, &last);
        std::vector<float> a = PathRun(48000, x, RTA_RESO, 0, 0, false, &lat, NULL, NULL), b = PathRun(48000, x, RTA_RESO | RTA_RESOLISTEN, 0, 0, false, NULL, NULL, NULL);
        std::vector<float> y0 = PathRun(48000, x, RTA_DEREVERB, 0, 0, false, &lat0, NULL, NULL);
        double e = 0, s = 0, c = 0;
        for (int i = 48000; i < (int)x.size(); i++) { double d = a[i] + b[i] - y0[i]; e += d * d; s += (double)y0[i] * y0[i]; c += (double)b[i] * b[i]; }
        Check(10 * log10((e + 1e-20) / (s + 1e-20)) < -80 && lat == lat0, "resonance: what is left and what is cut add up to the sound, no later", "the rest %.0f dB, the cut itself %.1f dB under the sound, %d samples late (%d without)",
            10 * log10((e + 1e-20) / (s + 1e-20)), 10 * log10((s + 1e-20) / (c + 1e-20)), lat, lat0);
    }
}


// 21.11, the de-esser: a hiss like an "s" is turned down by its range, a vowel is left alone, a quiet microphone gets
// the same, and switched off it changes nothing
static double DsRun(int kind, double scale, bool on, double* meter, float top = 0)
{
    RtDsp* d = new RtDsp; d->Init(48000, 2);
    RtaParams p = Blank(); p.flags = RTA_ON | (on ? RTA_DEESS : 0); p.dsHz = 6500; p.dsThrDb = -15; p.dsRangeDb = -8; p.dsHz2 = top; d->Set(&p);
    int N = 48000 * 2; std::vector<float> buf(2 * 480); double si = 0, so = 0; float n1 = 0, n2 = 0; g_rng = 23;
    std::vector<float> x(N); for (int i = 0; i < N; i++)
    {
        double v;
        if (kind == 0) { float n = Noise(); v = 0.25 * (n - 2 * n1 + n2); n2 = n1; n1 = n; }   /* hiss: the noise's second difference, mostly above 8 kHz */
        else if (kind == 2) v = 0.3 * sin(2 * PI * 7000 * i / 48000.0) * (fmod(i / 48000.0, 0.3) < 0.15 ? 1 : 0);   /* a whistle at 7 kHz, in bursts */
        else if (kind == 3) v = 0.3 * sin(2 * PI * 16000 * i / 48000.0);                                             /* "air" at 16 kHz */
        else v = Voice(i / 48000.0, false);                                                    /* a vowel: harmonics up to ~4 kHz */
        x[i] = (float)(v * scale);
    }
    int lat = d->Latency();
    std::vector<float> y(N);
    for (int t = 0; t < N; t += 480) { for (int i = 0; i < 480; i++) buf[2 * i] = buf[2 * i + 1] = x[t + i]; d->Process(buf.data(), buf.data(), 480); for (int i = 0; i < 480; i++) y[t + i] = buf[2 * i]; }
    for (int i = 48000; i < N; i++) { si += (double)x[i - lat] * x[i - lat]; so += (double)y[i] * y[i]; }
    if (meter) *meter = d->dsMin;
    double diff = 0; for (int i = 48000; i < N; i++) { double e = y[i] - x[i - lat]; diff += e * e; }
    delete d;
    return on ? 10 * log10(so / si) : 10 * log10((diff + 1e-30) / si);
}

static void TestDeEss()
{
    double m1, m2;
    double hiss = DsRun(0, 1, true, &m1), vowel = DsRun(1, 1, true, NULL), quiet = DsRun(0, 0.01, true, &m2), off = DsRun(0, 1, false, NULL);
    Check(hiss < -6 && hiss > -9, "de-esser: a hiss like an \"s\" goes down by its range (8 dB)", "%.1f dB, the meter %.1f dB", hiss, m1);
    Check(fabs(vowel) < 0.5, "de-esser: a vowel is left alone", "%.2f dB", vowel);
    Check(fabs(quiet - hiss) < 1, "de-esser: a quiet microphone (40 dB down) gets the same", "%.1f dB", quiet);
    Check(off < -100, "de-esser: switched off it changes nothing", "the rest %.0f dB", off);
    /* 21.11, the band's top edge at 10 kHz: a 7 kHz burst in the band is turned down, a 16 kHz "air" tone above it is not */
    double inBand = DsRun(2, 1, true, NULL, 10000), air = DsRun(3, 1, true, NULL, 10000), airOpen = DsRun(3, 1, true, NULL, 0);
    Check(inBand < -3 && fabs(air) < 0.5 && airOpen < -6, "de-esser: with a top edge at 10 kHz the band is turned down and what is above it left alone",
          "7 kHz in the band %.1f dB, 16 kHz above it %.2f dB (without the edge %.1f dB)", inBand, air, airOpen);
    {
        /* 29.11, heard alone (RTA_DSLISTEN): a 200 Hz tone and a 7 kHz tone alike; the band goes down by its range of
           8 dB. Between crossovers at 5.5 and 11 kHz the band holds 0.62 of a 7 kHz tone, and 1 - 0.398 of that is taken
           off: 0.37 of the tone, -8.5 dB; and none of the 200 Hz tone */
        RtDsp* d = new RtDsp; d->Init(48000, 2);
        RtaParams p = Blank(); p.flags = RTA_ON | RTA_DEESS | RTA_DSLISTEN; p.dsHz = 5500; p.dsHz2 = 11000; p.dsThrDb = -15; p.dsRangeDb = -8; d->Set(&p);
        const int N = 2 * 48000; std::vector<float> y(N), b(2 * 480);
        for (int t = 0; t < N; t += 480)
        {
            for (int i = 0; i < 480; i++) b[2 * i] = b[2 * i + 1] = (float)(0.05 * sin(2 * PI * 200.0 * (t + i) / 48000.0) + 0.05 * sin(2 * PI * 7000.0 * (t + i) / 48000.0));
            d->Process(b.data(), b.data(), 480);
            for (int i = 0; i < 480; i++) y[t + i] = b[2 * i];
        }
        const double in = 20 * log10(0.05), band = LineDb(y, 48000, 48000, 7000) - in, low = LineDb(y, 48000, 48000, 200) - in;
        Check(fabs(band + 8.5) < 1.5 && low < -40, "de-esser heard alone: what it takes off, and nothing of the voice under its band", "7 kHz %.1f dB (-8.5 expected), 200 Hz %.0f dB", band, low);
        delete d;
    }
}

// 21.11, the compressor's characters and the colour after it
static RtaParams CharParams(int chr, float thr, float ratio, float att, float rel)
{
    RtaParams p = Blank(); p.flags = RTA_ON | RTA_COMP; p.thrDb = thr; p.ratio = ratio; p.attackMs = att; p.releaseMs = rel; p.kneeDb = 0; p.compChar = (float)chr;
    return Alike(p);
}
/* a 1 kHz tone of amp for n samples through d, the envelope (dB) after each block of 48 */
static void ToneEnv(RtDsp& d, double amp, int n, std::vector<double>* envs)
{
    std::vector<float> buf(2 * 48);
    static long long ph = 0;
    for (int t = 0; t < n; t += 48)
    {
        for (int i = 0; i < 48; i++) { double v = amp * sin(2 * PI * 1000 * (ph++) / 48000.0); buf[2 * i] = buf[2 * i + 1] = (float)v; }
        d.Process(buf.data(), buf.data(), 48);
        if (envs) envs->push_back(d.mc.env);
    }
}
static void TestCharacter()
{
    /* FET against clean, the same 10 ms attack: the time to reach 63 % of the reduction */
    double t63[2];
    for (int k = 0; k < 2; k++)
    {
        RtDsp* d = new RtDsp; d->Init(48000, 2); RtaParams p = CharParams(k ? 1 : 0, -30, 4, 10, 200); d->Set(&p);
        ToneEnv(*d, 0.001, 48000, NULL);
        std::vector<double> e; ToneEnv(*d, 0.5, 48000, &e);
        double fin = e.back(); int i = 0; while (i < (int)e.size() && e[i] > 0.63 * fin) i++;
        t63[k] = i * 1.0; delete d;   /* in ms (a block of 48 is 1 ms) */
    }
    /* (30.11: the FET is the 1176 now: it hears the sound as it passes, not 10 ms ahead as the clean one; both are timed
       from the moment the sound reaches the compressor) */
    const double look = RTD_AHEAD / 48.0;
    Check(t63[1] - look < (t63[0] - look) * 0.6, "character FET: the attack is faster than the clean one's", "63 %% of the reduction %.0f ms after the sound reaches it (clean %.0f ms)", t63[1] - look, t63[0] - look);

    /* optical: after a long loud stretch half of the reduction comes back fast, the rest slowly, and slower after a
       longer stretch (its memory) */
    double back100[2], left1s[2];
    for (int k = 0; k < 2; k++)
    {
        RtDsp* d = new RtDsp; d->Init(48000, 2); RtaParams p = CharParams(2, -30, 4, 10, 200); d->Set(&p);
        ToneEnv(*d, 0.001, 24000, NULL);
        ToneEnv(*d, 0.5, k ? 48000 * 4 : 48000 / 2, NULL);
        double start = d->mc.env; std::vector<double> e; ToneEnv(*d, 0.001, 48000 * 2, &e);
        back100[k] = 1 - e[100] / start; left1s[k] = e[1000] / start; delete d;
    }
    Check(back100[1] > 0.35 && left1s[1] > 0.1 && left1s[1] > left1s[0], "character optical: a release in two stages, with a memory",
          "after 4 s of squeezing: %.0f %% back in 100 ms, %.0f %% still on after 1 s (after 0.5 s of squeezing: %.0f %%)", back100[1] * 100, left1s[1] * 100, left1s[0] * 100);

    /* vari-mu (30.11: the Fairchild model, no ratio to set): the ratio grows with the level by itself; its Time Constant
       (in the knee word, 4 x TC): TC 4 lets go far slower than TC 1 */
    {
        RtDsp* d = new RtDsp; d->Init(48000, 2); RtaParams p = CharParams(3, -30, 4, 5, 100); p.kneeDb = 4; d->Set(&p);
        double gr[3]; const double lv[3] = { -24, -18, 0 };   /* dB of the tone's peak: 6, 12 and 30 dB over the threshold */
        for (int k = 0; k < 3; k++) { ToneEnv(*d, pow(10, lv[k] / 20), 48000 * 3, NULL); gr[k] = d->mc.env; }
        double rLow = (lv[1] - lv[0]) / ((lv[1] + gr[1]) - (lv[0] + gr[0])), rHigh = (lv[2] - lv[1]) / ((lv[2] + gr[2]) - (lv[1] + gr[1]));
        Check(rLow < 2.6 && rHigh > rLow + 1.0, "character vari-mu: the ratio grows with the level", "%.1f:1 just over the threshold, %.1f:1 high over it", rLow, rHigh);
        double sw = rtd_want(lv[2], -30, 0, 0, 3);
        Check(fabs(gr[2] - sw) < 1.5, "character vari-mu (Fairchild, feedback): a steady tone settles on its curve", "%.1f dB (its curve %.1f)", gr[2], sw);
        delete d;
        double left[2];
        for (int k = 0; k < 2; k++)
        {
            RtDsp* v = new RtDsp; v->Init(48000, 2); RtaParams q = CharParams(3, -30, 4, 5, 100); q.kneeDb = k ? 16.f : 4.f; v->Set(&q);
            ToneEnv(*v, 0.5, 48000, NULL); double start = v->mc.env; std::vector<double> e; ToneEnv(*v, 0.001, 48000 / 2, &e);
            left[k] = e.back() / start; delete v;
        }
        Check(left[0] < 0.4 && left[1] > 0.8, "character vari-mu: its Time Constant (TC 1 lets go in 0.3 s, TC 4 in 5 s)", "%.0f %% of the reduction still on 0.5 s after (TC 1), %.0f %% (TC 4)", left[0] * 100, left[1] * 100);
    }

    /* 30.11, the models: a steady tone settles on the static curve (the FET's feedback does not move it), the optical on
       its cell's curve; the FET bends the tone a little (its 2nd harmonic), the clean one does not */
    static double g_h3; auto settle = [](int chr, double* h2) {
        RtDsp* d = new RtDsp; d->Init(48000, 2); RtaParams p = CharParams(chr, -30, 4, 1, 100); d->Set(&p);
        const int n = 48000 * 2; std::vector<float> buf(2 * 48), y(n); double sum = 0; int k = 0;
        for (int t = 0; t < n; t += 48)
        {
            for (int i = 0; i < 48; i++) { double v = pow(10, -10 / 20.0) * sin(2 * PI * 1000 * (t + i) / 48000.0); buf[2 * i] = buf[2 * i + 1] = (float)v; }
            d->Process(buf.data(), buf.data(), 48); for (int i = 0; i < 48; i++) y[t + i] = buf[2 * i];
            if (t > n - 9600) { sum += d->mc.env; k++; }
        }
        auto Lv = [&](double fr) { double re = 0, im = 0; for (int i = n / 2; i < n; i++) { double w = 0.5 - 0.5 * cos(2 * PI * (i - n / 2) / (n / 2)); re += y[i] * w * cos(2 * PI * fr * i / 48000.0); im += y[i] * w * sin(2 * PI * fr * i / 48000.0); } return 20 * log10(sqrt(re * re + im * im) + 1e-12); };
        *h2 = Lv(2000) - Lv(1000); g_h3 = Lv(3000) - Lv(1000); delete d; return sum / k; };
    double h2f, h2c, h2o;
    double ef = settle(1, &h2f), ec = settle(0, &h2c), eo = settle(2, &h2o), want = rtd_want(-10, -30, 1.0 / 4 - 1, 0, 0), wo = rtd_optostatic(-10, -30, 4);
    Check(fabs(ef - want) < 1.5, "character FET (1176, feedback): a steady tone settles on the curve", "%.1f dB (the curve %.1f; clean %.1f)", ef, want, ec);
    Check(fabs(eo - wo) < 1.5, "character optical (LA-2A cell): a steady tone settles on its curve", "%.1f dB (its curve %.1f)", eo, wo);
    Check(h2f > -70 && h2f < -30 && h2f > h2c + 10, "character FET: its own 2nd harmonic, small", "%.0f dB under the tone at %.0f dB down (clean %.0f dB)", -h2f, -ef, -h2c);
    double h2v, ev = settle(3, &h2v), h3v = g_h3;
    Check(h3v > -70 && h3v < -30 && h3v > h2v, "character vari-mu: the push-pull tube's bend, mostly the 3rd", "3rd %.0f dB, 2nd %.0f dB under the tone at %.0f dB down", -h3v, -h2v, -ev);
}

/* harmonics of a tone through the colour: the fundamental and the 2nd and 3rd, dB of the fundamental */
static void ColorRun(int type, double f, double amp, double* h2, double* h3, double* fund, double probe = 0, double* atProbe = NULL)
{
    RtDsp* d = new RtDsp; d->Init(48000, 2);
    RtaParams p = Blank(); p.flags = RTA_ON | RTA_COMP; p.ratio = 1; p.colorType = (float)type; p.colorAmt = 100; d->Set(&p);
    int N = 48000 * 2; std::vector<float> buf(2 * 480), y(N);
    for (int t = 0; t < N; t += 480) { for (int i = 0; i < 480; i++) { double v = amp * sin(2 * PI * f * (t + i) / 48000.0); buf[2 * i] = buf[2 * i + 1] = (float)v; } d->Process(buf.data(), buf.data(), 480); for (int i = 0; i < 480; i++) y[t + i] = buf[2 * i]; }
    auto Lv = [&](double fr) { double re = 0, im = 0; for (int i = N / 2; i < N; i++) { double w = 0.5 - 0.5 * cos(2 * PI * (i - N / 2) / (N / 2)); re += y[i] * w * cos(2 * PI * fr * i / 48000.0); im += y[i] * w * sin(2 * PI * fr * i / 48000.0); } return 20 * log10(sqrt(re * re + im * im) + 1e-12); };
    double a1 = Lv(f); *fund = a1; *h2 = Lv(2 * f) - a1; *h3 = Lv(3 * f) - a1;
    if (atProbe) *atProbe = Lv(probe) - a1;
    delete d;
}
static void TestColor()
{
    double h2, h3, a, al;
    ColorRun(1, 1000, 0.5, &h2, &h3, &a);
    Check(h2 > -45 && h2 > h3 + 6, "colour tube: the 2nd harmonic leads", "2nd %.0f dB, 3rd %.0f dB", h2, h3);
    ColorRun(2, 1000, 0.5, &h2, &h3, &a);
    Check(h2 > -45 && h3 > -45, "colour transistor: the 2nd and the 3rd", "2nd %.0f dB, 3rd %.0f dB", h2, h3);
    ColorRun(3, 1000, 0.5, &h2, &h3, &a);
    Check(h3 > -45 && h3 > h2 + 10, "colour tape: the 3rd, symmetric", "3rd %.0f dB, 2nd %.0f dB", h3, h2);
    double lowA, hiA, x2, x3;
    ColorRun(3, 80, 0.01, &x2, &x3, &lowA); ColorRun(3, 1000, 0.01, &x2, &x3, &hiA);
    Check(lowA - hiA > 1, "colour tape: the bump at 80 Hz", "+%.1f dB at 80 Hz against 1 kHz, quiet", lowA - hiA);
    double t1k2, t1k3, t60_2, t60_3;
    ColorRun(4, 1000, 0.5, &t1k2, &t1k3, &a); ColorRun(4, 60, 0.5, &t60_2, &t60_3, &a);
    Check(t60_3 > -40 && t1k3 < t60_3 - 15, "colour transformer: the bass saturates, the rest stays clean", "60 Hz: 3rd %.0f dB; 1 kHz: 3rd %.0f dB", t60_3, t1k3);
    /* 15 kHz through the transistor: its 3rd (45 kHz) must not fold back to 3 kHz */
    ColorRun(2, 15000, 0.7, &h2, &h3, &a, 3000, &al);
    Check(al < -60, "colour: no folding back (15 kHz through the transistor)", "at 3 kHz %.0f dB", al);
    /* strength 0: the sound as it was, only later */
    {
        RtDsp* d = new RtDsp; d->Init(48000, 2); RtaParams p = Blank(); p.flags = RTA_ON | RTA_COMP; p.ratio = 1; p.colorType = 1; p.colorAmt = 0; d->Set(&p);
        int N = 48000; std::vector<float> x(N), y(N), buf(2 * 480); g_rng = 9; for (int i = 0; i < N; i++) x[i] = 0.3f * Noise();
        for (int t = 0; t < N; t += 480) { for (int i = 0; i < 480; i++) buf[2 * i] = buf[2 * i + 1] = x[t + i]; d->Process(buf.data(), buf.data(), 480); for (int i = 0; i < 480; i++) y[t + i] = buf[2 * i]; }
        double e = DiffDb(x, y, d->Latency(), 24000);
        Check(e < -100, "colour at 0 %: the sound as it was, only its delay later", "the rest %.0f dB (delay %d samples)", e, d->Latency());
        delete d;
    }
}



// 21.11, the second compressor (first in the chain, in parts): alone it follows its formula, before the main one the main
// one squeezes what it lets out, its parts squeeze apart, its mix is a parallel compression, and off it changes nothing
static RtaParams C2Params(bool first, bool second, float mix, float thr2, float split, float ratioTop)
{
    RtaParams p = Blank(); p.flags = RTA_ON | (first ? RTA_COMP : 0) | (second ? RTA_COMP2 : 0);
    p.thrDb = -30; p.ratio = 4; p.attackMs = 1; p.releaseMs = 300; p.kneeDb = 0; p = Alike(p);
    for (int i = 0; i < 3; i++) { RtaCompBand q = { thr2, 3, 1, 300, 0, 0 }; p.c2b[i] = q; }
    p.c2b[2].ratio = ratioTop; p.c2Split = split; p.c2Split2 = 0; p.c2Mix = mix; p.c2Char = 0;
    return p;
}
static double C2Run(const RtaParams& p, double f, double inDb, double* gr0)
{
    RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&p);
    double outPeak; SineGain(*d, f, pow(10.0, inDb / 20.0), 3.0, &outPeak);
    if (gr0) *gr0 = d->pc.split ? d->pc.envL : d->pc.env;   /* 02.12: the pre-compressor is RtdComp: its bass part or its whole sound */
    delete d; return outPeak;
}
static void TestComp2()
{
    double worst = 0;
    for (int in = -40; in <= 0; in += 5)
    {
        double out = C2Run(C2Params(false, true, 100, -20, 0, 3), 1000, in, NULL), want = in + rtd_want(in, -20, 1.0 / 3 - 1, 0, 0);
        if (fabs(out - want) > worst) worst = fabs(out - want);
    }
    Check(worst < 0.6, "second compressor alone: its curve", "(worst %.2f dB)", worst);
    /* before the main one: 0 dB in, the second (-20, 3:1) lets out -13.3; the main one (-30, 4:1) then takes 3/4 of 16.7 dB */
    double sec = C2Run(C2Params(false, true, 100, -20, 0, 3), 1000, 0, NULL), both = C2Run(C2Params(true, true, 100, -20, 0, 3), 1000, 0, NULL);
    double wantBoth = sec + rtd_want(sec, -30, 1.0 / 4 - 1, 0, 0);
    Check(fabs(both - wantBoth) < 0.6, "second compressor first: the main one squeezes what it lets out", "second alone %.1f dB, both %.1f dB (%.1f expected)", sec, both, wantBoth);
    /* in two parts at 500 Hz, the top at 1:1: the bass is squeezed, the top is not */
    double bass = C2Run(C2Params(false, true, 100, -20, 500, 1), 100, 0, NULL), top = C2Run(C2Params(false, true, 100, -20, 500, 1), 4000, 0, NULL);
    double wantBass = rtd_want(0, -20, 1.0 / 3 - 1, 0, 0);
    Check(fabs(bass - wantBass) < 1 && fabs(top) < 0.3, "second compressor in parts: each part by its own settings", "100 Hz %.1f dB (%.1f expected), 4 kHz %.2f dB (1:1)", bass, wantBass, top);
    double full = C2Run(C2Params(false, true, 100, -20, 0, 3), 1000, 0, NULL), half = C2Run(C2Params(false, true, 50, -20, 0, 3), 1000, 0, NULL);
    double gl = pow(10.0, full / 20.0), wantHalf = 20 * log10(0.5 + 0.5 * gl);
    Check(fabs(half - wantHalf) < 0.6, "second compressor mix 50 %: the plain sound beside (parallel)", "%.1f dB (%.1f expected; all squeezed %.1f)", half, wantHalf, full);
    double off = C2Run(C2Params(false, false, 100, -20, 0, 3), 1000, -6, NULL);
    Check(fabs(off + 6) < 0.05, "second compressor off: nothing changes", "%.2f dB", off);
}

// 29.11, the low cut and the microphone's order (RTA_MICCHAIN): low cut -> gate -> equalizer -> de-esser -> second
// compressor -> compressor. What must hold: the cut takes the rumble and leaves the voice; the gate reads the sound
// BEFORE the second compressor (noise that compressor would lift over the threshold stays shut); both compressors read
// the sound AFTER the equalizer; switched on with nothing in it, and switched off, the sound is only late, by Latency().
/* 02.12 (the user: «они одинаковые»): the pre-compressor and the main one are one code. The same settings on either,
   the other off, give the same sound sample for sample (on a microphone both have a look-ahead line, so the sound is
   as late either way): in one part and in three, in each character, with listening to a part */
static void TestSameCompressors()
{
    const int R = 48000, N = R * 3;
    std::vector<float> src(2 * N); g_rng = 4242;
    for (int i = 0; i < N; i++)
    {
        if (i < R / 2) { src[2 * i] = src[2 * i + 1] = 0; continue; }   /* half a second of silence: the settings glide into place first */
        double t = (double)i / R, burst = (i / (R / 4)) % 2 ? 0.6 : 0.05;   /* loud and quiet in turn, every 250 ms */
        double v = burst * (0.5 * sin(2 * PI * 80 * t) + 0.3 * sin(2 * PI * 1000 * t) + 0.2 * sin(2 * PI * 7000 * t)) + 0.01 * Noise();
        src[2 * i] = (float)v; src[2 * i + 1] = (float)(v * 0.8 + 0.01 * Noise());
    }
    auto run = [&](const RtaParams& p, std::vector<float>& y) {
        RtDsp* d = new RtDsp; d->Init(R, 2); d->Set(&p);
        y = src; for (int t = 0; t < N; t += 480) d->Process(&y[2 * t], &y[2 * t], 480);
        delete d;
    };
    int bad = 0; double worst = 0;
    for (int chr = 0; chr < 4; chr++)
        for (int parts = 1; parts <= 3; parts += 2)
            for (int muted = 0; muted < 2; muted++)
            {
                RtaCompBand q[3] = { { -30, 4, 5, 120, 6, 8 }, { -26, 3, 10, 200, 4, 6 }, { -34, 6, 2, 80, 8, 10 } };
                if (chr == 1) { q[0].ratio = 4; q[1].ratio = 8; q[2].ratio = 12; }
                RtaParams a = Blank(), b = Blank();
                a.flags = RTA_ON | RTA_MICCHAIN | RTA_COMP2; b.flags = RTA_ON | RTA_MICCHAIN | RTA_COMP;
                for (int k = 0; k < 3; k++) a.c2b[k] = q[k];
                b.thrDb = q[0].thrDb; b.ratio = q[0].ratio; b.attackMs = q[0].attackMs; b.releaseMs = q[0].releaseMs; b.kneeDb = q[0].kneeDb; b.makeupDb = q[0].makeupDb;
                b.cb[0] = q[1]; b.cb[1] = q[2];
                a.c2Char = b.compChar = (float)chr; a.c2Mix = b.mixPct = 80;
                b.colorType = 0; b.colorAmt = 0;   /* (the colour comes with the main compressor only: it stands after it) */
                if (parts == 3) { a.c2Split = b.splitHz = 200; a.c2Split2 = b.split2Hz = 3000; }
                if (muted) { a.c2Mute = 2; b.mute = 2; }
                std::vector<float> ya, yb; run(a, ya); run(b, yb);
                double d = 0; int first = -1; double dl = 0; for (int i = 0; i < 2 * N; i++) { double e = fabs((double)ya[i] - yb[i]); if (e > d) d = e; if (e > 1e-5 && first < 0) first = i / 2; if (i >= 2 * (N - R) && e > dl) dl = e; }
                if (d > 1e-5) printf("      first apart at sample %d, last second %.2e\n", first, dl);
                if (d > worst) worst = d;
                if (d > 1e-5) { bad++; printf("      character %d, %d part(s), listening %d: differ by %.2e\n", chr, parts, muted, d); }
            }
    Check(bad == 0, "the pre-compressor and the main compressor: the same settings, the same sound", "(4 characters x 1 and 3 parts x listening; the most apart %.1e)", worst);
}

static void TestMicChain()
{
    {
        RtaParams p = Blank(); p.flags = RTA_ON | RTA_LOWCUT; p.lowCutHz = 80;
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&p);
        double lo = SineGain(*d, 30, 0.1, 2.0), at = SineGain(*d, 80, 0.1, 2.0), hi = SineGain(*d, 200, 0.1, 2.0), top = SineGain(*d, 1000, 0.1, 2.0);
        Check(lo < -32 && fabs(at + 3) < 0.3 && fabs(hi) < 0.2 && fabs(top) < 0.02, "low cut 80 Hz: 24 dB/oct, the voice left alone",
              "30 Hz %.1f dB, 80 Hz %.2f, 200 Hz %.2f, 1 kHz %.3f", lo, at, hi, top);
        p.flags = RTA_ON; d->Init(48000, 2); d->Set(&p);
        double off = SineGain(*d, 30, 0.1, 2.0);
        Check(fabs(off) < 0.02, "low cut off: the bass passes as it is", "30 Hz %.3f dB", off);
        p.flags = RTA_ON | RTA_LOWCUT; p.lowCutHz = 0; d->Init(48000, 2); d->Set(&p);
        Check(fabs(SineGain(*d, 80, 0.1, 2.0) + 3) < 0.3, "low cut with no frequency written: 80 Hz");
        /* the slope: 12, 36 and 48 dB/oct an octave under the frequency, -3 dB at it whatever the slope */
        double oct[5] = { 0 }, at3[5] = { 0 };
        for (int n = 1; n <= 4; n++)
        {
            p.flags = RTA_ON | RTA_LOWCUT; p.lowCutHz = 100; p.lowCutSlope = (float)n; d->Init(48000, 2); d->Set(&p);
            oct[n] = SineGain(*d, 50, 0.1, 2.0); at3[n] = SineGain(*d, 100, 0.1, 2.0);
        }
        Check(fabs(oct[1] + 12.3) < 0.5 && fabs(oct[2] + 24.1) < 0.5 && fabs(oct[3] + 36.1) < 0.6 && fabs(oct[4] + 48.2) < 0.8
              && fabs(at3[1] + 3) < 0.3 && fabs(at3[2] + 3) < 0.3 && fabs(at3[3] + 3) < 0.3 && fabs(at3[4] + 3) < 0.3,
              "low cut's slope: 12 / 24 / 36 / 48 dB an octave under, -3 dB at the frequency",
              "%.1f / %.1f / %.1f / %.1f dB; at it %.2f / %.2f / %.2f / %.2f", oct[1], oct[2], oct[3], oct[4], at3[1], at3[2], at3[3], at3[4]);
        delete d;
    }
    /* noise at about -50 dB, a second compressor that lifts it to about -33 (-60, 3:1, +24), the gate at -40 / -40 dB:
       in the order of before the gate reads -33 and stays open; in the microphone's order it reads -50 and shuts */
    auto noiseOut = [](uint32_t flags) {
        RtaParams p = Blank(); p.flags = RTA_ON | RTA_COMP2 | flags; p.gateThrDb = -40; p.gateRangeDb = -40; p.gateReleaseMs = 100;
        for (int i = 0; i < 3; i++) { RtaCompBand q = { -60, 3, 5, 100, 0, 24 }; p.c2b[i] = q; }
        p.c2Mix = 100; p.c2Char = 0;
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&p);
        const int R = 48000, N = 2 * R; std::vector<float> b(2 * 480); double so = 0; g_rng = 99;
        for (int t = 0; t < N; t += 480)
        {
            for (int i = 0; i < 480; i++) b[2 * i] = b[2 * i + 1] = 0.003f * Noise();
            d->Process(b.data(), b.data(), 480);
            if (t >= R) for (int i = 0; i < 480; i++) so += (double)b[2 * i] * b[2 * i];
        }
        delete d; return 10 * log10(so / R + 1e-20);
    };
    double open = noiseOut(RTA_MICCHAIN), shut = noiseOut(RTA_MICCHAIN | RTA_GATE), was = noiseOut(RTA_GATE), wasOpen = noiseOut(0);
    /* (-40 dB of the gate, less the 6.7 dB the compressor took off the noise while it was over its threshold) */
    Check(shut - open < -30, "microphone's order: the gate reads the sound before the second compressor", "noise %.1f dB with the gate, %.1f without", shut, open);
    /* 02.12: without the flag (output devices) the same order: the order of before is gone */
    Check(fabs(was - shut) < 0.05 && fabs(wasOpen - open) < 0.05, "no flag: the same order as the microphone's", "%.1f / %.1f dB (with the flag %.1f / %.1f)", was, wasOpen, shut, open);
    /* a 1 kHz tone at -26 dB, a bell of +12 dB there: a compressor at -20 reads -26 before the equalizer (nothing to
       do) and -14 after it */
    auto toneOut = [](uint32_t flags, bool second) {
        RtaParams p = Blank(); p.flags = RTA_ON | RTA_EQ | flags | (second ? RTA_COMP2 : RTA_COMP);
        Band(p, 0, RTA_BELL, 1000, 12, 1);
        p.thrDb = -20; p.ratio = 4; p.attackMs = 1; p.releaseMs = 300; p.kneeDb = 0; p = Alike(p);
        for (int i = 0; i < 3; i++) { RtaCompBand q = { -20, 3, 1, 300, 0, 0 }; p.c2b[i] = q; }
        p.c2Mix = 100; p.c2Char = 0;
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&p);
        double pk; SineGain(*d, 1000, pow(10.0, -26 / 20.0), 3.0, &pk);
        delete d; return pk;
    };
    double c2New = toneOut(RTA_MICCHAIN, true), c2Old = toneOut(0, true), cNew = toneOut(RTA_MICCHAIN, false), cOld = toneOut(0, false);
    double want2 = -14 + rtd_want(-14, -20, 1.0 / 3 - 1, 0, 0), want1 = -14 + rtd_want(-14, -20, 1.0 / 4 - 1, 0, 0);
    Check(fabs(c2New - want2) < 0.6 && fabs(c2Old - c2New) < 0.05, "both orders: the second compressor reads the equalized sound",
          "%.1f dB (%.1f expected); without the flag %.1f", c2New, want2, c2Old);
    Check(fabs(cNew - want1) < 0.6 && fabs(cOld - cNew) < 0.05, "both orders: the main compressor reads the equalized sound",
          "%.1f dB (%.1f expected); without the flag %.1f", cNew, want1, cOld);
    /* a click through it: on with nothing in it, and switched off, it comes out Latency() samples later and nothing else */
    for (int on = 0; on < 2; on++)
    {
        RtaParams p = Blank(); p.flags = RTA_MICCHAIN | (on ? RTA_ON : 0);
        RtDsp* d = new RtDsp; d->Init(48000, 2); d->Set(&p);
        const int N = 48000, at = 24000, L = d->Latency(); std::vector<float> b(2 * N, 0.f);
        b[2 * at] = b[2 * at + 1] = 0.5f;
        for (int t = 0; t < N; t += 480) d->Process(&b[2 * t], &b[2 * t], 480);
        double rest = 0; for (int i = 0; i < N; i++) if (i != at + L) rest += fabs(b[2 * i]);
        Check(fabs(b[2 * (at + L)] - 0.5f) < 1e-4 && rest < 1e-4, on ? "microphone's order, on and empty: the sound is only late" : "microphone's order, switched off: the sound is only late",
              "click %.4f at +%d samples, the rest %.6f", b[2 * (at + L)], L, rest);
        delete d;
    }
    /* the gate there opens in 1 ms (no look-ahead): the first 5 ms of a word lose little */
    {
        RtDsp* d = new RtDsp; d->Init(48000, 2);
        RtaParams p = Blank(); p.flags = RTA_ON | RTA_MICCHAIN | RTA_GATE; p.gateThrDb = -35; p.gateRangeDb = -40; p.gateReleaseMs = 100; d->Set(&p);
        const int R = 48000, n1 = R, N = n1 + R / 2, L = d->Latency(); std::vector<float> in(2 * N), out(2 * N); g_rng = 777;
        for (int i = 0; i < N; i++) { float v = 0.003f * Noise(); if (i >= n1) v += (float)(0.1 * sin(2 * PI * 1000.0 * (i - n1) / R)); in[2 * i] = in[2 * i + 1] = v; }
        out = in; for (int t = 0; t < N; t += 480) d->Process(&out[2 * t], &out[2 * t], 480);
        auto gain = [&](int a, int b) { double si = 0, so = 0; for (int i = a; i < b && i + L < N; i++) { si += (double)in[2 * i] * in[2 * i]; so += (double)out[2 * (i + L)] * out[2 * (i + L)]; } return 10 * log10((so + 1e-20) / (si + 1e-20)); };
        double onset = gain(n1, n1 + R / 200), body = gain(n1 + R / 10, N - R / 10), noise = gain(R / 2, n1 - R / 20);
        Check(onset > -2.5 && fabs(body) < 0.3 && noise < -36, "microphone's order: the gate opens in 1 ms", "first 5 ms %.2f dB, the tone %.2f, the noise before %.1f", onset, body, noise);
        delete d;
    }
}

// 21.11, what the chains cost (apotest --cost): each one fed 30 s of a voice with noise at the rate and in the calls the
// real device gets, the best of three runs, as a share of one core
static double CostOf(RtaParams p, double rate, int frames)
{
    double best = 1e9;
    for (int run = 0; run < 3; run++)
    {
        RtDsp* d = new RtDsp; d->Init(rate, 2);
        d->Set(&p);
        const int secs = 30, total = (int)(rate * secs) / frames * frames; std::vector<float> buf(2 * frames), x(total); g_rng = 7;
        for (int i = 0; i < total; i++) x[i] = (float)(0.3 * Voice(i / rate, true) + 0.01 * Noise());   /* made before the clock starts */
        LARGE_INTEGER f0, t0, t1; QueryPerformanceFrequency(&f0); QueryPerformanceCounter(&t0);
        for (int t = 0; t < total; t += frames)
        {
            for (int i = 0; i < frames; i++) buf[2 * i] = buf[2 * i + 1] = x[t + i];
            d->Process(buf.data(), buf.data(), frames);
        }
        QueryPerformanceCounter(&t1);
        double c = (double)(t1.QuadPart - t0.QuadPart) / f0.QuadPart / secs;
        if (c < best) best = c;
        delete d;
    }
    return best;
}
static void CostRun()
{
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
    auto eq = [](RtaParams& p) {
        Band(p, 0, RTA_HIGHPASS | (3u << 8), 80, 0, 0.707f);   /* a cut at 48 dB/oct */
        for (int i = 1; i < 12; i++) Band(p, i, RTA_BELL | (i == 6 ? (2u << 8) : 0), 50.f * (float)pow(1.75, i), (i % 2 ? 3.f : -3.f), 1.4f);
    };
    auto comp3 = [](RtaParams& p, float chr, float col) {
        p.thrDb = -24; p.ratio = 4; p.attackMs = 10; p.releaseMs = 150; p.kneeDb = 6; p = Alike(p);
        p.splitHz = 250; p.split2Hz = 4000; p.compChar = chr; p.colorType = col; p.colorAmt = col > 0 ? 50.f : 0.f; p.mixPct = 70;
    };
    struct Row { const char* name; RtaParams p; double rate; int frames; };
    std::vector<Row> rows;
    RtaParams p;
    /* the output (headphones / speakers): 48 kHz, 480 frames */
    p = Blank(); p.flags = 0; rows.push_back({ "output: the effect attached, switched off", p, 48000, 480 });
    p = Blank(); p.flags = RTA_ON; rows.push_back({ "output: on, every effect off", p, 48000, 480 });
    p = Blank(); p.flags = RTA_ON | RTA_EQ | RTA_COMP | RTA_LIMIT; eq(p); comp3(p, 0, 0); rows.push_back({ "output: EQ 12 + compressor in 3 parts + limiter", p, 48000, 480 });
    p = Blank(); p.flags = RTA_ON | RTA_EQ | RTA_COMP | RTA_LIMIT; eq(p); comp3(p, 3, 3); rows.push_back({ "output: the same, tube character + tape colour", p, 48000, 480 });
    /* the microphone: 44.1 kHz, 448 frames (as the user's) */
    auto mic = [&](uint32_t extra) {
        RtaParams q = Blank(); q.flags = RTA_ON | RTA_GATE | RTA_DENOISE | RTA_DEREVERB | RTA_EQ | RTA_DEESS | RTA_COMP2 | RTA_COMP | RTA_LIMIT | extra;
        q.mute = (100u << 8) | (60u << 16) | (100u << 24); q.gateThrDb = -50; q.gateRangeDb = -20; q.gateReleaseMs = 150;
        eq(q); q.dsHz = 5500; q.dsHz2 = 10000; q.dsThrDb = -20; q.dsRangeDb = -8; comp3(q, 3, 3);
        for (int i = 0; i < 3; i++) { RtaCompBand b = { -20, 3, 5, 200, 6, 0 }; q.c2b[i] = b; }
        q.c2Split = 250; q.c2Split2 = 4000; q.c2Mix = 100; q.c2Char = 1;
        return q;
    };
    p = Blank(); p.flags = RTA_ON | RTA_RESO; rows.push_back({ "mic: the resonance suppressor alone", p, 44100, 448 });
#ifdef RTD_OWN
    rows.push_back({ "mic: everything (noise and room by the own network)", mic(0), 44100, 448 });
#endif
#ifdef RTD_TONE
    rows.push_back({ "mic: everything, the tone too", mic(RTA_TONE), 44100, 448 });
    rows.push_back({ "mic: the same and the resonance suppressor", mic(RTA_TONE | RTA_RESO), 44100, 448 });
#endif
    for (auto& r : rows) printf("  %-52s %6.2f %% of one core\n", r.name, CostOf(r.p, r.rate, r.frames) * 100);
}

int wmain(int argc, wchar_t** argv)
{
    _mm_setcsr(_mm_getcsr() | 0x8040);
    if (argc >= 2 && wcscmp(argv[1], L"--cost") == 0) { CostRun(); return 0; }
    TestDsp();
    TestLimiterQuality();
    TestGate();
#ifdef RTD_OWN
    TestOwn();
#else
    printf("skip  the own network: built without its weights (rtnet_weights.h)\n");
#endif
    TestPath();
#ifdef RTD_TONE
    TestTone();
#else
    printf("skip  tone: the weights have no tone answer\n");
#endif
#ifdef RTD_ROOMNET
    TestRoomNet();
#else
    printf("skip  room by the network: the weights have no room answer\n");
#endif
    TestDeEss();
    TestCharacter();
    TestReso();
    TestComp2();
    TestSameCompressors();
    TestMicChain();
    TestColor();
    if (argc >= 3) { CoInitializeEx(NULL, COINIT_MULTITHREADED); TestApo(argv[1], argv[2]); }
    printf(g_fail ? "\n%d CHECK(S) FAILED\n" : "\nall checks passed\n", g_fail);
    return g_fail;
}
