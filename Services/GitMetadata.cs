using ByteCommander.Core.Git;

namespace ByteCommander.Services;

/// <summary>
/// Відбиток службових файлів git, за яким видно коміт, перемикання гілки, push чи fetch, зроблені деінде, а також
/// зміни правил ігнорування над перегляданим каталогом (під ним їх бачить спостерігач за деревом).
/// Читаються лише відмітки часу й розміри: спостерігач за каталогом тримав би в ньому відкритий дескриптор
/// і заважав би перейменувати теку репозиторію.
/// </summary>
static class GitMetadata
{
    /// <param name="directory">Переглядуваний каталог, для якого отримано <paramref name="repo"/>.</param>
    public static long Stamp(GitRepoStatus repo, string directory)
    {
        var (gitDirectory, commonDirectory) = (repo.GitDirectory, repo.CommonDirectory);
        var hash = new HashCode();
        Add(ref hash, Path.Combine(commonDirectory, "info", "exclude"));
        // .gitignore від каталогу до кореня робочого дерева: глибину задає префікс.
        var level = new DirectoryInfo(directory);
        for (int depth = repo.Prefix.Count(c => c == '/'); level != null && depth >= 0; depth--, level = level.Parent)
            Add(ref hash, Path.Combine(level.FullName, ".gitignore"));
        Add(ref hash, Path.Combine(gitDirectory, "index"));
        Add(ref hash, Path.Combine(gitDirectory, "HEAD"));
        Add(ref hash, Path.Combine(commonDirectory, "packed-refs"));
        Add(ref hash, Path.Combine(commonDirectory, "config"));
        foreach (var folder in new[] { "refs", "reftable" })
        {
            var refs = new DirectoryInfo(Path.Combine(commonDirectory, folder));
            if (!refs.Exists) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };
            foreach (var file in refs.EnumerateFiles("*", options)) Add(ref hash, file);
        }
        return hash.ToHashCode();
    }

    static void Add(ref HashCode hash, string path) => Add(ref hash, new FileInfo(path));

    static void Add(ref HashCode hash, FileInfo file)
    {
        if (!file.Exists) return;
        hash.Add(file.FullName, StringComparer.OrdinalIgnoreCase);
        hash.Add(file.LastWriteTimeUtc.Ticks);
        hash.Add(file.Length);
    }
}
