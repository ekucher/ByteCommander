using System.Runtime.CompilerServices;
using System.Text;
using ByteCommander.Core.Common;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Search;

/// <summary>Параметри пошуку: корінь (повний шлях у записі джерела, без кінцевого роздільника), маски імен, текст у вмісті (порожній — лише за іменем) і рекурсія.</summary>
public sealed record SearchQuery(string Root, string[] Masks, string Text, bool Recurse, long MaxContentBytes = SearchEngine.DefaultMaxContentBytes);

/// <summary>Знайдений елемент. Форматування розміру й дати — справа інтерфейсу.</summary>
public sealed record SearchHit(string Name, string Folder, string FullPath, bool IsDirectory, long Size, DateTime Modified);

/// <summary>Поступ пошуку; числа — від початку, не приріст.</summary>
/// <param name="Scanned">Скільки елементів уже переглянуто.</param>
/// <param name="Folder">Каталог, який переглядається, у записі джерела.</param>
/// <param name="Downloaded">Скільки байтів вмісту завантажено із сервера; для локального джерела — 0.</param>
public readonly record struct SearchProgress(int Scanned, string Folder, long Downloaded);

/// <summary>Чому пошук чогось не переглянув.</summary>
public enum SearchSkipReason
{
    /// <summary>Каталог чи файл не вдалося прочитати.</summary>
    Unreadable,
    /// <summary>Файл більший за межу пошуку за вмістом.</summary>
    TooLarge,
    /// <summary>Посилання на каталог: пошук у нього не заходить.</summary>
    Link,
    /// <summary>Надто глибоко вкладений каталог.</summary>
    TooDeep,
    /// <summary>До каталогу чи файлу немає доступу.</summary>
    NoAccess,
}

/// <summary>Непереглянуте: серед нього могли бути збіги. <paramref name="Path"/> — у записі джерела.</summary>
/// <param name="Details">Текст помилки, якщо вона була.</param>
public sealed record SearchSkip(string Path, SearchSkipReason Reason, string? Details = null)
{
    internal static SearchSkip Failed(string path, Exception error) =>
        new(path, error switch
        {
            UnauthorizedAccessException or RemoteAccessDeniedException => SearchSkipReason.NoAccess,
            RemoteFileTooLargeException => SearchSkipReason.TooLarge,
            _ => SearchSkipReason.Unreadable,
        }, error.Message);
}

/// <summary>
/// Пошук файлів і каталогів за маскою та (опційно) текстом у вмісті, без урахування регістру. Дерево й вміст читає
/// через <see cref="FileSource"/>; застарілі кодування приймає ззовні.
/// </summary>
public sealed class SearchEngine(IReadOnlyList<Encoding> legacyEncodings)
{
    public const long DefaultMaxContentBytes = 256L * 1024 * 1024;

    /// <summary>WebDAV посилань не позначає, тож цикл із них обмежує лише глибина.</summary>
    const int MaxDepth = 64;

    /// <summary>ERROR_DIRECTORY: на місці каталогу вже файл, або туди веде посилання.</summary>
    const int NotDirectory = unchecked((int)0x8007010B);

    /// <summary>
    /// Лінивий перебір збігів: каталог за каталогом, вшир, у порядку джерела. <see cref="SearchHit.FullPath"/> — у записі джерела.
    /// <paramref name="progress"/> викликається для кожного переглянутого елемента, а під час пошуку за вмістом — і після каталогу, <paramref name="skipped"/> — для кожного
    /// непереглянутого, обидва в потоці обходу. У посилання на каталог, крім самого кореня, пошук не заходить. Вкладений каталог, якого вже немає чи до якого немає доступу, пропускається;
    /// інша помилка читання зупиняє пошук, а на сервері — лише <see cref="ConnectionLostException"/>.
    /// </summary>
    public async IAsyncEnumerable<SearchHit> SearchAsync(FileSource source, SearchQuery query, Action<SearchProgress> progress,
        Action<SearchSkip> skipped, [EnumeratorCancellation] CancellationToken ct)
    {
        int count = 0;
        var content = new ContentSearch(source, legacyEncodings, query.Text, query.MaxContentBytes, skipped);
        var folders = new Queue<Folder>([new(query.Root, 0)]);
        while (folders.TryDequeue(out var folder))
        {
            IReadOnlyList<VfsEntry> entries;
            try
            {
                entries = await source.ListAsync(folder.Path, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (CanSkip(source, folder, ex))
            {
                skipped(SearchSkip.Failed(folder.Path, ex));
                continue;
            }
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                progress(new SearchProgress(++count, folder.Path, content.Downloaded));
                if (entry.IsDirectory && query.Recurse)
                {
                    var child = new Folder(source.Combine(folder.Path, entry.Name), folder.Depth + 1);
                    if (entry.IsLink) skipped(new(child.Path, SearchSkipReason.Link));
                    else if (child.Depth > MaxDepth) skipped(new(child.Path, SearchSkipReason.TooDeep));
                    else folders.Enqueue(child);
                }
                if (!NameMask.MatchAny(query.Masks, entry.Name)) continue;
                var path = source.Combine(folder.Path, entry.Name);
                if (query.Text.Length > 0
                    && (entry.IsDirectory || !await content.IsInAsync(path, entry, ct).ConfigureAwait(false))) continue;
                yield return new SearchHit(entry.Name, folder.Path, path, entry.IsDirectory, entry.Size, LocalTime(entry.ModifiedUtc));
            }
            if (query.Text.Length > 0) progress(new SearchProgress(count, folder.Path, content.Downloaded));   // разом з останнім файлом
        }
    }

    readonly record struct Folder(string Path, int Depth);

    static bool CanSkip(FileSource source, Folder folder, Exception error) =>
        error is UnauthorizedAccessException
        || (source.IsRemote && folder.Depth > 0 && error is IOException and not ConnectionLostException)
        || (folder.Depth > 0 && (error is DirectoryNotFoundException || error.HResult == NotDirectory));

    /// <summary>Невідомий час лишається нульовим часом Windows (1601 рік), як і в переліку System.IO.</summary>
    static DateTime LocalTime(DateTime utc) => (utc == default ? DateTime.FromFileTimeUtc(0) : utc).ToLocalTime();

    /// <summary>
    /// Чи містить файл текст. Спершу UTF-8 / UTF-16 за BOM; якщо BOM немає, а шуканий текст не-ASCII,
    /// — ще застарілі кодування. Недоступний чи завеликий файл — <c>false</c>. Потік джерела має дозволяти довільний доступ.
    /// </summary>
    public Task<bool> FileContainsAsync(FileSource source, string path, string text, CancellationToken ct) =>
        new ContentSearch(source, legacyEncodings, text, DefaultMaxContentBytes, _ => { }).IsInAsync(path, null, ct);
}
