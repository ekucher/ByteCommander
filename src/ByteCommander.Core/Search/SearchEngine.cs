using System.Text;
using ByteCommander.Core.Common;

namespace ByteCommander.Core.Search;

/// <summary>Параметри пошуку: корінь, маски імен, текст у вмісті (порожній — лише за іменем) і рекурсія.</summary>
public sealed record SearchQuery(string Root, string[] Masks, string Text, bool Recurse, long MaxContentBytes = SearchEngine.DefaultMaxContentBytes);

/// <summary>Знайдений елемент. Форматування розміру й дати — справа інтерфейсу.</summary>
public sealed record SearchHit(string Name, string Folder, string FullPath, bool IsDirectory, long Size, DateTime Modified);

/// <summary>
/// <para>
/// Пошук файлів і каталогів за маскою та (опційно) текстом у вмісті, без урахування регістру.
/// Платформні можливості (точний шлях, відкриття з розділеним доступом, застарілі кодування) приймає ззовні.
/// </para>
/// <para>
/// Проміжний синхронний API: контракт модуля (SearchAsync/IAsyncEnumerable + провайдер, docs/architecture/modules.md)
/// буде досягнуто на етапі G5; обхід диска зараз іде напряму через System.IO, делегати — лише для платформного.
/// Колбек <c>scanned</c> отримує абсолютний лічильник (не приріст); адаптер у вікні має записувати його потокобезпечно.
/// </para>
/// </summary>
public sealed class SearchEngine(Func<string, string> exactPath, Func<string, Stream> openShared, IReadOnlyList<Encoding> legacyEncodings)
{
    public const long DefaultMaxContentBytes = 256L * 1024 * 1024;

    const int BufferSize = 1 << 16;

    readonly EnumerationOptions deepScan = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        MaxRecursionDepth = 64,
    };

    readonly EnumerationOptions flatScan = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    /// <summary>Лінивий перебір збігів. <paramref name="scanned"/> викликається з порядковим номером кожного переглянутого елемента.</summary>
    public IEnumerable<SearchHit> Search(SearchQuery query, Action<int> scanned, CancellationToken ct)
    {
        var opts = query.Recurse ? deepScan : flatScan;
        int count = 0;
        foreach (var fsi in new DirectoryInfo(query.Root).EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            scanned(++count);
            bool isDir = fsi is DirectoryInfo;
            if (!NameMask.MatchAny(query.Masks, fsi.Name)) continue;
            if (query.Text.Length > 0 && (isDir || !FileContains(exactPath(fsi.FullName), query.Text, ct, query.MaxContentBytes))) continue;
            yield return new SearchHit(
                fsi.Name,
                Path.GetDirectoryName(fsi.FullName) ?? "",
                exactPath(fsi.FullName),
                isDir,
                isDir ? 0 : ((FileInfo)fsi).Length,
                fsi.LastWriteTime);
        }
    }

    /// <summary>
    /// Чи містить файл текст. Спершу UTF-8 / UTF-16 за BOM; якщо BOM немає, а шуканий текст не-ASCII,
    /// — ще застарілі кодування. Недоступний чи завеликий файл — <c>false</c>.
    /// </summary>
    public bool FileContains(string path, string text, CancellationToken ct) =>
        FileContains(path, text, ct, DefaultMaxContentBytes);

    bool FileContains(string path, string text, CancellationToken ct, long maxBytes)
    {
        try
        {
            if (new FileInfo(path).Length > maxBytes) return false;
            if (Scan(path, text, Encoding.UTF8, detectBom: true, ct, out bool hadBom)) return true;
            if (hadBom || text.All(c => c < 128)) return false;
            foreach (var enc in legacyEncodings)
                if (Scan(path, text, enc, detectBom: false, ct, out _)) return true;
        }
        catch (OperationCanceledException) { throw; }
        // Недоступний, заблокований чи пошкоджений файл не є збігом і не повинен зупиняти пошук.
        // Поведінка дослівно як у SearchWindow, де було порожнє catch.
        catch (Exception) { return false; }
        return false;
    }

    bool Scan(string path, string text, Encoding encoding, bool detectBom, CancellationToken ct, out bool hadBom)
    {
        using var sr = new StreamReader(openShared(path), encoding, detectBom, BufferSize);
        var buf = new char[BufferSize];
        string carry = "";
        int n;
        bool first = true;
        hadBom = false;
        while ((n = sr.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (first)
            {
                // StreamReader змінює CurrentEncoding лише якщо знайшов BOM (UTF-8 з BOM, UTF-16, UTF-32)
                hadBom = detectBom && (sr.CurrentEncoding is not UTF8Encoding || HasUtf8Bom(path));
                first = false;
            }
            var chunk = carry + new string(buf, 0, n);
            if (chunk.Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
            int keep = Math.Min(chunk.Length, text.Length - 1);
            carry = chunk[^keep..];
        }
        return false;
    }

    bool HasUtf8Bom(string path)
    {
        Span<byte> b = stackalloc byte[3];
        using var fs = openShared(path);
        return fs.ReadAtLeast(b, b.Length, throwOnEndOfStream: false) == 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
    }
}
