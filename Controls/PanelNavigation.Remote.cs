using ByteCommander.Core.Vfs;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander.Controls;

// Сервери й архіви: перелік спершу завантажується асинхронно, а далі показується тим самим шляхом, що й локальний каталог.
sealed partial class PanelNavigation
{
    /// <summary>Незавершене завантаження; новий перехід його скасовує.</summary>
    CancellationTokenSource? pending;
    /// <summary>Завантаження — це перехід, а не оновлення: оновлення панелі не має його перебивати.</summary>
    bool pendingNavigation;

    bool IsRemote(string path) => sources?.Remote != null && VfsPath.IsRemote(path);

    /// <summary>Шлях у файлі архіву (або сам архів): його вміст читається поза UI-потоком, як і каталог сервера.</summary>
    bool IsArchive(string path, out string archive)
    {
        archive = "";
        return sources?.Session != null && LocalPaths.TrySplitArchive(path, out archive, out _);
    }

    /// <summary>Каталог, вміст якого спершу завантажується асинхронно (сервер або архів).</summary>
    bool IsDeferred(string path) => IsRemote(path) || IsArchive(path, out _);

    Task FetchListing(string path, CancellationToken ct) =>
        IsRemote(path) ? sources!.Remote!.FetchAsync(path, ct)
        : IsArchive(path, out var archive) ? sources!.Session.OpenAsync(archive, ct)
        : Task.CompletedTask;

    List<FileItem> Load(string path) => DirectoryListing.Load(path, options.ShowHidden, sources?.Session, sources?.Remote);

    /// <summary>Перехід користувача: якщо шара просить облікові дані — вхід і одна повторна спроба.</summary>
    List<FileItem> LoadWithLogon(string path)
    {
        try
        {
            return Load(path);
        }
        catch (Exception ex)
        {
            if (!panel.TryLogon(path, ex)) throw;
            return Load(path);
        }
    }

    void CancelPending()
    {
        if (pending == null) return;
        pending.Cancel();
        pending = null;
        panel.ShowStatus("", clear: false);
    }

    bool NavigateDeferred(string path, string? selectName, bool addHistory)
    {
        string full;
        try
        {
            full = ExactPath.NormalizeDir(path);
        }
        catch (FormatException ex)
        {
            ShowError(path, ex.Message);
            return false;
        }
        var tab = panel.ActiveTab;
        Fetch(full, navigation: true,
            () => { if (tab == panel.ActiveTab) NavigateNow(full, selectName, addHistory); },
            ex => ShowError(full, ex.Message));
        return true;
    }

    void OpenDeferredTab(PanelTab tab)
    {
        // Вміст попередньої вкладки не повинен лишатися під шляхом сервера.
        displayedPath = "";
        bool remote = IsRemote(tab.Location);
        panel.ShowStatus(remote ? $"Підключення до {tab.Location}…" : $"Відкриття {tab.Location}…", clear: true);
        Fetch(tab.Location, navigation: true,
            () => { if (tab == panel.ActiveTab) OpenLoadedTab(tab); },
            ex =>
            {
                // Вкладка в архіві, яку вже залишили, нічого не показує: діалог без видимої причини лише збиває.
                if (!remote && tab != panel.ActiveTab) return;
                ShowError(tab.Location, ex.Message);
                if (remote) panel.ShowStatus("Немає з’єднання. Ctrl+R — спробувати знову.", clear: false);
                else if (tab == panel.ActiveTab) Navigate(Profile, null, false);
            });
    }

    /// <returns>true — оновлення панелі сервера вже виконується (або зараз неможливе).</returns>
    bool RefreshDeferred()
    {
        if (pending != null && pendingNavigation) return true;
        if (displayedPath.Length == 0)
        {
            if (!IsDeferred(panel.ActiveTab.Location)) return false;
            OpenDeferredTab(panel.ActiveTab);
            return true;
        }
        if (!IsDeferred(displayedPath)) return false;
        var shown = displayedPath;
        Fetch(shown, navigation: false,
            () =>
            {
                if (shown != displayedPath) return;
                if (useModel) RefreshModel(panel.ActiveTab);
                else RefreshCore();
            },
            // Це не дія користувача, тож без діалогу.
            ex => panel.ShowStatus("Не вдалося оновити: " + ex.Message, clear: false));
        return true;
    }

    /// <summary>Назад / вперед: каталог сервера показується з пам’яті й одразу перечитується.</summary>
    void Step(Func<Func<string, bool>, string?> step)
    {
        HistoryStep(step);
        if (IsRemote(displayedPath)) RefreshDeferred();
    }

    async void Fetch(string path, bool navigation, Action done, Action<Exception> failed)
    {
        pending?.Cancel();
        var request = pending = new CancellationTokenSource();
        pendingNavigation = navigation;
        if (displayedPath.Length > 0) panel.ShowStatus($"Завантаження {path}…", clear: false);
        Exception? error = null;
        try
        {
            await FetchListing(path, request.Token);
        }
        catch (Exception ex)
        {
            error = ex;
        }
        // Відповідь на запит, який уже замінили новим, не показуємо.
        if (pending != request) return;
        pending = null;
        panel.ShowStatus("", clear: false);
        if (error == null) done();
        else if (error is not OperationCanceledException) failed(error);
        else if (displayedPath.Length == 0) panel.ShowStatus("Підключення скасовано. Ctrl+R — спробувати знову.", clear: false);
    }
}
