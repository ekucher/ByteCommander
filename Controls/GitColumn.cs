using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.Git;
using ByteCommander.Core.Vfs;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>
/// Git у панелі: гілка в рядку шляху й колонка стану файлів. Стежить за списком панелі сам; запит іде у фоні
/// й скасовується при кожній його зміні. Помилка чи відсутність git панелі не заважають.
/// </summary>
sealed class GitColumn : IDisposable
{
    const double ColumnWidth = 34;
    /// <summary>Пауза перед запуском: під час копіювання список оновлюється часто.</summary>
    static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    readonly ListView list;
    readonly GridViewColumn column;
    readonly TextBlock branch;
    readonly Func<string> currentPath;
    readonly Action widthChanged;
    readonly GitStatusService service;
    readonly DependencyPropertyDescriptor itemsSource =
        DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(ListView));

    CancellationTokenSource? pending;
    GitRepoStatus? shown;
    string shownPath = "";
    bool unavailable;

    public GitColumn(ListView list, GridViewColumn column, TextBlock branch, Func<string> currentPath, Action widthChanged,
        GitStatusService? service = null)
    {
        (this.list, this.column, this.branch, this.currentPath, this.widthChanged) = (list, column, branch, currentPath, widthChanged);
        this.service = service ?? new GitStatusService(new GitProcessRunner());
        itemsSource.AddValueChanged(list, OnItemsReplaced);
    }

    public void Dispose()
    {
        itemsSource.RemoveValueChanged(list, OnItemsReplaced);
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
    }

    async void OnItemsReplaced(object? sender, EventArgs e)
    {
        pending?.Cancel();
        pending?.Dispose();
        pending = null;

        var path = currentPath();
        // Того самого каталогу: одразу попередній стан, щоб колонка не блимала. Іншого: прибираємо чужу гілку.
        Show(path, path == shownPath ? shown : null);
        // Мережа, сервер і «точні» імена: git або не зрозуміє шлях, або прочитає сусідню теку.
        if (unavailable || path.Length == 0 || VfsPath.IsRemote(path) || ExactPath.NeedsExact(path)
            || UncPath.IsUnc(ExactPath.Plain(path))) return;

        var request = pending = new CancellationTokenSource();
        var token = request.Token; // джерело може бути звільнене наступним запитом раніше, ніж запуститься задача
        try
        {
            await Task.Delay(Settle, token);
            var repo = await Task.Run(() => LocalPaths.InArchive(path) ? Task.FromResult<GitRepoStatus?>(null)
                : service.QueryAsync(path, token), token);
            if (!token.IsCancellationRequested && path == currentPath()) Show(path, repo);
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

    void Show(string path, GitRepoStatus? repo)
    {
        (shownPath, shown) = (path, repo);
        var states = repo?.Status.ForDirectory(repo.Prefix);
        bool untracked = repo != null && repo.Status.IsInsideUntracked(repo.Prefix);
        foreach (var item in list.Items.OfType<FileItem>())
            item.GitState = item.IsParent || states == null ? GitFileState.None
                : untracked ? GitFileState.Untracked
                : states.GetValueOrDefault(item.Name);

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
