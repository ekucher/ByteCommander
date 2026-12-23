using ByteCommander.Core.Vfs;
using ByteCommander.Core.Vfs.Local;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>
/// Джерела файлів для пошуку й порівняння (ADR-0028). Разом із <see cref="CompositionRoot"/> — єдине місце застосунку,
/// що знає про <see cref="LocalFileProvider"/> (AR-15).
/// </summary>
/// <param name="connections">Без них джерело лише локальне (окреме вікно порівняння з командного рядка).</param>
public sealed class FileSources(ConnectionManager? connections = null)
{
    /// <summary>Диски цього комп’ютера й мережеві шари.</summary>
    public FileSource Local { get; } = FileSource.Local(new LocalFileProvider(), LocalFileProvider.OpenReadAsync, ExactPath.Plain);

    /// <summary>З’єднання для передавання файлів тих самих серверів.</summary>
    public ConnectionManager Connections => connections ?? throw new InvalidOperationException("З’єднань із серверами тут немає.");

    /// <summary>Сервер на один обхід; після нього джерело закривають.</summary>
    /// <param name="maxFileSize">Більші файли не читаються.</param>
    public FileSource Server(VfsPath server, long maxFileSize) =>
        FileSource.Remote(Connections, server, maxFileSize);
}
