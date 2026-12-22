using ByteCommander.Controls;
using ByteCommander.Core.Navigation;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>
/// Навігація панелі (G4-5) на реальній ФС з обома значеннями прапорця <see cref="FeatureFlags.AsyncNavigation"/>.
/// Підроблена панель відтворює показ FilePanel (фільтр, курсор, перенесення позначок і розмірів) і пише журнал;
/// кожен сценарій проганяється двічі в однакових каталогах, і журнали мають збігтися: шлях через PanelModel
/// дає той самий результат, що й попередній синхронний код. Продовження моделі виконуються через чергу
/// (як диспетчер UI) і вичерпуються після кожної дії.
/// </summary>
[Collection(WorkspaceCollection.Name)]
public sealed class PanelNavigationTests(TestWorkspace ws)
{
    // ---------------------------------------------------------------- допоміжне

    sealed class QueueContext : SynchronizationContext
    {
        // Продовження архівних переходів приходять із пулу потоків, тож черга має бути потокобезпечною.
        readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> posted = new();

        public override void Post(SendOrPostCallback d, object? state) => posted.Enqueue((d, state));

        public override void Send(SendOrPostCallback d, object? state) => d(state);

        public void Drain()
        {
            while (posted.TryDequeue(out var p)) p.Callback(p.State);
        }
    }

    /// <summary>Як FilePanel: показ каталогу, курсор за ім'ям або індексом, перенесення позначок і розмірів.</summary>
    sealed class FakePanel(string root) : IPanelNavigationHost
    {
        List<FileItem> allItems = new();
        List<FileItem> items = new();

        public List<string> Log { get; } = new();
        public PanelTab ActiveTab { get; set; } = new();
        public bool HasFocus => true;
        public string? Selected { get; set; }
        public PanelView<FileItem> View { get; set; } = new(new NaturalNameComparer());
        public (string? Name, int Index, bool Focus) Cursor =>
            (Selected, Math.Max(items.FindIndex(i => i.Name == Selected), 0), true);

        public IReadOnlyList<FileItem> Items => items;

        public void ShowDirectory(string full, List<FileItem> list, string? selectName, bool focus, bool changed)
        {
            if (changed) View.SetFilter("");
            allItems = list;
            View.SetItems(list);
            Apply(selectName, 0);
            Log.Add($"show {Rel(full)} changed={changed} {State()}");
        }

        public void ShowRefreshed(List<FileItem> list, string? curName, bool focus, int curIdx, bool carryMarks)
        {
            FileItem.CarryOver(carryMarks ? items : Enumerable.Empty<FileItem>(), allItems, list);
            allItems = list;
            View.SetItems(list);
            Apply(curName, curIdx);
            Log.Add($"refresh {State()}");
        }

        public void ShowError(string message) => Log.Add("error " + message.Replace(root, "<root>", StringComparison.OrdinalIgnoreCase));

        /// <summary>Як FilePanel.ActivateTab: запам'ятати курсор вкладки, що йде, і відкрити нову.</summary>
        public void Activate(PanelNavigation nav, PanelTab tab)
        {
            ActiveTab.SelectedName = Selected;
            ActiveTab = tab;
            nav.OpenTab(tab);
        }

        void Apply(string? selectName, int fallbackIndex)
        {
            items = View.Items.ToList();
            int idx = fallbackIndex;
            if (selectName != null)
            {
                int found = items.FindIndex(i => string.Equals(i.Name, selectName, StringComparison.OrdinalIgnoreCase));
                if (found >= 0) idx = found;
            }
            Selected = items.Count == 0 ? null : items[Math.Clamp(idx, 0, items.Count - 1)].Name;
        }

        string Rel(string path) => path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? "<root>" + path[root.Length..] : path;

        string State()
        {
            if (!ActiveTab.Location.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return $"tab={Rel(ActiveTab.Location)}";
            var names = string.Join(",", items.Select(i => i.Name + (i.IsMarked ? "*" : "") + (i.DirSize is long s ? $"[{s}]" : "")));
            return $"tab={Rel(ActiveTab.Location)} sel={Selected} filter={View.Filter} sort={View.SortBy}{(View.SortDescending ? "↓" : "↑")} items={names}";
        }
    }

    sealed class Run
    {
        readonly QueueContext ctx = new();

        /// <param name="patience">
        /// Типово — з великим запасом: сценарії перевіряють показ у тому самому виклику, а не швидкість диска на CI.
        /// </param>
        public Run(string root, bool useModel, PanelSources? sources = null, TimeSpan? patience = null)
        {
            Root = root;
            Panel = new FakePanel(root);
            Nav = new PanelNavigation(Panel, new PanelOptions(), new FeatureFlags { AsyncNavigation = useModel }, sources,
                patience ?? TimeSpan.FromSeconds(30));
        }

        public string Root { get; }
        public FakePanel Panel { get; }
        public PanelNavigation Nav { get; }

        public string P(string rel) => Path.Combine(Root, rel);

        /// <summary>Дія в «UI-потоці» й усі продовження, які вона поставила в чергу.</summary>
        public void Do(Action<PanelNavigation, FakePanel> action)
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(ctx);
            try
            {
                action(Nav, Panel);
                ctx.Drain();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        public void Open(string rel) => Do((n, p) => p.Activate(n, new PanelTab(P(rel))));

        /// <summary>Чекає завершення фонового завантаження: продовження з пулу потоків виконуються через чергу «UI».</summary>
        public async Task SettleAsync(Func<bool> done)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!done() && DateTime.UtcNow < until)
            {
                Do((_, _) => { });
                await Task.Delay(10);
            }
        }
    }

    /// <summary>Сценарій двічі (без прапорця й з ним) у свіжих однакових каталогах; повертає обидва журнали.</summary>
    (List<string> Legacy, List<string> Model) Both(string name, Action<Run> scenario)
    {
        List<string> RunOnce(bool useModel)
        {
            var run = new Run(ws.Fresh($"{name}-{(useModel ? "model" : "legacy")}"), useModel);
            scenario(run);
            return run.Panel.Log;
        }
        var legacy = RunOnce(false);
        var model = RunOnce(true);
        // Рядком, а не колекцією: при розбіжності xUnit показує обидва журнали повністю.
        Assert.Equal(string.Join("\n", legacy), string.Join("\n", model));
        return (legacy, model);
    }

    static void Dirs(Run r, params string[] rel)
    {
        foreach (var d in rel) Directory.CreateDirectory(r.P(d));
    }

    // ---------------------------------------------------------------- сценарії

    [Fact]
    public void BackForwardAndUp_SameHistoryAndCursor()
    {
        var (log, _) = Both("nav-history", r =>
        {
            Dirs(r, @"a\b\c");
            r.Open("a");
            r.Do((n, _) => n.Navigate(r.P(@"a\b")));
            r.Do((n, _) => n.Navigate(r.P(@"a\b\c")));
            r.Do((n, _) => n.Back());
            r.Do((n, _) => n.Back());
            r.Do((n, _) => n.Forward());
            // GoUp FilePanel: батько з курсором на каталозі, з якого вийшли.
            r.Do((n, p) => n.Navigate(Path.GetDirectoryName(p.ActiveTab.Location)!, Path.GetFileName(p.ActiveTab.Location)));
            r.Do((n, _) => n.Back());
        });

        Assert.Equal(8, log.Count);
        Assert.StartsWith(@"show <root>\a\b changed=True tab=<root>\a\b sel=c", log[3]); // Back з c на батька — курсор на c
        Assert.StartsWith(@"show <root>\a changed=True tab=<root>\a sel=b", log[4]);
        Assert.StartsWith(@"show <root>\a\b changed=True tab=<root>\a\b sel=..", log[5]);
        Assert.StartsWith(@"show <root>\a changed=True tab=<root>\a sel=b", log[6]);
    }

    [Fact]
    public void Back_WithDeadEntry_ShowsErrorPerEntryAndSkipsIt()
    {
        var (log, _) = Both("nav-dead", r =>
        {
            Dirs(r, "a", "b", "c");
            r.Open("a");
            r.Do((n, _) => n.Navigate(r.P("b")));
            r.Do((n, _) => n.Navigate(r.P("c")));
            Directory.Delete(r.P("b"));
            r.Do((n, _) => n.Back());
            r.Do((n, _) => n.Back());     // далі нікуди: нічого не відбувається
            r.Do((n, _) => n.Forward());  // «вперед» — c (відкинутий b не повертається)
        });

        Assert.StartsWith(@"error Не вдалося відкрити «<root>\b»", log[3]);
        Assert.StartsWith(@"show <root>\a changed=True", log[4]);
        Assert.StartsWith(@"show <root>\c changed=True", log[5]);
        Assert.Equal(6, log.Count);
    }

    [Fact]
    public void Refresh_KeepsMarksCursorAndDirSizes_FallsBackWhenDirectoryGone()
    {
        var (log, _) = Both("nav-refresh", r =>
        {
            Dirs(r, @"a\d", @"a\sub");
            File.WriteAllText(r.P(@"a\x.txt"), "x");
            File.WriteAllText(r.P(@"a\y.txt"), "yy");
            r.Open("a");
            r.Do((_, p) =>
            {
                p.Items.Single(i => i.Name == "y.txt").IsMarked = true;
                p.Items.Single(i => i.Name == "d").DirSize = 42;
                p.Selected = "x.txt";
            });
            File.WriteAllText(r.P(@"a\z.txt"), "z");
            r.Do((n, _) => n.Refresh());
            File.Delete(r.P(@"a\x.txt"));
            r.Do((n, _) => n.Refresh());   // елемента під курсором немає — той самий індекс
            r.Do((n, _) => n.Navigate(r.P(@"a\sub")));
            Directory.Delete(r.P(@"a\sub"));
            r.Do((n, _) => n.Refresh());   // каталог зник — найближчий наявний батько, без діалогу
        });

        Assert.Contains("refresh ", log[1]);
        Assert.Contains("sel=x.txt", log[1]);
        Assert.Contains("d[42]", log[1]);
        Assert.Contains("y.txt*", log[1]);
        Assert.Contains("z.txt", log[1]);
        Assert.Contains("sel=y.txt ", log[2]);
        Assert.StartsWith(@"show <root>\a changed=True", log[4]);
        Assert.DoesNotContain(log, l => l.StartsWith("error", StringComparison.Ordinal));
    }

    [Fact]
    public void FailedNavigation_ShowsErrorAndKeepsDirectory_FilterResetOnlyOnChange()
    {
        var (log, _) = Both("nav-filter", r =>
        {
            Dirs(r, "a", "b");
            File.WriteAllText(r.P(@"a\xa.txt"), "");
            File.WriteAllText(r.P(@"a\ya.txt"), "");
            r.Open("a");
            r.Do((_, p) => p.View.SetFilter("xa"));
            r.Do((n, _) => n.Navigate(r.P("a"), null, addHistory: false)); // той самий каталог — фільтр лишається
            r.Do((n, _) => n.Navigate(r.P("missing")));
            r.Do((n, _) => n.Navigate(r.P("b")));
            r.Do((n, _) => n.Back());
        });

        Assert.Contains("changed=False", log[1]);
        Assert.Contains("filter=xa", log[1]);
        Assert.DoesNotContain("ya.txt", log[1]);
        Assert.StartsWith(@"error Не вдалося відкрити «<root>\missing»", log[2]);
        Assert.Contains("filter= ", log[3]);
        Assert.StartsWith(@"show <root>\a changed=True", log[4]);
    }

    [Fact]
    public void Tabs_KeepOwnHistoryAndCursor_SortBelongsToPanel()
    {
        var (log, _) = Both("nav-tabs", r =>
        {
            Dirs(r, @"a\b", @"c\d");
            File.WriteAllText(r.P(@"a\b\f1.txt"), "1");
            File.WriteAllText(r.P(@"a\b\f2.txt"), "22");
            var t1 = new PanelTab(r.P("a"));
            var t2 = new PanelTab(r.P("c"));
            r.Do((n, p) => p.Activate(n, t1));
            r.Do((n, _) => n.Navigate(r.P(@"a\b")));
            r.Do((_, p) =>
            {
                p.Selected = "f2.txt";
                p.View.SetSort(PanelSortKey.Size, descending: true);
            });
            r.Do((n, p) => p.Activate(n, t2));
            r.Do((n, _) => n.Navigate(r.P(@"c\d")));
            r.Do((n, _) => n.Back());
            r.Do((n, p) => p.Activate(n, t1));     // повертаємося на b з курсором f2.txt
            r.Do((n, _) => n.Back());             // історія вкладки 1: a
            r.Do((n, p) => p.Activate(n, t2));
            r.Do((n, _) => n.Forward());          // історія вкладки 2: d
        });

        Assert.Contains("sort=Size↓", log[3]);
        Assert.StartsWith(@"show <root>\a\b changed=True tab=<root>\a\b sel=f2.txt", log[5]);
        Assert.StartsWith(@"show <root>\a changed=True", log[6]);
        Assert.StartsWith(@"show <root>\c\d changed=True", log[8]);
    }

    [Fact]
    public void TabSwitch_ToSameDirectory_KeepsPanelFilter_OtherDirectoryResetsIt()
    {
        var (log, _) = Both("nav-tabfilter", r =>
        {
            Dirs(r, "a", "b");
            File.WriteAllText(r.P(@"a\xa.txt"), "");
            File.WriteAllText(r.P(@"a\ya.txt"), "");
            var t1 = new PanelTab(r.P("a"));
            var t2 = new PanelTab(r.P("a"));
            var t3 = new PanelTab(r.P("b"));
            r.Do((n, p) => p.Activate(n, t1));
            r.Do((_, p) => p.View.SetFilter("xa"));
            r.Do((n, p) => p.Activate(n, t2));
            r.Do((n, p) => p.Activate(n, t3));
        });

        Assert.Contains("changed=False", log[1]);
        Assert.Contains("filter=xa", log[1]);
        Assert.DoesNotContain("ya.txt", log[1]);
        Assert.Contains("filter= ", log[2]);
    }

    [Fact]
    public void OpenTab_WithMissingDirectory_ShowsErrorAndFallsBackToProfile()
    {
        var (log, _) = Both("nav-profile", r => r.Open("gone"));

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(2, log.Count);
        Assert.StartsWith(@"error Не вдалося відкрити «<root>\gone»", log[0]);
        Assert.StartsWith($"show {profile} changed=True tab={profile}", log[1]);
    }

    sealed class NoPasswords : Core.Archives.IArchivePasswordStore
    {
        public IReadOnlyList<string> Load() => [];
        public void Add(string password) { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Navigate_into_archive_does_not_read_it_on_the_caller_thread(bool useModel)
    {
        var root = ws.Fresh($"nav-archive-{useModel}");
        var archive = Path.Combine(root, "enchdr.mdz");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "enchdr.mdz"), archive);
        using var gate = new ManualResetEventSlim();
        var session = new Core.Archives.ArchiveSession(System.Text.Encoding.UTF8, new NoPasswords(), (_, _) =>
        {
            gate.Wait(TimeSpan.FromSeconds(10));
            return new Core.Archives.ArchivePasswordAnswer("secret", false);
        });
        var run = new Run(root, useModel, new PanelSources(session, _ => { }), patience: BriefWait.Limit);

        // Імена в архіві зашифровано: читання індексу стоїть на запиті пароля. Перехід не чекає на нього.
        run.Do((n, _) => n.Navigate(archive));
        Assert.Empty(run.Panel.Log);

        gate.Set();
        await run.SettleAsync(() => run.Panel.Log.Count > 0);

        Assert.Single(run.Panel.Log);
        Assert.StartsWith(@"show <root>\enchdr.mdz changed=True", run.Panel.Log[0]);
        Assert.EndsWith("items=..,docs[7600],a.txt", run.Panel.Log[0]);
    }

    [Fact]
    public async Task OpenTab_in_archive_that_cannot_be_read_shows_error_and_falls_back_to_profile()
    {
        var root = ws.Fresh("nav-archive-bad");
        var archive = Path.Combine(root, "bad.mdz");
        File.WriteAllText(archive, "це не архів");
        var session = new Core.Archives.ArchiveSession(System.Text.Encoding.UTF8, new NoPasswords(), (_, _) => null);
        var run = new Run(root, useModel: false, new PanelSources(session, _ => { }));

        run.Do((n, p) => p.Activate(n, new PanelTab(archive)));
        await run.SettleAsync(() => run.Panel.Log.Count >= 2);

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.StartsWith("error Не вдалося відкрити", run.Panel.Log[0]);
        Assert.StartsWith($"show {profile} changed=True tab={profile}", run.Panel.Log[1]);
    }
}
