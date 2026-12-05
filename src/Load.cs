using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace RedTune
{
    // Test loads for the auto-tune, the same ones the 2026-11 tuning used:
    //  - the heavy load: Prime95, or the program's own test (Stress.cs) while it is on trial beside it (Load.Heavy)
    //  - Prime95: one instance per physical core on both its threads (AVX2 small FFT = most current, SSE large FFT = L3)
    //  - idle bursts: short loads after idle on one core (the transitions that crashed the laptop in light use)
    //  - storm: random bursts on many cores at once (a pile of browser tabs)
    static class Load
    {
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);
        [DllImport("kernel32.dll")] static extern bool IsProcessorFeaturePresent(uint feature);
        public static bool HasAvx512 { get { try { return IsProcessorFeaturePresent(41); } catch { return false; } } } // PF_AVX512F_INSTRUCTIONS_AVAILABLE
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

        // next to the program (tools\p95); otherwise the folder picked on the Components page (P95Path)
        public static readonly string[] P95Defaults = { Path.Combine(Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath), "tools", "p95"), Path.Combine(Store.DataDir, "prime95") }; // the second: an archive from Downloads unpacked (FindP95); not "p95", where the per-core copies live
        static readonly Regex P95Error = new Regex(@"FATAL ERROR|Hardware failure|ILLEGAL SUMOUT|SUM\(INPUTS\)|Rounding was|Possible hardware", RegexOptions.Compiled);

        public static string P95Dir(Settings s)
        {
            if (!string.IsNullOrEmpty(s.P95Path) && File.Exists(Path.Combine(s.P95Path, "prime95.exe"))) return s.P95Path;
            var dir = P95Defaults.FirstOrDefault(d => File.Exists(Path.Combine(d, "prime95.exe")));
            if (dir != null) return dir;
            try { return FindP95(); } catch (Exception ex) { Store.Log("Prime95: поиск в «Загрузках»: " + ex.Message); return null; }
        }

        // 28.11 (a 4PDA user: «прайм95 скачал по ссылке из проги», and the auto-tune still said «нет Prime95»): «Скачать»
        // only opens mersenne.org, the archive stays in Downloads. So Downloads and the desktop are looked at too: a folder
        // there with «p95» or «prime» in its name (and the folders inside it) that holds prime95.exe is used as it is; else
        // an archive p95*.zip lying there is unpacked once into %APPDATA%\RedTune\prime95 (one of P95Defaults). Nothing is saved
        // in the settings: the next look finds the same place.
        static string FindP95()
        {
            var roots = new List<string>();
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                {
                    var v = k == null ? null : k.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string;
                    if (!string.IsNullOrEmpty(v)) roots.Add(Environment.ExpandEnvironmentVariables(v));
                }
            }
            catch { }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            roots = roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Func<string, bool> named = n => n.IndexOf("p95", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("prime", StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (var root in roots)
                foreach (var d in Directory.EnumerateDirectories(root).Where(d => named(Path.GetFileName(d))))
                {
                    if (File.Exists(Path.Combine(d, "prime95.exe"))) return d;
                    foreach (var sub in Directory.EnumerateDirectories(d)) if (File.Exists(Path.Combine(sub, "prime95.exe"))) return sub;
                }
            foreach (var root in roots)
            {
                var zip = Directory.EnumerateFiles(root, "p95*.zip").OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
                if (zip == null) continue;
                var to = Path.Combine(Store.DataDir, "prime95");
                using (var a = System.IO.Compression.ZipFile.OpenRead(zip))
                {
                    var exe = a.Entries.FirstOrDefault(e => e.Name.Equals("prime95.exe", StringComparison.OrdinalIgnoreCase));
                    if (exe == null) continue;
                    string prefix = exe.FullName.Substring(0, exe.FullName.Length - exe.Name.Length); // the folder inside the archive, if any
                    Directory.CreateDirectory(to);
                    foreach (var e in a.Entries)
                    {
                        if (e.Name.Length == 0 || !e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                        var target = Path.GetFullPath(Path.Combine(to, e.FullName.Substring(prefix.Length)));
                        if (!target.StartsWith(Path.GetFullPath(to) + "\\", StringComparison.OrdinalIgnoreCase)) continue; // no way out of the folder
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        System.IO.Compression.ZipFileExtensions.ExtractToFile(e, target, true);
                    }
                }
                Store.Log("Prime95: архив " + zip + " распакован в " + to);
                if (File.Exists(Path.Combine(to, "prime95.exe"))) return to;
            }
            return null;
        }

        // ---------- the heavy load of the auto-tune: Prime95, or the program's own test (Stress) while it is on trial ----------

        public interface IHeavy : IDisposable
        {
            string Name { get; }
            List<int> Failed();     // the cores whose load reported a wrong result or died
            // 30.11: of the cores the last Failed() gave, those whose load closed without reporting a wrong result (the log
            // said «ошибка Prime95» for both, and Denisjx's run could not tell a weak core from a Prime95 that did not run)
            List<int> Closed { get; }
            // 30.11: the exit code of each core in Closed (Denisjx's WER records: c000001d, the core mis-executed a plain AVX
            // instruction) - written into the log line, so one log tells a core fault from a load that was closed
            Dictionary<int, int> Codes { get; }
        }

        // the exit code as the log shows it: hex, and plain words for the codes that say what happened
        public static string ExitWords(int code)
        {
            uint u = unchecked((uint)code);
            string words =
                u == 0xC000001D || u == 0xC0000096 ? "ядро не выполнило команду процессора" :
                u == 0xC0000005 ? "обращение к памяти не туда" :
                u == 0xC000008E || u == 0xC0000090 || u == 0xC0000091 || u == 0xC0000092 || u == 0xC0000093 ? "ошибка в вычислении с плавающей точкой" :
                u == 0xC0000017 || u == 0xC000012D ? "не хватило памяти" :
                u == 0xFFFFFFFF || u == 1 ? "процесс закрыт снаружи" : null;
            return " (код " + u.ToString("x8") + (words != null ? ": " + words : "") + ")";
        }

        // the own test is picked on the Components page and can run here; otherwise Prime95
        public static bool OwnLoad(Settings s) { return s.TuneLoad == "own" && Stress.Available; }

        public static IHeavy Heavy(Settings s, IEnumerable<int> cores, bool avx, bool avx512 = false, bool oneThread = false)
        {
            if (OwnLoad(s)) return new Stress.Run(cores, avx, avx512, oneThread);
            return new P95Run(s, cores, avx, avx512, oneThread);
        }

        // ---------- Prime95 ----------

        public class P95Run : IHeavy
        {
            readonly Dictionary<int, Process> procs = new Dictionary<int, Process>();
            readonly Dictionary<int, string> dirs = new Dictionary<int, string>();
            public string Name { get { return "Prime95"; } }

            // avx512: with AVX-512 (Zen 4 and later; another load on the core than AVX2). oneThread: one logical processor of
            // the core instead of both, so the core reaches its top boost clock (14.11, the long confirmation)
            // gapMs (05.12, Diagnose): the copies one by one, this many ms apart, in the order of cores (0 = all at once);
            // pin false: no affinity, Windows places the copies; fft: the transform sizes in K instead of the auto-tune's
            public P95Run(Settings s, IEnumerable<int> cores, bool avx, bool avx512 = false, bool oneThread = false, int gapMs = 0, bool pin = true, int fftFrom = 0, int fftTo = 0)
            {
                StopAll();
                bool first = true;
                // RT_P95_FFT=min-max (in K): another range of transform sizes than the two the auto-tune uses; RT_P95_SSE=1: no AVX
                // at all, whatever the caller asked for. For measurements of what in Prime95 finds a weak core (17.11).
                int fftMin = 0, fftMax = 0; var range = (Environment.GetEnvironmentVariable("RT_P95_FFT") ?? "").Split('-');
                if (range.Length == 2) { int.TryParse(range[0], out fftMin); int.TryParse(range[1], out fftMax); }
                if (fftFrom > 0 && fftTo > 0) { fftMin = fftFrom; fftMax = fftTo; }
                if (Environment.GetEnvironmentVariable("RT_P95_SSE") == "1") { avx = false; avx512 = false; }
                var src = P95Dir(s) ?? throw new Exception("Prime95 не найден: укажите его во вкладке «Компоненты»");
                foreach (var c in cores)
                {
                    // 02.12, dolphinarius's log: a hard reset during the tune left a file in p95\core11 corrupt («Файл или папка
                    // повреждены»), and every round that loaded that core died on it. A folder that can't be used is left
                    // alone (Windows' disk check deals with it) and the core gets another one: core11-1, core11-2, …
                    if (gapMs > 0 && !first) System.Threading.Thread.Sleep(gapMs);
                    first = false;
                    Process p = null; string dir = null; Exception last = null;
                    for (int k = 0; k < 4 && p == null; k++)
                    {
                        var d = Path.Combine(Store.DataDir, "p95", k == 0 ? "core" + c : "core" + c + "-" + k);
                        lock (BadDirs) if (BadDirs.Contains(d)) continue;
                        try { p = StartIn(d, src, c, avx, avx512, oneThread, fftMin, fftMax, pin); dir = d; }
                        catch (Exception ex)
                        {
                            last = ex; lock (BadDirs) BadDirs.Add(d);
                            Store.Log("Prime95: папка " + d + " не годится (" + ex.Message + "), беру другую");
                        }
                    }
                    if (p == null) throw last ?? new Exception("Prime95: нет годной папки для ядра " + c);
                    procs[c] = p; dirs[c] = dir;
                }
            }

            static readonly HashSet<string> BadDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // folders found unusable since the start

            // --p95-baddir-dry <empty folder> <out>: the data folder moved to <folder> (the real one is not touched); p95\core0
            // holds a prime95.exe of another size kept open without sharing, so it can be neither replaced nor deleted (as a
            // corrupt file can't). Prime95 for core 0 must start from p95\core0-1; it is closed at once.
            public static void BadDirDry(string folder, string outFile)
            {
                var sb = new System.Text.StringBuilder();
                var s = Store.LoadSettings(); // read only, from the real folder, before it is moved
                var src = P95Dir(s);
                Store.DataDir = folder;
                var bad = Path.Combine(folder, "p95", "core0");
                Directory.CreateDirectory(bad);
                var exe = Path.Combine(bad, "prime95.exe");
                File.WriteAllText(exe, "not prime95");
                using (var hold = new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    sb.AppendLine("src " + (src ?? "NOT FOUND"));
                    try
                    {
                        using (var run = new P95Run(s, new[] { 0 }, true))
                        {
                            var d = run.dirs[0];
                            bool alive = false; try { alive = !run.procs[0].HasExited; } catch { }
                            sb.AppendLine("dir " + d.Substring(folder.Length) + " · started " + alive);
                            sb.AppendLine(d.EndsWith("core0-1") && alive ? "OK" : "FAIL");
                        }
                    }
                    catch (Exception ex) { sb.AppendLine("FAIL " + ex.Message); }
                    StopAll();
                }
                File.WriteAllText(outFile, sb.ToString(), new System.Text.UTF8Encoding(true));
            }

            static Process StartIn(string dir, string src, int c, bool avx, bool avx512, bool oneThread, int fftMin, int fftMax, bool pin = true)
            {
                {
                    var exe = Path.Combine(dir, "prime95.exe");
                    if (!File.Exists(exe) || new FileInfo(exe).Length != new FileInfo(Path.Combine(src, "prime95.exe")).Length)
                    {
                        if (Directory.Exists(dir)) Directory.Delete(dir, true);
                        Directory.CreateDirectory(dir);
                        foreach (var f in Directory.GetFiles(src))
                        {
                            var n = Path.GetFileName(f).ToLowerInvariant();
                            if (n != "prime.txt" && n != "local.txt" && n != "results.txt") File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
                        }
                    }
                    foreach (var n in new[] { "results.txt", "local.txt" }) { var f = Path.Combine(dir, n); if (File.Exists(f)) File.Delete(f); }
                    File.WriteAllText(Path.Combine(dir, "prime.txt"), string.Join("\r\n", new[]
                    {
                        "CpuSupportsSSE=1", "CpuSupportsSSE2=1", "CpuSupportsAVX=" + (avx ? 1 : 0), "CpuSupportsAVX2=" + (avx && Environment.GetEnvironmentVariable("RT_P95_NOFMA") != "1" ? 1 : 0), "CpuSupportsFMA3=" + (avx && Environment.GetEnvironmentVariable("RT_P95_NOFMA") != "1" ? 1 : 0),
                        "CpuSupportsAVX512F=" + (avx512 ? 1 : 0), "NumWorkers=1", "NumCores=1", "CoresPerTest=1", "TortureHyperthreading=" + (oneThread ? 0 : 1), "TortureMem=0", "TortureTime=1",
                        "MinTortureFFT=" + (fftMin > 0 ? fftMin : avx ? 36 : 448), "MaxTortureFFT=" + (fftMax > 0 ? fftMax : avx ? 248 : 4096), "TortureWeak=1048576", "EnableSetAffinity=0", "EnableSetPriority=0",
                        "StressTester=1", "UsePrimenet=0", "", "[Internals]", "V30OptionsConverted=1", "", "[Windows]", "ExitOnX=1", "",
                    }));
                    var p = Process.Start(new ProcessStartInfo(exe, "-t") { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
                    int tpc = Hw.ThreadsPerCore;
                    if (pin) try { p.ProcessorAffinity = (IntPtr)(((1L << (oneThread ? 1 : tpc)) - 1) << (tpc * c)); } // all threads of core c, or its first one
                    catch { try { p.Kill(); } catch { } throw; }
                    return p;
                }
            }

            // cores whose Prime95 reported an error or died
            public List<int> Failed()
            {
                var bad = new List<int>(); var closed = new List<int>(); var codes = new Dictionary<int, int>();
                foreach (var kv in procs)
                {
                    bool dead; try { dead = kv.Value.HasExited; } catch { dead = true; }
                    var res = Path.Combine(dirs[kv.Key], "results.txt");
                    bool err = false;
                    try { err = File.Exists(res) && P95Error.IsMatch(File.ReadAllText(res)); } catch { }
                    if (dead || err) bad.Add(kv.Key);
                    if (dead && !err) { closed.Add(kv.Key); try { codes[kv.Key] = kv.Value.ExitCode; } catch { } }
                }
                Closed = closed; Codes = codes;
                return bad;
            }
            public List<int> Closed { get; private set; } = new List<int>();
            public Dictionary<int, int> Codes { get; private set; } = new Dictionary<int, int>();

            // 05.12 (Diagnose, B1): every copy stopped where it is and let go again — a pause in the load without killing and
            // starting 16 programs anew, as the auto-tune's bursts do
            [System.Runtime.InteropServices.DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr h);
            [System.Runtime.InteropServices.DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr h);
            public void Hold(bool stop)
            {
                foreach (var p in procs.Values) try { if (!p.HasExited) { if (stop) NtSuspendProcess(p.Handle); else NtResumeProcess(p.Handle); } } catch { }
            }

            // 05.12 (Diagnose): Prime95's own words for core c: the lines of its results.txt that tell the error
            public string Results(int c)
            {
                string d; if (!dirs.TryGetValue(c, out d)) return "";
                try
                {
                    var f = Path.Combine(d, "results.txt");
                    if (!File.Exists(f)) return "";
                    var lines = File.ReadAllLines(f).Where(l => P95Error.IsMatch(l) || l.IndexOf("expected", StringComparison.OrdinalIgnoreCase) >= 0).Take(4);
                    return string.Join(" | ", lines.Select(l => l.Trim()));
                }
                catch (Exception ex) { return "results.txt: " + ex.Message; }
            }

            public void Dispose() { foreach (var p in procs.Values) try { if (!p.HasExited) p.Kill(); } catch { } StopAll(); }
        }

        // 05.12 (Diagnose, test 8; the user: «ты будешь тестить одной прогой все ядра или нет?»): Prime95 as a person starts it
        // by hand — ONE prime95.exe with a worker for every core, no affinity (Windows places the threads), the instruction
        // set Prime95 picks itself (AVX-512 where the processor has it), the transform sizes of its own CPU test (in place,
        // no large memory). The auto-tune's load is 16 copies, each pinned to its core, AVX2 only: the two differ in all of
        // that. Its errors name a worker, not a core: Failed() gives -1 then.
        public class P95One : IHeavy
        {
            readonly Process proc; readonly string dir;
            public string Name { get { return "Prime95, one program"; } }

            public P95One(Settings s)
            {
                StopAll();
                var src = P95Dir(s) ?? throw new Exception("Prime95 не найден");
                dir = Path.Combine(Store.DataDir, "p95", "all");
                var exe = Path.Combine(dir, "prime95.exe");
                if (!File.Exists(exe) || new FileInfo(exe).Length != new FileInfo(Path.Combine(src, "prime95.exe")).Length)
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    Directory.CreateDirectory(dir);
                    foreach (var f in Directory.GetFiles(src))
                    {
                        var n = Path.GetFileName(f).ToLowerInvariant();
                        if (n != "prime.txt" && n != "local.txt" && n != "results.txt") File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
                    }
                }
                foreach (var n in new[] { "results.txt", "local.txt" }) { var f = Path.Combine(dir, n); if (File.Exists(f)) File.Delete(f); }
                int cores = Hw.CurveCores;
                File.WriteAllText(Path.Combine(dir, "prime.txt"), string.Join("\r\n", new[]
                {
                    "NumWorkers=" + cores, "NumCores=" + cores, "CoresPerTest=1", "TortureHyperthreading=1", "TortureMem=0", "TortureTime=3",
                    "StressTester=1", "UsePrimenet=0", "", "[Internals]", "V30OptionsConverted=1", "", "[Windows]", "ExitOnX=1", "",
                }));
                proc = Process.Start(new ProcessStartInfo(exe, "-t") { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
            }

            public List<int> Failed()
            {
                bool dead; try { dead = proc.HasExited; } catch { dead = true; }
                bool err = false;
                try { var res = Path.Combine(dir, "results.txt"); err = File.Exists(res) && P95Error.IsMatch(File.ReadAllText(res)); } catch { }
                Closed = dead && !err ? new List<int> { -1 } : new List<int>();
                Codes = new Dictionary<int, int>();
                if (dead && !err) try { Codes[-1] = proc.ExitCode; } catch { }
                return dead || err ? new List<int> { -1 } : new List<int>();
            }
            public List<int> Closed { get; private set; } = new List<int>();
            public Dictionary<int, int> Codes { get; private set; } = new Dictionary<int, int>();

            // Prime95's own lines about the error (the worker is named in them)
            public string Results()
            {
                try
                {
                    var f = Path.Combine(dir, "results.txt");
                    if (!File.Exists(f)) return "";
                    return string.Join(" | ", File.ReadAllLines(f).Where(l => P95Error.IsMatch(l) || l.IndexOf("expected", StringComparison.OrdinalIgnoreCase) >= 0 || l.IndexOf("Worker", StringComparison.OrdinalIgnoreCase) >= 0 && l.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0).Take(6).Select(l => l.Trim()));
                }
                catch (Exception ex) { return "results.txt: " + ex.Message; }
            }

            public void Dispose() { try { if (!proc.HasExited) proc.Kill(); } catch { } StopAll(); }
        }

        public static void StopAll() { Stress.StopAll(); foreach (var p in Process.GetProcessesByName("prime95")) try { if ((p.MainModule.FileName ?? "").StartsWith(Store.DataDir, StringComparison.OrdinalIgnoreCase)) p.Kill(); } catch { } }

        // ---------- in-process loads: random walks through 24 MB (bigger than one CCD's 32 MB L3 share per core) ----------

        static readonly int[] table = BuildTable();

        static int[] BuildTable()
        {
            var t = new int[6 * 1024 * 1024]; // 24 MB
            var rnd = new Random(7);
            for (int i = 0; i < t.Length; i++) t[i] = i;
            for (int i = t.Length - 1; i > 0; i--) { int j = rnd.Next(i + 1); int x = t[i]; t[i] = t[j]; t[j] = x; }
            return t;
        }

        // 01.12 (GitHub #4, dolphinarius, 83LV, 0.5.9: Red Tune closed in the middle of the tune with IndexOutOfRangeException
        // in Spin under the clock steps). The walk through `table` cannot leave it on a sound processor (the table is a shuffle
        // of its own indexes, the walk starts below 2^20), so an index out of range there is a number the core computed or read
        // wrong: the very error the tune looks for. Uncaught in the load's thread it closed the whole program, the run stood
        // still until the next start, and that start counted the round as a reset (in the set's clock steps over all cores:
        // every core +3). Now the thread notes the core it is pinned to and stops; the tune takes the notes (TakeFaults) and
        // names the core, as it does with a wrong result from Prime95. Only the walk is guarded: a mistake of the program
        // anywhere else still shows as a crash and is never put on a core.
        public class Fault { public int Core; public string Text; }
        static readonly List<Fault> faults = new List<Fault>();

        static void Faulted(int core, Exception ex) { lock (faults) faults.Add(new Fault { Core = core, Text = ex.GetType().Name }); }

        public static List<Fault> TakeFaults() { lock (faults) { var r = faults.ToList(); faults.Clear(); return r; } }

        static int Work(int ms, int seed)
        {
            var end = Environment.TickCount + ms;
            int a = seed & 0xFFFFF, b = (seed * 7) & 0xFFFFF, c = (seed * 13) & 0xFFFFF, d = (seed * 31) & 0xFFFFF;
            double f = 1.0001;
            while (Environment.TickCount < end)
                for (int k = 0; k < 4000; k++) { a = table[a]; b = table[b]; c = table[c]; d = table[d]; f = f * 1.0000001 + (a & 7); }
            return a + b + c + d + (int)f;
        }

        static void Pin(int logical) { SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(1UL << logical)); }

        // one core (both threads): idle 0.2-3 s, then a 20-400 ms burst, until cancelled
        public static Thread IdleBursts(int core, CancellationToken stop)
        {
            var t = new Thread(() =>
            {
                var rnd = new Random(core * 97 + Environment.TickCount);
                var helper = new Thread(() =>
                {
                    if (Hw.ThreadsPerCore > 1) Pin(core * Hw.ThreadsPerCore + 1);
                    var r2 = new Random(core);
                    while (!stop.IsCancellationRequested)
                    {
                        Thread.Sleep(r2.Next(200, 3000));
                        if (stop.IsCancellationRequested) break;
                        try { Work(r2.Next(20, 400), r2.Next()); } catch (Exception ex) { Faulted(core, ex); break; }
                    }
                }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
                helper.Start();
                Pin(core * Hw.ThreadsPerCore);
                while (!stop.IsCancellationRequested)
                {
                    Thread.Sleep(rnd.Next(200, 3000));
                    if (stop.IsCancellationRequested) break;
                    try { Work(rnd.Next(20, 400), rnd.Next()); } catch (Exception ex) { Faulted(core, ex); break; }
                }
                helper.Join();
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            t.Start();
            return t;
        }

// 14.11: a load like a video playing in a browser in the background, nothing played or opened: the laptop reset while a
        // video ran in Chrome on CCD2. It is many small wake-ups, not much work: a sound thread every 10 ms for a fraction of a
        // millisecond, a frame every 16.7 ms (decode, composite: 1-5 ms), now and then a key frame or a page script
        // (20-80 ms), the threads hopping between the cores of the set as Windows moves them, with the timer at 1 ms as
        // browsers set it. The cores sit at middle clocks and keep waking from sleep: where a Curve Optimizer value with
        // little margin gives way.
        public static void BrowserVideo(int[] cores, int seconds, CancellationToken stop)
        {
            if (cores.Length == 0) return;
            timeBeginPeriod(1);
            try
            {
                var end = DateTime.Now.AddSeconds(seconds);
                var threads = new List<Thread>();
                // period ms, work ms min-max, chance of a long burst (‰), long burst ms min-max
                var kinds = new[]
                {
                    new[] { 10.0, 0.15, 0.6, 2, 3, 8 },      // sound
                    new[] { 16.67, 1.0, 4.0, 15, 20, 60 },   // decode
                    new[] { 16.67, 0.8, 3.0, 8, 15, 40 },    // composite
                    new[] { 33.3, 0.5, 2.0, 30, 30, 80 },    // page scripts, layout
                };
                for (int k = 0; k < kinds.Length; k++)
                {
                    var kd = kinds[k]; int id = k;
                    var th = new Thread(() =>
                    {
                        var rnd = new Random(id * 7919 + Environment.TickCount);
                        var sw = Stopwatch.StartNew();
                        double next = 0; long move = 0; int at = -1; // at: the core the thread is pinned to now
                        while (!stop.IsCancellationRequested && DateTime.Now < end)
                        {
                            if (sw.ElapsedMilliseconds >= move)
                            {
                                int c = cores[rnd.Next(cores.Length)];
                                Pin(c * Hw.ThreadsPerCore + rnd.Next(Hw.ThreadsPerCore)); at = c;
                                move = sw.ElapsedMilliseconds + rnd.Next(1500, 6000);
                            }
                            double ms = rnd.Next(1000) < kd[3] ? kd[4] + rnd.NextDouble() * (kd[5] - kd[4]) : kd[1] + rnd.NextDouble() * (kd[2] - kd[1]);
                            try { Spin(sw, ms, rnd.Next()); } catch (Exception ex) { Faulted(at, ex); return; }
                            next += kd[0];
                            double wait = next - sw.Elapsed.TotalMilliseconds;
                            if (wait >= 1) Thread.Sleep((int)wait); else if (wait < -100) next = sw.Elapsed.TotalMilliseconds; // fell behind: catch up, as a player drops frames
                        }
                    }) { IsBackground = true, Priority = id == 0 ? ThreadPriority.Highest : ThreadPriority.AboveNormal };
                    th.Start(); threads.Add(th);
                }
                foreach (var th in threads) th.Join();
            }
            finally { timeEndPeriod(1); }
        }

        // short work measured by the stopwatch (TickCount steps by 15.6 ms, too coarse for a 1 ms frame)
        static int Spin(Stopwatch sw, double ms, int seed)
        {
            double until = sw.Elapsed.TotalMilliseconds + ms;
            int a = seed & 0xFFFFF, b = (seed * 7) & 0xFFFFF;
            while (sw.Elapsed.TotalMilliseconds < until)
                for (int k = 0; k < 500; k++) { a = table[a]; b = table[b]; }
            return a + b;
        }

        // 14.11: the pattern that reset the laptop during a core-curve measurement: one core fully busy, the clock cap moved
        // down in steps (5.4 GHz to 1.6 GHz by 200 MHz, ~0.6 s each), every core of the set in turn. capSet: moves the cap.
        public static void ClockSteps(int[] cores, int seconds, Action<int> capSet, CancellationToken stop)
        {
            var end = DateTime.Now.AddSeconds(seconds);
            while (!stop.IsCancellationRequested && DateTime.Now < end)
                foreach (int c in cores)
                {
                    if (stop.IsCancellationRequested || DateTime.Now >= end) return;
                    var halt = new ManualResetEventSlim(false);
                    var th = new Thread(() =>
                    {
                        Pin(c * Hw.ThreadsPerCore); var sw = Stopwatch.StartNew();
                        try { while (!halt.IsSet) Spin(sw, 5, c); } catch (Exception ex) { Faulted(c, ex); }
                    }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
                    th.Start();
                    try
                    {
                        capSet(0); Thread.Sleep(800);
                        for (int mhz = 5400; mhz >= 1600 && !stop.IsCancellationRequested; mhz -= 200) { capSet(mhz); Thread.Sleep(600); }
                    }
                    finally { halt.Set(); th.Join(2000); capSet(0); }
                    Thread.Sleep(300);
                }
        }

        // storm on all logical CPUs: all at once 0.3-3 s, waves 5-20 ms apart, sometimes a heavy 5-15 s burst on every thread
        public static void Storm(int seconds, CancellationToken stop)
        {
            int n = Environment.ProcessorCount;
            var go = new ManualResetEvent[n];
            var burstMs = new int[n];
            var threads = new List<Thread>();
            bool quit = false;
            for (int i = 0; i < n; i++)
            {
                int id = i; go[i] = new ManualResetEvent(false);
                var th = new Thread(() =>
                {
                    Pin(id);
                    while (true)
                    {
                        go[id].WaitOne(); if (quit) return; go[id].Reset();
                        try { Work(burstMs[id], id * 1009 + Environment.TickCount); } catch (Exception ex) { Faulted(id / Hw.ThreadsPerCore, ex); return; }
                    }
                }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
                th.Start(); threads.Add(th);
            }
            var rnd = new Random();
            var end = DateTime.Now.AddSeconds(seconds);
            while (DateTime.Now < end && !stop.IsCancellationRequested)
            {
                Thread.Sleep(rnd.Next(300, 2500));
                int pattern = rnd.Next(10);
                if (pattern < 6) { int ms = rnd.Next(300, 3000); for (int i = 0; i < n; i++) if (rnd.Next(10) < 7) { burstMs[i] = ms; go[i].Set(); } }
                else if (pattern < 9) { for (int i = 0; i < n; i++) { burstMs[i] = rnd.Next(100, 800); go[i].Set(); Thread.Sleep(rnd.Next(5, 20)); } }
                else { int ms = rnd.Next(5000, 15000); for (int i = 0; i < n; i++) { burstMs[i] = ms; go[i].Set(); } Thread.Sleep(ms); }
            }
            quit = true;
            foreach (var g in go) g.Set();
            foreach (var th in threads) th.Join(20000);
        }

        // ---------- WHEA (cores, L3) ----------

        // 16.11: WHEA 47 says «component: memory», but on this Ryzen it is a corrected machine check whose MCA bank tells what
        // erred. Bank 0–6 are the core's own (LS, IF, L2, DE, EX, FP): bank 0 status 9C20400002000185 is an ECC error on a
        // data cache read by a load — the core's L1, not RAM. 110 of them came from logical processor 8 (CCD1 Core 5) in the
        // all-core rounds of 16.11, 7 in a round the tune counted as passed, because 47 was skipped as «memory». Now a 47 from
        // a core bank fails the round and names the core; a 47 from another bank (memory controller) is still only logged.
        public class WheaHit { public string Text; public int Core = -1; public DateTime When; }

        static readonly Regex RawData = new Regex(@"<Data Name='RawData'>([0-9A-Fa-f]+)</Data>");

        public static List<WheaHit> WheaHits(DateTime since)
        {
            var list = new List<WheaHit>();
            try
            {
                var q = "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and TimeCreated[@SystemTime>='" + since.ToUniversalTime().ToString("o") + "']]]";
                using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, q)))
                    for (var e = r.ReadEvent(); e != null; e = r.ReadEvent())
                        using (e)
                        {
                            var when = e.TimeCreated ?? DateTime.Now; var time = when.ToString("HH:mm:ss");
                            if (e.Id != 47) { list.Add(new WheaHit { Text = "WHEA " + e.Id + " " + time, When = when }); continue; }
                            int core = McaCore(e.ToXml());
                            if (core >= 0) list.Add(new WheaHit { Text = "WHEA 47 на " + Hw.CoreName(core) + " " + time, Core = core, When = when });
                        }
            }
            catch { }
            return list;
        }

        // the core of a WHEA 47 whose MCA bank is the core's own, else −1. The x64 MCA section (WHEA_XPF_MCA_SECTION) starts
        // with VersionNumber and CpuVendor (2 = AMD), then Timestamp (8), ProcessorNumber (4), GlobalStatus (8),
        // InstructionPointer (8), BankNumber (4), Status (8)
        static int McaCore(string xml)
        {
            var m = RawData.Match(xml);
            if (!m.Success) return -1;
            var hex = m.Groups[1].Value.ToUpperInvariant();
            for (int i = hex.IndexOf("0400000002000000", StringComparison.Ordinal); i >= 0; i = hex.IndexOf("0400000002000000", i + 2, StringComparison.Ordinal))
            {
                if (i % 2 != 0 || i + 16 + 16 + 8 + 16 + 16 + 8 + 16 > hex.Length) continue;
                int p = i + 16 + 16; // ProcessorNumber
                uint cpu = LeU32(hex, p);
                uint bank = LeU32(hex, p + 8 + 16 + 16);
                ulong status = LeU64(hex, p + 8 + 16 + 16 + 8);
                if ((status >> 63) == 0 || bank > 6) return -1;
                int c = (int)cpu / Hw.ThreadsPerCore;
                return c < Hw.CurveCores ? c : -1;
            }
            return -1;
        }

        static uint LeU32(string hex, int at) { uint v = 0; for (int b = 3; b >= 0; b--) v = (v << 8) | Convert.ToUInt32(hex.Substring(at + b * 2, 2), 16); return v; }
        static ulong LeU64(string hex, int at) { ulong v = 0; for (int b = 7; b >= 0; b--) v = (v << 8) | Convert.ToUInt64(hex.Substring(at + b * 2, 2), 16); return v; }

        // preferred cores first (Windows CPU sets: SchedulingClass is the CPPC ranking on AMD), one entry per physical core
        public static int[] CoreOrder()
        {
            try
            {
                var cls = new Dictionary<int, int>();
                int len;
                GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
                var buf = Marshal.AllocHGlobal(len);
                try
                {
                    if (GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0))
                        for (int off = 0; off + 24 <= len;)
                        {
                            int size = Marshal.ReadInt32(buf, off);
                            if (size <= 0) break;
                            int logical = Marshal.ReadByte(buf, off + 14), sched = Marshal.ReadByte(buf, off + 19);
                            int core = logical / Hw.ThreadsPerCore;
                            if (!cls.ContainsKey(core) || cls[core] < sched) cls[core] = sched;
                            off += size;
                        }
                }
                finally { Marshal.FreeHGlobal(buf); }
                if (cls.Count == Hw.CurveCores) return cls.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Select(kv => kv.Key).ToArray();
            }
            catch { }
            return Enumerable.Range(0, Hw.CurveCores).ToArray();
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemCpuSetInformation(IntPtr info, int length, out int returned, IntPtr process, int flags);
    }
}
