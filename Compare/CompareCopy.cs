using ByteCommander.Core.Common;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Compare;

/// <summary>
/// Копіювання вибраного в порівнянні каталогів: лише відмінності й лише між тими каталогами, які справді порівняно.
/// Перед передаванням кожного файлу, який буде замінено, обидва боки звіряються з тим, що показало порівняння; зміни,
/// зроблені вже під час передавання самого файлу, не помічаються. Шляхи беруться із записів свого боку, а не складаються
/// з відносних: регістр імен на сервері може бути іншим.
/// </summary>
internal sealed class CompareCopy
{
    readonly FileSources files;
    readonly bool toRight;
    readonly CompareSide from, to;
    readonly IReadOnlyList<CompareNode> nodes;
    /// <summary>Записи, що є на боці-джерелі, за відносним шляхом.</summary>
    readonly Dictionary<string, FolderEntry> sources = new(StringComparer.Ordinal);
    /// <summary>Показані порівнянням записи за шляхом цілі.</summary>
    readonly Dictionary<string, FolderEntry> compared = new(StringComparer.Ordinal);
    /// <summary>Записи, до яких від кореня ведуть лише придатні імена.</summary>
    readonly HashSet<FolderEntry> reachable = new(ReferenceEqualityComparer.Instance);
    readonly List<(string Path, string Why)> changed = new();
    CancellationToken cancel;
    /// <summary>Файл, яким сервер показує його зараз; є лише під час <see cref="Run"/>.</summary>
    Func<VfsPath, VfsEntry?>? serverNow;
    int failures;
    bool interrupted;

    /// <param name="root">Результат порівняння; його корені, а не текст у полях вікна, визначають, звідки й куди копіювати.</param>
    /// <param name="leftServer">Сервер лівого боку; null — цей комп’ютер.</param>
    public CompareCopy(FileSources files, FolderEntry root, IEnumerable<FolderEntry> selected, bool toRight, VfsPath? leftServer = null, VfsPath? rightServer = null)
    {
        (this.files, this.toRight) = (files, toRight);
        var left = new CompareSide(leftServer, root.LeftPath!, "");
        var right = new CompareSide(rightServer, root.RightPath!, "");
        (from, to) = toRight ? (left, right) : (right, left);
        Remember(root);
        var picked = selected.ToHashSet<FolderEntry>(ReferenceEqualityComparer.Instance);
        nodes = picked.Select(ToNode).ToList();

        CompareNode ToNode(FolderEntry e)
        {
            var node = CompareNodeMapper.ToNode(e, toRight, WithServer, from.Server != null, picked);
            return reachable.Contains(e) ? node : node with { Incomplete = true };
        }
    }

    public bool WithServer => from.Server != null || to.Server != null;
    public string From => ExactPath.Plain(from.Full(from.Path));
    public string To => ExactPath.Plain(to.Full(to.Path));

    /// <summary>Файли, не замінені, бо змінилися після порівняння.</summary>
    public IReadOnlyList<string> Changed => changed.ConvertAll(c => c.Path);

    public FileCopyPlan Plan(bool includeNewer) => CompareCopyPlanner.PlanFiles(nodes, includeNewer);

    /// <summary>
    /// Скільки файлів буде замінено, хоча через ненадійний час не видно, чи не новіші вони на цілі.
    /// </summary>
    public int CountUnknownAge(FileCopyPlan plan) => plan.Replaced.Count(p => sources[p] is { LeftNewer: false, RightNewer: false } e
        && (!IsKnown(e.Left!.ModifiedUtc) || !IsKnown(e.Right!.ModifiedUtc)
            || (e.Left.ModifiedUtc - e.Right.ModifiedUtc).Duration() > TimeSpan.FromSeconds(2)));

    static bool IsKnown(DateTime utc) => utc.Year >= 1980;

    void Remember(FolderEntry dir)
    {
        foreach (var e in dir.Children)
        {
            // Ім’я сервера з «\» дало б чужий відносний шлях; такі рядки не копіюються.
            if (from.Server != null && Source(e) is { } own && !FileOperation.IsLocalName(own.Name)) continue;
            reachable.Add(e);
            if (Source(e) != null) sources.TryAdd(e.RelativePath, e);
            if (!e.IsDirectory && e.Left != null && e.Right != null) compared[Key(to.Full(TargetPath(e)!))] = e;
            Remember(e);
        }
    }

    /// <summary>Рушій називає шляхи по-своєму: без префікса й, на диску, без огляду на регістр.</summary>
    static string Key(string path) => VfsPath.IsRemote(path) ? path : ExactPath.Plain(path).ToUpperInvariant();

    VfsEntry? Source(FolderEntry e) => toRight ? e.Left : e.Right;
    VfsEntry? Target(FolderEntry e) => toRight ? e.Right : e.Left;
    string? SourcePath(FolderEntry e) => toRight ? e.LeftPath : e.RightPath;
    string? TargetPath(FolderEntry e) => toRight ? e.RightPath : e.LeftPath;

    /// <summary>Каталог цілі: наявний — під власним іменем, новий — під іменем джерела.</summary>
    string TargetFolder(string relative)
    {
        if (relative.Length == 0) return to.Path;
        var e = sources[relative];
        if (TargetPath(e) is { } existing) return existing;
        int slash = relative.LastIndexOf('\\');
        var parent = TargetFolder(slash < 0 ? "" : relative[..slash]);
        return to.Server == null ? Path.Join(parent, Source(e)!.Name) : parent.TrimEnd('/') + "/" + Source(e)!.Name;
    }

    /// <summary>Виконується у фоновому потоці.</summary>
    public void Run(FileCopyPlan plan, FileOperation op, CancellationToken ct)
    {
        (interrupted, cancel) = (true, ct);
        try
        {
            var address = plan.Replaced.Count > 0 ? from.Server ?? to.Server : null;
            using var check = address == null ? null : new ServerCheck(files.Server(address, maxFileSize: 0), ct);
            check?.Read(address!.Path);
            serverNow = check == null ? null : check.Now;
            foreach (var g in plan.Groups)
            {
                var folder = TargetFolder(g.RelativeDir);
                var renamed = g.RelativeSources.Where(HasOtherName).ToList();
                Transfer(g.RelativeSources.Except(renamed).ToList(), ExactPath.AsDirTarget(to.Full(folder)), op, ct);
                // Інакше на сервері поруч з’явився б другий файл, що відрізняється лише регістром.
                foreach (var one in renamed) Transfer([one], to.Full(TargetPath(sources[one])!), op, ct);
            }
            interrupted = false;
        }
        finally
        {
            serverNow = null;
            failures = op.Errors.Count;
            foreach (var (path, why) in changed) op.Errors.Add($"{path}: {why} — пропущено");
        }
    }

    bool HasOtherName(string relative) => WithServer && sources[relative] is var e && Target(e) is { } target && target.Name != Source(e)!.Name;

    void Transfer(IReadOnlyList<string> relative, string target, FileOperation op, CancellationToken ct)
    {
        if (relative.Count == 0) return;
        var paths = relative.Select(p => from.Full(SourcePath(sources[p])!)).ToList();
        try
        {
            if (WithServer) op.TransferRemote(files.Connections, paths, target, move: false, ct);
            else op.Transfer(paths, target, move: false, ct);
        }
        // Втрата сервера стосується всього, що лишилося.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && ex.InnerException is not RemoteLostException)
        {
            // Один недоступний каталог не скасовує решти.
            op.Errors.Add($"{ExactPath.Plain(target)}: {ExactPath.PlainMessage(ex.Message)}");
        }
    }

    /// <summary>Підсумок для рядка стану.</summary>
    public string Summary(FileCopyPlan plan, OperationOutcome outcome)
    {
        // Рушій рахує й файли, з якими не впорався, тож за помилок числа скопійованих немає.
        var text = outcome.Canceled ? "Копіювання скасовано"
            : interrupted ? "Копіювання перервано"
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
        var why = "змінився чи з’явився після порівняння";
        try
        {
            if (compared.TryGetValue(Key(dst), out var e) && Key(src) == Key(from.Full(SourcePath(e)!))
                && IsAsCompared(src, Source(e)!) && IsAsCompared(dst, Target(e)!))
                return ConflictChoice.Overwrite;
        }
        catch (Exception ex) when (ex is IOException and not ConnectionLostException or UnauthorizedAccessException)
        {
            why = "не вдалося звірити перед заміною: " + ExactPath.PlainMessage(ex.Message);
        }
        changed.Add((ExactPath.Plain(dst), why));
        return ConflictChoice.Skip;
    }

    /// <exception cref="ConnectionLostException">Сервер не відповідає: це не зміна файлу, і рушій запише справжню причину.</exception>
    bool IsAsCompared(string path, VfsEntry shown)
    {
        var now = VfsPath.IsRemote(path) ? serverNow!(VfsPath.Parse(path)) : files.Local.StatAsync(path, cancel).GetAwaiter().GetResult();
        return now is { IsDirectory: false } && now.Size == shown.Size && now.ModifiedUtc == shown.ModifiedUtc;
    }
}
