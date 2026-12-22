using ByteCommander.Core.Vfs;
using ByteCommander.Services;

namespace ByteCommander.Compare;

/// <summary>Статус елемента. NotCompared — посилання (junction/symlink), вміст якого не порівнювався, або каталог, що містить такі.</summary>
public enum EntryStatus { Same, Different, LeftOnly, RightOnly, NotCompared }

/// <summary>Лічильник підсумку, до якого належить статус.</summary>
public enum CountBucket { None, Same, Different, LeftOnly, RightOnly, NotCompared }

/// <summary>Як статус показується (позначка, текст) і до якого лічильника входить.</summary>
public sealed record EntryStatusInfo(string Mark, string Text, string DirectoryText, CountBucket Bucket)
{
    static readonly Dictionary<EntryStatus, EntryStatusInfo> Map = new()
    {
        [EntryStatus.Same] = new("=", "Однакові", "Однакові", CountBucket.Same),
        [EntryStatus.Different] = new("≠", "Різні", "Є відмінності всередині", CountBucket.Different),
        [EntryStatus.LeftOnly] = new("◀", "Лише зліва", "Лише зліва", CountBucket.LeftOnly),
        [EntryStatus.RightOnly] = new("▶", "Лише справа", "Лише справа", CountBucket.RightOnly),
        [EntryStatus.NotCompared] = new("↪", LinkText, "Містить посилання, вміст яких не порівнюється", CountBucket.NotCompared),
    };

    public const string LinkText = "Посилання (junction/symlink) — вміст не порівнюється";

    public static EntryStatusInfo Of(EntryStatus s) => Map[s];
}

public sealed record FolderCompareOptions(bool ByContent = false);

/// <summary>Елемент дерева порівняння каталогів: файл або каталог з одного чи обох боків.</summary>
public sealed class FolderEntry
{
    public required string Name { get; init; }
    /// <summary>Шлях відносно коренів порівняння ("" для самого кореня).</summary>
    public required string RelativePath { get; init; }
    public bool IsDirectory { get; init; }
    /// <summary>Хоча б з одного боку це reparse-point (junction/symlink): вміст не обходиться.</summary>
    public bool IsLink { get; internal set; }
    /// <summary>Запис лівого боку; null — там такого немає. Ім’я — своє, регістр може відрізнятися від <see cref="Name"/>.</summary>
    public VfsEntry? Left { get; init; }
    public VfsEntry? Right { get; init; }
    /// <summary>
    /// Повний шлях лівого об’єкта в записі джерела; null — його немає. Складений з імен свого боку, тому, на відміну від
    /// <see cref="RelativePath"/>, веде до нього й тоді, коли регістр імен різний.
    /// </summary>
    public string? LeftPath { get; init; }
    public string? RightPath { get; init; }
    public EntryStatus Status { get; internal set; }
    /// <summary>Обидва файли є, різні, і лівий новіший / правий новіший (з допуском 2 с).</summary>
    public bool LeftNewer { get; internal set; }
    public bool RightNewer { get; internal set; }
    public string? Error { get; internal set; }
    public List<FolderEntry> Children { get; } = new();
}

/// <summary>
/// Рекурсивне порівняння двох каталогів. Швидкий режим — розмір і дата зміни (допуск 2 с, як у FAT/мережевих
/// дисків); режим «за вмістом» — побайтно (дата не враховується). Символьні посилання/з’єднання не обходяться.
/// </summary>
public static class FolderComparer
{
    static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);
    // IgnoreInaccessible приховав би відмову в доступі, і недоступні каталоги виглядали б порожніми та «однаковими».
    static readonly EnumerationOptions ShallowListing = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Корінь сам не порівнюється, тож диск про нього не питаємо.</summary>
    static readonly VfsEntry Root = new("", true, 0, default, false);

    public static FolderEntry Compare(string left, string right, FolderCompareOptions options,
        CancellationToken ct = default, Action<string>? progress = null)
    {
        var root = new FolderEntry
        {
            Name = "",
            RelativePath = "",
            IsDirectory = true,
            Left = Root,
            Right = Root,
            LeftPath = left,
            RightPath = right,
        };
        Fill(root, options, ct, progress);
        return root;
    }

    static void Fill(FolderEntry dir, FolderCompareOptions o, CancellationToken ct, Action<string>? progress)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Invoke(dir.RelativePath);
        var byName = new Dictionary<string, (VfsEntry? l, VfsEntry? r)>(StringComparer.OrdinalIgnoreCase);
        bool nested = dir.RelativePath.Length > 0;   // корінь, вибраний користувачем, обходимо навіть якщо це посилання

        IReadOnlyList<VfsEntry> List(VfsEntry? side, string? path)
        {
            if (side == null || (nested && IsLink(side))) return [];
            try
            {
                return new DirectoryInfo(ExactPath.Exact(path!)).EnumerateFileSystemInfos("*", ShallowListing).Select(Describe).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                dir.Error = dir.Error == null ? ex.Message : dir.Error + "; " + ex.Message;
                return [];
            }
        }

        var leftItems = List(dir.Left, dir.LeftPath);
        var rightItems = List(dir.Right, dir.RightPath);
        // Якщо один бік прочитати не вдалося, вміст другого виглядав би як «лише там» — не показуємо жодного.
        if (dir.Error == null)
        {
            foreach (var e in leftItems) byName[e.Name] = (e, null);
            foreach (var e in rightItems)
                byName[e.Name] = byName.TryGetValue(e.Name, out var x) ? (x.l, e) : (null, e);
        }

        foreach (var (name, (l, r)) in byName)
        {
            // Файл з одного боку і каталог з іншого — це різні об’єкти: показуємо обидва окремо.
            if (l != null && r != null && l.IsDirectory != r.IsDirectory)
            {
                dir.Children.Add(CreateEntry(name, dir, l, null, o, ct, progress));
                dir.Children.Add(CreateEntry(name, dir, null, r, o, ct, progress));
                continue;
            }
            dir.Children.Add(CreateEntry(name, dir, l, r, o, ct, progress));
        }

        dir.Children.Sort((x, y) => x.IsDirectory != y.IsDirectory
            ? (x.IsDirectory ? -1 : 1)
            : NativeMethods.StrCmpLogicalW(x.Name, y.Name));

        if (dir.Left != null && dir.Right != null)
            dir.Status = dir.Error != null || dir.Children.Any(c => c.Status is EntryStatus.Different or EntryStatus.LeftOnly or EntryStatus.RightOnly)
                ? EntryStatus.Different
                : dir.Children.Any(c => c.Status == EntryStatus.NotCompared) ? EntryStatus.NotCompared : EntryStatus.Same;
    }

    static FolderEntry CreateEntry(string name, FolderEntry parent, VfsEntry? l, VfsEntry? r,
        FolderCompareOptions o, CancellationToken ct, Action<string>? progress)
    {
        bool isDir = (l ?? r)!.IsDirectory;
        var e = new FolderEntry
        {
            Name = name,
            RelativePath = parent.RelativePath.Length == 0 ? name : Path.Combine(parent.RelativePath, name),
            IsDirectory = isDir,
            Left = l,
            Right = r,
            LeftPath = l == null ? null : Path.Join(parent.LeftPath, l.Name),
            RightPath = r == null ? null : Path.Join(parent.RightPath, r.Name),
            Status = l == null ? EntryStatus.RightOnly : r == null ? EntryStatus.LeftOnly : EntryStatus.Same,
        };
        if (isDir)
        {
            e.IsLink = l != null && IsLink(l) || r != null && IsLink(r);
            if (e.IsLink && l != null && r != null) e.Status = EntryStatus.NotCompared;   // вміст посилань не порівнюємо
            else Fill(e, o, ct, progress);
        }
        else if (l != null && r != null) CompareFiles(e, l, r, o, ct);
        return e;
    }

    static void CompareFiles(FolderEntry e, VfsEntry l, VfsEntry r, FolderCompareOptions o, CancellationToken ct)
    {
        var dt = l.ModifiedUtc - r.ModifiedUtc;
        bool sameTime = dt.Duration() <= TimeTolerance;
        bool same;
        try
        {
            same = l.Size == r.Size && (o.ByContent ? SharedFile.FilesEqual(ExactPath.Exact(e.LeftPath!), ExactPath.Exact(e.RightPath!), ct) : sameTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            e.Error = ex.Message;
            same = false;
        }
        e.Status = same ? EntryStatus.Same : EntryStatus.Different;
        if (!same && !sameTime)
        {
            e.LeftNewer = dt > TimeSpan.Zero;
            e.RightNewer = dt < TimeSpan.Zero;
        }
    }

    static VfsEntry Describe(FileSystemInfo f) =>
        new(f.Name, f is DirectoryInfo, f is FileInfo file ? file.Length : 0, f.LastWriteTimeUtc, f.Attributes.HasFlag(FileAttributes.ReparsePoint)) { Attributes = f.Attributes };

    /// <summary>
    /// Каталог, у який порівняння не заходить: будь-яка точка повторного аналізу, а не лише посилання. У серверів атрибутів
    /// немає, там вирішує <see cref="VfsEntry.IsLink"/>.
    /// </summary>
    static bool IsLink(VfsEntry folder) => folder.IsLink || folder.Attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>Скільки елементів якого статусу (без каталогів, що лише містять відмінності).</summary>
    public static (int same, int different, int leftOnly, int rightOnly, int notCompared) Count(FolderEntry root)
    {
        var n = new int[Enum.GetValues<CountBucket>().Length];
        void Walk(FolderEntry e)
        {
            foreach (var c in e.Children)
            {
                var info = EntryStatusInfo.Of(c.Status);
                // Каталог рахується сам лише якщо його вміст не розкривається (лише з одного боку або посилання).
                bool leaf = !c.IsDirectory || c.IsLink || c.Status is EntryStatus.LeftOnly or EntryStatus.RightOnly;
                if (leaf && info.Bucket != CountBucket.None) n[(int)info.Bucket]++;
                if (c.IsDirectory && !c.IsLink && c.Status is not (EntryStatus.LeftOnly or EntryStatus.RightOnly)) Walk(c);
            }
        }
        Walk(root);
        return (n[(int)CountBucket.Same], n[(int)CountBucket.Different], n[(int)CountBucket.LeftOnly],
            n[(int)CountBucket.RightOnly], n[(int)CountBucket.NotCompared]);
    }
}
