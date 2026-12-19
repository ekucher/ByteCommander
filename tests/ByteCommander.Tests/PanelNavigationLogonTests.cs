using ByteCommander.Controls;
using ByteCommander.Core.Navigation;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Вхід під час переходу (ADR-0024): повтор після успішного входу, без вікна під час оновлення.</summary>
public sealed class PanelNavigationLogonTests : IDisposable
{
    readonly TestWorkspace ws = new();

    public void Dispose() => ws.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Navigate_RetriesOnceAfterLogon_AndRefreshNeverAsks(bool useModel)
    {
        var dir = Path.Combine(ws.Fresh("logon-" + useModel), "share");
        var panel = new Panel(dir);
        var previous = SynchronizationContext.Current;
        var queue = new Queue();
        SynchronizationContext.SetSynchronizationContext(queue);
        try
        {
            var nav = new PanelNavigation(panel, new PanelOptions(), new FeatureFlags { AsyncNavigation = useModel });

            nav.Navigate(dir); // каталогу ще немає: «вхід» його створює
            queue.Drain();

            Assert.Equal(1, panel.Logons);
            Assert.Equal(1, panel.Shown);
            Assert.Empty(panel.Errors);

            Directory.Delete(dir);
            nav.Refresh();
            queue.Drain();

            // Оновлення не питає пароль для зниклого каталогу; наступний перехід (фолбек до батька) вдається без входу.
            Assert.Equal(1, panel.Logons);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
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

    sealed class Panel(string dir) : IPanelNavigationHost
    {
        public int Logons, Shown;
        public List<string> Errors { get; } = new();
        public PanelTab ActiveTab { get; } = new();
        public bool HasFocus => false;
        public (string? Name, int Index, bool Focus) Cursor => (null, 0, false);
        public PanelView<FileItem> View { get; set; } = new(new NaturalNameComparer());

        public bool TryLogon(string path, Exception error)
        {
            Logons++;
            Directory.CreateDirectory(dir);
            return true;
        }

        public void ShowDirectory(string full, List<FileItem> list, string? selectName, bool focus, bool changed) => Shown++;
        public void ShowRefreshed(List<FileItem> list, string? curName, bool focus, int curIdx, bool carryMarks) { }
        public void ShowError(string message) => Errors.Add(message);
    }
}
