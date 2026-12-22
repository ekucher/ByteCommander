using System.Text;
using ByteCommander.Core.Search;
using ByteCommander.Core.Vfs;
using ByteCommander.Core.Vfs.Local;

namespace ByteCommander.Core.Tests;

/// <summary>Рушій пошуку, який перевіряють тести: як його запустити, не знаючи, чим він читає диск.</summary>
public abstract class SearchRunner
{
    protected static IReadOnlyList<Encoding> Legacy { get; } = LegacyEncodings();

    static Encoding[] LegacyEncodings()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return [Encoding.GetEncoding(1251), Encoding.GetEncoding(866)];
    }

    public abstract IAsyncEnumerable<SearchHit> Search(SearchQuery query, Action<int> scanned, CancellationToken ct);

    public abstract Task<bool> FileContains(string path, string text, CancellationToken ct);

    /// <summary>Скільки разів знайдеться файл поруч із посиланням на власний каталог.</summary>
    public abstract int LoopLevels { get; }

    /// <summary>Правило точного шляху застосунку (<c>ExactPath.Exact</c>): префікс лише там, де без нього вийде сусідній об’єкт.</summary>
    protected static string Exact(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) || !path.Split('\\').Any(p => p.EndsWith('.') || p.EndsWith(' ')) ? path : LocalTemp.Raw(path);
}

/// <summary>Рушій над <see cref="FileSource"/>. Решту — нормалізацію кореня й точний шлях збігу — робить вікно, тут це повторено.</summary>
sealed class SourceSearch : SearchRunner
{
    /// <summary>На один менше: Windows не відкриває шлях, у якому понад 63 посилання.</summary>
    public override int LoopLevels => 64;

    readonly SearchEngine engine = new(Legacy);
    readonly FileSource source = FileSource.Local(new LocalFileProvider(), LocalFileProvider.OpenReadAsync, p => p);

    public override IAsyncEnumerable<SearchHit> Search(SearchQuery query, Action<int> scanned, CancellationToken ct) =>
        engine.SearchAsync(source, query with { Root = Path.TrimEndingDirectorySeparator(query.Root) }, p => scanned(p.Scanned), ct)
            .Select(h => h with { FullPath = Exact(h.FullPath) });

    public override Task<bool> FileContains(string path, string text, CancellationToken ct) => engine.FileContainsAsync(source, path, text, ct);
}

public sealed class SourceSearchEngineTests() : SearchEngineTests(new SourceSearch());

public sealed class SourceSearchTraversalTests() : SearchTraversalTests(new SourceSearch());

public sealed class SourceSearchFileLinkTests() : SearchFileLinkTests(new SourceSearch());

/// <summary>Синхронний рушій: рекурсивний перелік System.IO.</summary>
sealed class DirectSearch : SearchRunner
{
    /// <summary>Підкаталог відкривається відносно батьківського, тож діє лише межа глибини.</summary>
    public override int LoopLevels => 65;

    readonly SearchEngine engine = new(Exact,
        p => new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan), Legacy);

    public override IAsyncEnumerable<SearchHit> Search(SearchQuery query, Action<int> scanned, CancellationToken ct) => engine.Search(query, scanned, ct).ToAsyncEnumerable();

    public override Task<bool> FileContains(string path, string text, CancellationToken ct) => Task.Run(() => engine.FileContains(path, text, ct), CancellationToken.None);
}

public sealed class DirectSearchEngineTests() : SearchEngineTests(new DirectSearch());

public sealed class DirectSearchTraversalTests() : SearchTraversalTests(new DirectSearch());

public sealed class DirectSearchFileLinkTests() : SearchFileLinkTests(new DirectSearch());
