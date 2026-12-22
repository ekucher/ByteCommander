using System.Windows.Threading;

namespace ByteCommander.Services;

/// <summary>
/// Коротке чекання в UI-потоці на роботу з диском, що вже виконується в пулі потоків. Звичайний диск відповідає одразу, тож
/// результат можна показати в тому самому виклику без проміжного стану; повільний затримує вікно не довше за межу.
/// Сама робота не повинна потребувати UI-потоку: інакше вона завершиться лише після цього чекання.
/// </summary>
static class BriefWait
{
    /// <summary>Затримка, якої користувач ще не помічає.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(50);

    /// <returns>true — роботу завершено (успішно, з помилкою чи скасовано) за <paramref name="limit"/>.</returns>
    public static bool Completes(Task work, TimeSpan? limit = null)
    {
        if (work.IsCompleted) return true;
        // Без цього STA-потік під час чекання обробляв би частину повідомлень вікна, і код панелі міг би виконатися повторно зсередини.
        using (Dispatcher.FromThread(Thread.CurrentThread)?.DisableProcessing())
            return Task.WaitAny([work], limit ?? Limit) == 0;
    }

    /// <summary>
    /// Шляхи без тих, про які диск устиг відповісти, що їх немає. Спільна межа на всі; хто не відповів вчасно, лишається.
    /// </summary>
    public static List<string> Existing(IEnumerable<string> paths, Func<string, bool> exists, TimeSpan? limit = null)
    {
        var checks = paths.Select(p => (Path: p, Answer: Task.Run(() => exists(p)))).ToList();
        Completes(Task.WhenAll(checks.Select(c => c.Answer)), limit);
        return checks.Where(c => !c.Answer.IsCompletedSuccessfully || c.Answer.GetAwaiter().GetResult()).Select(c => c.Path).ToList();
    }
}
