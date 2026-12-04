using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace RedTune
{
    // One custom-mode preset (LLT's "Свой" mode): CPU and GPU limits, fan table, Windows power plan
    class PowerPreset
    {
        public string Name { get; set; }
        public int CpuLong { get; set; } = 50;
        public int CpuShort { get; set; } = 50;
        public int CpuPeak { get; set; } = 50;
        public int CpuCross { get; set; } = 50;
        public int CpuTemp { get; set; } = 85;
        public int GpuBoost { get; set; } = 15;
        public int GpuTgp { get; set; } = 100;
        public int GpuTemp { get; set; } = 87;
        public int GpuTotal { get; set; } = 100;
        public int GpuToCpu { get; set; } = 0;
        public int[] Fan { get; set; } = (int[])Lenovo.DefaultFanTable.Clone();
        public bool FanMax { get; set; }
        // the app drives the fans by these curves (FanControl): % of max RPM at 0,10..100 °C; off = the firmware table above
        public bool FanCurveOn { get; set; }
        public int[] FanCpu { get; set; } = (int[])FanControl.DefaultCurve.Clone();
        public int[] FanGpu { get; set; } = (int[])FanControl.DefaultCurve.Clone();
        // one curve for both fans (they spin alike) instead of a curve each; its temperature: 0 CPU, 1 GPU, 2 the hotter of the two
        public bool FanShared { get; set; }
        public int FanSource { get; set; } = 2;
        public int[] FanBoth { get; set; } = (int[])FanControl.DefaultCurve.Clone();
        // advanced overclocking (only with the BIOS overclocking mode on): off = not touched at all
        public bool OcOn { get; set; }
        public int PboScalar { get; set; } = 1;
        public int PboBoost { get; set; }
        public string Plan { get; set; } = "";
        public string Curve { get; set; } = ""; // curve preset switched on with this preset ("" = don't change)
        public string GpuPreset { get; set; } = ""; // «Видеокарта» preset applied with this preset ("" = don't change; 13.11)
        // 04.12: made by the auto-tune with the user's own limits: its values are those the curve (Curve) was tuned with,
        // they are not edited on «Питание», and that curve stands only with this preset (MainForm, PowerService.CurveUnset)
        public bool Locked { get; set; }

        public PowerPreset Clone()
        {
            var p = (PowerPreset)MemberwiseClone();
            p.Fan = (int[])Fan.Clone();
            p.FanCpu = (int[])(FanCpu ?? FanControl.DefaultCurve).Clone();
            p.FanGpu = (int[])(FanGpu ?? FanControl.DefaultCurve).Clone();
            p.FanBoth = (int[])(FanBoth ?? FanControl.DefaultCurve).Clone();
            return p;
        }

        public bool SameAs(PowerPreset o)
        {
            return o != null && CpuLong == o.CpuLong && CpuShort == o.CpuShort && CpuPeak == o.CpuPeak && CpuCross == o.CpuCross && CpuTemp == o.CpuTemp &&
                GpuBoost == o.GpuBoost && GpuTgp == o.GpuTgp && GpuTemp == o.GpuTemp && GpuTotal == o.GpuTotal && GpuToCpu == o.GpuToCpu &&
                Fan.SequenceEqual(o.Fan) && FanMax == o.FanMax && OcOn == o.OcOn && PboScalar == o.PboScalar && PboBoost == o.PboBoost && FanCurveOn == o.FanCurveOn && (FanCpu ?? FanControl.DefaultCurve).SequenceEqual(o.FanCpu ?? FanControl.DefaultCurve) && (FanGpu ?? FanControl.DefaultCurve).SequenceEqual(o.FanGpu ?? FanControl.DefaultCurve) &&
                FanShared == o.FanShared && FanSource == o.FanSource && (FanBoth ?? FanControl.DefaultCurve).SequenceEqual(o.FanBoth ?? FanControl.DefaultCurve) && (Plan ?? "") == (o.Plan ?? "") && (Curve ?? "") == (o.Curve ?? "") && (GpuPreset ?? "") == (o.GpuPreset ?? "");
        }
    }

    class PowerStore
    {
        public string Active { get; set; } = "";
        public List<PowerPreset> Presets { get; set; } = new List<PowerPreset>();
        public bool TuneMade { get; set; } // «00 Тюнинг» was made (kept for old files; since 18.11 the preset comes back whenever it is missing)
        // Windows plan for the other modes ("" = don't change)
        public string PlanQuiet { get; set; } = "";
        public string PlanBalance { get; set; } = "";
        public string PlanPerformance { get; set; } = "";
        public string PlanExtreme { get; set; } = "";
        // curve preset for the other modes ("" = don't change)
        public string CurveQuiet { get; set; } = "";
        public string CurveBalance { get; set; } = "";
        public string CurvePerformance { get; set; } = "";
        // «Видеокарта» preset for the other modes ("" = don't change)
        public string GpuQuiet { get; set; } = "";
        public string GpuBalance { get; set; } = "";
        public string GpuPerformance { get; set; } = "";
        // overclocking was switched on by us once: switching it off then writes 0 (never written otherwise)
        public bool OcWritten { get; set; }
        // 28.11: "asus" — the presets were made on an ASUS from its processor's limits (FwMode). A file made there before
        // (without Lenovo the page was not shown, its «01 Мой» held Lenovo's 50 W defaults) is made anew once
        public string Kind { get; set; } = "";
        // 29.11: which rule «00 Тюнинг» was last filled by (FillTune); 2 = the factory «Макс», temperatures ≤ 90 °C
        public int TuneRule { get; set; }
        // 29.11: the mode and the preset that stood before the auto-tune switched to «Свой» + «00 Тюнинг» (EnterTuning);
        // -1: the auto-tune switched nothing. Kept in the file so a reset in the middle of a tune does not lose them
        public int TunePrevMode { get; set; } = -1;
        public string TunePrevPreset { get; set; } = "";
        public string TunePrevPlan { get; set; } = ""; // the Windows plan that stood: back when the mode leaves «Тюнинг» on
        public string TunePrevGpu { get; set; } = ""; // 04.12: the graphics preset the card ran before the run made it factory
    }

    // Ranges: what LLT offered on this laptop (its godmode.json min/max with its -20 W offset)
    // The ranges of the custom-mode settings, as this laptop's firmware states them (13.11, a step to other Legions):
    // LENOVO_CAPABILITY_DATA_01 gives min / max per setting and mode (feature id | mode << 8, custom = 0xFF), and
    // LENOVO_DISCRETE_DATA the allowed values of the stepped ones (GPU boost, TGP, GPU→CPU). The numbers after each id are
    // only used when the firmware says nothing (on the R7000P it states 50–125 W for the long-term limit, for example).
    static class Limits
    {
        static Dictionary<uint, int[]> ranges;   // id → {min, max}
        static Dictionary<uint, int[]> steps;    // id → allowed values

        static void Load()
        {
            if (ranges != null) return;
            ranges = new Dictionary<uint, int[]>(); steps = new Dictionary<uint, int[]>();
            try
            {
                using (var q = new ManagementObjectSearcher(@"root\WMI", "SELECT IDs, MinValue, MaxValue FROM LENOVO_CAPABILITY_DATA_01"))
                    foreach (ManagementObject o in q.Get())
                    {
                        uint id = Convert.ToUInt32(o["IDs"]); int min = Convert.ToInt32(o["MinValue"]), max = Convert.ToInt32(o["MaxValue"]);
                        if (max > 0 && max >= min) ranges[id] = new[] { min, max };
                    }
                var d = new Dictionary<uint, List<int>>();
                using (var q = new ManagementObjectSearcher(@"root\WMI", "SELECT IDs, Value FROM LENOVO_DISCRETE_DATA"))
                    foreach (ManagementObject o in q.Get())
                    {
                        uint id = Convert.ToUInt32(o["IDs"]); if (id == 0) continue;
                        List<int> l; if (!d.TryGetValue(id, out l)) d[id] = l = new List<int>();
                        l.Add(Convert.ToInt32(o["Value"]));
                    }
                foreach (var kv in d) steps[kv.Key] = kv.Value.Distinct().OrderBy(x => x).ToArray();
                Store.Log("лимиты из прошивки: " + ranges.Count + " диапазонов, " + steps.Count + " списков шагов");
            }
            catch (Exception ex) { Store.Log("лимиты из прошивки: " + ex.Message + " — беру свою таблицу"); }
        }

        const uint Custom = 0xFF00;
        // the firmware's top is kept (more than the laptop is built for is not offered); its bottom is only a suggestion —
        // on the R7000P it says 60 W for the short-term limit while a preset at 50 W runs fine (the SMU table shows 50) — so
        // the lower of the two bottoms stays, and existing presets are not cut
        static int[] Range(uint feature, int min, int max)
        {
            // 28.11: without Lenovo (ASUS, FwMode) the processor's class gives the power span (AmdPower), the temperature 60–100 °C
            if (!Hw.GameZone)
            {
                var sp = AmdPower.ClassOf(Hw.Cpu).Ppt;
                if (feature == Lenovo.CpuTempLimit) return new[] { 60, 100 };
                if (feature == Lenovo.CpuLong || feature == Lenovo.CpuShort || feature == Lenovo.CpuPeak || feature == Lenovo.CpuCross) return new[] { sp.Min, sp.Max };
                return new[] { min, max }; // the graphics ones: not used there, kept wide so a preset's numbers are never cut
            }
            Load(); int[] r;
            return ranges.TryGetValue(feature | Custom, out r) ? new[] { Math.Min(r[0], min), Math.Max(r[1], Math.Min(r[0], min) + 1) } : new[] { min, max };
        }
        static int[] Steps(uint feature, params int[] fallback) { Load(); int[] s; return steps.TryGetValue(feature | Custom, out s) && s.Length > 0 ? s : fallback; }

        public static readonly int[] CpuLong = Range(Lenovo.CpuLong, 30, 125), CpuShort = Range(Lenovo.CpuShort, 40, 130), CpuPeak = Range(Lenovo.CpuPeak, 50, 150),
            CpuCross = Range(Lenovo.CpuCross, 10, 85), CpuTemp = Range(Lenovo.CpuTempLimit, 65, 100);
        public static readonly int[] GpuTemp = Range(Lenovo.GpuTempLimit, 55, 87), GpuTotal = Range(Lenovo.GpuTotal, 0, 100);
        public static readonly int[] GpuBoostSteps = Steps(Lenovo.GpuBoost, 0, 10, 15), GpuTgpSteps = Steps(Lenovo.GpuTgp, 50, 65, 80, 90, 100), GpuToCpuSteps = Steps(Lenovo.GpuToCpu, 0, 10, 15);

        // «CPU long 50–125 W …» for the system report
        public static string Describe()
        {
            Load();
            return "ЦП долг. " + CpuLong[0] + "–" + CpuLong[1] + " W, кратк. " + CpuShort[0] + "–" + CpuShort[1] + " W, пик " + CpuPeak[0] + "–" + CpuPeak[1] + " W, ЦП+ГП " + CpuCross[0] + "–" + CpuCross[1] +
                " W, t ЦП " + CpuTemp[0] + "–" + CpuTemp[1] + " °C · ГП t " + GpuTemp[0] + "–" + GpuTemp[1] + " °C, TGP " + string.Join("/", GpuTgpSteps) + " W, Boost " + string.Join("/", GpuBoostSteps) +
                " W · " + (ranges.Count > 0 ? "из прошивки" : "своя таблица");
        }
    }

    class PowerService : IDisposable
    {
        public PowerStore Data;
        public string LastError;
        public event Action Changed;
        public event Action<int> ModeChanged; // after the start: Fn+Q, the home page, other programs
        // a curve / «Видеокарта» preset the mode or the preset asks for (on the UI thread); the bool is true for the mode found at
        // the program's start (23.11: then the pages' «Применять автоматически» decide, like for the rest of the start)
        public event Action<string, bool> CurveWanted;
        public event Action<string, bool> GpuWanted;
        readonly SynchronizationContext ui;
        ManagementEventWatcher watcher;
        static readonly string FilePath = Path.Combine(Store.DataDir, "power.json");

        public static PowerService Current; // the program's one service (MainForm), null in the check runs

        public PowerService()
        {
            ui = SynchronizationContext.Current ?? new SynchronizationContext();
            Data = Load();
            Current = this; // 29.11: the auto-tune page reads whether «00 Тюнинг» is on already
        }

        // 04.12: with no such preset the first one that is not «00 Тюнинг» (that one stands first in the list)
        public PowerPreset Active { get { return Data.Presets.FirstOrDefault(p => p.Name == Data.Active) ?? Data.Presets.FirstOrDefault(p => p.Name != TuneName) ?? Data.Presets.FirstOrDefault(); } }

        // 04.12 (the user: «запретить выбирать «00 Тюнинг» вне автотюна» — its curve and graphics card are the factory ones, a
        // user who kept it as his «Свой» lost his curve at every Fn+Q): only the auto-tune makes it active (EnterTuning),
        // and gives back what stood (LeaveTuning). The preset that takes its place elsewhere: the first other one.
        public static string FirstOther(PowerStore s) { var o = s.Presets.FirstOrDefault(p => p.Name != TuneName); return o != null ? o.Name : s.Active; }
        static bool MoveOffTune(PowerStore s)
        {
            if (s.Active != TuneName || s.TunePrevMode >= 0) return false; // a run in progress keeps it
            string to = FirstOther(s);
            if (to == TuneName) return false;
            Store.Log("питание: «" + TuneName + "» включает только автотюн — активным стал «" + to + "»");
            s.Active = to;
            return true;
        }

        static PowerStore Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = new JavaScriptSerializer().Deserialize<PowerStore>(File.ReadAllText(FilePath, Encoding.UTF8));
                    if (s != null && s.Presets.Count > 0 && (!FwMode.Asus || s.Kind == "asus")) { bool ch = MakeTunePreset(s); if (MoveOffTune(s)) ch = true; if (ch) Save(s); return s; }
                    if (s != null && FwMode.Asus) Store.Log("питание: пресеты сделаны без режимов ASUS — делаю заново из лимитов процессора");
                }
            }
            catch (Exception ex) { Store.Log("power.json: " + ex.Message); }
            var fresh = FwMode.Asus ? FromAsus() : ImportLlt() ?? FromFirmware();
            try { MakeTunePreset(fresh); } catch (Exception ex) { Store.Log("пресет «" + TuneName + "»: " + ex.Message); }
            Save(fresh);
            return fresh;
        }

        public const string TuneName = "00 Тюнинг";

        // 14.11: the preset to run the auto-tune under. The curve was first tuned at 50 W and was valid only there; a tune
        // has to run in the widest conditions the laptop is used in. Its Windows plan lets the cores slow down and sleep
        // (the Balance plan of the «Баланс» mode or of the user's lightest preset: a «maximum performance» plan keeps
        // every core at full clock, and the jumps from idle are never seen); no curve or graphics preset of its own.
        // 18.11: the preset is always there (the auto-tune finds it by its name): made again at the start when it is
        // missing, and the power page does not delete or rename it. Its limits come from FillTune.
        static bool MakeTunePreset(PowerStore s)
        {
            var have = s.Presets.FirstOrDefault(p => p.Name == TuneName);
            if (have != null)
            {
                bool changed = !s.TuneMade; s.TuneMade = true;
                // 04.12: filled by the rule at every load, not once: the page does not let anyone edit it, and a file
                // edited before (a user set 75 °C and a quiet fan curve) comes back to the rule
                var was = have.Clone();
                string why = FillTune(s, have);
                if (!have.SameAs(was) || s.TuneRule < 2)
                {
                    s.TuneRule = 2; changed = true;
                    Store.Log("питание: «" + TuneName + "» заполнен заново (" + why + "), было " + TuneLimits(was) + "; стало " + TuneLimits(have));
                }
                return changed;
            }
            var top = Strongest(s.Presets);
            var calm = s.Presets.OrderBy(p => p.CpuLong).First();
            var t = top.Clone();
            t.Name = TuneName;
            t.Plan = !string.IsNullOrEmpty(s.PlanBalance) ? s.PlanBalance : calm.Plan;
            string from = FillTune(s, t);
            s.Presets.Insert(0, t);
            s.TuneMade = true; s.TuneRule = 2;
            Store.Log("питание: создан пресет «" + TuneName + "» для автотюна (" + from + "): " + t.CpuLong + " / " + t.CpuShort + " / " + t.CpuPeak + " W, " + t.CpuTemp + " °C");
            return true;
        }

        static PowerPreset Strongest(IEnumerable<PowerPreset> list)
        {
            return list.OrderByDescending(p => p.CpuLong).ThenByDescending(p => p.CpuPeak).ThenByDescending(p => p.CpuTemp).First();
        }

        // 18.11: what the tuning preset holds, read from the machine. The processor's power limits: for each of them the
        // larger of the factory «Макс» mode (the firmware gives its values) and the user's most powerful preset, within
        // what the firmware accepts. Not the firmware's ceiling itself: on the R7000P that is 125 / 130 / 150 W, above
        // every factory mode in long-term power, a regime the laptop is never used in. The temperature limit and the
        // graphics limits are those of the user's most powerful preset (the factory mode has 100 °C; a user who set 90
        // does not work above it). Overclocking off, no curve and no graphics preset of its own. The fans and the plan
        // are left as they are (04.12: no longer — the fans are the firmware's, see the end). Returns where the values came from, for the log.
        // 29.11 (the user, when the rule above took his manual overclock preset «04 High Max» as «the most powerful»: «да по
        // максу его ноута, но давай все же лимиты температур снизим до 90»): every limit is the factory «Макс» mode of this
        // laptop's firmware — the three power limits, ЦП+ГП, the graphics card's — within what the firmware accepts, and the
        // two temperature limits no higher than 90 °C. The user's presets are not looked at. Where the firmware states no
        // factory «Макс» (ASUS, FwMode), a limit keeps what the preset holds (made from the processor's own limits there).
        public const int TuneTempCap = 90;
        public static string FillTune(PowerStore s, PowerPreset t)
        {
            Dictionary<uint, int> f;
            try { f = Lenovo.ModeDefaults(Lenovo.Performance); } catch { f = new Dictionary<uint, int>(); }
            Func<uint, int, int[], int> pick = (id, keep, range) =>
            {
                int v; int x = f.TryGetValue(id, out v) ? v : keep;
                return range == null ? x : Math.Max(range[0], Math.Min(range[1], x));
            };
            int cpuLong = pick(Lenovo.CpuLong, t.CpuLong, Limits.CpuLong), cpuShort = pick(Lenovo.CpuShort, t.CpuShort, Limits.CpuShort),
                cpuPeak = pick(Lenovo.CpuPeak, t.CpuPeak, Limits.CpuPeak), cpuCross = pick(Lenovo.CpuCross, t.CpuCross, Limits.CpuCross);
            // the limits keep their order: ЦП+ГП ≤ long ≤ short ≤ peak
            cpuShort = Math.Max(cpuShort, cpuLong); cpuPeak = Math.Max(cpuPeak, cpuShort); cpuCross = Math.Min(cpuCross, cpuLong);
            t.CpuLong = cpuLong; t.CpuShort = cpuShort; t.CpuPeak = cpuPeak; t.CpuCross = cpuCross;
            t.CpuTemp = Math.Min(TuneTempCap, pick(Lenovo.CpuTempLimit, t.CpuTemp, Limits.CpuTemp));
            t.GpuTemp = Math.Min(TuneTempCap, pick(Lenovo.GpuTempLimit, t.GpuTemp, Limits.GpuTemp));
            t.GpuBoost = pick(Lenovo.GpuBoost, t.GpuBoost, null); t.GpuTgp = pick(Lenovo.GpuTgp, t.GpuTgp, null);
            t.GpuTotal = pick(Lenovo.GpuTotal, t.GpuTotal, Limits.GpuTotal); t.GpuToCpu = pick(Lenovo.GpuToCpu, t.GpuToCpu, null);
            // 04.12 (the user: «пресет видео карты и кривых поменяем на дефолт именно в тюнинге»): the factory curve and the
            // factory graphics card. The run writes its own curve values anyway (a curve request is ignored while it runs);
            // the card is made factory at the start of a run and its preset comes back at the end (EnterTuning / LeaveTuning)
            t.Curve = Store.FactoryName; t.GpuPreset = Hw.Nvidia ? GpuStore.FactoryName : "";
            t.OcOn = false; t.PboBoost = 0; t.PboScalar = 1;
            // 04.12 (the user: «он должен все брать из макса кроме температуры»): the fans are the firmware's, with its own
            // table, as in a factory mode; no curve of Red Tune's, no full speed
            t.FanCurveOn = false; t.FanMax = false; t.Fan = (int[])Lenovo.DefaultFanTable.Clone();
            t.FanCpu = (int[])FanControl.DefaultCurve.Clone(); t.FanGpu = (int[])FanControl.DefaultCurve.Clone(); t.FanBoth = (int[])FanControl.DefaultCurve.Clone();
            t.FanShared = false; t.FanSource = 2;
            return (f.ContainsKey(Lenovo.CpuLong) ? "заводской режим «Макс»" : "заводской «Макс» не прочитался: лимиты мощности как были") + ", температуры не выше " + TuneTempCap + " °C, вентиляторы прошивки";
        }

        // for --tune-preset-dry: what the rule gives here and on a machine with one weak preset; nothing is saved
        public static string TunePresetText(PowerStore s)
        {
            var sb = new StringBuilder();
            Func<PowerPreset, string> show = p => p.CpuLong + " / " + p.CpuShort + " / " + p.CpuPeak + " W, ЦП+ГП " + p.CpuCross + " W, " + p.CpuTemp + " °C, разгон " + (p.OcOn ? "вкл" : "выкл") + ", кривая «" + p.Curve + "», пресет видеокарты «" + p.GpuPreset + "»";
            foreach (var p in s.Presets) sb.AppendLine("  " + p.Name.PadRight(16) + show(p));
            Dictionary<uint, int> f;
            try { f = Lenovo.ModeDefaults(Lenovo.Performance); } catch (Exception ex) { f = new Dictionary<uint, int>(); sb.AppendLine("factory «Макс»: " + ex.Message); }
            int v;
            sb.AppendLine("factory «Макс»: " + string.Join(" / ", new[] { Lenovo.CpuLong, Lenovo.CpuShort, Lenovo.CpuPeak, Lenovo.CpuCross, Lenovo.CpuTempLimit }.Select(id => f.TryGetValue(id, out v) ? v.ToString() : "-")) + "  (long / short / peak / cross / temp)");
            sb.AppendLine("firmware accepts: long " + Limits.CpuLong[0] + "–" + Limits.CpuLong[1] + ", short " + Limits.CpuShort[0] + "–" + Limits.CpuShort[1] + ", peak " + Limits.CpuPeak[0] + "–" + Limits.CpuPeak[1] + ", cross " + Limits.CpuCross[0] + "–" + Limits.CpuCross[1]);
            var now = s.Presets.FirstOrDefault(p => p.Name == TuneName);
            var t = (now ?? Strongest(s.Presets)).Clone(); t.Name = TuneName;
            sb.AppendLine("the rule here (" + FillTune(s, t) + "):");
            sb.AppendLine("  " + show(t) + (now != null ? (t.SameAs(now) ? "   = as the preset is now" : "   DIFFERS from the preset as it is now") : "   (no such preset now)"));
            // a fresh install: one preset as the firmware had it, and the tuning preset made from it
            var weak = new PowerStore(); weak.Presets.Add(new PowerPreset { Name = "Свой", CpuLong = 50, CpuShort = 50, CpuPeak = 50, CpuCross = 50, CpuTemp = 85 });
            MakeTunePreset(weak);
            sb.AppendLine("a machine with one preset of 50 / 50 / 50 W, 85 °C:");
            foreach (var p in weak.Presets) sb.AppendLine("  " + p.Name.PadRight(16) + show(p));
            // deleted: it comes back
            var gone = new PowerStore { TuneMade = true }; gone.Presets.Add(new PowerPreset { Name = "A", CpuLong = 120, CpuShort = 125, CpuPeak = 145, CpuCross = 80, CpuTemp = 95 });
            sb.AppendLine("a file where the preset was deleted (TuneMade set): made again " + MakeTunePreset(gone) + ", " + show(gone.Presets[0]));
            // 04.12: what a run with the user's own limits leaves (nothing is added here)
            foreach (var own in new[] { new[] { 50, 50, 50 }, new[] { 45, 55, 65 }, new[] { 200, 10, 300 } })
            {
                var r = BuildTuned(s, own, 0, "Автотюн · curve");
                sb.AppendLine("own " + string.Join("/", own) + " → «" + r.Name + "» " + show(r) + ", locked " + r.Locked + ", plan «" + r.Plan + "», fans " + (r.FanCurveOn ? "curve" : "firmware"));
            }
            var tr = BuildTuned(s, new[] { 105, 125, 145 }, 135, "x");
            sb.AppendLine("own 105/125/145 with the peak lowered to 135 → «" + tr.Name + "»");
            return sb.ToString();
        }

        public void Save() { Save(Data); }
        // 04.12: a preset renamed or deleted on «Питание»: the main page and the mini panel fill their lists again (they kept
        // the old name — they listen to Changed, which only a write to the firmware raised)
        public void ListChanged() { var h = Changed; if (h != null) h(); }

        // 04.12: a curve preset was renamed: every power preset and mode bound to it takes the new name (they looked for the
        // old one, found nothing and set the factory curve)
        public void RenameCurve(string old, string name)
        {
            int n = 0;
            foreach (var p in Data.Presets) if (p.Curve == old) { p.Curve = name; n++; }
            if (Data.CurveQuiet == old) { Data.CurveQuiet = name; n++; }
            if (Data.CurveBalance == old) { Data.CurveBalance = name; n++; }
            if (Data.CurvePerformance == old) { Data.CurvePerformance = name; n++; }
            if (n == 0) return;
            Save();
            Store.Log("питание: кривая «" + old + "» переименована в «" + name + "», ссылок обновлено: " + n);
            ListChanged();
        }

        static void Save(PowerStore s)
        {
            if (Hw.Simulated) return; // 28.11: a simulated machine (RT_HW_SIM, the off-screen renders) shares %APPDATA%\RedTune: never its presets
            Directory.CreateDirectory(Store.DataDir);
            File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(s), new UTF8Encoding(true));
        }

        // first start: LLT's presets and plan mapping, so nothing has to be set again
        static PowerStore ImportLlt()
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LenovoLegionToolkit");
                var gm = Path.Combine(dir, "godmode.json");
                if (!File.Exists(gm)) return null;
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = js.DeserializeObject(File.ReadAllText(gm)) as Dictionary<string, object>;
                var presets = root["Presets"] as Dictionary<string, object>;
                var store = new PowerStore();
                Func<Dictionary<string, object>, string, int, int> val = (p, k, d) =>
                {
                    var o = p.ContainsKey(k) ? p[k] as Dictionary<string, object> : null;
                    return o != null && o.ContainsKey("Value") ? Convert.ToInt32(o["Value"]) : d;
                };
                foreach (var kv in presets.OrderBy(k => (k.Value as Dictionary<string, object>)["Name"] as string))
                {
                    var p = kv.Value as Dictionary<string, object>;
                    var pr = new PowerPreset
                    {
                        Name = p["Name"] as string,
                        CpuLong = val(p, "CPULongTermPowerLimit", 50), CpuShort = val(p, "CPUShortTermPowerLimit", 50), CpuPeak = val(p, "CPUPeakPowerLimit", 50),
                        CpuCross = val(p, "CPUCrossLoadingPowerLimit", 50), CpuTemp = val(p, "CPUTemperatureLimit", 85),
                        GpuBoost = val(p, "GPUPowerBoost", 15), GpuTgp = val(p, "GPUConfigurableTGP", 100), GpuTemp = val(p, "GPUTemperatureLimit", 87),
                        GpuTotal = val(p, "GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline", 100), GpuToCpu = val(p, "GPUToCPUDynamicBoost", 0),
                        FanMax = p.ContainsKey("FanFullSpeed") && p["FanFullSpeed"] is bool && (bool)p["FanFullSpeed"],
                    };
                    var ft = p.ContainsKey("FanTable") ? p["FanTable"] as Dictionary<string, object> : null;
                    if (ft != null) pr.Fan = Enumerable.Range(0, 10).Select(i => Convert.ToInt32(ft["FSS" + i])).ToArray();
                    var ov = p.ContainsKey("Overrides") ? p["Overrides"] as Dictionary<string, object> : null;
                    if (ov != null && ov.ContainsKey("PowerPlan")) pr.Plan = ov["PowerPlan"] as string ?? "";
                    store.Presets.Add(pr);
                    if (kv.Key == root["ActivePresetId"] as string) store.Active = pr.Name;
                }
                var st = Path.Combine(dir, "settings.json");
                if (File.Exists(st))
                {
                    var s = js.DeserializeObject(File.ReadAllText(st)) as Dictionary<string, object>;
                    var plans = s != null && s.ContainsKey("PowerPlans") ? s["PowerPlans"] as Dictionary<string, object> : null;
                    if (plans != null)
                    {
                        Func<string, string> pl = k => plans.ContainsKey(k) ? plans[k] as string ?? "" : "";
                        store.PlanQuiet = pl("Quiet"); store.PlanBalance = pl("Balance"); store.PlanPerformance = pl("Performance"); store.PlanExtreme = pl("Extreme");
                    }
                }
                Store.Log("питание: импортировано из LLT " + store.Presets.Count + " пресетов");
                return store.Presets.Count > 0 ? store : null;
            }
            catch (Exception ex) { Store.Log("импорт LLT: " + ex.Message); return null; }
        }

        static PowerStore FromFirmware()
        {
            Func<uint, int, int> f = (id, d) => { var v = Lenovo.GetFeature(id); return v == int.MinValue || v <= 0 && d > 0 ? d : v; };
            var p = new PowerPreset
            {
                Name = L.T("01 Мой"), CpuLong = f(Lenovo.CpuLong, 50), CpuShort = f(Lenovo.CpuShort, 50), CpuPeak = f(Lenovo.CpuPeak, 50), CpuCross = f(Lenovo.CpuCross, 50),
                CpuTemp = f(Lenovo.CpuTempLimit, 85), GpuBoost = f(Lenovo.GpuBoost, 15), GpuTgp = f(Lenovo.GpuTgp, 100), GpuTemp = f(Lenovo.GpuTempLimit, 87),
                GpuTotal = f(Lenovo.GpuTotal, 100), GpuToCpu = Math.Max(0, Lenovo.GetFeature(Lenovo.GpuToCpu)),
            };
            return new PowerStore { Active = p.Name, Presets = { p } };
        }

        // 28.11: an ASUS (FwMode): one preset from the limits the processor enforces now (its STAPM, slow and fast), 95 °C
        static PowerStore FromAsus()
        {
            var sp = AmdPower.ClassOf(Hw.Cpu).Ppt;
            var p = new PowerPreset { Name = L.T("01 Мой"), CpuLong = sp.Mid, CpuShort = sp.Mid, CpuPeak = sp.Mid, CpuCross = sp.Mid, CpuTemp = 95 };
            try
            {
                if (!Hw.SimCpu && Tctl.Available)
                {
                    var now = Smu.Limits(); // STAPM, fast, slow
                    if (now != null && now.Length >= 3 && now.All(w => w >= 3 && w <= 300))
                    {
                        if (Smu.Apu) { p.CpuLong = now[0]; p.CpuPeak = now[1]; p.CpuShort = now[2]; }
                        else p.CpuLong = p.CpuShort = p.CpuPeak = now[1];
                        p.CpuCross = p.CpuLong;
                    }
                }
            }
            catch (Exception ex) { Store.Log("питание ASUS: лимиты не прочитались: " + ex.Message); }
            Store.Log("питание ASUS: пресет «" + p.Name + "» из лимитов процессора: " + p.CpuLong + " / " + p.CpuShort + " / " + p.CpuPeak + " W, " + p.CpuTemp + " °C");
            return new PowerStore { Active = p.Name, Presets = { p }, Kind = "asus" };
        }

        // 28.11: ASUS's «Свой»: the firmware in performance, the preset's limits straight into the processor (as AmdPowerPage
        // writes them: only with «Экспертные функции»). An APU takes STAPM = long, slow = short, fast = peak and the
        // temperature limit; desktop silicon one PPT (the peak). Returns null, or what went wrong
        string WriteAsus(PowerPreset p)
        {
            if (RedTune.Asus.GetMode() != 2) { RedTune.Asus.SetMode(2); Thread.Sleep(300); } // the limits after the mode: a mode change resets them
            Guid plan;
            if (Guid.TryParse(p.Plan, out plan)) WinPower.SetActive(plan);
            if (FwMode.S == null || !FwMode.S.Expert) { Store.Log("питание ASUS: «" + p.Name + "» — лимиты не пишутся: выключены «Экспертные функции»"); return null; }
            if (Hw.Simulated) return null;
            bool apu = Smu.Apu;
            var v = new int[6];
            if (apu) { v[3] = p.CpuLong; v[4] = p.CpuPeak; v[5] = p.CpuShort; } else v[0] = p.CpuPeak;
            var res = AmdPower.Apply(v, "пресет «" + p.Name + "»");
            if (apu)
            {
                var t = Smu.SetTctl(Math.Max(60, Math.Min(100, p.CpuTemp)));
                Store.Log("температура ЦП " + p.CpuTemp + " °C: " + t);
            }
            return res.Contains("✗") || res.StartsWith("Не удалось") ? res : null;
        }

        void WantGpu(string name, bool atStart = false)
        {
            if (string.IsNullOrEmpty(name)) return;
            var h = GpuWanted; if (h != null) ui.Post(_ => h(name, atStart), null);
        }

        public string ModeGpu(int m) { return m == Lenovo.Quiet ? Data.GpuQuiet : m == Lenovo.Balance ? Data.GpuBalance : m == Lenovo.Performance ? Data.GpuPerformance : m == Lenovo.Custom && Active != null ? Active.GpuPreset : ""; }

        // 04.12: a mode or preset that says «Не менять» for the curve came on (atStart: at the program's start). MainForm puts
        // the factory curve there when the curve standing belongs to a locked preset of the auto-tune (it was tuned only
        // with that preset's limits)
        public event Action<bool> CurveUnset;

        void WantCurve(string name, bool atStart = false)
        {
            if (string.IsNullOrEmpty(name)) { var u = CurveUnset; if (u != null) ui.Post(_ => u(atStart), null); return; }
            var h = CurveWanted; if (h != null) ui.Post(_ => h(name, atStart), null);
        }

        public string ModeCurve(int m) { return m == Lenovo.Quiet ? Data.CurveQuiet : m == Lenovo.Balance ? Data.CurveBalance : m == Lenovo.Performance ? Data.CurvePerformance : m == Lenovo.Custom && Active != null ? Active.Curve : ""; }

        void Post(Action a) { ui.Post(_ => { a(); var h = Changed; if (h != null) h(); }, null); }

        // writes the preset into the firmware (only meaningful in the custom mode) and switches the Windows plan
        void Write(PowerPreset p)
        {
            if (FwMode.Asus) { WriteAsus(p); return; }
            Lenovo.SetFeature(Lenovo.CpuLong, p.CpuLong);
            Lenovo.SetFeature(Lenovo.CpuShort, p.CpuShort);
            Lenovo.SetFeature(Lenovo.CpuPeak, p.CpuPeak);
            Lenovo.SetFeature(Lenovo.CpuCross, p.CpuCross);
            Lenovo.SetFeature(Lenovo.CpuTempLimit, p.CpuTemp);
            foreach (var kv in new[] { Tuple.Create(Lenovo.GpuBoost, p.GpuBoost), Tuple.Create(Lenovo.GpuTgp, p.GpuTgp), Tuple.Create(Lenovo.GpuTempLimit, p.GpuTemp),
                                       Tuple.Create(Lenovo.GpuTotal, p.GpuTotal), Tuple.Create(Lenovo.GpuToCpu, p.GpuToCpu) })
                try { Lenovo.SetFeature(kv.Item1, kv.Item2); } catch (Exception ex) { Store.Log("видеокарта 0x" + kv.Item1.ToString("X8") + ": " + ex.Message); }
            Lenovo.SetFeature(Lenovo.FanFullSpeed, p.FanMax ? 1 : 0);
            if (!p.FanMax)
            {
                var fan = p.Fan.Select((v, i) => Math.Max(Lenovo.MinimumFanTable[i], Math.Min(10, v))).ToArray();
                Lenovo.SetFanTable(fan);
            }
            WriteOc(p);
            Guid plan;
            if (Guid.TryParse(p.Plan, out plan)) WinPower.SetActive(plan);
        }

        // advanced overclocking: written only when the preset has it on, or to switch it off after we switched it on
        void WriteOc(PowerPreset p)
        {
            try
            {
                if (!p.OcOn && !Data.OcWritten) return;
                if (!Lenovo.BiosOcOn) return;
                if (p.OcOn)
                {
                    Lenovo.SetFeature(Lenovo.CpuOcEnable, 1);
                    Lenovo.SetOcData(Lenovo.PboScalar, Math.Max(1, Math.Min(10, p.PboScalar)));
                    Lenovo.SetOcData(Lenovo.PboBoost, Math.Max(0, Math.Min(200, p.PboBoost)));
                    Store.Log("разгон: PBO x" + p.PboScalar + ", +" + p.PboBoost + " МГц");
                    if (!Data.OcWritten) { Data.OcWritten = true; Save(); }
                }
                else
                {
                    Lenovo.SetFeature(Lenovo.CpuOcEnable, 0);
                    Data.OcWritten = false; Save();
                    Store.Log("разгон: выключен");
                }
            }
            catch (Exception ex) { Store.Log("разгон: " + ex.Message); }
        }

        // makes it the active preset, switches to the custom mode if needed and writes it
        public void Apply(PowerPreset p, Action<bool> done = null)
        {
            if (TuneLock.Refuse("пресет питания «" + p.Name + "»"))
            {
                Post(() => { LastError = TuneLock.Text; if (done != null) done(false); });
                return;
            }
            if (p.Name == TuneName) // only the auto-tune switches it on (EnterTuning goes past this)
            {
                Store.Log("питание: «" + TuneName + "» включает только автотюн — не применён");
                Post(() => { LastError = L.T("«00 Тюнинг» включается только на время автотюна"); if (done != null) done(false); });
                return;
            }
            Data.Active = p.Name; Save();
            var copy = p.Clone();
            Task.Run(() =>
            {
                string err = ApplyNow(copy);
                Post(() => { LastError = err; if (done != null) done(err == null); });
            });
        }

        // 29.11 (the user: «пусть автотюн сам включает свой пресет … обыватель просто хочет нажать на кнопку»): the auto-tune
        // and the check of the curve run under «Свой» + «00 Тюнинг» whatever stood before; what stood is put back when they
        // stop, finish or are paused. Called on the auto-tune's thread (Tuner.Enter / Leave), so the preset is written
        // there and then; the pages hear of it through Changed.
        // 29.11 (the user: «пусть схему тоже сама создает»): the Windows plan «Тюнинг» is made by the run itself when Windows
        // has none (as the button on «Питание» makes it), or its values are written again, and «00 Тюнинг» gets it
        public void EnsureTuningPlan(Settings st)
        {
            var t = Data.Presets.FirstOrDefault(p => p.Name == TuneName);
            if (t == null || st == null) return;
            try
            {
                var plans = WinPower.List(); Guid id;
                if (!(Guid.TryParse(st.TunePlan ?? "", out id) && plans.Exists(p => p.Id == id)))
                {
                    var named = plans.FirstOrDefault(p => p.Name == "Тюнинг" || p.Name == L.T("Тюнинг"));
                    id = named != null ? named.Id : Guid.Empty;
                }
                bool made = id == Guid.Empty; string report;
                id = WinPower.MakeTuningPlan(L.T("Тюнинг"), L.T("Red Tune: для автотюна и проверки кривой. Без потолка частоты, минимум 5 %"), id, out report);
                if (made) BrightnessSync.Now(); // a copy has its source's brightness (as the button does it)
                if (st.TunePlan != id.ToString()) { st.TunePlan = id.ToString(); Store.SaveSettings(st); }
                if (t.Plan != id.ToString()) { t.Plan = id.ToString(); Save(); }
                Store.Log("автотюн: схема «Тюнинг» " + (made ? "создана" : "на месте, значения записаны заново") + " и стоит в «" + TuneName + "»");
            }
            catch (Exception ex) { Store.Log("автотюн: схема «Тюнинг» не создана: " + ex.Message); }
        }

        // 04.12 (Tuner.Trim, the «base» step): the power peak of «00 Тюнинг» for the run, in the firmware only (the preset is
        // not changed). level 0: as the preset has it; 1: the short limit + 10 W (the user: «145+10=155»), never above the
        // preset's own peak. Only while «Свой» + «00 Тюнинг» stands. Returns { the peak written, the preset's peak }; throws
        // when it cannot. Writes and logs only when the firmware holds another peak.
        public int[] TrimTuning(int level)
        {
            if (!Hw.ModePower || FwMode.Asus) throw new Exception("пик пишется так только на Lenovo");
            var t = Data.Presets.FirstOrDefault(p => p.Name == TuneName);
            if (t == null) throw new Exception("нет пресета «" + TuneName + "»");
            if (FwMode.Get() != Lenovo.Custom || Data.Active != TuneName) throw new Exception("стоит не «Свой» + «" + TuneName + "»");
            int pk = level >= 1 ? Math.Max(t.CpuShort, Math.Min(t.CpuPeak, t.CpuShort + 10)) : t.CpuPeak;
            int got = -1; try { got = Lenovo.GetFeature(Lenovo.CpuPeak); } catch { }
            if (got == pk) return new[] { pk, t.CpuPeak };
            Lenovo.SetFeature(Lenovo.CpuPeak, pk);
            int back = Lenovo.GetFeature(Lenovo.CpuPeak);
            Store.Log("питание: «" + TuneName + "» на время автотюна: пик " + pk + " W" + (level == 0 ? " (как в пресете)" : " (пресет: " + t.CpuPeak + " W, не меняется)") + (back != pk ? " — прошивка вернула " + back + " W" : ""));
            if (back != pk) throw new Exception("прошивка вернула пик " + back + " W вместо " + pk);
            return new[] { pk, t.CpuPeak };
        }

        // 04.12 (the user: «результат — пресет, который принимает только свои значения»): after a run with the user's own
        // limits, the power preset the curve was tuned with: «00 Тюнинг» as the run had it (FillTune + ApplyOwn, the peak
        // the run lowered to if it did), but the Windows plan and the graphics card left alone (it is a preset to work with),
        // locked, with the curve. A locked preset of the same name is replaced (the same limits tuned again). Returns its name.
        public string AddTunedPreset(int[] own, int trimPeak, string curveName)
        {
            var r = BuildTuned(Data, own, trimPeak, curveName);
            string name = r.Name;
            var same = Data.Presets.FirstOrDefault(p => p.Name == name);
            if (same != null && !same.Locked) { int k = 2; while (Data.Presets.Any(p => p.Name == name + " (" + k + ")")) k++; name += " (" + k + ")"; same = null; }
            r.Name = name;
            if (same != null) Data.Presets[Data.Presets.IndexOf(same)] = r;
            else { int at = Data.Presets.FindIndex(p => p.Name == TuneName); Data.Presets.Insert(at >= 0 ? at + 1 : 0, r); }
            Save();
            Store.Log("питание: пресет «" + name + "» от автотюна: " + TuneLimits(r));
            Post(() => { });
            return name;
        }

        // the preset AddTunedPreset adds, without adding it (for --tune-preset-dry too)
        public static PowerPreset BuildTuned(PowerStore s, int[] own, int trimPeak, string curveName)
        {
            var t = s.Presets.FirstOrDefault(p => p.Name == TuneName);
            var r = (t ?? new PowerPreset()).Clone();
            FillTune(s, r);
            ApplyOwn(r, own);
            if (trimPeak > 0) r.CpuPeak = Math.Max(r.CpuShort, Math.Min(r.CpuPeak, trimPeak));
            r.Plan = ""; r.GpuPreset = ""; r.Curve = curveName; r.Locked = true;
            r.Name = L.T("Автотюн") + " " + r.CpuLong + "/" + r.CpuShort + "/" + r.CpuPeak + " W";
            return r;
        }

        public void EnterTuning() { EnterTuning(null); }

        // own: the processor's limits the user chose for the run (Tuner.State.Own), null = as the factory «Макс»
        public void EnterTuning(int[] own)
        {
            if (!Hw.ModePower) return;
            var t = Data.Presets.FirstOrDefault(p => p.Name == TuneName);
            if (t == null) return;
            // 04.12 (a new R9000P owner had moved «00 Тюнинг» to 75 °C a minute after it was made, and his run went at 75):
            // the agreement of 29.11 («по максу его ноута … температуры до 90») holds for every run, not only when the preset
            // is made. So each start fills it again by FillTune and the log says what the run goes with. Fans and plan stay.
            var was = t.Clone();
            string from = FillTune(Data, t);
            if (own != null && own.Length == 3) { ApplyOwn(t, own); from += ", пределы процессора свои: " + t.CpuLong + " / " + t.CpuShort + " / " + t.CpuPeak + " W"; }
            bool refilled = !t.SameAs(was);
            Store.Log("автотюн: «" + TuneName + "» " + (refilled ? "заполнен заново, было " + TuneLimits(was) + "; стало " : "по правилу: ") + TuneLimits(t) + " (" + from + ")");
            int now = -1; try { now = FwMode.Get(); } catch { }
            bool on = now == Lenovo.Custom && Data.Active == TuneName;
            // the first entry of this tune (after a reset the old values are still there); already on by the user's own
            // choice: nothing to put back
            if (Data.TunePrevMode < 0 && !on)
            {
                Data.TunePrevMode = now < 0 ? Lenovo.Balance : now; Data.TunePrevPreset = Data.Active ?? "";
                try { Data.TunePrevPlan = WinPower.Active().ToString(); } catch { Data.TunePrevPlan = ""; }
                Data.TunePrevGpu = GpuStore.Active == GpuStore.FactoryName ? "" : GpuStore.Active ?? "";
            }
            WantGpu(t.GpuPreset); // the factory card for the run (a request for what the card has already writes nothing)
            if (on && !refilled) { Save(); return; }
            Data.Active = t.Name; Save();
            string err = ApplyNow(t.Clone());
            Store.Log("автотюн: " + (on ? "«" + TuneName + "» записан заново" : "включён «Свой» с «" + TuneName + "»") + (err != null ? " — " + err : "") + (Data.TunePrevMode >= 0 ? " (до этого: " + ModeLog(Data.TunePrevMode) + ", пресет «" + Data.TunePrevPreset + "»)" : ""));
            Post(() => { LastError = err; });
        }

        // 04.12: the run was stopped because the mode was changed under it (Fn+Q, MainForm): the mode picked stays, only its
        // preset of «Свой», curve, card and plan come back
        public volatile bool TuneModeTaken;

        public void LeaveTuning()
        {
            if (!Hw.ModePower) return;
            bool keep = TuneModeTaken; TuneModeTaken = false;
            if (Data.TunePrevMode < 0)
            {
                if (Data.Active != TuneName) return;
                // 04.12: it stood before the run (picked by the user before it was locked): it never stays on after one
                Data.TunePrevMode = Lenovo.Custom; Data.TunePrevPreset = FirstOther(Data);
            }
            int mode = Data.TunePrevMode; string preset = Data.TunePrevPreset ?? "", plan = Data.TunePrevPlan ?? "";
            if (keep) { try { int cur = FwMode.Get(); if (cur >= 0) mode = cur; } catch { } }
            if (preset == TuneName) preset = FirstOther(Data); // 04.12: it never stays on after a run
            string gpuWas = Data.TunePrevGpu ?? "";
            Data.TunePrevMode = -1; Data.TunePrevPreset = ""; Data.TunePrevPlan = ""; Data.TunePrevGpu = "";
            var p = Data.Presets.FirstOrDefault(x => x.Name == preset);
            string err = null;
            try
            {
                if (mode == Lenovo.Custom && p != null) { Data.Active = p.Name; Save(); err = ApplyNow(p.Clone()); }
                else
                {
                    if (p != null) Data.Active = p.Name; // the preset «Свой» shows again, the mode it was not in
                    Save();
                    if (!keep) FwMode.Set(mode);
                    OnMode(false); // the mode's plan, curve and graphics preset, as a mode picked on the home page
                }
            }
            catch (Exception ex) { err = ex.Message; }
            // 04.12: the graphics card after its factory run: the preset of what comes back, or, when that says «Не менять»,
            // the preset the card ran before (a mode that is not «Свой» asked for its own one in OnMode already)
            try
            {
                string own = mode == Lenovo.Custom && p != null ? p.GpuPreset : ModeGpu(mode);
                // keep: the mode came by Fn+Q while the lock refused its card, and OnMode sees no change of mode now, so ask here
                if (keep || mode == Lenovo.Custom || string.IsNullOrEmpty(own)) WantGpu(!string.IsNullOrEmpty(own) ? own : gpuWas);
            }
            catch { }
            // 04.12: the curve of what comes back: the preset's own in «Свой» (ApplyNow writes none), the mode's after a Fn+Q stop
            // (OnMode sees no change of mode then); a mode set again above asked for its curve in OnMode
            try
            {
                if (mode == Lenovo.Custom && p != null) WantCurve(p.Curve);
                else if (keep) WantCurve(ModeCurve(mode));
            }
            catch { }
            // the mode or preset had no plan of its own («Не менять»): «Тюнинг» would stay on, so the plan that stood comes back
            try
            {
                Guid was, tune; var tp = Data.Presets.FirstOrDefault(x => x.Name == TuneName);
                if (Guid.TryParse(plan, out was) && tp != null && Guid.TryParse(tp.Plan ?? "", out tune) && WinPower.Active() == tune && was != tune) WinPower.SetActive(was);
            }
            catch { }
            Store.Log("автотюн: " + (keep ? "остался выбранный режим " : "возвращён режим ") + ModeLog(mode) + (p != null ? ", пресет «" + p.Name + "»" : "") + (err != null ? " — " + err : ""));
            Post(() => { LastError = err; });
        }

        // makes the preset active in «Свой» and writes it; null or what went wrong (any thread)
        string ApplyNow(PowerPreset copy)
        {
            {
                string err = null;
                try
                {
                    // the mode is set here and its preset written right below: ModeNow must not do it a second time
                    if (FwMode.Get() != Lenovo.Custom) { FwMode.Set(Lenovo.Custom); Thread.Sleep(500); lock (modeGate) lastMode = Lenovo.Custom; }
                    if (FwMode.Asus) err = WriteAsus(copy);
                    else
                    {
                        Write(copy);
                        int got = Lenovo.GetFeature(Lenovo.CpuLong);
                        if (got != copy.CpuLong) err = "прошивка вернула " + got + " W вместо " + copy.CpuLong;
                    }
                    Store.Log("питание: пресет «" + copy.Name + "» " + (err ?? "ok"));
                    if (err == null) { WantCurve(copy.Curve); WantGpu(copy.GpuPreset); }
                }
                catch (Exception ex) { err = ex.Message; Store.Log("питание: " + err); }
                return err;
            }
        }

        // ---------- power mode changes (Fn+Q, the home page, other programs) ----------

        System.Threading.Timer poll;

        public void Start()
        {
            if (FwMode.Asus)
            {
                // 28.11: ASUS sends no event this app listens to for its modes: the mode is looked at every 2 s (a mode set
                // by ASUS's own program is taken over in FwMode.Get)
                poll = new System.Threading.Timer(_ => OnMode(), null, 2000, 2000);
                Task.Run(() => OnMode());
                return;
            }
            try
            {
                watcher = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new WqlEventQuery("SELECT * FROM LENOVO_GAMEZONE_SMART_FAN_MODE_EVENT"));
                watcher.EventArrived += (s, e) => Task.Run(() => OnMode());
                watcher.Start();
            }
            catch (Exception ex) { Store.Log("событие режима: " + ex.Message); }
            Task.Run(() => OnMode());
        }

        int lastMode = -1;
        public int Mode { get { return lastMode; } }
        readonly object modeGate = new object();

        // 16.11: the firmware raises its event for Fn+Q, but not when a program sets the mode (LLT, too, tells its own
        // listener by hand): a mode picked on «Главная» changed the mode and nothing else, so its plan, curve and
        // graphics card preset were not applied (the card kept the custom mode's preset in «Тихий»). Whoever sets the
        // mode in this app calls this; no notification is shown, the button itself was just pressed.
        public void Notify() { Task.Run(() => OnMode(false)); }

        void OnMode(bool announce = true)
        {
            try
            {
                Thread.Sleep(300);
                lock (modeGate) ModeNow(announce); // the event and Notify may come together: one of them does the work
            }
            catch (Exception ex) { Store.Log("смена режима: " + ex.Message); }
        }

        // 21.11 (the user's wish): the firmware's Fn+Q goes round Тихий → Баланс → Макс (→ Экстремальный) and back, «Свой»
        // is not in it (six presses at 00:38 never reached it). Where this is on, the step from the last mode back to
        // «Тихий» becomes «Свой» instead: Тихий → Баланс → Макс → Свой → Тихий. Only for the firmware's own event (Fn+Q):
        // a mode set by a program, this one's home page included, raises none, and Notify passes announce = false.
        public static Func<bool> FnQCustom = () => false;

        // 04.12: the user's limits into a preset made by FillTune: within what the firmware accepts, never above the
        // factory «Макс» that FillTune put there, in the firmware's order (long ≤ short ≤ peak), ЦП+ГП not above long
        public static void ApplyOwn(PowerPreset t, int[] own)
        {
            Func<int, int[], int, int> fit = (v, range, top) => Math.Min(top, range == null ? v : Math.Max(range[0], Math.Min(range[1], v)));
            int lng = fit(own[0], Limits.CpuLong, t.CpuLong), sh = fit(own[1], Limits.CpuShort, t.CpuShort), pk = fit(own[2], Limits.CpuPeak, t.CpuPeak);
            sh = Math.Max(sh, lng); pk = Math.Max(pk, sh);
            t.CpuLong = lng; t.CpuShort = sh; t.CpuPeak = pk; t.CpuCross = Math.Min(t.CpuCross, lng);
        }

        static string TuneLimits(PowerPreset p) { return p.CpuLong + " / " + p.CpuShort + " / " + p.CpuPeak + " W, ЦП+ГП " + p.CpuCross + " W, ЦП " + p.CpuTemp + " °C, ГП " + p.GpuTemp + " °C, TGP " + p.GpuTgp + " W, вентиляторы " + (p.FanMax ? "на максимум" : p.FanCurveOn ? "своя кривая" : "прошивки") + ", кривая «" + (string.IsNullOrEmpty(p.Curve) ? "не менять" : p.Curve) + "», видеокарта «" + (string.IsNullOrEmpty(p.GpuPreset) ? "не менять" : p.GpuPreset) + "»"; }
        static string ModeLog(int m) { return m == Lenovo.Quiet ? "«Тихий»" : m == Lenovo.Balance ? "«Баланс»" : m == Lenovo.Performance ? "«Макс»" : m == Lenovo.Extreme ? "«Экстрим»" : m == Lenovo.Custom ? "«Свой»" : m.ToString(); }

        void ModeNow(bool announce)
        {
            {
                int m = FwMode.Get();
                if (m == lastMode) return;
                if (announce && lastMode != -1) Store.Log((FwMode.Asus ? "режим: " : "Fn+Q: прошивка ") + ModeLog(lastMode) + " → " + ModeLog(m));
                // 23.11 (the user: «кнопкой Fn+Q режим тихий не применяется»): from «Свой» the firmware's next step is not «Тихий»
                // (the log of 16:39: three presses from «Свой» to «Свой», Тихий never reached), so the circle closes here too:
                // the press after «Свой» gives «Тихий», whatever the firmware picked (it goes to «Баланс»). 23.11 later (the user):
                // also with «Fn+Q включает «Свой»» off — that switch only decides whether «Свой» is in the circle
                if (Hw.GameZone && announce && lastMode == Lenovo.Custom && m != Lenovo.Quiet && m != Lenovo.Custom)
                {
                    try
                    {
                        Lenovo.SetPowerMode(Lenovo.Quiet);
                        Thread.Sleep(150);
                        int now = Lenovo.GetPowerMode();
                        if (now == Lenovo.Quiet) { Store.Log("Fn+Q: «Тихий» после «Своего» вместо " + ModeLog(m)); m = now; }
                        else Store.Log("Fn+Q: «Тихий» не встал, режим " + now);
                    }
                    catch (Exception ex) { Store.Log("Fn+Q: «Тихий» не включился: " + ex.Message); }
                }
                else if (Hw.GameZone && announce && m == Lenovo.Quiet && (lastMode == Lenovo.Performance || lastMode == Lenovo.Extreme) && FnQCustom())
                {
                    try
                    {
                        Lenovo.SetPowerMode(Lenovo.Custom);
                        Thread.Sleep(150);
                        int now = Lenovo.GetPowerMode();
                        if (now == Lenovo.Custom) { m = now; Store.Log("Fn+Q: «Свой» вместо «Тихого» (круг через «Свой»)"); }
                        else Store.Log("Fn+Q: «Свой» не встал, режим " + now);
                    }
                    catch (Exception ex) { Store.Log("Fn+Q: «Свой» не включился: " + ex.Message); }
                }
                bool first = lastMode == -1;
                lastMode = m;
                if (!first && announce) { var h = ModeChanged; if (h != null) ui.Post(_ => h(m), null); }
                if (m == Lenovo.Custom)
                {
                    var p = Active;
                    if (p != null && !(first && Safety.SafeStart)) { Write(p.Clone()); Store.Log("режим «Свой»: пресет «" + p.Name + "»"); WantCurve(p.Curve, first); WantGpu(p.GpuPreset, first); } // safe start: not at the start itself
                }
                else
                {
                    var plan = m == Lenovo.Quiet ? Data.PlanQuiet : m == Lenovo.Balance ? Data.PlanBalance : m == Lenovo.Performance ? Data.PlanPerformance : m == Lenovo.Extreme ? Data.PlanExtreme : "";
                    Guid g;
                    if (Guid.TryParse(plan, out g)) WinPower.SetActive(g);
                    WantCurve(ModeCurve(m), first); WantGpu(ModeGpu(m), first);
                }
                Post(() => { });
            }
        }

        // ---------- LLT: it writes the same settings ----------

        public static bool LltRunning { get { return Process.GetProcessesByName("Lenovo Legion Toolkit").Length > 0; } }

        public void Dispose() { if (poll != null) poll.Dispose(); if (watcher != null) try { watcher.Stop(); watcher.Dispose(); } catch { } }
    }
}
