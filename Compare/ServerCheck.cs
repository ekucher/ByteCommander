using System.Diagnostics;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Compare;

/// <summary>
/// Поточний стан файлів сервера під час копіювання, власним з’єднанням. Читає каталог цілком: окремий запит про файл у FTP —
/// це той самий перелік, тож сусідні файли беруться з нього, поки він свіжий.
/// </summary>
internal sealed class ServerCheck(FileSource source, CancellationToken ct) : IDisposable
{
    static readonly TimeSpan MinFresh = TimeSpan.FromSeconds(5);

    string? folder;
    Dictionary<string, VfsEntry> entries = [];
    long readAt;
    TimeSpan fresh;

    /// <exception cref="ConnectionLostException">Сервер не відповідає.</exception>
    public VfsEntry? Now(VfsPath file)
    {
        var parent = file.Parent!.Path;
        if (parent != folder || Stopwatch.GetElapsedTime(readAt) > fresh) Read(parent);
        return entries.GetValueOrDefault(file.Name);
    }

    /// <summary>Читає каталог; так ще до копіювання видно, чи сервер дасть окреме з’єднання.</summary>
    public void Read(string path)
    {
        folder = null;
        readAt = Stopwatch.GetTimestamp();   // до запиту: перелік не новіший за його початок
        // Викликається лише з потоку операції.
        var list = source.ListAsync(path, ct).GetAwaiter().GetResult();
        entries = new Dictionary<string, VfsEntry>(StringComparer.Ordinal);
        foreach (var e in list) entries[e.Name] = e;
        folder = path;
        // Перелік, довший за строк свіжості, інакше читався б заново для кожного файлу.
        var took = Stopwatch.GetElapsedTime(readAt);
        fresh = took * 2 > MinFresh ? took * 2 : MinFresh;
    }

    public void Dispose() => source.DisposeAsync().AsTask().GetAwaiter().GetResult();
}
