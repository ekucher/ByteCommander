using System.Runtime.CompilerServices;
using ByteCommander.Core.Navigation;
using ByteCommander.Models;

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

    void Step(int direction)
    {
        CancelPending();
        if (useModel) StepModel(panel.ActiveTab, direction);
        else StepCore(direction);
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
        RefreshAgain();
    }

    /// <summary>
    /// Крок історією. Каталог сервера, що вже в пам’яті, показується одразу й перечитується; решта спершу читається.
    /// Мертвий запис: діалог і спроба наступного; з історії такі записи прибираються разом з успішним кроком або коли інших немає.
    /// </summary>
    /// <param name="dead">Скільки найближчих записів уже не відкрилося.</param>
    void StepCore(int direction, int dead = 0)
    {
        var tab = panel.ActiveTab;
        var history = tab.History;
        string? Commit(Func<string, bool> open) => direction < 0 ? history.Back(open) : history.Forward(open);

        if ((direction < 0 ? history.PeekBack(dead + 1) : history.PeekForward(dead + 1)) is not { } target)
        {
            Commit(static _ => false);
            return;
        }

        void ShowTarget(string full) => NavigateCore(full, CameFrom(tab.Location, full), _ =>
        {
            int skip = dead;
            Commit(_ => skip-- == 0);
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
                ShowError(target, ex.Message);
                // Поки діалог був відкритий, панель могла піти в інше місце.
                if (tab == panel.ActiveTab && !IsNavigating) StepCore(direction, dead + 1);
            });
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
        RefreshAgain();
    }

    /// <summary>
    /// Крок історією моделі. Ціль відома лише їй, тож читання запускає її завантажувач (<see cref="LoadForModel"/>),
    /// а скасування (Esc, новий перехід) — спільне з іншими переходами.
    /// </summary>
    async void StepModel(PanelTab tab, int direction)
    {
        var s = ModelOf(tab);
        var request = pending = new CancellationTokenSource();
        pendingNavigation = true;
        // Мертвий запис історії: діалог на кожен; модель відкидає його й пробує наступний.
        Action<string, Exception> onDead = (path, ex) => ShowError(path, ex.Message);
        var status = NavigationStatus.Superseded;
        try
        {
            status = (await (direction < 0 ? s.Model.BackAsync(onDead, request.Token) : s.Model.ForwardAsync(onDead, request.Token))).Status;
        }
        catch (OperationCanceledException)
        {
            // Esc або новий перехід: панель лишається там, де була.
        }
        if (pending != request) return;
        pending = null;
        panel.ShowStatus("", clear: false);
        if (status != NavigationStatus.Loaded) return;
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

    /// <summary>Стан читання каталогу; <paramref name="clear"/> — прибрати вміст попереднього каталогу.</summary>
    void ShowStatus(string message, bool clear) { }
}
