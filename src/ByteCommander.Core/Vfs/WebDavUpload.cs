using System.Net;

namespace ByteCommander.Core.Vfs;

/// <summary>Тіло PUT з чужого потоку: не закриває його й може надіслатися повторно після запиту входу.</summary>
/// <param name="progress">Викликається після кожної порції (false) і після всього тіла (true).</param>
/// <param name="limit">Скільки байтів узяти з потоку (частина файлу); null — до кінця.</param>
sealed class WebDavUpload(Stream source, Action<bool> progress, long? limit = null) : HttpContent
{
    readonly long start = source.CanSeek ? source.Position : 0;

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        if (source.CanSeek) source.Position = start;
        var buffer = new byte[128 * 1024];
        long left = limit ?? long.MaxValue;
        int read;
        while (left > 0 && (read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken)
                   .ConfigureAwait(false)) > 0)
        {
            left -= read;
            progress(false);
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        progress(true);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = limit ?? (source.CanSeek ? source.Length - start : 0);
        return limit != null || source.CanSeek;
    }
}
