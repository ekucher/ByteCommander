using System.IO.Enumeration;

namespace ByteCommander.Core.Vfs.Local;

/// <summary>
/// Читання каталогів і файлів цього комп’ютера (ADR-0028): повні шляхи системи, у Windows також UNC і <c>\\?\</c>.
/// Шлях береться дослівно: «a.» і «a» — різні файли; частини «.» і «..» не розкриваються, а відхиляються.
/// Змін на диску клас не робить: їх виконує рушій операцій. Стану немає, виклики можуть іти паралельно.
/// </summary>
public sealed class LocalFileProvider : IFileReader
{
    const string DevicePrefix = @"\\?\", UncDevicePrefix = @"\\?\UNC\";

    /// <summary>ERROR_INVALID_NAME: файлу з таким іменем у Windows бути не може.</summary>
    const int InvalidName = unchecked((int)0x8007007B);

    // IgnoreInaccessible приховав би відмову в доступі до самого каталогу.
    static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Вміст каталогу в порядку файлової системи. Скасування — див. <see cref="InBackground"/>.</summary>
    public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => InBackground<IReadOnlyList<VfsEntry>>(() =>
    {
        var result = new List<VfsEntry>();
        foreach (var entry in new FileSystemEnumerable<VfsEntry>(Exact(path), Describe, Everything))
        {
            ct.ThrowIfCancellationRequested();
            result.Add(entry);
        }
        return result;
    }, ct);

    /// <summary>Відомості про файл чи каталог; ім’я — як у <paramref name="path"/>, для кореня диска — порожнє.</summary>
    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => InBackground(() =>
    {
        try
        {
            var exact = Exact(path);
            // Саме GetAttributes: FileInfo.Exists не відрізняє «немає» від «немає доступу» чи «диск не готовий».
            bool isDirectory = (File.GetAttributes(exact) & FileAttributes.Directory) != 0;
            FileSystemInfo info = isDirectory ? new DirectoryInfo(exact) : new FileInfo(exact);
            return Describe(Path.GetFileName(exact), info.Attributes, info is FileInfo file ? file.Length : 0, info.LastWriteTimeUtc, info);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException || ex.HResult == InvalidName)
        {
            return null;
        }
    }, ct);

    /// <summary>
    /// Диск ніколи не читається в потоці інтерфейсу: звідти робота йде в пул, а скасування відпускає чекання одразу, навіть якщо
    /// диск чи сервер не відповідає. Виклик, що вже в потоці пулу, читає на місці: перемикання на кожен каталог великого
    /// дерева сповільнювало пошук на третину. Там скасування діє, щойно система відповість.
    /// </summary>
    internal static Task<T> InBackground<T>(Func<T> read, CancellationToken ct)
    {
        if (!Thread.CurrentThread.IsThreadPoolThread || SynchronizationContext.Current != null) return Task.Run(read, ct).WaitAsync(ct);
        if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);
        try
        {
            return Task.FromResult(read());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(ct);
        }
        catch (Exception ex)
        {
            return Task.FromException<T>(ex);
        }
    }

    /// <summary>
    /// Відкриває файл на читання, не заважаючи іншим програмам його писати, перейменовувати чи видаляти. Споживач бере
    /// стільки, скільки йому треба, і сам закриває потік. Поки система відкриває файл, скасування не діє.
    /// </summary>
    public static Task<Stream> OpenReadAsync(string path, CancellationToken ct) => Task.Run<Stream>(() =>
        new FileStream(Exact(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1,
            FileOptions.Asynchronous | FileOptions.SequentialScan), ct);

    /// <summary>
    /// Передає весь файл; спільний доступ — як у <see cref="OpenReadAsync"/>. Виняток із <paramref name="destination"/>
    /// припиняє читання й доходить до викликача без змін: так споживач зупиняється на збігу чи межі розміру.
    /// </summary>
    public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => Task.Run(async () =>
    {
        var file = await OpenReadAsync(path, ct).ConfigureAwait(false);
        await using (file.ConfigureAwait(false))
            await file.CopyToAsync(destination, ct).ConfigureAwait(false);
    }, ct);

    /// <summary>
    /// Вид посилання система зберігає в ньому самому, тож ціль не опитується: вона може бути на недоступному сервері.
    /// Тому розмір і час — самого посилання.
    /// </summary>
    static VfsEntry Describe(string name, FileAttributes attributes, long size, DateTime utc, FileSystemInfo? reparsePoint) =>
        new(name, (attributes & FileAttributes.Directory) != 0, size, KnownTime(utc), reparsePoint != null && IsLink(reparsePoint))
        { Attributes = attributes };

    /// <summary>Усе потрібне вже є в самому переліку; <see cref="FileSystemInfo"/> створюється лише для точок повторного аналізу.</summary>
    static VfsEntry Describe(ref FileSystemEntry entry) =>
        Describe(entry.FileName.ToString(), entry.Attributes, entry.IsDirectory ? 0 : entry.Length, entry.LastWriteTimeUtc.UtcDateTime,
            (entry.Attributes & FileAttributes.ReparsePoint) != 0 ? entry.ToFileSystemInfo() : null);

    /// <summary>Нульовий час Windows (1601 рік) означає, що файлова система його не знає.</summary>
    internal static DateTime KnownTime(DateTime utc) => utc == DateTime.FromFileTimeUtc(0) ? default : utc;

    /// <summary>Символьне посилання чи junction. Решта точок повторного аналізу (хмарні файли, стиснення) — звичайні файли.</summary>
    static bool IsLink(FileSystemInfo info)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        try
        {
            return info.LinkTarget != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // не з’ясувати: безпечніше не заходити всередину
        }
    }

    /// <summary>
    /// Шлях, який веде саме до цього об’єкта. У Windows — завжди з <c>\\?\</c>: без нього система відкидає крапки й пробіли
    /// в кінці імен і по-своєму читає «nul» чи «con».
    /// </summary>
    internal static string Exact(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"Очікується повний шлях: «{path}».", nameof(path));
        bool windows = Path.DirectorySeparatorChar == '\\';
        var plain = !windows ? path
            : path.StartsWith(UncDevicePrefix, StringComparison.OrdinalIgnoreCase) ? @"\\" + path[UncDevicePrefix.Length..]
            : path.StartsWith(DevicePrefix, StringComparison.Ordinal) ? path[DevicePrefix.Length..]
            : path;
        var parts = plain.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or "..")) throw new ArgumentException($"Шлях із «.» чи «..» не підтримується: «{path}».", nameof(path));
        if (!windows) return path;

        bool unc = plain.StartsWith(@"\\", StringComparison.Ordinal) || plain.StartsWith("//", StringComparison.Ordinal);
        // «файл:потік» відкрив би прихований потік NTFS, а не файл із такою назвою.
        if (parts.Skip(unc ? 0 : 1).Any(p => p.Contains(':'))) throw new FileNotFoundException($"{path}: такого імені у Windows бути не може.");
        return (unc ? UncDevicePrefix : DevicePrefix) + string.Join('\\', parts) + (!unc && parts.Length == 1 ? "\\" : "");
    }
}
