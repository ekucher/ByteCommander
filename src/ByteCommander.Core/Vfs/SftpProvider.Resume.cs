using Renci.SshNet.Sftp;

namespace ByteCommander.Core.Vfs;

public sealed partial class SftpProvider : IResumableDownload, IResumableUpload
{
    const int BlockSize = 64 * 1024, Lanes = 16;

    public Task DownloadFromAsync(string path, long offset, Stream destination, CancellationToken ct) => Guard(path, async () =>
    {
        await using var source = await client.OpenAsync(path, FileMode.Open, FileAccess.Read, ct).ConfigureAwait(false);
        source.Seek(offset, SeekOrigin.Begin);
        await source.CopyToAsync(destination, 256 * 1024, ct).ConfigureAwait(false);
    });

    /// <summary>
    /// SftpFileStream чекає відповіді на кожен запис, і на далекому сервері дописування було б у десятки разів
    /// повільнішим за звичайне вивантаження. Тому кілька дескрипторів одного файлу пишуть сусідні блоки одночасно.
    /// </summary>
    public Task AppendAsync(Stream source, string path, long offset, CancellationToken ct) => Guard(path, async () =>
    {
        // Блоки перерваного дописування могли лягти не по порядку: останні переписуються.
        offset = Math.Max(0, offset - (long)BlockSize * Lanes);
        source.Position = offset;

        var lanes = new List<SftpFileStream>();
        var writes = new Task[Lanes];
        Array.Fill(writes, Task.CompletedTask);
        try
        {
            for (int i = 0; i < Lanes; i++)
                lanes.Add(await client.OpenAsync(path, FileMode.Open, FileAccess.Write, ct).ConfigureAwait(false));
            var buffers = lanes.Select(_ => new byte[BlockSize]).ToArray();
            for (int lane = 0; ; lane = (lane + 1) % Lanes)
            {
                await writes[lane].ConfigureAwait(false);
                int read = await source.ReadAtLeastAsync(buffers[lane], BlockSize, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                if (read == 0) break;
                writes[lane] = WriteAsync(lanes[lane], buffers[lane].AsMemory(0, read), offset, ct);
                offset += read;
            }
            await Task.WhenAll(writes).ConfigureAwait(false);
        }
        finally
        {
            // Дескриптор не можна закривати, поки в нього пишуть; причину збою вже несе основний виняток.
            await Task.WhenAll(writes).ContinueWith(t => t.Exception, TaskScheduler.Default).ConfigureAwait(false);
            foreach (var lane in lanes) await lane.DisposeAsync().ConfigureAwait(false);
        }
    });

    static async Task WriteAsync(SftpFileStream file, ReadOnlyMemory<byte> block, long offset, CancellationToken ct)
    {
        file.Seek(offset, SeekOrigin.Begin);
        await file.WriteAsync(block, ct).ConfigureAwait(false);
        await file.FlushAsync(ct).ConfigureAwait(false);
    }
}
