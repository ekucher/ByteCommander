using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Порівняння двох каталогів цього комп’ютера так, як його запускає вікно.</summary>
static class LocalCompare
{
    static readonly FileSource Local = new FileSources().Local;

    public static Task<FolderEntry> RunAsync(string left, string right, FolderCompareOptions options,
        Action<string>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => FolderComparer.CompareAsync(Local, left, Local, right, options, new NaturalNameComparer(),
            progress == null ? null : p => progress(p.Folder), ct));
}
