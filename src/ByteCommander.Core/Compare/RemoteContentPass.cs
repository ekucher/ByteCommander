using System.Security.Cryptography;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Compare;

/// <summary>
/// Уточнює за вмістом дерево, уже порівняне за розміром і датою, коли один бік — сервер. Файли різного розміру не
/// читаються: вони різні й так. Обсяг відомий наперед, тож про великий можна спитати.
/// </summary>
/// <param name="confirm">Див. <see cref="FolderCompareOptions.ConfirmRead"/>.</param>
sealed class RemoteContentPass(FileSource left, FileSource right, Func<int, long, bool>? confirm, Action<FolderCompareProgress> progress, CancellationToken ct)
{
    const long AskAbove = 1L << 30;
    /// <summary>Поступ одного великого файлу теж має бути видно, але не на кожен отриманий блок.</summary>
    const int ReportEvery = 1 << 20;

    readonly List<FolderEntry> files = [], folders = [];
    long read, reported;
    bool confirmed;

    public async Task RunAsync(FolderEntry root)
    {
        Collect(root);
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var file = files[i];
                Report(file);
                if (await IsSameAsync(file, i).ConfigureAwait(false) is not { } same) break;
                file.Status = same ? EntryStatus.Same : EntryStatus.Different;
                if (same) file.LeftNewer = file.RightNewer = false;
            }
            if (files.Count > 0) Report(files[^1]);   // разом з останнім файлом
        }
        finally
        {
            // Вкладені стоять після своїх батьків.
            for (int i = folders.Count - 1; i >= 0; i--) folders[i].Status = FolderComparer.StatusOf(folders[i]);
        }
    }

    void Collect(FolderEntry folder)
    {
        folders.Add(folder);
        foreach (var e in folder.Children)
        {
            if (e.Left == null || e.Right == null || e.Status == EntryStatus.NameConflict) continue;
            if (e.IsDirectory)
            {
                if (!e.IsLink) Collect(e);
            }
            else if (e.Status != EntryStatus.NotCompared && e.Left.Size == e.Right.Size) files.Add(e);
        }
    }

    /// <returns>null — читати далі не дозволено.</returns>
    async Task<bool?> IsSameAsync(FolderEntry e, int index)
    {
        var (server, path, here, herePath) = right.IsRemote ? (right, e.RightPath!, left, e.LeftPath!) : (left, e.LeftPath!, right, e.RightPath!);
        try
        {
            if (await server.RemoteHashAsync(path, ct).ConfigureAwait(false) is { } hash)
                return hash.Equals(await HashAsync(here, herePath).ConfigureAwait(false), StringComparison.OrdinalIgnoreCase);
            if (!Confirmed(index)) return null;
            return await server.RemoteMatchesAsync(path, here, herePath, n =>
            {
                read += n;
                if (read - reported >= ReportEvery) Report(e);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException and not ConnectionLostException or UnauthorizedAccessException)
        {
            e.Error = ex.Message;
            return false;
        }
    }

    bool Confirmed(int index)
    {
        if (confirmed) return true;
        long bytes = files.Skip(index).Sum(f => f.Left!.Size);
        return confirmed = bytes <= AskAbove || confirm == null || confirm(files.Count - index, bytes);
    }

    async Task<string> HashAsync(FileSource source, string path)
    {
        var content = await source.OpenReadAsync(path, ct).ConfigureAwait(false);
        await using (content.ConfigureAwait(false))
            return Convert.ToHexString(await SHA256.HashDataAsync(content, ct).ConfigureAwait(false));
    }

    void Report(FolderEntry file)
    {
        reported = read;
        int slash = file.RelativePath.LastIndexOf('\\');
        progress(new(slash < 0 ? "" : file.RelativePath[..slash], 0, read));
    }
}
