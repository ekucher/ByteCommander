using System.Net;

namespace ByteCommander.Core.Vfs;

/// <summary>Тіло PUT з чужого потоку: не закриває його й може надіслатися повторно після запиту входу.</summary>
sealed class WebDavUpload(Stream source) : HttpContent
{
    readonly long start = source.CanSeek ? source.Position : 0;

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        if (source.CanSeek) source.Position = start;
        return source.CopyToAsync(stream, 128 * 1024, cancellationToken);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = source.CanSeek ? source.Length - start : 0;
        return source.CanSeek;
    }
}
