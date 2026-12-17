namespace ByteCommander.Core.Navigation;

/// <summary>
/// Модель панелі (однієї вкладки) без WPF і без диска: поточний каталог, історія, відображення
/// (<see cref="PanelView{TEntry}"/>: сортування, фільтр, позначення) і курсор за ім'ям.
/// <para>
/// Завантаження каталогу — делегат (у G5 його замінить <c>IFileProvider.ListAsync</c>). Кожен запит має номер
/// покоління й власний <see cref="CancellationTokenSource"/>; новий перехід скасовує попередній, а результат
/// застосовується лише тоді, коли запит досі поточний (інакше <see cref="NavigationStatus.Superseded"/>, модель
/// не змінюється). Таймаут — <see cref="Task.WaitAsync(TimeSpan, TimeProvider, CancellationToken)"/>.
/// </para>
/// <para>
/// Завислий синхронний виклик усередині делегата скасувати неможливо: модель лише перестає його чекати
/// (таймаут або новий перехід) і скасовує його токен. Такий «покинутий» запит модель не зберігає: у неї є посилання
/// лише на поточний запит, а покинутий тримає тільки продовження, яке після його завершення звільняє токен
/// і спостерігає виняток (щоб не було <c>UnobservedTaskException</c>). Його результат ігнорується.
/// Потоки, зайняті завислим делегатом, — відповідальність делегата.
/// </para>
/// <para>
/// Потоки: модель не залежить від <see cref="SynchronizationContext"/> і не вживає <c>ConfigureAwait(false)</c>,
/// тому результат застосовується в продовженні того контексту, з якого викликано метод навігації (у UI — UI-потік,
/// через чергу диспетчера; єдиний виняток — синхронний виняток самого делегата завантаження, який дає `Failed` одразу). Задача, яку отримує викликач, завершується
/// асинхронно (<see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>), тож код викликача не виконується
/// всередині моделі.
/// Публічні методи слід викликати з одного потоку (UI); внутрішній облік запитів захищено блокуванням на випадок,
/// коли продовження без контексту виконуються в пулі потоків. <see cref="View"/> читати з того самого потоку,
/// що викликав навігацію, після завершення її задачі.
/// </para>
/// <para>
/// Скасування через <c>ct</c> викликача — <see cref="OperationCanceledException"/> (ADR-0016: скасування не є
/// результатом); витіснення новішим запитом моделі — <see cref="NavigationStatus.Superseded"/>, бо викликач його
/// не ініціював і обробляти виняток йому нема чого.
/// </para>
/// </summary>
public sealed partial class PanelModel<TEntry> where TEntry : IPanelEntry
{
    /// <summary>Таймаут завантаження каталогу за замовчуванням.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    static readonly char[] Separators = ['\\', '/'];

    readonly Func<string, CancellationToken, Task<Listing<TEntry>>> load;
    readonly Func<string, string?> parentOf;
    readonly TimeSpan timeout;
    readonly TimeProvider timeProvider;
    readonly NavigationHistory history = new();
    readonly object gate = new();
    long generation;
    Request? current;

    /// <param name="load">Завантаження каталогу: нормалізує шлях і повертає вміст. Має поважати токен.</param>
    /// <param name="parentOf">Батько шляху без звернення до диска; null для кореня (у застосунку — <c>ExactPath.ParentOf</c>).</param>
    /// <param name="nameComparer">Натуральне порівняння імен для <see cref="PanelView{TEntry}"/>.</param>
    /// <param name="timeout">Таймаут завантаження; null — <see cref="DefaultTimeout"/>.</param>
    /// <param name="timeProvider">Годинник для таймауту; null — <see cref="TimeProvider.System"/>.</param>
    public PanelModel(
        Func<string, CancellationToken, Task<Listing<TEntry>>> load,
        Func<string, string?> parentOf,
        IComparer<string> nameComparer,
        TimeSpan? timeout = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(parentOf);
        ArgumentNullException.ThrowIfNull(nameComparer);
        var t = timeout ?? DefaultTimeout;
        if (t <= TimeSpan.Zero && t != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(timeout), t, "Таймаут має бути додатним або Timeout.InfiniteTimeSpan.");
        this.load = load;
        this.parentOf = parentOf;
        this.timeout = t;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        View = new PanelView<TEntry>(nameComparer);
    }

    /// <summary>Сортування, фільтр, позначення. Живе весь час життя моделі, тож сортування зберігається між переходами.</summary>
    public PanelView<TEntry> View { get; }

    /// <summary>Поточний (застосований) каталог; null до першого успішного переходу.</summary>
    public string? CurrentPath => history.Current;

    public bool CanGoBack => history.CanGoBack;

    public bool CanGoForward => history.CanGoForward;

    /// <summary>Чи є незавершений запит (перехід або оновлення).</summary>
    public bool IsLoading
    {
        get
        {
            lock (gate) return current != null;
        }
    }

    /// <summary>Індекс курсора в <see cref="PanelView{TEntry}.Items"/>; -1, якщо список порожній.</summary>
    public int SelectedIndex { get; private set; } = -1;

    /// <summary>Ім'я елемента під курсором; null, якщо список порожній.</summary>
    public string? SelectedName { get; private set; }

    /// <summary>Курсор користувача. Індекс обмежується межами списку. Оновлення бере ім'я звідси в момент застосування.</summary>
    public void Select(int index)
    {
        var items = View.Items;
        if (items.Count == 0)
        {
            SelectedIndex = -1;
            SelectedName = null;
            return;
        }
        SelectedIndex = Math.Clamp(index, 0, items.Count - 1);
        SelectedName = items[SelectedIndex].Name;
    }

    /// <summary>
    /// Перехід до каталогу. Скасовує попередній запит. Після успіху: історія за <paramref name="mode"/>, фільтр
    /// скидається, якщо каталог інший, курсор — на <paramref name="selectName"/> або на перший елемент.
    /// Помилка й таймаут не змінюють ні каталог, ні історію.
    /// </summary>
    public Task<NavigationResult> NavigateAsync(string path, string? selectName = null,
                                                HistoryMode mode = HistoryMode.Record, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ct.ThrowIfCancellationRequested();
        var kind = mode == HistoryMode.Record ? RequestKind.Record : RequestKind.Replace;
        return Start(new Request(kind, path, 0, selectName), ct);
    }

    /// <summary>
    /// Перечитати поточний каталог, зберігши позначки й курсор (ім'я береться в момент застосування; якщо елемента
    /// вже немає — той самий індекс). Не скасовує незавершений запит: якщо він є, повертає його задачу
    /// (перехід і так приносить свіжий вміст), тож кілька оновлень зливаються в одне.
    /// Помилка не змінює модель — фолбек на найближчий наявний батько робить викликач.
    /// </summary>
    public Task<NavigationResult> RefreshAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Request req;
        lock (gate)
        {
            if (current != null) return current.Completion.Task.WaitAsync(ct);
            var path = history.Current;
            if (path == null) return Task.FromResult(NavigationResult.Skipped);
            req = new Request(RequestKind.Refresh, path, 0, null);
        }
        return Start(req, ct);
    }

    /// <summary>
    /// До батьківського каталогу із записом в історію; курсор — на каталог, з якого вийшли.
    /// Від кореня (або без поточного каталогу) — <see cref="NavigationStatus.Skipped"/>, незавершений запит не скасовується.
    /// Батько рахується від застосованого <see cref="CurrentPath"/>, а не від очікуваного переходу.
    /// </summary>
    public Task<NavigationResult> GoUpAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var cur = history.Current;
        var parent = cur == null ? null : parentOf(cur);
        if (cur == null || parent == null) return Task.FromResult(NavigationResult.Skipped);
        return NavigateAsync(parent, LastSegment(cur), HistoryMode.Record, ct);
    }

    /// <summary>
    /// Крок назад. Якщо незавершений запит — теж крок історії, ціль рахується від очікуваного курсора
    /// (два Back поспіль під час очікування = два кроки). Історія змінюється лише після успішного завантаження.
    /// Як у FilePanel.HistoryStep: запис, що не завантажився (Failed), відкидається з історії, про нього повідомляє
    /// <paramref name="onEntryFailed"/> (UI показує діалог), і пробується наступний; таймаут запис не відкидає.
    /// Жоден не вдався — Failed з останньою помилкою. Немає куди — <see cref="NavigationStatus.Skipped"/>.
    /// </summary>
    public Task<NavigationResult> BackAsync(Action<string, Exception>? onEntryFailed = null, CancellationToken ct = default) =>
        StepAsync(-1, onEntryFailed, ct);

    /// <summary>Крок вперед; симетричний до <see cref="BackAsync"/>.</summary>
    public Task<NavigationResult> ForwardAsync(Action<string, Exception>? onEntryFailed = null, CancellationToken ct = default) =>
        StepAsync(+1, onEntryFailed, ct);

    Task<NavigationResult> StepAsync(int direction, Action<string, Exception>? onEntryFailed, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Request req;
        lock (gate)
        {
            int offset = (current is { Kind: RequestKind.HistoryStep } pending ? pending.HistoryOffset : 0) + direction;
            var target = offset switch
            {
                < 0 => history.PeekBack(-offset),
                > 0 => history.PeekForward(offset),
                _ => history.Current,
            };
            if (target == null) return Task.FromResult(NavigationResult.Skipped);
            req = new Request(RequestKind.HistoryStep, target, offset, null) { OnEntryFailed = onEntryFailed };
        }
        return Start(req, ct);
    }

    Task<NavigationResult> Start(Request req, CancellationToken ct)
    {
        lock (gate)
        {
            req.Generation = ++generation;
            req.Cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var previous = current;
            current = req;
            // Скасування під блокуванням: так токен попереднього запиту гарантовано ще не звільнено
            // (його RunAsync звільняє свою частку лише після того, як під цим же блокуванням перестане бути поточним).
            // Продовження попереднього тут синхронно не виконується (ForceYielding у LoadAndApplyAsync).
            previous?.Cts.Cancel();
        }
        _ = RunAsync(req, ct);
        return req.Completion.Task;
    }

    async Task RunAsync(Request req, CancellationToken ct)
    {
        try
        {
            var result = await LoadAndApplyAsync(req, ct);
            req.Completion.TrySetResult(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            req.Completion.TrySetCanceled(ct);
        }
        catch (Exception ex)
        {
            // Сюди потрапляє лише збій застосування (наприклад, порівняння імен кинуло виняток) — віддаємо викликачу.
            req.Completion.TrySetException(ex);
        }
        finally
        {
            lock (gate)
                if (current == req) current = null;
            req.Release();
        }
    }

    /// <summary>
    /// Для кроку історії — як старий NavigationHistory.Step: невдалий (Failed) запис безповоротно відкидається,
    /// викличник отримує сповіщення про кожен такий запис, і пробується наступний на тій самій відстані.
    /// Таймаут, витіснення й скасування записів не відкидають: каталог міг бути живим, просто повільним
    /// або перехід перервано, тож консервативно лишаємо його в історії.
    /// Жоден не вдався — Failed з останньою помилкою, Current не змінюється.
    /// </summary>
    async Task<NavigationResult> LoadAndApplyAsync(Request req, CancellationToken ct)
    {
        while (true)
        {
            var result = await LoadOnceAsync(req, ct);
            if (result.Status != NavigationStatus.Failed || req.Kind != RequestKind.HistoryStep || req.HistoryOffset == 0)
                return result;

            var failed = req.Path;
            string? next;
            lock (gate)
            {
                if (!IsCurrent(req)) return NavigationResult.Superseded;
                history.Discard(req.HistoryOffset);
                next = req.HistoryOffset < 0 ? history.PeekBack(-req.HistoryOffset) : history.PeekForward(req.HistoryOffset);
                if (next != null) req.Path = next;
            }
            req.OnEntryFailed?.Invoke(failed, result.Error!);
            if (next == null) return result;
        }
    }

    async Task<NavigationResult> LoadOnceAsync(Request req, CancellationToken ct)
    {
        var token = req.Cts.Token;
        Listing<TEntry> listing;
        try
        {
            Task<Listing<TEntry>> task;
            req.AddShare();
            try
            {
                task = load(req.Path, token);
            }
            catch
            {
                req.Release();
                throw;
            }
            ReleaseWhenDone(task, req);
            // Повертаємось у контекст викликача (UI), але завжди через чергу: продовження не виконується всередині
            // Cancel() нового запиту чи колбека таймера, тож не звільняє токен, поки той ще скасовується.
            listing = await task.WaitAsync(timeout, timeProvider, token)
                                .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
        }
        catch (Exception ex)
        {
            if (!IsCurrent(req)) return NavigationResult.Superseded;
            if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
            if (ex is TimeoutException)
            {
                // Делегату сигналізуємо зупинитись; якщо він завис, його результат буде проігноровано.
                req.Cts.Cancel();
                return NavigationResult.TimedOut;
            }
            return NavigationResult.Failed(ex);
        }

        lock (gate)
        {
            if (!IsCurrent(req)) return NavigationResult.Superseded;
            Apply(req, listing);
            return NavigationResult.Loaded;
        }
    }

    /// <summary>Запит актуальний, якщо його покоління — останнє видане й він ще не завершений.</summary>
    bool IsCurrent(Request req)
    {
        lock (gate) return current == req && req.Generation == generation;
    }

    /// <summary>
    /// Коли делегат нарешті завершиться (навіть покинутий), спостерігає його виняток (без UnobservedTaskException)
    /// і звільняє свою частку токена. Ще одна частка — у RunAsync; токен звільняється, коли всі віддано.
    /// </summary>
    static void ReleaseWhenDone(Task task, Request req) =>
        task.ContinueWith(static (t, state) =>
        {
            _ = t.Exception;
            ((Request)state!).Release();
        }, req, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    void Apply(Request req, Listing<TEntry> listing)
    {
        var old = history.Current;
        string? selectName = req.SelectName;
        int fallbackIndex = 0;

        switch (req.Kind)
        {
            case RequestKind.Record:
                history.Visit(listing.Path);
                break;
            case RequestKind.Replace:
                history.Replace(listing.Path);
                break;
            case RequestKind.HistoryStep:
                // Як FilePanel.StepTo: якщо ціль — батько поточного, курсор на каталог, з якого вийшли.
                if (old != null && string.Equals(parentOf(old), req.Path, StringComparison.OrdinalIgnoreCase))
                    selectName = LastSegment(old);
                for (int i = req.HistoryOffset; i < 0; i++) history.Back(static _ => true);
                for (int i = req.HistoryOffset; i > 0; i--) history.Forward(static _ => true);
                history.Replace(listing.Path);
                break;
            case RequestKind.Refresh:
                // Як FilePanel.Refresh: курсор і позначки — ті, що є в момент застосування.
                selectName = SelectedName;
                fallbackIndex = Math.Max(SelectedIndex, 0);
                var marked = View.Items.Where(i => i.IsMarked).Select(i => i.Name)
                                 .ToHashSet(Vfs.VfsPath.IsRemote(listing.Path) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
                foreach (var i in listing.Items)
                    if (marked.Contains(i.Name)) i.IsMarked = true;
                break;
        }

        if (req.Kind != RequestKind.Refresh && !string.Equals(old, listing.Path, StringComparison.OrdinalIgnoreCase))
            View.SetFilter("");
        View.SetItems(listing.Items);

        int index = fallbackIndex;
        if (selectName != null)
        {
            var items = View.Items;
            // Спершу точний збіг: на сервері «README» і «Readme» — різні файли.
            var names = items.Any(i => i.Name == selectName) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            for (int i = 0; i < items.Count; i++)
                if (string.Equals(items[i].Name, selectName, names))
                {
                    index = i;
                    break;
                }
        }
        Select(index);
    }

    /// <summary>Останній сегмент шляху (як <c>Path.GetFileName</c> після зняття кінцевих роздільників).</summary>
    static string LastSegment(string path)
    {
        var trimmed = path.TrimEnd(Separators);
        return trimmed[(trimmed.LastIndexOfAny(Separators) + 1)..];
    }
}
