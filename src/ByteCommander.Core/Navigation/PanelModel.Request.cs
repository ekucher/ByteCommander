namespace ByteCommander.Core.Navigation;

/// <summary>Внутрішній запит навігації <see cref="PanelModel{TEntry}"/>.</summary>
public sealed partial class PanelModel<TEntry>
{
    enum RequestKind { Record, Replace, HistoryStep, Refresh }

    sealed class Request(RequestKind kind, string path, int historyOffset, string? selectName)
    {
        public RequestKind Kind { get; } = kind;

        /// <summary>Ціль; для кроку історії змінюється, коли невдалий запис відкинуто й пробується наступний.</summary>
        public string Path { get; set; } = path;

        /// <summary>Для кроку історії: скільки кроків від застосованого курсора (від'ємне — назад).</summary>
        public int HistoryOffset { get; } = historyOffset;

        public string? SelectName { get; } = selectName;

        /// <summary>Сповіщення про відкинутий запис історії (крок історії).</summary>
        public Action<string, Exception>? OnEntryFailed { get; init; }

        /// <summary>Номер покоління: застосовується лише запит із останнім номером.</summary>
        public long Generation { get; set; }

        public CancellationTokenSource Cts { get; set; } = null!;

        /// <summary>Продовження викликача не виконуються всередині моделі (зокрема під її блокуванням).</summary>
        public TaskCompletionSource<NavigationResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Частки токена: RunAsync і кожен виклик делегата завантаження. Токен звільняється, коли всі віддано.
        int shares = 1;

        public void AddShare() => Interlocked.Increment(ref shares);

        public void Release()
        {
            if (Interlocked.Decrement(ref shares) == 0) Cts.Dispose();
        }
    }
}
