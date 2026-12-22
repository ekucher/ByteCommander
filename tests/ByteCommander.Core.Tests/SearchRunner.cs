using System.Text;
using ByteCommander.Core.Search;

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

    /// <summary>Правило точного шляху застосунку (<c>ExactPath.Exact</c>): префікс лише там, де без нього вийде сусідній об’єкт.</summary>
    protected static string Exact(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) || !path.Split('\\').Any(p => p.EndsWith('.') || p.EndsWith(' ')) ? path : LocalTemp.Raw(path);
}

/// <summary>Синхронний рушій: рекурсивний перелік System.IO.</summary>
sealed class DirectSearch : SearchRunner
{
    readonly SearchEngine engine = new(Exact,
        p => new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan), Legacy);

    public override IAsyncEnumerable<SearchHit> Search(SearchQuery query, Action<int> scanned, CancellationToken ct) => engine.Search(query, scanned, ct).ToAsyncEnumerable();

    public override Task<bool> FileContains(string path, string text, CancellationToken ct) => Task.Run(() => engine.FileContains(path, text, ct), CancellationToken.None);
}

public sealed class DirectSearchEngineTests() : SearchEngineTests(new DirectSearch());

public sealed class DirectSearchTraversalTests() : SearchTraversalTests(new DirectSearch());

public sealed class DirectSearchFileLinkTests() : SearchFileLinkTests(new DirectSearch());
