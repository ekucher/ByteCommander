using System.Net;
using System.Net.Sockets;
using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Справжній FluentFTP проти сервера, що обриває зв’язок, відмовляє чи віддає більше, ніж просили.</summary>
public sealed class FtpDropTests : IDisposable
{
    readonly Server server = new();

    public void Dispose() => server.Dispose();

    // Обрив FluentFTP помічає лише після тайм-ауту читання.
    Task<FtpProvider> Connect() => FtpProvider.ConnectAsync(new ConnectionProfile
    {
        Protocol = RemoteProtocol.Ftp,
        Host = "127.0.0.1",
        Port = server.Port,
        User = "u",
        Auth = RemoteAuth.Password,
    }, "p", Path.Combine(Path.GetTempPath(), "bc-no-certificates"), TimeSpan.FromSeconds(1), default);

    [Fact]
    public async Task Listing_works()
    {
        using var ftp = await Connect();
        var entry = Assert.Single(await ftp.ListAsync("/", default));
        Assert.Equal(("f.txt", 5L), (entry.Name, entry.Size));
    }

    [Theory]
    [InlineData("LIST")]
    [InlineData("EPSV")]
    [InlineData("CWD")]
    public async Task Dropped_connection_is_told_from_a_refusal(string command)
    {
        using var ftp = await Connect();
        server.Drop = command;
        await Assert.ThrowsAsync<ConnectionLostException>(() => ftp.ListAsync("/d", default));
    }

    [Fact]
    public async Task Dropped_download_is_told_from_a_refusal()
    {
        using var ftp = await Connect();
        server.Drop = "RETR";
        await Assert.ThrowsAsync<ConnectionLostException>(() => ftp.DownloadAsync("/f.txt", new MemoryStream(), default));
    }

    [Theory]
    [InlineData("550 Permission denied.", true)]
    [InlineData("226 Transfer done (but failed to open directory).", true)]
    [InlineData("226 Directory send OK.", false)]
    [InlineData("550 No files found.", false)]
    public async Task Refused_listing_is_not_an_empty_folder(string reply, bool refused)
    {
        using var ftp = await Connect();
        server.ListReply = reply;
        if (refused) Assert.IsNotType<ConnectionLostException>(await Assert.ThrowsAsync<IOException>(() => ftp.ListAsync("/d", default)));
        else Assert.Empty(await ftp.ListAsync("/d", default));
    }

    /// <summary>Файл лишився під резервним іменем, і дізнатися про це можна тільки з помилки.</summary>
    [Fact]
    public async Task Replacing_broken_halfway_names_the_backup()
    {
        using var ftp = await Connect();
        server.Files = ["f.txt", "g.txt"];
        server.DropOnRename = 3;   // відмова замінити наявний, старий — у резерв, обрив на новому

        var error = await Assert.ThrowsAnyAsync<IOException>(() => ftp.RenameAsync("/g.txt", "/f.txt", true, default));

        Assert.Contains("попередній файл лишився як /f.txt.bc-old-", error.Message);
    }

    /// <summary>Сервер віддав усе й підтвердив «226», тож FluentFTP вважає обрізане завантаження вдалим.</summary>
    [Fact]
    public async Task File_over_the_limit_is_never_returned_cut()
    {
        server.Content = new byte[70_000];
        using var connections = new ConnectionManager(async (_, _, _) => await Connect(), new NoSecrets(), new NoPrompts(), []);
        connections.Use(new ConnectionProfile { Protocol = RemoteProtocol.Ftp, Host = "one", Port = 21, User = "u" }, "p");
        var address = VfsPath.Parse("ftp://u@one/");

        await using var small = FileSource.Remote(connections, address, 69_999);
        var error = await Assert.ThrowsAsync<IOException>(() => small.OpenReadAsync("/f.txt", default).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("завеликий", error.Message);

        await using var enough = FileSource.Remote(connections, address, 70_000);
        Assert.Equal(70_000, (await enough.OpenReadAsync("/f.txt", default)).Length);
    }

    sealed class NoSecrets : IRemoteSecretStore
    {
        public string? Read(string key) => null;
        public void Write(string key, string secret) { }
        public void Delete(string key) { }
    }

    sealed class NoPrompts : IRemoteInteraction
    {
        public SecretAnswer? AskSecret(string prompt, bool retry) => null;
        public bool Trust(string question) => false;
    }

    /// <summary>Рівно стільки FTP, скільки треба для входу, переліку й завантаження.</summary>
    sealed class Server : IDisposable
    {
        readonly TcpListener control = new(IPAddress.Loopback, 0);

        public Server()
        {
            control.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)control.LocalEndpoint).Port;
        /// <summary>Команда, на якій зв’язок обривається.</summary>
        public string? Drop { get; set; }
        public string[] Files { get; set; } = ["f.txt"];
        /// <summary>На якому за рахунком перейменуванні зникнути назавжди; перше сервер відхиляє.</summary>
        public int DropOnRename { get; set; }
        int renames;
        /// <summary>Відмова замість переліку або, якщо це 226, — кінець порожнього переліку.</summary>
        public string? ListReply { get; set; }
        public byte[] Content { get; set; } = "вміст"u8.ToArray()[..5];

        public void Dispose() => control.Stop();

        async Task AcceptAsync()
        {
            try
            {
                while (true) _ = ServeAsync(await control.AcceptTcpClientAsync());
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // Тест закінчився.
            }
        }

        async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            using var data = new TcpListener(IPAddress.Loopback, 0);
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            Task Reply(string text) => stream.WriteAsync(Encoding.UTF8.GetBytes(text + "\r\n")).AsTask();
            try
            {
                await Reply("220 ready");
                while (await reader.ReadLineAsync() is { } line)
                {
                    var command = line.Split(' ')[0].ToUpperInvariant();
                    if (command == "RNTO" && ++renames == DropOnRename) Drop = "RNFR";
                    if (command == Drop || (command == "RNTO" && renames == DropOnRename))
                    {
                        client.Client.LingerState = new LingerOption(true, 0);   // RST, як при зникненні сервера
                        return;
                    }
                    switch (command)
                    {
                        case "USER": await Reply("331 password"); break;
                        case "PASS": await Reply("230 in"); break;
                        case "FEAT": await Reply("211-Features\r\n UTF8\r\n EPSV\r\n SIZE\r\n211 End"); break;
                        case "SYST": await Reply("215 UNIX Type: L8"); break;
                        case "PWD": await Reply("257 \"/\" current"); break;
                        case "SIZE": await Reply("213 " + Content.Length); break;
                        case "EPSV":
                            data.Start();
                            await Reply($"229 Entering Extended Passive Mode (|||{((IPEndPoint)data.LocalEndpoint).Port}|)");
                            break;
                        case "RNFR": await Reply("350 ready"); break;
                        case "RNTO": await Reply(renames == 1 ? "553 exists" : "250 renamed"); break;
                        case "LIST" when ListReply?.StartsWith("226", StringComparison.Ordinal) == true: await Send([], ListReply); break;
                        case "LIST" when ListReply != null: await Reply(ListReply); break;
                        case "LIST": await Send(Encoding.UTF8.GetBytes(string.Concat(Files.Select(f => $"-rw-r--r-- 1 u u {Content.Length} Jan 01 2024 {f}\r\n")))); break;
                        case "RETR": await Send(Content); break;
                        case "QUIT": await Reply("221 bye"); return;
                        default: await Reply("200 ok"); break;
                    }
                }
            }
            catch (IOException)
            {
                // Клієнт закрив з’єднання.
            }

            async Task Send(byte[] bytes, string done = "226 done")
            {
                await Reply("150 sending");
                using (var channel = await data.AcceptTcpClientAsync())
                {
                    try { await channel.GetStream().WriteAsync(bytes); }
                    catch (IOException) { /* клієнт не дочитав */ }
                }
                await Reply(done);
            }
        }
    }
}
