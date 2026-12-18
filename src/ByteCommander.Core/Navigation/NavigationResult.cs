namespace ByteCommander.Core.Navigation;

/// <summary>Як перехід записується в історію.</summary>
public enum HistoryMode
{
    /// <summary>Перехід користувача: попередній каталог іде в «назад», «вперед» очищається.</summary>
    Record,

    /// <summary>Без запису «назад» (фолбеки: найближчий наявний батько, профіль користувача, відкриття вкладки).</summary>
    Replace,
}

public enum NavigationStatus
{
    /// <summary>Каталог завантажено й застосовано до моделі.</summary>
    Loaded,

    /// <summary>Завантаження завершилось помилкою; модель лишилась на попередньому каталозі.</summary>
    Failed,

    /// <summary>Завантаження не вклалось у таймаут; модель лишилась на попередньому каталозі.</summary>
    TimedOut,

    /// <summary>Запит витіснено новішим; результат не застосовано.</summary>
    Superseded,

    /// <summary>Запит не запускався: немає куди йти (корінь, порожня історія, ще немає поточного каталогу).</summary>
    Skipped,
}

/// <summary>Підсумок запиту навігації. Помилка — лише для <see cref="NavigationStatus.Failed"/>.</summary>
public sealed class NavigationResult
{
    NavigationResult(NavigationStatus status, Exception? error)
    {
        Status = status;
        Error = error;
    }

    public static NavigationResult Loaded { get; } = new(NavigationStatus.Loaded, null);

    public static NavigationResult TimedOut { get; } = new(NavigationStatus.TimedOut, null);

    public static NavigationResult Superseded { get; } = new(NavigationStatus.Superseded, null);

    public static NavigationResult Skipped { get; } = new(NavigationStatus.Skipped, null);

    public static NavigationResult Failed(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(NavigationStatus.Failed, error);
    }

    public NavigationStatus Status { get; }

    public Exception? Error { get; }
}
