using ByteCommander.Core.Common;
using ByteCommander.Core.Search;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Dialogs;

/// <summary>Непереглянуте для показу користувачеві.</summary>
internal sealed record SkippedRow(string Path, string Reason);

/// <summary>
/// Один пошук для вікна: знайдене, пропущене й поступ. Пише потік обходу, читає потік інтерфейсу.
/// Скільки б елементів не переглянуто, у пам’яті лишається обмежена кількість рядків.
/// </summary>
/// <param name="overBudget">
/// Завантажено чергові <paramref name="budgetStep"/> байтів; викликається в потоці обходу, який чекає на повернення.
/// Щоб далі не завантажувати, треба скасувати пошук.
/// </param>
internal sealed class SearchRun(SearchEngine engine, FileSource source, SearchQuery query, Action<long> overBudget, long budgetStep = SearchRun.BudgetStep)
{
    public const int MaxHits = 100_000, MaxSkips = 10_000;
    public const long BudgetStep = 1L << 30;

    readonly List<SkippedRow> skips = [];
    int scanned, skipped;
    readonly long step = budgetStep;
    long downloaded, budget = budgetStep;
    string? listed;
    volatile string folder = "";
    volatile bool limited;

    public ResultFeed<SearchHit> Found { get; } = new();
    public int Scanned => Volatile.Read(ref scanned);
    public long Downloaded => Interlocked.Read(ref downloaded);
    public string Folder => folder;
    /// <summary>Точна кількість пропущеного, навіть коли в <see cref="Skips"/> не все.</summary>
    public int Skipped => Volatile.Read(ref skipped);
    /// <summary>Збігів більше за <see cref="MaxHits"/>; пошук на цьому закінчено.</summary>
    public bool Limited => limited;

    /// <summary>Перші <see cref="MaxSkips"/> пропущених.</summary>
    public IReadOnlyList<SkippedRow> Skips()
    {
        lock (skips) return skips.ToList();
    }

    public async Task RunAsync(CancellationToken ct)
    {
        int count = 0;
        await foreach (var h in engine.SearchAsync(source, query, p => Progress(p, ct), Skip, ct).ConfigureAwait(false))
        {
            if (++count > MaxHits)
            {
                limited = true;
                return;
            }
            Found.Enqueue(new SearchHit
            {
                Name = h.Name,
                Folder = source.Display(h.Folder),
                FullPath = source.IsRemote ? source.Display(h.FullPath) : ExactPath.Exact(h.FullPath),
                IsDirectory = h.IsDirectory,
                SizeText = h.IsDirectory ? "<DIR>" : SizeFormat.FormatSize(h.Size),
                DateText = h.Modified.ToString("dd.MM.yyyy HH:mm"),
            });
        }
    }

    void Progress(SearchProgress p, CancellationToken ct)
    {
        bool next = p.Scanned != scanned;
        Volatile.Write(ref scanned, p.Scanned);
        Interlocked.Exchange(ref downloaded, p.Downloaded);
        if (!ReferenceEquals(listed, p.Folder)) folder = source.Display(listed = p.Folder);
        // Після останнього файлу каталогу питати рано: далі може нічого й не бути.
        if (!next || p.Downloaded < budget) return;
        overBudget(p.Downloaded);
        ct.ThrowIfCancellationRequested();
        budget = p.Downloaded + step;
    }

    void Skip(SearchSkip skip)
    {
        Interlocked.Increment(ref skipped);
        lock (skips)
            if (skips.Count < MaxSkips) skips.Add(new(ExactPath.Plain(source.Display(skip.Path)), Reason(skip)));
    }

    string Reason(SearchSkip skip) => skip.Reason switch
    {
        SearchSkipReason.TooLarge => $"більший за {query.MaxContentBytes >> 20} МБ",
        SearchSkipReason.Link => "посилання — не обходиться",
        SearchSkipReason.TooDeep => "надто глибока вкладеність",
        SearchSkipReason.NoAccess => "немає доступу",
        _ => "не вдалося прочитати: " + ExactPath.PlainMessage(skip.Details ?? ""),
    };
}
