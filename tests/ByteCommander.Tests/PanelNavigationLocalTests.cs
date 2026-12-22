using ByteCommander.Controls;
using ByteCommander.Core.Navigation;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>
/// Локальні каталоги в панелі: читання поза UI-потоком, показ у тому самому виклику, якщо диск відповів одразу, і
/// перехід зі скасуванням, якщо ні. Диск підроблено; «завислий» стоїть на сигналі, а не на затримці.
/// </summary>
[Collection(nameof(NetworkTestsRunAlone))]
public sealed class PanelNavigationLocalTests
{
    /// <summary>Швидкий диск: межа з великим запасом, щоб завантажений CI не робив його повільним.</summary>
    static readonly TimeSpan Patient = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HungDisk_NavigateReturnsAtOnce_AndShowsTheFolderLater(bool useModel)
    {
        using var disk = new Disk();
        disk.Hang("slow");
        var run = new Run(useModel, disk);

        run.Do(n => Assert.True(n.Navigate(@"Q:\slow")));

        Assert.Empty(run.Panel.Shown);
        Assert.True(run.IsNavigating);
        disk.Answer();
        await run.SettleAsync(() => run.Panel.Shown.Count > 0);
        Assert.Equal([@"Q:\slow"], run.Panel.Shown);
        Assert.Equal(["..", "a.txt"], run.Panel.Names);
        Assert.False(run.IsNavigating);
        Assert.Equal("", run.Panel.Status);
    }

    [Fact]
    public void FastDisk_ShowsTheFolderInTheSameCall_WithoutLoadingStatus()
    {
        using var disk = new Disk();
        var run = new Run(false, disk, Patient);

        run.Do(n =>
        {
            // Продовження з черги «UI» ще не виконувалися: усе показано самим викликом.
            Assert.True(n.Navigate(@"Q:\one"));
            Assert.Equal([@"Q:\one"], run.Panel.Shown);
            n.Navigate(@"Q:\two");
            n.Back();
            n.Forward();
            Assert.Equal([@"Q:\one", @"Q:\two", @"Q:\one", @"Q:\two"], run.Panel.Shown);
            run.Panel.ActiveTab = new PanelTab(@"Q:\three\");
            n.OpenTab(run.Panel.ActiveTab);
            Assert.Equal(@"Q:\three", run.Panel.Shown[^1]);
        });

        Assert.All(run.Panel.Statuses, s => Assert.Equal("", s));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Disk_IsNeverReadOnTheCallerThread(bool useModel)
    {
        using var disk = new Disk();
        var run = new Run(useModel, disk, Patient);

        run.Do(n => n.Navigate(@"Q:\one"));
        run.Do(n => n.NavigateTyped(@"Q:\two\a.txt"));
        run.Do(n => n.Refresh());
        run.Do(n => n.Back());

        Assert.True(disk.Reads >= 4);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, disk.Threads);
    }

    [Fact]
    public void FastFailure_ShowsTheErrorInTheSameCall_AndKeepsTheFolder()
    {
        using var disk = new Disk();
        var run = new Run(false, disk, Patient);
        run.Do(n => n.Navigate(@"Q:\one"));
        disk.Remove("gone");

        run.Do(n =>
        {
            Assert.False(n.Navigate(@"Q:\gone"));
            Assert.Contains(@"«Q:\gone»", Assert.Single(run.Panel.Errors));
        });

        Assert.Equal([@"Q:\one"], run.Panel.Shown);
        Assert.False(run.IsNavigating);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Esc_DuringASlowNavigation_KeepsTheOldFolder(bool useModel)
    {
        using var disk = new Disk();
        var run = new Run(useModel, disk);
        run.Do(n => n.Navigate(@"Q:\one"));
        await run.SettleAsync(() => run.Panel.Shown.Count == 1);
        disk.Hang("slow");

        run.Do(n => n.Navigate(@"Q:\slow"));
        await disk.WaitForReaderAsync(); // скасоване до старту читання не виконується взагалі
        run.Do(n => Assert.True(n.CancelNavigation()));
        await run.SettleAsync(() => !run.IsNavigating);
        await disk.AnswerAndFinishAsync();
        run.Do(_ => { });

        Assert.Equal([@"Q:\one"], run.Panel.Shown);
        Assert.Equal(@"Q:\one", run.Panel.ActiveTab.Location);
        Assert.Empty(run.Panel.Errors);
        Assert.Equal("", run.Panel.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Esc_DuringASlowBack_KeepsTheFolderAndTheHistory(bool useModel)
    {
        using var disk = new Disk();
        var run = new Run(useModel, disk);
        run.Do(n => n.Navigate(@"Q:\one"));
        await run.SettleAsync(() => run.Panel.Shown.Count == 1);
        run.Do(n => n.Navigate(@"Q:\two"));
        await run.SettleAsync(() => run.Panel.Shown.Count == 2);
        disk.Hang("one");

        run.Do(n => n.Back());
        Assert.True(run.IsNavigating);
        await disk.WaitForReaderAsync(); // скасоване до старту читання не виконується взагалі
        run.Do(n => n.CancelNavigation());
        await run.SettleAsync(() => !run.IsNavigating);
        await disk.AnswerAndFinishAsync();
        run.Do(_ => { });
        Assert.Equal([@"Q:\one", @"Q:\two"], run.Panel.Shown);

        run.Do(n => n.Back());
        await run.SettleAsync(() => run.Panel.Shown.Count == 3);
        Assert.Equal(@"Q:\one", run.Panel.Shown[^1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbandonedNavigation_ChangesNothing(bool useModel)
    {
        using var disk = new Disk();
        disk.Hang("slow");
        var run = new Run(useModel, disk);

        run.Do(n => n.Navigate(@"Q:\slow"));
        await disk.WaitForReaderAsync(); // скасоване до старту читання не виконується взагалі
        run.Do(n => n.Navigate(@"Q:\one"));
        await run.SettleAsync(() => run.Panel.Shown.Count > 0);
        await disk.AnswerAndFinishAsync();
        run.Do(_ => { });

        Assert.Equal([@"Q:\one"], run.Panel.Shown);
        Assert.Empty(run.Panel.Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Back_ShowsFreshContent(bool useModel)
    {
        using var disk = new Disk();
        var run = new Run(useModel, disk, Patient);
        run.Do(n => n.Navigate(@"Q:\one"));
        run.Do(n => n.Navigate(@"Q:\two"));
        disk.Files = ["a.txt", "new.txt"];

        run.Do(n => n.Back());

        Assert.Equal(@"Q:\one", run.Panel.Shown[^1]);
        Assert.Equal(["..", "a.txt", "new.txt"], run.Panel.Names);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Refresh_PutsTheCursorOnTheNewName(bool useModel)
    {
        using var disk = new Disk();
        var run = new Run(useModel, disk, Patient);
        run.Do(n => n.Navigate(@"Q:\one"));
        disk.Files = ["a.txt", "new.txt"];

        run.Do(n => n.Refresh("new.txt"));

        Assert.Equal("new.txt", run.Panel.Selected);
        Assert.Equal(["..", "a.txt", "new.txt"], run.Panel.Names);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refresh_DuringASlowRefresh_RunsAfterIt(bool useModel)
    {
        using var disk = new Disk();
        var run = new Run(useModel, disk);
        run.Do(n => n.Navigate(@"Q:\one"));
        await run.SettleAsync(() => run.Panel.Shown.Count == 1);
        disk.Hang("one");

        run.Do(n => n.Refresh());
        await disk.WaitForReaderAsync();
        int reads = disk.Reads;
        run.Do(n => n.Refresh("new.txt"));
        run.Do(n => n.Refresh());
        Assert.False(run.IsNavigating); // оновлення не блокує команд
        Assert.Equal(reads, disk.Reads); // повторне читання не починається, доки триває попереднє
        disk.Files = ["a.txt", "new.txt"];
        disk.Answer();
        await run.SettleAsync(() => run.Panel.Selected == "new.txt");

        Assert.Equal(reads + 1, disk.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Refresh_VanishedFolder_ClimbsWithoutAnError(bool useModel)
    {
        using var disk = new Disk();
        var run = new Run(useModel, disk, Patient);
        run.Do(n => n.Navigate(@"Q:\one\gone\deep"));
        disk.Remove("gone");

        run.Do(n => n.Refresh());

        Assert.Equal(@"Q:\one", run.Panel.Shown[^1]);
        Assert.Empty(run.Panel.Errors);
    }

    [Fact]
    public async Task CancelledTab_IsEmpty_AndRefreshOpensItAgain()
    {
        using var disk = new Disk();
        disk.Hang("slow");
        var run = new Run(false, disk);
        run.Panel.ActiveTab = new PanelTab(@"Q:\slow");

        run.Do(n => n.OpenTab(run.Panel.ActiveTab));
        Assert.True(run.Panel.Cleared);
        await disk.WaitForReaderAsync(); // скасоване до старту читання не виконується взагалі
        run.Do(n => n.CancelNavigation());
        await run.SettleAsync(() => !run.IsNavigating);
        Assert.Contains("Ctrl+R", run.Panel.Status);
        await disk.AnswerAndFinishAsync();

        run.Do(n => n.Refresh());
        await run.SettleAsync(() => run.Panel.Shown.Count > 0);
        Assert.Equal(@"Q:\slow", run.Panel.Shown[^1]);
    }

    [Fact]
    public async Task TypedFile_OnASlowDisk_OpensItsFolderLater()
    {
        using var disk = new Disk();
        disk.Hang("slow");
        var run = new Run(false, disk);

        run.Do(n => n.NavigateTyped(@"Q:\slow\a.txt"));
        Assert.Empty(run.Panel.Shown);
        disk.Answer();
        await run.SettleAsync(() => run.Panel.Shown.Count > 0);

        Assert.Equal([@"Q:\slow"], run.Panel.Shown);
        Assert.Equal("a.txt", run.Panel.Selected);
    }

    [Fact]
    public async Task LocalFolders_AreNotKeptInMemory()
    {
        using var disk = new Disk();
        var folders = new FolderBrowser(read: disk.Read, isNetwork: p => p.StartsWith("Z:", StringComparison.Ordinal));

        await folders.FetchAsync(@"Q:\one", interactive: true, CancellationToken.None);
        await folders.FetchAsync(@"Z:\one", interactive: true, CancellationToken.None);

        Assert.False(folders.IsLoaded(@"Q:\one"));
        Assert.True(folders.IsLoaded(@"Z:\one"));
    }

    [Theory]
    [InlineData("file.open", true)]
    [InlineData("file.view", true)]
    [InlineData("file.copy", true)]
    [InlineData("file.move", true)]
    [InlineData("file.delete", true)]
    [InlineData("file.rename", true)]
    [InlineData("archive.pack", true)]
    [InlineData("clipboard.paste", true)]
    [InlineData("nav.enter", true)]
    [InlineData("nav.back", false)]
    [InlineData("nav.path.edit", false)]
    [InlineData("panel.switch", false)]
    [InlineData("panel.tab.next", false)]
    [InlineData("panel.drive.left", false)]
    public void Commands_OverTheOldList_WaitForTheNavigation(string id, bool blocked)
    {
        int runs = 0;
        bool navigating = true;
        var toasts = new List<string>();
        var actions = FileCommands.GuardNavigation(new() { [id] = () => runs++ }, () => navigating, () => false, toasts.Add);

        actions[id]();
        Assert.Equal(blocked ? 0 : 1, runs);
        Assert.Equal(blocked ? 1 : 0, toasts.Count);

        navigating = false;
        actions[id]();
        Assert.Equal(blocked ? 1 : 2, runs);
    }

    [Fact]
    public void Compare_WaitsForTheOtherPanelToo()
    {
        int runs = 0;
        var actions = FileCommands.GuardNavigation(new() { ["compare.files"] = () => runs++, ["file.copy"] = () => runs++ },
            () => false, () => true, _ => { });

        actions["compare.files"]();
        Assert.Equal(0, runs);
        actions["file.copy"]();
        Assert.Equal(1, runs);
    }

    [Fact]
    public void Existing_DropsOnlyPathsTheDiskDenied()
    {
        using var hung = new ManualResetEventSlim();
        try
        {
            Assert.Equal(["yes"], BriefWait.Existing(["yes", "no"], p => p == "yes", Patient));
            Assert.Equal(["slow"], BriefWait.Existing(["slow"], _ => { hung.Wait(Patient); return false; }));
        }
        finally
        {
            hung.Set();
        }
    }

    [Fact]
    public void BriefWait_InTheWindowThread_DoesNotRunItsQueue()
    {
        using var hung = new ManualResetEventSlim();
        bool? answered = null;
        bool ranInside = false, finished = false;
        var thread = new Thread(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(() =>
            {
                bool queued = false;
                dispatcher.InvokeAsync(() => queued = true, System.Windows.Threading.DispatcherPriority.Send);
                answered = BriefWait.Completes(Task.Run(() => hung.Wait(Patient)));
                ranInside = queued;
                hung.Set();
                finished = BriefWait.Completes(Task.Run(() => { }), Patient);
                dispatcher.InvokeShutdown();
            });
            System.Windows.Threading.Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(Patient));
        Assert.False(answered);
        Assert.False(ranInside);
        Assert.True(finished);
    }

    /// <summary>Диск Q: у пам’яті: будь-який каталог існує, крім прибраних; каталоги з назвою hang стоять до сигналу.</summary>
    sealed class Disk : IDisposable
    {
        readonly ManualResetEventSlim answer = new();
        readonly SemaphoreSlim waiting = new(0), finished = new(0);
        readonly System.Collections.Concurrent.ConcurrentQueue<int> threads = new();
        volatile string? hang, removed;

        public volatile string[] Files = ["a.txt"];
        public int Reads => threads.Count;
        public IEnumerable<int> Threads => threads;

        public void Hang(string folder) => hang = folder;
        public void Remove(string folder) => removed = folder;
        public void Answer() => answer.Set();

        public async Task WaitForReaderAsync() => Assert.True(await waiting.WaitAsync(Patient));

        /// <summary>Завислий виклик завершується, і його відповідь уже повернулася до навігації.</summary>
        public async Task AnswerAndFinishAsync()
        {
            Answer();
            Assert.True(await finished.WaitAsync(Patient));
        }

        public IReadOnlyList<DirectoryEntry> Read(string path)
        {
            threads.Enqueue(Environment.CurrentManagedThreadId);
            WaitIfHung(path);
            if (removed is { } gone && path.Contains(gone, StringComparison.Ordinal)) throw new DirectoryNotFoundException("Каталог не існує.");
            return Files.Select(f => new DirectoryEntry(f, path + "\\" + f, false)).ToList();
        }

        public bool IsFile(string path)
        {
            threads.Enqueue(Environment.CurrentManagedThreadId);
            WaitIfHung(path);
            return path.EndsWith(".txt", StringComparison.Ordinal);
        }

        void WaitIfHung(string path)
        {
            if (hang is not { } folder || !path.Contains(folder, StringComparison.Ordinal)) return;
            waiting.Release();
            answer.Wait(Patient);
            finished.Release();
        }

        // Подію не звільняємо: покинуте читання може ще стояти на ній.
        public void Dispose() => answer.Set();
    }

    sealed class Run
    {
        readonly Queue context = new();
        readonly PanelNavigation nav;

        /// <param name="patience">Типово нуль: диск, що стоїть на сигналі, завжди «повільний».</param>
        public Run(bool useModel, Disk disk, TimeSpan? patience = null)
        {
            var session = new Core.Archives.ArchiveSession(System.Text.Encoding.UTF8, new NoStore(), (_, _) => null);
            var folders = new FolderBrowser(read: disk.Read, isFile: disk.IsFile, isNetwork: _ => false);
            nav = new PanelNavigation(Panel, new PanelOptions(), new FeatureFlags { AsyncNavigation = useModel },
                new PanelSources(session, _ => { }, Folders: folders), patience ?? TimeSpan.Zero);
        }

        public Panel Panel { get; } = new();
        public bool IsNavigating => nav.IsNavigating;

        public void Do(Action<PanelNavigation> action)
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                action(nav);
                context.Drain();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        public async Task SettleAsync(Func<bool> done)
        {
            var until = DateTime.UtcNow + Patient;
            while (!done() && DateTime.UtcNow < until)
            {
                Do(_ => { });
                await Task.Delay(10);
            }
            Assert.True(done(), "перехід не завершився");
        }
    }

    sealed class NoStore : Core.Archives.IArchivePasswordStore
    {
        public IReadOnlyList<string> Load() => [];
        public void Add(string password) { }
    }

    sealed class Queue : SynchronizationContext
    {
        readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> posted = new();

        public override void Post(SendOrPostCallback d, object? state) => posted.Enqueue((d, state));

        public void Drain()
        {
            while (posted.TryDequeue(out var p)) p.Callback(p.State);
        }
    }

    sealed class Panel : IPanelNavigationHost
    {
        public List<string> Shown { get; } = new();
        public List<string> Names { get; private set; } = new();
        public List<string> Errors { get; } = new();
        public List<string> Statuses { get; } = new();
        public string Status => Statuses.LastOrDefault() ?? "";
        public string? Selected { get; private set; }
        public bool Cleared { get; private set; }
        public PanelTab ActiveTab { get; set; } = new();
        public bool HasFocus => false;
        public (string? Name, int Index, bool Focus) Cursor => (Selected, 0, false);
        public PanelView<FileItem> View { get; set; } = new(new NaturalNameComparer());

        public void ShowDirectory(string full, List<FileItem> list, string? selectName, bool focus, bool changed)
        {
            Names = list.Select(i => i.Name).ToList();
            Selected = selectName;
            Shown.Add(full);
        }

        public void ShowRefreshed(List<FileItem> list, string? curName, bool focus, int curIdx, bool carryMarks)
        {
            Names = list.Select(i => i.Name).ToList();
            Selected = curName;
        }

        public void ShowError(string message) => Errors.Add(message);

        public void ShowStatus(string message, bool clear)
        {
            Statuses.Add(message);
            Cleared |= clear;
        }
    }
}
