using System.Net;
using System.Net.Sockets;

namespace ByteCommander.Core.Vfs;

/// <summary>
/// WebDAV поверх <see cref="HttpClient"/> (ADR-0025). Символьних посилань протокол не показує, а час зміни
/// стандартними засобами не встановлюється.
/// </summary>
public sealed partial class WebDavProvider : IFileProvider, IResumableDownload, IApproximateTime
{
    /// <summary>Тайм-аут запиту без передачі файлу й найбільша відповідь PROPFIND.</summary>
    internal sealed record Limits(TimeSpan Timeout, long MaxListing, int ChunkSize = 10 * 1024 * 1024);

    static readonly Limits Default = new(TimeSpan.FromSeconds(60), 64 * 1024 * 1024);

    readonly HttpClient client;
    readonly Uri server;
    readonly Limits limits;
    bool disposed;

    WebDavProvider(HttpClient client, Uri server, Limits limits)
    {
        this.client = client;
        this.server = server;
        this.limits = limits;
    }

    public bool IsConnected => !disposed;

    /// <summary>Після вивантаження сервер ставить час вивантаження; час джерела приймає лише Nextcloud.</summary>
    bool IApproximateTime.IsTimeApproximate(string path) => !NextcloudAddress.TrySplit(path, out _, out _, out _);

    /// <param name="trustFile">Файл із відбитками сертифікатів, яким користувач довірився.</param>
    /// <exception cref="RemoteTrustException">Сертифікат не пройшов перевірку Windows і ще не прийнятий.</exception>
    /// <exception cref="RemoteAuthException">Вхід відхилено.</exception>
    public static Task<WebDavProvider> ConnectAsync(ConnectionProfile profile, string? password, string trustFile, CancellationToken ct) =>
        ConnectAsync(profile, password, trustFile, Default, ct);

    internal static async Task<WebDavProvider> ConnectAsync(ConnectionProfile profile, string? password, string trustFile, Limits limits,
        CancellationToken ct)
    {
        var scheme = profile.Protocol == RemoteProtocol.WebDavs ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;
        var server = new UriBuilder(scheme, profile.Host, profile.Port).Uri;
        Exception? refused = null;
        var handler = WebDavHandler.Create(profile.Host, profile.Port, trustFile, ex => refused = ex);
        if (profile.User.Length > 0)
        {
            var credential = new NetworkCredential(profile.User, password ?? "");
            handler.Credentials = new CredentialCache { { server, "Basic", credential }, { server, "Digest", credential } };
        }

        var provider = new WebDavProvider(new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan }, server, limits);
        try
        {
            var path = VfsPath.Create(profile.Protocol, "", profile.Host, profile.Port, profile.Directory).Path;
            // Сервер, що прийняв з'єднання й мовчить, не повинен тримати підключення вічно.
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probe.CancelAfter(limits.Timeout);
            using var response = await provider.PropFindAsync(path, 0, probe.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                if (profile.User.Length == 0)
                    throw new IOException("Сервер вимагає вхід: вкажіть користувача в профілі (davs://користувач@сервер).");
                throw new RemoteAuthException("Сервер відхилив вхід.");
            }
            // 404 — сервер є, але каталогу немає: про це скаже перелік. У корені сервера WebDAV може й не бути
            // (Nextcloud): там перевіряються лише сертифікат і вхід.
            bool accepted = response.StatusCode is HttpStatusCode.MultiStatus or HttpStatusCode.NotFound
                            || IsPlainRoot(path, response.StatusCode);
            if (!accepted) throw Failed(path, response);
            return provider;
        }
        catch (Exception ex)
        {
            provider.Dispose();
            if (refused != null) throw refused;
            if (ex is HttpRequestException or SocketException) throw new IOException("Не вдалося підключитися: " + ex.Message, ex);
            if (ex is OperationCanceledException && !ct.IsCancellationRequested) throw new IOException("Сервер не відповідає.", ex);
            throw;
        }
    }

    public async Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct)
    {
        var (self, children) = await QueryAsync(path, 1, ct).ConfigureAwait(false)
                               ?? throw new DirectoryNotFoundException($"{path}: каталог не існує або недоступний.");
        if (!self.IsDirectory) throw new DirectoryNotFoundException($"{path}: це не каталог.");
        return children.Where(WebDavXml.IsPlainName).ToList();
    }

    public async Task<VfsEntry?> StatAsync(string path, CancellationToken ct) =>
        (await QueryAsync(path, 0, ct).ConfigureAwait(false))?.Self;

    /// <summary>У корені сервера WebDAV може й не бути (Nextcloud): тоді сервер відповідає одним із цих кодів.</summary>
    static bool IsPlainRoot(string path, HttpStatusCode status) =>
        path == "/" && status is HttpStatusCode.Found or HttpStatusCode.MovedPermanently or HttpStatusCode.Forbidden
            or HttpStatusCode.MethodNotAllowed;

    /// <summary>Запис і його вміст; null — такого немає.</summary>
    async Task<(VfsEntry Self, List<VfsEntry> Children)?> QueryAsync(string path, int depth, CancellationToken ct)
    {
        (VfsEntry, List<VfsEntry>)? result = null;
        await Guard(path, ct, async token =>
        {
            using var response = await PropFindAsync(path, depth, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return;
            if (depth == 0 && IsPlainRoot(path, response.StatusCode))
            {
                result = (new VfsEntry("", true, 0, default, false), []);
                return;
            }
            if (response.StatusCode != HttpStatusCode.MultiStatus) throw Failed(path, response);
            await using var body = await ReadListingAsync(path, response, token).ConfigureAwait(false);
            result = WebDavXml.Read(body, path);
        }).ConfigureAwait(false);
        return result;
    }

    /// <summary>Читає відповідь із межею під час читання: завелика відхиляється, а не займає всю пам'ять.</summary>
    async Task<MemoryStream> ReadListingAsync(string path, HttpResponseMessage response, CancellationToken ct)
    {
        var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var result = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (result.Length + read > limits.MaxListing) throw new IOException($"{path}: відповідь сервера завелика.");
            result.Write(buffer, 0, read);
        }
        result.Position = 0;
        return result;
    }

    Task<HttpResponseMessage> PropFindAsync(string path, int depth, CancellationToken ct) => SendAsync(path, false, url =>
    {
        var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), url)
        {
            Content = new StringContent(WebDavXml.PropFind, System.Text.Encoding.UTF8, "application/xml"),
        };
        request.Headers.Add("Depth", depth.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return request;
    }, ct, HttpCompletionOption.ResponseHeadersRead);

    /// <summary>Надсилає запит; на переспрямування «той самий шлях зі слешем» (каталоги в Apache) повторює його.</summary>
    async Task<HttpResponseMessage> SendAsync(string path, bool directory, Func<Uri, HttpRequestMessage> create, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var url = Url(path, directory);
        var response = await client.SendAsync(create(url), completion, ct).ConfigureAwait(false);
        if (directory || response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found)
            || response.Headers.Location is not { } location
            || !IsSameWithSlash(url, new Uri(url, location))) return response;
        response.Dispose();
        return await client.SendAsync(create(Url(path, true)), completion, ct).ConfigureAwait(false);
    }

    /// <summary>Сервер кодує спецсимволи по-своєму, тож порівнюються розкодовані шляхи того самого сервера.</summary>
    static bool IsSameWithSlash(Uri url, Uri target) =>
        Uri.Compare(url, target, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0
        && Uri.UnescapeDataString(target.AbsolutePath) == Uri.UnescapeDataString(url.AbsolutePath) + "/";

    Uri Url(string path, bool directory)
    {
        var escaped = string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        if (directory && escaped.Length > 0) escaped += "/";
        return new Uri(server, "/" + escaped);
    }

    public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => DownloadFromAsync(path, 0, destination, ct);

    public Task DownloadFromAsync(string path, long offset, Stream destination, CancellationToken ct) => Guard(path, ct, async token =>
    {
        // Обмежується лише очікування заголовків і бездіяльність, а не тривалість самої передачі.
        using var headers = CancellationTokenSource.CreateLinkedTokenSource(token);
        headers.CancelAfter(limits.Timeout);
        using var response = await SendAsync(path, false, url =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (offset > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, null);
            return request;
        }, headers.Token, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        headers.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
        // Сервер, що не знає Range, віддає весь файл: дописаний до наявного початку, він зіпсував би результат.
        if (offset > 0 && (response.StatusCode == HttpStatusCode.OK
                           || (response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From != offset)))
            throw new NotSupportedException($"{path}: сервер не вміє продовжувати завантаження.");
        if (response.StatusCode != (offset > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)) throw Failed(path, response);
        var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[128 * 1024];
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(limits.Timeout);
            int read = await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
            if (read == 0) return;
            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
    }, timed: false);

    public Task UploadAsync(Stream source, string path, CancellationToken ct) =>
        NeedsChunks(source, path) ? UploadChunkedAsync(source, path, ct) : PutAsync(source, path, ct);

    Task PutAsync(Stream source, string path, CancellationToken ct) => Guard(path, ct, async token =>
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(limits.Timeout);
        // Після останньої порції серверу дається довше: він ще дописує й переносить файл.
        var body = new WebDavUpload(source, stage => idle.CancelAfter(IdleLimit(stage, limits.Timeout * 5)));
        using var request = new HttpRequestMessage(HttpMethod.Put, Url(path, false)) { Content = body };
        // Сервер відповідає на заголовки (вхід, права) ще до того, як піде тіло.
        request.Headers.ExpectContinue = true;
        using var response = await client.SendAsync(request, idle.Token).ConfigureAwait(false);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent))
            throw Failed(path, response);
    }, timed: false);

    /// <summary>Поки порція читається, чекають не сервера: її затримує пауза чи обмеження швидкості.</summary>
    TimeSpan IdleLimit(UploadStage stage, TimeSpan afterBody) => stage switch
    {
        UploadStage.Reading => System.Threading.Timeout.InfiniteTimeSpan,
        UploadStage.Sending => limits.Timeout,
        _ => afterBody,
    };

    public Task CreateDirectoryAsync(string path, CancellationToken ct) => Guard(path, ct, async token =>
    {
        using var response = await SendAsync(path, true, url => new(new HttpMethod("MKCOL"), url), token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Created)
            throw response.StatusCode == HttpStatusCode.MethodNotAllowed ? new IOException($"{path}: вже існує.") : Failed(path, response);
    });

    public async Task DeleteFileAsync(string path, CancellationToken ct)
    {
        var entry = await StatAsync(path, ct).ConfigureAwait(false) ?? throw new FileNotFoundException($"{path}: файл не існує.");
        if (entry.IsDirectory) throw new IOException($"{path}: це каталог.");
        await DeleteAsync(path, false, ct).ConfigureAwait(false);
    }

    /// <summary>DELETE для колекції рекурсивний, тому спершу перевіряється, що вона порожня — разом із дивними іменами.</summary>
    public async Task DeleteDirectoryAsync(string path, CancellationToken ct)
    {
        var (self, children) = await QueryAsync(path, 1, ct).ConfigureAwait(false)
                               ?? throw new DirectoryNotFoundException($"{path}: каталог не існує.");
        if (!self.IsDirectory) throw new IOException($"{path}: це не каталог.");
        if (children.Count > 0) throw new IOException($"{path}: каталог не порожній.");
        await DeleteAsync(path, true, ct).ConfigureAwait(false);
    }

    Task DeleteAsync(string path, bool directory, CancellationToken ct) => Guard(path, ct, async token =>
    {
        using var response = await SendAsync(path, directory, url => new(HttpMethod.Delete, url), token).ConfigureAwait(false);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NoContent)) throw Failed(path, response);
    });

    public async Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct)
    {
        var source = await StatAsync(from, ct).ConfigureAwait(false) ?? throw new FileNotFoundException($"{from}: не існує.");
        var target = await StatAsync(to, ct).ConfigureAwait(false);
        if (target != null && !overwrite) throw new IOException($"{to}: вже існує.");
        // MOVE поверх колекції видалив би її з усім вмістом.
        if (target is { IsDirectory: true }) throw new IOException($"{to}: на цьому місці вже є каталог.");

        await Guard(to, ct, async token =>
        {
            using var response = await SendAsync(from, source.IsDirectory, url =>
            {
                var request = new HttpRequestMessage(new HttpMethod("MOVE"), url);
                request.Headers.Add("Destination", Url(to, source.IsDirectory).AbsoluteUri);
                request.Headers.Add("Overwrite", overwrite ? "T" : "F");
                return request;
            }, token).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.NoContent)) throw Failed(to, response);
        }).ConfigureAwait(false);
    }

    static IOException Failed(string path, HttpResponseMessage response) => response.StatusCode == HttpStatusCode.Forbidden
        ? new RemoteAccessDeniedException(path + ": доступ заборонено.") : new IOException(path + ": " + response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "сервер вимагає вхід.",
            HttpStatusCode.NotFound => "не існує.",
            HttpStatusCode.Conflict => "немає батьківського каталогу.",
            HttpStatusCode.MethodNotAllowed => "сервер не підтримує тут WebDAV.",
            HttpStatusCode.PreconditionFailed => "вже існує.",
            HttpStatusCode.Locked => "файл заблоковано на сервері.",
            HttpStatusCode.InsufficientStorage => "на сервері бракує місця.",
            HttpStatusCode.MovedPermanently or HttpStatusCode.Found =>
                "сервер переспрямовує на " + response.Headers.Location + "; вкажіть цю адресу в профілі.",
            _ => $"відповідь сервера {(int)response.StatusCode} {response.ReasonPhrase}.",
        });

    /// <param name="timed">Обмежити всю операцію 60 секундами (для передачі файлів — ні).</param>
    async Task Guard(string path, CancellationToken ct, Func<CancellationToken, Task> action, bool timed = true)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timed) linked.CancelAfter(limits.Timeout);
        try
        {
            ct.ThrowIfCancellationRequested();
            await action(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ConnectionLostException($"{path}: сервер не відповідає.", ex);
        }
        catch (Exception ex) when (ConnectionLostException.IsCause(ex))
        {
            throw new ConnectionLostException($"{path}: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
        // Некоректною може бути й сама відповідь, і адреса в ній.
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException)
        {
            throw new IOException($"{path}: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
    }

    public void Dispose()
    {
        disposed = true;
        client.Dispose();
    }
}
