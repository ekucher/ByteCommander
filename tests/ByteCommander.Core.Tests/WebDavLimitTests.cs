using System.Net;
using System.Net.Sockets;
using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Поведінка провайдера з незручним сервером: мовчання, завелика відповідь, тип запиту.</summary>
public sealed class WebDavLimitTests
{
    /// <summary>Мінімальний HTTP-сервер: на кожне з'єднання читає заголовки й відповідає або мовчить.</summary>
    sealed class Server : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly CancellationTokenSource stop = new();

        /// <param name="body">Тіло відповіді 207; null — мовчати.</param>
        /// <param name="status">Інший рядок стану замість 207.</param>
        /// <param name="answerOnly">Відповідати лише на цей метод, на інші мовчати.</param>
        public Server(string? body, string status = "207 Multi-Status", string? answerOnly = null)
        {
            listener.Start();
            _ = Run(body, status, answerOnly);
        }

        public List<string> Requests { get; } = [];

        public ConnectionProfile Profile => new()
        {
            Protocol = RemoteProtocol.WebDav,
            Host = "127.0.0.1",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
        };

        async Task Run(string? body, string status, string? answerOnly)
        {
            var open = new List<TcpClient>();
            try
            {
                while (true)
                {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    open.Add(client);
                    var stream = client.GetStream();
                    var head = new StringBuilder();
                    var buffer = new byte[4096];
                    bool Complete() => head.ToString() is var text && text.Contains("\r\n\r\n", StringComparison.Ordinal)
                        && (!text.StartsWith("PROPFIND", StringComparison.Ordinal) || text.Contains("</propfind>", StringComparison.Ordinal));
                    while (!Complete())
                    {
                        int read = await stream.ReadAsync(buffer, stop.Token);
                        if (read == 0) break;
                        head.Append(Encoding.UTF8.GetString(buffer, 0, read));
                    }
                    lock (Requests) Requests.Add(head.ToString());
                    if (body == null || (answerOnly != null && !head.ToString().StartsWith(answerOnly, StringComparison.Ordinal))) continue;
                    var bytes = Encoding.UTF8.GetBytes(body);
                    var header = $"HTTP/1.1 {status}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header), stop.Token);
                    await stream.WriteAsync(bytes, stop.Token);
                    client.Close();
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
            {
                // Тест закінчився або клієнт розірвав з'єднання.
            }
            finally
            {
                foreach (var client in open) client.Dispose();
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
        }
    }

    static string Listing(int padding) =>
        "<D:multistatus xmlns:D=\"DAV:\"><D:response><D:href>/</D:href><D:propstat><D:prop><D:resourcetype><D:collection/>"
        + "</D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>"
        + new string(' ', padding) + "</D:multistatus>";

    static Task<WebDavProvider> Connect(Server server, TimeSpan timeout, long maxListing = 4096) =>
        WebDavProvider.ConnectAsync(server.Profile, null, "unused", new WebDavProvider.Limits(timeout, maxListing), CancellationToken.None);

    [Fact]
    public async Task Silent_server_does_not_hold_the_connection_forever()
    {
        using var server = new Server(null);

        var error = await Assert.ThrowsAsync<IOException>(() => Connect(server, TimeSpan.FromMilliseconds(500)));

        Assert.Contains("не відповідає", error.Message);
    }

    [Fact]
    public async Task PropFind_is_sent_as_xml()
    {
        using var server = new Server(Listing(0));

        using var provider = await Connect(server, TimeSpan.FromSeconds(10));

        Assert.Contains("Content-Type: application/xml", server.Requests[0], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("302 Found")]
    [InlineData("405 Method Not Allowed")]
    [InlineData("403 Forbidden")]
    public async Task Root_without_WebDav_does_not_fail_the_connection(string status)
    {
        using var server = new Server("", status);

        using var provider = await Connect(server, TimeSpan.FromSeconds(10));

        Assert.True(provider.IsConnected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transfer_to_a_silent_server_ends_with_an_error(bool upload)
    {
        using var server = new Server(Listing(0), answerOnly: "PROPFIND");
        // Та сама межа діє й на підключення, де сервер відповідає: перший запит на завантаженому CI не вкладався в 0,5 с.
        using var provider = await Connect(server, TimeSpan.FromSeconds(3));
        using var data = new MemoryStream(upload ? new byte[32 * 1024 * 1024] : []);

        var error = await Assert.ThrowsAsync<IOException>(() => upload
            ? provider.UploadAsync(data, "/f", CancellationToken.None)
            : provider.DownloadAsync("/f", data, CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Contains("не відповідає", error.Message);
    }

    [Fact]
    public async Task Unsaved_address_is_probed_at_the_requested_path()
    {
        ConnectionProfile? used = null;
        using var manager = new ConnectionManager((profile, _, _) =>
        {
            used = profile;
            return Task.FromResult<IFileProvider>(new VfsMemoryProvider());
        }, new NoSecrets(), new Cancel(), []);

        using var lease = await manager.RentAsync(VfsPath.Parse("davs://cloud/remote.php/dav"), CancellationToken.None);

        Assert.Equal("/remote.php/dav", used!.Directory);
    }

    sealed class NoSecrets : IRemoteSecretStore
    {
        public string? Read(string key) => null;
        public void Write(string key, string secret) { }
        public void Delete(string key) { }
    }

    sealed class Cancel : IRemoteInteraction
    {
        public SecretAnswer? AskSecret(string prompt, bool retry) => null;
        public bool Trust(string question) => false;
    }

    [Fact]
    public async Task Oversized_listing_is_refused()
    {
        using var server = new Server(Listing(100_000));
        using var provider = await Connect(server, TimeSpan.FromSeconds(10));

        var error = await Assert.ThrowsAsync<IOException>(() => provider.ListAsync("/", CancellationToken.None));

        Assert.Contains("завелика", error.Message);
    }
}
