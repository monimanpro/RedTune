// What Red Tune (the page «Звук») and the sound effect (RedTuneApo.dll inside Windows' audiodg.exe) share: one file,
// %ProgramData%\RedTune\audio.bin, mapped into memory by both. The program writes the settings, the effect reads them
// on every block of sound and writes back the meters and a short stretch of the processed sound (for the spectrum).
// One slot per output device. src\AudioFx.cs holds the same layout: change both together and raise RTA_LAYOUT.
#pragma once
#include <stdint.h>

#define RTA_MAGIC   0x55415452u /* "RTAU" */
#define RTA_LAYOUT  8u          /* 2 (19.11): the compressor in up to three parts with settings of their own; meters per part;
                                   3 (21.11): the de-esser's settings and meter, and spare words in both for what comes next;
                                   4 (21.11): the second compressor (microphones), and eight more spare words;
                                   5 (21.11): the second compressor in up to three parts, first in the chain, meters per part;
                                   6 (28.11): the resonance suppressor's settings and its picture in the meters;
                                   7 (29.11): that picture is the cut itself, bin by bin (the meters are 640 bytes);
                                   8 (02.12): the pre-compressor's peaks in and out, and six spare words (672 bytes) */
#define RTA_SLOTS   16
#define RTA_BANDS   12
#define RTA_RING    4096        /* mono samples of the output, for the spectrum */
#define RTA_RSPTS   6           /* the points of the resonance suppressor's sensitivity curve */
#define RTA_RSBINS  512         /* its picture. 02.12, night (version 26): the cut at 512 frequencies on a log scale, 80 Hz ..
                                   20.5 kHz (rtreso.h cellCut: under 2 kHz the cuts are made by narrow filters, and a bin of
                                   the frame, 47 Hz, drew them as blocks). Before: the cut of every bin of the 48 kHz path's frame (47 Hz apart, 0 .. 24 kHz).
                                   29.11 (the user, of the picture by cells: «ты не можешь показывать именно то, что убираешь?»):
                                   64 and then 128 cells on a log scale showed blocks; now the page gets what the effect does */

/* flags */
#define RTA_ON      1u          /* the whole effect */
#define RTA_EQ      2u
#define RTA_COMP    4u
#define RTA_LIMIT   8u
#define RTA_GATE    16u         /* 21.11: the noise gate (microphones), first in the chain */
#define RTA_DENOISE 32u         /* 21.11: RNNoise before the gate; its strength (0..100 %) in bits 8..15 of mute */
#define RTA_DEREVERB 64u        /* 21.11: the room's tail taken off after the denoiser; its strength (0..100 %) in bits 16..23 of mute */
#define RTA_DFN     128u        /* 21.11: the denoiser is DeepFilterNet 3 instead of RNNoise (its strength: how deep the noise may go) */
#define RTA_DEESS   256u        /* 21.11: the de-esser, after the equalizer (dsHz, dsThrDb, dsRangeDb) */
#define RTA_COMP2   512u        /* 21.11: the second compressor, first in the chain (before the equalizer), c2b/c2Split */
#define RTA_OWN     1024u       /* 27.11: the denoiser is Red Tune's own network (rtnet.h); its strength is a mix as RNNoise's. An
                                   effect without it (older, or built without the weights) runs RNNoise: no RTA_DFN goes with it */
#define RTA_ROOMNET 2048u       /* 27.11: the reverb remover (RTA_DEREVERB, its strength as before) is the own network's second
                                   answer instead of the plain one. An effect without it (older, or weights without the room's
                                   answer) runs the plain one */
#define RTA_TONE    4096u       /* 28.11: the microphone's tone mended by the own network's third answer (the voice of a poor
                                   microphone brought towards a studio one's); its strength (0..100 %) in bits 24..31 of
                                   mute. An effect without it (older, or weights without that answer) leaves the tone alone */
#define RTA_RESO    8192u       /* 28.11 (layout 6): the resonance suppressor (rtreso.h) in the 48 kHz path's last frame, after
                                   the denoiser, the room and the tone: rsPts, rsDepth, rsSharp, rsAttackMs, rsReleaseMs, rsLearn */
#define RTA_RESOLISTEN 16384u   /* ...what it cuts goes out instead of what it leaves (to find a resonance by ear); never saved */
#define RTA_DSLISTEN 131072u    /* 29.11: what the de-esser takes off goes out instead of what it leaves (to hear whether it
                                   takes sibilants only); never saved */
#define RTA_LOWCUT  32768u      /* 29.11 (version 13): a low cut (lowCutHz, lowCutSlope: 12..48 dB/oct) on the sound as it leaves the 48 kHz path,
                                   before everything else: the fans' rumble must not reach the gate and the compressors */
#define RTA_MICCHAIN 65536u     /* 29.11 (version 13, the user: «давай определимся с цепочкой»): the microphone's order —
                                   low cut -> gate -> equalizer -> de-esser -> second compressor -> compressor -> limiter;
                                   the gate reads the sound before any compressor, both compressors read it after the
                                   equalizer and the de-esser. 02.12 (version 16): output devices run in this order too
                                   (the old one read the compressor's level before the equalizer), so the flag no longer
                                   changes anything */

#define RTA_OTT     262144u     /* 30.11 (the user: «го», after Xfer OTT / Ableton's preset «OTT»): the sound in three parts
                                   (88.3 Hz, 2.5 kHz), each squeezed down above one threshold and pulled up below another,
                                   just before the limiter: ottDepth .. ottDown, ottLowDb .. ottHighDb; meters ottGr */

/* band types */
enum { RTA_OFF = 0, RTA_BELL = 1, RTA_LOWSHELF = 2, RTA_HIGHSHELF = 3, RTA_HIGHPASS = 4, RTA_LOWPASS = 5, RTA_NOTCH = 6 };

#pragma pack(push, 4)
/* 21.11: type = the kind (below) | (slope - 1) << 8, the slope 1..4 for every kind (the dial «Крутизна»): a cut of
   12..48 dB/oct, a shelf of one to four shelves in a row (a steeper turn), a bell from smooth to straight (a flat top
   and steep sides), a notch of one to four in a row. 0 in those bits is slope 1, as written before; an older effect
   turns a band with them off. */
typedef struct RtaBand { uint32_t type; float freq, gainDb, q; } RtaBand;            /* 16 bytes */

/* the compressor's settings of one part of the sound */
typedef struct RtaCompBand { float thrDb, ratio, attackMs, releaseMs, kneeDb, makeupDb; } RtaCompBand;   /* 24 bytes */

typedef struct RtaParams                                                             /* 600 bytes */
{
    uint32_t flags;
    float preampDb;
    RtaBand bands[RTA_BANDS];
    float thrDb, ratio, attackMs, releaseMs, kneeDb, makeupDb, mixPct;               /* the compressor */
    float ceilDb;                                                                    /* the limiter */
    float splitHz;              /* the compressor in parts, the bass under this frequency apart; 0 = one part */
    float split2Hz;             /* a second split above the first: three parts (bass, middle, top); 0 = two parts at most */
    /* 19.11, listening to the parts (solo and mute on the page): bit b set = part b of the compressor ([0] the bass,
       [1] the middle, [2] the top) does not go out. Only while the sound is in parts; the program never saves it.
       21.11: bits 8..15 = the denoiser's strength, 0..100 % (an older effect masks them away); bits 16..23 = the
       strength of the reverb remover, 0..100 %; 28.11: bits 24..31 = the strength of the tone (RTA_TONE), 0..100 % */
    uint32_t mute;
    /* 21.11, the noise gate (in the three words that were reserved, so the layout stays 2 and an older effect simply
       ignores them): it lets the sound through only while it is above gateThrDb; under it the sound is turned down by
       gateRangeDb (<= 0) and comes back down over gateReleaseMs once it has stayed under for the hold (150 ms). */
    float gateThrDb, gateRangeDb, gateReleaseMs;
    /* The compressor's settings of the parts above the bass: [0] the middle (used with three parts), [1] the top (with
       two parts it is everything above the split). thrDb .. makeupDb above are the bass part's, and the whole sound's
       while it is in one part. */
    RtaCompBand cb[2];
    /* 21.11 (layout 3), the de-esser: the top above dsHz is turned down while it stands out of the whole sound by more
       than dsThrDb (a level relative to the sound's own, so a quiet microphone is treated as a loud one), by at most
       dsRangeDb (<= 0) */
    float dsHz, dsThrDb, dsRangeDb;
    float dsHz2;                /* 21.11 (the user): the band's top edge; what is above it is left alone (0: no top edge) */
    /* 21.11 (the user): the compressor's character (0 clean VCA, 1 FET, 2 optical, 3 vari-mu tube) and its colour after
       it (0 none, 1 tube, 2 transistor, 3 tape, 4 transformer) with its strength 0..100; colour only with the compressor on */
    float compChar, colorType, colorAmt;
    float lowCutHz;             /* 29.11 (in the word that was spare, so the layout stays): the low cut's frequency (RTA_LOWCUT);
                                   0 as written before = 80 Hz */
    /* 21.11 (layout 5, the user: «both alike, the main one with the limiter last»): the second compressor, first in the
       chain (on the sound as it comes, before the gate, the equalizer and the main compressor, which then reads what it
       lets out), in up to three parts as the main one: c2b [0] the bass (or the whole sound), [1] the middle, [2] the top;
       c2Split / c2Split2 as splitHz / split2Hz; mix (100 = all squeezed, less = the plain sound beside: a parallel
       compression) and character (as compChar) */
    RtaCompBand c2b[3];
    float c2Split, c2Split2, c2Mix, c2Char;
    float lowCutSlope;          /* 29.11 (in a word that was spare): the low cut's slope, 1..4 = 12..48 dB/oct; 0 as written before = 2 */
    /* 30.11 (in the words that were spare, so the layout stays), OTT (RTA_OTT): depth 0..100 (the processed sound mixed
       with the plain, part by part), time 10..400 % (the preset's attack and release scaled), in and out gain (dB),
       how much of the upward and of the downward squeeze 0..100 %; the parts' own gains in spare3's words below */
    float ottDepth, ottTime, ottInDb, ottOutDb, ottUp, ottDown;
    float chrAmt;               /* 02.12 (in the word that was spare): how much of the FET / vari-mu model's own harmonics, 0..100 %
                                   (the main compressor; shown on the page as a row of its own, besides the colour) */
    /* 28.11 (layout 6), the resonance suppressor (RTA_RESO): its sensitivity curve, six points written as bands (a
       kind of 1..5, the slope less one in bits 8..15; up = caught sooner and deeper there, a cut = left alone beyond
       it); the depth, the sharpness and the learned part 0..100; attack and release in ms */
    RtaBand rsPts[RTA_RSPTS];
    float rsDepth, rsSharp, rsAttackMs, rsReleaseMs, rsLearn;
    float ottLowDb, ottMidDb, ottHighDb;    /* 30.11: OTT's parts' gains (L, M, H), dB, over the preset's own */
    float ottXo1, ottXo2;       /* 30.11 (the user: the parts' edges set too): OTT's crossovers, Hz; 0 = Xfer's 88.3 / 2500 */
    uint32_t c2Mute;            /* 02.12 (in a word that was spare): listening to the pre-compressor's parts, as bits 0..2 of mute
                                   for the main one (bit b = part b silent; never saved) */
    float c2ChrAmt;             /* 02.12 (in the word that was spare): the same for the pre-compressor */
} RtaParams;

typedef struct RtaMeters                                                             /* 672 bytes, written by the effect */
{
    uint32_t beat;              /* +1 on every block: the program sees the effect is alive */
    uint32_t rate, channels, frames;   /* frames: low 16 bits the last block's frames; 21.11 (version 4): high 16 bits the
                                          room's reverb time the reverb remover hears, ms (0 while it is off) */
    float inPeak, outPeak;      /* linear, the highest of the last ~0.3 s */
    float grDb, limDb;          /* gain taken off by the compressor and by the limiter, dB (<= 0), the deepest of the last ~0.3 s */
    uint32_t pid, version, faults, ringPos;
    /* per part of the compressor ([0] the bass or the whole sound, [1] the middle, [2] the top): the gain it takes off,
       dB (<= 0, the deepest of the last ~0.3 s), and the level it reads, dB (the highest of the last ~0.3 s) */
    float bandGr[3], bandLv[3];
    float gateDb;               /* 21.11: what the gate takes off, dB (<= 0, the deepest of the last ~0.3 s); 0 while it is off */
    float vad;                  /* 21.11: the denoiser's voice probability, 0..1 (the highest of the last ~0.3 s); 0 while it is off */
    float dsDb;                 /* 21.11 (layout 3): what the de-esser takes off the top, dB (<= 0, the deepest of the last ~0.3 s) */
    float c2Gr[3];              /* 21.11 (layout 5): what each part of the second compressor takes off, dB (<= 0, the deepest of ~0.3 s) */
    float c2Lv[3];              /* ...and the level each part reads, dB (-140 while off or not in parts) */
    float toneLo;               /* 28.11 (version 11, in a word that was spare): what the tone's answer does at its strength
                                   now, dB, the mean under 280 Hz (0 while it is off; the page no longer has the tone) */
    float compIn;               /* 02.12 (version 16, in the word that was the tone's top): the highest sample that came into
                                   the compressor lately, linear (as inPeak; after the equalizer: the page's monitor draws it) */
    /* 29.11 (layout 7): what the resonance suppressor takes off every bin of its frame, in tenths of a dB (0..255),
       the deepest of the last few frames (the page looks thirty times a second, the effect works a hundred) */
    uint8_t rsCut[RTA_RSBINS];
    float ottGr[3];             /* 30.11 (version 15, in the words that were spare): what OTT's squeeze does to each part now,
                                   dB (+ pulled up, - pushed down; without the preset's gains), the mean of the last block */
    float c2In, c2Out;          /* 02.12 (layout 8): the highest sample into and out of the pre-compressor lately, linear (as
                                   inPeak / compIn: the page draws the pre-compressor with the same picture as the main one) */
    float spareM[6];
} RtaMeters;

typedef struct RtaSlot
{
    uint8_t endpoint[16];       /* the device's GUID ({0.0.0.00000000}.{this}); all zero = a free slot */
    volatile long seq;          /* odd while the program is writing p; the effect takes p only at an even, unchanged value */
    uint32_t pad;
    RtaParams p;
    RtaMeters m;
    float ring[RTA_RING];
} RtaSlot;

/* 48 bytes in the header (they were reserved): the last calls Windows made to the effect, whatever the device.
   Written by the effect off the sound thread, shown by --audio-status: on which step a device does not take it. */
typedef struct RtaDiag
{
    uint32_t created;           /* objects Windows made since its sound process started */
    uint32_t inits;             /* Initialize calls */
    uint32_t initSize;          /* the size of the data of the last one */
    uint32_t initInfo;          /* low byte: devices in its collection; 0x100 the device was read, 0x200 "only to list the effects", 0x400 the base class refused */
    uint8_t  endpoint[16];      /* the device of the last Initialize */
    uint32_t locks;             /* LockForProcess calls */
    uint32_t lockHr;            /* what the last one returned */
    uint32_t formatHr;          /* the last refusal of a sound format (0 = none) */
    uint32_t pid;               /* the sound process that wrote this */
} RtaDiag;

typedef struct RtaShared
{
    uint32_t magic, layout, slotSize, slotCount;
    RtaDiag diag;
    RtaSlot slots[RTA_SLOTS];
} RtaShared;
#pragma pack(pop)
