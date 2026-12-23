using System.Runtime.CompilerServices;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Compare;

/// <summary>
/// Статус елемента. NotCompared — посилання (junction/symlink), вміст якого не порівнювався, або каталог, що містить такі.
/// Uncertain — розмір однаковий, але час ненадійний, тож невідомо, чи файли однакові. NameConflict — поруч є ім’я, що
/// відрізняється лише регістром, і пари не визначити; вміст такого каталогу не читається.
/// </summary>
public enum EntryStatus { Same, Different, LeftOnly, RightOnly, NotCompared, Uncertain, NameConflict }

/// <summary>Лічильник підсумку, до якого належить статус.</summary>
public enum CountBucket { None, Same, Different, LeftOnly, RightOnly, NotCompared, Uncertain, NameConflict }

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
        [EntryStatus.Uncertain] = new("≈", "Розмір однаковий, час ненадійний", "Є файли з ненадійним часом", CountBucket.Uncertain),
        [EntryStatus.NameConflict] = new("⚠", CaseText, CaseText, CountBucket.NameConflict),
    };

    public const string LinkText = "Посилання (junction/symlink) — вміст не порівнюється";

    const string CaseText = "Імена відрізняються лише регістром — на цьому комп’ютері це одне ім’я";

    public static EntryStatusInfo Of(EntryStatus s) => Map[s];
}

public sealed record FolderCompareOptions(bool ByContent = false)
{
    /// <summary>
    /// Питає, чи читати із сервера стільки файлів (перше число) і байтів (друге); лише коли їх понад 1 ГБ. Відмова лишає
    /// решту порівняною за розміром і датою. Викликається в потоці порівняння. null — читати без запиту.
    /// </summary>
    public Func<int, long, bool>? ConfirmRead { get; init; }
}

/// <param name="Folder">Відносний шлях каталогу, який зараз читається.</param>
/// <param name="Compared">Скільки елементів уже в дереві.</param>
/// <param name="Read">Скільки байтів вмісту отримано із сервера.</param>
public readonly record struct FolderCompareProgress(string Folder, int Compared, long Read = 0);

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
/// Із сервером: ненадійний час не робить файли різними (<see cref="EntryStatus.Uncertain"/>), файли-посилання не
/// порівнюються, глибина й кількість обмежені; вміст звіряється вже в готовому дереві — сумою, порахованою на сервері, або
/// завантаженням без запису на диск. Відмова щодо одного каталогу записується в нього, а
/// <see cref="ConnectionLostException"/> зупиняє все порівняння: недочитане дерево не можна видати за результат.
/// </summary>
public static class FolderComparer
{
    /// <summary>Корінь сам не порівнюється, тож джерело про нього не питаємо.</summary>
    static readonly VfsEntry Root = new("", true, 0, default, false);

    /// <param name="leftRoot">Повний шлях у записі джерела <paramref name="left"/>; обходиться, навіть якщо це посилання.</param>
    /// <param name="rightRoot">Так само для <paramref name="right"/>.</param>
    /// <param name="naturalOrder">Порядок імен у каталозі («2» перед «10»).</param>
    /// <param name="progress">Викликається перед читанням кожного каталогу; потік довільний.</param>
    /// <exception cref="ConnectionLostException">Сервер більше не відповідає.</exception>
    /// <exception cref="IOException">Забагато елементів у порівнянні із сервером.</exception>
    public static async Task<FolderEntry> CompareAsync(FileSource left, string leftRoot, FileSource right, string rightRoot,
        FolderCompareOptions options, IComparer<string> naturalOrder, Action<FolderCompareProgress>? progress, CancellationToken ct)
    {
        var root = new FolderEntry
        {
            Name = "",
            RelativePath = "",
            IsDirectory = true,
            Left = Root,
            Right = Root,
            LeftPath = leftRoot,
            RightPath = rightRoot,
        };
        bool remote = left.IsRemote || right.IsRemote;
        // Скільки доведеться завантажити, видно лише з готового дерева.
        var walk = new Walk(left, right, remote ? options with { ByContent = false } : options, naturalOrder, progress, ct);
        await walk.FillAsync(root, 0).ConfigureAwait(false);
        if (remote && options.ByContent)
            await new RemoteContentPass(left, right, options.ConfirmRead, r => progress?.Invoke(r with { Compared = walk.Compared }), ct).RunAsync(root).ConfigureAwait(false);
        return root;
    }

    /// <summary>Один прохід. Звернення до джерел — по черзі, як того вимагає з’єднання із сервером.</summary>
    sealed class Walk(FileSource left, FileSource right, FolderCompareOptions options, IComparer<string> naturalOrder,
        Action<FolderCompareProgress>? progress, CancellationToken ct)
    {
        const int Chunk = 1 << 20;
        /// <summary>WebDAV посилань не показує, тож зациклений каталог спиняє лише глибина.</summary>
        const int MaxDepth = 64;
        const int MaxEntries = 500_000;
        static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);

        // Одні на весь прохід: окрема пара на кожен файл — це 2 МБ сміття навіть для кількох байтів.
        byte[]? leftBuffer, rightBuffer;

        readonly bool remote = left.IsRemote || right.IsRemote;
        int compared;

        public int Compared => compared;

        public async Task FillAsync(FolderEntry dir, int depth)
        {
            ct.ThrowIfCancellationRequested();
            RuntimeHelpers.EnsureSufficientExecutionStack(); // надто глибоке дерево — помилка порівняння, а не падіння програми
            progress?.Invoke(new(dir.RelativePath, compared));

            var leftItems = await ListAsync(dir, left, dir.Left, dir.LeftPath).ConfigureAwait(false);
            var rightItems = await ListAsync(dir, right, dir.Right, dir.RightPath).ConfigureAwait(false);
            // Якщо один бік прочитати не вдалося, вміст другого виглядав би як «лише там» — не показуємо жодного.
            var pairs = dir.Error == null ? NamePairs.Of(leftItems, rightItems) : [];
            compared += pairs.Count;
            if (remote && compared > MaxEntries)
                throw new IOException("Забагато елементів (понад 500 000) — порівняйте підкаталоги окремо.");

            foreach (var pair in pairs)
            {
                // Файл з одного боку і каталог з іншого — це різні об’єкти: показуємо обидва окремо.
                if (pair is { Left: { } l, Right: { } r } && l.IsDirectory != r.IsDirectory)
                {
                    dir.Children.Add(await CreateEntryAsync(dir, new(l, null, false), depth).ConfigureAwait(false));
                    dir.Children.Add(await CreateEntryAsync(dir, new(null, r, false), depth).ConfigureAwait(false));
                    continue;
                }
                dir.Children.Add(await CreateEntryAsync(dir, pair, depth).ConfigureAwait(false));
            }

            dir.Children.Sort((x, y) => x.IsDirectory != y.IsDirectory
                ? (x.IsDirectory ? -1 : 1)
                : naturalOrder.Compare(x.Name, y.Name));

            if (dir.Left != null && dir.Right != null) dir.Status = StatusOf(dir);
        }

        /// <summary>Вміст одного боку. Відмова записується в <paramref name="dir"/>: порожній перелік сам по собі означав би порожній каталог.</summary>
        async Task<IReadOnlyList<VfsEntry>> ListAsync(FolderEntry dir, FileSource source, VfsEntry? side, string? path)
        {
            bool nested = dir.RelativePath.Length > 0;   // корінь, вибраний користувачем, обходимо навіть якщо це посилання
            if (side == null || path == null || (nested && IsLink(side))) return [];
            try
            {
                return await source.ListAsync(path, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException and not ConnectionLostException or UnauthorizedAccessException)
            {
                dir.Error = dir.Error == null ? ex.Message : dir.Error + "; " + ex.Message;
                return [];
            }
        }

        async Task<FolderEntry> CreateEntryAsync(FolderEntry parent, NamePair pair, int depth)
        {
            var (l, r, conflict) = pair;
            bool isDir = (l ?? r)!.IsDirectory;
            var name = (l ?? r)!.Name;
            var e = new FolderEntry
            {
                Name = name,
                // Завжди «\», а не роздільник системи: на це спирається CompareCopyPlanner.
                RelativePath = parent.RelativePath.Length == 0 ? name : parent.RelativePath + "\\" + name,
                IsDirectory = isDir,
                Left = l,
                Right = r,
                LeftPath = l == null ? null : left.Combine(parent.LeftPath!, l.Name),
                RightPath = r == null ? null : right.Combine(parent.RightPath!, r.Name),
                Status = conflict ? EntryStatus.NameConflict : l == null ? EntryStatus.RightOnly : r == null ? EntryStatus.LeftOnly : EntryStatus.Same,
            };
            if (isDir)
            {
                e.IsLink = l != null && IsLink(l) || r != null && IsLink(r);
                if (e.IsLink && l != null && r != null) e.Status = EntryStatus.NotCompared;   // вміст посилань не порівнюємо
                else if (conflict) return e;   // чий це вміст на цьому комп’ютері, однаково не визначити
                else if (remote && depth >= MaxDepth)
                {
                    e.Error = "надто глибоко";
                    if (l != null && r != null) e.Status = EntryStatus.Different;
                }
                else await FillAsync(e, depth + 1).ConfigureAwait(false);
            }
            else if (l != null && r != null) await CompareFilesAsync(e, l, r).ConfigureAwait(false);
            return e;
        }

        async Task CompareFilesAsync(FolderEntry e, VfsEntry l, VfsEntry r)
        {
            // Розмір посилання — то його власний, то цілі, залежно від джерела: ні «однакові», ні «різні» з нього не випливає.
            if (remote && (l.IsLink || r.IsLink))
            {
                e.Status = EntryStatus.NotCompared;
                return;
            }
            var dt = l.ModifiedUtc - r.ModifiedUtc;
            // Невідомий час нічому не дорівнює, навіть іншому невідомому.
            bool known = !remote || (IsKnown(l.ModifiedUtc) && IsKnown(r.ModifiedUtc));
            bool vague = !known || left.TimeIsApproximate || right.TimeIsApproximate;
            bool sameTime = known && dt.Duration() <= TimeTolerance;
            bool same;
            try
            {
                same = l.Size == r.Size && (options.ByContent ? await SameContentAsync(e.LeftPath!, e.RightPath!).ConfigureAwait(false) : sameTime);
            }
            catch (Exception ex) when (ex is IOException and not ConnectionLostException or UnauthorizedAccessException)
            {
                e.Error = ex.Message;
                same = false;
            }
            e.Status = same ? EntryStatus.Same : EntryStatus.Different;
            if (vague)
            {
                // «Новіший» за таким часом могло б порадити замінити справді новіший файл.
                if (!same && !options.ByContent && l.Size == r.Size) e.Status = EntryStatus.Uncertain;
                return;
            }
            if (!same && !sameTime)
            {
                e.LeftNewer = dt > TimeSpan.Zero;
                e.RightNewer = dt < TimeSpan.Zero;
            }
        }

        /// <summary>FTP і SFTP замість відсутнього часу дають початок відліку.</summary>
        static bool IsKnown(DateTime utc) => utc.Year >= 1980;

        async Task<bool> SameContentAsync(string leftPath, string rightPath)
        {
            var a = await left.OpenReadAsync(leftPath, ct).ConfigureAwait(false);
            await using (a.ConfigureAwait(false))
            {
                var b = await right.OpenReadAsync(rightPath, ct).ConfigureAwait(false);
                await using (b.ConfigureAwait(false))
                {
                    leftBuffer ??= new byte[Chunk];
                    rightBuffer ??= new byte[Chunk];
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int na = await a.ReadAtLeastAsync(leftBuffer, Chunk, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                        int nb = await b.ReadAtLeastAsync(rightBuffer, Chunk, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                        if (!leftBuffer.AsSpan(0, na).SequenceEqual(rightBuffer.AsSpan(0, nb))) return false;
                        if (na == 0) return true;
                    }
                }
            }
        }

        /// <summary>
        /// Каталог, у який порівняння не заходить: будь-яка точка повторного аналізу, а не лише посилання. У серверів атрибутів
        /// немає, там вирішує <see cref="VfsEntry.IsLink"/>.
        /// </summary>
        static bool IsLink(VfsEntry folder) => folder.IsLink || folder.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    /// <summary>Статус каталогу, що є з обох боків, за його вмістом.</summary>
    internal static EntryStatus StatusOf(FolderEntry dir)
    {
        bool Has(EntryStatus status) => dir.Children.Any(c => c.Status == status);
        if (dir.Error != null || Has(EntryStatus.Different) || Has(EntryStatus.LeftOnly) || Has(EntryStatus.RightOnly) || Has(EntryStatus.NameConflict))
            return EntryStatus.Different;
        return Has(EntryStatus.Uncertain) ? EntryStatus.Uncertain : Has(EntryStatus.NotCompared) ? EntryStatus.NotCompared : EntryStatus.Same;
    }

    /// <summary>Скільки елементів з основними статусами; решту рахує <see cref="CountBy"/>.</summary>
    public static (int same, int different, int leftOnly, int rightOnly, int notCompared) Count(FolderEntry root)
    {
        var n = CountBy(root);
        int Of(CountBucket bucket) => n.GetValueOrDefault(bucket);
        return (Of(CountBucket.Same), Of(CountBucket.Different), Of(CountBucket.LeftOnly), Of(CountBucket.RightOnly), Of(CountBucket.NotCompared));
    }

    /// <summary>Скільки елементів у кожному лічильнику (без каталогів, що лише містять відмінності); порожніх лічильників немає.</summary>
    public static IReadOnlyDictionary<CountBucket, int> CountBy(FolderEntry root)
    {
        var n = new Dictionary<CountBucket, int>();
        void Walk(FolderEntry e)
        {
            foreach (var c in e.Children)
            {
                var info = EntryStatusInfo.Of(c.Status);
                // Каталог рахується сам лише якщо його вміст не розкривається (лише з одного боку або посилання).
                bool leaf = !c.IsDirectory || c.IsLink || IsOneSided(c);
                if (leaf && info.Bucket != CountBucket.None) n[info.Bucket] = n.GetValueOrDefault(info.Bucket) + 1;
                if (!leaf) Walk(c);
            }
        }
        Walk(root);
        return n;
    }

    static bool IsOneSided(FolderEntry e) => e.Status is EntryStatus.LeftOnly or EntryStatus.RightOnly or EntryStatus.NameConflict;
}
