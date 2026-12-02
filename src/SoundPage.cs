using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RedTune
{
    // 18.11: «Звук». The output device, its volume, and Red Tune's own processing in Windows' chain of effects for it
    // (AudioFx): equalizer, compressor, limiter. Every device has its own settings. Moving anything goes to the effect at
    // once (the shared file); the system itself is touched only by the switch «Обработка звука» the first time it is
    // turned on for a device, and by «Убрать», both after a question.
    class SoundPage : Page
    {
        readonly Settings settings;
        List<SoundDevice> devices = new List<SoundDevice>();
        SoundDevice dev; SoundParams p = SoundParams.Start(); AudioFx.FxState state = new AudioFx.FxState();
        bool loading, busy;

        readonly DropButton devBtn = new DropButton(), presetBtn = new DropButton();
        readonly FlatButton makeDefault = new FlatButton("Сделать основным"), savePreset = new FlatButton("Сохранить как…"), dropPreset = new FlatButton("Удалить"), resetAll = new FlatButton("Сбросить"), remove = new FlatButton("Убрать");
        // 29.11 (the user: «давай в звуке, вход и выход, поменяем все свитчеры на кнопки»): every switch of this page, on both
        // tabs, is the round lamp button (LampButton) now: dark = off, burning = on
        readonly LampButton onT = new LampButton(), eqT = new LampButton(), compT = new LampButton(), limT = new LampButton(), muteT = new LampButton(), nahimicT = new LampButton();
        readonly Slider vol = new Slider(0, 100, 50, "%"), thr = new Slider(-60, 0, -18, "дБ"), ratio = new Slider(10, 200, 30, ""),
            mk = new Slider(-12, 24, 0, "дБ"), split = new Slider(80, 600, 250, "Гц"), split2 = new Slider(1200, 12000, 4000, "Гц");
        // 19.11 (the user's wish): the compressor on the whole sound or in two or three bands, each with settings of its own.
        // band: which of SoundParams.Parts the sliders, the points and the dials show (0 the bass, 1 the middle, 2 the top)
        readonly Segmented partsSeg = new Segmented("Одна", "Две", "Три"), bandSeg = new Segmented("Низ", "Середина", "Верх");        int band, bandNames = 3;
        readonly Row devRow, onRow, volRow, presetRow, eqRow, compRow, limRow, nahimicRow, removeRow, split1Row, split2Row, bandRow, partsRow, thrRow, ratioRow, mkRow;
        bool fitting, rowsBands, rowsSplits, rowsDials; // rows*: the rows of the bands / of the splits are needed (the picture has no room for them)
        readonly EqGraph graph = new EqGraph();
        readonly CompGraph cgraph = new CompGraph();
        readonly LevelMeter meter = new LevelMeter();
        readonly Timer tick = new Timer { Interval = 33 }, saver = new Timer { Interval = 600 };
        // 21.11 (the user's wish): the inputs too — «Вывод» or «Микрофон» on top; on a microphone the same equalizer,
        // compressor and limiter, and first in the chain a noise gate (its own section, only there)
        readonly PageTabs flowTabs = new PageTabs(0, "Вывод", "Микрофон");
        bool mic;
        readonly LampButton gateT = new LampButton();
        readonly Slider gThr = new Slider(-90, 0, -50, "дБ") { WarpToKnob = true }, gRange = new Slider(-90, 0, -40, "дБ") { WarpToKnob = true },
            gRel = new Slider(10, 2000, 150, "мс") { WarpToKnob = true, Step = 10 };
        Row gateRow, gThrRow, gRangeRow, gRelRow;
        // 29.11 (the user: the microphone's effects «разрослись… начинаешь запутываться визуально, а обыватель вообще
        // утонет»; «давай делать визуализацию с новой цепочкой»): the microphone's tab is the chain itself.
        //  - Top to bottom is the way the sound goes: noise, room, tone, resonances (they work by themselves: «Чистка
        //    голоса»), then low cut, gate, equalizer, de-esser, pre-compressor, compressor, limiter («Студийная цепочка»).
        //  - One row per effect, the block's head: its switch, and the one number that matters most where there is one
        //    (the strength, the low cut's frequency, the limiter's ceiling). The rest of its settings and its picture
        //    stand under it, further in from the left, and fold away: a click on the head (the angle left of the title).
        //    Everything is folded when the program starts, so the whole chain is on one screen.
        // The output's tab is as it was: nothing folds there (30.11: the limiter is the last section on it, after OTT),
        // but OTT («Плотность»), which folds on both (the user: «раскрывающейся, как эффекты в микрофоне»). Its switch only
        // switches (the user, later: «кнопку включения отдельной от открытия»): it is unfolded by a click on its head.
        class Block { public string Key; public Row Head; public Control[] Kids; public Func<bool> On; public bool MicOnly; }
        readonly List<Block> blocks = new List<Block>();
        static readonly HashSet<string> openMic = new HashSet<string>();   // the blocks unfolded, kept while the program runs
        readonly Dictionary<Control, bool> need = new Dictionary<Control, bool>();   // rows of a block that have a say of their own (ShowParts, ShowColor)
        SectionLabel cleanLabel, studioLabel, eqLabel, compLabel, limLabel;
        bool? styledMic;
        // the limiter's ceiling in its own row too (the fader in the compressor's picture stays): half dB steps
        readonly Slider ceilS = new Slider(-24, 0, 0, "дБ") { WarpToKnob = true };
        bool IsOpen(string key) { return openMic.Contains(key); }
        bool Needed(Control c) { bool v; return !need.TryGetValue(c, out v) || v; }
        // 29.11 (the user: «перед гейтом срезать низы»): the low cut, the first thing after the network's stages and
        // right before the gate, as the sound goes (RTA_LOWCUT)
        readonly LampButton lcT = new LampButton();
        readonly Slider lcHz = new Slider(20, 400, 80, "Гц") { WarpToKnob = true, Step = 5 };
        Row lcRow, lcSlopeRow;
        readonly Segmented lcSeg = new Segmented("12", "24", "36", "48");   // dB per octave
        const string LcSub = "Убирает гул вентиляторов и стола до гейта и компрессоров: они перестают на него реагировать";
        // 21.11 (the user's wish): the denoiser before the gate, in the same section. 29.11 (the user: «снести сторонние
        // шумодавы»): the choice of model (RNNoise, DeepFilterNet 3, Red Tune) is gone, Red Tune's own network is the one
        readonly LampButton dnT = new LampButton();
        readonly Slider dnAmt = new Slider(0, 100, 100, "%") { WarpToKnob = true, Step = 5 };
        Row dnRow;
        const string DnSubOwn = "Собственная нейросеть Red Tune убирает шум и во время речи: вентилятор, клавиатуру, улицу, гул";
        string DnSubNow { get { return DnSubOwn; } }
        // 21.11 (the user, after Supertone Clear): the reverb remover, after the denoiser
        readonly LampButton drT = new LampButton();
        readonly Slider drAmt = new Slider(0, 100, 70, "%") { WarpToKnob = true, Step = 5 };
        Row drRow;
        const string DrSub = "Убирает гулкий хвост комнаты после слов; сколько звучит комната, слышит сам";
        // 27.11 (the user: «добавить удаление реверба»): the room taken off by Red Tune's own network (its second answer);
        // 29.11 the plain remover and the choice between the two are gone (the user: «снести … простой режим дереверберации»)
        // 28.11 (the user: «чтобы был не гул, а как будто качественная запись»): the microphone's tone mended by the own
        // network's third answer (RTA_TONE), after the reverb remover
        // 28.11 (the user: «динамический подавитель спектральных резонансов типа Soothe 2 … настраивать как эквалайзер»):
        // the resonance suppressor (RTA_RESO), after the tone: its switch, its picture with the sensitivity curve
        // (ResoGraph), depth and sharpness, the learned part, and «what is cut goes out» for finding a resonance by ear
        readonly LampButton rsT = new LampButton(); readonly LampButton rsListenT = new LampButton();   // 29.11 (the user): what is listened to is a lamp button, as the cores' on «Кривая»
        readonly Slider rsDepth = new Slider(0, 100, 50, "%") { WarpToKnob = true, Step = 5 }, rsSharp = new Slider(0, 100, 50, "%") { WarpToKnob = true, Step = 5 };
        readonly ResoGraph rgraph = new ResoGraph();
        Row rsRow, rsSharpRow, rsListenRow;
        const string RsSub = "Сам прижимает то, что торчит в голосе узким пиком: звон микрофона и комнаты, резкие ноты";
        // 21.11 (the user): the de-esser, its own section after the equalizer
        readonly LampButton dsT = new LampButton();
        // 21.11 (the user): the band from both sides, one track with two knobs
        readonly RangeSlider dsBand = new RangeSlider(2000, 20000, 6500, 10000) { Caption = (l, h) => KHz(l) + " – " + KHz(h) + " " + L.T("кГц") };
        static string KHz(int hz) { return (hz / 1000.0).ToString(hz % 1000 == 0 ? "0" : "0.#", CultureInfo.InvariantCulture); }
        readonly Slider dsThr = new Slider(-40, 0, -15, "дБ") { WarpToKnob = true },
            dsRange = new Slider(-24, 0, -8, "дБ") { WarpToKnob = true };
        Row dsRow, dsHzRow, dsThrRow, dsRangeRow;   // 21.11 (the user): the microphone's only
        // 29.11 (the user: the de-esser's own picture and «слушать срезанное», its band off the equalizer's picture «так
        // как они уже отдельные»; and a picture for the low cut): FxGraph for both, the listen switch as the suppressor's
        readonly FxGraph dgraph = new FxGraph(FxGraph.Kind.DeEss), lgraph = new FxGraph(FxGraph.Kind.LowCut);
        readonly LampButton dsListenT = new LampButton(); Row dsListenRow;
        const string DsSub = "Убирает резкие «с», «ш», «щ»: приглушает верх, только пока он выделяется";
        // 21.11 (the user): the compressor's character and its colour
        // 30.11 (the user: «как по-твоему интуитивно понятнее?» — by the boxes everyone knows): FET = the 1176's model,
        // optical = the LA-2A's, tube = vari-mu (the tubes themselves squeeze; «Ламповый» was taken for the LA-2A, a tube
        // box too). Then (the user: «за эти названия нас никто не вьебет?»): not the trademarks themselves on the buttons
        // but nods to them, as Waves (CLA-76) and IK (Black 76) do; the trademarks only in the hints, describing the sound
        readonly Segmented chrSeg = new Segmented("Чистый", "FET-76", "Opto-2A", "Vari-Mu");
        readonly DropButton colBtn = new DropButton();
        readonly Slider colAmt = new Slider(0, 100, 50, "%") { WarpToKnob = true, Step = 5 };
        Row chrRow, colRow, colAmtRow;
        static readonly string[] ChrSubs = {
            "Чистый: жмёт ровно и точно, как настроено",
            "FET-76 (по образцу 1176): быстрый и плотный, мгновенно ловит пики, при сильном сжатии слегка пачкает",
            "Opto-2A (по образцу LA-2A, оптика и лампы): мягкий и плавный, для голоса; отпускает в две стадии",
            "Vari-Mu (сжимают лампы): самый мягкий, на тихом почти не жмёт, сжатие растёт с громкостью" };
        static readonly string[] ColNames = { "Нет", "Лампа", "Транзистор", "Лента", "Трансформатор" };
        // 21.11 (the user): the first compressor's mix (parallel compression), and the second compressor (microphones)
        readonly Slider mixS = new Slider(0, 100, 100, "%") { WarpToKnob = true, Step = 5 };
        Row mixRow;
        readonly LampButton c2T = new LampButton();
        readonly Segmented c2Seg = new Segmented("Чистый", "FET-76", "Opto-2A", "Vari-Mu");
        readonly Slider c2Mix = new Slider(0, 100, 100, "%") { WarpToKnob = true, Step = 5 };
        // (the user: «exactly the same, with the pictures»): its own compressor's picture in the second's mode
        readonly CompGraph cgraph2 = new CompGraph { Second = true };
        readonly SoundParams c2View = new SoundParams();
        Row c2Row, c2ChrRow, c2MixRow;
        const string C2Sub = "Выравнивает общий уровень перед компрессором: тихое и громкое сближаются, компрессору остаётся дожать";
        static readonly string[] ColSubs = {
            "Без окраски: звук как есть",
            "Лампа: тёплый, округлый, чётные гармоники",
            "Транзистор: плотный и яркий, чётные и нечётные гармоники",
            "Лента: гладкий, винтажный, мягко скругляет пики и чуть поднимает низ",
            "Трансформатор: плотный, жирный бас, верх остаётся чистым" };
        // 21.11 (the user's wish): hear the microphone through the default output while setting it (MicListen.Monitor)
        readonly LampButton monT = new LampButton(); Row monRow;
        // 30.11 (the user: «го», after Xfer OTT): OTT right before the limiter, on both tabs; its knobs are Xfer's
        readonly LampButton ottT = new LampButton();
        // (the middle button puts Xfer's default back, as on the equalizer)
        readonly Slider ottDepth = new Slider(0, 100, 100, "%") { WarpToKnob = true, Step = 5, ResetTo = 100 },
            ottTime = new Slider(10, 400, 100, "%") { WarpToKnob = true, Step = 5, ResetTo = 100 },
            ottIn = new Slider(-24, 24, 0, "дБ") { WarpToKnob = true, ResetTo = 0 }, ottOut = new Slider(-24, 24, 0, "дБ") { WarpToKnob = true, ResetTo = 0 },
            ottUp = new Slider(0, 100, 100, "%") { WarpToKnob = true, Step = 5, ResetTo = 100 }, ottDown = new Slider(0, 100, 100, "%") { WarpToKnob = true, Step = 5, ResetTo = 100 },
            ottLow = new Slider(-24, 24, 0, "дБ") { WarpToKnob = true, ResetTo = 0 }, ottMid = new Slider(-24, 24, 0, "дБ") { WarpToKnob = true, ResetTo = 0 }, ottHigh = new Slider(-24, 24, 0, "дБ") { WarpToKnob = true, ResetTo = 0 };
        // (the user: the parts' edges set too) both edges on one track, on a log scale, as the de-esser's band
        readonly RangeSlider ottBand = new RangeSlider(30, 12000, 88, 2500) { MinRatio = 2, Step = 0, ResetLo = 88, ResetHi = 2500, Caption = (l, h) => HzText(l) + " – " + HzText(h) };
        static string HzText(int hz) { return hz < 1000 ? hz + " " + L.T("Гц") : KHz(hz) + " " + L.T("кГц"); }
        Row ottRow, ottDepthRow, ottTimeRow, ottInRow, ottOutRow, ottUpRow, ottDownRow, ottBandRow, ottLowRow, ottMidRow, ottHighRow;
        SectionLabel ottLabel;
        const string OttSub = "Сжимает в трёх полосах сразу вниз и вверх: громкое прижимает, тихие детали вытягивает. Плотно и ярко";
        bool monAsking; // 21.11: the question is open; the status tick must not take the switch back meanwhile (the user: it went off by itself)
        const string MonSub = "Звук микрофона после обработки сразу идёт в устройство вывода: настройки слышно, пока их меняешь";
        const string PresetSubOut = "Все настройки обработки сразу; свои можно сохранить", PresetSubMic = PresetSubOut;
        // the presets of the tab shown
        List<SoundPreset> Shown() { return AudioFx.Presets.Where(x => x.Mic == mic).ToList(); }
        const string GateSub = "Пропускает звук, только когда он громче порога: в паузах шум не слышен";
        uint lastBeat; int quiet = 100, ticks;
        // 28.11 (the user: a «Подкаст» preset for any microphone, set to the voice by one button): the levels of the preset
        // worked out from a short take, 2.5 s of silence and 8 s of speech, heard through the effect while it runs the
        // measuring settings (PodcastFit). Those go to the effect only, never to the disk; the settings of the device
        // come back if the take is broken off or finds no voice.
        readonly FlatButton fitBtn = new FlatButton("Начать"), zeroDb = new FlatButton("0 дБ");
        Row fitRow;
        const string FitSub = "Пресет «Подкаст» с порогами и громкостью под этот микрофон и голос: 2 секунды тишины, потом 8 секунд речи";
        bool fitOn; long fitStart; Guid fitDev; string fitSaid;   // fitSaid: how the last take ended (shown until the next one)
        readonly List<double> fitSil = new List<double>(), fitOut = new List<double>(), fitLv = new List<double>(), fitHeard = new List<double>();
        // 30.11: the spectrum of each moment of the speech and its peak, for the equalizer fitted to the voice (PodcastFit.FitEq)
        readonly List<double[]> fitSpec = new List<double[]>(); readonly List<double> fitSpecPeak = new List<double>(); double fitRate;
        // what Windows adds after the effect on the microphone shown, dB: a running mean of what a program gets (MicListen.Peak)
        // less the effect's own output, over the moments with sound; afterN: how many of them so far
        double afterDb; int afterN; string volSub;

        // 19.11 (the user's wish): Ctrl+Z / Ctrl+Y on «Звук», as «Видеокарта» has for its curve. A step is everything of
        // the sound settings of the device shown (the equalizer, the compressor and its bands, the limiter, a preset
        // picked) except the processing switch itself, which attaches the effect in Windows and is not a setting to
        // step through. A run of changes with less than half a second between them, or made while a mouse button is
        // held (a point dragged, a wheel turned), is one step. The steps are kept per device, until another is shown.
        readonly List<SoundParams> back = new List<SoundParams>(), forward = new List<SoundParams>();
        SoundParams seen; Guid seenDev; bool gesture; // seen: the settings as of the last change taken note of (a copy)
        readonly Timer gestureEnd = new Timer { Interval = 500 };
        internal bool Dry; // the check: nothing goes to the effect or to the disk
        static string Key(SoundParams x) { var c = x.Clone(); c.On = false; return c.ToString(); }

        // the device shown (anew, or another): the steps stay only if these are the settings they belong to
        void Baseline()
        {
            if (dev != null && seen != null && seenDev == dev.Id && Key(seen) == Key(p)) return;
            back.Clear(); forward.Clear(); gesture = false; gestureEnd.Stop();
            seen = dev == null ? null : p.Clone(); if (dev != null) seenDev = dev.Id;
        }

        // a change went to the effect: the settings before it are a step back (once per run of changes)
        void Record()
        {
            if (dev == null || seen == null || Key(p) == Key(seen)) return;
            if (!gesture) { back.Add(seen); if (back.Count > 200) back.RemoveAt(0); forward.Clear(); gesture = true; }
            seen = p.Clone();
            gestureEnd.Stop(); gestureEnd.Start();
        }

        bool Step(List<SoundParams> from, List<SoundParams> to)
        {
            if (dev == null || from.Count == 0) return false;
            to.Add(p.Clone());
            var snap = from[from.Count - 1]; from.RemoveAt(from.Count - 1);
            bool keepOn = p.On; p = snap.Clone(); p.On = keepOn; AudioFx.ByDevice[dev.Id] = p;
            seen = p.Clone(); gesture = false; gestureEnd.Stop();
            Show(p); Push();
            return true;
        }

        // Ctrl+Z, Ctrl+Y, Ctrl+Shift+Z from the main window while this page is shown
        public bool HandleKey(Keys keyData)
        {
            bool undo = keyData == (Keys.Control | Keys.Z), redo = keyData == (Keys.Control | Keys.Y) || keyData == (Keys.Control | Keys.Shift | Keys.Z);
            if (!Visible || dev == null || (!undo && !redo)) return false;
            if (Control.MouseButtons != MouseButtons.None) return true; // something is being dragged: not under its hand
            if (undo) Step(back, forward); else Step(forward, back);
            return true;
        }

        // --sound-undo-check: the steps back and forward on the device shown, with nothing sent to the effect or saved
        internal string UndoCheck()
        {
            var sb = new System.Text.StringBuilder();
            Action<bool, string> line = (ok, text) => sb.AppendLine((ok ? "ok    " : "FAIL  ") + text);
            if (dev == null) return "no output device: nothing to check\r\n";
            Dry = true; Baseline();
            var z = Keys.Control | Keys.Z; var y = Keys.Control | Keys.Y;
            string k0 = Key(p); int t0 = thr.Value, r0 = ratio.Value, m0 = mk.Value;
            line(back.Count == 0 && HandleKey(z) && Key(p) == k0, "nothing changed yet: Ctrl+Z is taken and changes nothing");
            thr.Value = t0 == -20 ? -21 : -20; Changed(); ratio.Value = r0 == 40 ? 41 : 40; Changed(); // (a slider set from code reports nothing: the check does, as the slider would)
            line(back.Count == 1 && p.Parts[band].Thr == thr.Value && Key(p) != k0, "the threshold and then the ratio moved in one run: one step back (" + back.Count + ")");
            gesture = false; gestureEnd.Stop();
            mk.Value = m0 == 5 ? 6 : 5; Changed(); string k2 = Key(p);
            line(back.Count == 2, "after a pause the gain after moved: a second step (" + back.Count + ")");
            HandleKey(z);
            line(mk.Value == m0 && p.Parts[band].Makeup == m0 && thr.Value != t0 && back.Count == 1 && forward.Count == 1, "Ctrl+Z: the gain after is back at " + mk.Value + " dB, the threshold stays moved (" + thr.Value + "); the slider follows");
            HandleKey(z);
            line(Key(p) == k0 && thr.Value == t0 && ratio.Value == r0 && back.Count == 0 && forward.Count == 2, "Ctrl+Z again: the settings are those of the start");
            HandleKey(z);
            line(Key(p) == k0 && forward.Count == 2, "a third Ctrl+Z: nothing more to take back");
            HandleKey(y); HandleKey(Keys.Control | Keys.Shift | Keys.Z);
            line(Key(p) == k2 && back.Count == 2 && forward.Count == 0, "Ctrl+Y and Ctrl+Shift+Z: both steps forward again");
            bool onWas = p.On; HandleKey(z); HandleKey(z);
            line(p.On == onWas, "the processing switch is not touched by the steps");
            HandleKey(y); gesture = false; thr.Value = thr.Value - 3; Changed();
            line(forward.Count == 0 && back.Count == 2, "a new change after a step back: the steps forward are dropped");
            HandleKey(z); HandleKey(z);
            line(Key(p) == k0, "all taken back: the settings of the start (" + (Key(p) == k0 ? "same" : "DIFFERENT") + ")");
            return sb.ToString();
        }

        static string Signed(int v, string unit) { return (v > 0 ? "+" : v < 0 ? "−" : "") + Math.Abs(v) + " " + unit; }

        public SoundPage(Settings s)
        {
            settings = s;
            Add(flowTabs, 0);
            flowTabs.Picked += i =>
            {
                if ((i == 1) == mic) return;
                FitEnd(null);
                flowTabs.Selected = i; mic = i == 1; dev = null;
                MonitorOff(); MicListen.Stop(); Reload(); ShowFlow();
            };
            Section("Устройство");
            devRow = Row("Устройство вывода", null, makeDefault, devBtn);
            volRow = Row("Громкость", null, zeroDb, muteT, vol);
            zeroDb.Visible = false;
            zeroDb.Click += (o, e) => { if (dev == null || !mic) return; AudioFx.SetVolumeDb(dev.Id, 0); afterDb = 0; afterN = 0; int v = AudioFx.GetVolume(dev.Id); loading = true; if (v >= 0) vol.Value = v; loading = false; ShowAfter(); };
            onRow = Row("Обработка звука", null, onT);
            monRow = Row("Слушать себя", MonSub, monT);
            monT.CheckedChanged += (o, e) => { if (!loading) SwitchMonitor(monT.Checked); };
            Add(meter);
            // 21.11 (the user's wish): the preset is all of the processing at once, so it stands before the effects, not in
            // the equalizer's section; the output and the microphone have lists of their own (Shown)
            presetRow = Row("Пресет", PresetSubOut, resetAll, dropPreset, savePreset, presetBtn);
            fitRow = Row("Под мой голос", FitSub, fitBtn);
            fitBtn.Click += (o, e) => { if (fitOn) FitEnd("Замер прерван"); else FitStart(); };
            // 29.11: the blocks in the order the sound goes (see the fields above; the strip that showed the chain at a
            // glance above them was taken out the same evening on the user's word)
            cleanLabel = Section("Чистка голоса");
            dnRow = Row("Шумодав", DnSubOwn, dnAmt, dnT);
            dnT.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.Denoise = dnT.Checked; Push(); ShowFlow(); };
            dnAmt.Changed += (o, e) => { if (loading || dev == null) return; p.DenoiseAmount = dnAmt.Value; Push(); };
            drRow = Row("Дереверб", DrSub, drAmt, drT);   // 29.11 (the user: «давай не будем называть дереверб ревербом? вводит в заблуждение»)
            drT.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.Dereverb = drT.Checked; Push(); ShowFlow(); };
            drAmt.Changed += (o, e) => { if (loading || dev == null) return; p.DereverbAmount = drAmt.Value; Push(); };
            // 30.11: «Тембр» (the network's tone answer) is gone on the user's word: on a good microphone it cut the top by
            // ~5 dB (it pulls every voice towards the dark studio set it learned from); the equalizer does that job better
            rsRow = Row("Резонансы", RsSub, rsDepth, rsT);
            Add(rgraph);
            rsSharpRow = Row("Острота", "Насколько узкие пики ловить: больше — точечные срезы, меньше — широкие и мягкие", rsSharp);
            rsListenRow = Row("Слушать срезанное", "В микрофон идёт только то, что подавитель убирает: так слышно, где резонанс. Выключается само, когда страница закрыта", rsListenT);
            rsT.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.Reso = rsT.Checked; if (!p.Reso && p.ResoListen) { p.ResoListen = false; loading = true; rsListenT.Set(false); loading = false; } rgraph.Dim = !p.Reso; rgraph.Invalidate(); Push(); ShowFlow(); };
            rsDepth.Changed += (o, e) => { if (loading || dev == null) return; p.ResoDepth = rsDepth.Value; Push(); };
            rsSharp.Changed += (o, e) => { if (loading || dev == null) return; p.ResoSharp = rsSharp.Value; Push(); };
            rsListenT.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.ResoListen = rsListenT.Checked; Push(); };
            rgraph.Changed += (o, e) => { if (loading || dev == null) return; Push(); ShowPreset(); };

            studioLabel = Section("Студийная цепочка");
            lcRow = Row("Срез низа", LcSub, lcHz, lcT);
            lcT.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.LowCut = lcT.Checked; lgraph.Dim = !p.LowCut; lgraph.Invalidate(); Push(); ShowFlow(); };
            lcHz.Changed += (o, e) => { if (loading || dev == null) return; p.LowCutHz = lcHz.Value; lgraph.Invalidate(); lgraph.Update(); Push(); };
            Add(lgraph);
            lgraph.Changed += (o, e) =>
            {
                if (loading || dev == null) return;
                loading = true; lcHz.Value = (int)Math.Round(p.LowCutHz); lcSeg.Selected = Math.Max(1, Math.Min(4, p.LowCutSlope)) - 1; loading = false;
                Push(); ShowPreset();
            };
            lcSlopeRow = Row("Крутизна", "Сколько децибел уходит на каждую октаву ниже частоты среза: больше — резче обрывается низ", lcSeg);
            lcSeg.Changed += (o, e) => { if (loading || dev == null || lcSeg.Selected < 0) return; p.LowCutSlope = lcSeg.Selected + 1; lgraph.Invalidate(); Push(); };
            gateRow = Row("Гейт", GateSub, gateT);
            gThrRow = Row("Порог", "Тише этого звук глушится", gThr);
            gRangeRow = Row("Глубина", "Насколько тише становится звук под порогом", gRange);
            gRelRow = Row("Отпускание", "За сколько гейт закрывается, когда звук стих (после 150 мс ожидания)", gRel);
            gateT.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.Gate = gateT.Checked; Push(); ShowFlow(); };
            gThr.Changed += (o, e) => { if (loading || dev == null) return; p.GateThr = gThr.Value; Push(); };
            gRange.Changed += (o, e) => { if (loading || dev == null) return; p.GateRange = gRange.Value; Push(); };
            gRel.Changed += (o, e) => { if (loading || dev == null) return; p.GateRelease = gRel.Value; Push(); };

            eqLabel = Section("Эквалайзер");   // (the output's tab only: on the microphone's the row itself is the block's head)
            eqRow = Row("Эквалайзер", "Точки на графике тянутся мышью: влево-вправо частота, вверх-вниз усиление. Колесо на точке меняет ширину", eqT);
            Add(graph);
            // 20.11: «Общее усиление» is no longer a row here: it is the first strip of the equalizer (EqGraph, Part.Master)

            dsRow = Row("Де-эссер", DsSub, dsT);
            Add(dgraph);
            dsHzRow = Row("Полоса", "Где искать шипящие: выше и ниже неё звук не трогается", dsBand);
            dsThrRow = Row("Порог", "Насколько верх должен выделяться из всего звука: ниже — срабатывает чаще", dsThr);
            dsRangeRow = Row("Глубина", "Насколько можно приглушить шипящие", dsRange);
            dsListenRow = Row("Слушать срезанное", "В микрофон идёт только то, что де-эссер убирает: так слышно, только ли шипящие он берёт. Выключается само, когда страница закрыта", dsListenT);
            dsListenT.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.DeEssListen = dsListenT.Checked; Push(); };
            dsT.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.DeEss = dsT.Checked; if (!p.DeEss && p.DeEssListen) { p.DeEssListen = false; loading = true; dsListenT.Set(false); loading = false; } Push(); ShowFlow(); ShowDeEss(); };
            dsBand.Changed += (o, e) => { if (loading || dev == null) return; p.DeEssHz = dsBand.Lo; p.DeEssHz2 = dsBand.Hi; Push(); ShowDeEss(); };
            dsThr.Changed += (o, e) => { if (loading || dev == null) return; p.DeEssThr = dsThr.Value; Push(); };
            dsRange.Changed += (o, e) => { if (loading || dev == null) return; p.DeEssRange = dsRange.Value; Push(); };

            cgraph2.Changed += (o, e) => { if (loading || dev == null) return; TickIfDue(); p.C2Split = c2View.Split; p.C2Split2 = c2View.Split2; Push(); };
            c2T.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.Comp2 = c2T.Checked; Push(); ShowFlow(); ShowComp2(); };
            c2Seg.Changed += (o, e) => { if (loading || dev == null || c2Seg.Selected < 0) return; p.C2Char = c2Seg.Selected; Boxes.Snap(p.C2Char, p.C2Parts); Push(); ShowComp2(); };
            c2Mix.Changed += (o, e) => { if (loading || dev == null) return; p.C2Mix = c2Mix.Value; c2View.Mix = p.C2Mix; Push(); };

            // 19.11: one section and one picture for both (the user's wish); the output's tab only. 30.11 (the user: «лимитер
            // должен быть в конце», OTT standing between them): the limiter is its own section, the chain's last
            compLabel = Section("Компрессор");
            // 29.11: the pre-compressor (microphones) stands where it works, right before the compressor, with its rows
            // and picture under it; then the compressor with its own; the limiter last (on the output's tab its switch
            // is moved back right under the compressor's, as the user asked 20.11: ShowFlow)
            c2Row = Row("Предкомпрессор", C2Sub, c2T);
            c2ChrRow = Row("Характер предкомпрессора", ChrSubs[2], c2Seg);
            c2MixRow = Row("Смешение предкомпрессора", "Сколько сжатого звука в итоге: меньше — рядом остаётся несжатый (параллельное сжатие)", c2Mix);
            Add(cgraph2);
            compRow = Row("Компрессор", "Убавляет громкие места: тихое слышнее, громкое не бьёт по ушам", compT);
            chrRow = Row("Характер", ChrSubs[0], chrSeg);
            colRow = Row("Окраска", ColSubs[0], colBtn);
            colAmtRow = Row("Сила окраски", "Чем громче звук, тем сильнее окраска; работает вместе с компрессором", colAmt);
            chrSeg.Changed += (o, e) => { if (loading || dev == null || chrSeg.Selected < 0) return; p.CompChar = chrSeg.Selected; Boxes.Snap(p.CompChar, p.Parts); ShowBand(); Push(); ShowColor(); ShowChrRows(); ShowParts(); cgraph.Invalidate(); };
            colBtn.Changed += (o, e) =>
            {
                if (loading || dev == null || colBtn.Index < 0) return;
                if (colBtn.Index == 0) p.ColorAuto = true; else { p.ColorAuto = false; p.ColorType = colBtn.Index - 1; }
                Push(); ShowColor();
            };
            colAmt.Changed += (o, e) => { if (loading || dev == null) return; p.ColorAmt = colAmt.Value; Push(); };
            mixRow = Row("Смешение", "Сколько сжатого звука в итоге: меньше — рядом остаётся несжатый (параллельное сжатие)", mixS);
            mixS.Changed += (o, e) => { if (loading || dev == null) return; p.Mix = mixS.Value; Push(); };
            Add(cgraph); // 19.11: the compressor drawn, with its settings as points and dials (the user's wish)
            cgraph.ByFreq = s.CompByFreq;
            // the bands: how many, where they part, and which one the rows and the picture show. (Two bands is what «Бас
            // отдельно» was: Nahimic's stabilizer measured on the R7000P works so, with the split near 280 Hz.)
            // 19.11 (the user's order): both choices stand in the picture, between the dials and the monitor; these two rows
            // show only in a window too narrow for that column (ShowParts)
            partsRow = Row("Полосы сжатия", "Каждая полоса сжимается порознь и со своими настройками", partsSeg);
            split.Step = 10; split2.Step = 100;
            // the choice of the band right under their number (the user's order, 19.11), then where the bands part
            bandRow = Row("Настраиваемая полоса", "Точки, ручки и ползунки ниже относятся к ней", bandSeg);
            split1Row = Row("Граница низа", "Всё, что ниже, — полоса «Низ»", split);
            split2Row = Row("Граница верха", "Всё, что выше, — полоса «Верх»", split2);
            // 19.11 (the user's wish): a split moved turns the picture's monitor to the bands, so it is seen moving. 20.11 (the
            // user): the number of bands and the band being set leave the monitor as it is
            partsSeg.Changed += (o, e) =>
            {
                if (loading) return;
                int n = Math.Max(0, partsSeg.Selected) + 1; p.Split = n >= 2 ? split.Value : 0; p.Split2 = n >= 3 ? split2.Value : 0;
                Changed(); ShowParts();
            };
            split.Changed += (o, e) => { if (!loading) View(true); };
            split2.Changed += (o, e) => { if (!loading) View(true); };
            bandSeg.Changed += (o, e) =>
            {
                if (loading) return;
                var act = p.ActiveParts; band = act[Math.Max(0, Math.Min(act.Length - 1, bandSeg.Selected))];
                ShowBand();
            };
            // 19.11 (the user's wish): these three are dials of the picture; their rows show only in a window too narrow for them
            thrRow = Row("Порог", "Громкость, с которой начинается сжатие", thr);
            ratio.Caption = v => (v / 10.0).ToString("0.#", CultureInfo.InvariantCulture) + " : 1";
            ratioRow = Row("Степень сжатия", "Во сколько раз убавляется то, что выше порога", ratio);
            // 19.11: the attack, the release and the knee have no rows any more (the user's wish): they are the dials of the picture
            mk.Caption = v => Signed(v, "дБ");
            mkRow = Row("Усиление после", "Возвращает громкость, которую забрало сжатие", mk);
            // 20.11 (the user's wish): the limiter's ceiling is a fader in the compressor's picture, right of the monitor
            // (CompGraph, Part.CeilFader); 29.11: on the microphone's tab, where that picture folds away, also a slider
            // in the limiter's own row
            ceilS.Caption = v => (v == 0 ? "" : "−") + (Math.Abs(v) / 2.0).ToString("0.#", CultureInfo.InvariantCulture) + " дБ";
            limRow = Row("Лимитер", "Не выпускает звук выше потолка, сколько бы ни поднял эквалайзер: без хрипа и перегруза", ceilS, limT);
            ceilS.Changed += (o, e) => { if (loading || dev == null) return; p.Ceil = ceilS.Value / 2f; cgraph.Invalidate(); Push(); ShowPreset(); };

            // 30.11: OTT (its own section on the output's tab; on the microphone's its row is the block's head)
            ottLabel = Section("Плотность");   // (30.11: not «OTT», Xfer's name; the user: «переименуй»)
            limLabel = Section("Лимитер");
            ottRow = Row("Плотность", OttSub, ottT);
            foreach (var sl in new[] { ottIn, ottOut, ottLow, ottMid, ottHigh }) sl.Caption = v => Signed(v, "дБ");
            ottDepthRow = Row("Глубина", "Сколько обработанного звука: 100 % — только он, меньше — рядом остаётся исходный", ottDepth);
            ottTimeRow = Row("Время", "Скорость атаки и восстановления всех трёх полос: меньше — быстрее и агрессивнее, больше — плавнее", ottTime);
            ottInRow = Row("Вход", "Сколько звука подаётся на сжатие: больше — сильнее жмёт и сильнее вытягивает тихое", ottIn);
            ottOutRow = Row("Выход", "Громкость после «Плотности»", ottOut);
            ottUpRow = Row("Вверх", "Насколько вытягивается тихое: детали, хвосты, дыхание", ottUp);
            ottDownRow = Row("Вниз", "Насколько прижимается громкое", ottDown);
            ottBandRow = Row("Полосы", "Где кончается низ и начинается верх: между ними середина", ottBand);
            ottLowRow = Row("Низ", null, ottLow);
            ottMidRow = Row("Середина", null, ottMid);
            ottHighRow = Row("Верх", null, ottHigh);
            ShowOttEdges(88, 2500);
            ottBand.Changed += (o, e) =>
            {
                if (loading || dev == null) return;
                p.OttXo1 = ottBand.Lo; p.OttXo2 = ottBand.Hi; p.Fit();   // (the effect's limits: the low edge up to 1 kHz, the high from 200 Hz)
                if ((int)Math.Round(p.OttXo1) != ottBand.Lo || (int)Math.Round(p.OttXo2) != ottBand.Hi) { loading = true; ottBand.Set((int)Math.Round(p.OttXo1), (int)Math.Round(p.OttXo2)); loading = false; }
                ShowOttEdges(ottBand.Lo, ottBand.Hi); Push(); ShowPreset();
            };
            ottT.CheckedChanged += (o, e) => { if (loading || dev == null) return; p.Ott = ottT.Checked; Push(); ShowFlow(); ShowPreset(); };
            ottDepth.Changed += (o, e) => { if (loading || dev == null) return; p.OttDepth = ottDepth.Value; Push(); ShowPreset(); };
            ottTime.Changed += (o, e) => { if (loading || dev == null) return; p.OttTime = ottTime.Value; Push(); ShowPreset(); };
            ottIn.Changed += (o, e) => { if (loading || dev == null) return; p.OttIn = ottIn.Value; Push(); ShowPreset(); };
            ottOut.Changed += (o, e) => { if (loading || dev == null) return; p.OttOut = ottOut.Value; Push(); ShowPreset(); };
            ottUp.Changed += (o, e) => { if (loading || dev == null) return; p.OttUp = ottUp.Value; Push(); ShowPreset(); };
            ottDown.Changed += (o, e) => { if (loading || dev == null) return; p.OttDown = ottDown.Value; Push(); ShowPreset(); };
            ottLow.Changed += (o, e) => { if (loading || dev == null) return; p.OttLow = ottLow.Value; Push(); ShowPreset(); };
            ottMid.Changed += (o, e) => { if (loading || dev == null) return; p.OttMid = ottMid.Value; Push(); ShowPreset(); };
            ottHigh.Changed += (o, e) => { if (loading || dev == null) return; p.OttHigh = ottHigh.Value; Push(); ShowPreset(); };

            // the blocks, in the chain's order: the head, what folds away under it, whether it is on
            Action<string, Row, bool, Func<bool>, Control[]> block = (key, head, micOnly, on, kids) =>
            {
                var b = new Block { Key = key, Head = head, MicOnly = micOnly, On = on, Kids = kids };
                blocks.Add(b);
                head.FoldClick += (o, e) => { if (!mic && key != "ott") return; if (!openMic.Remove(key)) openMic.Add(key); ShowFlow(); };
            };
            block("dn", dnRow, true, () => p != null && p.Denoise, new Control[0]);
            block("dr", drRow, true, () => p != null && p.Dereverb, new Control[0]);
            block("rs", rsRow, true, () => p != null && p.Reso, new Control[] { rgraph, rsSharpRow, rsListenRow });
            block("lc", lcRow, true, () => p != null && p.LowCut, new Control[] { lgraph, lcSlopeRow });
            block("gate", gateRow, true, () => p != null && p.Gate, new Control[] { gThrRow, gRangeRow, gRelRow });
            block("eq", eqRow, false, () => p != null && p.Eq, new Control[] { graph });
            block("ds", dsRow, true, () => p != null && p.DeEss, new Control[] { dgraph, dsHzRow, dsThrRow, dsRangeRow, dsListenRow });
            block("c2", c2Row, true, () => p != null && p.Comp2, new Control[] { c2ChrRow, c2MixRow, cgraph2 });
            block("comp", compRow, false, () => p != null && p.Comp, new Control[] { chrRow, colRow, colAmtRow, mixRow, cgraph, partsRow, bandRow, split1Row, split2Row, thrRow, ratioRow, mkRow });
            block("ott", ottRow, false, () => p != null && p.Ott, new Control[] { ottDepthRow, ottTimeRow, ottInRow, ottOutRow, ottUpRow, ottDownRow, ottBandRow, ottLowRow, ottMidRow, ottHighRow });
            block("lim", limRow, false, () => p != null && p.Limit, new Control[0]);
            ShowFlow();


            sysLabel = Section("Система"); // 21.11: hidden with its two rows (the user's wish)
            nahimicRow = Row("Эффекты производителя", null, nahimicT);
            nahimicT.CheckedChanged += (o, e) => { if (!loading) SwitchNahimic(nahimicT.Checked); };
            removeRow = Row("Убрать обработку с устройства", "Red Tune уберёт свой обработчик из цепочки эффектов этого устройства; настройки останутся", remove);

            devBtn.Changed += (o, e) => { if (loading || devBtn.Index < 0 || devBtn.Index >= devices.Count) return; FitEnd(null); EndListen(); MonitorOff(); dev = devices[devBtn.Index]; LoadDevice(); };
            makeDefault.Click += (o, e) =>
            {
                if (dev == null) return;
                var why = AudioFx.SetDefault(dev.Id);
                if (why != null) devRow.SetSub("Не удалось: " + why); else Reload();
            };
            vol.Changed += (o, e) => { if (!loading && dev != null) AudioFx.SetVolume(dev.Id, vol.Value); };
            muteT.CheckedChanged += (o, e) => { if (!loading && dev != null) AudioFx.SetMute(dev.Id, !muteT.Checked); };
            onT.CheckedChanged += (o, e) => { if (!loading) SwitchOn(onT.Checked); };
            eqT.CheckedChanged += (o, e) => Changed(o);
            compT.CheckedChanged += (o, e) => Changed(o);
            limT.CheckedChanged += (o, e) => Changed(o);
            foreach (var sl in new[] { thr, ratio, mk, split, split2 }) sl.Changed += (o, e) => Changed(o);
            graph.Changed += (o, e) => Changed(o);
            // a point or a dial of the compressor's picture moved: it wrote into the settings itself, the sliders follow
            cgraph.Changed += (o, e) =>
            {
                if (loading || dev == null) return;
                TickIfDue();
                band = cgraph.Band; // the number of bands changed in the picture may have moved it
                loading = true;
                var q = p.Parts[band];
                thr.Value = (int)Math.Round(q.Thr); ratio.Value = (int)Math.Round(q.Ratio * 10); mk.Value = (int)Math.Round(q.Makeup);
                if (p.Split > 0) split.Value = (int)Math.Round(p.Split); // a split dragged in the picture
                if (p.Split2 > 0) split2.Value = (int)Math.Round(p.Split2);
                cgraph.Ghost1 = split.Value; cgraph.Ghost2 = split2.Value;
                ceilS.Value = (int)Math.Round(p.Ceil * 2);   // the ceiling's fader moved in the picture
                loading = false;
                ShowParts(); // the rows of the splits follow the number of bands
                Push(); ShowPreset();
            };
            // the picture got or lost the room for its bands' column: the two rows go or come back
            cgraph.SizeChanged += (o, e) =>
            {
                if (fitting || loading || (rowsBands == !cgraph.HasBands && rowsSplits == !cgraph.HasSixDials && rowsDials == !cgraph.HasSixDials)) return;
                fitting = true; try { ShowParts(); } finally { fitting = false; }
            };
            // S or M of a band pressed: to the effect at once
            cgraph.ListenChanged += (o, e) => { if (!loading) Push(); };
            // a column of the picture clicked: that band is the one being set
            cgraph.BandPicked += (o, e) => { if (loading) return; band = cgraph.Band; ShowParts(); };
            cgraph.ViewPicked += (o, e) => View(cgraph.ByFreq);
            presetBtn.Changed += (o, e) =>
            {
                var list = Shown();
                if (loading || presetBtn.Index < 0 || presetBtn.Index >= list.Count) return;
                var keepOn = p.On;
                p = list[presetBtn.Index].P.Clone(); p.On = keepOn;
                if (dev != null) AudioFx.ByDevice[dev.Id] = p;
                Show(p); Push();
            };
            savePreset.Click += (o, e) =>
            {
                var name = InputDialog.Ask(FindForm(), "Новый пресет", "Название", L.T("Мой пресет"));
                if (name == null) return;
                var old = AudioFx.Presets.FirstOrDefault(x => x.Name == name && x.Mic == mic);
                if (old != null) AudioFx.Presets.Remove(old);   // 02.12: a built-in one of that name is replaced too
                AudioFx.Presets.Add(new SoundPreset { Name = name, P = p.Clone(), Mic = mic });
                AudioFx.Save(); ShowPreset();
            };
            // 21.11 (the user): everything back as it comes, every effect off (Ctrl+Z brings the settings back)
            resetAll.Click += (o, e) =>
            {
                if (loading || dev == null) return;
                p = SoundParams.Defaults(p.On);
                AudioFx.ByDevice[dev.Id] = p;
                Show(p); Push();
            };
            dropPreset.Click += (o, e) =>
            {
                var list = Shown(); int i = presetBtn.Index; if (i < 0 || i >= list.Count) return;   // 02.12: built-in ones too
                AudioFx.Presets.Remove(list[i]); AudioFx.Save(); ShowPreset();
            };
            remove.Click += (o, e) => RemoveFromDevice();
            saver.Tick += (o, e) => { saver.Stop(); AudioFx.Save(); };
            tick.Tick += (o, e) => Tick();
            VisibleChanged += (o, e) => { if (Visible) { Reload(); tick.Start(); } else Hidden(); };
            // a run of changes ends half a second after the last one, but not while the mouse still holds something
            gestureEnd.Tick += (o, e) => { if (Control.MouseButtons != MouseButtons.None) return; gestureEnd.Stop(); gesture = false; };
            Disposed += (o, e) => { try { FitEnd(null); EndListen(); MonitorOff(); MicListen.Stop(); } catch { } tick.Dispose(); saver.Dispose(); gestureEnd.Dispose(); };
        }

        // the microphone into the output: asked once each time, since through speakers the microphone hears itself and howls
        // the page is out of sight (another page, or the window in the tray): nothing records, nothing ticks
        void Hidden() { tick.Stop(); FitEnd(null); EndListen(); MonitorOff(); MicListen.Stop(); }

        void SwitchMonitor(bool on)
        {
            if (!on) { MonitorOff(); UpdateListen(); return; }
            var outDev = AudioFx.Devices().FirstOrDefault(d => d.Default);
            if (dev == null || outDev == null) { loading = true; monT.Set(false); loading = false; monRow.SetSub("Нет устройства вывода"); return; }
            var text = L.T("Звук микрофона пойдёт в «") + outDev.Full + L.T("» с задержкой в несколько сотых секунды.") + "\n\n"
                + L.T("Если это динамики, а не наушники, микрофон услышит их и засвистит: лучше слушать в наушниках.");
            bool yes; monAsking = true; try { yes = ConfirmDialog.Ask(FindForm(), "Слушать себя", text, "Слушать", "Отмена"); } finally { monAsking = false; }
            if (!yes) { loading = true; monT.Set(false); loading = false; return; }
            if (!monT.Checked) { loading = true; monT.Set(true); loading = false; }
            MicListen.MonitorError = null; MicListen.Monitor = true;
            monRow.SetSub(L.T("Слушаю: звук идёт в «") + outDev.Full + "»");
            UpdateListen();
        }

        // 21.11: the second compressor's character in words, and the sliders it does not listen to greyed (the optical's
        // release, the tube's knee), as the first compressor's dials
        void ShowComp2()
        {
            if (c2ChrRow == null || p == null) return;
            string cs = ChrSubs[Math.Max(0, Math.Min(3, p.C2Char))]; if (c2ChrRow.Sub != cs) c2ChrRow.SetSub(cs);
            /* the picture's settings: one part, the second compressor's six (the same object: the picture edits them) */
            c2View.Parts = p.C2Parts; c2View.Split = p.C2Split; c2View.Split2 = p.C2Split2;
            c2View.Comp = p.Comp2; c2View.Limit = false; c2View.CompChar = p.C2Char; c2View.Mix = p.C2Mix;
            cgraph2.P = c2View; if (!c2View.ActiveParts.Contains(cgraph2.Band)) cgraph2.Band = c2View.ActiveParts[0]; cgraph2.Dim = !p.Comp2; cgraph2.Invalidate();
        }

        // 21.11: the character's and the colour's words follow the choice; «Авто» names the colour the character brings;
        // the strength shows only while there is a colour
        void ShowColor()
        {
            if (chrRow == null || p == null) return;
            string cs = ChrSubs[Math.Max(0, Math.Min(3, p.CompChar))]; if (chrRow.Sub != cs) chrRow.SetSub(cs);
            int now = p.ColorNow;
            var items = new[] { L.T("Авто") + " · " + L.T(ColNames[SoundParams.ColorOfChar[Math.Max(0, Math.Min(3, p.CompChar))]]) }.Concat(ColNames.Select(n => L.T(n))).ToArray();
            colBtn.Set(items, p.ColorAuto ? 0 : p.ColorType + 1);
            string ss = (p.ColorAuto ? L.T("По характеру. ") : "") + L.T(ColSubs[now]); if (colRow.Sub != ss) colRow.SetSub(ss);
            bool show = now > 0;
            if (Needed(colAmtRow) != show) { need[colAmtRow] = show; ShowFlow(); }
            colRow.PerformLayout();
        }

        // 21.11 (the user): where the de-esser works, shown on the equalizer's picture (not to be edited there)
        void ShowDeEss()
        {
            if (p == null) return;
            dgraph.P = p; dgraph.Dim = !p.DeEss; dgraph.Invalidate();
        }

        // the denoiser's words (the live line comes from the meters' tick)
        void ShowDenoise()
        {
            if (dnRow == null || p == null) return;
            if (dnRow.Sub != DnSubNow) dnRow.SetSub(DnSubNow);
        }

        // off, and the switch shows it (another tab, the page left, another microphone)
        void MonitorOff()
        {
            MicListen.Monitor = false;
            if (monT.Checked) { loading = true; monT.Set(false); loading = false; }
            if (monRow != null && monRow.Sub != MonSub) monRow.SetSub(MonSub);
        }

        // --page-png sound with RT_MIC=1: the «Микрофон» tab, as a click on it
        internal void ShowMic() { if (mic) return; flowTabs.Selected = 1; mic = true; dev = null; Reload(); ShowFlow(); }
        // the off-screen render (RT_C2=1): the second compressor shown switched on, nothing written
        internal void ShowComp2Demo() { if (p == null) return; p.Comp2 = true; loading = true; c2T.Set(true); loading = false; OpenBlock("c2"); ShowComp2(); }

        // 29.11: what stands on the tab shown. The microphone's: the chain's strip, every block's head, and under a
        // head its settings while the block is unfolded (whether the effect is on or off: they can be set before it is
        // switched on). The output's: the equalizer, the compressor and the limiter as before, nothing folds.
        void ShowFlow()
        {
            if (gateRow == null || blocks.Count == 0) return;
            var todo = new List<KeyValuePair<Control, bool>>();
            Action<Control, bool> vis = (c, want) => { if (c != null && c.Visible != want) todo.Add(new KeyValuePair<Control, bool>(c, want)); };
            foreach (var b in blocks)
            {
                bool shown = mic || !b.MicOnly, folds = Folds(b), open = shown && (!folds || IsOpen(b.Key));
                vis(b.Head, shown);
                bool? f = folds ? (bool?)!open : null; int lead = folds || mic ? 22 : 0;
                if (b.Head.Fold != f || b.Head.Lead != lead) { b.Head.Fold = f; b.Head.Lead = lead; b.Head.PerformLayout(); b.Head.Invalidate(); }
                foreach (var k in b.Kids) vis(k, open && Needed(k));
            }
            vis(cleanLabel, mic); vis(studioLabel, mic); vis(eqLabel, !mic); vis(compLabel, !mic); vis(ottLabel, !mic); vis(limLabel, !mic); vis(monRow, mic); vis(fitRow, mic);
            // (30.11: the limiter's row stands apart from the compressor's picture on both tabs now, so its ceiling slider shows on both)
            if (!ceilS.Visible) { ceilS.Visible = true; limRow.PerformLayout(); }
            if (styledMic != mic)
            {
                // the tab's own look: the settings of a block stand further in on the microphone's; the limiter's switch
                // is the chain's last row on both
                styledMic = mic;
                var comp = blocks.First(x => x.Key == "comp"); var ott = blocks.First(x => x.Key == "ott");
                // 30.11: both tabs in the chain's order — compressor, OTT, limiter (the limiter used to stand right under the
                // compressor's row on the output's tab)
                var set = new List<Control> { compRow }; set.AddRange(comp.Kids); set.Add(ottLabel); set.Add(ottRow); set.AddRange(ott.Kids); set.Add(limLabel); set.Add(limRow);
                var order = set;
                Batch(() =>
                {
                    foreach (var b in blocks) foreach (var k in b.Kids) Indent(k, Folds(b) ? 28 : 0, Folds(b) ? 4 : 8);
                    Reorder(order);
                });
            }
            if (todo.Count > 0) Batch(() => { foreach (var kv in todo) kv.Key.Visible = kv.Value; });
            string title = mic ? "Микрофон" : "Устройство вывода";
            if (devRow.Title != title) { devRow.Title = title; devRow.Invalidate(); }
        }

        // 30.11 (the user: «как у оригиналов»): the rows of the threshold, the ratio and the gain after (shown when the
        // picture has no room for its dials) by the box's names in the FET (1176) and optical (LA-2A) characters
        void ShowChrRows()
        {
            if (thrRow == null || p == null) return;
            int c = p.CompChar;
            string t1 = c == 1 ? "Input" : c == 2 ? "Peak Reduction" : c == 3 ? "Threshold" : "Порог", t2 = c == 1 ? "Ratio" : c == 2 ? "Compress / Limit" : "Степень сжатия", t3 = c == 1 || c == 3 ? "Output" : c == 2 ? "Gain" : "Усиление после";
            if (thrRow.Title != t1) { thrRow.Title = t1; thrRow.Invalidate(); }
            if (ratioRow.Title != t2) { ratioRow.Title = t2; ratioRow.Invalidate(); }
            if (mkRow.Title != t3) { mkRow.Title = t3; mkRow.Invalidate(); }
            mk.Caption = c == 1 ? (Func<int, string>)(v => Signed((int)Math.Round(Boxes.Output(thr.Value, v)), "дБ")) : (Func<int, string>)(v => Signed(v, "дБ"));
            thr.Caption = c == 1 ? (Func<int, string>)(v => Signed((int)Math.Round(Boxes.Input(v)), "дБ")) : c == 2 ? (Func<int, string>)(v => ((int)Math.Round(Boxes.PeakRed(v))).ToString(CultureInfo.InvariantCulture)) : null;
            ratio.Caption = c == 2 ? (Func<int, string>)(v => v >= 60 ? "Limit" : "Compress") : (Func<int, string>)(v => (v / 10.0).ToString("0.#", CultureInfo.InvariantCulture) + " : 1");
            thr.Invalidate(); ratio.Invalidate(); mk.Invalidate();
        }

        // 30.11: the rows of OTT's parts say where each part is now
        void ShowOttEdges(int lo, int hi)
        {
            string a = L.T("Громкость полосы ниже") + " " + HzText(lo), b = L.T("Громкость полосы от") + " " + HzText(lo) + " " + L.T("до") + " " + HzText(hi), c = L.T("Громкость полосы выше") + " " + HzText(hi);
            if (ottLowRow.Sub != a) ottLowRow.SetSub(a);
            if (ottMidRow.Sub != b) ottMidRow.SetSub(b);
            if (ottHighRow.Sub != c) ottHighRow.SetSub(c);
        }

        // 30.11: which blocks fold: every one with settings on the microphone's tab, OTT on both
        bool Folds(Block b) { return b.Kids.Length > 0 && (mic || b.Key == "ott"); }

        // a block shown unfolded (the off-screen renders, and whoever wants a block in sight)
        void OpenBlock(string key) { openMic.Add(key); ShowFlow(); }

        // the page records from the microphone while it shows it with the effect on (MicListen: Windows runs an input's
        // effects only while some program records from it)
        void UpdateListen()
        {
            // (listening to oneself records too, with or without the effect: the raw sound can be heard as well;
            // a minimized window needs no meters, so only listening to oneself keeps recording then)
            var f = FindForm();
            bool seen = f != null && f.WindowState != FormWindowState.Minimized;
            bool want = mic && Visible && dev != null && ((seen && state.Attached && p.On) || MicListen.Monitor);
            if (want) MicListen.Start(dev.Id); else if (MicListen.Device != Guid.Empty) MicListen.Stop();
        }

        // the devices anew (one may have been plugged in), the same one kept when it is still there
        void Reload()
        {
            AudioFx.Refresh();
            devices = AudioFx.Devices(mic);
            var keep = dev == null ? null : devices.FirstOrDefault(d => d.Id == dev.Id);
            dev = keep ?? devices.FirstOrDefault(d => d.Default) ?? devices.FirstOrDefault();
            loading = true;
            // 21.11 (the user's wish): a device the effect cannot go onto (no effects section, or its end slot held by
            // another effect with no list to join, as a Bluetooth headset's microphone) is marked in the list, not hidden:
            // its volume and «Сделать основным» still work
            devBtn.Set(devices.Select(d => d.Full + (CanFx(d.Id) ? "" : L.T(" · без обработки"))).ToArray(), dev == null ? -1 : devices.IndexOf(dev));
            loading = false;
            LoadDevice();
        }

        static bool CanFx(Guid id)
        {
            try { var st = AudioFx.State(id); return st.HasKey && !st.OtherEndEffect; } catch { return true; }
        }

        void LoadDevice()
        {
            if (dev == null)
            {
                devRow.SetSub(mic ? "Нет включённых микрофонов" : "Нет включённых устройств вывода"); state = new AudioFx.FxState(); p = SoundParams.Start();
                Show(p); Status(null); UpdateListen(); return;
            }
            p = AudioFx.For(dev.Id);
            state = AudioFx.State(dev.Id);
            if (!state.Attached && p.On) p.On = false; // the effect was taken off outside the program (a driver update): the switch says so
            makeDefault.Visible = !dev.Default;
            devRow.SetSub(mic ? (dev.Default ? "Основной: его слушают все программы" : "Не основной: программы слушают другой микрофон")
                : dev.Default ? "Основное: сюда играют все программы" : "Не основное: программы играют в другое устройство");
            devRow.PerformLayout();
            loading = true;
            int v = AudioFx.GetVolume(dev.Id); vol.Enabled = v >= 0; if (v >= 0) vol.Value = v;
            var mute = AudioFx.GetMute(dev.Id); muteT.Set(mute != true);
            loading = false;
            lastBeat = 0; quiet = 100;
            afterDb = 0; afterN = 0; fitSaid = null; ShowAfter(); ShowFit();
            Baseline();
            Show(p); Status(AudioFx.Meters(dev.Id));
            UpdateListen();
        }

        // the settings onto the controls
        void Show(SoundParams sp)
        {
            loading = true;
            onT.Set(sp.On && state.Attached); eqT.Set(sp.Eq); compT.Set(sp.Comp); limT.Set(sp.Limit);
            lcT.Set(sp.LowCut); lcHz.Value = (int)Math.Round(sp.LowCutHz); lcSeg.Selected = Math.Max(1, Math.Min(4, sp.LowCutSlope)) - 1; ceilS.Value = (int)Math.Round(sp.Ceil * 2);
            gateT.Set(sp.Gate); gThr.Value = (int)Math.Round(sp.GateThr); gRange.Value = (int)Math.Round(sp.GateRange); gRel.Value = (int)Math.Round(sp.GateRelease);
            dnT.Set(sp.Denoise); dnAmt.Value = (int)Math.Round(sp.DenoiseAmount); ShowDenoise();
            drT.Set(sp.Dereverb); drAmt.Value = (int)Math.Round(sp.DereverbAmount);

            sp.ResoListen = false;   // not a setting: never comes with settings shown anew
            rsT.Set(sp.Reso); rsDepth.Value = (int)Math.Round(sp.ResoDepth); rsSharp.Value = (int)Math.Round(sp.ResoSharp); rsListenT.Set(false);
            rgraph.P = sp; rgraph.Dim = !sp.Reso; rgraph.Invalidate();
            chrSeg.Selected = sp.CompChar; colAmt.Value = (int)Math.Round(sp.ColorAmt); ShowColor(); ShowChrRows();
            mixS.Value = (int)Math.Round(sp.Mix);
            c2T.Set(sp.Comp2); c2Seg.Selected = sp.C2Char; c2Mix.Value = (int)Math.Round(sp.C2Mix); ShowComp2();
            dsT.Set(sp.DeEss); dsBand.Set((int)Math.Round(sp.DeEssHz), (int)Math.Round(sp.DeEssHz2)); dsThr.Value = (int)Math.Round(sp.DeEssThr); dsRange.Value = (int)Math.Round(sp.DeEssRange);
            ottT.Set(sp.Ott); ottDepth.Value = (int)Math.Round(sp.OttDepth); ottTime.Value = (int)Math.Round(sp.OttTime); ottIn.Value = (int)Math.Round(sp.OttIn); ottOut.Value = (int)Math.Round(sp.OttOut);
            ottUp.Value = (int)Math.Round(sp.OttUp); ottDown.Value = (int)Math.Round(sp.OttDown); ottLow.Value = (int)Math.Round(sp.OttLow); ottMid.Value = (int)Math.Round(sp.OttMid); ottHigh.Value = (int)Math.Round(sp.OttHigh);
            ottBand.Set((int)Math.Round(sp.OttXo1), (int)Math.Round(sp.OttXo2)); ShowOttEdges(ottBand.Lo, ottBand.Hi);
            if (sp.Split > 0) split.Value = (int)Math.Round(sp.Split);
            if (sp.Split2 > 0) split2.Value = (int)Math.Round(sp.Split2);
            graph.P = sp; graph.Invalidate();
            sp.DeEssListen = false; dsListenT.Set(false);   // not a setting: never comes with settings shown anew
            dgraph.P = sp; dgraph.Dim = !sp.DeEss; dgraph.Invalidate(); lgraph.P = sp; lgraph.Dim = !sp.LowCut; lgraph.Invalidate();
            cgraph.P = sp; cgraph.Ghost1 = split.Value; cgraph.Ghost2 = split2.Value; cgraph.Invalidate();
            loading = false;
            ShowParts(); ShowPreset(); Dim(); ShowFlow();
        }

        // how many bands the compressor works in: the rows that belong to more than one band, and the choice of the band
        void ShowParts()
        {
            int n = p.PartCount; var act = p.ActiveParts;
            if (!act.Contains(band)) band = act[0];
            bool was = loading; loading = true;
            partsSeg.Selected = n - 1;
            int want = n == 2 ? 2 : 3;
            if (bandNames != want) { bandSeg.SetItems(want == 2 ? new[] { "Низ", "Верх" } : new[] { "Низ", "Середина", "Верх" }); bandNames = want; bandRow.PerformLayout(); }
            bandSeg.Selected = Array.IndexOf(act, band);
            loading = was;
            // 19.11 (the user's wish): the splits are moved in the picture only (the lines between the columns of the monitor
            // by frequencies); their two rows, like the two of the bands, show only where the picture has no room for that.
            // The sliders themselves stay as the keepers of the values.
            rowsBands = !cgraph.HasBands; rowsSplits = !cgraph.HasSixDials; rowsDials = !cgraph.HasSixDials; // (the splits have dials of their own in the second column's picture)
            bool r1 = n >= 2 && rowsSplits, r2 = n >= 3 && rowsSplits, rp = rowsBands, rb = rp && n >= 2;
            // (29.11: what these rows ask for; ShowFlow shows them only while the compressor's block is unfolded)
            need[thrRow] = need[ratioRow] = need[mkRow] = rowsDials;
            need[split1Row] = r1; need[split2Row] = r2; need[bandRow] = rb; need[partsRow] = rp;
            if (p.CompChar == 3) need[ratioRow] = false;   // 30.11: the vari-mu has no ratio to set
            ShowFlow();
            ShowBand();
        }

        // the band the rows and the picture show: its settings onto the sliders
        void ShowBand()
        {
            var q = p.Parts[band]; bool was = loading; loading = true;
            thr.Value = (int)Math.Round(q.Thr); ratio.Value = (int)Math.Round(q.Ratio * 10); mk.Value = (int)Math.Round(q.Makeup);
            loading = was;
            cgraph.Band = band; cgraph.Invalidate();
        }

        // which monitor the compressor's picture shows (false the last seconds, true the bands); kept between runs
        void View(bool freq)
        {
            cgraph.SetView(freq);
            if (settings.CompByFreq != freq) { settings.CompByFreq = freq; Store.SaveSettings(settings); }
        }

        // Listening to the bands (S and M in the picture) ends when the page is left, another device is shown or the
        // program goes: a band left silent by mistake would otherwise stay so with nothing on the screen to say why.
        void EndListen()
        {
            cgraph.ClearListen();
            // 28.11: the same for «Слушать срезанное» of the resonance suppressor (only what it cuts goes out)
            bool rsWas = p != null && (p.ResoListen || p.DeEssListen);
            if (rsWas) { p.ResoListen = p.DeEssListen = false; bool was = loading; loading = true; rsListenT.Set(false); dsListenT.Set(false); loading = was; }
            if (dev == null || (p.Mute == 0 && !rsWas)) return;
            p.Mute = 0;
            if (!Dry && state.Attached) AudioFx.Write(dev.Id, p);
        }

        // what is switched off shows grey
        void Dim() { Dim(true, true, true); }

        // 20.11 (user: «Общее усиление» and «Потолок» lagged under the hand, the volume did not): every move of a slider
        // used to repaint BOTH big pictures at once (~25 ms at 150 %), even when it changed nothing in them — the
        // pre-gain is drawn in neither. Now only the picture the control shows something in is repainted at once;
        // the others only when the page's moment was due (so the spectrum and the history keep moving during a drag).
        // now = false (a toggle clicked): the pictures are only marked; painting them at once (12-25 ms) ate the start of the
        // toggle's slide, and nothing there follows the hand
        void Dim(bool eqPic, bool compPic, bool due, bool now = true)
        {
            bool eqWas = graph.Dim, compWas = cgraph.Dim;
            graph.Dim = !p.Eq;
            foreach (var sl in new[] { thr, ratio, mk, split, split2 }) sl.Enabled = p.Comp;
            partsSeg.Enabled = bandSeg.Enabled = p.Comp;
            cgraph.Dim = !p.Comp;
            eqPic |= graph.Dim != eqWas; compPic |= cgraph.Dim != compWas;
            if (eqPic) graph.Invalidate();
            if (compPic) cgraph.Invalidate();
            // a slider of the page dragged: the pictures follow at once, not when the mouse rests (see EqGraph.Fire)
            if (!now) return;
            if (eqPic || due) graph.Update();
            if (compPic || due) cgraph.Update();
        }

        // for the off-screen render: the compressor's picture with a sound in it, scrolled into view
        // --page-png sound with RT_MIC=1 RT_DN_DEMO=<any>: the denoiser shown switched on, for a look at its rows (29.11:
        // one model, the number is not used). On the off-screen page only: nothing is sent to the effect, nothing is saved.
        public void DemoDenoise(int model)
        {
            if (dnRow == null || p == null) return;
            bool was = loading; loading = true;
            dnT.Set(true);
            loading = was;
            OpenBlock("dn"); ShowDenoise();
            AutoScrollPosition = new Point(0, dnRow.Top - AutoScrollPosition.Y - Theme.S(60));
        }

        // the same for the resonance suppressor (RT_RS_DEMO=1): shown switched on, with a cut in its picture
        public void DemoReso()
        {
            if (rsRow == null || p == null) return;
            bool was = loading; loading = true;
            rsT.Set(true); p.Reso = true; rgraph.Dim = false;
            if (p.ResoPts.Count > 2) { p.ResoPts[2].Gain = 6; p.ResoPts[2].Q = 2; }
            loading = was;
            OpenBlock("rs"); rgraph.Demo();
            AutoScrollPosition = new Point(0, rsRow.Top - AutoScrollPosition.Y - Theme.S(60));
        }

        // the same for the low cut (RT_LC_DEMO=1): shown switched on, the page scrolled to it
        public void DemoLowCut()
        {
            if (lcRow == null || p == null) return;
            bool was = loading; loading = true;
            lcT.Set(true); p.LowCut = true;
            loading = was;
            bool was2 = loading; loading = true; dsT.Set(true); p.DeEss = true; loading = was2; dgraph.Dim = false;   // (the render: the de-esser shown at work too)
            OpenBlock("lc"); OpenBlock("ds"); dgraph.Demo();
            AutoScrollPosition = new Point(0, lcRow.Top - AutoScrollPosition.Y - Theme.S(160));
        }

        // the same for the reverb remover (RT_DR_DEMO=<any>): shown switched on (29.11: one way of working)
        public void DemoDereverb(int model)
        {
            if (drRow == null || p == null) return;
            bool was = loading; loading = true;
            drT.Set(true);
            loading = was;
            OpenBlock("dr");
            AutoScrollPosition = new Point(0, dnRow.Top - AutoScrollPosition.Y - Theme.S(60));
        }

        // RT_OPEN=<keys, comma apart>: those blocks of the microphone's tab unfolded (dn dr rs gate eq ds c2 comp)
        // (the page is scrolled to the last of them)
        internal void DemoOpen(string keys)
        {
            Block last = null;
            foreach (var k in keys.Split(',')) { var b = blocks.FirstOrDefault(x => x.Key == k.Trim()); if (b != null) { openMic.Add(b.Key); last = b; } }
            ShowFlow();
            if (last != null) AutoScrollPosition = new Point(0, Math.Max(0, last.Head.Top - AutoScrollPosition.Y - Theme.S(20)));
        }
        // (30.11: RT_COMP_CHR=<0..3>: the picture shows a copy of the settings in that character — the boxes' knobs; the
        // copy is the picture's only, nothing goes to the effect or to the disk)
        public void DemoComp() { var v = Environment.GetEnvironmentVariable("RT_COMP_VIEW"); if (v != null) cgraph.ByFreq = v == "freq"; int dc; if (int.TryParse(Environment.GetEnvironmentVariable("RT_COMP_CHR") ?? "", out dc) && cgraph.P != null) { var cp = cgraph.P.Clone(); cp.CompChar = dc; Boxes.Snap(dc, cp.Parts); cgraph.P = cp; } cgraph.Demo();AutoScrollPosition = new Point(0, cgraph.Top - AutoScrollPosition.Y - Theme.S(150)); }

        static bool Same(SoundParams a, SoundParams b)
        {
            var x = a.Clone(); var y = b.Clone(); x.On = y.On = false;
            // the settings of a band that is not at work do not make two sets differ
            foreach (var z in new[] { x, y }) { var act = z.ActiveParts; for (int i = 1; i < 3; i++) if (!act.Contains(i)) z.Parts[i] = z.Parts[0].Clone(); }
            return x.ToString() == y.ToString();
        }

        // ---- 28.11: «Под мой голос» ----
        static double Db(float v) { return 20 * Math.Log10(Math.Max(v, 1e-7f)); }

        void ShowFit()
        {
            if (fitRow == null) return;
            if (!fitOn) { var sub = fitSaid ?? FitSub; if (fitRow.Sub != sub) fitRow.SetSub(sub); }
            var word = fitOn ? "Отмена" : "Начать";
            if (fitBtn.Text != word) { fitBtn.Text = word; fitRow.PerformLayout(); }
        }

        void FitStart()
        {
            if (dev == null || !mic || busy) return;
            if (!state.Attached || !p.On) { fitSaid = "Сначала включи «Обработка звука» для этого микрофона"; ShowFit(); return; }
            fitSil.Clear(); fitOut.Clear(); fitLv.Clear(); fitHeard.Clear(); fitSpec.Clear(); fitSpecPeak.Clear(); fitRate = 0;
            var ms = SoundParams.Parse(PodcastFit.MeasureSettings); ms.On = true;
            if (!Dry && !AudioFx.Write(dev.Id, ms)) { fitSaid = "Микрофон не отвечает: обработчик не работает"; ShowFit(); return; }
            fitOn = true; fitDev = dev.Id; fitStart = clock.ElapsedMilliseconds; fitSaid = null;
            ShowFit(); UpdateListen();
        }

        // the take is over: said = what the row tells (null: nothing new); back: the device's own settings go to the
        // effect again (not when a change of the settings ended the take: Push sends them itself)
        void FitEnd(string said, bool back = true)
        {
            if (!fitOn) return;
            fitOn = false;
            if (back && !Dry && dev != null && dev.Id == fitDev && state.Attached) AudioFx.Write(dev.Id, p);
            if (said != null) fitSaid = said;
            ShowFit();
        }

        void FitTick(SoundMeters m, bool alive)
        {
            double t = (clock.ElapsedMilliseconds - fitStart) / 1000.0;
            if (dev == null || dev.Id != fitDev) { FitEnd(null); return; }
            if (!alive) { if (t > 1.5) FitEnd("Микрофон не отвечает: обработчик не работает"); return; }
            if (t < PodcastFit.QuietSec)
            {
                if (t > 0.8 && t < PodcastFit.QuietSec - 0.2) fitSil.Add(Db(m.OutPeak));
                var s = L.T("Тишина: помолчи… ") + Math.Max(1, (int)Math.Ceiling(PodcastFit.QuietSec - t));
                if (fitRow.Sub != s) fitRow.SetSub(s);
                return;
            }
            if (t < PodcastFit.QuietSec + PodcastFit.TalkSec)
            {
                if (t > PodcastFit.QuietSec + 0.3)
                {
                    fitOut.Add(Db(m.OutPeak)); fitLv.Add(m.PartLv[0]); fitHeard.Add(Db(MicListen.Peak));
                    var spec = AudioFx.SpectrumWide(fitDev); // the measuring chain's output: the voice after the network and the low cut
                    if (spec != null) { fitSpec.Add(spec); fitSpecPeak.Add(Db(m.OutPeak)); }
                    if (m.Rate > 8000) fitRate = m.Rate;
                }
                var s = L.T("Говори обычным голосом… ") + Math.Max(1, (int)Math.Ceiling(PodcastFit.QuietSec + PodcastFit.TalkSec - t));
                if (fitRow.Sub != s) fitRow.SetSub(s);
                return;
            }
            // the moments of speech (within 25 dB of its loud peaks, as the level fit takes them) give the voice's tone
            double[] thirds = null;
            if (fitSpecPeak.Count > 0)
            {
                var sorted = fitSpecPeak.OrderBy(v => v).ToList(); double top = sorted[(int)Math.Round(0.95 * (sorted.Count - 1))];
                thirds = PodcastFit.ThirdsOf(Enumerable.Range(0, fitSpec.Count).Where(i => fitSpecPeak[i] > top - 25).Select(i => fitSpec[i]).ToList(), fitRate);
            }
            var h = PodcastFit.Fit(fitSil, fitOut, fitLv, MicListen.Device == fitDev ? fitHeard : null, AudioFx.GetVolumeDb(fitDev), thirds);
            if (!h.Ok) { FitEnd("Не расслышал голос: говори ближе или громче и начни ещё раз"); return; }
            fitOn = false;
            bool keepOn = p.On;
            p = SoundParams.Parse(h.Text); p.On = keepOn; AudioFx.ByDevice[dev.Id] = p;
            fitSaid = L.T("Готово: речь ") + Math.Round(h.Speech).ToString(CultureInfo.InvariantCulture) + L.T(" дБ, фон ") + Math.Round(h.Floor).ToString(CultureInfo.InvariantCulture)
                + (h.Eq != null ? L.T(" дБ, тембр подогнан под микрофон. Настройки поставлены; Ctrl+Z вернёт прежние") : L.T(" дБ. Настройки поставлены; Ctrl+Z вернёт прежние"));
            if (h.After != 0) { afterDb = h.After; afterN = 1000; ShowAfter(); }
            Show(p); Push(); ShowFit();
        }

        // what a program gets against what the effect puts out, while there is sound: a steady difference is gain added
        // after the effect (the microphone's own volume in Windows on the user's laptop: +20 dB at 100 %)
        void After(SoundMeters m)
        {
            if (MicListen.Device != dev.Id || MicListen.Monitor) return;
            double o = Db(m.OutPeak), h = Db(MicListen.Peak);
            if (o < -60 || h < -80) return;
            afterN++; afterDb += (h - o - afterDb) / Math.Min(afterN, 150);
            if (afterN % 30 == 0) ShowAfter();
        }

        void ShowAfter()
        {
            double vdb = dev == null || !mic ? double.NaN : AudioFx.GetVolumeDb(dev.Id);
            bool show = mic && dev != null && afterN >= 90 && afterDb >= 4 && !double.IsNaN(vdb) && Math.Abs(vdb) >= 1;
            double d = show && Math.Abs(afterDb - vdb) < 4 ? vdb : afterDb;
            string sub = show ? L.T("Windows добавляет после обработки ещё ") + "+" + Math.Round(d).ToString(CultureInfo.InvariantCulture) + L.T(" дБ (громкость микрофона): лимитер уже не последний") : null;
            if (volSub != sub) { volSub = sub; volRow.SetSub(sub); }
            if (zeroDb.Visible != show) { zeroDb.Visible = show; volRow.PerformLayout(); }
        }

        void ShowPreset()
        {
            var list = Shown();
            int at = list.FindIndex(x => Same(x.P, p));
            bool was = loading; loading = true;
            presetBtn.Set(list.Select(x => x.Name).ToArray(), at);
            if (at < 0) presetBtn.Text = "Свои настройки" + "  ▾";
            loading = was;
            dropPreset.Visible = at >= 0;   // 02.12 (the user: «убери неудаляемость пресетов»): every preset can be deleted
            var ps = mic ? PresetSubMic : PresetSubOut;
            if (presetRow.Sub != ps) presetRow.SetSub(ps);
            presetRow.PerformLayout();
        }

        // a control moved: into the settings, to the effect, and (a little later) to the disk
        void Changed(object from)
        {
            if (loading || dev == null) return;
            bool due = TickIfDue();
            p.Eq = eqT.Checked; p.Comp = compT.Checked; p.Limit = limT.Checked;
            int parts = p.PartCount;
            // the pre-gain and the limiter's ceiling are set in the pictures themselves (EqGraph's first strip, CompGraph's fader)
            p.Split = parts >= 2 ? split.Value : 0; p.Split2 = parts >= 3 ? split2.Value : 0;
            var q = p.Parts[band];
            // 30.11: the FET-76's Input row moves the gain after with it, as the box's input does (Boxes.SetInput)
            if (p.CompChar == 1 && from == thr && thr.Value != (int)Math.Round(q.Thr)) { Boxes.SetInput(q, thr.Value); loading = true; mk.Value = (int)Math.Round(q.Makeup); loading = false; }
            q.Thr = thr.Value; q.Ratio = Boxes.SnapRatio(p.CompChar, ratio.Value / 10f); q.Makeup = mk.Value;
            if (Math.Abs(q.Ratio * 10 - ratio.Value) > 0.5) { loading = true; ratio.Value = (int)Math.Round(q.Ratio * 10); loading = false; }   // 30.11: the box's steps
            cgraph.Ghost1 = split.Value; cgraph.Ghost2 = split2.Value;
            Push();
            // what this control shows itself in: the EQ picture draws itself (EqGraph.Fire)
            ShowPreset(); Dim(from == eqT, from != graph && from != eqT, due, !(from is LampButton));
        }

        static double RoundHz2(double f) { double k = Math.Pow(10, Math.Floor(Math.Log10(f)) - 1); return Math.Round(f / k) * k; }

        void Push()
        {
            if (dev == null) return;
            if (fitOn) FitEnd("Замер прерван", false);
            Record();
            p.Mute = cgraph.Silent; // listening to the bands: what is silent now (not a setting, see EndListen)
            if (Dry) return;
            if (state.Attached) AudioFx.Write(dev.Id, p);
            saver.Stop(); saver.Start();
        }

        void SwitchOn(bool on)
        {
            if (dev == null || busy) { loading = true; onT.Set(!on); loading = false; return; }
            if (!on || state.Attached) { p.On = on; Push(); Status(AudioFx.Meters(dev.Id)); return; }

            // the first time for this device: the effect goes into Windows' chain, and Windows has to start its sound anew
            bool nahimic = state.Nahimic;
            var text = "Red Tune добавит свой обработчик звука в цепочку эффектов Windows для устройства «" + dev.Full + "» и перезапустит службу звука Windows.\n\n"
                + "Звук прервётся на пару секунд; программе, которая сейчас играет, может понадобиться пауза и снова пуск.\n\n"
                + "Чужие эффекты (" + (nahimic ? "программа производителя, " : "") + "драйвер) остаются на месте. Убрать обработчик можно здесь же, внизу страницы.";
            if (!ConfirmDialog.Ask(FindForm(), "Обработка звука", text, "Подключить", "Отмена")) { loading = true; onT.Set(false); loading = false; return; }
            var id = dev.Id; var sp = p;
            busy = true; onT.Enabled = false; onRow.SetSub("Подключаю обработчик и перезапускаю звук Windows…");
            Task.Run(() =>
            {
                string err = AudioFx.Attach(id);
                if (err == null) { sp.On = true; if (!AudioFx.Write(id, sp, true)) err = "не создался общий файл настроек"; }
                if (err == null) err = AudioFx.RestartAudio();
                if (err != null) Store.Log("звук: подключение: " + err);
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        busy = false; onT.Enabled = true;
                        AudioFx.Save();
                        if (dev != null && dev.Id == id) { LoadDevice(); if (err != null) onRow.SetSub("Не удалось: " + err); }
                    }));
                }
                catch { }
            });
        }

        void RemoveFromDevice()
        {
            if (dev == null || busy || !state.Attached) return;
            if (!ConfirmDialog.Ask(FindForm(), "Убрать обработку", "Red Tune уберёт свой обработчик из цепочки эффектов устройства «" + dev.Full + "» и перезапустит службу звука Windows. Звук прервётся на пару секунд.", "Убрать", "Отмена")) return;
            var id = dev.Id; var sp = p;
            busy = true; onT.Enabled = false; onRow.SetSub("Убираю обработчик и перезапускаю звук Windows…");
            Task.Run(() =>
            {
                string err = AudioFx.Detach(id);
                sp.On = false;
                if (err == null) err = AudioFx.RestartAudio();
                if (err != null) Store.Log("звук: отключение: " + err);
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        busy = false; onT.Enabled = true;
                        AudioFx.Save();
                        if (dev != null && dev.Id == id) { LoadDevice(); if (err != null) onRow.SetSub("Не удалось: " + err); }
                    }));
                }
                catch { }
            });
        }

        SectionLabel sysLabel;

        // the line under «Обработка звука» and the rows of «Система»
        void Status(SoundMeters m)
        {
            if (busy) return;
            bool alive = m != null && quiet < 15;
            string sub;
            if (dev == null) sub = "Нет устройства";
            else if (!AudioFx.Available) sub = "В этой сборке нет файла обработчика (audio\\RedTuneApo.dll)";
            else if (!state.HasKey) sub = "У этого устройства нет раздела эффектов Windows: обработку к нему пока не подключить";
            else if (state.OtherEndEffect) sub = "Конечный эффект устройства занят другим обработчиком: обработку к нему пока не подключить";
            else if (!state.Attached) sub = "Свой эквалайзер, компрессор и лимитер для этого устройства. Сейчас не подключена";
            else if (state.EnhancementsOff) sub = "Подключена, но в Windows для устройства выключены улучшения звука: эффекты не работают";
            else if (alive) sub = (p.On ? "Работает" : "Подключена, выключена: звук идёт без изменений") + " · " + (m.Rate / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " кГц · " + "каналов: " + m.Channels + (m.Faults > 0 ? " · сбоев: " + m.Faults : "");
            else sub = p.On ? "Включена · звук сейчас не идёт" : "Подключена, выключена";
            if (onRow.Sub != sub) onRow.SetSub(sub);
            bool can = dev != null && AudioFx.Available && state.HasKey && !state.OtherEndEffect;
            if (onT.Enabled != can) onT.Enabled = can;
            // the de-esser: an older effect has none; otherwise how much it takes off the top right now
            string dssub = !alive || !p.DeEss || !p.On || !state.Attached ? DsSub
                : m.Version < 6 ? "Обработчик старой сборки: де-эссер заработает после перезапуска звука Windows"
                : m.DsDb < -0.5f ? L.T(DsSub) + L.T(" · сейчас: ") + Math.Round(m.DsDb).ToString(CultureInfo.InvariantCulture) + L.T(" дБ") : L.T(DsSub) + L.T(" · сейчас не работает");
            if (dsRow.Sub != dssub) dsRow.SetSub(dssub);
            // the second compressor: an older effect has none; otherwise how much it takes off now
            string c2sub = !alive || !p.Comp2 || !p.On || !state.Attached ? C2Sub
                : m.Version < 8 ? "Обработчик старой сборки: предкомпрессор заработает после перезапуска звука Windows"
                : m.C2Db < -0.5f ? L.T(C2Sub) + L.T(" · сейчас: ") + Math.Round(m.C2Db).ToString(CultureInfo.InvariantCulture) + L.T(" дБ") : L.T(C2Sub) + L.T(" · сейчас не работает");
            if (c2Row.Sub != c2sub) c2Row.SetSub(c2sub);
            // 30.11, OTT: an older effect has none; otherwise what its squeeze does to each part now (+ pulled up, - pushed down)
            string ottsub = !alive || !p.Ott || !p.On || !state.Attached ? OttSub
                : m.Version < 15 ? "Обработчик старой сборки: «Плотность» заработает после перезапуска звука Windows"
                : L.T(OttSub) + L.T(" · сейчас: ") + L.T("низ") + " " + Signed((int)Math.Round(m.OttGr[0]), L.T("дБ")) + ", " + L.T("середина") + " " + Signed((int)Math.Round(m.OttGr[1]), L.T("дБ")) + ", " + L.T("верх") + " " + Signed((int)Math.Round(m.OttGr[2]), L.T("дБ"));
            if (ottRow.Sub != ottsub) ottRow.SetSub(ottsub);

            // 19.11: Nahimic's effects on this device, on (as installed) or taken out of its chain by the switch (AudioFx.SetNahimic)
            string nh = state.Nahimic ? "Идут до Red Tune и складываются с ним. Выключите, чтобы слышать только Red Tune: вернуть можно здесь же"
                : state.NahimicOff ? "Убраны из цепочки этого устройства. Программа производителя установлена, как была; выключатель вернёт эффекты на место" : null;
            bool showNh = nh != null, showRemove = state.Attached;
            bool showSys = showNh || showRemove;
            if (nahimicRow.Visible != showNh || removeRow.Visible != showRemove || sysLabel.Visible != showSys) { nahimicRow.Visible = showNh; removeRow.Visible = showRemove; sysLabel.Visible = showSys; Relayout(); }
            if (showNh && nahimicRow.Sub != nh) nahimicRow.SetSub(nh);
            if (showNh && nahimicT.Checked != state.Nahimic) { loading = true; nahimicT.Set(state.Nahimic); loading = false; }
            // 21.11, the microphone: the level coming in, to set the gate's threshold against, and whether the gate is open
            if (mic && gateRow != null)
            {
                string g;
                if (dev == null || !state.Attached || !p.On) g = GateSub;
                else if (!alive) g = "Микрофон сейчас не слушается: уровень появится, когда звук пойдёт";
                else if (m.Version < 2) g = "Обработчик старой сборки: гейт заработает после перезапуска звука Windows";
                else
                {
                    double lv = 20 * Math.Log10(Math.Max(m.InPeak, 1e-7));
                    g = L.T("Сейчас на входе: ") + Math.Round(lv).ToString(CultureInfo.InvariantCulture) + L.T(" дБ") + (p.Gate ? (m.GateDb < -1 ? L.T(" · гейт закрыт") : L.T(" · гейт открыт")) : "");
                }
                if (gateRow.Sub != g) gateRow.SetSub(g);
                // the denoiser: an older effect has none; otherwise whether it hears a voice right now
                string dsub = !alive || !p.Denoise || !p.On || !state.Attached ? DnSubNow
                    : m.Version < 3 ? "Обработчик старой сборки: шумодав заработает после перезапуска звука Windows"
                    : m.Version < 9 ? "Обработчик старой сборки: сеть Red Tune заработает после перезапуска звука Windows"
                    : m.Vad > 0.5f ? L.T(DnSubNow) + L.T(" · сейчас: голос") : L.T(DnSubNow) + L.T(" · сейчас: только шум");
                if (dnRow.Sub != dsub) dnRow.SetSub(dsub);
                // the reverb remover: an older effect has none; otherwise the room's time once it has heard a few words
                string rsub = !alive || !p.Dereverb || !p.On || !state.Attached ? DrSub
                    : m.Version < 4 ? "Обработчик старой сборки: дереверб заработает после перезапуска звука Windows"
                    : m.Version < 10 ? "Обработчик старой сборки: дереверб сетью Red Tune заработает после перезапуска звука Windows"
                    : m.Room > 0 ? L.T(DrSub) + L.T(" · комната звучит ") + m.Room.ToString("0.0", CultureInfo.InvariantCulture) + L.T(" с")
                    : L.T(DrSub) + L.T(" · слушает комнату…");
                if (drRow.Sub != rsub) drRow.SetSub(rsub);
                // the resonance suppressor: an older effect has none; the learned part says what it holds
                bool rsLive = alive && p.Reso && p.On && state.Attached;
                string rssub = rsLive && m.Version < 12 ? "Обработчик старой сборки: подавитель резонансов заработает после перезапуска звука Windows" : RsSub;
                if (rsRow.Sub != rssub) rsRow.SetSub(rssub);
                // the output went away or would not open: the switch goes off and says why
                var err = MicListen.MonitorError;
                if (monT.Checked && !MicListen.Monitor && !monAsking) { loading = true; monT.Set(false); loading = false; monRow.SetSub(err != null ? L.T("Не слышно: ") + err : MonSub); }
            }
            UpdateListen();
        }

        void SwitchNahimic(bool on)
        {
            Action back = () => { loading = true; nahimicT.Set(!on); loading = false; };
            if (dev == null || busy) { back(); return; }
            var text = on
                ? "Red Tune вернёт эффекты производителя в цепочку устройства «" + dev.Full + "» и перезапустит службу звука Windows. Звук прервётся на пару секунд."
                : "Red Tune уберёт эффекты производителя из цепочки устройства «" + dev.Full + "» и перезапустит службу звука Windows. Звук прервётся на пару секунд.\n\n"
                    // 19.11, measured on the R7000P: a tone played at -30 dB reaches Red Tune at -39 dB with Nahimic in the chain and at -30 dB without it
                    + "Звук станет другим и, скорее всего, заметно громче: эффекты производителя убавляют уровень и делают часть настройки динамиков. Убавьте громкость заранее. Списки эффектов сохраняются как были, выключатель вернёт их на место.";
            if (!ConfirmDialog.Ask(FindForm(), "Эффекты производителя", text, on ? "Вернуть" : "Выключить", "Отмена")) { back(); return; }
            var id = dev.Id;
            busy = true; nahimicT.Enabled = false; nahimicRow.SetSub("Перезапускаю звук Windows…");
            Task.Run(() =>
            {
                string err = AudioFx.SetNahimic(id, on);
                if (err == null) err = AudioFx.RestartAudio();
                if (err != null) Store.Log("звук: эффекты производителя: " + err);
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        busy = false; nahimicT.Enabled = true;
                        if (dev != null && dev.Id == id) { LoadDevice(); if (err != null) nahimicRow.SetSub("Не удалось: " + err); }
                    }));
                }
                catch { }
            });
        }

        // The moments of the sound come from a timer, and Windows hands a timer its turn only when no other message waits —
        // like a paint. While a point is dragged or a dial turned the mouse never leaves the queue empty, so the spectrum
        // and the monitor stood still (20.11, the user: the curves move, the picture lags). Every change by the mouse also
        // takes the moment of the sound that is due.
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        long lastTick = -1000;
        bool TickIfDue() { if (clock.ElapsedMilliseconds - lastTick < tick.Interval - 3) return false; Tick(); return true; }
        void Changed() { Changed(null); }

        void Tick()
        {
            // 30.11: the window hidden to the tray raises no VisibleChanged on the page (WinForms tells children only when
            // they become visible), so the tick finds it out: without this the microphone stayed recorded in the tray
            if (!Visible) { Hidden(); return; }
            if (dev == null) return;
            lastTick = clock.ElapsedMilliseconds;
            ticks++;
            var m = state.Attached ? AudioFx.Meters(dev.Id) : null;
            if (m != null && m.Beat != lastBeat) { lastBeat = m.Beat; quiet = 0; } else if (quiet < 1000) quiet++;
            bool alive = m != null && quiet < 15;
            meter.Set(alive, alive ? m.InPeak : 0, alive ? m.OutPeak : 0, alive && p.On && p.Comp ? m.GrDb : 0, alive && p.On && p.Limit ? m.LimDb : 0);
            var spc = alive && p.On ? AudioFx.Spectrum(dev.Id) : null;
            if (spc != null) { graph.Rate = m.Rate > 8000 ? m.Rate : 48000; graph.Feed(spc); } else graph.Feed(null);
            if (rgraph.Visible)
            {
                bool rsOn = alive && p.On && p.Reso && mic && m.Version >= 12;
                rgraph.Rate = graph.Rate; rgraph.Feed(spc, rsOn ? m.RsCut : null);
            }
            // 21.11 (the user: the de-esser's band on the picture lagged): how deep it takes the band down, at the spectrum's pace
            float dsNow = alive && p.DeEss && p.On && m.Version >= 6 ? Math.Min(0, m.DsDb) : 0;
            if (dgraph.Visible) { dgraph.Rate = graph.Rate; dgraph.Feed(spc, dsNow); }
            if (lgraph.Visible) { lgraph.Rate = graph.Rate; lgraph.Feed(spc, 0); }
            cgraph.FeedBands(alive && p.On && p.Comp ? m.PartGr : null, alive && p.On ? m.PartLv : null);
            // 02.12 (the user: the fill showed the device's input, before the equalizer): the fill is what comes into the compressor
            cgraph.Feed(alive && p.On, alive ? (m.Version >= 16 ? m.CompIn : m.InPeak) : 0, alive ? m.OutPeak : 0, alive && p.Comp ? m.PartGr[band] : 0, alive && p.Limit ? m.LimDb : 0, alive ? m.PartLv[band] : -140);
            if (mic && cgraph2.Visible)
            {
                // the second compressor: what it reads and takes off (version 7); its in and out from its own level
                int b2 = Math.Max(0, Math.Min(2, cgraph2.Band));
                bool on2 = alive && p.On && p.Comp2 && m.Version >= 8;
                float lv2 = on2 ? m.C2Lv[b2] : -140, gr2 = on2 ? m.C2Gr[b2] : 0;
                float in2 = on2 && lv2 > -139 ? (float)Math.Pow(10, lv2 / 20) : 0, out2 = on2 && lv2 > -139 ? (float)Math.Pow(10, (lv2 + gr2 + p.C2Parts[b2].Makeup) / 20) : 0;
                cgraph2.FeedBands(on2 ? m.C2Gr : null, on2 ? m.C2Lv : null);
                cgraph2.Feed(on2 && lv2 > -139, in2, out2, gr2, 0, lv2);
            }
            if (fitOn) FitTick(m, alive);
            else if (mic && alive && p.On) After(m);
            if (ticks % 8 == 0) Status(m);
            if (ticks % 30 == 0 && !vol.Capture)
            {
                // the volume keys and other programs move it too
                int v = AudioFx.GetVolume(dev.Id); var mute = AudioFx.GetMute(dev.Id);
                // 19.11: the slider is locked while the device does not answer, and unlocked again when it does. (It
                // was locked only when the device was picked: one that did not answer at that very moment — Windows was
                // starting its sound anew, the headphones were just going away — left the volume dead until the page
                // was opened again.)
                loading = true; if (vol.Enabled != (v >= 0)) vol.Enabled = v >= 0;
                if (v >= 0 && v != vol.Value) vol.Value = v; if (mute != null && muteT.Checked == mute.Value) muteT.Set(!mute.Value); loading = false;
            }
            // 19.11: the devices change under the page (headphones come and go, the mini panel or Windows picks another
            // default): the list, «Основное / Не основное» and the button follow. Not while something is held by the mouse.
            if (ticks % 60 == 0 && !busy && Control.MouseButtons == MouseButtons.None)
            {
                var now = AudioFx.Devices(mic);
                bool moved = now.Count != devices.Count || now.Any(d => { var old = devices.FirstOrDefault(x => x.Id == d.Id); return old == null || old.Default != d.Default; });
                if (moved) Reload();
            }
        }
    }
}
