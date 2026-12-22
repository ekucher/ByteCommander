using ByteCommander.Core.Navigation;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Controls;

/// <summary>
/// Навігація файлової панелі: перехід, оновлення, назад/вперед, відкриття вкладки. Вміст будь-якого каталогу спершу
/// читається поза UI-потоком (<c>PanelNavigation.Fetch.cs</c>), а показується з пам’яті. Локальний диск, що відповів за
/// <c>patience</c>, показується в тому самому виклику; повільніший, сервер і мережа — пізніше, зі скасуванням (Esc).
/// Історія — у <see cref="PanelTab.History"/>. Показ каталогу (фільтр, швидкий пошук, watcher, курсор, фокус, смуга шляху,
/// статус) — у панелі (<see cref="IPanelNavigationHost"/>).
/// </summary>
/// <param name="patience">Скільки UI-потік чекає на локальний диск, перш ніж показати «Завантаження…».</param>
sealed partial class PanelNavigation(IPanelNavigationHost panel, PanelOptions options, PanelSources? sources = null,
    TimeSpan? patience = null) : IDisposable
{
    /// <summary>Скасовує незавершене читання і звільняє його токен.</summary>
    public void Dispose()
    {
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
    }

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
    void ShowLoaded(string full, string? selectName, bool addHistory) =>
        NavigateCore(full, selectName, addHistory ? panel.ActiveTab.History.Visit : panel.ActiveTab.History.Replace);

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
        panel.ShowRefreshed(Load(displayedPath), select ?? curName, focus, curIdx);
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
}

/// <summary>
/// Що <see cref="PanelNavigation"/> потрібно від панелі: активна вкладка, курсор і фокус, показ результату й помилки.
/// Реалізує <see cref="FilePanel"/>; окремий інтерфейс розриває цикл типів (AR-08) і дає перевірити навігацію
/// без WPF-вікна (<c>PanelNavigationTests</c>).
/// </summary>
interface IPanelNavigationHost
{
    PanelTab ActiveTab { get; }

    /// <summary>Фокус клавіатури всередині панелі (зберігається після переходу).</summary>
    bool HasFocus { get; }

    /// <summary>Для оновлення: ім'я під курсором, індекс курсора (не менше 0) і чи фокус у списку.</summary>
    (string? Name, int Index, bool Focus) Cursor { get; }

    /// <summary>Показати щойно завантажений каталог; <paramref name="changed"/> — каталог інший, ніж показаний.</summary>
    void ShowDirectory(string full, List<FileItem> list, string? selectName, bool focus, bool changed);

    /// <summary>Показати перечитаний поточний каталог зі старими позначками й порахованими розмірами каталогів.</summary>
    void ShowRefreshed(List<FileItem> list, string? curName, bool focus, int curIdx);

    void ShowError(string message);

    /// <summary>Стан читання каталогу; <paramref name="clear"/> — прибрати вміст попереднього каталогу й не стежити за ним.</summary>
    void ShowStatus(string message, bool clear) { }

    /// <summary>Попросити <see cref="PanelNavigation.RefreshInBackground"/> трохи згодом (кілька прохань — одне оновлення).</summary>
    void ScheduleRefresh() { }
}
