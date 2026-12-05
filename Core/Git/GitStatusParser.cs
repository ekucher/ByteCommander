namespace ByteCommander.Core.Git;

/// <summary>Розбір виводу <c>git status --porcelain=v2 --branch -z</c> (записи розділені NUL).</summary>
public static class GitStatusParser
{
    public static GitStatus Parse(string output)
    {
        string head = "(unknown)";
        string? oid = null, upstream = null;
        int ahead = 0, behind = 0;
        var entries = new List<GitEntry>();

        var records = output.Split('\0');
        for (int i = 0; i < records.Length; i++)
        {
            var r = records[i];
            if (r.Length < 2) continue;

            if (r[0] == '#')
            {
                ParseHeader(r, ref head, ref oid, ref upstream, ref ahead, ref behind);
                continue;
            }

            switch (r[0])
            {
                case '1': // 1 XY sub mH mI mW hH hI path
                {
                    var f = r.Split(' ', 9);
                    if (f.Length == 9) entries.Add(new GitEntry(f[8], Classify(f[1])));
                    break;
                }
                case '2': // 2 XY sub mH mI mW hH hI Xscore path, далі окремий запис — початкова назва
                {
                    var f = r.Split(' ', 10);
                    if (f.Length == 10) entries.Add(new GitEntry(f[9], GitFileState.Renamed));
                    i++;
                    break;
                }
                case 'u': // u XY sub m1 m2 m3 mW h1 h2 h3 path
                {
                    var f = r.Split(' ', 11);
                    if (f.Length == 11) entries.Add(new GitEntry(f[10], GitFileState.Conflict));
                    break;
                }
                case '?':
                    entries.Add(new GitEntry(r[2..], GitFileState.Untracked));
                    break;
                // '!' (ігноровані) не запитуємо; невідомі записи пропускаємо.
            }
        }
        return new GitStatus(head, oid, upstream, ahead, behind, entries);
    }

    static void ParseHeader(string r, ref string head, ref string? oid, ref string? upstream, ref int ahead, ref int behind)
    {
        if (r.StartsWith("# branch.head ", StringComparison.Ordinal)) head = r["# branch.head ".Length..];
        else if (r.StartsWith("# branch.oid ", StringComparison.Ordinal))
        {
            var v = r["# branch.oid ".Length..];
            oid = v == "(initial)" ? null : v;
        }
        else if (r.StartsWith("# branch.upstream ", StringComparison.Ordinal)) upstream = r["# branch.upstream ".Length..];
        else if (r.StartsWith("# branch.ab ", StringComparison.Ordinal))
        {
            // # branch.ab +<ahead> -<behind>
            var parts = r["# branch.ab ".Length..].Split(' ');
            if (parts.Length == 2 &&
                int.TryParse(parts[0].TrimStart('+'), out var a) &&
                int.TryParse(parts[1].TrimStart('-'), out var b))
            {
                ahead = a;
                behind = b;
            }
        }
    }

    // XY: X — індекс, Y — робоче дерево; «.» — без змін.
    static GitFileState Classify(string xy)
    {
        if (xy.Length < 2) return GitFileState.Modified;
        char x = xy[0], y = xy[1];
        if (x == 'D' || y == 'D') return GitFileState.Deleted;
        if (x == 'A') return GitFileState.Added;
        if (x == 'R' || x == 'C') return GitFileState.Renamed;
        return GitFileState.Modified;
    }
}
