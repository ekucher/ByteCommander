using System.Security.Cryptography;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Services;

/// <summary>
/// Локальна копія файлу із сервера, відкрита в редакторі (ADR-0009). Каталог редагування навмисно не
/// прибирається разом з іншими тимчасовими: поки зміни не на сервері, це єдина їхня копія.
/// </summary>
sealed class RemoteEdit
{
    byte[]? original;
    long size;
    DateTime modified;

    public required string RemotePath { get; init; }
    public required string LocalPath { get; init; }

    public static string NewDirectory() =>
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ByteCommander-edit", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Ім’я файлу із сервера, придатне для Windows.</summary>
    public static string LocalName(string name)
    {
        var safe = string.Concat(name.Select(c => Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c)).TrimEnd('.', ' ');
        var stem = safe.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL"
                        || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(stem[3]));
        return safe.Length == 0 ? "_" : reserved ? "_" + safe : safe;
    }

    /// <summary>Запам’ятовує стан файлу на сервері; викликається до завантаження.</summary>
    public async Task SnapshotAsync(ConnectionManager connections, CancellationToken ct)
    {
        var stat = await StatAsync(connections, ct);
        (size, modified) = (stat?.Size ?? -1, stat?.ModifiedUtc ?? default);
    }

    /// <summary>Локальна копія готова: з нею порівнюватиметься відредагована.</summary>
    public void Downloaded() => original = Hash();

    public bool LocalChanged => original != null && File.Exists(LocalPath) && !Hash().AsSpan().SequenceEqual(original);

    /// <summary>Чи змінив хтось файл на сервері, поки він був відкритий.</summary>
    public async Task<bool> ServerChangedAsync(ConnectionManager connections, CancellationToken ct)
    {
        var stat = await StatAsync(connections, ct);
        return stat == null || stat.Size != size || stat.ModifiedUtc != modified;
    }

    Task<VfsEntry?> StatAsync(ConnectionManager connections, CancellationToken ct)
    {
        var path = VfsPath.Parse(RemotePath);
        return Task.Run(() => connections.RunAsync(path, p => p.StatAsync(path.Path, ct), ct), ct);
    }

    byte[] Hash()
    {
        using var stream = SharedFile.OpenShared(LocalPath);
        return SHA256.HashData(stream);
    }

    /// <summary>Прибирає локальну копію; помилку ігноруємо — файл ще може бути відкритий.</summary>
    public void Discard()
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(LocalPath)!, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // залишиться в %TEMP%
        }
    }
}
