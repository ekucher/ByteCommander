using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Compare;

/// <param name="Conflict">Є кілька імен, що відрізняються лише регістром, і чия це пара — невідомо; заповнено лише один бік.</param>
readonly record struct NamePair(VfsEntry? Left, VfsEntry? Right, bool Conflict);

/// <summary>
/// Пари записів двох каталогів: спершу точний збіг імен, далі — без урахування регістру, якщо він єдиний. Регістр
/// розрізняють сервери й окремі каталоги Windows, тож правило однакове для всіх джерел.
/// </summary>
static class NamePairs
{
    public static List<NamePair> Of(IReadOnlyList<VfsEntry> left, IReadOnlyList<VfsEntry> right)
    {
        var groups = new Dictionary<string, (List<VfsEntry> left, List<VfsEntry> right)>(StringComparer.OrdinalIgnoreCase);
        (List<VfsEntry> left, List<VfsEntry> right) Group(string name)
        {
            if (!groups.TryGetValue(name, out var group)) groups[name] = group = (new(1), new(1));
            return group;
        }
        foreach (var e in left) Group(e.Name).left.Add(e);
        foreach (var e in right) Group(e.Name).right.Add(e);

        var pairs = new List<NamePair>(groups.Count);
        foreach (var (ls, rs) in groups.Values)
        {
            if (ls.Count <= 1 && rs.Count <= 1)
            {
                pairs.Add(new(ls.FirstOrDefault(), rs.FirstOrDefault(), false));
                continue;
            }
            foreach (var l in ls)
            {
                int exact = rs.FindIndex(r => r.Name == l.Name);
                pairs.Add(new(l, exact < 0 ? null : rs[exact], Conflict: exact < 0));
                if (exact >= 0) rs.RemoveAt(exact);
            }
            pairs.AddRange(rs.Select(r => new NamePair(null, r, true)));
        }
        return pairs;
    }
}
