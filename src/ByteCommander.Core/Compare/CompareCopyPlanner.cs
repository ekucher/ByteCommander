namespace ByteCommander.Core.Compare;

/// <summary>
/// Вузол порівняння каталогів з погляду напрямку копіювання. OnSource — існує на стороні-джерелі;
/// Differs — статус не «однакові» і не «не порівнювані» (істинне й для вузлів, відсутніх на джерелі,
/// — такі відсікає OnSource); TargetNewer — файл на цілі новіший за джерело (для каталогу ігнорується);
/// Incomplete — каталог не вдалося прочитати, дерево Children неповне; для файлу — не вдалося порівняти.
/// </summary>
public sealed record CompareNode(
    string RelativePath,
    bool IsDirectory,
    bool OnSource,
    bool Differs,
    bool TargetNewer,
    IReadOnlyList<CompareNode> Children,
    bool Incomplete = false)
{
    /// <summary>Існує й на стороні-цілі. Потрібне лише для <see cref="CompareCopyPlanner.PlanFiles"/>.</summary>
    public bool OnTarget { get; init; }
    /// <summary>
    /// Каталог-посилання (порівняння в нього не заходить) або файл, який хоч з одного боку є посиланням: його розмір і час —
    /// самого посилання, а не вмісту, тож що новіше, невідомо, а обидва боки можуть бути тим самим файлом.
    /// </summary>
    public bool IsLink { get; init; }
}

/// <summary>Відносні джерела, що копіюються в один відносний каталог призначення.</summary>
public sealed record CopyGroup(string RelativeDir, IReadOnlyList<string> RelativeSources);

/// <summary>
/// Групи копіювання; відносні шляхи файлів, де ціль новіша (їх буде перезаписано старішими);
/// відносні шляхи каталогів з неповним деревом, для яких «новіше на цілі» невідоме.
/// </summary>
public sealed record CopyPlan(
    IReadOnlyList<CopyGroup> Groups,
    IReadOnlyList<string> NewerOnTarget,
    IReadOnlyList<string> UnverifiedOnTarget);

/// <summary>Що саме буде скопійовано: окремі файли, а каталоги — лише ті, яких на цілі немає зовсім. Усі шляхи відносні.</summary>
public sealed class FileCopyPlan
{
    public required IReadOnlyList<CopyGroup> Groups { get; init; }
    /// <summary>Файли, яких на цілі немає, разом із вмістом нових каталогів.</summary>
    public required int NewFiles { get; init; }
    /// <summary>Каталоги, що копіюються цілком, бо на цілі їх немає.</summary>
    public required int NewFolders { get; init; }
    /// <summary>Наявні на цілі файли, які буде замінено.</summary>
    public required IReadOnlyList<string> Replaced { get; init; }
    /// <summary>Файли, новіші на цілі; серед <see cref="Replaced"/> вони є, лише якщо це дозволено.</summary>
    public required IReadOnlyList<string> NewerOnTarget { get; init; }
    /// <summary>Не копіюються: не вдалося прочитати чи порівняти, або це посилання всередині каталогу.</summary>
    public required IReadOnlyList<string> Skipped { get; init; }
}

/// <summary>
/// Планує копіювання з вибраних рядків порівняння каталогів. Лише планує: рішення, що робити з файлами,
/// новішими на цілі, приймає виклик.
/// </summary>
public static class CompareCopyPlanner
{
    public static CopyPlan Plan(IReadOnlyList<CompareNode> selected)
    {
        // Лише те, що є з боку-джерела й відрізняється; якщо вибрано і каталог, і щось усередині — досить каталогу.
        var picked = selected
            .Where(n => n.OnSource && n.Differs)
            .Where(n => !selected.Any(p => !ReferenceEquals(p, n) && p.IsDirectory
                && n.RelativePath.StartsWith(p.RelativePath + "\\", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var groups = picked
            .GroupBy(n => ParentDir(n.RelativePath))
            .Select(g => new CopyGroup(g.Key, g.Select(n => n.RelativePath).ToList()))
            .ToList();

        var newer = new List<string>();
        var unverified = new List<string>();
        foreach (var n in picked) Collect(n, newer, unverified);
        return new CopyPlan(groups, newer, unverified);
    }

    /// <summary>
    /// Як <see cref="Plan"/>, але з вибраного каталогу беруться лише відмінності: однакове не передається, новіше на цілі
    /// замінюється тільки з <paramref name="includeNewerOnTarget"/>, непрочитане не копіюється взагалі.
    /// </summary>
    public static FileCopyPlan PlanFiles(IReadOnlyList<CompareNode> selected, bool includeNewerOnTarget)
    {
        var walk = new FileWalk(includeNewerOnTarget);
        // На сервері «D» і «d» — різні каталоги.
        var folders = selected.Where(n => n.IsDirectory && n.OnSource).Select(n => n.RelativePath).ToHashSet(StringComparer.Ordinal);
        foreach (var node in selected)
            if (!HasSelectedParent(node.RelativePath, folders)) walk.Visit(node, picked: true);
        return walk.Result();
    }

    static bool HasSelectedParent(string relativePath, HashSet<string> folders)
    {
        for (var parent = ParentDir(relativePath); parent.Length > 0; parent = ParentDir(parent))
            if (folders.Contains(parent)) return true;
        return false;
    }

    sealed class FileWalk(bool includeNewer)
    {
        readonly List<string> sources = new(), replaced = new(), newer = new(), skipped = new();
        int newFiles, newFolders;

        /// <param name="picked">Вибрано користувачем, а не знайдено всередині вибраного каталогу.</param>
        public void Visit(CompareNode node, bool picked)
        {
            if (!node.OnSource) return;
            if (node.IsDirectory) VisitFolder(node, picked);
            else if (node.Differs) VisitFile(node);
        }

        void VisitFolder(CompareNode node, bool picked)
        {
            if (node.Incomplete || (node.IsLink && (!picked || node.OnTarget))) skipped.Add(node.RelativePath);
            else if (!node.OnTarget && (node.IsLink || IsComplete(node)))
            {
                // Нового каталогу немає з чим звіряти: цілком він зберігає й порожні підкаталоги, дати та атрибути.
                sources.Add(node.RelativePath);
                newFolders++;
                newFiles += CountFiles(node);
            }
            else
                foreach (var child in node.Children) Visit(child, picked: false);
        }

        void VisitFile(CompareNode node)
        {
            if (node.Incomplete || (node.IsLink && node.OnTarget))
            {
                skipped.Add(node.RelativePath);
                return;
            }
            if (!node.OnTarget) newFiles++;
            else
            {
                if (node.TargetNewer) newer.Add(node.RelativePath);
                if (node.TargetNewer && !includeNewer) return;
                replaced.Add(node.RelativePath);
            }
            sources.Add(node.RelativePath);
        }

        static bool IsComplete(CompareNode folder) =>
            !folder.Incomplete && !folder.Children.Any(c => c.Incomplete || (c.IsDirectory && (c.IsLink || !IsComplete(c))));

        static int CountFiles(CompareNode folder) => folder.Children.Sum(c => c.IsDirectory ? CountFiles(c) : 1);

        public FileCopyPlan Result() => new()
        {
            Groups = sources.GroupBy(ParentDir).Select(g => new CopyGroup(g.Key, g.ToList())).ToList(),
            NewFiles = newFiles,
            NewFolders = newFolders,
            Replaced = replaced,
            NewerOnTarget = newer,
            Skipped = skipped,
        };
    }

    // Відносні шляхи завжди з '\', тож не залежимо від платформи (на відміну від Path.GetDirectoryName).
    static string ParentDir(string relativePath)
    {
        int i = relativePath.LastIndexOf('\\');
        return i < 0 ? "" : relativePath[..i];
    }

    static void Collect(CompareNode node, List<string> newer, List<string> unverified)
    {
        if (!node.IsDirectory && node.TargetNewer) newer.Add(node.RelativePath);
        if (node.IsDirectory && node.Incomplete) unverified.Add(node.RelativePath);
        foreach (var child in node.Children) Collect(child, newer, unverified);
    }
}
