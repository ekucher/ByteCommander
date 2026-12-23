using ByteCommander.Core.Common;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Compare;

/// <summary>
/// Копіювання вибраного в порівнянні каталогів: лише відмінності й лише між тими каталогами, які справді порівняно.
/// Перед передаванням кожного файлу, який буде замінено, обидва боки звіряються з тим, що показало порівняння; зміни,
/// зроблені вже під час передавання самого файлу, не помічаються.
/// </summary>
internal sealed class CompareCopy
{
    readonly FileSource source;
    readonly bool toRight;
    readonly IReadOnlyList<CompareNode> nodes;
    /// <summary>Показані порівнянням записи за шляхом цілі.</summary>
    readonly Dictionary<string, FolderEntry> compared = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> changed = new();
    int failures;

    /// <param name="root">Результат порівняння; його корені, а не текст у полях вікна, визначають, звідки й куди копіювати.</param>
    public CompareCopy(FileSource source, FolderEntry root, IEnumerable<FolderEntry> selected, bool toRight)
    {
        (this.source, this.toRight) = (source, toRight);
        (From, To) = toRight ? (root.LeftPath!, root.RightPath!) : (root.RightPath!, root.LeftPath!);
        var entries = selected.ToList();
        nodes = entries.ConvertAll(e => CompareNodeMapper.ToNode(e, toRight));
        foreach (var e in entries) Remember(e);
    }

    public string From { get; }
    public string To { get; }

    /// <summary>Файли, не замінені, бо змінилися після порівняння.</summary>
    public IReadOnlyList<string> Changed => changed;

    public FileCopyPlan Plan(bool includeNewer) => CompareCopyPlanner.PlanFiles(nodes, includeNewer);

    void Remember(FolderEntry e)
    {
        if (!e.IsDirectory && e.Left != null && e.Right != null) compared[ExactPath.Plain(TargetPath(e)!)] = e;
        foreach (var child in e.Children) Remember(child);
    }

    string? TargetPath(FolderEntry e) => toRight ? e.RightPath : e.LeftPath;

    /// <summary>Виконується у фоновому потоці.</summary>
    public void Run(FileCopyPlan plan, FileOperation op, CancellationToken ct)
    {
        try
        {
            foreach (var g in plan.Groups)
            {
                var sources = g.RelativeSources.Select(p => Path.Join(From, p)).ToArray();
                try
                {
                    op.Transfer(sources, ExactPath.AsDirTarget(ExactPath.Exact(Path.Join(To, g.RelativeDir))), move: false, ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Один недоступний каталог не скасовує решти.
                    op.Errors.Add($"{ExactPath.Plain(Path.Join(To, g.RelativeDir))}: {ExactPath.PlainMessage(ex.Message)}");
                }
            }
        }
        finally
        {
            failures = op.Errors.Count;
            foreach (var path in changed) op.Errors.Add($"{path}: змінився чи з’явився після порівняння — пропущено");
        }
    }

    /// <summary>Підсумок для рядка стану.</summary>
    public string Summary(FileCopyPlan plan, OperationOutcome outcome)
    {
        // Рушій рахує й файли, з якими не впорався, тож за помилок числа скопійованих немає.
        var text = outcome.Canceled ? "Копіювання скасовано"
            : failures > 0 ? $"Копіювання завершено з помилками: {failures}"
            : $"Скопійовано: {SizeFormat.Count(outcome.State.DoneFiles - changed.Count, "файл", "файли", "файлів")}";
        int skipped = plan.Skipped.Count + changed.Count, newer = plan.NewerOnTarget.Except(plan.Replaced).Count();
        if (skipped > 0) text += $"  ·  пропущено: {skipped}";
        if (newer > 0) text += $"  ·  новіших не замінено: {newer}";
        return text;
    }

    /// <summary>Рушій питає про кожен наявний файл перед його передаванням, у потоці обходу.</summary>
    public ConflictChoice Confirm(string src, string dst)
    {
        var target = ExactPath.Plain(dst);
        if (compared.TryGetValue(target, out var e) && IsAsCompared(src, toRight ? e.Left! : e.Right!) && IsAsCompared(dst, toRight ? e.Right! : e.Left!))
            return ConflictChoice.Overwrite;
        changed.Add(target);
        return ConflictChoice.Skip;
    }

    bool IsAsCompared(string path, VfsEntry shown)
    {
        try
        {
            return source.StatAsync(path, CancellationToken.None).GetAwaiter().GetResult() is { IsDirectory: false } now
                && now.Size == shown.Size && now.ModifiedUtc == shown.ModifiedUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
