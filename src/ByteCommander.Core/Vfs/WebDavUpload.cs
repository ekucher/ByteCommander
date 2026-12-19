using System.Net;

namespace ByteCommander.Core.Vfs;

/// <summary>Тіло PUT з чужого потоку: не закриває його й може надіслатися повторно після запиту входу.</summary>
/// <param name="progress">Викликається після кожної порції (false) і після всього тіла (true).</param>
sealed class WebDavUpload(Stream source, Action<bool> progress) : HttpContent
{
    readonly long start = source.CanSeek ? source.Position : 0;

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        if (source.CanSeek) source.Position = start;
        var buffer = new byte[128 * 1024];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            progress(false);
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        progress(true);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = source.CanSeek ? source.Length - start : 0;
        return source.CanSeek;
    }
}
