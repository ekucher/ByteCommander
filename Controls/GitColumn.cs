using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ByteCommander.Core.Git;
using ByteCommander.Core.Vfs;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>
/// Git у панелі: гілка в рядку шляху й колонка стану файлів. Стежить за списком панелі сам, за змінами у вкладених
/// каталогах і в самому репозиторії (коміт чи push деінде); запит іде у фоні й скасовується новим. Помилка чи відсутність git панелі не заважають.
/// </summary>
sealed class GitColumn : IDisposable
{
    const double ColumnWidth = 34;
    /// <summary>Пауза перед запуском: під час копіювання список оновлюється часто.</summary>
    static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);
    static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(2);

    readonly ListView list;
    readonly GridViewColumn column;
    readonly TextBlock branch;
    readonly Func<string> currentPath;
    readonly Action widthChanged;
    readonly GitStatusService service;
    readonly DependencyPropertyDescriptor itemsSource =
        DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(ListView));

    readonly DispatcherTimer poll = new() { Interval = PollEvery };
    CancellationTokenSource? pending;
    long stamp;
    /// <summary>Зміни в дереві перегляданого каталогу; їх забирає таймер, щоб потік подій не скасовував запит без кінця.</summary>
    readonly DirectoryWatcher tree = new(recursive: true);
    string watched = "";
    volatile bool dirty;
    GitRepoStatus? shown;
    string shownPath = "";
    bool unavailable;

    public GitColumn(ListView list, GridViewColumn column, TextBlock branch, Func<string> currentPath, Action widthChanged,
        GitStatusService? service = null)
    {
        (this.list, this.column, this.branch, this.currentPath, this.widthChanged) = (list, column, branch, currentPath, widthChanged);
        this.service = service ?? new GitStatusService(new GitProcessRunner());
        itemsSource.AddValueChanged(list, OnItemsReplaced);
        poll.Tick += OnPoll;
        tree.Changed += () => dirty = true;
    }

    public void Dispose()
    {
        itemsSource.RemoveValueChanged(list, OnItemsReplaced);
        poll.Stop();
        tree.Dispose();
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
    }

    void OnItemsReplaced(object? sender, EventArgs e) => Refresh();

    async void OnPoll(object? sender, EventArgs e)
    {
        if (shown is not { } repo) return;
        poll.Stop();
        try
        {
            var now = await Task.Run(() => GitMetadata.Stamp(repo.GitDirectory, repo.CommonDirectory));
            if (!ReferenceEquals(repo, shown)) return; // уже показано інший стан — його запит сам запустить таймер
            if (dirty || now != stamp) Refresh();
            else poll.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            poll.Start(); // git саме переписує файли — перевіримо наступного разу
        }
    }

    async void Refresh()
    {
        poll.Stop();
        pending?.Cancel();
        pending?.Dispose();
        pending = null;

        var path = currentPath();
        // Того самого каталогу: одразу попередній стан, щоб колонка не блимала. Іншого: прибираємо чужу гілку.
        Show(path, path == shownPath ? shown : null);
        // Мережа, сервер і «точні» імена: git або не зрозуміє шлях, або прочитає сусідню теку.
        if (unavailable || path.Length == 0 || VfsPath.IsRemote(path) || ExactPath.NeedsExact(path)
            || UncPath.IsUnc(ExactPath.Plain(path)))
        {
            Watch("");
            return;
        }
        Watch(path);

        var request = pending = new CancellationTokenSource();
        var token = request.Token; // джерело може бути звільнене наступним запитом раніше, ніж запуститься задача
        try
        {
            await Task.Delay(Settle, token);
            var known = shown;
            dirty = false;
            var (repo, seen) = await Task.Run(() => Query(path, known, token), token);
            if (token.IsCancellationRequested || path != currentPath()) return;
            stamp = seen;
            Show(path, repo);
            if (repo != null) poll.Start();
            else Watch("");
        }
        catch (OperationCanceledException)
        {
            // список змінився — запит застарів, його замінює новий
        }
        catch (GitUnavailableException)
        {
            unavailable = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            // стан git — довідковий: панель працює без нього
        }
    }

    /// <summary>Стежить за деревом каталогу; порожній шлях — припиняє.</summary>
    void Watch(string path)
    {
        if (path == watched) return;
        watched = path;
        if (path.Length == 0) tree.Dispose();
        else tree.Watch(path);
    }

    /// <summary>
    /// Відбиток службових файлів береться до запиту (для вже відомого репозиторію), щоб коміт під час нього
    /// не загубився.
    /// </summary>
    async Task<(GitRepoStatus? Repo, long Stamp)> Query(string path, GitRepoStatus? known, CancellationToken ct)
    {
        if (LocalPaths.InArchive(path)) return (null, 0);
        long before = known == null ? 0 : GitMetadata.Stamp(known.GitDirectory, known.CommonDirectory);
        var repo = await service.QueryAsync(path, ct);
        if (repo == null) return (null, 0);
        bool same = known != null && repo.GitDirectory == known.GitDirectory;
        return (repo, same ? before : GitMetadata.Stamp(repo.GitDirectory, repo.CommonDirectory));
    }

    void Show(string path, GitRepoStatus? repo)
    {
        (shownPath, shown) = (path, repo);
        var items = list.Items.OfType<FileItem>().ToList();
        var states = repo?.ForListing(items.Where(i => !i.IsParent).Select(i => i.Name));
        foreach (var item in items)
            item.GitState = item.IsParent || states == null ? GitFileState.None : states.GetValueOrDefault(item.Name);

        branch.Visibility = repo == null ? Visibility.Collapsed : Visibility.Visible;
        branch.Text = repo?.Status.BranchText ?? "";
        branch.ToolTip = repo == null ? null
            : repo.Status.Upstream is { } upstream ? $"Гілка git: {repo.Status.Head} · відстежує {upstream}"
            : $"Гілка git: {repo.Status.Head} · без віддаленої гілки";

        double width = repo == null ? 0 : ColumnWidth;
        if (column.Width == width) return;
        column.Width = width;
        list.UpdateLayout();
        widthChanged();
    }
}
