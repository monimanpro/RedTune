using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace RedTune
{
    // 30.11: fan curves on ASUS laptops whose firmware has no fan curve ids (the friend's Vivobook M3401QA: every curve,
    // range and minimum id answers «no device»). Found by reading ASUS System Control Interface v3 (3.1.73.0, the
    // official package for M3401QA): MyASUS's fan test (AsusSystemDiagnosis → AsusWinIO64.dll) leads each fan itself
    // with ONE embedded controller command, 0xDD followed by three bytes {table, item, value}:
    //   {0x02, 0x30, 0} read  — how many fans               (HealthyTable_FanCounts)
    //   {0x82, 0x31, 1 / 0}   — manual mode on / the fans back to the firmware (HealthyTable_SetFanTestMode)
    //   {0x82, 0x32, n}       — the fan the next value is for (HealthyTable_SetFanIndex, n < 5)
    //   {0x82, 0x35, 0..255}  — that fan's PWM duty          (HealthyTable_SetFanPwmDuty; the test gives 0x59 / 0x99 / 0xFF)
    // and 0xBB {0x50} read = the version of that table (0 or no answer: the machine has none). 0x80 in the first byte
    // means «write». The commands go through ASUS's own driver AsusSAIO.sys (\\.\AsusSAIO, IOCTL 0x80102070, a packet
    // of 16 bytes: command, data length, 8 data bytes, «read» flag, the byte read back, a status of 4 bytes) which
    // talks to the controller on its private ports 0x25D / 0x25C. That driver serves only callers running as
    // LocalSystem, so the program cannot use it itself: a helper of Red Tune runs as SYSTEM through a task of its own
    // (RedTune.exe --asus-fan-agent) and passes on what the program wants. They speak through 64 bytes of shared memory
    // (Global\RedTune.AsusFans, open to SYSTEM and administrators only): nothing goes to the disk while the fans run
    // (30.11, the user: «мы чо что-то записываем постоянно?» — the first build used two small files).
    // The helper gives the fans back to the firmware whenever the program goes quiet for StaleMs, and holds ASUS's
    // own lock (Global\FancontrolMutex, taken by MyASUS's test the same way) while the fans are led by hand.
    static class AsusFan
    {
        public const string TaskName = "RedTune ASUS fans";
        const int StaleMs = 4000, IdleExitMs = 60000, ResendMs = 2000, FatalMs = 300000; // a helper that could not work is not started again for 5 min
        const uint Ioctl = 0x80102070;
        static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RedTune", "fans"); } }
        const string MapName = "Global\\RedTune.AsusFans";
        // the shared memory: the program's part (heartbeat, the duty for a fan at -1, four duties), the helper's part
        const int MapSize = 64, AppBeat = 0, MinAt = 8, DutyAt = 12, AgentBeat = 32, VerAt = 40, FansAt = 44, FlagsAt = 48, ErrAt = 52;
        const int FlagManual = 1, FlagBusy = 2, FlagFatal = 4;
        static readonly string[] Errors = { "", "драйвер ASUS не запущен", "драйвер ASUS не открылся", "драйвер ASUS не пустил (нужен SYSTEM)", "у контроллера нет таблицы вентиляторов", "контроллер не ответил", "драйвер ASUS: ошибка" };
        static MemoryMappedFile map;
        static MemoryMappedViewAccessor view;
        static readonly object mapGate = new object();
        static bool OpenMap()
        {
            lock (mapGate)
            {
                if (view != null) return true;
                try
                {
                    var sec = new MemoryMappedFileSecurity();
                    sec.SetAccessRuleProtection(true, false);
                    foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                        sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(new SecurityIdentifier(sid, null), MemoryMappedFileRights.FullControl, AccessControlType.Allow));
                    map = MemoryMappedFile.CreateOrOpen(MapName, MapSize, MemoryMappedFileAccess.ReadWrite, MemoryMappedFileOptions.None, sec, HandleInheritability.None);
                    view = map.CreateViewAccessor(0, MapSize);
                    return true;
                }
                catch { if (map != null) map.Dispose(); map = null; return false; }
            }
        }
        static string LogFile { get { return Path.Combine(Dir, "agent.log"); } }

        // ---------- does this machine have it ----------
        // ASUS's I/O driver comes with ASUS System Control Interface v3 (ACPI\ASUS2018): its file in the driver store.
        // RT_HW_SIM=asus,asusfan pretends it is there (pages and checks; nothing is started then).
        static bool? present;
        public static bool Present
        {
            get
            {
                if (present.HasValue) return present.Value;
                bool p = false;
                if (Hw.Sim.Length > 0) p = Hw.AsusFw && Hw.Sim.Split(',').Any(x => x.Trim() == "asusfan");
                else if (Hw.AsusFw)
                    try
                    {
                        var store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "DriverStore", "FileRepository");
                        p = Directory.GetDirectories(store, "asussci2.inf_amd64_*").Any(d => File.Exists(Path.Combine(d, "AsusSystemAnalysis", "AsusSAIO.sys")));
                    }
                    catch { p = false; }
                present = p;
                return p;
            }
        }

        // ---------- the packets (both sides; --asus-fan-check looks at them) ----------
        public static byte[] Packet(byte cmd, byte[] data, bool read)
        {
            var b = new byte[16];
            b[0] = cmd; b[1] = (byte)data.Length;
            Array.Copy(data, 0, b, 2, Math.Min(8, data.Length));
            b[10] = (byte)(read ? 1 : 0);
            return b;
        }
        public static byte[] VersionPacket() { return Packet(0xBB, new byte[] { 0x50 }, true); }
        public static byte[] CountPacket() { return Packet(0xDD, new byte[] { 0x02, 0x30, 0 }, true); }
        public static byte[] ModePacket(bool on) { return Packet(0xDD, new byte[] { 0x82, 0x31, (byte)(on ? 1 : 0) }, false); }
        public static byte[] IndexPacket(int fan) { return Packet(0xDD, new byte[] { 0x82, 0x32, (byte)fan }, false); }
        public static byte[] DutyPacket(int duty) { return Packet(0xDD, new byte[] { 0x82, 0x35, (byte)Math.Max(0, Math.Min(255, duty)) }, false); }

        // ---------- the program's side ----------
        // what the program wants: a duty 0..255 per fan, -1 = the firmware's (all -1: the firmware drives every fan;
        // a fan at -1 beside one led by hand gets min, since the manual mode is one for all fans)
        public static void Want(int[] duty, int min)
        {
            if (!OpenMap()) return;
            try
            {
                view.Write(MinAt, Math.Max(0, Math.Min(255, min)));
                for (int i = 0; i < 4; i++) view.Write(DutyAt + 4 * i, i < duty.Length ? duty[i] : -1);
                view.Write(AppBeat, Now()); // last: the heartbeat says the rest is whole
            }
            catch (Exception ex) { Store.Quiet("вентиляторы ASUS: общая память", ex); }
        }

        // the helper's last word: null when it has said nothing for StaleMs
        public sealed class State { public int Version = -1, Fans = 0; public bool Manual, Busy, Fatal; public string Error = ""; }
        public static State Read()
        {
            if (!OpenMap()) return null;
            try
            {
                int flags = view.ReadInt32(FlagsAt);
                bool fatal = (flags & FlagFatal) != 0;
                long beat = view.ReadInt64(AgentBeat);
                if (beat <= 0 || Now() - beat > (fatal ? FatalMs : StaleMs)) return null;
                int err = view.ReadInt32(ErrAt);
                return new State { Fatal = fatal, Manual = (flags & FlagManual) != 0, Busy = (flags & FlagBusy) != 0, Version = view.ReadInt32(VerAt), Fans = view.ReadInt32(FansAt), Error = err > 0 && err < Errors.Length ? Errors[err] : err > 0 ? "ошибка " + err : "" };
            }
            catch { return null; }
        }

        static long lastKick;
        // the helper running as SYSTEM: the task is made once (the program runs elevated) and started when it is quiet
        public static void EnsureHelper()
        {
            if (Hw.Sim.Length > 0) return;
            if (Read() != null) return;
            long now = Now();
            if (now - lastKick < 15000) return;
            lastKick = now;
            try
            {
                int code;
                var xml = Tasks.Run("/Query /TN \"" + TaskName + "\" /XML", out code);
                if (code != 0 || xml.IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) < 0) MakeTask();
                var o = Tasks.Run("/Run /TN \"" + TaskName + "\"", out code);
                Store.Log("вентиляторы ASUS: помощник запущен" + (code == 0 ? "" : " — schtasks: " + o.Trim()));
            }
            catch (Exception ex) { Store.Log("вентиляторы ASUS: помощник не запустился: " + ex.Message); }
        }

        static void MakeTask()
        {
            var xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>Red Tune: обороты вентиляторов ASUS через драйвер ASUS (он отвечает только SYSTEM)</Description></RegistrationInfo>\r\n" +
                "  <Principals><Principal id=\"Author\"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowStartOnDemand>true</AllowStartOnDemand><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(Application.ExecutablePath) + "</Command><Arguments>--asus-fan-agent</Arguments></Exec></Actions>\r\n" +
                "</Task>\r\n";
            var file = Path.Combine(Path.GetTempPath(), "redtune_asusfan_task.xml");
            File.WriteAllText(file, xml, Encoding.Unicode);
            try
            {
                int code;
                var output = Tasks.Run("/Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F", out code);
                if (code != 0) throw new Exception(output.Trim());
                Store.Log("вентиляторы ASUS: задача помощника создана");
            }
            finally { File.Delete(file); }
        }

        public static void RemoveTask() { int code; try { Tasks.Run("/Delete /TN \"" + TaskName + "\" /F", out code); } catch { } }

        // ---------- the helper (SYSTEM) ----------
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        static SafeFileHandle dev;
        static int lastError; // an index into Errors
        static bool fatal;

        // sends one packet; true = the controller took it (status 0); read = the byte it gave back
        static bool Send(byte[] packet, out byte read)
        {
            read = 0;
            var o = new byte[16];
            int got;
            if (!DeviceIoControl(dev, Ioctl, packet, 16, o, 16, out got, IntPtr.Zero))
            {
                int e = Marshal.GetLastWin32Error();
                lastError = e == 5 ? 3 : 6;
                Log(Errors[lastError] + " (" + e + ")");
                return false;
            }
            int status = BitConverter.ToInt32(o, 12);
            if (status != 0) { lastError = 5; return false; }
            read = o[11];
            return true;
        }
        static bool Send(byte[] packet) { byte r; return Send(packet, out r); }

        public static int Agent()
        {
            bool created;
            using (var one = new Mutex(true, "Global\\RedTune.AsusFanAgent", out created))
            {
                if (!created) return 0; // one helper at a time
                Mutex lockAsus = null;
                bool manual = false, held = false;
                int ver = -1, fans = 0;
                try
                {
                    EnsureDir();
                    Log("помощник запущен (" + WindowsIdentity.GetCurrent().Name + ")");
                    if (!OpenMap()) { Log("общая память не открылась"); return 1; }
                    dev = CreateFile("\\\\.\\AsusSAIO", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
                    if (dev.IsInvalid)
                    {
                        int e = Marshal.GetLastWin32Error();
                        lastError = e == 2 ? 1 : 2;
                        Log(Errors[lastError] + " (" + e + ")"); fatal = true; Say(ver, fans, false, false); return 1;
                    }
                    byte b;
                    if (Send(VersionPacket(), out b)) ver = b;
                    if (ver <= 0) { if (lastError == 0) lastError = 4; Log(Errors[lastError] + " (версия " + ver + ")"); fatal = true; Say(ver, fans, false, false); return 1; }
                    fans = Send(CountPacket(), out b) && b > 0 && b <= 4 ? b : 2;
                    Log("таблица версии " + ver + ", вентиляторов " + fans);
                    lockAsus = new Mutex(false, "Global\\FancontrolMutex");

                    var sent = new int[fans];
                    long sentAt = 0, quietSince = Now(), saidAt = 0;
                    bool busy = false;
                    while (true)
                    {
                        long now = Now();
                        int[] want; int min;
                        bool wants = ReadWant(fans, out want, out min);
                        if (wants && !manual)
                        {
                            try { held = lockAsus.WaitOne(0); } catch (AbandonedMutexException) { held = true; }
                            busy = !held;
                            if (held)
                            {
                                if (Send(ModePacket(true))) { manual = true; for (int i = 0; i < fans; i++) sent[i] = -1; Log("ручной режим"); }
                                else { lockAsus.ReleaseMutex(); held = false; }
                            }
                        }
                        if (manual && wants)
                        {
                            bool resend = now - sentAt >= ResendMs;
                            if (resend) Send(ModePacket(true)); // the controller may drop the mode on its own (sleep): given again
                            for (int i = 0; i < fans; i++)
                            {
                                int d = want[i] >= 0 ? want[i] : min;
                                if (d != sent[i] || resend) { if (Send(IndexPacket(i)) && Send(DutyPacket(d))) sent[i] = d; }
                            }
                            if (resend) sentAt = now;
                        }
                        if (manual && !wants) { GiveBack(lockAsus, ref manual, ref held); quietSince = now; }
                        if (!wants && !manual && now - quietSince > IdleExitMs) break;
                        if (wants) quietSince = now;
                        if (now - saidAt >= 1000) { Say(ver, fans, manual, busy); saidAt = now; }
                        Thread.Sleep(250);
                    }
                    Log("помощник вышел: минута без работы");
                    return 0;
                }
                catch (Exception ex) { Log("помощник: " + ex.Message); return 1; }
                finally
                {
                    if (manual) GiveBack(lockAsus, ref manual, ref held);
                    if (dev != null) dev.Dispose();
                    if (!fatal && view != null) try { view.Write(AgentBeat, 0L); } catch { } // gone; a reason why it cannot work stays for the program to show
                }
            }
        }

        static void GiveBack(Mutex lockAsus, ref bool manual, ref bool held)
        {
            Send(ModePacket(false));
            manual = false;
            if (held) { try { lockAsus.ReleaseMutex(); } catch { } held = false; }
            Log("вентиляторы отданы прошивке");
        }

        static bool ReadWant(int fans, out int[] want, out int min)
        {
            want = Enumerable.Repeat(-1, fans).ToArray(); min = 80;
            try
            {
                long beat = view.ReadInt64(AppBeat);
                if (beat <= 0 || Now() - beat > StaleMs) return false;
                min = Math.Max(0, Math.Min(255, view.ReadInt32(MinAt)));
                bool any = false;
                for (int i = 0; i < Math.Min(4, fans); i++) { want[i] = Math.Max(-1, Math.Min(255, view.ReadInt32(DutyAt + 4 * i))); any |= want[i] >= 0; }
                return any;
            }
            catch { return false; }
        }

        static void Say(int ver, int fans, bool manual, bool busy)
        {
            try
            {
                view.Write(VerAt, ver); view.Write(FansAt, fans); view.Write(ErrAt, lastError);
                view.Write(FlagsAt, (manual ? FlagManual : 0) | (busy ? FlagBusy : 0) | (fatal ? FlagFatal : 0));
                view.Write(AgentBeat, Now());
            }
            catch { }
        }

        static void Log(string m)
        {
            try
            {
                if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 256 * 1024) File.Delete(LogFile);
                File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + m + Environment.NewLine, new UTF8Encoding(true));
            }
            catch { }
        }

        // ---------- shared bits ----------
        static long Now() { return DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond; }

        // the folder only administrators and SYSTEM may write: what is in it moves the fans
        static void EnsureDir()
        {
            if (Directory.Exists(Dir)) return;
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(Dir, sec);
        }


        // ---------- --asus-fan-check <file>: the packets against what ASUS's own library builds (no driver touched) ----------
        public static string Check()
        {
            var sb = new StringBuilder();
            Action<bool, string> line = (ok, text) => sb.AppendLine((ok ? "ok    " : "FAIL  ") + text);
            Func<byte[], string> hex = b => string.Join(" ", b.Take(11).Select(x => x.ToString("X2")));
            line(hex(VersionPacket()) == "BB 01 50 00 00 00 00 00 00 00 01", "version: " + hex(VersionPacket()) + " (0xBB, one byte 0x50, read)");
            line(hex(CountPacket()) == "DD 03 02 30 00 00 00 00 00 00 01", "fan count: " + hex(CountPacket()) + " (0xDD, 02 30 00, read)");
            line(hex(ModePacket(true)) == "DD 03 82 31 01 00 00 00 00 00 00" && hex(ModePacket(false)) == "DD 03 82 31 00 00 00 00 00 00 00", "manual mode on / off: 82 31 01 / 82 31 00");
            line(hex(IndexPacket(1)) == "DD 03 82 32 01 00 00 00 00 00 00", "second fan: 82 32 01");
            line(hex(DutyPacket(0x99)) == "DD 03 82 35 99 00 00 00 00 00 00" && DutyPacket(400)[4] == 255 && DutyPacket(-5)[4] == 0, "duty 0x99 as the MyASUS test sends it, kept within 0..255");
            // the shared memory both ways, inside this process (nothing reaches a driver)
            if (OpenMap())
            {
                Want(new[] { 128, -1 }, 77);
                int[] w; int m;
                bool got = ReadWant(2, out w, out m);
                line(got && w[0] == 128 && w[1] == -1 && m == 77, "the program's wish reaches the helper: 128 / firmware, 77 for a fan left to the firmware");
                Want(new[] { -1, -1 }, 77);
                line(!ReadWant(2, out w, out m), "both fans at -1: the helper gives them back");
                lastError = 1; fatal = true; Say(-1, 0, false, false);
                var st = Read();
                line(st != null && st.Fatal && st.Error == "драйвер ASUS не запущен", "the helper's reason reaches the program: " + (st == null ? "nothing" : st.Error));
                view.Write(AgentBeat, 0L); lastError = 0; fatal = false;
                line(Read() == null, "a helper that is gone says nothing");
            }
            else line(false, "the shared memory did not open (needs an elevated process)");
            line(Duty(0, 5000) == 0 && Duty(2500, 5000) == 128 && Duty(5000, 5000) == 255 && Duty(9000, 5000) == 255, "RPM to duty: 0 → firmware, half → 128, top → 255");
            return sb.ToString();
        }

        // what the brain's RPM means as a duty: the curve's percent of the top speed (0 = the firmware's)
        public static int Duty(int rpm, int maxRpm) { return rpm <= 0 ? 0 : Math.Max(1, Math.Min(255, (int)Math.Round(rpm * 255.0 / Math.Max(1, maxRpm)))); }
    }
}
