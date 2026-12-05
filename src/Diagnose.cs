using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace RedTune
{
    // 05.12 (the user: «додумай какую диагностику ты бы сделал … чтобы найти причины не прохода автотюна … собрать и отправить
    // на гит»). Denisjx's 83RV stops the auto-tune at the factory-curve check: Prime95 errors 4-16 s into the all-core bursts
    // with every core at 0, at 120 W as at 174 W, and his reports can't tell why: the black box has no temperature, power or
    // current, and Prime95's own words are not kept. The same check on our 83LT with his TDC (125 A) passed (exp\tdc125.txt).
    //
    // One press, about 9 minutes, every core at 0 the whole time (the curve is never made deeper), then the report goes to
    // the author by itself (Report.Send, kind «diag»). In the conditions of the auto-tune («Свой» + «00 Тюнинг», the user's own
    // limits when the page has them, Windows' clock cap lifted, Red Tune locked as in a run, Fn+Q stops it). Seven tests, each
    // the auto-tune's check (idle 5 s, bursts 30 s = 6 s load + 4 s rest, all-core 40 s), each stopping at its first error,
    // one thing changed in each against the first:
    //   1 as the auto-tune                     2 the Prime95 copies one by one, 50 ms apart, chiplets in turn
    //   3 Red Tune's own load instead of Prime95  4 the fans at full speed
    //   5 the power at 70 / 80 / 90 W          6 the TDC limit lower (115 A, or 10 A under this laptop's own)
    //   7 the EDC limit lower (140 A, or 20 A under this laptop's own)
    // Between tests the processor cools to about the temperature it had at the start, so the tests begin alike.
    // Limits are only ever lowered (the fans are the one thing raised); all of it goes back at the end, and the firmware
    // puts TDC / EDC back itself on a reboot or a change of mode.
    //
    // Written to Red Tune's folder as it goes, through to the disk at once, so a reset leaves them whole up to the last line:
    //   diag.txt            the snapshot, each test's result (the second of the error, the core, Prime95's own words, the
    //                       exit code, WHEA), the telemetry of the 5 s before an error, the summary
    //   diag-telemetry.txt  every 0.5 s: each core's clock / voltage / busy share, power (STAPM, fast, slow), TDC and EDC
    //                       current, temperatures (Tctl, the table's, the laptop's CPU and GPU), fans, battery, GPU power
    // Both are .txt, so «Отправить отчёт» (Diag.LogsZip) takes them too. diag-run.flag: the test under way; found at the next
    // start it means a reset in the diagnosis (AfterStart: logged, the tuning mode is left, the report is sent).
    static class Diagnose
    {
        public static volatile bool Running;
        public static string Now = "";          // the status line for the pages
        public static string LastResult = "";   // after the end: sent / not sent, the report's number
        public static event Action Changed;     // from the diagnosis thread: the pages marshal it
        public static Action Enter, Leave;      // MainForm: PowerService.EnsureTuningPlan + EnterTuning / LeaveTuning
        public static Func<int[]> ActiveValues; // MainForm: the active curve, written back at the end
        public const int Minutes = 9;

        static readonly string TxtPath = Path.Combine(Store.DataDir, "diag.txt");
        static readonly string TelPath = Path.Combine(Store.DataDir, "diag-telemetry.txt");
        static readonly string FlagPath = Path.Combine(Store.DataDir, "diag-run.flag");
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static CancellationTokenSource cts;
        static Thread thread;
        static volatile string stopWhy;
        static volatile bool sampling; // the 0.5 s samples run from the first test's start to the end of the last

        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

        public static bool Interrupted { get { return File.Exists(FlagPath); } } // a reset came during a diagnosis (before AfterStart)

        static void Post(string now) { Now = now; var h = Changed; if (h != null) try { h(); } catch { } }

        public static bool Can(out string why)
        {
            why = !Hw.Curve ? "кривая ядер на этом процессоре не поддерживается" : CoreCurve.WhyNot();
            return why == null;
        }

        public static void Start(Settings s)
        {
            if (Running) return;
            Running = true; stopWhy = null; LastResult = "";
            cts = new CancellationTokenSource();
            var token = cts.Token;
            thread = new Thread(() => Run(s, token)) { IsBackground = true, Name = "diagnose" };
            thread.Start();
        }

        // why: the reason, for the report («остановлено кнопкой», «режим питания изменён»)
        public static void Stop(string why)
        {
            if (!Running) return;
            stopWhy = why;
            if (cts != null) cts.Cancel();
        }

        // ---------- the files ----------

        static void Append(string path, string text)
        {
            var b = Encoding.UTF8.GetBytes(text);
            using (var f = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough)) { f.Write(b, 0, b.Length); f.Flush(true); }
        }
        static void Txt(string line) { try { Append(TxtPath, line + "\r\n"); } catch { } }

        // ---------- telemetry ----------

        sealed class Row
        {
            public double T; public int Test; public string Phase;
            public float[] Ghz, Volt, Busy;
            public float Stapm = float.NaN, Fast = float.NaN, Slow = float.NaN, Tdc = float.NaN, Edc = float.NaN, Thm = float.NaN;
            public int Tctl = -1, EcCpu = -1, EcGpu = -1; public int[] Fans; public int BattMw = int.MinValue; public string Ac = "";
            public double GpuW = double.NaN;
        }

        static uint[] fanIds = new uint[0];
        static int ecCpu = -1, ecGpu = -1, battMw = int.MinValue; static string ac = ""; static int[] fans = new int[0]; static double gpuW = double.NaN;
        static DateTime nextEc, nextSlow;
        static readonly List<Row> recent = new List<Row>(); // the last 5 s, for the lines before an error
        static Stopwatch clock;
        static int testNo; static string phase = "";

        static void Sensors(bool force)
        {
            var now = DateTime.Now;
            if (force || now >= nextEc)
            {
                nextEc = now.AddSeconds(1);
                if (Hw.ModePower && !FwMode.Asus)
                {
                    try { ecCpu = Lenovo.GetFeature(Lenovo.CpuTemp); } catch { ecCpu = -1; }
                    try { ecGpu = Lenovo.GetFeature(Lenovo.GpuTemp); } catch { ecGpu = -1; }
                    var f = new int[fanIds.Length];
                    for (int i = 0; i < fanIds.Length; i++) { try { f[i] = Lenovo.GetFeature(fanIds[i]); } catch { f[i] = -1; } }
                    fans = f;
                }
            }
            if (force || now >= nextSlow)
            {
                nextSlow = now.AddSeconds(2);
                try
                {
                    using (var q = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT PowerOnline, Charging, Discharging, ChargeRate, DischargeRate FROM BatteryStatus"))
                        foreach (System.Management.ManagementObject o in q.Get())
                            using (o)
                            {
                                bool online = o["PowerOnline"] is bool && (bool)o["PowerOnline"];
                                int ch = Convert.ToInt32(o["ChargeRate"] ?? 0), dis = Convert.ToInt32(o["DischargeRate"] ?? 0);
                                battMw = dis > 0 ? -dis : ch;
                                ac = online ? "сеть" : "батарея";
                                break;
                            }
                }
                catch { }
                try { var g = new GpuInfo(); Nvml.Read(g); gpuW = g.Ok ? g.PowerW : double.NaN; } catch { gpuW = double.NaN; }
            }
        }

        // the laptop's sensors (WMI: fans, its temperatures, the battery; NVML) take 50-300 ms a call: read on their own thread,
        // so the 0.5 s samples of the processor's table keep their pace (the first run on 83LT: one sample in 1.5 s)
        static void SensorLoop()
        {
            while (Running)
            {
                try { Sensors(false); } catch { }
                Thread.Sleep(250);
            }
        }

        // the samples on their own thread, on a 0.5 s grid: the second run on 83LT, sampled from the test's own loop, had gaps
        // of up to 5 s while 16 Prime95 copies were being started — the very seconds an error at the load's start comes in
        static void SampleLoop()
        {
            double next = clock.Elapsed.TotalSeconds;
            while (Running && sampling)
            {
                try { Sample(); } catch { }
                next += 0.5;
                double wait = next - clock.Elapsed.TotalSeconds;
                if (wait < 0) next = clock.Elapsed.TotalSeconds; // fell behind (a slow table read): no burst to catch up
                else Thread.Sleep((int)(wait * 1000));
            }
        }

        static Row Sample()
        {
            var r = new Row { T = clock.Elapsed.TotalSeconds, Test = testNo, Phase = phase, Ghz = new float[Hw.CurveCores], Volt = new float[Hw.CurveCores], Busy = new float[Hw.CurveCores] };
            var t = CoreCurve.TableNow();
            if (t != null)
            {
                CoreCurve.Cores(t, r.Ghz, r.Volt, r.Busy);
                r.Stapm = t[1]; r.Fast = t[3]; r.Slow = t[5]; r.Thm = t[11];
                if (CoreCurve.TdcAt > 0) r.Tdc = t[CoreCurve.TdcAt];
                if (CoreCurve.EdcAt > 0) r.Edc = t[CoreCurve.EdcAt];
            }
            try { if (Tctl.Available) r.Tctl = Tctl.Read(); } catch { }
            r.EcCpu = ecCpu; r.EcGpu = ecGpu; r.Fans = fans; r.BattMw = battMw; r.Ac = ac; r.GpuW = gpuW;
            try { Append(TelPath, Line(r) + "\r\n"); } catch { }
            lock (recent) { recent.Add(r); recent.RemoveAll(x => x.T < r.T - 5.01); }
            return r;
        }

        static string F(float v, string f) { return float.IsNaN(v) ? "-" : v.ToString(f, Inv); }

        static string Header()
        {
            var sb = new StringBuilder("t\ttest\tphase\tpower_W(fast)\tstapm_W\tslow_W\tTDC_A\tEDC_A\ttctl_C\ttable_C\tec_cpu_C\tec_gpu_C\tfans_rpm\tbattery_mW\tpower_from\tgpu_W\tGHz_avg\tV_avg\tbusy_avg");
            for (int c = 0; c < Hw.CurveCores; c++) sb.Append("\tc" + c + "_GHz/V/%");
            return sb.ToString();
        }

        static string Line(Row r)
        {
            var sb = new StringBuilder();
            sb.Append(r.T.ToString("0.0", Inv)).Append('\t').Append(r.Test).Append('\t').Append(r.Phase).Append('\t')
              .Append(F(r.Fast, "0")).Append('\t').Append(F(r.Stapm, "0")).Append('\t').Append(F(r.Slow, "0")).Append('\t')
              .Append(F(r.Tdc, "0.0")).Append('\t').Append(F(r.Edc, "0.0")).Append('\t').Append(r.Tctl).Append('\t').Append(F(r.Thm, "0.0")).Append('\t')
              .Append(r.EcCpu).Append('\t').Append(r.EcGpu).Append('\t').Append(r.Fans == null ? "" : string.Join("/", r.Fans)).Append('\t')
              .Append(r.BattMw == int.MinValue ? "-" : r.BattMw.ToString(Inv)).Append('\t').Append(r.Ac).Append('\t')
              .Append(double.IsNaN(r.GpuW) ? "-" : r.GpuW.ToString("0.0", Inv)).Append('\t')
              .Append(r.Ghz.Average().ToString("0.00", Inv)).Append('\t').Append(r.Volt.Average().ToString("0.000", Inv)).Append('\t').Append(r.Busy.Average().ToString("0", Inv));
            for (int c = 0; c < r.Ghz.Length; c++) sb.Append('\t').Append(r.Ghz[c].ToString("0.00", Inv)).Append('/').Append(r.Volt[c].ToString("0.000", Inv)).Append('/').Append(r.Busy[c].ToString("0", Inv));
            return sb.ToString();
        }

        // ---------- the snapshot ----------

        static readonly string[] OtherTools =
        {
            "LenovoLegionToolkit", "Lenovo Legion Toolkit", "LegionZone", "LenovoVantage", "ryzenadj", "UXTU", "Universal x86 Tuning Utility", "AMD Ryzen Master", "RyzenMaster",
            "MSIAfterburner", "ThrottleStop", "HWiNFO64", "HWiNFO32", "ZenTimings", "ZenStates", "FanControl", "ArmouryCrate", "GHelper", "OmenCommandCenter", "ClockTuner", "CTR", "PBO2 tuner", "PBO2Tuner",
        };

        static void Snapshot(Settings s, StringBuilder sb)
        {
            sb.AppendLine("Ноутбук: " + Hw.Maker + " " + Hw.MachineType + " · " + Hw.Model + " · BIOS " + Hw.Bios + " · " + Hw.Cpu);
            sb.AppendLine("Red Tune " + Updater.Current + " · " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss", Inv));
            // power source
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT * FROM BatteryStatus"))
                    foreach (System.Management.ManagementObject o in q.Get())
                        using (o) sb.AppendLine("Питание: от сети " + o["PowerOnline"] + ", заряжается " + o["Charging"] + ", разряжается " + o["Discharging"] + ", заряд " + o["ChargeRate"] + " мВт, разряд " + o["DischargeRate"] + " мВт, в батарее " + o["RemainingCapacity"] + " мВт·ч");
            }
            catch (Exception ex) { sb.AppendLine("Питание: не читается (" + ex.Message + ")"); }
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT * FROM BatteryFullChargedCapacity"))
                    foreach (System.Management.ManagementObject o in q.Get()) using (o) sb.AppendLine("Батарея: полная ёмкость " + o["FullChargedCapacity"] + " мВт·ч");
            }
            catch { }
            // what the Lenovo firmware gives about the adapter, where it has such a class
            foreach (var cls in new[] { "LENOVO_GAMEZONE_DATA" })
                try
                {
                    using (var q = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT * FROM " + cls))
                        foreach (System.Management.ManagementObject o in q.Get())
                            using (o)
                            {
                                var m = o.ClassPath.ClassName;
                                foreach (System.Management.MethodData md in new System.Management.ManagementClass(@"root\WMI", m, null).Methods)
                                {
                                    if (md.Name.IndexOf("AC", StringComparison.Ordinal) < 0 && md.Name.IndexOf("Adapter", StringComparison.OrdinalIgnoreCase) < 0 && md.Name.IndexOf("Power", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                    if (!md.Name.StartsWith("Get", StringComparison.Ordinal) && !md.Name.StartsWith("Is", StringComparison.Ordinal)) continue;
                                    if (md.InParameters != null && md.InParameters.Properties.Count > 0) continue;
                                    try
                                    {
                                        var res = o.InvokeMethod(md.Name, null, null);
                                        var vals = new List<string>();
                                        if (res != null) foreach (System.Management.PropertyData p in res.Properties) if (p.Name != "ReturnValue" || res.Properties.Count == 1) vals.Add(p.Name + "=" + p.Value);
                                        sb.AppendLine("Прошивка: " + m + "." + md.Name + " → " + string.Join(", ", vals));
                                    }
                                    catch (Exception ex) { sb.AppendLine("Прошивка: " + m + "." + md.Name + " → ошибка " + ex.Message); }
                                }
                                break;
                            }
                }
                catch { }
            // limits: what the processor holds, and what Lenovo says
            var lim = Smu.Limits();
            var amps = CoreCurve.Amps();
            var t = CoreCurve.TableNow();
            sb.AppendLine("Процессор держит: STAPM / fast / slow " + (lim == null ? "-" : string.Join(" / ", lim)) + " W · TDC " + (amps == null ? "-" : amps.TdcLimit.ToString("0", Inv)) + " A · EDC " + (amps == null ? "-" : amps.EdcLimit.ToString("0", Inv)) + " A · предел температуры " + (t == null ? "-" : t[10].ToString("0", Inv)) + " °C");
            if (Hw.ModePower && !FwMode.Asus)
            {
                Func<uint, string> g = id => { try { return Lenovo.GetFeature(id).ToString(Inv); } catch { return "?"; } };
                sb.AppendLine("Lenovo («Свой»): долгий " + g(Lenovo.CpuLong) + " / краткий " + g(Lenovo.CpuShort) + " / пик " + g(Lenovo.CpuPeak) + " W · ЦП+ГП " + g(Lenovo.CpuCross) + " W · t ЦП " + g(Lenovo.CpuTempLimit) + " °C · вентиляторы на максимум " + g(Lenovo.FanFullSpeed) + " · режим " + FwMode.Get());
            }
            // the Windows plan
            try
            {
                var plan = WinPower.Active();
                uint v;
                Func<WinPower.Cpu, string> r = w => WinPower.ReadCpu(plan, w, false, out v) ? v.ToString(Inv) : "-";
                sb.AppendLine("План Windows " + plan + ": от сети мин. состояние " + r(WinPower.Cpu.MinState) + " %, потолок частоты " + r(WinPower.Cpu.FreqMax) + " МГц, буст " + r(WinPower.Cpu.Boost) + ", EPP " + r(WinPower.Cpu.Epp) + ", ядра без парковки " + r(WinPower.Cpu.MinCores) + " %");
            }
            catch (Exception ex) { sb.AppendLine("План Windows: " + ex.Message); }
            sb.AppendLine("Кривая сейчас: " + Store.Join(Smu.Read()));
            // Prime95
            try
            {
                var src = Load.P95Dir(s);
                if (src == null) sb.AppendLine("Prime95: не найден");
                else
                {
                    var exe = Path.Combine(src, "prime95.exe");
                    string ver = ""; try { ver = FileVersionInfo.GetVersionInfo(exe).FileVersion ?? ""; } catch { }
                    string sha;
                    using (var h = System.Security.Cryptography.SHA256.Create()) using (var f = File.OpenRead(exe)) sha = BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").Substring(0, 16);
                    sb.AppendLine("Prime95: " + src + " · версия " + ver + " · " + new FileInfo(exe).Length + " байт · sha256 " + sha + "… · файлов в папке " + Directory.GetFiles(src).Length);
                }
                var bad = new List<string>();
                var p95 = Path.Combine(Store.DataDir, "p95");
                if (Directory.Exists(p95))
                    foreach (var d in Directory.GetDirectories(p95))
                        try { foreach (var f in Directory.GetFiles(d)) using (File.OpenRead(f)) { } }
                        catch (Exception ex) { bad.Add(Path.GetFileName(d) + " (" + ex.Message + ")"); }
                sb.AppendLine("Копии Prime95: " + (bad.Count == 0 ? "все читаются" : "не читаются " + string.Join(", ", bad)));
            }
            catch (Exception ex) { sb.AppendLine("Prime95: " + ex.Message); }
            sb.AppendLine("Нагрузка автотюна: " + (Load.OwnLoad(s) ? "Red Tune Test" : "Prime95") + (Tuner.OwnLimits(s) != null ? " · пределы автотюна свои: " + string.Join(" / ", Tuner.OwnLimits(s)) + " W" : " · пределы автотюна как в «Макс»"));
            // other tuners, and what keeps the processor busy at rest
            try
            {
                var procs = Process.GetProcesses();
                var tools = procs.Where(p => OtherTools.Any(n => p.ProcessName.IndexOf(n.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) >= 0 || p.ProcessName.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)).Select(p => p.ProcessName).Distinct().ToList();
                sb.AppendLine("Другие программы настройки: " + (tools.Count == 0 ? "нет" : string.Join(", ", tools)));
                var t0 = new Dictionary<int, TimeSpan>();
                foreach (var p in procs) try { t0[p.Id] = p.TotalProcessorTime; } catch { }
                Thread.Sleep(3000);
                var busy = new List<Tuple<string, double>>();
                foreach (var p in Process.GetProcesses())
                    try { TimeSpan a; if (t0.TryGetValue(p.Id, out a)) busy.Add(Tuple.Create(p.ProcessName, (p.TotalProcessorTime - a).TotalMilliseconds / 3000.0 / Environment.ProcessorCount * 100)); } catch { }
                sb.AppendLine("Занимают процессор в простое: " + string.Join(", ", busy.Where(x => x.Item1 != "Idle").OrderByDescending(x => x.Item2).Take(6).Select(x => x.Item1 + " " + x.Item2.ToString("0.00", Inv) + " %")) + " (доля всего процессора)");
            }
            catch (Exception ex) { sb.AppendLine("Процессы: " + ex.Message); }
            // WHEA and disk errors of the last week
            try
            {
                var whea = Load.WheaHits(DateTime.Now.AddDays(-7));
                sb.AppendLine("WHEA за 7 дней: " + whea.Count + (whea.Count > 0 ? " · последние: " + string.Join("; ", whea.OrderByDescending(h => h.When).Take(5).Select(h => h.When.ToString("dd.MM HH:mm", Inv) + " " + (h.Core >= 0 ? Hw.CoreName(h.Core) : "-") + " " + h.Text)) : ""));
            }
            catch (Exception ex) { sb.AppendLine("WHEA: " + ex.Message); }
            try
            {
                int n = 0; var last = new List<string>();
                var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName,
                    "*[System[(Provider[@Name='Ntfs'] or Provider[@Name='disk'] or Provider[@Name='Microsoft-Windows-Ntfs']) and (Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= 604800000]]]");
                using (var rd = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                    for (var e = rd.ReadEvent(); e != null; e = rd.ReadEvent())
                        using (e) { n++; if (last.Count < 3) last.Add((e.TimeCreated ?? DateTime.MinValue).ToString("dd.MM HH:mm", Inv) + " " + e.ProviderName + " " + e.Id); }
                sb.AppendLine("Ошибки диска (NTFS / disk) за 7 дней: " + n + (last.Count > 0 ? " · " + string.Join("; ", last) : ""));
            }
            catch (Exception ex) { sb.AppendLine("Ошибки диска: " + ex.Message); }
            if (t != null) sb.AppendLine("Таблица телеметрии (" + t.Length + " чисел): " + string.Join(" ", t.Select(x => x.ToString("0.###", Inv))));
        }

        // ---------- the tests ----------

        sealed class Test
        {
            public string Code, Name; public Func<Load.IHeavy> Load; public Action Setup, Undo; public string Skip;
            public bool Paused;   // Б1: one load for the whole test, the pauses stop the copies instead of killing them
            public string Result = "не запускался"; public bool Ran, Failed;
        }

        static Load.IHeavy current;

        // waits until <end>, checking the load; the failure, or null (the samples run on their own thread)
        static string Hold(double end, Load.IHeavy p, CancellationToken stop)
        {
            while (clock.Elapsed.TotalSeconds < end)
            {
                if (stop.IsCancellationRequested) return null;
                if (p != null)
                {
                    var f = p.Failed();
                    if (f.Count > 0)
                    {
                        var closed = p.Closed ?? new List<int>();
                        var p95 = p as Load.P95Run; var one = p as Load.P95One;
                        return string.Join("; ", f.Select(c => (c >= 0 ? Hw.CoreName(c) : "ядро не названо") + (closed.Contains(c)
                            ? ": закрылась сама" + (p.Codes != null && p.Codes.ContainsKey(c) ? Load.ExitWords(p.Codes[c]) : "")
                            : ": ошибка счёта" + (p95 != null ? " — " + p95.Results(c) : one != null ? " — " + one.Results() : ""))));
                    }
                }
                Thread.Sleep(100);
            }
            return null;
        }

        // 05.12 evening: the times from Denisjx's runs — his errors came 2-9 s after a load started, in the first or the second
        // burst, once 8 s into the steady load after the bursts had passed, never later than 16 s into the check. So: idle 3 s,
        // three bursts (6 s load, 4 s rest: three load starts where he failed at the first or second), 15 s steady (he failed
        // at 8). Stops at the first error.
        public const int BurstCount = 3, BurstOn = 6, BurstOff = 4, SteadySec = 15, IdleSec = 3;
        static string Check(Test t, CancellationToken stop, out string where)
        {
            double t0 = clock.Elapsed.TotalSeconds;
            where = "простой"; phase = "простой";
            var r = Hold(t0 + IdleSec, null, stop);
            if (r != null || stop.IsCancellationRequested) return r;
            Load.IHeavy kept = null;
            try
            {
                for (int k = 0; k < BurstCount && !stop.IsCancellationRequested; k++)
                {
                    where = "рывок " + (k + 1); phase = "рывок " + (k + 1) + ": нагрузка";
                    if (t.Paused)
                    {
                        if (kept == null) kept = t.Load(); else ((Load.P95Run)kept).Hold(false);
                        current = kept; r = Hold(clock.Elapsed.TotalSeconds + BurstOn, kept, stop);
                        if (r != null || stop.IsCancellationRequested) return r;
                        ((Load.P95Run)kept).Hold(true);
                    }
                    else
                    {
                        using (var p = t.Load()) { current = p; r = Hold(clock.Elapsed.TotalSeconds + BurstOn, p, stop); current = null; }
                        RedTune.Load.StopAll();
                        if (r != null || stop.IsCancellationRequested) return r;
                    }
                    phase = "рывок " + (k + 1) + ": пауза";
                    r = Hold(clock.Elapsed.TotalSeconds + BurstOff, t.Paused ? kept : null, stop);
                    if (r != null || stop.IsCancellationRequested) return r;
                }
                where = "ровная нагрузка"; phase = "ровная нагрузка";
                if (t.Paused) { ((Load.P95Run)kept).Hold(false); current = kept; return Hold(clock.Elapsed.TotalSeconds + SteadySec, kept, stop); }
                using (var p = t.Load()) { current = p; r = Hold(clock.Elapsed.TotalSeconds + SteadySec, p, stop); current = null; }
                return r;
            }
            finally { current = null; if (kept != null) kept.Dispose(); RedTune.Load.StopAll(); }
        }

        static int[] Order() // 0, 8, 1, 9, …: the chiplets in turn
        {
            int per = Hw.PerChip > 0 ? Hw.PerChip : Hw.CurveCores;
            return Enumerable.Range(0, Hw.CurveCores).OrderBy(c => c % per).ThenBy(c => c / per).ToArray();
        }

        static void Run(Settings s, CancellationToken stop)
        {
            SetThreadExecutionState(0x80000001);
            var all = Enumerable.Range(0, Hw.CurveCores).ToArray();
            int[] lenovoBase = null; float tdcBase = 0, edcBase = 0; bool tdcSet = false, edcSet = false, fansSet = false, wattsSet = false, planSet = false, modeLeft = false;
            Guid prevPlan = Guid.Empty, tunePlan = Guid.Empty;
            bool lenovo = Hw.ModePower && !FwMode.Asus;
            var tests = new List<Test>();
            int done = 0; string end = null;
            try
            {
                try { File.Delete(TxtPath); } catch { }
                try { File.Delete(TelPath); } catch { }
                File.WriteAllText(FlagPath, "снимок");
                Store.Log("диагностика: начата");
                Post("Диагностика: снимок перед нагрузкой…");
                TuneLock.Set(true);
                try { prevPlan = WinPower.Active(); } catch { }
                if (Enter != null) try { Enter(); } catch (Exception ex) { Store.Log("диагностика: «" + PowerService.TuneName + "» не включился: " + ex.Message); }
                try { CoreCurve.CapBegin(); CoreCurve.CapSet(0); } catch (Exception ex) { Store.Log("диагностика: потолок частоты Windows не снят: " + ex.Message); }
                Thread.Sleep(2000);
                try { tunePlan = WinPower.Active(); } catch { }

                // the fans the firmware answers for
                if (lenovo)
                {
                    var ids = new List<uint>();
                    for (uint id = 1; id <= 4; id++) { int v = int.MinValue; try { v = Lenovo.GetFeature(0x04030000u + id); } catch { } if (v != int.MinValue && v >= 0) ids.Add(0x04030000u + id); }
                    fanIds = ids.ToArray();
                }
                var snap = new StringBuilder();
                snap.AppendLine("=== Red Tune: диагностика автотюна");
                Snapshot(s, snap);
                Txt(snap.ToString().TrimEnd());
                clock = Stopwatch.StartNew();
                Sensors(true);
                new Thread(SensorLoop) { IsBackground = true, Name = "diagnose-sensors" }.Start();
                Append(TelPath, Header() + "\r\n");
                sampling = true;
                new Thread(SampleLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "diagnose-samples" }.Start();

                var a = CoreCurve.Amps();
                tdcBase = a != null ? a.TdcLimit : 0; edcBase = a != null ? a.EdcLimit : 0;
                if (lenovo) try { lenovoBase = new[] { Lenovo.GetFeature(Lenovo.CpuLong), Lenovo.GetFeature(Lenovo.CpuShort), Lenovo.GetFeature(Lenovo.CpuPeak) }; } catch { lenovoBase = null; }
                var can = Smu.Can();
                bool p95 = Load.P95Dir(s) != null;
                string noP95 = p95 ? null : "Prime95 не найден";
                int tdcTest = tdcBase > 115.5f ? 115 : (int)Math.Round(tdcBase) - 10, edcTest = edcBase > 140.5f ? 140 : (int)Math.Round(edcBase) - 20;
                // А1 is the auto-tune's load as it is: 16 Prime95 copies at once, each pinned to its core, both threads, AVX2 + FMA3
                // without AVX-512, sizes 36-248K, killed and started again for every burst. Every other test changes ONE thing.
                Func<Load.IHeavy> a1 = () => new Load.P95Run(s, all, true);
                var zero = new int[Hw.CurveCores];
                Txt("Тесты: каждый — простой " + IdleSec + " с, " + BurstCount + " рывка по " + BurstOn + " с нагрузки и " + BurstOff + " с паузы, ровная нагрузка " + SteadySec + " с; все ядра на 0; до первой ошибки. А1 — нагрузка автотюна как есть: 16 копий Prime95 разом, каждая на своём ядре, 2 потока, AVX2 + FMA3 без AVX-512, FFT 36–248K, в каждом рывке копии запускаются заново. В остальных тестах изменено одно");
                tests.Add(new Test { Code = "А1", Name = "как в автотюне", Load = a1, Skip = noP95 });
                tests.Add(new Test { Code = "А2", Name = "Prime95 одной программой на все ядра, настройки по умолчанию", Load = () => new Load.P95One(s), Skip = noP95 });
                tests.Add(new Test { Code = "Б1", Name = "копии на паузе вместо перезапуска", Load = a1, Paused = true, Skip = noP95 });
                tests.Add(new Test { Code = "Б2", Name = "копии без привязки к ядрам", Load = () => new Load.P95Run(s, all, true, false, false, 0, false), Skip = noP95 });
                tests.Add(new Test { Code = "Б3", Name = "1 поток на ядро", Load = () => new Load.P95Run(s, all, true, false, true), Skip = noP95 });
                tests.Add(new Test { Code = "Б4", Name = "без AVX (SSE)", Load = () => new Load.P95Run(s, all, false, false, false, 0, true, 36, 248), Skip = noP95 });
                tests.Add(new Test { Code = "Б5", Name = "с AVX-512", Load = () => new Load.P95Run(s, all, true, true), Skip = noP95 });
                tests.Add(new Test { Code = "Б6", Name = "большие FFT 448K–4096K", Load = () => new Load.P95Run(s, all, true, false, false, 0, true, 448, 4096), Skip = noP95 });
                tests.Add(new Test { Code = "Б7", Name = "копии Prime95 по одной, через 50 мс, чиплеты по очереди", Load = () => new Load.P95Run(s, Order(), true, false, false, 50), Skip = noP95 });
                tests.Add(new Test { Code = "Б8", Name = "нагрузка Red Tune Test вместо Prime95", Load = () => new Stress.Run(all, true), Skip = Stress.Available ? null : "Red Tune Test здесь не работает (нет AVX2)" });
                tests.Add(new Test
                {
                    Code = "У1", Name = "обычный план Windows вместо «Тюнинг»", Load = a1,
                    Skip = noP95 ?? (prevPlan == Guid.Empty || tunePlan == Guid.Empty ? "план не читается" : prevPlan == tunePlan ? "обычный план и есть «Тюнинг»" : null),
                    Setup = () => { planSet = true; WinPower.SetActive(prevPlan); Thread.Sleep(1500); Txt("  план: " + WinPower.Active()); },
                    Undo = () => { WinPower.SetActive(tunePlan); planSet = false; Thread.Sleep(1000); },
                });
                tests.Add(new Test
                {
                    Code = "У2", Name = "обычный режим и пресет вместо «00 Тюнинг»", Load = a1, Skip = noP95 ?? (lenovo && Leave != null && Enter != null ? null : "режимы тут не переключаются"),
                    // what stood before the diagnosis comes back (the lock keeps its curve and card off: the cores stay at 0), then «00 Тюнинг» again
                    Setup = () => { modeLeft = true; Leave(); Thread.Sleep(2500); Smu.Write(zero); Thread.Sleep(1000); Txt("  режим " + FwMode.Get() + " · план " + WinPower.Active()); },
                    Undo = () => { Enter(); modeLeft = false; Thread.Sleep(1500); try { CoreCurve.CapSet(0); } catch { } Smu.Write(zero); Thread.Sleep(1000); },
                });
                tests.Add(new Test
                {
                    Code = "Н1", Name = "вентиляторы на максимуме", Load = a1, Skip = noP95 ?? (lenovo ? null : "не Lenovo"),
                    Setup = () => { Lenovo.SetFeature(Lenovo.FanFullSpeed, 1); fansSet = true; Thread.Sleep(5000); },
                    Undo = () => { Lenovo.SetFeature(Lenovo.FanFullSpeed, 0); fansSet = false; },
                });
                tests.Add(new Test
                {
                    Code = "Н2", Name = "мощность 70 / 80 / 90 W", Load = a1, Skip = noP95 ?? (lenovo && lenovoBase != null ? null : "пределы мощности тут не пишутся"),
                    Setup = () => { wattsSet = true; Lenovo.SetFeature(Lenovo.CpuLong, 70); Lenovo.SetFeature(Lenovo.CpuShort, 80); Lenovo.SetFeature(Lenovo.CpuPeak, 90); Thread.Sleep(1500); },
                    Undo = () => { Lenovo.SetFeature(Lenovo.CpuPeak, lenovoBase[2]); Lenovo.SetFeature(Lenovo.CpuShort, lenovoBase[1]); Lenovo.SetFeature(Lenovo.CpuLong, lenovoBase[0]); wattsSet = false; Thread.Sleep(1500); },
                });
                tests.Add(new Test
                {
                    Code = "Н3", Name = "TDC " + tdcTest + " A (свой " + tdcBase.ToString("0", Inv) + " A)", Load = a1, Skip = noP95 ?? (can[1] && tdcBase > 0 ? null : "TDC тут не пишется"),
                    Setup = () => { tdcSet = true; Txt("  TDC " + tdcTest + " A: " + Smu.SetLimit(1, tdcTest)); },
                    Undo = () => { Txt("  TDC назад " + tdcBase.ToString("0", Inv) + " A: " + Smu.SetLimit(1, (int)Math.Round(tdcBase))); tdcSet = false; },
                });
                tests.Add(new Test
                {
                    Code = "Н4", Name = "EDC " + edcTest + " A (свой " + edcBase.ToString("0", Inv) + " A)", Load = a1, Skip = noP95 ?? (can[2] && edcBase > 0 ? null : "EDC тут не пишется"),
                    Setup = () => { edcSet = true; Txt("  EDC " + edcTest + " A: " + Smu.SetLimit(2, edcTest)); },
                    Undo = () => { Txt("  EDC назад " + edcBase.ToString("0", Inv) + " A: " + Smu.SetLimit(2, (int)Math.Round(edcBase))); edcSet = false; },
                });
                tests.Add(new Test { Code = "А1", Name = "как в автотюне, ещё раз", Load = a1, Skip = noP95 });

                var got = Smu.Write(zero);
                Txt("Кривая на время диагностики: " + Store.Join(got));
                Thread.Sleep(3000);
                int idleTemp = -1; try { if (Tctl.Available) idleTemp = Tctl.Read(); } catch { }
                Txt("Температура в простое перед тестами: " + idleTemp + " °C");

                for (int i = 0; i < tests.Count && !stop.IsCancellationRequested; i++)
                {
                    var t = tests[i];
                    testNo = i + 1;
                    if (t.Skip != null) { t.Result = "пропущен: " + t.Skip; Txt("--- " + t.Code + ". " + t.Name + ": " + t.Result); continue; }
                    // every test starts about as warm as the first: down to the idle temperature + 8 °C, at least 20 s, at most 60 s
                    if (tests.Take(i).Any(x => x.Ran))
                    {
                        phase = "остывание";
                        double cEnd = clock.Elapsed.TotalSeconds + 60, cMin = clock.Elapsed.TotalSeconds + 20;
                        Post("Диагностика: остывание перед тестом " + t.Code + " (" + testNo + " из " + tests.Count + ")");
                        while (clock.Elapsed.TotalSeconds < cEnd && !stop.IsCancellationRequested)
                        {
                            Hold(clock.Elapsed.TotalSeconds + 2, null, stop);
                            int tc = -1; try { if (Tctl.Available) tc = Tctl.Read(); } catch { }
                            if (clock.Elapsed.TotalSeconds >= cMin && (idleTemp < 0 || tc < 0 || tc <= idleTemp + 8)) break;
                        }
                        if (stop.IsCancellationRequested) break;
                    }
                    File.WriteAllText(FlagPath, t.Code + ". " + t.Name);
                    Post("Диагностика: тест " + t.Code + " (" + testNo + " из " + tests.Count + ") — " + t.Name);
                    int tNow = -1; try { if (Tctl.Available) tNow = Tctl.Read(); } catch { }
                    Txt("--- " + t.Code + ". " + t.Name + " · " + DateTime.Now.ToString("HH:mm:ss", Inv) + " · " + tNow + " °C");
                    var wheaFrom = DateTime.Now;
                    string where = "", fail = null; double tStart = clock.Elapsed.TotalSeconds;
                    try
                    {
                        if (t.Setup != null) t.Setup();
                        var lim = Smu.Limits(); var am = CoreCurve.Amps();
                        Txt("  стоит: STAPM / fast / slow " + (lim == null ? "-" : string.Join(" / ", lim)) + " W · TDC " + (am == null ? "-" : am.TdcLimit.ToString("0", Inv)) + " A · EDC " + (am == null ? "-" : am.EdcLimit.ToString("0", Inv)) + " A");
                        tStart = clock.Elapsed.TotalSeconds;
                        fail = Check(t, stop, out where);
                    }
                    catch (Exception ex) { fail = "ошибка Red Tune, не процессора: " + ex.Message; Store.Log("диагностика: ошибка в тесте " + t.Code + ": " + ex); }
                    finally
                    {
                        Load.StopAll();
                        if (t.Undo != null) try { t.Undo(); } catch (Exception ex) { Txt("  возврат не удался: " + ex.Message); }
                    }
                    if (stop.IsCancellationRequested && fail == null) { t.Result = "прерван"; Txt("  прерван"); break; }
                    double at = clock.Elapsed.TotalSeconds - tStart;
                    List<Load.WheaHit> whea = null; try { whea = Load.WheaHits(wheaFrom); } catch { }
                    string wheaText = whea != null && whea.Count > 0 ? " · WHEA: " + string.Join("; ", whea.Select(h => (h.Core >= 0 ? Hw.CoreName(h.Core) : "-") + " " + h.Text)) : "";
                    t.Ran = true; t.Failed = fail != null || wheaText != "";
                    t.Result = fail == null ? "чисто" + wheaText : "ОШИБКА на +" + at.ToString("0.0", Inv) + " с (" + where + "): " + fail + wheaText;
                    done++;
                    Txt("  итог: " + t.Result);
                    List<Row> mine; lock (recent) mine = recent.ToList();
                    if (fail != null && mine.Count > 0)
                    {
                        Txt("  за 5 с до ошибки (t, фаза, W, TDC A, EDC A, Tctl °C, ГГц ср., В ср., загрузка %):");
                        foreach (var r in mine) Txt("    " + r.T.ToString("0.0", Inv) + "  " + r.Phase + "  " + F(r.Fast, "0") + " W  " + F(r.Tdc, "0.0") + " A  " + F(r.Edc, "0.0") + " A  " + r.Tctl + " °C  " + r.Ghz.Average().ToString("0.00", Inv) + " ГГц  " + r.Volt.Average().ToString("0.000", Inv) + " В  " + r.Busy.Average().ToString("0", Inv) + " %");
                    }
                    Store.Log("диагностика: тест " + t.Code + " (" + t.Name + "): " + t.Result);
                }
            }
            catch (Exception ex) { end = "ошибка Red Tune: " + ex.Message; Store.Log("диагностика: " + ex); }
            finally
            {
                sampling = false;
                Load.StopAll();
                try { if (fansSet) Lenovo.SetFeature(Lenovo.FanFullSpeed, 0); } catch { }
                try { if (wattsSet && lenovoBase != null) { Lenovo.SetFeature(Lenovo.CpuPeak, lenovoBase[2]); Lenovo.SetFeature(Lenovo.CpuShort, lenovoBase[1]); Lenovo.SetFeature(Lenovo.CpuLong, lenovoBase[0]); } } catch { }
                try { if (tdcSet && tdcBase > 0) Smu.SetLimit(1, (int)Math.Round(tdcBase)); } catch { }
                try { if (edcSet && edcBase > 0) Smu.SetLimit(2, (int)Math.Round(edcBase)); } catch { }
                try { if (planSet && tunePlan != Guid.Empty) WinPower.SetActive(tunePlan); } catch { }
                // У2 cut short: what stood is already back (Leave), so the final Leave below must not run on a «00 Тюнинг» it never left
                if (modeLeft) try { if (Enter != null) Enter(); } catch { }
                try { if (ActiveValues != null) Smu.Write(ActiveValues()); } catch (Exception ex) { Store.Quiet("диагностика: возврат кривой", ex); }
                TuneLock.Set(false);
                if (Leave != null) try { Leave(); } catch (Exception ex) { Store.Log("диагностика: прежний режим не вернулся: " + ex.Message); }
                try { CoreCurve.CapEnd(); } catch { }
                SetThreadExecutionState(0x80000000);
                try { File.Delete(FlagPath); } catch { }
                var amps = CoreCurve.Amps();
                Txt("=== Конец" + (stopWhy != null ? " (остановлено: " + stopWhy + ")" : end != null ? " (" + end + ")" : "") + " · " + DateTime.Now.ToString("HH:mm:ss", Inv) + " · кривая " + Store.Join(Smu.Read()) + " · TDC " + (amps == null ? "-" : amps.TdcLimit.ToString("0", Inv)) + " A, EDC " + (amps == null ? "-" : amps.EdcLimit.ToString("0", Inv)) + " A");
                Txt("Итог:");
                foreach (var t in tests) Txt("  " + t.Code + ". " + t.Name + " — " + t.Result);
                var ran = tests.Where(t => t.Ran).ToList();
                if (ran.Count > 0)
                {
                    Txt("Прошли: " + (ran.Any(t => !t.Failed) ? string.Join(", ", ran.Where(t => !t.Failed).Select(t => t.Code)) : "ни один"));
                    Txt("Не прошли: " + (ran.Any(t => t.Failed) ? string.Join(", ", ran.Where(t => t.Failed).Select(t => t.Code)) : "ни один"));
                    var refs = tests.Where(t => t.Code == "А1" && t.Ran).ToList();
                    Txt(refs.Count == 0 ? "А1 не прошёл до конца: сравнивать не с чем"
                        : refs.All(t => t.Failed) ? "А1 упал " + (refs.Count > 1 ? "оба раза" : "") + ": тест, который прошёл, указывает на причину"
                        : refs.All(t => !t.Failed) ? "А1 прошёл: ошибка в этот раз не повторилась, «прошёл» у остальных тестов ничего не значит"
                        : "А1 упал один раз из двух: ошибка нестабильна, одиночное «прошёл» мало что значит");
                }
                Store.Log("диагностика: окончена" + (stopWhy != null ? ", остановлена: " + stopWhy : ""));
            }
            // the report: sent by itself when at least one test ran
            if (done > 0) { Post("Диагностика окончена: собираю отчёт и отправляю автору…"); LastResult = SendNow(s); }
            else LastResult = stopWhy != null ? "Диагностика остановлена: " + stopWhy : end != null ? "Диагностика не прошла: " + end : "Диагностика остановлена до первого теста";
            Running = false;
            Post(LastResult);
        }

        // the archive with diag.txt and diag-telemetry.txt (they are .txt, Diag.LogsZip takes them) to the author
        static string SendNow(Settings s)
        {
            string zip = null, id = null, err = null, left = null;
            try
            {
                string full = null; try { full = Diag.Full(s); } catch { }
                zip = Diag.LogsZip(full, Path.Combine(Path.GetTempPath(), "RedTune-diag-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip"));
                id = Report.Send(File.ReadAllBytes(zip), "diag");
            }
            catch (Exception ex) { err = ex.Message; }
            if (id == null && zip != null) try { left = Diag.LogsPath(); File.Copy(zip, left, true); } catch { left = null; }
            if (zip != null) try { File.Delete(zip); } catch { }
            Store.Log(id != null ? "диагностика: отчёт отправлен автору: " + id : "диагностика: отчёт не отправился: " + err);
            if (id != null) return L.T("Диагностика окончена, отчёт отправлен автору. Номер отчёта: ") + id;
            return L.T("Диагностика окончена, но отчёт не отправился: ") + err + (left != null ? L.T(". Он лежит на рабочем столе, файл ") + Path.GetFileName(left) + L.T(" — его можно прислать автору") : "");
        }

        // at Red Tune's start: a flag left = a reset in the diagnosis. Logged, the tuning mode left (leave: PowerService.
        // LeaveTuning), the report sent a minute later (the network comes up after the sign-in)
        public static void AfterStart(Settings s, Action leave)
        {
            if (!File.Exists(FlagPath)) return;
            string at = ""; try { at = File.ReadAllText(FlagPath).Trim(); } catch { }
            try { File.Delete(FlagPath); } catch { }
            Store.Log("диагностика: перезагрузка во время диагностики (" + at + ")");
            Txt("=== Перезагрузка во время диагностики: " + at + (BlackBox.LastReport != null ? " · чёрный ящик: " + BlackBox.LastReport : ""));
            if (leave != null) try { leave(); } catch (Exception ex) { Store.Log("диагностика: прежний режим не вернулся после перезагрузки: " + ex.Message); }
            new Thread(() =>
            {
                Thread.Sleep(60000);
                LastResult = SendNow(s);
                Post(LastResult);
            }) { IsBackground = true, Name = "diagnose-send" }.Start();
        }
    }
}
