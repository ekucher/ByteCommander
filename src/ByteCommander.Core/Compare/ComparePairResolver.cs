namespace ByteCommander.Core.Compare;

/// <summary>Елемент панелі, потрібний для вибору пари порівняння.</summary>
public sealed record PanelEntry(string Name, string FullPath, bool IsDirectory, bool IsParent);

/// <summary>Знімок панелі: поточний каталог, виділені (або поточний) елементи й елемент під курсором.</summary>
public sealed record PanelSnapshot(string CurrentPath, IReadOnlyList<PanelEntry> Targets, PanelEntry? Current);

/// <summary>Що відкрити за командою «Порівняти»: пара файлів, пара каталогів або спитати користувача про другий файл.</summary>
public abstract record CompareRequest
{
    private CompareRequest() { }

    /// <summary>Два файли; <paramref name="Left"/> — лівий, <paramref name="Right"/> — правий.</summary>
    public sealed record Files(string Left, string Right) : CompareRequest;

    /// <summary>Два каталоги в порядку «лівий, правий».</summary>
    public sealed record Folders(string Left, string Right) : CompareRequest;

    /// <summary>
    /// Пару підібрати не вдалося: спитати шлях другого файлу (підказка — <paramref name="Suggested"/>).
    /// Після відповіді пару складає <see cref="Complete"/>.
    /// </summary>
    public sealed record AskFile(string Suggested, string CurrentFile, bool ActiveIsLeft) : CompareRequest
    {
        /// <summary>Пара з файлу під курсором і введеного користувачем; файл активної панелі — зі свого боку.</summary>
        public Files Complete(string otherFile) =>
            ActiveIsLeft ? new Files(CurrentFile, otherFile) : new Files(otherFile, CurrentFile);
    }
}

/// <summary>
/// Вибір пари для порівняння: два виділені файли в активній панелі — вони; інакше файл під курсором і файл
/// з тим самим ім’ям в іншій панелі (або файл під курсором там); каталог під курсором — порівняння каталогів;
/// без елемента під курсором — каталоги обох панелей. Лівий завжди з лівої панелі.
/// </summary>
public static class ComparePairResolver
{
    public static CompareRequest Resolve(PanelSnapshot active, PanelSnapshot other, bool activeIsLeft,
        Func<string, bool> fileExists, Func<string, bool> dirExists)
    {
        // Два цілі — лише файли: порядок як у виділенні; каталог серед двох цілей ламає умову.
        var files = active.Targets.Where(t => !t.IsDirectory).ToList();
        if (active.Targets.Count == 2 && files.Count == 2)
            return new CompareRequest.Files(files[0].FullPath, files[1].FullPath);

        if (active.Current is not { IsParent: false } cur)
            return activeIsLeft
                ? new CompareRequest.Folders(active.CurrentPath, other.CurrentPath)
                : new CompareRequest.Folders(other.CurrentPath, active.CurrentPath);

        string sameName = Path.Combine(other.CurrentPath, cur.Name);
        if (cur.IsDirectory)
        {
            var otherDir = dirExists(sameName) ? sameName : other.CurrentPath;
            return activeIsLeft
                ? new CompareRequest.Folders(cur.FullPath, otherDir)
                : new CompareRequest.Folders(otherDir, cur.FullPath);
        }

        string? otherFile = fileExists(sameName) ? sameName
            : other.Current is { IsDirectory: false, IsParent: false } oi ? oi.FullPath : null;
        if (otherFile == null) return new CompareRequest.AskFile(sameName, cur.FullPath, activeIsLeft);
        return activeIsLeft
            ? new CompareRequest.Files(cur.FullPath, otherFile)
            : new CompareRequest.Files(otherFile, cur.FullPath);
    }
}
