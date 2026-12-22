using System.ComponentModel;
using ByteCommander.Controls;
using ByteCommander.Core.Archives;
using ByteCommander.Core.Navigation;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Мережеві каталоги в панелі (ADR-0024): читання поза UI-потоком, вхід і перелік шар порціями.</summary>
[Collection(nameof(NetworkTestsRunAlone))]
public sealed class PanelNavigationNetworkTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Navigate_ReturnsBeforeTheServerAnswers(bool useModel)
    {
        using var answer = new ManualResetEventSlim();
        var run = new Run(useModel, _ => { answer.Wait(TimeSpan.FromSeconds(10)); return Folder("a.txt"); });

        run.Do(n => n.Navigate(@"\\nas\video"));

        Assert.Equal(0, run.Panel.Shown); // перехід ще триває, а виклик уже повернувся
        answer.Set();
        await run.SettleAsync(() => run.Panel.Shown > 0);
        Assert.Equal(["..", "a.txt"], run.Panel.Names);
        Assert.Empty(run.Panel.Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MappedDrive_IsReadInTheBackground(bool useModel)
    {
        using var answer = new ManualResetEventSlim();
        var run = new Run(useModel, _ => { answer.Wait(TimeSpan.FromSeconds(10)); return Folder("a.txt"); }, isNetwork: OnZ);

        run.Do(n => n.Navigate(@"Z:\video"));

        Assert.Equal(0, run.Panel.Shown);
        answer.Set();
        await run.SettleAsync(() => run.Panel.Shown > 0);
        Assert.Equal(@"Z:\video", run.Panel.Directory);
        Assert.Equal(["..", "a.txt"], run.Panel.Names);
    }

    [Fact]
    public async Task CancelNavigation_StaysInTheShownFolder()
    {
        using var answer = new ManualResetEventSlim();
        var run = new Run(false, p =>
        {
            if (p.Contains("slow", StringComparison.Ordinal)) answer.Wait(TimeSpan.FromSeconds(10));
            return Folder("a.txt");
        }, isNetwork: OnZ);
        run.Do(n => n.Navigate(@"Z:\video"));
        await run.SettleAsync(() => run.Panel.Shown > 0);
        run.Do(n => Assert.False(n.CancelNavigation())); // переходу немає — Esc вільний для іншого

        run.Do(n => n.Navigate(@"Z:\slow"));
        run.Do(n => Assert.True(n.CancelNavigation()));
        await run.SettleAsync(() => run.Panel.Status.Length == 0);
        answer.Set();
        await Task.Delay(100);
        run.Do(_ => { });

        Assert.Equal(1, run.Panel.Shown);
        Assert.Equal(@"Z:\video", run.Panel.Directory);
        Assert.Empty(run.Panel.Errors);
    }

    static bool OnZ(string path) => path.StartsWith("Z:", StringComparison.Ordinal);

    [Fact]
    public async Task Navigate_LogsOnOnceAndRetries_RefreshNeverAsks()
    {
        bool loggedOn = false;
        int prompts = 0;
        var run = new Run(false, _ => loggedOn ? Folder("a.txt") : throw new UnauthorizedAccessException(),
            connect: _ => { prompts++; loggedOn = true; return 0; });

        run.Do(n => n.Navigate(@"\\nas\video"));
        await run.SettleAsync(() => run.Panel.Shown > 0);
        Assert.Equal(1, prompts);

        loggedOn = false;
        run.Do(n => n.Refresh());
        await run.SettleAsync(() => run.Panel.Status.StartsWith("Не вдалося оновити", StringComparison.Ordinal));
        Assert.Equal(1, prompts);
    }

    [Fact]
    public async Task Navigate_CancelledLogon_ShowsTheOriginalError()
    {
        var run = new Run(false, _ => throw new UnauthorizedAccessException("немає доступу"),
            connect: _ => NetworkShares.ErrorCancelled);

        run.Do(n => n.Navigate(@"\\nas\video"));
        await run.SettleAsync(() => run.Panel.Errors.Count > 0);

        Assert.Contains("немає доступу", Assert.Single(run.Panel.Errors));
        Assert.Equal(0, run.Panel.Shown);
    }

    [Fact]
    public async Task Refresh_SelectsTheRequestedEntryFromTheNewListing()
    {
        var files = new[] { "a.txt" };
        var run = new Run(false, _ => Folder(files));
        run.Do(n => n.Navigate(@"\\nas\video"));
        await run.SettleAsync(() => run.Panel.Shown > 0);

        files = ["a.txt", "new.txt"];
        run.Do(n => n.Refresh("new.txt"));
        await run.SettleAsync(() => run.Panel.Selected != null);

        Assert.Equal("new.txt", run.Panel.Selected);
    }

    [Fact]
    public async Task ShareList_HidesAdminSharesAndHasNoParent()
    {
        var run = new Run(false, _ =>
        [
            new DirectoryEntry("video", @"\\nas\video", true, ShareType: 0),
            new DirectoryEntry("C$", @"\\nas\C$", true, ShareType: 0x80000000),
        ]);

        run.Do(n => n.Navigate(@"\\nas"));
        await run.SettleAsync(() => run.Panel.Shown > 0);

        Assert.Equal(["video"], run.Panel.Names);
    }

    [Fact]
    public async Task Logon_TwoCallersForOneShare_ShareOnePrompt()
    {
        using var answer = new ManualResetEventSlim();
        int prompts = 0;
        var logon = new NetworkLogon(() => IntPtr.Zero,
            (_, _) => { Interlocked.Increment(ref prompts); answer.Wait(TimeSpan.FromSeconds(10)); return 0; }, canList: _ => false);

        var first = logon.TryAsync(@"\\nas\video", new UnauthorizedAccessException());
        var second = logon.TryAsync(@"\\nas\video\2024", new UnauthorizedAccessException());
        await Task.Delay(300);
        answer.Set();

        Assert.True(await first);
        Assert.True(await second);
        Assert.Equal(1, prompts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NavigateTyped_FilePath_OpensItsFolderOnTheFile(bool useModel)
    {
        var run = new Run(useModel, _ => Folder("a.txt"), isFile: p => p.EndsWith("a.txt", StringComparison.Ordinal));

        run.Do(n => n.NavigateTyped(@"\\nas\video\a.txt"));
        await run.SettleAsync(() => run.Panel.Shown > 0);

        Assert.Equal(@"\\nas\video", run.Panel.Directory);
        Assert.Equal("a.txt", run.Panel.Selected);
    }

    [Fact]
    public async Task NavigateTyped_AbandonedCheck_ChangesNothing()
    {
        using var answer = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        using var checkedOnServer = new ManualResetEventSlim();
        var run = new Run(false, _ => Folder("a.txt"), isFile: p =>
        {
            if (!p.Contains("slow", StringComparison.Ordinal)) return false;
            started.Set();
            answer.Wait(TimeSpan.FromSeconds(10));
            checkedOnServer.Set();
            return true;
        });

        run.Do(n => n.NavigateTyped(@"\\slow\video\a.txt"));
        Assert.True(started.Wait(TimeSpan.FromSeconds(10))); // скасована до старту перевірка не виконується взагалі
        run.Do(n => n.NavigateTyped(@"\\nas\video"));
        await run.SettleAsync(() => run.Panel.Shown > 0);
        answer.Set();
        Assert.True(checkedOnServer.Wait(TimeSpan.FromSeconds(10)));
        await Task.Delay(100);
        run.Do(_ => { });

        Assert.Equal(1, run.Panel.Shown);
        Assert.Equal(@"\\nas\video", run.Panel.Directory);
        Assert.Empty(run.Panel.Errors);
    }

    [Fact]
    public async Task Logon_CancelledBeforeThePrompt_DoesNotShowIt()
    {
        using var cancel = new CancellationTokenSource();
        int prompts = 0;
        var logon = new NetworkLogon(() => IntPtr.Zero, (_, _) => { prompts++; return 0; },
            canList: _ => { cancel.Cancel(); return false; });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => logon.TryAsync(@"\\nas\video\2024", new UnauthorizedAccessException(), cancel.Token));

        Assert.Equal(0, prompts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refresh_DeletedFolderTree_ClimbsToTheNearestExistingOne(bool useModel)
    {
        bool deleted = false;
        var run = new Run(useModel, p => deleted && p.StartsWith(@"\\nas\video\a", StringComparison.Ordinal)
            ? throw new DirectoryNotFoundException()
            : Folder("x.txt"));
        run.Do(n => n.Navigate(@"\\nas\video\a\b"));
        await run.SettleAsync(() => run.Panel.Shown > 0);

        deleted = true;
        run.Do(n => n.Refresh());
        await run.SettleAsync(() => run.Panel.Directory == @"\\nas\video");

        Assert.Empty(run.Panel.Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenTab_PathWithTrailingSeparator_ShowsIt(bool useModel)
    {
        var run = new Run(useModel, _ => Folder("a.txt"));
        run.Panel.ActiveTab.Location = @"\\nas\video\folder\";

        run.Do(n => n.OpenTab(run.Panel.ActiveTab));
        await run.SettleAsync(() => run.Panel.Shown > 0);

        Assert.Equal(@"\\nas\video\folder", run.Panel.Directory);
        Assert.Empty(run.Panel.Errors);
    }

    [Fact]
    public void ReadPages_CollectsEveryPage()
    {
        var pages = new Queue<(int, IReadOnlyList<string>)>([(234, ["a", "b"]), (234, ["c"]), (0, ["d"])]);

        Assert.Equal(["a", "b", "c", "d"], NetworkShares.ReadPages(pages.Dequeue));
        Assert.Empty(pages);
    }

    [Theory]
    [InlineData(53, 0)]  // помилка сервера
    [InlineData(234, 0)] // «є ще», але порція порожня: перелік не просувається
    public void ReadPages_Throws_InsteadOfTruncatingOrLooping(int code, int count) =>
        Assert.Equal(code, Assert.Throws<Win32Exception>(() =>
            NetworkShares.ReadPages(() => (code, (IReadOnlyList<string>)new string[count]))).NativeErrorCode);

    static IReadOnlyList<DirectoryEntry> Folder(params string[] files) =>
        files.Select(f => new DirectoryEntry(f, @"\\nas\video\" + f, false)).ToList();

    sealed class Run
    {
        readonly Queue context = new();
        readonly PanelNavigation nav;

        public Run(bool useModel, Func<string, IReadOnlyList<DirectoryEntry>> read, Func<string, int>? connect = null,
            Func<string, bool>? isFile = null, Func<string, bool>? isNetwork = null)
        {
            var logon = new NetworkLogon(() => IntPtr.Zero, (target, _) => connect!(target), canList: _ => false);
            var session = new ArchiveSession(System.Text.Encoding.UTF8, new NoStore(), (_, _) => null);
            var sources = new PanelSources(session, _ => { }, Folders: new FolderBrowser(logon, read, isFile ?? (_ => false), isNetwork));
            nav = new PanelNavigation(Panel, new PanelOptions(), new FeatureFlags { AsyncNavigation = useModel }, sources);
        }

        public Panel Panel { get; } = new();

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
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!done() && DateTime.UtcNow < until)
            {
                Do(_ => { });
                await Task.Delay(10);
            }
            Assert.True(done(), "перехід не завершився");
        }
    }

    sealed class NoStore : IArchivePasswordStore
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
        public int Shown;
        public string Directory = "";
        public string Status = "";
        public string? Selected;
        public List<string> Names { get; private set; } = new();
        public List<string> Errors { get; } = new();
        public PanelTab ActiveTab { get; } = new();
        public bool HasFocus => false;
        public (string? Name, int Index, bool Focus) Cursor => (null, 0, false);
        public PanelView<FileItem> View { get; set; } = new(new NaturalNameComparer());

        public void ShowDirectory(string full, List<FileItem> list, string? selectName, bool focus, bool changed)
        {
            Names = list.Select(i => i.Name).ToList();
            Directory = full;
            Selected = selectName;
            Shown++;
        }

        public void ShowRefreshed(List<FileItem> list, string? curName, bool focus, int curIdx, bool carryMarks) => Selected = curName;
        public void ShowError(string message) => Errors.Add(message);
        public void ShowStatus(string message, bool clear) => Status = message;
    }
}

/// <summary>Іконки оболонки не розраховані на паралельні виклики з тестів: застосунок бере їх лише в UI-потоці.</summary>
[CollectionDefinition(nameof(NetworkTestsRunAlone), DisableParallelization = true)]
public sealed class NetworkTestsRunAlone;
