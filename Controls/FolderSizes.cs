using ByteCommander.Models;

namespace ByteCommander.Controls;

/// <summary>
/// Підрахунок розмірів каталогів, показаних у панелі. Результат отримує запис, показаний на момент завершення:
/// оновлення списку під час підрахунку його не губить. Методи викликаються з UI-потоку.
/// </summary>
/// <param name="shown">Поточні записи панелі.</param>
/// <param name="changed">Розмір якогось запису змінився.</param>
/// <param name="measure">Обхід каталогу; виконується в пулі потоків.</param>
sealed class FolderSizes(Func<IEnumerable<FileItem>> shown, Action changed, Func<string, CancellationToken, long>? measure = null) : IDisposable
{
    readonly Func<string, CancellationToken, long> measure = measure ?? SharedFile.DirectorySize;
    readonly HashSet<string> running = new(StringComparer.Ordinal);
    CancellationTokenSource scope = new();

    public async void Start(FileItem item)
    {
        var path = item.FullPath;
        if (!item.IsDirectory || item.IsParent || item.IsVirtual || !running.Add(path)) return;
        item.IsSizeCalculating = true;
        var token = scope.Token;
        long? size = null;
        try
        {
            size = await Task.Run(() => measure(path, token), token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            // Розмір лишається невідомим.
        }
        // Скасований підрахунок уже прибрано зі списку, а той самий каталог могли почати рахувати знову.
        if (token.IsCancellationRequested) return;
        running.Remove(path);
        foreach (var i in shown().Where(i => i.FullPath == path)) i.DirSize = size;
        changed();
    }

    /// <summary>Список перечитано: нові записи каталогів, які ще рахуються, показують це.</summary>
    public void Reattach()
    {
        foreach (var i in shown().Where(i => running.Contains(i.FullPath))) i.IsSizeCalculating = true;
    }

    /// <returns>false — нічого не рахувалося.</returns>
    public bool Cancel()
    {
        if (running.Count == 0) return false;
        scope.Cancel();
        scope.Dispose();
        scope = new();
        foreach (var i in shown().Where(i => running.Contains(i.FullPath))) i.DirSize = null;
        running.Clear();
        return true;
    }

    public void Dispose()
    {
        Cancel();
        scope.Dispose();
    }
}
