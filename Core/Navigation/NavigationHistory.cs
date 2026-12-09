namespace ByteCommander.Core.Navigation;

/// <summary>
/// Історія переходів однієї вкладки панелі: стеки «назад» і «вперед».
/// Відтворює логіку FilePanel (Navigate з addHistory і HistoryStep) без WPF.
/// Шляхи порівнюються без урахування регістру, як у наявному коді.
/// Нормалізація шляху (ExactPath.NormalizeDir) лежить на викликачі.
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
    /// Якщо поточного каталогу ще немає або він збігається з новим, історію не змінюємо
    /// (лише оновлюємо Current).
    /// </summary>
    public void Visit(string path)
    {
        var old = Current;
        if (!string.IsNullOrEmpty(old) && !string.Equals(old, path, StringComparison.OrdinalIgnoreCase))
        {
            back.Push(old);
            forward.Clear();
        }
        Current = path;
    }

    /// <summary>
    /// Крок назад. Знімає записи зі стека «назад», доки не знайде доступний каталог
    /// (<paramref name="exists"/> повертає true). Недоступні записи безповоротно відкидаються,
    /// як у наявному коді. Поточний каталог переходить у «вперед».
    /// Повертає каталог, на який перейшли, або null, якщо доступного немає (стан не змінюється,
    /// окрім відкинутих недоступних записів).
    /// </summary>
    public string? Back(Func<string, bool> exists) => Step(back, forward, exists);

    /// <summary>Крок вперед; симетричний до <see cref="Back"/>.</summary>
    public string? Forward(Func<string, bool> exists) => Step(forward, back, exists);

    string? Step(Stack<string> from, Stack<string> to, Func<string, bool> exists)
    {
        while (from.Count > 0)
        {
            var target = from.Pop();
            if (!exists(target)) continue;

            var cur = Current;
            if (cur != null) to.Push(cur);
            Current = target;
            return target;
        }
        return null;
    }
}
