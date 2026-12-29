using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RedTune
{
    // «Очистка»: programs (the «Как после загрузки» button with its white («Белый список») / black («Чёрный список») lists, moved here
    // from «Главная» and «Настройки») and files (a scan of what can be deleted, by category; only ticked ones are deleted).
    class CleanPage : Page
    {
        readonly Settings s;
        readonly TabbedRows clean;
        readonly Row filesRow;
        readonly FlatButton scanBtn = new FlatButton("Сканировать"), deleteBtn = new FlatButton("Удалить выбранное", true);
        readonly List<Tuple<JunkCategory, Row, Toggle>> cats = new List<Tuple<JunkCategory, Row, Toggle>>();
        readonly Dictionary<JunkCategory, Pill> sizes = new Dictionary<JunkCategory, Pill>(); // the size found, on the right
        bool scanning, scanned;

        public CleanPage(Settings s)
        {
            this.s = s;
            tabs = Add(new PageTabs(tab, "Оперативная память", "Файлы на диске", "Удаление программ"), 0);
            tabs.Picked += i => { tabs.Selected = i; ShowTab(i); };
            int first = Controls.Count;

            var cleanBtn = new FlatButton("Очистить");
            var pickBtn = new FlatButton("Выборочная очистка"); // 29.12: the screen with the programs to choose from (ShowPick)
            cleanRow = Row("Очистка памяти", CleanSub, pickBtn, cleanBtn); // 16.11: was «Как после загрузки», a name that said little
            pickBtn.Click += (o, e) => ShowPick();
            // the two as wide as each other, in any language (a switch of it sets their texts anew)
            Action even = () => { int wide = Math.Max(pickBtn.NaturalWidth, cleanBtn.NaturalWidth); pickBtn.MinWidth = wide; cleanBtn.MinWidth = wide; };
            pickBtn.TextChanged += (o, e) => even(); cleanBtn.TextChanged += (o, e) => even(); even();
            cleanBtn.Click += (o, e) => CleanUp(cleanBtn);
            clean = Add(new TabbedRows("Белый список", "Чёрный список"));
            clean.Resized += Relayout;
            FillClean(0); FillClean(1);
            Group(0, first); first = Controls.Count;

            // 23.11: «Правила» — the ages, «never touch», the user's own folders (JunkRules.cs); after a change the rows are made
            // again and the disk scanned again
            var junkRulesBtn = new FlatButton("Правила");
            filesRow = Row("Ненужные файлы", FilesSub, scanBtn, junkRulesBtn, deleteBtn);
            deleteBtn.Enabled = false;
            scanBtn.Click += (o, e) => ScanFiles();
            deleteBtn.Click += (o, e) => DeleteFiles();
            junkRulesBtn.Click += (o, e) => { if (!scanning && JunkRulesDialog.Edit(FindForm())) RebuildCats(); };
            foreach (var c in Junk.Categories()) MakeCat(c, null);
            Group(1, first); first = Controls.Count;

            // removing programs: the uninstaller, then what it left; leftovers of programs removed earlier
            search.Width = Theme.S(260);
            var orphansBtn = new FlatButton("Хвосты удалённых");
            var rulesBtn = new FlatButton("Правила"); // 22.11: what the search looks for and what it never touches (UninstRules.cs)
            // 23.11: the order — by name, or by the install date (Uninst.InstallDate), kept in the settings
            sortBtn.Set(new[] { "По имени", "Сначала новые", "Сначала старые" }, Math.Max(0, Math.Min(2, s.AppsSort)));
            sortBtn.Changed += (o, e) => { s.AppsSort = sortBtn.Index; Store.SaveSettings(s); if (apps != null && !busyApps) ShowApps(apps); };
            appsRow = Row("Установленные программы", "Загружаю список…", search, sortBtn, orphansBtn, rulesBtn);
            search.Box.TextChanged += (o, e) => Filter();
            orphansBtn.Click += (o, e) => FindOrphans(orphansBtn);
            rulesBtn.Click += (o, e) => UninstRulesDialog.Edit(FindForm());
            Group(2, first); // the program rows join it as they load (Filter shows them only on this tab)
            first = Controls.Count;
            MakeRunning();
            Group(3, first); // not a tab: opened by «Выборочная очистка»

            ShowTab(tab);
            // the screen of the choice is there only while it is used: another page or the tray closes it
            VisibleChanged += (o, e) => { if (Visible) Load(tab); else if (picking && !Disposing && !IsDisposed) ShowTab(tab); };
        }

        // a category's row: the size found and its switch (before: where it goes when the rows are made again, null at the start)
        void MakeCat(JunkCategory c, Control before)
        {
            var t = new Toggle(); t.Set(c.DefaultOn && !c.InfoOnly); t.Enabled = false;
            var size = new Pill(); size.Set("…", PillKind.Muted); sizes[c] = size;
            var row = before == null ? Row(c.Name, c.Sub, size, t) : InsertBefore(before, new Row(c.Name, c.Sub, size, t));
            if (c.InfoOnly) t.Visible = false;
            t.CheckedChanged += (o, e) => UpdateTotal();
            cats.Add(Tuple.Create(c, row, t));
            if (before != null) { groups[1].Add(row); row.Visible = tab == 1; }
        }

        // the rules changed: the rows of the categories made again (the switches keep what they were, by key), then a new scan
        void RebuildCats()
        {
            var was = cats.ToDictionary(x => x.Item1.Key, x => x.Item3.Checked);
            foreach (var x in cats) { groups[1].Remove(x.Item2); Remove(x.Item2); }
            cats.Clear(); sizes.Clear();
            foreach (var c in Junk.Categories())
            {
                MakeCat(c, appsRow);
                bool on; if (was.TryGetValue(c.Key, out on)) cats[cats.Count - 1].Item3.Set(on);
            }
            scanned = false; deleteBtn.Enabled = false;
            Relayout();
            ScanFiles();
        }

        // ---------- tabs: «Оперативная память» | «Файлы на диске» | «Удаление программ» ----------

        static int tab; // the last one open, kept while the app runs
        readonly PageTabs tabs;
        readonly List<Control>[] groups = { new List<Control>(), new List<Control>(), new List<Control>(), new List<Control>() };

        void Group(int g, int from) { for (int i = from; i < Controls.Count; i++) groups[g].Add(Controls[i]); }

        void ShowTab(int i) { picking = false; Open(i); }

        bool picking; // the screen of «Выборочная очистка» is open instead of the tab «Оперативная память»
        void Open(int i)
        {
            tab = i;
            int now = picking ? 3 : i;
            SuspendLayout();
            for (int g = 0; g < groups.Length; g++) foreach (var c in groups[g]) c.Visible = g == now;
            AutoScrollPosition = new System.Drawing.Point(0, 0);
            ResumeLayout();
            Filter(); // the program rows, then the layout
            PlaceRunning();
            if (Visible) Load(i);
        }

        // the slow parts start when their tab is first opened: the disk scan, the list of programs
        void Load(int i)
        {
            if (i == 0) CheckLists(); // every time: a program may have been removed since
            if (picking) LoadRunning(); // every time: programs come and go
            if (i == 1 && !scanned && !scanning) ScanFiles();
            if (i == 2 && apps == null && !loadingApps) { loadingApps = true; LoadApps(); }
        }
        bool loadingApps;

        // ---------- removing programs ----------

        readonly Dist.SearchBox search = new Dist.SearchBox("Найти программу");
        readonly Row appsRow;
        readonly DropButton sortBtn = new DropButton();
        List<InstalledApp> apps;
        readonly List<Tuple<InstalledApp, Row>> appRows = new List<Tuple<InstalledApp, Row>>();
        bool busyApps;

        void LoadApps()
        {
            Task.Run(() =>
            {
                // 22.11 (the user: the list took long): the programs from the registry at once, the apps from Microsoft Store
                // (PowerShell, about a second) added when they are read
                List<InstalledApp> list = null;
                try { list = Uninst.List(false); } catch (Exception ex) { Store.Log("удаление программ: список: " + ex.Message); list = new List<InstalledApp>(); }
                try { BeginInvoke((Action)(() => { ShowApps(list); appsRow.SetSub(appsRow.Sub + " · ищу приложения Store…"); })); } catch { }
                List<InstalledApp> store;
                try { store = Uninst.StoreApps().ToList(); } catch (Exception ex) { Store.Log("удаление программ: приложения Store: " + ex.Message); store = new List<InstalledApp>(); }
                var both = Uninst.Tidy(list.Concat(store).ToList());
                // (rows made anew under a removal going on would lose the one it reports to; its end loads the list again)
                try { BeginInvoke((Action)(() => { if (!busyApps) ShowApps(both); else appsRow.SetSub(appsRow.Sub.Replace(" · ищу приложения Store…", "")); })); } catch { }
            });
        }

        void ShowApps(List<InstalledApp> list)
        {
            list = Sorted(list);
            apps = list;
            // 23.11: the rows of programs still there are kept and only put in the new order (the list comes twice at the
            // start — the registry, then with the Store apps — and once more for every sort: 262 windows made each time,
            // ~0.17 s); a row's text is set again, a removal may have left its own words in it
            var old = appRows.ToDictionary(t => AppKey(t.Item1), t => t.Item2, StringComparer.OrdinalIgnoreCase);
            var keep = new HashSet<string>(list.Select(AppKey), StringComparer.OrdinalIgnoreCase);
            SuspendLayout();
            foreach (var kv in old.Where(kv => !keep.Contains(kv.Key)).ToList()) { Remove(kv.Value); old.Remove(kv.Key); }
            appRows.Clear();
            foreach (var a in list)
            {
                Row was;
                if (old.TryGetValue(AppKey(a), out was)) { if (!busyApps) was.SetSub(AppSub(a)); appRows.Add(Tuple.Create(a, was)); continue; }
                var btn = new FlatButton("Удалить…");
                var app = a;
                var where = AppFolder(a);
                Row row;
                if (where != null)
                {
                    var open = FolderButton();
                    open.Click += (o, e) => Reveal(where, null);
                    row = Row(a.Name, AppSub(a), open, btn);
                }
                else row = Row(a.Name, AppSub(a), btn);
                btn.Click += (o, e) => UninstallApp(app, row, btn);
                appRows.Add(Tuple.Create(a, row));
            }
            ResumeLayout();
            Reorder(appRows.Select(t => (Control)t.Item2).ToList());
            appsRow.SetSub(list.Count + " " + Plural(list.Count, "программа", "программы", "программ") + " · удаляются вместе с хвостами");
            Filter();
        }

        // by name (Uninst.Tidy already gives that), or by the date; programs without one go last either way
        List<InstalledApp> Sorted(List<InstalledApp> list)
        {
            var byName = list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);
            if (s.AppsSort == 1) return byName.OrderBy(a => a.Date.Length == 8 ? 0 : 1).ThenByDescending(a => a.Date, StringComparer.Ordinal).ToList();
            if (s.AppsSort == 2) return byName.OrderBy(a => a.Date.Length == 8 ? 0 : 1).ThenBy(a => a.Date, StringComparer.Ordinal).ToList();
            return byName.ToList();
        }

        // one program across reloads: its uninstall key, or its package for a Store app
        static string AppKey(InstalledApp a) { return a.IsStore ? "pkg|" + a.Package : a.KeyPath; }

        static string AppSub(InstalledApp a)
        {
            var parts = new List<string>();
            if (a.Publisher.Length > 0) parts.Add(a.Publisher);
            if (a.Version.Length > 0) parts.Add(a.Version);
            if (a.SizeKb > 0) parts.Add(Junk.Size(a.SizeKb * 1024));
            DateTime d;
            if (a.Date.Length == 8 && DateTime.TryParseExact(a.Date, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out d)) parts.Add(d.ToString("dd.MM.yyyy"));
            return string.Join(" · ", parts);
        }

        void Filter()
        {
            var q = search.Box.Text.Trim();
            Batch(() =>
            {
                foreach (var t in appRows)
                    t.Item2.Visible = tab == 2 && (q.Length == 0 || t.Item1.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || t.Item1.Publisher.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            });
        }

        void UninstallApp(InstalledApp a, Row row, FlatButton btn)
        {
            if (busyApps) return;
            // 22.11: an app from Microsoft Store is removed by Windows itself, without a window of its own
            string ask = a.IsStore
                ? "Удалить «" + a.Name + "»?\n\nЭто приложение из Microsoft Store: Windows удалит его сама, вместе с его данными в папке приложения. " +
                  "Потом Red Tune найдёт, что осталось (папки настроек, пакеты, которые оно поставило с собой), и покажет список — удалится только отмеченное."
                : "Удалить «" + a.Name + "»?\n\nСначала откроется её собственный деинсталлятор — пройдите его как обычно. " +
                  "Потом Red Tune найдёт, что осталось (папки, записи реестра, ярлыки, автозапуск), и покажет список — удалится только отмеченное.";
            if (!ConfirmDialog.Ask(FindForm(), "Удаление программы", ask, "Удалить", "Отмена")) return;
            busyApps = true; btn.Enabled = false; row.SetSub(a.IsStore ? "Windows удаляет приложение…" : "Идёт удаление — пройдите окно деинсталлятора…");
            Task.Run(() =>
            {
                string err = null;
                try { Uninst.RunUninstaller(a, () => false); } catch (Exception ex) { err = ex.Message; }
                bool still = Uninst.StillInstalled(a);
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (err != null) { busyApps = false; btn.Enabled = true; row.SetSub((a.IsStore ? "Windows не удалила приложение: " : "Не удалось запустить деинсталлятор: ") + err); return; }
                        bool forgotten = false;
                        if (still)
                        {
                            forgotten = ConfirmDialog.Ask(FindForm(), "Удаление программы", "«" + a.Name + "» всё ещё в списке установленных. Удаление прошло, но запись осталась, или его отменили?",
                                "Прошло — искать хвосты", "Отменили");
                            if (!forgotten) { busyApps = false; btn.Enabled = true; row.SetSub(AppSub(a)); return; }
                        }
                        row.SetSub("Ищу хвосты…");
                        Task.Run(() =>
                        {
                            List<Leftover> left;
                            try { left = Uninst.Leftovers(a, forgotten); } catch (Exception ex) { left = new List<Leftover>(); Store.Log("удаление программ: хвосты: " + ex.Message); }
                            try { BeginInvoke((Action)(() => OfferLeftovers(a, row, left, () => { busyApps = false; btn.Enabled = true; LoadApps(); }))); } catch { busyApps = false; }
                        });
                    }));
                }
                catch { busyApps = false; }
            });
        }

        // the list with ticks, then the removal in the background; done() refreshes the page
        void OfferLeftovers(InstalledApp a, Row row, List<Leftover> left, Action done)
        {
            if (left.Count == 0) { row.SetSub("Удалена, хвостов не найдено"); done(); return; }
            var picked = PickDialog.Pick(FindForm(), "Хвосты «" + a.Name + "»", "Что осталось после удаления. Файлы и папки уйдут в корзину, остальное удаляется сразу. Здесь только то, что точно принадлежало программе: " +
                "системное Windows и то, от чего могут зависеть другие программы, не предлагается. Снимите галочку с того, что нужно оставить.", left, "Удалить отмеченное");
            if (picked == null || picked.Count == 0) { row.SetSub("Удалена · хвосты оставлены"); done(); return; }
            row.SetSub("Убираю хвосты…");
            Task.Run(() =>
            {
                var result = Uninst.Remove(picked, a.Name);
                try { BeginInvoke((Action)(() => { appsRow.SetSub("«" + a.Name + "»: " + result); done(); })); } catch { }
            });
        }

        void FindOrphans(FlatButton btn)
        {
            if (apps == null || busyApps) return;
            busyApps = true; btn.Enabled = false; appsRow.SetSub("Ищу хвосты удалённых программ…");
            Task.Run(() =>
            {
                List<Leftover> found;
                try { found = Uninst.Orphans(apps); } catch (Exception ex) { found = new List<Leftover>(); Store.Log("удаление программ: старые хвосты: " + ex.Message); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        busyApps = false; btn.Enabled = true;
                        if (found.Count == 0) { appsRow.SetSub("Хвостов удалённых программ не найдено"); return; }
                        var picked = PickDialog.Pick(FindForm(), "Хвосты удалённых программ", "Что осталось от удалённых программ: правила брандмауэра для программ, которых уже нет, учётные записи и пакеты, которые программы создали для себя, " +
                            "и папки в AppData, ProgramData и Program Files без своей программы (не менялись столько, сколько задано в «Правилах» или названы как найденное выше). " +
                            "Это подсказка, а не точный ответ: ничего не отмечено — отметьте то, что узнаёте. Папки уходят в корзину, остальное удаляется сразу; учётная запись — вместе с её профилем.", found, "Удалить отмеченное");
                        if (picked == null || picked.Count == 0) { appsRow.SetSub("Найдено " + found.Count + " · ничего не удалено"); return; }
                        appsRow.SetSub("Удаляю…");
                        Task.Run(() =>
                        {
                            var result = Uninst.Remove(picked, "старые хвосты");
                            try { BeginInvoke((Action)(() => appsRow.SetSub(result))); } catch { }
                        });
                    }));
                }
                catch { busyApps = false; }
            });
        }

        const string FilesSub = "Временные файлы, кэши и отчёты, которые Windows и программы создадут заново. Удаляется только отмеченное";

        void ScanFiles()
        {
            if (scanning || !IsHandleCreated) return;
            scanning = true; scanBtn.Enabled = deleteBtn.Enabled = false;
            filesRow.SetSub("Сканирую…");
            foreach (var t in cats) { t.Item3.Enabled = false; sizes[t.Item1].Set("…", PillKind.Muted); }
            Task.Run(() =>
            {
                foreach (var t in cats)
                {
                    try { Junk.Scan(t.Item1); } catch { }
                    var item = t;
                    try { BeginInvoke((Action)(() => ShowCategory(item))); } catch { }
                }
                try { BeginInvoke((Action)(() => { scanning = false; scanned = true; scanBtn.Enabled = true; UpdateTotal(); if (lastResult != null) { filesRow.SetSub(lastResult); lastResult = null; } })); } catch { scanning = false; }
            });
        }

        void ShowCategory(Tuple<JunkCategory, Row, Toggle> t)
        {
            var c = t.Item1;
            sizes[c].Set(c.Bytes > 0 ? Junk.Size(c.Bytes) : "пусто", c.Bytes > 0 && !c.InfoOnly ? PillKind.Warn : PillKind.Muted);
            t.Item3.Enabled = !c.InfoOnly && c.Bytes > 0;
            t.Item2.Enabled = c.Bytes > 0 || c.InfoOnly;
        }

        IEnumerable<Tuple<JunkCategory, Row, Toggle>> Picked { get { return cats.Where(t => !t.Item1.InfoOnly && t.Item3.Checked && t.Item1.Bytes > 0); } }

        void UpdateTotal()
        {
            if (!scanned || scanning) return;
            long all = cats.Where(t => !t.Item1.InfoOnly).Sum(t => t.Item1.Bytes), picked = Picked.Sum(t => t.Item1.Bytes);
            filesRow.SetSub(all == 0 ? "Удалять нечего" : "Найдено " + Junk.Size(all) + " · отмечено " + Junk.Size(picked));
            deleteBtn.Enabled = picked > 0;
        }

        void DeleteFiles()
        {
            var picked = Picked.ToList();
            if (picked.Count == 0) return;
            var text = "Удалить " + Junk.Size(picked.Sum(t => t.Item1.Bytes)) + "?\n\n" + string.Join("\n", picked.Select(t => "• " + t.Item1.Name + " — " + Junk.Size(t.Item1.Bytes))) +
                "\n\nФайлы, занятые программами, пропустятся. Корзину вернуть будет нельзя.";
            if (!ConfirmDialog.Ask(FindForm(), "Очистка", text, "Удалить", "Отмена")) return;
            scanning = true; scanBtn.Enabled = deleteBtn.Enabled = false;
            filesRow.SetSub("Удаляю…");
            foreach (var t in cats) t.Item3.Enabled = false;
            Task.Run(() =>
            {
                long freed = 0; int busy = 0;
                foreach (var t in picked)
                {
                    int skipped = 0;
                    try { freed += Junk.Clean(t.Item1, out skipped); } catch { }
                    busy += skipped;
                }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        scanning = false; scanned = false;
                        lastResult = "Освобождено " + Junk.Size(freed) + (busy > 0 ? " · " + busy + " " + Plural(busy, "файл занят", "файла заняты", "файлов заняты") + " программами" : "");
                        ScanFiles(); // the rescan shows what is left; the result stays on the row
                    }));
                }
                catch { scanning = false; }
            });
        }

        string lastResult;

        readonly Row cleanRow;
        internal const string CleanSub = "Закрыть всё, что открыто после входа в Windows";

        // find → confirm with the list → close politely → ask before forcing what did not close → report freed memory
        void CleanUp(FlatButton btn) { RunClean(this, t => cleanRow.SetSub(t ?? CleanSub), busy => btn.Enabled = !busy); }

        // ---------- 29.12: «Выборочная очистка»: the programs the clean-up would close now, each with its switch ----------
        // A screen of its own, opened by the button (here and in the mini panel's question) and closed by «Назад», not a tab
        // that is always there (the user's wish). All are on at first; what is switched off stays off while Red Tune runs
        // (for good: the white list). The clean-up looks afresh when it starts: a program opened since is closed too, and
        // the question names everything that goes.

        readonly HashSet<string> leave = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // CleanSlate.App.Key of the switched off
        readonly Dictionary<string, RunRow> runRows = new Dictionary<string, RunRow>(StringComparer.OrdinalIgnoreCase);
        readonly Dist.SearchBox runSearch = new Dist.SearchBox("Найти программу");
        readonly DropButton runSort = new DropButton();
        readonly FlatButton runAll = new FlatButton("Выключить все"), runAgain = new FlatButton("Обновить"),
            runBack = new FlatButton("Назад"), runGo = new FlatButton("Очистить выбранное", true);
        Row pickHead, runHead, runEmpty;
        bool runLoading, runLoaded, runMore;
        string runSaid; // what the clean-up says now or said at its end: stays on its row until a switch is touched
        class RunRow { public CleanSlate.App App; public Row Row; public Toggle On; public Pill Size; }

        void MakeRunning()
        {
            runSearch.Width = Theme.S(200);
            runSort.Set(new[] { "Сначала тяжёлые", "По имени" }, 0);
            pickHead = Row("Выборочная очистка", PickSub, runBack, runAgain, runGo);
            runHead = Row("Программы", null, runSearch, runSort, runAll);
            runEmpty = Row("Лишнего нет — всё как после загрузки");
            runBack.Click += (o, e) => ShowTab(0);
            runGo.Click += (o, e) => CleanPicked();
            runSearch.Box.TextChanged += (o, e) => PlaceRunning();
            runSort.Changed += (o, e) => PlaceRunning();
            runAgain.Click += (o, e) => LoadRunning();
            runAll.Click += (o, e) =>
            {
                bool on = !AnyOn();
                foreach (var r in runRows.Values.Where(Matches)) { if (on) leave.Remove(r.App.Key); else leave.Add(r.App.Key); r.On.Checked = on; }
                runSaid = null; RunTotal();
            };
        }
        const string PickSub = "Закроются программы, включённые в списке";

        void CleanPicked()
        {
            RunClean(this, t => { runSaid = t; RunTotal(); }, busy => { runBusy = busy; RunTotal(); if (!busy) LoadRunning(); }, a => !leave.Contains(a.Key));
        }
        bool runBusy;

        public void ShowPick() { runSaid = null; runSearch.Box.Text = ""; picking = true; tabs.Selected = 0; Open(0); }

        void LoadRunning()
        {
            if (!IsHandleCreated) return;
            if (runLoading) { runMore = true; return; }
            runLoading = true; runAgain.Enabled = false;
            Task.Run(() =>
            {
                List<CleanSlate.App> found = null; var icons = new Dictionary<string, System.Drawing.Image>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var list = CleanSlate.Find(); var svcs = CleanSlate.Services(Comp.S);
                    found = CleanSlate.Programs(list, svcs);
                    foreach (var a in found) icons[a.Key] = IconOf(a.Path);
                }
                catch (Exception ex) { Store.Log("очистка памяти: список программ: " + ex.Message); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        runLoading = false; runAgain.Enabled = true;
                        if (found == null) pickHead.SetSub("Не удалось прочитать список программ"); else { runLoaded = true; Batch(() => TakeRunning(found, icons)); }
                        if (runMore) { runMore = false; LoadRunning(); }
                    }));
                }
                catch { runLoading = false; }
            });
        }

        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Drawing.Image> iconCache = new System.Collections.Concurrent.ConcurrentDictionary<string, System.Drawing.Image>(StringComparer.OrdinalIgnoreCase);
        static System.Drawing.Image IconOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            return iconCache.GetOrAdd(path, p => { try { using (var ic = System.Drawing.Icon.ExtractAssociatedIcon(p)) return ic.ToBitmap(); } catch { return null; } });
        }

        // the rows of programs still there are kept (a switch being pressed, the place on the page), the others come and go
        void TakeRunning(List<CleanSlate.App> found, Dictionary<string, System.Drawing.Image> icons)
        {
            var now = new HashSet<string>(found.Select(a => a.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var k in runRows.Keys.Where(k => !now.Contains(k)).ToList()) { groups[3].Remove(runRows[k].Row); Remove(runRows[k].Row); runRows.Remove(k); }
            foreach (var a in found)
            {
                RunRow r;
                if (!runRows.TryGetValue(a.Key, out r))
                {
                    r = new RunRow { On = new Toggle(), Size = new Pill() };
                    r.On.Set(!leave.Contains(a.Key));
                    System.Drawing.Image icon; icons.TryGetValue(a.Key, out icon);
                    r.Row = Row(a.Title, " ", r.Size, r.On); r.Row.Lead = 32; r.Row.Icon = icon;
                    groups[3].Add(r.Row);
                    var key = a.Key; var on = r.On;
                    on.CheckedChanged += (o, e) => { if (on.Checked) leave.Remove(key); else leave.Add(key); runSaid = null; RunTotal(); };
                    runRows[a.Key] = r;
                }
                r.App = a;
                r.Size.Visible = a.Service == null;
                if (a.Service == null) r.Size.Set(Junk.Size(a.Bytes), PillKind.Muted);
                r.Row.SetSub(a.Service != null ? "Служба · остановится до перезагрузки"
                    : a.Exe + (a.Procs.Count > 1 ? " · " + a.Procs.Count + " " + Plural(a.Procs.Count, "процесс", "процесса", "процессов") : ""));
            }
            PlaceRunning();
        }

        bool Matches(RunRow r)
        {
            var q = runSearch.Box.Text.Trim();
            return q.Length == 0 || r.App.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || r.App.Exe.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void PlaceRunning()
        {
            var sorted = runRows.Values.OrderBy(r => r.App.Service != null ? 1 : 0); // the services last
            sorted = runSort.Index == 1 ? sorted.ThenBy(r => r.App.Title, StringComparer.CurrentCultureIgnoreCase) : sorted.ThenByDescending(r => r.App.Bytes);
            var list = sorted.ToList();
            Reorder(list.Select(r => (Control)r.Row).ToList());
            Batch(() =>
            {
                foreach (var r in list) r.Row.Visible = picking && Matches(r);
                runEmpty.Visible = picking && runLoaded && list.Count == 0;
            });
            RunTotal();
        }

        bool AnyOn() { return runRows.Values.Any(r => Matches(r) && r.On.Checked); }

        void RunTotal()
        {
            var on = runRows.Values.Where(r => r.On.Checked).ToList();
            runAll.Text = AnyOn() || runRows.Count == 0 ? "Выключить все" : "Включить все";
            runGo.Enabled = !runBusy && on.Count > 0;
            pickHead.SetSub(runSaid ?? (!runLoaded || runRows.Count == 0 ? PickSub : PickSub + ": " + on.Count + " из " + runRows.Count + " · " + Junk.Size(on.Sum(r => r.App.Bytes))));
        }

        // 16.11: the run itself, apart from the page, so the mini panel at the tray icon starts the very same one.
        // owner: the control whose window the questions belong to; say: the line of status (null: the row's own text
        // again); busy: the button off while it works
        // 29.12: want: which of the programs go (null: all of them); choose: «Выборочная очистка» in the question, for a place that
        // has no list of its own (null: no such button)
        public static void RunClean(Control owner, Action<string> say, Action<bool> busy, Func<CleanSlate.App, bool> want = null, Action choose = null)
        {
            busy(true); say("Ищу лишнее…");
            Task.Run(() =>
            {
                System.Collections.Generic.List<CleanSlate.Proc> list = null; string err = null;
                var svcs = new System.Collections.Generic.List<CleanSlate.Svc>();
                try { list = CleanSlate.Find(); } catch (Exception ex) { err = ex.Message; }
                try { svcs = CleanSlate.Services(Comp.S); } catch (Exception ex) { Store.Log("как после загрузки: службы: " + ex.Message); }
                bool nothingPicked = false;
                if (err == null && want != null && list.Count + svcs.Count > 0)
                    try
                    {
                        var picked = CleanSlate.Programs(list, svcs).Where(want).ToList();
                        var pids = new HashSet<int>(picked.SelectMany(a => a.Procs).Select(p => p.Pid));
                        list = list.Where(p => pids.Contains(p.Pid)).ToList();
                        svcs = picked.Where(a => a.Service != null).Select(a => a.Service).ToList();
                        nothingPicked = picked.Count == 0;
                    }
                    catch (Exception ex) { err = ex.Message; } // the choice could not be kept to: nothing is closed
                try
                {
                    owner.BeginInvoke((Action)(() =>
                    {
                        busy(false);
                        if (err != null) { say("Не удалось: " + err); return; }
                        if (nothingPicked) { say("В списке ничего не включено"); return; }
                        if (list.Count == 0 && svcs.Count == 0) { say("Лишнего нет — всё как после загрузки"); return; }
                        var names = list.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                        var svcText = svcs.Count > 0 ? "Остановить до перезагрузки " + Plural(svcs.Count, "службу", "службы", "служб") + ": " + string.Join(", ", svcs.Select(x => x.Display)) : "";
                        var text = list.Count > 0
                            ? "Закрыть " + names + " " + Plural(names, "программу", "программы", "программ") + " (" + list.Count + " " + Plural(list.Count, "процесс", "процесса", "процессов") + ")?\n\n" +
                              CleanSlate.Summary(list) + (svcs.Count > 0 ? "\n\n" + svcText : "") + "\n\nНесохранённое в них может пропасть: программы с окнами сначала попросят закрыться сами."
                            : svcText + "?";
                        var answer = ConfirmDialog.Ask3(owner.FindForm(), "Очистка памяти", text, list.Count > 0 ? "Закрыть" : "Остановить", "Отмена", choose != null ? "Выборочная очистка" : null);
                        if (answer != DialogResult.OK) { say(null); if (answer == DialogResult.Retry && choose != null) choose(); return; }
                        busy(true); say("Закрываю…");
                        ulong before = FreeMemory();
                        Task.Run(() =>
                        {
                            var left = list.Count > 0 ? CleanSlate.Close(list) : new System.Collections.Generic.List<CleanSlate.Proc>();
                            var svcLeft = CleanSlate.StopServices(svcs); // after their programs: a window may still talk to its service while closing
                            try
                            {
                                owner.BeginInvoke((Action)(() =>
                                {
                                    if (left.Count > 0 && ConfirmDialog.Ask(owner.FindForm(), "Не закрылись", "Эти программы не закрылись — возможно, ждут сохранения:\n\n" + CleanSlate.Summary(left) + "\n\nЗакрыть принудительно? Несохранённое в них пропадёт.", "Закрыть принудительно", "Оставить"))
                                    { CleanSlate.Force(left); left.Clear(); }
                                    var freed = (long)FreeMemory() - (long)before;
                                    var parts = new System.Collections.Generic.List<string>();
                                    if (list.Count > 0) parts.Add("Закрыто " + (list.Count - left.Count) + " из " + list.Count);
                                    if (svcs.Count > 0) parts.Add((list.Count > 0 ? "служб остановлено " : "Служб остановлено ") + (svcs.Count - svcLeft.Count) + " из " + svcs.Count);
                                    if (freed > 0) parts.Add("освобождено " + (freed / 1073741824.0).ToString("0.0") + " ГБ памяти");
                                    if (left.Count > 0) parts.Add("остались: " + CleanSlate.Summary(left, 5));
                                    if (svcLeft.Count > 0) parts.Add("не остановились: " + string.Join(", ", svcLeft.Select(x => x.Display)));
                                    say(string.Join(" · ", parts));
                                    busy(false);
                                }));
                            }
                            catch { }
                        });
                    }));
                }
                catch { }
            });
        }

        static ulong FreeMemory() { ulong total, avail; return Native.Memory(out total, out avail) ? avail : 0; }

        // ---------- «открыть расположение» ----------

        static string iconFamily;
        static FlatButton FolderButton()
        {
            if (iconFamily == null)
                iconFamily = System.Drawing.FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
            var b = new FlatButton(""); // an open folder; one symbol = a square button
            b.Font = new System.Drawing.Font(iconFamily, Theme.Body.Size * 1.1f); // follows the app's scale like the text fonts
            return b;
        }

        static void Reveal(string folder, string file)
        {
            try
            {
                if (file != null && System.IO.File.Exists(file)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"");
                else System.Diagnostics.Process.Start("explorer.exe", "\"" + folder.TrimEnd('\\') + "\"");
            }
            catch { }
        }

        // a list entry: a folder opens (a Store app's installed version), an exe is shown selected where it runs from or lives
        void OpenEntry(string entry, FlatButton btn)
        {
            btn.Enabled = false;
            Task.Run(() =>
            {
                string folder = null, file = null;
                try
                {
                    if (CleanSlate.IsFolder(entry)) folder = CleanSlate.ResolveFolder(entry);
                    else
                    {
                        string path;
                        if (CleanSlate.Running().TryGetValue(entry, out path)) { file = path; folder = System.IO.Path.GetDirectoryName(path); }
                        else { folder = Dist.Folders.FindExeFolder(entry); if (folder != null) file = System.IO.Path.Combine(folder, entry); }
                    }
                }
                catch { }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        btn.Enabled = true;
                        if (folder == null) { Msg.Show(FindForm(), L.T("Не нашёл, где лежит «") + entry + "»" + (CleanSlate.IsFolder(entry) ? "" : L.T(": запустите программу, и её место станет известно.")), "Red Tune"); return; }
                        Reveal(folder, file);
                    }));
                }
                catch { }
            });
        }

        // an installed program: its folder, else the folder of its uninstaller (not msiexec in Windows); null = unknown
        static string AppFolder(InstalledApp a)
        {
            // 22.11: an app from Store has neither (its folder in WindowsApps is not for opening); an empty path made
            // GetDirectoryName throw and the list never got its Store apps
            if (a.IsStore) return null;
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var exe = Startup.ExePath(a.Uninstall);
            foreach (var d in new[] { a.Location, string.IsNullOrWhiteSpace(exe) ? null : SafeDir(exe) })
            {
                if (string.IsNullOrEmpty(d)) continue;
                var dir = d.Trim().Trim('"').TrimEnd('\\');
                if (dir.Length > 3 && !dir.StartsWith(win, StringComparison.OrdinalIgnoreCase) && System.IO.Directory.Exists(dir)) return dir;
            }
            return null;
        }

        static string SafeDir(string path) { try { return System.IO.Path.GetDirectoryName(path); } catch { return null; } }

        static string Plural(int n, string one, string few, string many)
        {
            if (L.En) return n == 1 ? one : many; // 29.12: «21 процесс» is one only in Russian (it came out as "21 process")
            int a = n % 100, b = n % 10;
            return a >= 11 && a <= 14 ? many : b == 1 ? one : b >= 2 && b <= 4 ? few : many;
        }

        string CleanList(int tab) { return tab == 0 ? s.CleanKeep : s.CleanClose; }
        void SetCleanList(int tab, IEnumerable<string> names)
        {
            var v = string.Join("|", names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            if (tab == 0) s.CleanKeep = v; else s.CleanClose = v;
            Store.SaveSettings(s);
        }

        // one tab: a note, a row per program with «Убрать», and «Добавить…» (running programs or an exe)
        void FillClean(int tab)
        {
            clean.Clear(tab); listRows[tab].Clear();
            Func<string, string> title = n => CleanSlate.IsFolder(n) ? CleanSlate.FolderTitle(n) : System.IO.Path.GetFileNameWithoutExtension(n);
            var names = CleanSlate.Names(CleanList(tab)).OrderBy(title, StringComparer.OrdinalIgnoreCase).ToList();
            clean.Add(tab, new Row(tab == 0 ? "Белый список: никогда не закрываются" : "Чёрный список: закрываются всегда, даже если запустились сами при загрузке",
                tab == 0 ? "Exe — эта программа со всем, что она запускает; папка — всё, что из неё запущено"
                         : "Exe — только эта программа; папка — всё, что из неё запущено, и её службы до перезагрузки · Windows и Red Tune не закрываются никогда"));
            // the two that are never closed (built into CleanSlate): shown, but without «Убрать»
            if (tab == 0)
                foreach (var b in new[] { Tuple.Create("Red Tune", "RedTune.exe · сама программа") })
                {
                    var pill = new Pill(); pill.Set("всегда", PillKind.Ok);
                    clean.Add(tab, new Row(b.Item1, b.Item2, pill));
                }
            foreach (var n in names)
            {
                var remove = new FlatButton("Убрать");
                var name = n;
                remove.Click += (o, e) => { SetCleanList(tab, CleanSlate.Names(CleanList(tab)).Where(x => !x.Equals(name, StringComparison.OrdinalIgnoreCase))); FillClean(tab); };
                var sub = CleanSlate.IsFolder(n) ? n + (n.IndexOf('*') >= 0 ? " · любая версия" : "") + (tab == 1 ? " · папка целиком, со службами" : " · папка целиком") : n;
                var open = FolderButton();
                open.Click += (o, e) => OpenEntry(name, open);
                var gone = new Pill { Visible = false }; gone.Set("не найдена", PillKind.Warn);
                clean.Add(tab, new Row(title(n), sub, gone, open, remove));
                listRows[tab].Add(new ListRow { Entry = n, Gone = gone, Open = open });
            }
            if (names.Count == 0 && tab == 1) clean.Add(tab, new Row("Список пуст"));
            var add = new FlatButton("Добавить…");
            add.Click += (o, e) => AddClean(tab, add);
            clean.Add(tab, new Row("Добавить программу", "Из запущенных сейчас, exe-файлом или папкой", add));
            clean.Relist();
            CheckLists();
        }

        // 29.12: the entries whose program is not on the computer any more get a mark, and no button for a folder that is not
        // there. The entry itself stays: taking it out is the user's to decide (the program may be installed again)
        class ListRow { public string Entry; public Pill Gone; public FlatButton Open; }
        readonly List<ListRow>[] listRows = { new List<ListRow>(), new List<ListRow>() };
        void CheckLists()
        {
            if (!IsHandleCreated) return; // checked when the page shows (Load)
            var rows = listRows[0].Concat(listRows[1]).ToList();
            Task.Run(() =>
            {
                var gone = rows.Select(r => CleanSlate.Gone(r.Entry)).ToList();
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        for (int i = 0; i < rows.Count; i++)
                        {
                            if (rows[i].Gone.IsDisposed) continue; // the list was made anew meanwhile
                            rows[i].Gone.Visible = gone[i]; rows[i].Open.Visible = !gone[i];
                            if (rows[i].Gone.Parent != null) rows[i].Gone.Parent.PerformLayout();
                        }
                    }));
                }
                catch { }
            });
        }

        void AddClean(int tab, FlatButton anchor)
        {
            System.Collections.Generic.SortedDictionary<string, string> running;
            try { running = CleanSlate.Running(); } catch { running = new System.Collections.Generic.SortedDictionary<string, string>(); }
            var have = CleanSlate.Names(CleanList(tab));
            var other = CleanSlate.Names(CleanList(1 - tab));
            Action<string> add = name =>
            {
                SetCleanList(tab, have.Concat(new[] { name }));
                if (other.Contains(name)) { SetCleanList(1 - tab, other.Where(x => !x.Equals(name, StringComparison.OrdinalIgnoreCase))); FillClean(1 - tab); } // one list at a time
                FillClean(tab);
            };
            var m = Page.Menu();
            foreach (var kv in running.Where(kv => !have.Contains(kv.Key)))
            {
                var name = kv.Key;
                m.Items.Add(name, null, (o, e) => add(name)).ToolTipText = kv.Value;
            }
            if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Выбрать exe…", null, (o, e) =>
            {
                using (var d = new OpenFileDialog { Filter = L.T("Программы (*.exe)|*.exe"), Title = L.T("Выберите exe программы") })
                    if (d.ShowDialog(FindForm()) == DialogResult.OK) add(System.IO.Path.GetFileName(d.FileName));
            });
            m.Items.Add("Выбрать папку…", null, (o, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = L.T(tab == 1 ? "Папка программы: закроется всё, что из неё запущено, и остановятся её службы" : "Папка программы: всё, что из неё запущено, останется"), ShowNewFolderButton = false })
                {
                    if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                    var dir = d.SelectedPath.TrimEnd('\\');
                    var bad = CleanSlate.BadFolder(dir);
                    if (bad != null) { Msg.Show(FindForm(), L.T(bad) + ": " + dir + "\n\n" + L.T("Выберите папку одной программы, например C:\\Program Files\\Cloudflare\\Cloudflare WARP."), "Red Tune"); return; }
                    dir = CleanSlate.AnyVersion(dir); // a Store app: every version, not just the installed one
                    if (!have.Contains(dir)) add(dir);
                }
            });
            ShowAt(m, anchor);
        }

    }
}
