using System.Runtime.CompilerServices;
using System.Text;
using ByteCommander.Core.Common;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Search;

/// <summary>Параметри пошуку: корінь (повний шлях у записі джерела, без кінцевого роздільника), маски імен, текст у вмісті (порожній — лише за іменем) і рекурсія.</summary>
public sealed record SearchQuery(string Root, string[] Masks, string Text, bool Recurse, long MaxContentBytes = SearchEngine.DefaultMaxContentBytes);

/// <summary>Знайдений елемент. Форматування розміру й дати — справа інтерфейсу.</summary>
public sealed record SearchHit(string Name, string Folder, string FullPath, bool IsDirectory, long Size, DateTime Modified);

/// <summary>Поступ пошуку. <paramref name="Scanned"/> — скільки елементів уже переглянуто (не приріст).</summary>
public readonly record struct SearchProgress(int Scanned);

/// <summary>
/// Пошук файлів і каталогів за маскою та (опційно) текстом у вмісті, без урахування регістру. Дерево й вміст читає
/// через <see cref="FileSource"/>; застарілі кодування приймає ззовні.
/// </summary>
public sealed partial class SearchEngine(IReadOnlyList<Encoding> legacyEncodings)
{
    public const long DefaultMaxContentBytes = 256L * 1024 * 1024;

    const int BufferSize = 1 << 16;

    /// <summary>У посилання на каталоги пошук заходить, тож цикл обмежує лише глибина.</summary>
    const int MaxDepth = 64;

    /// <summary>ERROR_DIRECTORY: на місці каталогу вже файл, або туди веде посилання.</summary>
    const int NotDirectory = unchecked((int)0x8007010B);

    /// <summary>ERROR_CANT_RESOLVE_FILENAME: Windows не відкриває шлях, у якому понад 63 посилання.</summary>
    const int TooManyLinks = unchecked((int)0x80070781);

    /// <summary>
    /// Лінивий перебір збігів: каталог за каталогом, вшир, у порядку джерела. <see cref="SearchHit.FullPath"/> — у записі джерела.
    /// <paramref name="progress"/> викликається для кожного переглянутого елемента в потоці обходу.
    /// Вкладений каталог, якого вже немає чи до якого немає доступу, пропускається; інша помилка читання зупиняє пошук.
    /// </summary>
    public async IAsyncEnumerable<SearchHit> SearchAsync(FileSource source, SearchQuery query, Action<SearchProgress> progress,
        [EnumeratorCancellation] CancellationToken ct)
    {
        int count = 0;
        var folders = new Queue<Folder>([new(query.Root, 0, false, false)]);
        while (folders.TryDequeue(out var folder))
        {
            IReadOnlyList<VfsEntry> entries;
            try
            {
                entries = await source.ListAsync(folder.Path, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (CanSkip(folder, ex))
            {
                continue;
            }
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                progress(new SearchProgress(++count));
                if (entry.IsDirectory && query.Recurse && folder.Depth < MaxDepth)
                    folders.Enqueue(new(source.Combine(folder.Path, entry.Name), folder.Depth + 1, entry.IsLink, folder.ViaLink || folder.IsLink));
                if (!NameMask.MatchAny(query.Masks, entry.Name)) continue;
                var path = source.Combine(folder.Path, entry.Name);
                if (query.Text.Length > 0
                    && (entry.IsDirectory || !await FileContainsAsync(source, path, query.Text, query.MaxContentBytes, ct).ConfigureAwait(false))) continue;
                yield return new SearchHit(entry.Name, folder.Path, path, entry.IsDirectory, entry.Size, LocalTime(entry.ModifiedUtc));
            }
        }
    }

    /// <param name="ViaLink">Чи є посилання серед каталогів, крізь які пройшов обхід.</param>
    readonly record struct Folder(string Path, int Depth, bool IsLink, bool ViaLink);

    /// <summary>Цикл посилань упирається в межу Windows раніше, ніж у <see cref="MaxDepth"/>; посилання, що веде саме на себе, — помилка.</summary>
    static bool CanSkip(Folder folder, Exception error) =>
        error is UnauthorizedAccessException
        || (folder.Depth > 0 && (error is DirectoryNotFoundException || error.HResult == NotDirectory))
        || (folder.ViaLink && error.HResult == TooManyLinks);

    /// <summary>Невідомий час лишається нульовим часом Windows (1601 рік), як і в переліку System.IO.</summary>
    static DateTime LocalTime(DateTime utc) => (utc == default ? DateTime.FromFileTimeUtc(0) : utc).ToLocalTime();

    /// <summary>
    /// Чи містить файл текст. Спершу UTF-8 / UTF-16 за BOM; якщо BOM немає, а шуканий текст не-ASCII,
    /// — ще застарілі кодування. Недоступний чи завеликий файл — <c>false</c>. Потік джерела має дозволяти довільний доступ.
    /// </summary>
    public Task<bool> FileContainsAsync(FileSource source, string path, string text, CancellationToken ct) =>
        FileContainsAsync(source, path, text, DefaultMaxContentBytes, ct);

    async Task<bool> FileContainsAsync(FileSource source, string path, string text, long maxBytes, CancellationToken ct)
    {
        try
        {
            // Розмір із переліку може бути застарілим, поки файл хтось пише.
            if (await source.StatAsync(path, ct).ConfigureAwait(false) is not { } file || file.Size > maxBytes) return false;
            var content = await source.OpenReadAsync(path, ct).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                var (found, detected) = await ScanAsync(content, text, Encoding.UTF8, detectBom: true, ct).ConfigureAwait(false);
                if (found) return true;
                if (text.All(c => c < 128)) return false;
                if (detected != null && (detected is not UTF8Encoding || await HasUtf8BomAsync(content, ct).ConfigureAwait(false))) return false;
                foreach (var enc in legacyEncodings)
                    if ((await ScanAsync(content, text, enc, detectBom: false, ct).ConfigureAwait(false)).Found) return true;
            }
        }
        catch (OperationCanceledException) { throw; }
        // Недоступний, заблокований чи пошкоджений файл не є збігом і не повинен зупиняти пошук.
        catch (Exception) { return false; }
        return false;
    }

    /// <summary>Шукає від початку потоку. <c>Detected</c> — кодування, яким файл прочитано; null, якщо тексту в ньому немає.</summary>
    static async Task<(bool Found, Encoding? Detected)> ScanAsync(Stream content, string text, Encoding encoding, bool detectBom, CancellationToken ct)
    {
        content.Position = 0;
        using var reader = new StreamReader(content, encoding, detectBom, BufferSize, leaveOpen: true);
        var buf = new char[BufferSize];
        string carry = "";
        int n;
        Encoding? detected = null;
        while ((n = await reader.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            // StreamReader змінює CurrentEncoding лише якщо знайшов BOM (UTF-8 з BOM, UTF-16, UTF-32).
            detected = reader.CurrentEncoding;
            var chunk = carry + new string(buf, 0, n);
            if (chunk.Contains(text, StringComparison.OrdinalIgnoreCase)) return (true, detected);
            int keep = Math.Min(chunk.Length, text.Length - 1);
            carry = chunk[^keep..];
        }
        return (false, detected);
    }

    static async Task<bool> HasUtf8BomAsync(Stream content, CancellationToken ct)
    {
        var b = new byte[3];
        content.Position = 0;
        return await content.ReadAtLeastAsync(b, b.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false) == 3 && b.AsSpan().SequenceEqual(Encoding.UTF8.Preamble);
    }
}
