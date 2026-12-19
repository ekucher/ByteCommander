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

        public Server(string? body)
        {
            listener.Start();
            _ = Run(body);
        }

        public List<string> Requests { get; } = [];

        public ConnectionProfile Profile => new()
        {
            Protocol = RemoteProtocol.WebDav,
            Host = "127.0.0.1",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
        };

        async Task Run(string? body)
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
                    while (!head.ToString().Contains("</propfind>", StringComparison.Ordinal))
                    {
                        int read = await stream.ReadAsync(buffer, stop.Token);
                        if (read == 0) break;
                        head.Append(Encoding.UTF8.GetString(buffer, 0, read));
                    }
                    lock (Requests) Requests.Add(head.ToString());
                    if (body == null) continue;
                    var bytes = Encoding.UTF8.GetBytes(body);
                    var header = $"HTTP/1.1 207 Multi-Status\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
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

    [Fact]
    public async Task Oversized_listing_is_refused()
    {
        using var server = new Server(Listing(100_000));
        using var provider = await Connect(server, TimeSpan.FromSeconds(10));

        var error = await Assert.ThrowsAsync<IOException>(() => provider.ListAsync("/", CancellationToken.None));

        Assert.Contains("завелика", error.Message);
    }
}
