namespace ByteCommander.Core.Compare;

/// <summary>
/// Вузол порівняння каталогів з погляду напрямку копіювання. OnSource — існує на стороні-джерелі;
/// Differs — статус не «однакові» і не «не порівнювані» (істинне й для вузлів, відсутніх на джерелі,
/// — такі відсікає OnSource); TargetNewer — файл на цілі новіший за джерело (для каталогу ігнорується);
/// Incomplete — каталог не вдалося прочитати, дерево Children неповне.
/// </summary>
public sealed record CompareNode(
    string RelativePath,
    bool IsDirectory,
    bool OnSource,
    bool Differs,
    bool TargetNewer,
    IReadOnlyList<CompareNode> Children,
    bool Incomplete = false);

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
