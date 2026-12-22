using System.Text;
using ByteCommander.Core.Common;

namespace ByteCommander.Core.Search;

/// <summary>
/// Попередній синхронний API: сам обходить диск через System.IO. Застосунок ним уже не користується; лишається,
/// доки власник не погодить вилучення з публічного API.
/// </summary>
public sealed partial class SearchEngine
{
    readonly Func<string, string> exactPath = p => p;
    readonly Func<string, Stream> openShared = p => new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);

    public SearchEngine(Func<string, string> exactPath, Func<string, Stream> openShared, IReadOnlyList<Encoding> legacyEncodings) : this(legacyEncodings) =>
        (this.exactPath, this.openShared) = (exactPath, openShared);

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
            if (query.Text.Length > 0 && (isDir || !FileContains(exactPath(fsi.FullName), query.Text, query.MaxContentBytes, ct))) continue;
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
        FileContains(path, text, DefaultMaxContentBytes, ct);

    bool FileContains(string path, string text, long maxBytes, CancellationToken ct)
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
