using ByteCommander.Core.Vfs;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Controls;

// Читання каталогу поза UI-потоком — однакове для локальних дисків, мережі, серверів і архівів.
sealed partial class PanelNavigation
{
    /// <summary>Прочитаний каталог; <paramref name="Build"/> будує записи з пам’яті в UI-потоці (бере іконки).</summary>
    sealed record Content(string Path, Func<List<FileItem>> Build, string? Select = null);

    readonly FolderBrowser folders = sources?.Folders ?? new FolderBrowser();

    /// <summary>Незавершене читання; новий перехід його скасовує.</summary>
    CancellationTokenSource? pending;
    /// <summary>Читання — це перехід, а не оновлення: оновлення панелі не має його перебивати.</summary>
    bool pendingNavigation;
    /// <summary>Вміст, який саме показується: його бере <see cref="Load"/>.</summary>
    Content? ready;

    /// <summary>Поки локальний каталог перечитувався, попросили оновити ще раз (і поставити курсор на це ім’я).</summary>
    bool refreshQueued;
    string? queuedSelect;

    /// <summary>Триває перехід: у панелі ще старий список, і діяти над його елементами не можна.</summary>
    public bool IsNavigating => pending != null && pendingNavigation;

    bool IsRemote(string path) => sources?.Remote != null && VfsPath.IsRemote(path);

    /// <summary>Мережевий каталог (UNC або підключений диск).</summary>
    bool IsNetwork(string path)
    {
        if (VfsPath.IsRemote(path)) return false;
        // Точний шлях («\\?\…») може закінчуватися пробілом, решту нормалізація однаково обрізає.
        return folders.IsNetwork(path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : path.Trim().Trim('"'));
    }

    /// <summary>Каталог за мережею: SFTP/FTP, UNC або підключений мережевий диск.</summary>
    bool IsServer(string path) => IsRemote(path) || IsNetwork(path);

    /// <summary>Каталог сервера, прочитаний раніше: його можна показати, не чекаючи.</summary>
    bool InMemory(string path) => IsRemote(path) ? sources!.Remote!.IsLoaded(path) : IsNetwork(path) && folders.IsLoaded(path);

    /// <summary>Читає каталог або архів; диск і мережа — лише в пулі потоків.</summary>
    async Task<Content> FetchListing(string path, bool interactive, CancellationToken ct)
    {
        path = ExactPath.NormalizeDir(path);
        if (IsRemote(path))
        {
            await sources!.Remote!.FetchAsync(path, ct);
            return new(path, () => sources.Remote.Load(path, options.ShowHidden));
        }
        if (sources?.Session is { } session)
        {
            var (isArchive, archive, inner) = await Task.Run(
                () => (LocalPaths.TrySplitArchive(path, out var file, out var rest), file, rest), ct).WaitAsync(ct);
            if (isArchive)
            {
                await session.OpenAsync(archive, ct);
                return new(path, await Task.Run(() => ArchiveListing.Read(session, archive, inner), ct).WaitAsync(ct));
            }
        }
        var entries = await folders.FetchAsync(path, interactive, ct);
        return new(path, () => folders.Items(path, entries, options.ShowHidden));
    }

    /// <summary>Вміст каталогу з пам’яті: щойно прочитаний або каталог сервера з історії.</summary>
    List<FileItem> Load(string path)
    {
        if (ready is { } content && content.Path == path) return content.Build();
        return IsRemote(path) ? sources!.Remote!.Load(path, options.ShowHidden) : folders.Load(path, options.ShowHidden);
    }

    /// <summary>Завантажувач моделі: вміст уже прочитано, крім цілі кроку історії, — її читаємо тут.</summary>
    Task<List<FileItem>> LoadForModel(string path, CancellationToken ct)
    {
        if (ready != null || InMemory(path)) return Task.FromResult(Load(path));

        var work = Start(path, token => FetchListing(path, interactive: true, token), ct);
        if (AnswersSoon(path, work)) return Task.FromResult(work.GetAwaiter().GetResult().Build());
        panel.ShowStatus($"Завантаження {path}…", clear: false);
        return Later();

        async Task<List<FileItem>> Later() => (await work.WaitAsync(ct)).Build();
    }

    /// <summary>Esc: припинити незавершений перехід; панель лишається там, де була. Оновлення це не зачіпає.</summary>
    /// <returns>false — переходу немає.</returns>
    public bool CancelNavigation()
    {
        if (!IsNavigating) return false;
        pending!.Cancel();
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
    /// Уведений вручну шлях: файл — це перехід у його теку з курсором на ньому. З’ясовується в межах того самого
    /// скасовного переходу, тож запізніла відповідь нічого не змінює.
    /// </summary>
    public void NavigateTyped(string path)
    {
        if (VfsPath.IsRemote(path))
        {
            Navigate(path);
            return;
        }
        CancelPending();
        Fetch(path, navigation: true,
            async ct =>
            {
                var folder = ExactPath.NormalizeDir(path);
                if (!await folders.IsFileAsync(folder, ct))
                {
                    try
                    {
                        return await FetchListing(folder, interactive: true, ct);
                    }
                    // До входу на шару файл не відрізнити від теки, тому перевіряємо ще раз.
                    catch (Exception ex) when (ex is not OperationCanceledException && IsNetwork(folder))
                    {
                        if (!await folders.IsFileAsync(folder, ct)) throw;
                    }
                }
                var parent = ExactPath.ParentOf(folder) ?? UncPath.ServerRootOf(folder)!;
                return await FetchListing(parent, interactive: true, ct) with { Select = Path.GetFileName(folder) };
            },
            content => ShowLoaded(content.Path, content.Select, addHistory: true),
            ex => ShowError(path, ex.Message));
    }

    /// <summary>Відкриття вкладки: її каталог без запису «назад»; локальний не вдалося відкрити — профіль користувача.</summary>
    public void OpenTab(PanelTab tab)
    {
        CancelPending();
        var path = tab.Location;
        bool server = IsServer(path);
        Fetch(path, navigation: true, ct => FetchListing(path, interactive: true, ct),
            content => ShowLoaded(content.Path, tab.SelectedName, addHistory: false),
            ex =>
            {
                ShowError(path, ex.Message);
                if (server) panel.ShowStatus("Немає з’єднання. Ctrl+R — спробувати знову.", clear: false);
                else if (tab == panel.ActiveTab) Navigate(Profile, null, addHistory: false);
            },
            waiting: () =>
            {
                // Вміст попередньої вкладки не повинен лишатися під шляхом нової.
                displayedPath = "";
                panel.ShowStatus(server ? $"Підключення до {path}…" : $"Відкриття {path}…", clear: true);
            });
    }

    /// <summary>Перечитати показаний каталог. Незавершений перехід і так принесе свіжий вміст, тож його не перебиває.</summary>
    /// <param name="select">Ім’я, на яке поставити курсор після оновлення (щойно створений запис).</param>
    public void Refresh(string? select = null)
    {
        if (IsNavigating) return;
        if (displayedPath.Length == 0)
        {
            // Вкладку не вдалося відкрити або її відкриття скасовано.
            if (panel.ActiveTab.Location.Length > 0) OpenTab(panel.ActiveTab);
            return;
        }
        var shown = displayedPath;
        bool server = IsServer(shown);
        if (pending != null && !server)
        {
            // Великий каталог, що постійно змінюється, інакше починав би читатися спочатку без кінця.
            refreshQueued = true;
            queuedSelect = select ?? queuedSelect;
            return;
        }
        Fetch(shown, navigation: false, ct => FetchListing(shown, interactive: false, ct),
            _ =>
            {
                if (useModel) RefreshModel(panel.ActiveTab, select);
                else RefreshCore(select);
            },
            // Це не дія користувача, тож без діалогу.
            ex =>
            {
                if (ex is DirectoryNotFoundException && !IsRemote(shown)) FallBackToAncestor(shown);
                else panel.ShowStatus("Не вдалося оновити: " + ex.Message, clear: false);
            });
    }

    /// <summary>Виконує оновлення, про яке попросили під час попереднього.</summary>
    void RefreshAgain()
    {
        if (!refreshQueued) return;
        refreshQueued = false;
        Refresh(queuedSelect);
    }

    /// <summary>
    /// Каталог зник — найближчий предок, що ще відкривається (без запису «назад»); немає жодного — профіль.
    /// Увесь підйом — один скасовний перехід.
    /// </summary>
    void FallBackToAncestor(string gone)
    {
        Fetch(gone, navigation: true,
            async ct =>
            {
                var folder = gone;
                while ((ExactPath.ParentOf(folder) ?? UncPath.ServerRootOf(folder)) is { } parent)
                {
                    folder = parent;
                    try
                    {
                        return await FetchListing(folder, interactive: false, ct);
                    }
                    catch (DirectoryNotFoundException)
                    {
                        // Цього рівня теж немає — пробуємо вищий.
                    }
                }
                return await FetchListing(Profile, interactive: false, ct);
            },
            content => ShowLoaded(content.Path, null, addHistory: false),
            ex => panel.ShowStatus("Не вдалося оновити: " + ex.Message, clear: false));
    }

    /// <summary>
    /// Читає каталог і показує його. Локальний диск, що відповів одразу, — у цьому ж виклику, без проміжного стану;
    /// решта — пізніше, якщо запит до того часу не скасували й не замінили новим.
    /// </summary>
    /// <param name="waiting">Що показати, коли доводиться чекати; типово — «Завантаження…».</param>
    void Fetch(string path, bool navigation, Func<CancellationToken, Task<Content>> read, Action<Content> done, Action<Exception> failed,
        Action? waiting = null)
    {
        pending?.Cancel();
        var request = pending = new CancellationTokenSource();
        var token = request.Token;
        pendingNavigation = navigation;
        refreshQueued = false;
        queuedSelect = null;

        var work = Start(path, read, token);
        if (!AnswersSoon(path, work))
        {
            if (waiting != null) waiting();
            else if (displayedPath.Length > 0) panel.ShowStatus($"Завантаження {path}…", clear: false);
            FinishLater();
            return;
        }
        Exception? error = null;
        try
        {
            work.GetAwaiter().GetResult(); // уже завершено, не чекає
        }
        catch (Exception ex)
        {
            error = ex;
        }
        Finish(error);

        async void FinishLater()
        {
            Exception? problem = null;
            try
            {
                await work.WaitAsync(token);
            }
            catch (Exception ex)
            {
                problem = ex;
            }
            // Відповідь на запит, який уже замінили новим, не показуємо.
            if (pending == request) Finish(problem);
        }

        void Finish(Exception? problem)
        {
            pending = null;
            panel.ShowStatus("", clear: false);
            if (problem == null)
            {
                ready = work.GetAwaiter().GetResult();
                try
                {
                    done(ready);
                }
                finally
                {
                    ready = null;
                }
            }
            else if (problem is not OperationCanceledException) failed(problem);
            else if (displayedPath.Length == 0) panel.ShowStatus((IsServer(path) ? "Підключення" : "Відкриття") + " скасовано. Ctrl+R — спробувати знову.", clear: false);
        }
    }

    /// <summary>
    /// Запускає читання. Локальне — цілком у пулі потоків: воно не потребує UI-потоку, тож на нього можна коротко почекати.
    /// Мережеве починається тут, бо вікно входу належить вікну застосунку, а диск і сервер чекає так само в пулі.
    /// </summary>
    Task<Content> Start(string path, Func<CancellationToken, Task<Content>> read, CancellationToken ct) =>
        IsServer(path) ? read(ct) : Task.Run(() => read(ct), ct);

    /// <summary>Локальний диск відповів (вмістом чи помилкою) за час, непомітний для користувача.</summary>
    bool AnswersSoon(string path, Task work) => !IsServer(path) && BriefWait.Completes(work, patience);
}
