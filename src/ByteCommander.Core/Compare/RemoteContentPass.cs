using System.Security.Cryptography;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Compare;

/// <summary>
/// Уточнює за вмістом дерево, уже порівняне за розміром і датою, коли один бік — сервер. Файли різного розміру не
/// читаються: вони різні й так. Спершу суми рахує сам сервер; читати доводиться лише решту, тож її обсяг відомий до запиту.
/// </summary>
/// <param name="confirm">Див. <see cref="FolderCompareOptions.ConfirmRead"/>.</param>
sealed class RemoteContentPass(FileSource left, FileSource right, Func<int, long, bool>? confirm, Action<FolderCompareProgress> progress, CancellationToken ct)
{
    const long AskAbove = 1L << 30;
    /// <summary>Поступ одного великого файлу теж має бути видно, але не на кожен отриманий блок.</summary>
    const int ReportEvery = 1 << 20;

    readonly List<FolderEntry> files = [], folders = [];
    long read, reported;

    public async Task RunAsync(FolderEntry root)
    {
        Collect(root);
        try
        {
            List<FolderEntry> unread = [];
            foreach (var file in files)
                if (!await CheckAsync(file, SameHashAsync).ConfigureAwait(false)) unread.Add(file);

            long bytes = unread.Sum(f => f.Left!.Size);
            if (bytes > AskAbove && confirm != null && !confirm(unread.Count, bytes)) return;
            foreach (var file in unread) await CheckAsync(file, SameContentAsync).ConfigureAwait(false);
            if (unread.Count > 0) Report(unread[^1]);   // разом з останнім файлом
        }
        finally
        {
            // Вкладені стоять після своїх батьків.
            for (int i = folders.Count - 1; i >= 0; i--) folders[i].Status = folders[i].StatusByChildren();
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

    /// <returns>false — так дізнатися не вдалося, статус лишився попереднім.</returns>
    async Task<bool> CheckAsync(FolderEntry e, Func<FolderEntry, Pair, Task<bool?>> compare)
    {
        ct.ThrowIfCancellationRequested();
        Report(e);
        bool? same;
        try
        {
            same = await compare(e, right.IsRemote ? new(right, e.RightPath!, left, e.LeftPath!) : new(left, e.LeftPath!, right, e.RightPath!)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException and not ConnectionLostException or UnauthorizedAccessException)
        {
            e.Error = ex.Message;
            same = false;
        }
        if (same == null) return false;
        e.Status = same.Value ? EntryStatus.Same : EntryStatus.Different;
        if (same.Value) e.LeftNewer = e.RightNewer = false;
        return true;
    }

    readonly record struct Pair(FileSource Server, string Path, FileSource Here, string HerePath);

    async Task<bool?> SameHashAsync(FolderEntry e, Pair pair) =>
        await pair.Server.RemoteHashAsync(pair.Path, ct).ConfigureAwait(false) is { } hash
            ? hash.Equals(await HashAsync(pair.Here, pair.HerePath).ConfigureAwait(false), StringComparison.OrdinalIgnoreCase)
            : null;

    async Task<bool?> SameContentAsync(FolderEntry e, Pair pair) => await pair.Server.RemoteMatchesAsync(pair.Path, pair.Here, pair.HerePath, n =>
    {
        read += n;
        if (read - reported >= ReportEvery) Report(e);
    }, ct).ConfigureAwait(false);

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
