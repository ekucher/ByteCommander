using ByteCommander.Core.Vfs;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;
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

    /// <summary>Мережевий каталог (UNC або підключений диск): системні виклики чекають на сервер, тож теж поза UI-потоком.</summary>
    bool IsNetwork(string path) => sources?.Network?.Covers(path) == true;

    /// <summary>Каталог за мережею: SFTP/FTP, UNC або підключений мережевий диск.</summary>
    bool IsServer(string path) => IsRemote(path) || IsNetwork(path);

    /// <summary>Шлях у файлі архіву (або сам архів): його вміст читається поза UI-потоком, як і каталог сервера.</summary>
    bool IsArchive(string path, out string archive)
    {
        archive = "";
        return sources?.Session != null && LocalPaths.TrySplitArchive(path, out archive, out _);
    }

    /// <summary>Каталог, вміст якого спершу завантажується асинхронно (сервер або архів).</summary>
    bool IsDeferred(string path) => IsServer(path) || IsArchive(path, out _);

    async Task FetchListing(string path, bool interactive, CancellationToken ct)
    {
        if (IsRemote(path)) await sources!.Remote!.FetchAsync(path, ct);
        else if (IsNetwork(path))
        {
            // Чи це архів на шарі, з’ясовується теж у фоні: перевірка звертається до сервера.
            var (isArchive, file) = await Task.Run(() => (IsArchive(path, out var found), found), ct).WaitAsync(ct);
            if (isArchive) await sources!.Session.OpenAsync(file, ct);
            else await sources!.Network!.FetchAsync(path, interactive, ct);
        }
        else if (IsArchive(path, out var archive)) await sources!.Session.OpenAsync(archive, ct);
    }

    List<FileItem> Load(string path) =>
        DirectoryListing.Load(path, options.ShowHidden, sources?.Session, sources?.Remote, sources?.Network);

    /// <summary>Esc: припинити незавершений перехід; панель лишається там, де була. Оновлення це не зачіпає.</summary>
    /// <returns>false — переходу немає.</returns>
    public bool CancelNavigation()
    {
        if (pending == null || !pendingNavigation) return false;
        pending.Cancel();
        return true;
    }

    void CancelPending()
    {
        if (pending == null) return;
        pending.Cancel();
        pending = null;
        panel.ShowStatus("", clear: false);
    }

    /// <summary>
    /// Уведений вручну шлях: файл — це перехід у його теку з курсором на ньому. Для мережевого шляху це
    /// з’ясовується в межах того самого скасовного переходу, тож запізніла відповідь нічого не змінює.
    /// </summary>
    public void NavigateTyped(string path)
    {
        CancelPending();
        if (!IsNetwork(path))
        {
            if (LocalPaths.FileExists(path)) Navigate(Path.GetDirectoryName(path)!, Path.GetFileName(path));
            else Navigate(path);
            return;
        }

        var tab = panel.ActiveTab;
        var folder = path;
        string? select = null;
        Fetch(path, navigation: true,
            async ct =>
            {
                folder = ExactPath.NormalizeDir(path);
                var network = sources!.Network!;
                if (!await network.IsFileAsync(folder, ct))
                {
                    try
                    {
                        await FetchListing(folder, interactive: true, ct);
                        return;
                    }
                    // До входу на шару файл не відрізнити від теки, тому перевіряємо ще раз.
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (!await network.IsFileAsync(folder, ct)) throw;
                    }
                }
                select = Path.GetFileName(folder);
                folder = ExactPath.ParentOf(folder) ?? UncPath.ServerRootOf(folder)!;
                await FetchListing(folder, interactive: true, ct);
            },
            () => { if (tab == panel.ActiveTab) NavigateNow(folder, select, addHistory: true); },
            ex => ShowError(path, ex.Message));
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
        Fetch(full, navigation: true, ct => FetchListing(full, interactive: true, ct),
            () => { if (tab == panel.ActiveTab) NavigateNow(full, selectName, addHistory); },
            ex => ShowError(full, ex.Message));
        return true;
    }

    void OpenDeferredTab(PanelTab tab)
    {
        // Вміст попередньої вкладки не повинен лишатися під шляхом сервера.
        displayedPath = "";
        bool remote = IsServer(tab.Location);
        panel.ShowStatus(remote ? $"Підключення до {tab.Location}…" : $"Відкриття {tab.Location}…", clear: true);
        Fetch(tab.Location, navigation: true, ct => FetchListing(tab.Location, interactive: true, ct),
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
    bool RefreshDeferred(string? select = null)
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
        Fetch(shown, navigation: false, ct => FetchListing(shown, interactive: false, ct),
            () =>
            {
                if (shown != displayedPath) return;
                if (useModel) RefreshModel(panel.ActiveTab, select);
                else RefreshCore(select);
            },
            // Це не дія користувача, тож без діалогу.
            ex =>
            {
                // Мережевий каталог зник — піднімаємось, як і з локального.
                if (ex is DirectoryNotFoundException && IsNetwork(shown) && shown == displayedPath)
                    FallBackToNetworkAncestor(shown);
                else panel.ShowStatus("Не вдалося оновити: " + ex.Message, clear: false);
            });
        return true;
    }

    /// <summary>
    /// Найближчий предок зниклого мережевого каталогу, що ще відкривається; немає жодного — профіль.
    /// Увесь підйом — один скасовний перехід.
    /// </summary>
    void FallBackToNetworkAncestor(string gone)
    {
        var tab = panel.ActiveTab;
        var folder = gone;
        Fetch(gone, navigation: true,
            async ct =>
            {
                while ((ExactPath.ParentOf(folder) ?? UncPath.ServerRootOf(folder)) is { } parent)
                {
                    folder = parent;
                    try
                    {
                        await FetchListing(folder, interactive: false, ct);
                        return;
                    }
                    catch (DirectoryNotFoundException)
                    {
                        // Цього рівня теж немає — пробуємо вищий.
                    }
                }
                folder = Profile;
            },
            () => { if (tab == panel.ActiveTab) NavigateNow(folder, null, addHistory: false); },
            ex => panel.ShowStatus("Не вдалося оновити: " + ex.Message, clear: false));
    }

    /// <summary>Назад / вперед: каталог сервера показується з пам’яті й одразу перечитується.</summary>
    void Step(Func<Func<string, bool>, string?> step)
    {
        HistoryStep(step);
        if (IsServer(displayedPath)) RefreshDeferred();
    }

    async void Fetch(string path, bool navigation, Func<CancellationToken, Task> fetch, Action done, Action<Exception> failed)
    {
        pending?.Cancel();
        var request = pending = new CancellationTokenSource();
        pendingNavigation = navigation;
        if (displayedPath.Length > 0) panel.ShowStatus($"Завантаження {path}…", clear: false);
        Exception? error = null;
        try
        {
            await fetch(request.Token);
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
