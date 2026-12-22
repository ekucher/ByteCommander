using System.Runtime.CompilerServices;
using ByteCommander.Core.Navigation;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Controls;

/// <summary>
/// Навігація файлової панелі: перехід, оновлення, назад/вперед, відкриття вкладки. Вміст будь-якого каталогу спершу
/// читається поза UI-потоком (<c>PanelNavigation.Fetch.cs</c>), а показується з пам’яті. Локальний диск, що відповів за
/// <c>patience</c>, показується в тому самому виклику; повільніший, сервер і мережа — пізніше, зі скасуванням (Esc).
/// <para>
/// Показ обирає прапорець <see cref="FeatureFlags.AsyncNavigation"/>, прочитаний при старті. Вимкнено (типово) — історія в
/// <see cref="PanelTab.History"/>, результат показується одразу після читання. Увімкнено — <see cref="PanelModel{TEntry}"/> на
/// кожну вкладку (історія — всередині моделі), результат показується на наступному кроці диспетчера: модель застосовує
/// його лише в продовженні через чергу, навіть коли завантажувач уже завершений (тест
/// <c>PanelModelTests.CompletedLoader_StillAppliesOnlyViaPostedContinuation</c>).
/// </para>
/// Показ каталогу (фільтр, швидкий пошук, watcher, курсор, фокус, смуга шляху, статус) — у панелі
/// (<see cref="IPanelNavigationHost"/>), спільний для обох шляхів.
/// </summary>
/// <param name="patience">Скільки UI-потік чекає на локальний диск, перш ніж показати «Завантаження…».</param>
sealed partial class PanelNavigation(IPanelNavigationHost panel, PanelOptions options, FeatureFlags features, PanelSources? sources = null,
    TimeSpan? patience = null) : IDisposable
{
    /// <summary>Скасовує незавершене читання і звільняє його токен.</summary>
    public void Dispose()
    {
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
    }

    readonly bool useModel = features.AsyncNavigation;
    readonly ConditionalWeakTable<PanelTab, TabModel> models = new();

    /// <summary>Каталог, показаний у панелі; порожній до першого переходу.</summary>
    string displayedPath = "";

    static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Перехід користувача (addHistory) або без запису «назад» (фолбеки); поточний каталог історії оновлюється в обох випадках.</summary>
    /// <returns>false — перехід уже не вдався; true — каталог показано або він ще читається.</returns>
    public bool Navigate(string path, string? selectName = null, bool addHistory = true)
    {
        CancelPending();
        bool ok = true;
        Fetch(path, navigation: true, ct => FetchListing(path, interactive: true, ct),
            content => ShowLoaded(content.Path, selectName, addHistory),
            ex =>
            {
                ok = false;
                ShowError(path, ex.Message);
            });
        return ok;
    }

    /// <summary>Перехід у щойно прочитаний каталог.</summary>
    void ShowLoaded(string full, string? selectName, bool addHistory)
    {
        if (useModel) NavigateModel(panel.ActiveTab, full, selectName, addHistory ? HistoryMode.Record : HistoryMode.Replace);
        else NavigateCore(full, selectName, addHistory ? panel.ActiveTab.History.Visit : panel.ActiveTab.History.Replace);
    }

    public void Back() => Step(-1);

    public void Forward() => Step(+1);

    /// <summary>У батьківський каталог із курсором на тому, з якого вийшли. Під час переходу — лише скасувати його.</summary>
    public void Up()
    {
        if (IsNavigating)
        {
            CancelNavigation();
            return;
        }
        var current = panel.ActiveTab.Location;
        if ((ExactPath.ParentOf(current) ?? UncPath.ServerRootOf(current)) is not { } parent) return;
        var name = UncPath.SplitShareRoot(current)?.Share ?? ExactPath.Segments(current)[^1].Name;
        // Корінь завантаженого з сервера архіву: «..» веде назад на сервер, а не в тимчасовий каталог.
        if (sources?.OriginOf?.Invoke(parent) is { } origin) parent = ExactPath.ParentOf(origin)!;
        Navigate(parent, name);
    }

    /// <summary>
    /// Крок історією. Поки попередній крок ще читається, кроки накопичуються: два «Назад» поспіль — два каталоги,
    /// «Назад» і «Вперед» — лишитися на місці. Під час іншого переходу показаний каталог і є «попереднім», тож «Назад»
    /// лише скасовує його.
    /// </summary>
    void Step(int direction)
    {
        if (useModel)
        {
            CancelPending();
            StepModel(panel.ActiveTab, direction);
            return;
        }
        bool navigating = IsNavigating && !pending!.IsCancellationRequested;
        if (navigating && pendingSteps == 0)
        {
            if (direction < 0) CancelNavigation();
            return;
        }
        int waiting = navigating ? pendingSteps : 0;
        int offset = waiting + direction;
        if (offset == 0)
        {
            CancelNavigation();
            return;
        }
        // Далі історії немає — попередній крок триває.
        if (waiting != 0 && Peek(panel.ActiveTab.History, offset) == null) return;
        CancelPending();
        StepCore(offset);
        ResumeRefresh();
    }

    void Show(string full, List<FileItem> list, string? selectName, bool focus)
    {
        bool changed = !string.Equals(displayedPath, full, IsRemote(full) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        panel.ActiveTab.Location = full;
        displayedPath = full;
        panel.ShowDirectory(full, list, selectName, focus, changed);
    }

    void ShowError(string path, string message) => panel.ShowError($"Не вдалося відкрити «{path}»:\n{message}");

    // =====================================================================
    // Прапорець вимкнено: історія у вкладці
    // =====================================================================

    /// <param name="recordHistory">Викликається після успішного завантаження.</param>
    void NavigateCore(string full, string? selectName, Action<string> recordHistory)
    {
        var list = Load(full);
        bool focus = panel.HasFocus;
        recordHistory(full);
        Show(full, list, selectName, focus);
    }

    void RefreshCore(string? select)
    {
        var (curName, curIdx, focus) = panel.Cursor;
        panel.ShowRefreshed(Load(displayedPath), select ?? curName, focus, curIdx, carryMarks: true);
    }

    /// <summary>
    /// Перехід на <paramref name="offset"/> кроків історії (від’ємне — назад). Каталог сервера, що вже в пам’яті, показується
    /// одразу й перечитується; решта спершу читається. Мертвий запис: діалог, запис прибирається, пробуємо наступний.
    /// </summary>
    void StepCore(int offset)
    {
        var tab = panel.ActiveTab;
        var history = tab.History;
        if (Peek(history, offset) is not { } target) return;

        void ShowTarget(string full) => NavigateCore(full, CameFrom(tab.Location, full), _ =>
        {
            Walk(history, offset);
            history.Replace(full);
        });

        if (InMemory(target))
        {
            ShowTarget(target);
            Refresh();
            return;
        }
        Fetch(target, navigation: true, ct => FetchListing(target, interactive: true, ct),
            content => ShowTarget(content.Path),
            ex =>
            {
                Discard(history, offset);
                ShowError(target, ex.Message);
                // Поки діалог був відкритий, панель могла піти в інше місце.
                if (tab == panel.ActiveTab && !IsNavigating) StepCore(offset);
            },
            steps: offset);
    }

    static string? Peek(NavigationHistory history, int offset) =>
        offset < 0 ? history.PeekBack(-offset) : history.PeekForward(offset);

    static void Walk(NavigationHistory history, int steps)
    {
        for (; steps < 0; steps++) history.Back(static _ => true);
        for (; steps > 0; steps--) history.Forward(static _ => true);
    }

    /// <summary>Прибирає запис на відстані <paramref name="offset"/>, лишаючись на місці.</summary>
    static void Discard(NavigationHistory history, int offset)
    {
        int before = offset - Math.Sign(offset);
        Walk(history, before);
        // Перший відхилений запис зникає; історія стає на наступний, якщо він є, — тоді повертаємось.
        int seen = 0;
        bool Next(string _) => seen++ > 0;
        if ((offset < 0 ? history.Back(Next) : history.Forward(Next)) != null) Walk(history, -Math.Sign(offset));
        Walk(history, -before);
    }

    /// <summary>Якщо ціль — батько поточного каталогу, курсор ставимо на каталог, з якого вийшли.</summary>
    static string? CameFrom(string cur, string target) =>
        ExactPath.ParentOf(cur) is { } parent && ExactPath.PathEquals(parent, target) ? ExactPath.Segments(cur)[^1].Name : null;

    // =====================================================================
    // Прапорець увімкнено: PanelModel
    // =====================================================================
    // Точки входу — async void: як і в синхронному коді, непередбачений виняток показу йде в
    // Application.DispatcherUnhandledException, а не губиться в непоміченій задачі.

    TabModel ModelOf(PanelTab tab) => models.GetValue(tab, _ => new TabModel(LoadForModel));

    async void NavigateModel(PanelTab tab, string path, string? selectName, HistoryMode mode)
    {
        var s = ModelOf(tab);
        var r = await s.Model.NavigateAsync(path, selectName, mode);
        if (r.Status == NavigationStatus.Loaded) ShowModel(tab, s, selectName);
        else if (r.Status == NavigationStatus.Failed) ShowError(path, r.Error!.Message);
    }

    async void RefreshModel(PanelTab tab, string? select)
    {
        var s = ModelOf(tab);
        // Щойно прочитаний перехід ще застосовується й сам покаже свіжий вміст.
        if (s.Model.IsLoading || s.Model.CurrentPath != displayedPath) return;
        var r = await s.Model.RefreshAsync();

        if (r.Status != NavigationStatus.Loaded || tab != panel.ActiveTab) return;
        UseViewOf(s);
        // Позначки вже переніс PanelModel; курсор, фокус і розміри каталогів — як у RefreshCore.
        var (curName, curIdx, focus) = panel.Cursor;
        panel.ShowRefreshed(s.Applied(), select ?? curName, focus, curIdx, carryMarks: false);
    }

    /// <summary>
    /// Крок історією моделі. Ціль відома лише їй, тож читання запускає її завантажувач (<see cref="LoadForModel"/>),
    /// а скасування (Esc, новий перехід) — спільне з іншими переходами.
    /// </summary>
    async void StepModel(PanelTab tab, int direction)
    {
        var s = ModelOf(tab);
        var request = pending = new CancellationTokenSource();
        (pendingNavigation, pendingBackground, pendingSteps) = (true, false, 0);
        // Мертвий запис історії: діалог на кожен; модель відкидає його й пробує наступний.
        Action<string, Exception> onDead = (path, ex) => ShowError(path, ex.Message);
        var status = NavigationStatus.Superseded;
        bool current;
        try
        {
            status = (await (direction < 0 ? s.Model.BackAsync(onDead, request.Token) : s.Model.ForwardAsync(onDead, request.Token))).Status;
        }
        catch (OperationCanceledException)
        {
            // Esc або новий перехід: панель лишається там, де була.
        }
        finally
        {
            current = pending == request;
            if (current) pending = null;
        }
        if (!current) return;
        panel.ShowStatus("", clear: false);
        if (status != NavigationStatus.Loaded)
        {
            ResumeRefresh();
            return;
        }
        DropQueuedRefresh();
        ShowModel(tab, s, CameFrom(tab.Location, s.Model.CurrentPath!));
        // Каталог сервера з історії показано з пам’яті — перечитуємо.
        if (IsServer(displayedPath)) Refresh();
    }

    /// <summary>Застосований моделлю каталог — у вкладку; показ — лише якщо вкладка досі активна.</summary>
    void ShowModel(PanelTab tab, TabModel s, string? selectName)
    {
        var full = s.Model.CurrentPath!;
        if (tab != panel.ActiveTab)
        {
            tab.Location = full;
            return;
        }
        UseViewOf(s);
        Show(full, s.Applied(), selectName, panel.HasFocus);
    }

    /// <summary>
    /// Сортування й фільтр належать панелі, а не вкладці (як у синхронному коді): показана вкладка переймає їх
    /// у свій <see cref="PanelModel{TEntry}.View"/>. Скидання фільтра при зміні каталогу вирішує FilePanel.ShowDirectory.
    /// </summary>
    void UseViewOf(TabModel s)
    {
        var v = s.Model.View;
        var cur = panel.View;
        if (v == cur) return;
        v.SetSort(cur.SortBy, cur.SortDescending);
        v.SetFilter(cur.Filter);
        panel.View = v;
    }

    /// <summary>Модель вкладки й останній вміст, який повернув її завантажувач.</summary>
    sealed class TabModel
    {
        readonly Func<string, CancellationToken, Task<List<FileItem>>> load;
        Listing<FileItem>? loaded;

        public TabModel(Func<string, CancellationToken, Task<List<FileItem>>> load)
        {
            this.load = load;
            // Без таймауту: скільки чекати на диск чи мережу, вирішує користувач (Esc).
            Model = new PanelModel<FileItem>(Load, ExactPath.ParentOf, new NaturalNameComparer(), Timeout.InfiniteTimeSpan);
        }

        public PanelModel<FileItem> Model { get; }

        /// <summary>Повний (без фільтра) список застосованого каталогу — для перенесення розмірів каталогів при оновленні.</summary>
        public List<FileItem> Applied() =>
            loaded is { Items: List<FileItem> items } l && string.Equals(l.Path, Model.CurrentPath, StringComparison.OrdinalIgnoreCase)
                ? items
                : Model.View.Items.ToList();

        async Task<Listing<FileItem>> Load(string path, CancellationToken ct)
        {
            var listing = new Listing<FileItem>(path, await load(path, ct));
            // Покинутий запит не повинен замінити вміст застосованого.
            if (!ct.IsCancellationRequested) loaded = listing;
            return listing;
        }
    }
}

/// <summary>
/// Що <see cref="PanelNavigation"/> потрібно від панелі: активна вкладка, курсор і фокус, перегляд, показ результату й помилки.
/// Реалізує <see cref="FilePanel"/>; окремий інтерфейс розриває цикл типів (AR-08) і дає перевірити навігацію
/// з обома значеннями прапорця без WPF-вікна (<c>PanelNavigationTests</c>).
/// </summary>
interface IPanelNavigationHost
{
    PanelTab ActiveTab { get; }

    /// <summary>Фокус клавіатури всередині панелі (зберігається після переходу).</summary>
    bool HasFocus { get; }

    /// <summary>Для оновлення: ім'я під курсором, індекс курсора (не менше 0) і чи фокус у списку.</summary>
    (string? Name, int Index, bool Focus) Cursor { get; }

    /// <summary>Показаний перегляд (сортування й фільтр панелі).</summary>
    PanelView<FileItem> View { get; set; }

    /// <summary>Показати щойно завантажений каталог; <paramref name="changed"/> — каталог інший, ніж показаний.</summary>
    void ShowDirectory(string full, List<FileItem> list, string? selectName, bool focus, bool changed);

    /// <summary>Показати перечитаний поточний каталог; <paramref name="carryMarks"/> — перенести позначки з показаного списку.</summary>
    void ShowRefreshed(List<FileItem> list, string? curName, bool focus, int curIdx, bool carryMarks);

    void ShowError(string message);

    /// <summary>Стан читання каталогу; <paramref name="clear"/> — прибрати вміст попереднього каталогу й не стежити за ним.</summary>
    void ShowStatus(string message, bool clear) { }

    /// <summary>Попросити <see cref="PanelNavigation.RefreshInBackground"/> трохи згодом (кілька прохань — одне оновлення).</summary>
    void ScheduleRefresh() { }
}
