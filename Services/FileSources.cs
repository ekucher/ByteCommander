using ByteCommander.Core.Vfs;
using ByteCommander.Core.Vfs.Local;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>
/// Джерела файлів для пошуку й порівняння (ADR-0028). Разом із <see cref="CompositionRoot"/> — єдине місце застосунку,
/// що знає про <see cref="LocalFileProvider"/> (AR-15).
/// </summary>
public sealed class FileSources
{
    /// <summary>Диски цього комп’ютера й мережеві шари.</summary>
    public FileSource Local { get; } = FileSource.Local(new LocalFileProvider(), LocalFileProvider.OpenReadAsync, ExactPath.Plain);
}
