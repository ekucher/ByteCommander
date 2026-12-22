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
    /// <summary>Читання — автоматичне оновлення: користувач його не бачить, тож і Esc його не стосується.</summary>
    bool pendingBackground;
    /// <summary>Скільки кроків історії робить незавершений перехід; 0 — це не крок історії.</summary>
    int pendingSteps;
    /// <summary>Вміст, який саме показується: його бере <see cref="Load"/>.</summary>
    Content? ready;

    /// <summary>
    /// Показаний каталог треба перечитати, щойно закінчиться поточне читання: прохання надійшло під час нього або
    /// перехід перервав оновлення. Вдалий перехід робить це зайвим.
    /// </summary>
    bool refreshQueued;
    /// <summary>Під час переходу оновити просила команда: її файли могли з’явитися в новому каталозі вже після його читання.</summary>
    bool refreshTarget;
    string? queuedSelect;
    /// <summary>Куди поставить курсор оновлення, що триває.</summary>
    string? refreshSelect;

    /// <summary>Триває перехід: у панелі ще старий список, і діяти над його елементами не можна.</summary>
    public bool IsNavigating => pending != null && pendingNavigation;

    /// <summary>Триває будь-яке читання: перехід або оновлення.</summary>
    internal bool IsReading => pending != null;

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

    /// <summary>Esc: припинити незавершений перехід або оновлення, на яке чекає користувач; панель лишається там, де була.</summary>
    /// <returns>false — припиняти нічого.</returns>
    public bool CancelNavigation()
    {
        if (pending == null || pendingBackground) return false;
        pending.Cancel();
        return true;
    }

    void CancelPending()
    {
        if (pending == null) return;
        pending.Cancel();
        pending = null;
        if (!pendingNavigation)
        {
            refreshQueued = true;
            queuedSelect ??= refreshSelect;
        }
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
                // Під шляхом цієї вкладки не повинен лишатися вміст попередньої, навіть поки відкритий діалог.
                if (displayedPath.Length > 0) ClearPanel("");
                ShowError(path, ex.Message);
                if (server) panel.ShowStatus("Немає з’єднання. Ctrl+R — спробувати знову.", clear: false);
                else if (tab == panel.ActiveTab) Navigate(Profile, null, addHistory: false);
            },
            waiting: () => ClearPanel(server ? $"Підключення до {path}…" : $"Відкриття {path}…"));
    }

    /// <summary>Прибирає вміст попередньої вкладки: панель нічого не показує й не оновлюється, доки не відкриється каталог.</summary>
    void ClearPanel(string message)
    {
        displayedPath = "";
        DropQueuedRefresh();
        panel.ShowStatus(message, clear: true);
    }

    /// <summary>Ctrl+R: перечитати каталог, а якщо вкладку не вдалося відкрити або її відкриття скасовано — відкрити знову.</summary>
    public void Reload()
    {
        if (displayedPath.Length > 0) Refresh();
        else if (!IsNavigating && panel.ActiveTab.Location.Length > 0) OpenTab(panel.ActiveTab);
    }

    /// <summary>
    /// Перечитати показаний каталог на прохання користувача чи команди: оновлення, що триває (можливо, зависло),
    /// починається знову. Порожня панель лишається порожньою.
    /// </summary>
    /// <param name="select">Ім’я, на яке поставити курсор після оновлення (щойно створений запис).</param>
    public void Refresh(string? select = null) => StartRefresh(select, background: false);

    /// <summary>
    /// Автоматичне оновлення після змін на диску: UI-потік не чекає на диск, статус не змінюється. Прохання під час іншого читання
    /// стає в чергу: інакше великий каталог, що постійно змінюється, починав би читатися спочатку без кінця.
    /// </summary>
    public void RefreshInBackground() => StartRefresh(null, background: true);

    void StartRefresh(string? select, bool background)
    {
        if (displayedPath.Length == 0)
        {
            refreshTarget |= IsNavigating && !background;
            return;
        }
        if (IsNavigating || (background && pending != null))
        {
            refreshQueued = true;
            refreshTarget |= !background;
            queuedSelect = select ?? queuedSelect;
            return;
        }
        CancelPending();
        select ??= queuedSelect;
        DropQueuedRefresh();
        refreshSelect = select;

        var shown = displayedPath;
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
            },
            background: background);
    }

    void DropQueuedRefresh() => (refreshQueued, refreshTarget, queuedSelect) = (false, false, null);

    /// <summary>Читання закінчилося, а оновлення, про яке просили тим часом, досі потрібне.</summary>
    void ResumeRefresh()
    {
        if (refreshQueued && pending == null && displayedPath.Length > 0) panel.ScheduleRefresh();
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
    /// <param name="steps">Кроки історії, які робить цей перехід.</param>
    /// <param name="background">Не чекати на диск в UI-потоці й не показувати стан.</param>
    void Fetch(string path, bool navigation, Func<CancellationToken, Task<Content>> read, Action<Content> done, Action<Exception> failed,
        Action? waiting = null, int steps = 0, bool background = false)
    {
        CancelPending();
        var request = pending = new CancellationTokenSource();
        var token = request.Token;
        (pendingNavigation, pendingBackground, pendingSteps) = (navigation, background, steps);

        Task<Content> work;
        try
        {
            work = Start(path, read, token);
            if (background || !AnswersSoon(path, work))
            {
                if (waiting != null) waiting();
                else if (!background) panel.ShowStatus($"Завантаження {path}…", clear: false);
                FinishLater();
                return;
            }
        }
        catch
        {
            // Читання нікому завершити: без цього панель лишилася б «у переході» назавжди.
            if (pending == request) pending = null;
            throw;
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
                bool stale = navigation && refreshTarget;
                if (navigation) DropQueuedRefresh();
                ready = work.GetAwaiter().GetResult();
                try
                {
                    done(ready);
                }
                finally
                {
                    ready = null;
                }
                if (stale) panel.ScheduleRefresh();
            }
            else if (problem is not OperationCanceledException) failed(problem);
            else if (!navigation)
            {
                DropQueuedRefresh();
                panel.ShowStatus("Оновлення скасовано. Ctrl+R — спробувати знову.", clear: false);
            }
            else if (displayedPath.Length == 0) panel.ShowStatus((IsServer(path) ? "Підключення" : "Відкриття") + " скасовано. Ctrl+R — спробувати знову.", clear: false);
            ResumeRefresh();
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
