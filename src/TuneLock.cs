using System;

namespace RedTune
{
    // 04.12 (the user: «давай блокировать редтюн во время автотюна»): while the auto-tune or the check of the curve runs, nothing
    // in Red Tune changes the power mode, the limits, the curve or the graphics card. Tuner sets it before it switches to
    // «Свой» + «00 Тюнинг» and clears it before what stood comes back, so its own requests (the factory card at the start,
    // the old preset at the end) go through. Every apply looks at it (PowerService.Apply, the home page's and the mini panel's
    // mode, CurveService.Apply, MainForm.OnGpuWanted, «Видеокарта», the plan block); the pages grey their rows (Page.SetLocked).
    static class TuneLock
    {
        static volatile bool on;
        public static bool On { get { return on; } }
        // from the auto-tune's thread: the window marshals it to its own
        public static event Action Changed;
        public static string Text { get { return Diagnose.Running ? "Идёт диагностика автотюна: режим, лимиты, кривая и видеокарта не меняются до её конца" : "Идёт автотюн: режим, лимиты, кривая и видеокарта не меняются до конца или паузы"; } }

        public static void Set(bool v)
        {
            if (on == v) return;
            on = v;
            Store.Log("автотюн: настройки " + (v ? "заблокированы на время прогона" : "снова доступны"));
            var h = Changed; if (h != null) try { h(); } catch { }
        }

        // for an apply that was refused: one line in the log, the same words everywhere
        public static bool Refuse(string what)
        {
            if (!on) return false;
            Store.Log("автотюн идёт: " + what + " не применяется");
            return true;
        }
    }
}
