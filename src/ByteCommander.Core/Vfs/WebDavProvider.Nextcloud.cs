using System.Globalization;
using System.Net;
using System.Text;

namespace ByteCommander.Core.Vfs;

/// <summary>
/// Те, що Nextcloud уміє понад WebDAV (ADR-0026): великі файли частинами та час зміни. Вмикається для шляхів у
/// <c>/remote.php/dav/files/користувач</c>.
/// </summary>
public sealed partial class WebDavProvider
{
    /// <summary>Найбільша кількість частин, яку приймає Nextcloud.</summary>
    const int MaxChunks = 10_000;

    bool NeedsChunks(Stream source, string path) =>
        source.CanSeek && source.Length - source.Position > limits.ChunkSize
        && NextcloudAddress.TrySplit(path, out _, out _, out var rest) && rest.Length > 0;

    /// <summary>Тимчасова тека частин, PUT кожної й MOVE «.file» на місце призначення.</summary>
    async Task UploadChunkedAsync(Stream source, string path, CancellationToken ct)
    {
        NextcloudAddress.TrySplit(path, out var prefix, out var userId, out _);
        var folder = $"{prefix}/remote.php/dav/uploads/{userId}/bytecommander-{Guid.NewGuid():N}";
        var target = Url(path, false).AbsoluteUri;
        long start = source.Position, total = source.Length - start;
        long size = Math.Max(limits.ChunkSize, (total + MaxChunks - 2) / (MaxChunks - 1));

        HttpRequestMessage Request(HttpMethod method, string at)
        {
            var request = new HttpRequestMessage(method, Url(at, false));
            request.Headers.Add("Destination", target);
            request.Headers.Add("OC-Total-Length", total.ToString(CultureInfo.InvariantCulture));
            return request;
        }

        await Guard(path, ct, async token =>
        {
            using var request = Request(new HttpMethod("MKCOL"), folder);
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.Created) throw Failed(path, response);
        }).ConfigureAwait(false);

        bool done = false;
        try
        {
            for (int number = 1; (number - 1) * size < total; number++)
            {
                long offset = start + (number - 1) * size;
                source.Position = offset;
                await Guard(path, ct, async token =>
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                    idle.CancelAfter(limits.Timeout);
                    using var request = Request(HttpMethod.Put, folder + "/" + number.ToString("D5", CultureInfo.InvariantCulture));
                    request.Content = new WebDavUpload(source, stage => idle.CancelAfter(IdleLimit(stage, limits.Timeout)),
                        Math.Min(size, start + total - offset));
                    request.Headers.ExpectContinue = true;
                    using var response = await client.SendAsync(request, idle.Token).ConfigureAwait(false);
                    if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent))
                        throw Failed(path, response);
                }, timed: false).ConfigureAwait(false);
            }

            await Guard(path, ct, async token =>
            {
                // Сервер складає файл із частин: чекати доводиться довше, ніж на звичайний запит.
                using var assembling = CancellationTokenSource.CreateLinkedTokenSource(token);
                assembling.CancelAfter(limits.Timeout * 5);
                using var request = Request(new HttpMethod("MOVE"), folder + "/.file");
                using var response = await client.SendAsync(request, assembling.Token).ConfigureAwait(false);
                if (response.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.NoContent)) throw Failed(path, response);
            }, timed: false).ConfigureAwait(false);
            done = true;
        }
        finally
        {
            if (!done) await DiscardAsync(folder).ConfigureAwait(false);
        }
    }

    /// <summary>Прибирає частини невдалої передачі; якщо не вийшло, сервер зробить це сам за добу.</summary>
    async Task DiscardAsync(string folder)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = await client.DeleteAsync(Url(folder, false), limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            System.Diagnostics.Trace.TraceWarning($"Частини передачі {folder} не прибрано: {ex.Message}");
        }
    }

    /// <summary>У звичайному WebDAV час зміни захищений сервером; Nextcloud приймає його через PROPPATCH.</summary>
    public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct)
    {
        long seconds = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        if (seconds <= 0 || !NextcloudAddress.TrySplit(path, out _, out _, out var rest) || rest.Length == 0)
            return Task.CompletedTask;
        var body = "<?xml version=\"1.0\"?><d:propertyupdate xmlns:d=\"DAV:\"><d:set><d:prop><d:lastmodified>"
                   + seconds.ToString(CultureInfo.InvariantCulture) + "</d:lastmodified></d:prop></d:set></d:propertyupdate>";
        return Guard(path, ct, async token =>
        {
            using var response = await SendAsync(path, false, url => new(new HttpMethod("PROPPATCH"), url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/xml"),
            }, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.MultiStatus) throw Failed(path, response);
        });
    }
}
