using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace RedTune
{
    // 18.12 (the user: «горячие клавиши: переключать выходы аудио, включение/выключение оверлея», then «давай для неё тоже
    // добавим горячую клавишу» about the readings in the taskbar): key combinations
    // picked in Settings that work in any program while Red Tune runs, in the tray too. Windows' own RegisterHotKey:
    // nothing listens to the keyboard, Windows itself sends a message when the combination is pressed. A combination
    // is kept as one number: the modifiers (Windows' MOD_ bits) in the high half, the key's code in the low; 0 = none.
    static class Hotkeys
    {
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        public const int Alt = 1, Ctrl = 2, Shift = 4, Win = 8;

        public class Act
        {
            public string Key, Name, Sub;
            public Func<Settings, int> Get; public Action<Settings, int> Set; public Action Run;
            public bool Taken; // Windows refused the combination: another program (or Windows) has it
        }

        public static readonly Act[] Acts =
        {
            new Act { Key = "sound", Name = "Следующее устройство вывода звука", Sub = "Звук всех программ переходит на следующее включённое устройство: динамики, наушники, монитор",
                Get = s => s.HotkeySound, Set = (s, v) => s.HotkeySound = v, Run = NextOutput },
            new Act { Key = "overlay", Name = "Включить или выключить оверлей", Sub = "То же, что переключатель «Оверлей поверх игр»",
                Get = s => s.HotkeyOverlay, Set = (s, v) => s.HotkeyOverlay = v, Run = ToggleOverlay },
            new Act { Key = "taskbar", Name = "Включить или выключить показатели на панели задач", Sub = "То же, что переключатель «Показатели на панели задач»",
                Get = s => s.HotkeyTaskbar, Set = (s, v) => s.HotkeyTaskbar = v, Run = ToggleTaskbar },
        };
        public const string TakenSub = "Это сочетание занято другой программой или Windows: здесь оно не сработает";

        static Settings settings;
        static Sink sink;
        static bool suspended;

        // the overlay was switched by its key: the switches that show it (Settings, the mini panel) read it again
        public static event Action OverlaySwitched;
        public static event Action TaskbarSwitched; // the same for the readings in the taskbar

        sealed class Sink : NativeWindow
        {
            public Sink() { CreateHandle(new CreateParams { Caption = "Red Tune hot keys", Parent = new IntPtr(-3) }); } // a message-only window
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x0312) // WM_HOTKEY
                {
                    int id = (int)m.WParam;
                    if (id >= 0 && id < Acts.Length) try { Acts[id].Run(); } catch (Exception ex) { Store.Log("горячая клавиша «" + Acts[id].Key + "»: " + ex.Message); }
                    return;
                }
                base.WndProc(ref m);
            }
        }

        // on the main thread: the messages of the combinations come to the thread that registered them
        public static void Init(Settings s)
        {
            settings = s;
            sink = new Sink();
            Apply();
            Application.ApplicationExit += (o, e) => { try { Release(); sink.DestroyHandle(); } catch { } };
        }

        public static IntPtr Window { get { return sink != null ? sink.Handle : IntPtr.Zero; } }

        static void Release() { if (sink != null) for (int i = 0; i < Acts.Length; i++) UnregisterHotKey(sink.Handle, i); }

        // the combinations of the settings, registered anew (after a change, and when picking another one ends)
        public static void Apply()
        {
            if (sink == null || settings == null) return;
            Release();
            for (int i = 0; i < Acts.Length; i++)
            {
                int c = Acts[i].Get(settings);
                Acts[i].Taken = false;
                if (c == 0 || suspended) continue;
                // 0x4000: held down, the combination counts once
                if (RegisterHotKey(sink.Handle, i, (uint)(c >> 16) | 0x4000, (uint)(c & 0xFFFF))) continue;
                Acts[i].Taken = true;
                Store.Log("горячая клавиша «" + Acts[i].Key + "»: " + Text(c) + " не зарегистрировалась (ошибка " + Marshal.GetLastWin32Error() + ")");
            }
        }

        // while a combination is being picked in Settings none of them is registered: a registered one never reaches
        // the window as a key press, so it could not be picked again or given to the other action
        public static void Suspend(bool on) { if (suspended == on) return; suspended = on; Apply(); }

        // ---------- what the keys do ----------

        // the device after the default one, in the order of the mini panel's list; null: there is none to go to
        public static SoundDevice NextDevice(List<SoundDevice> all)
        {
            var list = all.OrderBy(d => d.Full, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (list.Count < 2) return null;
            return list[(list.FindIndex(d => d.Default) + 1) % list.Count];
        }

        public static string ShortName(List<SoundDevice> all, SoundDevice d) { return all.Count(x => x.Name == d.Name) > 1 ? d.Full : d.Name; }

        static void NextOutput()
        {
            var all = AudioFx.Devices();
            var next = NextDevice(all);
            if (next == null)
            {
                var only = all.FirstOrDefault(d => d.Default) ?? all.FirstOrDefault();
                Osd.Show("output", only != null ? "Устройство вывода одно: " + ShortName(all, only) : "Нет устройств вывода звука");
                return;
            }
            var why = AudioFx.SetDefault(next.Id);
            if (why != null) { Store.Log("горячая клавиша: устройство вывода: " + why); Osd.Show("output", "Устройство вывода не переключилось", false, true); return; }
            Store.Log("горячая клавиша: устройство вывода → " + next.Full);
            Osd.Show("output", "Вывод звука: " + ShortName(all, next));
        }

        static void ToggleOverlay()
        {
            settings.OverlayOn = !settings.OverlayOn;
            Store.SaveSettings(settings);
            Overlay.Preview(); // switched on: seen for a few seconds whatever is on screen, as from the switch in Settings
            Overlay.Apply();
            Osd.Show("overlay", settings.OverlayOn ? "Оверлей включён" : "Оверлей выключен", false, !settings.OverlayOn);
            var h = OverlaySwitched; if (h != null) h();
        }

        static void ToggleTaskbar()
        {
            settings.TaskbarOn = !settings.TaskbarOn;
            Store.SaveSettings(settings);
            TaskbarBar.Apply();
            Osd.Show("taskbar", settings.TaskbarOn ? "Показатели на панели задач включены" : "Показатели на панели задач выключены", false, !settings.TaskbarOn);
            var h = TaskbarSwitched; if (h != null) h();
        }

        // ---------- a combination as a number and as text ----------

        public static int Make(int mods, int vk) { return (mods & 15) << 16 | (vk & 0xFFFF); }

        // Ctrl, Alt and Shift as WinForms knows them; the Win key is followed by the box itself while it waits
        // (18.12: the program asks Windows for no key's state by a call of its own — Microsoft's file check took the
        // first 0.5.17 build, with that call and the taskbar's window together, for a threat)
        public static Func<int> ModsNow = () =>
        {
            var k = Control.ModifierKeys; int m = 0;
            if ((k & Keys.Control) != 0) m |= Ctrl;
            if ((k & Keys.Alt) != 0) m |= Alt;
            if ((k & Keys.Shift) != 0) m |= Shift;
            return m;
        };

        public static bool IsModifier(int vk) { return vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0x5B || vk == 0x5C || vk >= 0xA0 && vk <= 0xA5; }

        // what can be a combination: a key with Ctrl, Alt or Win; F1–F24, Pause and Scroll Lock also alone or with Shift.
        // A letter alone or with Shift is not one: it would stop being typed in every program.
        public static bool Valid(int mods, int vk)
        {
            if (vk <= 0 || vk > 0xFE || IsModifier(vk) || Name(vk) == null) return false;
            if ((mods & (Ctrl | Alt | Win)) != 0) return true;
            return vk >= 0x70 && vk <= 0x87 || vk == 0x13 || vk == 0x91;
        }

        public static bool Valid(int combo) { return combo == 0 || Valid(combo >> 16, combo & 0xFFFF); }

        static readonly Dictionary<int, string> Names = new Dictionary<int, string>
        {
            { 0x08, "Backspace" }, { 0x09, "Tab" }, { 0x0D, "Enter" }, { 0x13, "Pause" }, { 0x14, "Caps Lock" }, { 0x20, "Space" }, { 0x21, "Page Up" }, { 0x22, "Page Down" },
            { 0x23, "End" }, { 0x24, "Home" }, { 0x25, "←" }, { 0x26, "↑" }, { 0x27, "→" }, { 0x28, "↓" }, { 0x2C, "Print Screen" }, { 0x2D, "Insert" }, { 0x2E, "Delete" },
            { 0x6A, "Num *" }, { 0x6B, "Num +" }, { 0x6D, "Num -" }, { 0x6E, "Num ." }, { 0x6F, "Num /" }, { 0x90, "Num Lock" }, { 0x91, "Scroll Lock" },
            { 0xBA, ";" }, { 0xBB, "=" }, { 0xBC, "," }, { 0xBD, "-" }, { 0xBE, "." }, { 0xBF, "/" }, { 0xC0, "`" }, { 0xDB, "[" }, { 0xDC, "\\" }, { 0xDD, "]" }, { 0xDE, "'" },
        };

        // the key as it is printed on a keyboard (the Latin letter whatever the layout); null: not a key for a combination
        public static string Name(int vk)
        {
            if (vk >= 'A' && vk <= 'Z' || vk >= '0' && vk <= '9') return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
            string n; return Names.TryGetValue(vk, out n) ? n : null;
        }

        public static string Text(int combo)
        {
            if (combo == 0) return "";
            int mods = combo >> 16, vk = combo & 0xFFFF;
            var sb = new StringBuilder();
            if ((mods & Ctrl) != 0) sb.Append("Ctrl + ");
            if ((mods & Alt) != 0) sb.Append("Alt + ");
            if ((mods & Shift) != 0) sb.Append("Shift + ");
            if ((mods & Win) != 0) sb.Append("Win + ");
            return sb.Append(Name(vk) ?? "0x" + vk.ToString("X2")).ToString();
        }

        // --hotkey-check <file>: the combinations as numbers and text, what may be one, the box that picks them, the
        // settings file there and back (in a folder of its own: the real settings are not touched), the next device
        public static string Check()
        {
            var sb = new StringBuilder();
            Action<bool, string> line = (ok, what) => sb.AppendLine((ok ? "ok   " : "FAIL ") + what);
            int c = Make(Ctrl | Alt, 'S');
            line(Text(c) == "Ctrl + Alt + S", "text of Ctrl+Alt+S: " + Text(c));
            line(Text(Make(Ctrl | Alt | Shift | Win, 0x7A)) == "Ctrl + Alt + Shift + Win + F11", "all four modifiers and F11: " + Text(Make(15, 0x7A)));
            line(Text(Make(0, 0x91)) == "Scroll Lock" && Text(Make(Alt, 0xC0)) == "Alt + `" && Text(Make(Win, 0x67)) == "Win + Num 7", "keys with names of their own");
            line(Valid(Ctrl, 'A') && Valid(Alt, 0x20) && Valid(Win, 0x25) && Valid(0, 0x75) && Valid(Shift, 0x75) && Valid(0, 0x13), "a key with Ctrl / Alt / Win, an F key alone or with Shift, Pause");
            line(!Valid(0, 'A') && !Valid(Shift, 'A') && !Valid(Ctrl, 0x11) && !Valid(Ctrl | Alt, 0x10) && !Valid(Ctrl, 0x5B) && !Valid(0, 0x20) && !Valid(Ctrl, 0xB3), "not a combination: a letter alone or with Shift, modifiers only, Space alone, a media key");
            line(Valid(0) && Valid(c) && !Valid(Make(Shift, 'A')), "the same for the numbers kept in the settings");

            // the box: a click starts the picking, keys go to it through the message filter
            int mods = 0; var real = ModsNow; ModsNow = () => mods;
            var was = settings; settings = null; // nothing is registered from here
            try
            {
                using (var box = new HotkeyBox(0))
                {
                    int changes = 0; box.Changed += (o, e) => changes++;
                    Func<int, int, bool> key = (msg, vk) => { var m = Message.Create(IntPtr.Zero, msg, (IntPtr)vk, IntPtr.Zero); return box.PreFilterMessage(ref m); };
                    line(box.Text == HotkeyBox.None && !box.Listening, "empty: «" + box.Text + "»");
                    box.Begin();
                    line(box.Listening && box.Text == HotkeyBox.Ask, "a click: «" + box.Text + "»");
                    mods = 0; key(0x100, 'Q');
                    line(box.Listening && box.Combo == 0, "a letter alone is not taken, the box still waits");
                    mods = Ctrl; key(0x100, 0x11); mods = Ctrl | Shift; key(0x100, 0x10);
                    line(box.Listening && box.Combo == 0, "Ctrl and Shift going down: still waits");
                    bool eaten = key(0x100, 0x7B);
                    line(eaten && !box.Listening && box.Combo == Make(Ctrl | Shift, 0x7B) && box.Text == "Ctrl + Shift + F12" && changes == 1, "Ctrl+Shift+F12 taken: «" + box.Text + "», one change");
                    box.Begin(); mods = 0; key(0x100, 0x1B);
                    line(!box.Listening && box.Combo == Make(Ctrl | Shift, 0x7B) && changes == 1, "Esc: the old combination stays");
                    box.Begin(); mods = Alt; key(0x104, 'O');
                    line(box.Combo == Make(Alt, 'O') && changes == 2, "Alt+O (a system key message): «" + box.Text + "»");
                    box.Begin(); mods = 0; key(0x100, 0x08);
                    line(!box.Listening && box.Combo == 0 && box.Text == HotkeyBox.None && changes == 3, "Backspace: no combination");
                    box.Begin(); mods = 0; key(0x100, 0x5B); key(0x100, 0x25);
                    line(box.Combo == Make(Win, 0x25) && box.Text == "Win + ←" && changes == 4, "the Win key held and an arrow: «" + box.Text + "»");
                    box.Begin(); key(0x100, 0x5C); key(0x101, 0x5C); key(0x100, 'K');
                    line(box.Listening && box.Combo == Make(Win, 0x25), "the Win key let go before a letter: not taken");
                    key(0x100, 0x08); changes = 3;
                    box.Begin();
                    var click = Message.Create(new IntPtr(1), 0x201, IntPtr.Zero, IntPtr.Zero);
                    bool passed = !box.PreFilterMessage(ref click);
                    line(passed && !box.Listening && changes == 3, "a click elsewhere ends the picking and goes on to what was clicked");
                    box.Set(c);
                    line(box.Combo == c && box.Text == "Ctrl + Alt + S" && changes == 3, "set from code: no change event");
                }
            }
            catch (Exception ex) { line(false, "the box: " + ex.Message); }
            finally { ModsNow = real; settings = was; }

            // the settings file, in a folder of its own
            string dataWas = Store.DataDir, tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RedTune-hotkey-check-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            try
            {
                Store.DataDir = tmp;
                var s = new Settings { HotkeySound = Make(Ctrl | Alt, 'S'), HotkeyOverlay = Make(Win | Shift, 0x7A), HotkeyTaskbar = Make(Alt, 0x33), TaskbarOn = true, TaskbarItems = "ct,nd" };
                Store.SaveSettings(s);
                var r = Store.LoadSettings();
                line(r.HotkeySound == s.HotkeySound && r.HotkeyOverlay == s.HotkeyOverlay && r.HotkeyTaskbar == s.HotkeyTaskbar, "saved and read back: " + Text(r.HotkeySound) + ", " + Text(r.HotkeyOverlay) + ", " + Text(r.HotkeyTaskbar));
                line(r.TaskbarOn && r.TaskbarItems == "ct,nd", "the taskbar's switch and values saved and read back: " + r.TaskbarItems);
                System.IO.File.AppendAllText(System.IO.Path.Combine(tmp, "settings.ini"), "HotkeySound=" + Make(Shift, 'A') + "\r\nHotkeyOverlay=abc\r\n");
                r = Store.LoadSettings();
                line(r.HotkeySound == 0 && r.HotkeyOverlay == s.HotkeyOverlay, "a number that is no combination is read as none, a broken line is skipped");
                var fresh = new Settings();
                line(fresh.HotkeySound == 0 && fresh.HotkeyOverlay == 0 && fresh.HotkeyTaskbar == 0 && !fresh.TaskbarOn, "a new install: no combinations, nothing on the taskbar");
            }
            catch (Exception ex) { line(false, "the settings file: " + ex.Message); }
            finally { Store.DataDir = dataWas; try { System.IO.Directory.Delete(tmp, true); } catch { } }

            // the next device: made-up lists (nothing is switched)
            Func<string, string, bool, SoundDevice> dev = (n, a, d) => new SoundDevice { Id = Guid.NewGuid(), Name = n, Adapter = a, Default = d };
            var three = new List<SoundDevice> { dev("Наушники", "Buds", false), dev("Динамики", "Realtek", true), dev("Монитор", "HDMI", false) };
            line(NextDevice(three).Name == "Монитор", "after «Динамики» comes «" + NextDevice(three).Name + "» (by name: Динамики, Монитор, Наушники)");
            three[1].Default = false; three[0].Default = true;
            line(NextDevice(three).Name == "Динамики", "after the last one the first: «" + NextDevice(three).Name + "»");
            line(NextDevice(new List<SoundDevice> { dev("Динамики", "Realtek", true) }) == null && NextDevice(new List<SoundDevice>()) == null, "one device or none: nothing to switch to");
            var twins = new List<SoundDevice> { dev("Динамики", "Realtek", true), dev("Динамики", "USB", false) };
            line(ShortName(twins, twins[1]) == "Динамики (USB)" && ShortName(three, three[1]) == "Динамики", "two devices of one name are told by their adapter");
            try { var live = AudioFx.Devices(); var n = NextDevice(live); sb.AppendLine("     here: " + live.Count + " devices, now «" + string.Join("", live.Where(d => d.Default).Select(d => d.Full)) + "», next «" + (n != null ? n.Full : "—") + "»"); } catch { }
            return sb.ToString();
        }
    }

    // the button of a row in Settings → «Горячие клавиши»: shows the combination; a click, and the next combination
    // pressed becomes it. Esc leaves it as it was, Backspace or Delete takes it away, a click elsewhere ends the picking.
    // The program's own controls never have the keyboard, so the keys are taken from the thread's messages while it waits.
    class HotkeyBox : FlatButton, IMessageFilter
    {
        public const string None = "Не задано", Ask = "Нажмите сочетание…";
        public int Combo { get; private set; }
        public bool Listening { get; private set; }
        public event EventHandler Changed;
        Form form;
        bool win; // a Win key went down while the box waits and has not come up yet

        public HotkeyBox(int combo) : base(None)
        {
            Combo = combo; MinWidth = Theme.S(176); Label();
            Click += (s, e) => { if (Listening) End(); else Begin(); };
        }

        void Label() { Primary = Listening; Text = Listening ? Ask : Combo == 0 ? None : Hotkeys.Text(Combo); Invalidate(); }

        // from code: no event
        public void Set(int combo) { Combo = combo; Label(); }

        public void Begin()
        {
            if (Listening) return;
            Listening = true; win = false; Label();
            Hotkeys.Suspend(true);
            Application.AddMessageFilter(this);
            form = FindForm();
            if (form != null) form.Deactivate += Away;
        }

        void Away(object s, EventArgs e) { End(); }

        public void End()
        {
            if (!Listening) return;
            Listening = false; Label();
            Application.RemoveMessageFilter(this);
            if (form != null) { form.Deactivate -= Away; form = null; }
            Hotkeys.Suspend(false);
        }

        void Take(int combo) { Combo = combo; End(); var h = Changed; if (h != null) h(this, EventArgs.Empty); }

        public bool PreFilterMessage(ref Message m)
        {
            if (!Listening) return false;
            switch (m.Msg)
            {
                case 0x100: case 0x104: // a key going down (0x104: with Alt)
                    int vk = (int)m.WParam & 0xFFFF;
                    if (vk == 0x5B || vk == 0x5C) { win = true; return true; }
                    int mods = Hotkeys.ModsNow() | (win ? Hotkeys.Win : 0);
                    if (mods == 0 && vk == 0x1B) { End(); return true; }
                    if (mods == 0 && (vk == 0x08 || vk == 0x2E)) { Take(0); return true; }
                    if (Hotkeys.Valid(mods, vk)) Take(Hotkeys.Make(mods, vk));
                    return true;
                case 0x101: case 0x105: // a key coming up
                    int up = (int)m.WParam & 0xFFFF;
                    if (up == 0x5B || up == 0x5C) win = false;
                    return true;
                case 0x102: case 0x106: return true; // the keys' other messages go nowhere meanwhile
                case 0x201: case 0x204: case 0x207: case 0xA1: case 0xA4: // a mouse button elsewhere: the picking is over
                    if (!IsHandleCreated || m.HWnd != Handle) End();
                    return false;
            }
            return false;
        }

        protected override void OnParentVisibleChanged(EventArgs e) { base.OnParentVisibleChanged(e); if (!Visible) End(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) End(); }
        protected override void Dispose(bool disposing) { if (disposing) End(); base.Dispose(disposing); }
    }
}
