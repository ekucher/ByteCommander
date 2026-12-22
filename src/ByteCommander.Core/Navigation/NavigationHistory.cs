namespace ByteCommander.Core.Navigation;

/// <summary>
/// Історія переходів вкладки панелі: стеки «назад» і «вперед».
/// Відтворює логіку FilePanel (Navigate з addHistory, HistoryStep, фолбеки без історії) без WPF.
/// Шляхи порівнюються без урахування регістру, як у наявному коді.
/// Нормалізація шляху (ExactPath.NormalizeDir) лежить на викликачі.
/// Користуються PanelModel і навігація панелі застосунку (PanelNavigation), коли модель вимкнено.
/// Делегат переходу синхронний (стан до G4-4); PanelModel викликає Back/Forward з делегатом «завжди вдало»
/// лише після успішного асинхронного завантаження цілі, знайденої через PeekBack/PeekForward.
/// </summary>
public sealed class NavigationHistory
{
    readonly Stack<string> back = new();
    readonly Stack<string> forward = new();

    /// <summary>Поточний каталог вкладки; null, доки перший перехід не виконано.</summary>
    public string? Current { get; private set; }

    public bool CanGoBack => back.Count > 0;

    public bool CanGoForward => forward.Count > 0;

    /// <summary>
    /// Новий перехід користувача. Попередній каталог іде в «назад», стек «вперед» очищається.
    /// Викликати лише ПІСЛЯ успішного завантаження каталогу, як у наявному коді
    /// (історія не змінюється, якщо Navigate завершився помилкою).
    /// Якщо поточного каталогу ще немає або він збігається з новим, історію не змінюємо
    /// (лише оновлюємо Current). Шлях уже нормалізований викликачем.
    /// </summary>
    public void Visit(string path)
    {
        var old = Current;
        if (!string.IsNullOrEmpty(old) && !string.Equals(old, path, SameDirectory(old, path)))
        {
            back.Push(old);
            forward.Clear();
        }
        Current = path;
    }

    // Сервер розрізняє регістр у шляхах; локальна ФС Windows — ні.
    static StringComparison SameDirectory(string a, string b) =>
        Vfs.VfsPath.IsRemote(a) || Vfs.VfsPath.IsRemote(b) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// Встановлює Current без зміни стеків «назад» і «вперед». Для переходів без запису в історію:
    /// фолбек оновлення на найближчий наявний батько, фолбек вкладки на профіль користувача.
    /// </summary>
    public void Replace(string path) => Current = path;

    /// <summary>
    /// Крок назад. Знімає записи зі стека «назад» і для кожного викликає
    /// <paramref name="tryNavigate"/>. Делегат САМ виконує перехід і повертає true, якщо він вдався
    /// (в оригіналі «невдача» = Navigate завершився винятком, немає каталогу, немає доступу або
    /// помилка LoadItems). Невдалий запис безповоротно відкидається; діалог про помилку на кожен
    /// такий запис показує викликач у делегаті. Успіх: поточний каталог іде в «вперед»,
    /// Current стає цільовим. Повертає цільовий каталог або null, якщо жодного вдалого не було
    /// (Current тоді не змінюється).
    /// </summary>
    public string? Back(Func<string, bool> tryNavigate) => Step(back, forward, tryNavigate);

    /// <summary>Крок вперед; симетричний до <see cref="Back"/>.</summary>
    public string? Forward(Func<string, bool> tryNavigate) => Step(forward, back, tryNavigate);

    /// <summary>
    /// Каталог, до якого привели б <paramref name="steps"/> кроків назад (1 — найближчий); null, якщо стільки немає.
    /// Стеки не змінює: викликач спершу завантажує ціль і лише після успіху робить кроки.
    /// </summary>
    public string? PeekBack(int steps) => Peek(back, steps);

    /// <summary>Симетрично до <see cref="PeekBack"/> для «вперед».</summary>
    public string? PeekForward(int steps) => Peek(forward, steps);

    /// <summary>
    /// Безповоротно відкидає запис на відстані <paramref name="offset"/> (від'ємне — «назад», додатне — «вперед»),
    /// як <see cref="Back"/> відкидає запис, перехід до якого не вдався. Current не змінюється.
    /// </summary>
    internal void Discard(int offset)
    {
        var stack = offset < 0 ? back : forward;
        int steps = Math.Abs(offset);
        if (steps < 1 || steps > stack.Count) return;
        var above = new Stack<string>();
        for (int i = 1; i < steps; i++) above.Push(stack.Pop());
        stack.Pop();
        while (above.Count > 0) stack.Push(above.Pop());
    }

    static string? Peek(Stack<string> stack, int steps) =>
        steps >= 1 && steps <= stack.Count ? stack.ElementAt(steps - 1) : null;

    string? Step(Stack<string> from, Stack<string> to, Func<string, bool> tryNavigate)
    {
        while (from.Count > 0)
        {
            var target = from.Pop();
            if (!tryNavigate(target)) continue;

            var cur = Current;
            if (cur != null) to.Push(cur);
            Current = target;
            return target;
        }
        return null;
    }
}
