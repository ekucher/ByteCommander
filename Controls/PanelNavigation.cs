using System.Runtime.CompilerServices;
using ByteCommander.Core.Navigation;
using ByteCommander.Models;

namespace ByteCommander.Controls;

/// <summary>
/// Навігація файлової панелі: перехід, оновлення, назад/вперед, відкриття вкладки. Шлях обирає прапорець
/// <see cref="FeatureFlags.AsyncNavigation"/>, прочитаний при старті.
/// <para>
/// Вимкнено (типово) — попередній синхронний код <c>FilePanel</c> без змін поведінки, зібраний в одному місці
/// (позначено «Синхронний шлях»): історія — <see cref="PanelTab.History"/>, публічні методи панелі дають результат
/// синхронно. Через <see cref="PanelModel{TEntry}"/> цей шлях іти не може: модель застосовує результат лише в
/// продовженні через чергу диспетчера, навіть коли завантажувач уже завершений (тест
/// <c>PanelModelTests.CompletedLoader_StillAppliesOnlyViaPostedContinuation</c>). Шлях видаляється разом із прапорцем.
/// </para>
/// <para>
/// Увімкнено — <see cref="PanelModel{TEntry}"/> на кожну вкладку (історія — всередині моделі), завантажувач поки
/// синхронний (<c>Task.FromResult</c>; справжня асинхронність — G4-6). Результат показується на наступному кроці
/// диспетчера; фолбеки й діалоги — тут, за <see cref="NavigationResult"/>.
/// </para>
/// Показ каталогу (фільтр, швидкий пошук, watcher, курсор, фокус, смуга шляху, статус) — у панелі
/// (<see cref="IPanelNavigationHost"/>), спільний для обох шляхів.
/// </summary>
sealed partial class PanelNavigation(IPanelNavigationHost panel, PanelOptions options, FeatureFlags features, PanelSources? sources = null) : IDisposable
{
    /// <summary>Скасовує незавершений перехід на сервер і звільняє його токен.</summary>
    public void Dispose()
    {
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
    }

    const string TimeoutMessage = "каталог не відповідає (час очікування вичерпано).";

    readonly bool useModel = features.AsyncNavigation;
    readonly ConditionalWeakTable<PanelTab, TabModel> models = new();

    /// <summary>Каталог, показаний у панелі; порожній до першого переходу.</summary>
    string displayedPath = "";

    static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Перехід користувача (addHistory) або без запису «назад» (фолбеки); поточний каталог історії оновлюється в обох випадках.</summary>
    public bool Navigate(string path, string? selectName = null, bool addHistory = true)
    {
        CancelPending();
        return IsDeferred(path) ? NavigateDeferred(path, selectName, addHistory) : NavigateNow(path, selectName, addHistory);
    }

    bool NavigateNow(string path, string? selectName, bool addHistory)
    {
        if (useModel) return NavigateModel(panel.ActiveTab, path, selectName, addHistory ? HistoryMode.Record : HistoryMode.Replace);
        return NavigateCore(path, selectName, addHistory ? panel.ActiveTab.History.Visit : panel.ActiveTab.History.Replace);
    }

    public void Refresh()
    {
        if (RefreshDeferred()) return;
        if (displayedPath.Length == 0) return;
        if (useModel) RefreshModel(panel.ActiveTab);
        else RefreshCore();
    }

    public void Back()
    {
        CancelPending();
        if (useModel) StepModel(panel.ActiveTab, -1);
        else Step(panel.ActiveTab.History.Back);
    }

    public void Forward()
    {
        CancelPending();
        if (useModel) StepModel(panel.ActiveTab, +1);
        else Step(panel.ActiveTab.History.Forward);
    }

    /// <summary>Відкриття вкладки: її каталог без запису «назад»; не вдалося — профіль користувача.</summary>
    public void OpenTab(PanelTab tab)
    {
        CancelPending();
        if (IsDeferred(tab.Location))
        {
            OpenDeferredTab(tab);
            return;
        }
        OpenLoadedTab(tab);
    }

    void OpenLoadedTab(PanelTab tab)
    {
        if (useModel)
        {
            NavigateModel(tab, tab.Location, tab.SelectedName, HistoryMode.Replace, fallbackToProfile: true);
            return;
        }
        if (!NavigateNow(tab.Location, tab.SelectedName, addHistory: false))
            Navigate(Profile, null, false);
    }

    void Show(string full, List<FileItem> list, string? selectName, bool focus)
    {
        bool changed = !string.Equals(displayedPath, full, IsRemote(full) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        panel.ActiveTab.Location = full;
        displayedPath = full;
        panel.ShowDirectory(full, list, selectName, focus, changed);
    }

    /// <summary>Каталог зник — піднімаємось до найближчого існуючого (без запису «назад»).</summary>
    void FallBackToExistingParent()
    {
        string? p = LocalPaths.NearestExistingDirectory(displayedPath);
        Navigate(p ?? Profile, null, false);
    }

    void ShowError(string path, string message) => panel.ShowError($"Не вдалося відкрити «{path}»:\n{message}");

    // =====================================================================
    // Синхронний шлях (прапорець вимкнено): попередній код FilePanel
    // =====================================================================

    /// <param name="recordHistory">Викликається після успішного завантаження; null — історією керує викликач (крок назад/вперед).</param>
    bool NavigateCore(string path, string? selectName, Action<string>? recordHistory)
    {
        string full;
        List<FileItem> list;
        try
        {
            full = ExactPath.NormalizeDir(path);
            list = LoadWithLogon(full);
        }
        catch (Exception ex)
        {
            ShowError(path, ex.Message);
            return false;
        }

        bool focus = panel.HasFocus;
        recordHistory?.Invoke(full);
        Show(full, list, selectName, focus);
        return true;
    }

    void RefreshCore()
    {
        var (curName, curIdx, focus) = panel.Cursor;

        List<FileItem> list;
        try
        {
            list = Load(displayedPath);
        }
        catch
        {
            // Помилку не показуємо: це оновлення, а не дія користувача; фолбек сам повідомить, якщо не вдасться.
            FallBackToExistingParent();
            return;
        }
        panel.ShowRefreshed(list, curName, focus, curIdx, carryMarks: true);
    }

    void HistoryStep(Func<Func<string, bool>, string?> step)
    {
        if (step(StepTo) != null) panel.ActiveTab.History.Replace(panel.ActiveTab.Location);
    }

    bool StepTo(string target) => NavigateCore(target, CameFrom(panel.ActiveTab.Location, target), null);

    /// <summary>Якщо ціль — батько поточного каталогу, курсор ставимо на каталог, з якого вийшли.</summary>
    static string? CameFrom(string cur, string target) =>
        ExactPath.ParentOf(cur) is { } parent && ExactPath.PathEquals(parent, target) ? ExactPath.Segments(cur)[^1].Name : null;

    // =====================================================================
    // Шлях через PanelModel (прапорець увімкнено)
    // =====================================================================
    // Точки входу — async void: як і в синхронному коді, непередбачений виняток показу йде в
    // Application.DispatcherUnhandledException, а не губиться в непоміченій задачі.

    /// <summary>Триває оновлення, а не перехід: вікно входу без дії користувача не показується.</summary>
    bool quietLoad;

    TabModel ModelOf(PanelTab tab) => models.GetValue(tab, _ => new TabModel(path => quietLoad ? Load(path) : LoadWithLogon(path)));

    bool NavigateModel(PanelTab tab, string path, string? selectName, HistoryMode mode, bool fallbackToProfile = false)
    {
        NavigateModelAsync(tab, path, selectName, mode, fallbackToProfile);
        return true;
    }

    async void NavigateModelAsync(PanelTab tab, string path, string? selectName, HistoryMode mode, bool fallbackToProfile)
    {
        var s = ModelOf(tab);
        NavigationResult r;
        try
        {
            r = await s.Model.NavigateAsync(path, selectName, mode);
        }
        catch (ArgumentException ex)
        {
            // Порожній шлях: синхронний код показував діалог (помилка нормалізації), а не падав.
            r = NavigationResult.Failed(ex);
        }

        switch (r.Status)
        {
            case NavigationStatus.Loaded:
                ShowModel(tab, s, selectName);
                break;
            case NavigationStatus.Failed or NavigationStatus.TimedOut:
                ShowError(path, r.Error?.Message ?? TimeoutMessage);
                if (fallbackToProfile) NavigateModel(tab, Profile, null, HistoryMode.Replace);
                break;
        }
    }

    async void RefreshModel(PanelTab tab)
    {
        var s = ModelOf(tab);
        // Незавершений перехід і так принесе свіжий вміст і сам його покаже.
        if (s.Model.IsLoading) return;
        // Завантажувач викликається синхронно всередині RefreshAsync, тож прапорець діє саме на нього.
        Task<NavigationResult> refresh;
        quietLoad = true;
        try
        {
            refresh = s.Model.RefreshAsync();
        }
        finally
        {
            quietLoad = false;
        }
        var r = await refresh;

        if (r.Status == NavigationStatus.Loaded && tab == panel.ActiveTab)
        {
            UseViewOf(s);
            // Позначки вже переніс PanelModel; курсор, фокус і розміри каталогів — як у синхронному Refresh.
            var (curName, curIdx, focus) = panel.Cursor;
            panel.ShowRefreshed(s.Applied(), curName, focus, curIdx, carryMarks: false);
        }
        else if (r.Status is NavigationStatus.Failed or NavigationStatus.TimedOut && tab == panel.ActiveTab)
            FallBackToExistingParent();
    }

    async void StepModel(PanelTab tab, int direction)
    {
        var s = ModelOf(tab);
        // Мертвий запис історії: діалог на кожен, як у синхронному HistoryStep; модель відкидає його й пробує наступний.
        Action<string, Exception> onDead = (path, ex) => ShowError(path, ex.Message);
        var r = await (direction < 0 ? s.Model.BackAsync(onDead) : s.Model.ForwardAsync(onDead));

        if (r.Status == NavigationStatus.Loaded)
        {
            ShowModel(tab, s, tab == panel.ActiveTab ? CameFrom(panel.ActiveTab.Location, s.Model.CurrentPath!) : null);
            // Каталог сервера з історії показано з пам’яті — перечитуємо.
            if (tab == panel.ActiveTab && IsRemote(displayedPath)) RefreshDeferred();
        }
        else if (r.Status == NavigationStatus.TimedOut)
            panel.ShowError("Не вдалося перейти історією:\n" + TimeoutMessage);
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
        readonly Func<string, List<FileItem>> load;
        Listing<FileItem>? loaded;

        public TabModel(Func<string, List<FileItem>> load)
        {
            this.load = load;
            Model = new PanelModel<FileItem>(Load, ExactPath.ParentOf, new NaturalNameComparer());
        }

        public PanelModel<FileItem> Model { get; }

        /// <summary>
        /// Повний (без фільтра) список застосованого каталогу — для перенесення розмірів каталогів при оновленні.
        /// Завантажувач синхронний, тож останній успішний виклик — саме застосований; з асинхронним (G4-6) це треба переглянути.
        /// </summary>
        public List<FileItem> Applied() =>
            loaded is { Items: List<FileItem> items } l && string.Equals(l.Path, Model.CurrentPath, StringComparison.OrdinalIgnoreCase)
                ? items
                : Model.View.Items.ToList();

        // Те саме синхронне завантаження в UI-потоці, що й без прапорця; справжній асинхронний завантажувач — G4-6.
        Task<Listing<FileItem>> Load(string path, CancellationToken _)
        {
            try
            {
                var full = ExactPath.NormalizeDir(path);
                loaded = new Listing<FileItem>(full, load(full));
                return Task.FromResult(loaded);
            }
            catch (Exception ex)
            {
                return Task.FromException<Listing<FileItem>>(ex);
            }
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

    /// <summary>Після помилки входу на мережеву шару: true — увійшли, завантаження треба повторити.</summary>
    bool TryLogon(string path, Exception error) => false;

    /// <summary>Стан з’єднання із сервером; <paramref name="clear"/> — прибрати вміст попереднього каталогу.</summary>
    void ShowStatus(string message, bool clear) { }
}
