using System.Net;

namespace ByteCommander.Core.Vfs;

/// <summary>Що зараз робить <see cref="WebDavUpload"/>.</summary>
enum UploadStage { Reading, Sending, Sent }

/// <summary>Тіло PUT з чужого потоку: не закриває його й може надіслатися повторно після запиту входу.</summary>
/// <param name="progress">Викликається перед читанням і перед надсиланням кожної порції та після всього тіла.</param>
/// <param name="limit">Скільки байтів узяти з потоку (частина файлу); null — до кінця.</param>
sealed class WebDavUpload(Stream source, Action<UploadStage> progress, long? limit = null) : HttpContent
{
    readonly long start = source.CanSeek ? source.Position : 0;

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        if (source.CanSeek) source.Position = start;
        var buffer = new byte[128 * 1024];
        long left = limit ?? long.MaxValue;
        while (left > 0)
        {
            progress(UploadStage.Reading);
            int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            left -= read;
            progress(UploadStage.Sending);
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        progress(UploadStage.Sent);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = limit ?? (source.CanSeek ? source.Length - start : 0);
        return limit != null || source.CanSeek;
    }
}
