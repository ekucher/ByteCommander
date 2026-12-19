namespace ByteCommander.Core.Git;

public static class GitStatusExtensions
{
    /// <summary>
    /// Стан елементів одного каталогу за іменем. Файл отримує свій стан; каталог із змінами всередині —
    /// <see cref="GitFileState.ContainsChanges"/> (або <see cref="GitFileState.Untracked"/>, якщо весь він некерований).
    /// <paramref name="prefix"/> — шлях каталогу відносно кореня репозиторію («» або «src/app/»).
    /// </summary>
    public static Dictionary<string, GitFileState> ForDirectory(this GitStatus status, string prefix)
    {
        var result = new Dictionary<string, GitFileState>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in status.Entries)
        {
            // Регістр у шляху, який дав користувач, не мусить збігатися з регістром в індексі.
            if (!e.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = e.Path[prefix.Length..];
            if (rest.Length == 0) continue;

            int slash = rest.IndexOf('/');
            if (slash < 0)
            {
                result[rest] = e.State;
                continue;
            }

            var name = rest[..slash];
            bool wholeUntrackedDir = e.State == GitFileState.Untracked && slash == rest.Length - 1;
            var state = wholeUntrackedDir ? GitFileState.Untracked
                : e.State == GitFileState.Conflict ? GitFileState.Conflict
                : GitFileState.ContainsChanges;
            if (!result.TryGetValue(name, out var old) || Rank(state) > Rank(old)) result[name] = state;
        }
        return result;
    }

    /// <summary>
    /// Чи лежить сам каталог (<paramref name="prefix"/>) у цілком невідстежуваному: git називає лише верхній
    /// такий каталог, тож окремих записів для вмісту немає.
    /// </summary>
    public static bool IsInsideUntracked(this GitStatus status, string prefix) =>
        status.Entries.Any(e => e.State == GitFileState.Untracked && e.Path.EndsWith('/')
                                && prefix.StartsWith(e.Path, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Стан показаних у каталозі записів за іменем. Усередині невідстежуваного каталогу git не називає вміст,
    /// тож невідстежуваним є все, крім ігнорованого.
    /// </summary>
    public static IReadOnlyDictionary<string, GitFileState> ForListing(this GitRepoStatus repo, IEnumerable<string> names)
    {
        if (!repo.Status.IsInsideUntracked(repo.Prefix)) return repo.Status.ForDirectory(repo.Prefix);

        var result = new Dictionary<string, GitFileState>(StringComparer.OrdinalIgnoreCase);
        var ignored = repo.Ignored.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ignored.Contains("./")) return result;
        foreach (var name in names)
            if (!ignored.Contains(name) && !ignored.Contains(name + "/"))
                result[name] = GitFileState.Untracked;
        return result;
    }

    static int Rank(GitFileState s) => s switch
    {
        GitFileState.Conflict => 3,
        GitFileState.ContainsChanges => 2,
        GitFileState.Untracked => 1,
        _ => 0,
    };
}
