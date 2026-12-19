namespace ByteCommander.Services;

/// <summary>
/// Відбиток службових файлів git, за яким видно коміт, перемикання гілки, push чи fetch, зроблені деінде.
/// Читаються лише відмітки часу й розміри: спостерігач за каталогом тримав би в ньому відкритий дескриптор
/// і заважав би перейменувати теку репозиторію.
/// </summary>
static class GitMetadata
{
    public static long Stamp(string gitDirectory, string commonDirectory)
    {
        var hash = new HashCode();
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
