using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.Git;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Controls;

// Git у панелі: гілка в заголовку та колонка стану файлів. Лише читання.
// Запит іде у фоні й скасовується при кожній зміні списку; помилка чи відсутність git не заважають роботі панелі.
public partial class FilePanel
{
    const double GitColumnWidth = 34;

    readonly GitStatusService gitService = new(new GitProcessRunner());
    CancellationTokenSource? gitCts;
    Dictionary<string, GitFileState>? gitStates;
    string gitStatesPath = "";
    bool gitHooked;
    bool gitUnavailable;

    // Loaded з XAML. Список переприсвоює ItemsSource і при переході, і при оновленні (Apply) —
    // слухаємо цю зміну, щоб не додавати рядків у FilePanel.xaml.cs.
    void Git_Loaded(object sender, RoutedEventArgs e)
    {
        if (gitHooked) return;
        gitHooked = true;
        DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(ListView))
            .AddValueChanged(List, (_, _) => OnItemsReplaced());
        OnItemsReplaced();
    }

    void OnItemsReplaced()
    {
        // Миттєво показуємо останній відомий стан цього каталогу, щоб оновлення списку не мигало порожньою колонкою.
        if (gitStates != null && string.Equals(gitStatesPath, displayedPath, StringComparison.OrdinalIgnoreCase))
            DecorateItems(gitStates);
        _ = RefreshGitAsync();
    }

    async Task RefreshGitAsync()
    {
        gitCts?.Cancel();
        gitCts?.Dispose();
        gitCts = null;

        var path = displayedPath;
        if (gitUnavailable || path.Length == 0)
        {
            ShowGit(path, null);
            return;
        }

        var cts = gitCts = new CancellationTokenSource();
        var token = cts.Token; // CTS може бути звільнено наступним запитом раніше, ніж запуститься задача
        try
        {
            var status = await Task.Run(() => gitService.QueryAsync(path, token), token);
            if (!token.IsCancellationRequested) ShowGit(path, status);
        }
        catch (OperationCanceledException)
        {
            // змінився каталог чи список — запит застарів, його замінює новий
        }
        catch (GitUnavailableException)
        {
            gitUnavailable = true;
            ShowGit(path, null);
        }
    }

    void ShowGit(string path, GitRepoStatus? repo)
    {
        if (!string.Equals(path, displayedPath, StringComparison.OrdinalIgnoreCase)) return;

        gitStates = repo?.Status.ForDirectory(repo.Prefix);
        gitStatesPath = path;
        DecorateItems(gitStates);

        if (repo == null)
        {
            GitBranchText.Visibility = Visibility.Collapsed;
            GitBranchText.ToolTip = null;
        }
        else
        {
            GitBranchText.Text = repo.Status.BranchText;
            GitBranchText.ToolTip = repo.Status.Upstream is { } up
                ? $"Гілка git: {repo.Status.Head} · відстежує {up}"
                : $"Гілка git: {repo.Status.Head} · без віддаленої гілки";
            GitBranchText.Visibility = Visibility.Visible;
        }

        double width = repo == null ? 0 : GitColumnWidth;
        if (ColGit.Width != width)
        {
            ColGit.Width = width;
            List.UpdateLayout();
            List_SizeChanged(List, null!);
        }
    }

    void DecorateItems(Dictionary<string, GitFileState>? states)
    {
        foreach (var i in allItems)
            i.GitState = !i.IsParent && states != null && states.TryGetValue(i.Name, out var s) ? s : GitFileState.None;
    }
}
