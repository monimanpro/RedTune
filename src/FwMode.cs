using System;

namespace RedTune
{
    // 28.11 (the user, about the friend's ASUS: «давай показывать его пресеты, и давай питание сделаем максимально как у
    // нас»): the power modes the pages show, whichever firmware has them. Lenovo: GameZone's modes as before. ASUS: the
    // firmware's three modes (quiet, balanced, performance) plus «Свой», which is Red Tune's own: the firmware is put in
    // performance and the active preset's limits go straight to the processor (SMU), as Lenovo's custom mode does in its
    // firmware. The numbers are Lenovo's (Quiet, Balance, Performance, Custom) everywhere, so the pages stay one code.
    // What the ASUS firmware answers for its mode is only a hint (AsusPage): the mode picked in Red Tune is kept in the
    // settings (AsusMode, 3 = «Свой»); a change of the firmware's answer that Red Tune did not make (ASUS's own program,
    // its hotkey) is taken over.
    static class FwMode
    {
        public static Settings S; // the program's settings (MainForm); null in the check runs: nothing is kept
        static int asus = -1;     // -1 not looked yet
        static int lastRead = -2; // the firmware's last answer (0..2, -1 none), -2 not read yet
        static readonly object gate = new object();

        // an AMD laptop with ASUS's mode device and no Lenovo interface
        public static bool Asus
        {
            get
            {
                if (asus < 0) asus = !Hw.GameZone && Hw.AsusFw && Hw.Amd && RedTune.Asus.HasModes ? 1 : 0;
                return asus == 1;
            }
        }

        static int FromAsus(int m) { return m == 0 ? Lenovo.Quiet : m == 2 ? Lenovo.Performance : Lenovo.Balance; }
        static int ToAsus(int m) { return m == Lenovo.Quiet ? 0 : m == Lenovo.Balance ? 1 : 2; }

        public static int Get()
        {
            if (Hw.GameZone) return Lenovo.GetPowerMode();
            if (!Asus) return -1;
            lock (gate)
            {
                int fw = RedTune.Asus.GetMode();
                if (fw >= 0 && lastRead >= 0 && fw != lastRead && S != null && Math.Min(2, S.AsusMode) != fw)
                {
                    Store.Log("ASUS: режим сменили вне Red Tune: " + lastRead + " → " + fw);
                    S.AsusMode = fw; Store.SaveSettings(S);
                }
                lastRead = fw;
                int picked = S != null ? S.AsusMode : -1;
                if (picked == 3) return fw < 0 || fw == 2 ? Lenovo.Custom : FromAsus(fw);
                if (picked >= 0 && picked <= 2) return FromAsus(picked);
                return fw >= 0 ? FromAsus(fw) : Lenovo.Balance;
            }
        }

        public static void Set(int m)
        {
            if (Hw.GameZone) { Lenovo.SetPowerMode(m); return; }
            if (!Asus) throw new Exception("Режимы питания этой прошивке не известны");
            lock (gate)
            {
                int r = RedTune.Asus.SetMode(ToAsus(m));
                if (r != 1) throw new Exception(r == RedTune.Asus.Failed ? "прошивка ASUS не ответила" : "прошивка ASUS не приняла режим (ответ " + r + ")");
                lastRead = RedTune.Asus.GetMode();
                if (S != null) { S.AsusMode = m == Lenovo.Custom ? 3 : ToAsus(m); Store.SaveSettings(S); }
            }
        }

        // 30.11 (the user: on the friend's ASUS «Сбросить» had no modes to take values from, as Lenovo has): the factory
        // limits of an ASUS mode. Its firmware keeps them nowhere Red Tune can read (the DSDT hands the mode to an SMI),
        // so the mode is set for a second, the limits the processor then enforces are read (STAPM, fast, slow — Smu.Limits)
        // and the mode that stood is set back. The mode is set even when it already stands: under «Свой» the firmware is in
        // performance with the preset's limits, and setting the mode makes the firmware write its own. The caller puts
        // «Свой»'s limits back. Under the gate, so the page's poll does not take the short switch for a change by hand.
        public static int[] Factory(int m, out string err)
        {
            err = null;
            if (!Asus) { err = "режимы ASUS не найдены"; return null; }
            if (Hw.Simulated)
            {
                var sp = AmdPower.ClassOf(Hw.Cpu).Ppt; int w = m == Lenovo.Quiet ? sp.Min + (sp.Mid - sp.Min) / 2 : m == Lenovo.Balance ? sp.Mid : sp.Mid + (sp.Max - sp.Mid) / 2;
                return new[] { w, w + 5, w };
            }
            lock (gate)
            {
                int was = RedTune.Asus.GetMode(), want = ToAsus(m);
                try
                {
                    int r = RedTune.Asus.SetMode(want);
                    if (r != 1) { err = r == RedTune.Asus.Failed ? "прошивка ASUS не ответила" : "прошивка ASUS не приняла режим (ответ " + r + ")"; return null; }
                    System.Threading.Thread.Sleep(1000);
                    var l = Smu.Limits();
                    if (l == null) err = "процессор не отдал лимиты";
                    Store.Log("ASUS: заводские лимиты режима " + want + ": " + (l == null ? "не прочитались" : l[0] + " / " + l[1] + " / " + l[2] + " W (STAPM / fast / slow)"));
                    return l;
                }
                finally
                {
                    if (was >= 0 && was != want) RedTune.Asus.SetMode(was);
                    lastRead = RedTune.Asus.GetMode();
                }
            }
        }

        // the mode's name for people, the same words as the home page's buttons
        public static string Name(int m)
        {
            return m == Lenovo.Quiet ? "Тихий" : m == Lenovo.Balance ? "Баланс" : m == Lenovo.Performance ? "Макс" : m == Lenovo.Extreme ? "Экстремальный" : m == Lenovo.Custom ? "Свой" : "?";
        }

        // what switches the modes besides the app, for the rows' texts
        public static string KeyHint { get { return Hw.GameZone ? "Fn+Q переключает по кругу" : "Режимы прошивки ASUS и свои пресеты Red Tune"; } }
    }
}
