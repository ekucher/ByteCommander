using ByteCommander.Core.Navigation;

namespace ByteCommander.Core.Tests;

/// <summary>
/// Асинхронна модель панелі. Завантажувач — TaskCompletionSource на кожен виклик, годинник — ручний TimeProvider,
/// тож тести детерміновані: без диска, без Thread.Sleep і без реального часу.
/// </summary>
public sealed class PanelModelTests
{
    // ---------------------------------------------------------------- допоміжне

    sealed class Entry(string name, bool isDirectory = false, long size = 0) : IPanelEntry
    {
        public string Name { get; } = name;
        public bool IsDirectory { get; } = isDirectory;
        public bool IsParent => Name == "..";
        public long EffectiveSize { get; } = size;
        public DateTime Modified => DateTime.UnixEpoch;
        public string Extension => System.IO.Path.GetExtension(Name);
        public bool IsMarked { get; set; }
    }

    sealed record LoadCall(string Path, TaskCompletionSource<Listing<Entry>> Tcs, CancellationToken Token)
    {
        public void Complete(params Entry[] items) => Tcs.SetResult(new Listing<Entry>(Path, items));
        public void Fail(Exception ex) => Tcs.SetException(ex);
    }

    sealed class FakeLoader
    {
        readonly object gate = new();
        readonly List<(int Count, TaskCompletionSource<LoadCall> Tcs)> waiters = new();

        public List<LoadCall> Calls { get; } = new();

        public LoadCall Last
        {
            get
            {
                lock (gate) return Calls[^1];
            }
        }

        public Task<Listing<Entry>> Load(string path, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<Listing<Entry>>();
            var call = new LoadCall(path, tcs, ct);
            List<TaskCompletionSource<LoadCall>> ready;
            lock (gate)
            {
                Calls.Add(call);
                ready = waiters.Where(w => w.Count == Calls.Count).Select(w => w.Tcs).ToList();
                waiters.RemoveAll(w => w.Count == Calls.Count);
            }
            foreach (var w in ready) w.TrySetResult(call);
            return tcs.Task;
        }

        /// <summary>Завершується, коли відбудеться виклик номер <paramref name="count"/> (з 1).</summary>
        public Task<LoadCall> WaitForCall(int count)
        {
            lock (gate)
            {
                if (Calls.Count >= count) return Task.FromResult(Calls[count - 1]);
                var tcs = new TaskCompletionSource<LoadCall>(TaskCreationOptions.RunContinuationsAsynchronously);
                waiters.Add((count, tcs));
                return tcs.Task;
            }
        }
    }

    /// <summary>Ручний годинник: таймери спрацьовують лише в <see cref="Advance"/>.</summary>
    sealed class ManualTimeProvider : TimeProvider
    {
        readonly object gate = new();
        readonly List<ManualTimer> timers = new();
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            lock (gate) return now;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new ManualTimer(this, callback, state);
            t.Change(dueTime, period);
            return t;
        }

        public void Advance(TimeSpan by)
        {
            List<ManualTimer> due;
            lock (gate)
            {
                now += by;
                due = timers.Where(t => t.DueAt <= now).ToList();
                foreach (var t in due) timers.Remove(t);
            }
            foreach (var t in due) t.Fire();
        }

        sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset DueAt { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner.gate)
                {
                    owner.timers.Remove(this);
                    if (dueTime == Timeout.InfiniteTimeSpan) return true;
                    DueAt = owner.now + dueTime;
                    owner.timers.Add(this);
                }
                return true;
            }

            public void Fire() => callback(state);

            public void Dispose()
            {
                lock (owner.gate) owner.timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>Батько без диска: «C:\a\b» → «C:\a», «C:\a» → «C:\», корінь → null.</summary>
    static string? ParentOf(string path)
    {
        var trimmed = path.TrimEnd('\\');
        int i = trimmed.LastIndexOf('\\');
        if (i < 0 || trimmed.Length == 2) return null;
        return i == 2 ? trimmed[..3] : trimmed[..i];
    }

    readonly FakeLoader loader = new();
    readonly ManualTimeProvider time = new();

    PanelModel<Entry> NewModel(TimeSpan? timeout = null) =>
        new(loader.Load, ParentOf, StringComparer.OrdinalIgnoreCase, timeout, time);

    /// <summary>Модель, що послідовно (з успіхом) пройшла каталоги <paramref name="paths"/>.</summary>
    async Task<PanelModel<Entry>> Visited(params string[] paths)
    {
        var m = NewModel();
        foreach (var p in paths)
        {
            var task = m.NavigateAsync(p);
            loader.Last.Complete(new Entry("x.txt"));
            Assert.Equal(NavigationStatus.Loaded, (await task).Status);
        }
        return m;
    }

    // ---------------------------------------------------------------- переходи й гонки

    [Fact]
    public async Task Navigate_Success_AppliesListingPathAndItems()
    {
        var m = NewModel();

        var task = m.NavigateAsync(@"c:\docs");
        loader.Last.Tcs.SetResult(new Listing<Entry>(@"C:\Docs", [new Entry("a.txt"), new Entry("b.txt")]));
        var result = await task;

        Assert.Equal(NavigationStatus.Loaded, result.Status);
        Assert.Equal(@"C:\Docs", m.CurrentPath);
        Assert.Equal(["a.txt", "b.txt"], m.View.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task StaleNavigation_CompletingLater_IsNotApplied()
    {
        var m = NewModel();
        var a = m.NavigateAsync(@"C:\a");
        var callA = loader.Last;
        var b = m.NavigateAsync(@"C:\b");
        loader.Last.Complete(new Entry("from-b"));
        await b;

        callA.Complete(new Entry("from-a"));

        Assert.Equal(NavigationStatus.Superseded, (await a).Status);
        Assert.Equal(@"C:\b", m.CurrentPath);
        Assert.Equal(["from-b"], m.View.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task FastAThenB_OnlyBEntersHistory()
    {
        var m = await Visited(@"C:\start");
        _ = m.NavigateAsync(@"C:\a");
        var b = m.NavigateAsync(@"C:\b");
        loader.Last.Complete();
        await b;

        var back = m.BackAsync();

        Assert.Equal(@"C:\start", loader.Last.Path);
        loader.Last.Complete();
        await back;
        Assert.False(m.CanGoBack);
    }

    [Fact]
    public void NewNavigation_CancelsTokenOfPreviousLoad()
    {
        var m = NewModel();
        _ = m.NavigateAsync(@"C:\a");
        var tokenA = loader.Last.Token;

        _ = m.NavigateAsync(@"C:\b");

        Assert.True(tokenA.IsCancellationRequested);
        Assert.False(loader.Last.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Timeout_ReturnsTimedOut_AndModelStaysOnOldDirectory()
    {
        var m = await Visited(@"C:\old");
        var task = m.NavigateAsync(@"\\server\hung");

        time.Advance(PanelModel<Entry>.DefaultTimeout);

        Assert.Equal(NavigationStatus.TimedOut, (await task).Status);
        Assert.Equal(@"C:\old", m.CurrentPath);
        Assert.False(m.CanGoBack);
        Assert.False(m.IsLoading);
    }

    [Fact]
    public async Task Timeout_JustBeforeDefault_DoesNotFire()
    {
        var m = NewModel();
        var task = m.NavigateAsync(@"C:\slow");

        time.Advance(PanelModel<Entry>.DefaultTimeout - TimeSpan.FromMilliseconds(1));
        loader.Last.Complete();

        Assert.Equal(NavigationStatus.Loaded, (await task).Status);
    }

    [Fact]
    public async Task Timeout_UsesConstructorParameter()
    {
        var m = NewModel(TimeSpan.FromSeconds(2));
        var task = m.NavigateAsync(@"C:\slow");

        time.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(NavigationStatus.TimedOut, (await task).Status);
    }

    [Fact]
    public async Task AbandonedLoad_CompletingAfterTimeout_IsIgnored()
    {
        var m = await Visited(@"C:\old");
        var task = m.NavigateAsync(@"C:\hung");
        var hung = loader.Last;
        time.Advance(PanelModel<Entry>.DefaultTimeout);
        await task;

        hung.Complete(new Entry("late"));

        Assert.True(hung.Token.IsCancellationRequested);
        Assert.Equal(@"C:\old", m.CurrentPath);
        Assert.Equal(["x.txt"], m.View.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task LoadFailure_ReturnsFailed_AndKeepsDirectoryAndHistory()
    {
        var m = await Visited(@"C:\a", @"C:\b");
        var error = new UnauthorizedAccessException("немає доступу");

        var task = m.NavigateAsync(@"C:\secret");
        loader.Last.Fail(error);
        var result = await task;

        Assert.Equal(NavigationStatus.Failed, result.Status);
        Assert.Same(error, result.Error);
        Assert.Equal(@"C:\b", m.CurrentPath);
        Assert.False(m.CanGoForward);
        var back = m.BackAsync();
        Assert.Equal(@"C:\a", loader.Last.Path);
        loader.Last.Complete();
        await back;
        Assert.False(m.CanGoBack);
    }

    [Fact]
    public async Task History_ChangesOnlyAfterSuccessfulApply()
    {
        var m = await Visited(@"C:\a");

        var task = m.NavigateAsync(@"C:\b");
        Assert.False(m.CanGoBack);
        Assert.Equal(@"C:\a", m.CurrentPath);

        loader.Last.Complete();
        await task;
        Assert.True(m.CanGoBack);
    }

    [Fact]
    public async Task IsLoading_TrueWhilePending_FalseAfter()
    {
        var m = NewModel();

        var task = m.NavigateAsync(@"C:\a");
        Assert.True(m.IsLoading);

        loader.Last.Complete();
        await task;
        Assert.False(m.IsLoading);
    }

    [Fact]
    public async Task CallerCancellation_ThrowsOperationCanceled_AndModelUnchanged()
    {
        var m = await Visited(@"C:\a");
        using var cts = new CancellationTokenSource();

        var task = m.NavigateAsync(@"C:\b", ct: cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(loader.Last.Token.IsCancellationRequested);
        Assert.Equal(@"C:\a", m.CurrentPath);
        Assert.False(m.CanGoBack);
        Assert.False(m.IsLoading);
    }

    // ---------------------------------------------------------------- історія

    [Fact]
    public async Task BackTwiceWhilePending_GoesTwoSteps()
    {
        var m = await Visited(@"C:\a", @"C:\b", @"C:\c");

        var first = m.BackAsync();
        var second = m.BackAsync();
        Assert.Equal(@"C:\a", loader.Last.Path);
        loader.Last.Complete();

        Assert.Equal(NavigationStatus.Superseded, (await first).Status);
        Assert.Equal(NavigationStatus.Loaded, (await second).Status);
        Assert.Equal(@"C:\a", m.CurrentPath);
        Assert.False(m.CanGoBack);
        // Обидва кроки записані у «вперед»: найближчий — b.
        _ = m.ForwardAsync();
        Assert.Equal(@"C:\b", loader.Last.Path);
    }

    [Fact]
    public async Task BackThenForwardWhilePending_ReloadsCurrentWithoutHistoryChange()
    {
        var m = await Visited(@"C:\a", @"C:\b");

        _ = m.BackAsync();
        var forward = m.ForwardAsync();
        Assert.Equal(@"C:\b", loader.Last.Path);
        loader.Last.Complete();
        await forward;

        Assert.Equal(@"C:\b", m.CurrentPath);
        Assert.True(m.CanGoBack);
        Assert.False(m.CanGoForward);
    }

    /// <summary>Виклик завантажувача номер <paramref name="count"/> (після відкинутого запису він іде в продовженні).</summary>
    async Task<LoadCall> NextCall(int count)
    {
        var call = await loader.WaitForCall(count).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(count, loader.Calls.Count);
        return call;
    }

    [Fact]
    public async Task BackDeadEntry_IsDiscarded_AndNextEntryIsTried()
    {
        var m = await Visited(@"C:\a", @"C:\b", @"C:\c");
        var failed = new List<string>();

        var task = m.BackAsync((p, _) => failed.Add(p));
        int n = loader.Calls.Count;
        loader.Last.Fail(new DirectoryNotFoundException());
        var second = await NextCall(n + 1);
        Assert.Equal(@"C:\a", second.Path);
        second.Complete();

        Assert.Equal(NavigationStatus.Loaded, (await task).Status);
        Assert.Equal(@"C:\a", m.CurrentPath);
        Assert.Equal([@"C:\b"], failed);
        Assert.False(m.CanGoBack);
        // Мертвий «b» відкинуто: вперед лише «c».
        _ = m.ForwardAsync();
        Assert.Equal(@"C:\c", loader.Last.Path);
    }

    [Fact]
    public async Task BackAllEntriesDead_FailedWithLastError_HistoryEmptied_CurrentKept()
    {
        var m = await Visited(@"C:\a", @"C:\b", @"C:\c");
        var failed = new List<string>();
        var last = new DirectoryNotFoundException("a");

        var task = m.BackAsync((p, _) => failed.Add(p));
        int n = loader.Calls.Count;
        loader.Last.Fail(new DirectoryNotFoundException("b"));
        (await NextCall(n + 1)).Fail(last);
        var result = await task;

        Assert.Equal(NavigationStatus.Failed, result.Status);
        Assert.Same(last, result.Error);
        Assert.Equal([@"C:\b", @"C:\a"], failed);
        Assert.Equal(@"C:\c", m.CurrentPath);
        Assert.False(m.CanGoBack);
        Assert.False(m.CanGoForward);
    }

    [Fact]
    public async Task BackSearchCanceledByCaller_DoesNotDiscardEntryBeingLoaded()
    {
        var m = await Visited(@"C:\a", @"C:\b", @"C:\c");
        using var cts = new CancellationTokenSource();

        var task = m.BackAsync(ct: cts.Token);
        int n = loader.Calls.Count;
        loader.Last.Fail(new DirectoryNotFoundException());
        await NextCall(n + 1);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);

        Assert.True(m.CanGoBack);
        _ = m.BackAsync();
        Assert.Equal(@"C:\a", loader.Last.Path);
    }

    [Fact]
    public async Task BackSuperseded_DoesNotDiscardEntry()
    {
        var m = await Visited(@"C:\a", @"C:\b");
        var back = m.BackAsync();

        _ = m.NavigateAsync(@"C:\other");
        loader.Calls[^2].Fail(new DirectoryNotFoundException());

        Assert.Equal(NavigationStatus.Superseded, (await back).Status);
        Assert.True(m.CanGoBack);
        _ = m.BackAsync();
        Assert.Equal(@"C:\a", loader.Last.Path);
    }

    [Fact]
    public async Task BackTimeout_DoesNotDiscardEntry()
    {
        var m = await Visited(@"C:\a", @"C:\b");

        var task = m.BackAsync();
        time.Advance(PanelModel<Entry>.DefaultTimeout);

        Assert.Equal(NavigationStatus.TimedOut, (await task).Status);
        Assert.Equal(@"C:\b", m.CurrentPath);
        Assert.True(m.CanGoBack);
        _ = m.BackAsync();
        Assert.Equal(@"C:\a", loader.Last.Path);
    }

    [Fact]
    public async Task BackWithEmptyHistory_IsSkipped_AndDoesNotCancelPending()
    {
        var m = NewModel();
        _ = m.NavigateAsync(@"C:\a");
        var pending = loader.Last;

        var result = await m.BackAsync();

        Assert.Equal(NavigationStatus.Skipped, result.Status);
        Assert.False(pending.Token.IsCancellationRequested);
        Assert.Single(loader.Calls);
    }

    [Fact]
    public async Task BackToParent_SelectsDirectoryWeCameFrom()
    {
        var m = NewModel();
        var t1 = m.NavigateAsync(@"C:\a");
        loader.Last.Complete(new Entry("x"), new Entry("sub", true), new Entry("z"));
        await t1;
        var t2 = m.NavigateAsync(@"C:\a\sub");
        loader.Last.Complete(new Entry("inner"));
        await t2;

        var back = m.BackAsync();
        loader.Last.Complete(new Entry("x"), new Entry("sub", true), new Entry("z"));
        await back;

        Assert.Equal("sub", m.SelectedName);
    }

    // ---------------------------------------------------------------- Go Up

    [Fact]
    public async Task GoUp_FromRoot_IsSkippedWithoutLoad()
    {
        var m = await Visited(@"C:\");
        int calls = loader.Calls.Count;

        var result = await m.GoUpAsync();

        Assert.Equal(NavigationStatus.Skipped, result.Status);
        Assert.Equal(calls, loader.Calls.Count);
        Assert.Equal(@"C:\", m.CurrentPath);
    }

    [Fact]
    public async Task GoUp_LoadsParent_SelectsChild_AndRecordsHistory()
    {
        var m = await Visited(@"C:\a\sub");

        var task = m.GoUpAsync();
        Assert.Equal(@"C:\a", loader.Last.Path);
        loader.Last.Complete(new Entry("first", true), new Entry("sub", true));
        await task;

        Assert.Equal("sub", m.SelectedName);
        Assert.Equal(1, m.SelectedIndex);
        Assert.True(m.CanGoBack);
    }

    [Fact]
    public async Task GoUp_WithoutCurrentDirectory_IsSkipped()
    {
        var m = NewModel();

        Assert.Equal(NavigationStatus.Skipped, (await m.GoUpAsync()).Status);
        Assert.Empty(loader.Calls);
    }

    // ---------------------------------------------------------------- оновлення

    [Fact]
    public async Task Refresh_DoesNotCancelPendingNavigation()
    {
        var m = await Visited(@"C:\a");
        var nav = m.NavigateAsync(@"C:\b");
        var pending = loader.Last;
        int calls = loader.Calls.Count;

        var refresh = m.RefreshAsync();

        Assert.False(pending.Token.IsCancellationRequested);
        Assert.Equal(calls, loader.Calls.Count);
        pending.Complete();
        Assert.Equal(NavigationStatus.Loaded, (await nav).Status);
        Assert.Equal(NavigationStatus.Loaded, (await refresh).Status);
        Assert.Equal(@"C:\b", m.CurrentPath);
    }

    [Fact]
    public async Task SeveralRefreshes_MergeIntoOneLoad()
    {
        var m = await Visited(@"C:\a");
        int calls = loader.Calls.Count;

        var r1 = m.RefreshAsync();
        var r2 = m.RefreshAsync();
        var r3 = m.RefreshAsync();
        loader.Last.Complete(new Entry("new.txt"));
        await Task.WhenAll(r1, r2, r3);

        Assert.Equal(calls + 1, loader.Calls.Count);
        Assert.Equal(["new.txt"], m.View.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task Refresh_TakesSelectionAtApplyTime()
    {
        var m = NewModel();
        var nav = m.NavigateAsync(@"C:\a");
        loader.Last.Complete(new Entry("1"), new Entry("2"), new Entry("3"));
        await nav;

        var refresh = m.RefreshAsync();
        m.Select(2); // курсор рушив, доки йшло читання
        loader.Last.Complete(new Entry("0"), new Entry("1"), new Entry("2"), new Entry("3"));
        await refresh;

        Assert.Equal("3", m.SelectedName);
        Assert.Equal(3, m.SelectedIndex);
    }

    [Fact]
    public async Task Refresh_CarriesOverMarksByName()
    {
        var m = NewModel();
        var nav = m.NavigateAsync(@"C:\a");
        loader.Last.Complete(new Entry("keep.txt") { IsMarked = true }, new Entry("other.txt"));
        await nav;

        var refresh = m.RefreshAsync();
        var fresh = new[] { new Entry("KEEP.txt"), new Entry("other.txt") };
        loader.Last.Complete(fresh);
        await refresh;

        Assert.True(fresh[0].IsMarked);
        Assert.False(fresh[1].IsMarked);
    }

    [Fact]
    public async Task RefreshFailure_KeepsModel()
    {
        var m = await Visited(@"C:\a");

        var refresh = m.RefreshAsync();
        loader.Last.Fail(new DirectoryNotFoundException());

        Assert.Equal(NavigationStatus.Failed, (await refresh).Status);
        Assert.Equal(@"C:\a", m.CurrentPath);
        Assert.Equal(["x.txt"], m.View.Items.Select(i => i.Name));
    }

    // ---------------------------------------------------------------- вибір, сортування, фільтр, параметри

    [Fact]
    public async Task Navigate_SelectsByName_OrFirstWhenMissing()
    {
        var m = NewModel();
        var t1 = m.NavigateAsync(@"C:\a", "b.txt");
        loader.Last.Complete(new Entry("a.txt"), new Entry("b.txt"));
        await t1;
        Assert.Equal(1, m.SelectedIndex);

        var t2 = m.NavigateAsync(@"C:\c", "missing");
        loader.Last.Complete(new Entry("a.txt"), new Entry("b.txt"));
        await t2;
        Assert.Equal(0, m.SelectedIndex);
    }

    [Fact]
    public async Task Sort_IsPreservedBetweenNavigations()
    {
        var m = NewModel();
        m.View.SetSort(PanelSortKey.Size, descending: true);

        var task = m.NavigateAsync(@"C:\a");
        loader.Last.Complete(new Entry("small", size: 1), new Entry("big", size: 100));
        await task;

        Assert.Equal(PanelSortKey.Size, m.View.SortBy);
        Assert.True(m.View.SortDescending);
        Assert.Equal(["big", "small"], m.View.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task Filter_ResetOnNewDirectory_KeptOnRefresh()
    {
        var m = await Visited(@"C:\a");
        m.View.SetFilter("x");

        var refresh = m.RefreshAsync();
        loader.Last.Complete(new Entry("x.txt"));
        await refresh;
        Assert.Equal("x", m.View.Filter);

        var nav = m.NavigateAsync(@"C:\b");
        loader.Last.Complete(new Entry("y.txt"));
        await nav;
        Assert.Equal("", m.View.Filter);
    }

    [Fact]
    public async Task PanelOptions_AreReadByLoaderAndUntouchedByNavigation()
    {
        var options = new PanelOptions { ShowHidden = true };
        var seen = new List<bool>();
        var m = new PanelModel<Entry>((p, ct) =>
        {
            seen.Add(options.ShowHidden);
            return Task.FromResult(new Listing<Entry>(p, []));
        }, ParentOf, StringComparer.OrdinalIgnoreCase, timeProvider: time);

        await m.NavigateAsync(@"C:\a");
        options.ShowHidden = false;
        await m.NavigateAsync(@"C:\b");

        Assert.Equal([true, false], seen);
        Assert.False(options.ShowHidden);
    }

    /// <summary>Контекст, що лише складає продовження в чергу (як диспетчер UI, поки обробник не повернув керування).</summary>
    sealed class QueueContext : SynchronizationContext
    {
        public Queue<(SendOrPostCallback Callback, object? State)> Posted { get; } = new();

        public override void Post(SendOrPostCallback d, object? state) => Posted.Enqueue((d, state));

        public void RunAll()
        {
            while (Posted.TryDequeue(out var p)) p.Callback(p.State);
        }
    }

    /// <summary>
    /// G4-5 спирається на це: навіть із завершеним завантажувачем (Task.FromResult) результат застосовується
    /// лише в продовженні через чергу контексту, а не всередині виклику. Тому синхронні методи FilePanel при вимкненому
    /// прапорці AsyncNavigation не можуть іти через модель і лишаються на попередньому синхронному коді.
    /// </summary>
    [Fact]
    public async Task CompletedLoader_StillAppliesOnlyViaPostedContinuation()
    {
        var ctx = new QueueContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(ctx);
        try
        {
            var m = new PanelModel<Entry>((p, ct) => Task.FromResult(new Listing<Entry>(p, [new Entry("a.txt")])),
                                          ParentOf, StringComparer.OrdinalIgnoreCase, timeProvider: time);

            var task = m.NavigateAsync(@"C:\a");

            Assert.False(task.IsCompleted);
            Assert.Null(m.CurrentPath);
            Assert.NotEmpty(ctx.Posted);

            ctx.RunAll();

            Assert.True(task.IsCompletedSuccessfully);
            Assert.Equal(NavigationStatus.Loaded, (await task).Status);
            Assert.Equal(@"C:\a", m.CurrentPath);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void Constructor_RejectsNonPositiveTimeout()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NewModel(TimeSpan.Zero));
    }
}
