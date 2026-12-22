using System.Net;
using System.Net.Sockets;
using ByteCommander.Core.Vfs;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ByteCommander.Core.Tests;

/// <summary>
/// Тести зі справжніми серверами; без змінних середовища позначаються пропущеними. Формат — «ключ=значення;…»:
/// <code>
/// BC_TEST_SFTP=host=127.0.0.1;port=22022;user=u;key=C:\keys\id;root=/tmp/bc;passkey=C:\keys\id2;passphrase=…
/// BC_TEST_FTP=host=127.0.0.1;port=22121;user=u;password=…;root=/;sftproot=/tmp/ftproot;tlsport=22321
/// </code>
/// «root» — наявний каталог для тимчасових даних. «sftproot» — той самий каталог FTP, як його бачить SFTP-сервер
/// (щоб створювати символьні посилання). Вхід на SFTP — лише тестовим ключем без агента.
/// </summary>
internal sealed class VfsStand
{
    readonly Dictionary<string, string> values;

    VfsStand(string text) => values = text.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(p => p.Split('=', 2)).ToDictionary(p => p[0].Trim(), p => p[1], StringComparer.OrdinalIgnoreCase);

    public static VfsStand Require(string variable)
    {
        var text = Environment.GetEnvironmentVariable(variable);
        return new VfsStand(text ?? throw new InvalidOperationException($"Задайте {variable}."));
    }

    public string this[string key] => values.TryGetValue(key, out var v) ? v : throw new InvalidOperationException($"Бракує «{key}».");

    public ConnectionProfile Profile(RemoteProtocol protocol, RemoteAuth auth, string portKey = "port") => new()
    {
        Protocol = protocol,
        Host = this["host"],
        Port = int.Parse(this[portKey], System.Globalization.CultureInfo.InvariantCulture),
        User = this["user"],
        Auth = auth,
        KeyPath = auth == RemoteAuth.KeyFile ? this["key"] : "",
    };

    /// <summary>Підключення SFTP тестовим ключем; невідомий ключ сервера приймається.</summary>
    public static async Task<SftpProvider> ConnectSftp(ConnectionProfile profile, string? secret, KnownHosts hosts)
    {
        try
        {
            return await SftpProvider.ConnectAsync(profile, secret, hosts, CancellationToken.None);
        }
        catch (RemoteTrustException ex)
        {
            ex.Accept();
            return await SftpProvider.ConnectAsync(profile, secret, hosts, CancellationToken.None);
        }
    }

    /// <summary>Окремий клієнт SSH.NET для того, чого провайдер не вміє: посилання й права.</summary>
    public async Task<SftpClient> RawSftp()
    {
        var client = new SftpClient(this["host"], int.Parse(this["port"], System.Globalization.CultureInfo.InvariantCulture),
            this["user"], new PrivateKeyFile(this["key"]));
        await client.ConnectAsync(CancellationToken.None);
        return client;
    }

    /// <summary>
    /// OpenSSH міняє аргументи SYMLINK місцями відносно стандарту, тож порядок перевіряється за результатом.
    /// </summary>
    public static void Symlink(SftpClient client, string target, string link)
    {
        client.SymbolicLink(target, link);
        if (!client.ListDirectory(link[..link.LastIndexOf('/')]).Any(f => f.FullName.EndsWith(link[link.LastIndexOf('/')..], StringComparison.Ordinal)))
            throw new InvalidOperationException($"Посилання {link} не створилося.");
    }

    /// <summary>Рекурсивно прибирає каталог тесту, не переходячи за посиланнями.</summary>
    public static async Task Remove(IFileProvider provider, string path)
    {
        foreach (var entry in await provider.ListAsync(path, CancellationToken.None))
        {
            var child = path + "/" + entry.Name;
            if (entry.IsDirectory && !entry.IsLink) await Remove(provider, child);
            else await provider.DeleteFileAsync(child, CancellationToken.None);
        }
        await provider.DeleteDirectoryAsync(path, CancellationToken.None);
    }
}

internal sealed class VfsTemp : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("bc-vfs-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() => Directory.Delete(Path, true);
}

[VfsRequires("BC_TEST_SFTP", "host", "port", "user", "key", "root")]
public sealed class VfsSftpContractTests : VfsProviderContract
{
    private protected override async Task<VfsSandbox> OpenAsync()
    {
        var stand = VfsStand.Require("BC_TEST_SFTP");
        var temp = new VfsTemp();
        var provider = await VfsStand.ConnectSftp(stand.Profile(RemoteProtocol.Sftp, RemoteAuth.KeyFile), null,
            new KnownHosts(temp.File("known_hosts")));
        var root = stand["root"].TrimEnd('/') + "/t-" + Guid.NewGuid().ToString("N");
        await provider.CreateDirectoryAsync(root, None);
        var raw = await stand.RawSftp();
        return new VfsSandbox(provider, root)
        {
            Link = (target, link) =>
            {
                VfsStand.Symlink(raw, target, link);
                return Task.CompletedTask;
            },
            Cleanup = async () =>
            {
                // Помилка прибирання не повинна ховати помилку самого тесту.
                try { await VfsStand.Remove(provider, root); }
                catch (IOException) { }
                finally
                {
                    raw.Dispose();
                    temp.Dispose();
                }
            },
        };
    }

    /// <summary>Блоки перерваного дописування лягають не по порядку: розмір уже повний, а всередині лишилася дірка.</summary>
    [VfsFact]
    public async Task Append_repairs_a_hole_left_by_an_interrupted_append()
    {
        await using var box = await OpenAsync();
        var data = new byte[5 * 1024 * 1024 + 123];
        new Random(8).NextBytes(data);
        var broken = data.ToArray();
        Array.Clear(broken, data.Length - 500_000, 64 * 1024);
        await box.Provider.UploadAsync(new MemoryStream(broken), box.At("part"), None);

        await ((IResumableUpload)box.Provider).AppendAsync(new MemoryStream(data), box.At("part"), data.Length, None);

        Assert.Equal(data, await Bytes(box, "part"));
    }

    [VfsTheory]
    [InlineData(0b111_101_101)] // 755
    [InlineData(0b110_100_000)] // 640
    public async Task Overwrite_keeps_permissions_of_replaced_file(int bits)
    {
        await using var box = await OpenAsync();
        var stand = VfsStand.Require("BC_TEST_SFTP");
        using var raw = await stand.RawSftp();
        await Upload(box, "script.sh", "old");
        await Upload(box, "script.part", "new");
        short mode = short.Parse(Convert.ToString(bits, 8), System.Globalization.CultureInfo.InvariantCulture);
        raw.ChangePermissions(box.At("script.sh"), mode);
        await box.Provider.RenameAsync(box.At("script.part"), box.At("script.sh"), true, None);
        var a = raw.GetAttributes(box.At("script.sh"));
        bool[] actual =
        [
            a.OwnerCanRead, a.OwnerCanWrite, a.OwnerCanExecute,
            a.GroupCanRead, a.GroupCanWrite, a.GroupCanExecute,
            a.OthersCanRead, a.OthersCanWrite, a.OthersCanExecute,
        ];
        Assert.Equal(Enumerable.Range(0, 9).Select(i => (bits & (1 << (8 - i))) != 0), actual);
        Assert.Equal("new", await Text(box, "script.sh"));
    }
}

[VfsRequires("BC_TEST_SFTP", "host", "port", "user", "key", "passkey", "passphrase")]
public sealed class VfsSftpLoginTests
{
    static CancellationToken None => CancellationToken.None;

    [VfsFact]
    public async Task Unknown_host_key_is_refused_until_accepted()
    {
        var stand = VfsStand.Require("BC_TEST_SFTP");
        using var temp = new VfsTemp();
        var hosts = new KnownHosts(temp.File("known_hosts"));
        var profile = stand.Profile(RemoteProtocol.Sftp, RemoteAuth.KeyFile);

        var refused = await Assert.ThrowsAsync<RemoteTrustException>(() => SftpProvider.ConnectAsync(profile, null, hosts, None));
        Assert.Contains("SHA256:", refused.Message);
        Assert.False(File.Exists(temp.File("known_hosts")));

        refused.Accept();
        using var provider = await SftpProvider.ConnectAsync(profile, null, hosts, None);
        Assert.True(provider.IsConnected);
        Assert.Single(File.ReadAllLines(temp.File("known_hosts")));
    }

    [VfsFact]
    public async Task Changed_host_key_blocks_connection()
    {
        var stand = VfsStand.Require("BC_TEST_SFTP");
        using var temp = new VfsTemp();
        var hosts = new KnownHosts(temp.File("known_hosts"));
        var profile = stand.Profile(RemoteProtocol.Sftp, RemoteAuth.KeyFile);
        foreach (var type in (string[])["ssh-ed25519", "ssh-rsa", "ecdsa-sha2-nistp256"])
            hosts.Add(profile.Host, profile.Port, VfsKnownHostsTests.Key(type, 9));

        var error = await Assert.ThrowsAnyAsync<IOException>(() => SftpProvider.ConnectAsync(profile, null, hosts, None));
        Assert.IsNotType<RemoteTrustException>(error);
        Assert.Contains("ЗМІНИВСЯ", error.Message);
    }

    [VfsFact]
    public async Task Known_key_type_is_requested_from_server()
    {
        var stand = VfsStand.Require("BC_TEST_SFTP");
        using var temp = new VfsTemp();
        var first = new KnownHosts(temp.File("first"));
        var profile = stand.Profile(RemoteProtocol.Sftp, RemoteAuth.KeyFile);
        (await VfsStand.ConnectSftp(profile, null, first)).Dispose();
        // Відомий лише RSA-ключ (стенд має і ed25519, і RSA): сервер має показати саме його.
        var rsa = await ServerKey(profile, "rsa-sha2-512");
        var hosts = new KnownHosts(temp.File("rsa"));
        hosts.Add(profile.Host, profile.Port, rsa);
        using var provider = await SftpProvider.ConnectAsync(profile, null, hosts, None);
        Assert.True(provider.IsConnected);
    }

    static async Task<byte[]> ServerKey(ConnectionProfile profile, string algorithm)
    {
        byte[] key = [];
        var info = new ConnectionInfo(profile.Host, profile.Port, profile.User, new PrivateKeyAuthenticationMethod(profile.User, new PrivateKeyFile(profile.KeyPath)));
        foreach (var other in info.HostKeyAlgorithms.Keys.Where(k => k != algorithm).ToList()) info.HostKeyAlgorithms.Remove(other);
        using var client = new SftpClient(info);
        client.HostKeyReceived += (_, e) => key = e.HostKey;
        await client.ConnectAsync(None);
        return key;
    }

    [VfsFact]
    public async Task Wrong_password_is_an_authentication_error()
    {
        var stand = VfsStand.Require("BC_TEST_SFTP");
        using var temp = new VfsTemp();
        var hosts = new KnownHosts(temp.File("known_hosts"));
        (await VfsStand.ConnectSftp(stand.Profile(RemoteProtocol.Sftp, RemoteAuth.KeyFile), null, hosts)).Dispose();
        var profile = stand.Profile(RemoteProtocol.Sftp, RemoteAuth.Password);
        await Assert.ThrowsAsync<RemoteAuthException>(() => SftpProvider.ConnectAsync(profile, "неправильний", hosts, None));
    }

    [VfsFact]
    public async Task Key_passphrase_is_required_and_checked()
    {
        var stand = VfsStand.Require("BC_TEST_SFTP");
        var profile = stand.Profile(RemoteProtocol.Sftp, RemoteAuth.KeyFile);
        profile.KeyPath = stand["passkey"];
        using var temp = new VfsTemp();
        var hosts = new KnownHosts(temp.File("known_hosts"));

        await Assert.ThrowsAsync<RemoteAuthException>(() => SftpProvider.ConnectAsync(profile, null, hosts, None));
        await Assert.ThrowsAsync<RemoteAuthException>(() => SftpProvider.ConnectAsync(profile, "не та", hosts, None));
        using var provider = await VfsStand.ConnectSftp(profile, stand["passphrase"], hosts);
        Assert.True(provider.IsConnected);
    }

    [VfsFact]
    public async Task Closed_port_is_an_io_error()
    {
        var stand = VfsStand.Require("BC_TEST_SFTP");
        using var temp = new VfsTemp();
        var profile = stand.Profile(RemoteProtocol.Sftp, RemoteAuth.KeyFile);
        profile.Port = 1;
        await Assert.ThrowsAnyAsync<IOException>(() => SftpProvider.ConnectAsync(profile, null, new KnownHosts(temp.File("k")), None));
    }

    [VfsFact]
    public async Task Cancellation_releases_a_call_to_a_silent_server()
    {
        var stand = VfsStand.Require("BC_TEST_SFTP");
        using var temp = new VfsTemp();
        var profile = stand.Profile(RemoteProtocol.Sftp, RemoteAuth.KeyFile);
        using var proxy = new FreezingProxy(profile.Host, profile.Port);
        profile.Host = "127.0.0.1";
        profile.Port = proxy.Port;
        using var provider = await VfsStand.ConnectSftp(profile, null, new KnownHosts(temp.File("known_hosts")));

        proxy.Freeze();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var call = provider.SetModifiedAsync(stand["root"], DateTime.UtcNow, cts.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(15), None));
        Assert.True(cts.IsCancellationRequested);
    }

    /// <summary>TCP-посередник, який за командою перестає передавати дані, не закриваючи з’єднання.</summary>
    sealed class FreezingProxy : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly CancellationTokenSource stop = new();
        volatile bool frozen;

        public FreezingProxy(string host, int port)
        {
            listener.Start();
            _ = Run(host, port);
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public void Freeze() => frozen = true;

        // Перше підключення обривається на невідомому ключі, тож з’єднань буває кілька.
        async Task Run(string host, int port)
        {
            while (true) _ = Serve(await listener.AcceptTcpClientAsync(stop.Token), host, port);
        }

        async Task Serve(TcpClient accepted, string host, int port)
        {
            using var client = accepted;
            using var server = new TcpClient();
            await server.ConnectAsync(host, port, stop.Token);
            await Task.WhenAny(Pump(client.GetStream(), server.GetStream()), Pump(server.GetStream(), client.GetStream()));
        }

        async Task Pump(NetworkStream from, NetworkStream to)
        {
            var buffer = new byte[65536];
            int read;
            while ((read = await from.ReadAsync(buffer, stop.Token)) > 0)
                if (!frozen) await to.WriteAsync(buffer.AsMemory(0, read), stop.Token);
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
        }
    }

    [VfsFact]
    public async Task Manager_trusts_new_server_and_serves_parallel_operations()
    {
        var stand = VfsStand.Require("BC_TEST_SFTP");
        using var temp = new VfsTemp();
        var profile = stand.Profile(RemoteProtocol.Sftp, RemoteAuth.KeyFile);
        var factory = ConnectionManager.DefaultFactory(new KnownHosts(temp.File("known_hosts")), temp.File("certs"));
        using var manager = new ConnectionManager(factory, new NoSecrets(), new TrustAll(), [profile]);
        var path = profile.ToPath();
        var results = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => manager.RunAsync(path, p => p.ListAsync("/", None), None)));
        Assert.All(results, r => Assert.NotEmpty(r));
    }

    sealed class NoSecrets : IRemoteSecretStore
    {
        public string? Read(string key) => null;
        public void Write(string key, string secret) { }
        public void Delete(string key) { }
    }

    sealed class TrustAll : IRemoteInteraction
    {
        public SecretAnswer? AskSecret(string prompt, bool retry) => null;
        public bool Trust(string question) => true;
    }
}

/// <summary>Спільна частина FTP і FTPS. Посилання створюються через SFTP-сервер того самого стенда.</summary>
[VfsRequires("BC_TEST_FTP", "host", "port", "user", "password", "root", "sftproot")]
[VfsRequires("BC_TEST_SFTP", "host", "port", "user", "key")]
public abstract class VfsFtpContract : VfsProviderContract
{
    private protected abstract RemoteProtocol Protocol { get; }

    private protected virtual string PortKey => Protocol == RemoteProtocol.Ftps ? "tlsport" : "port";

    private protected static VfsStand Stand() => VfsStand.Require("BC_TEST_FTP");

    private protected async Task<FtpProvider> Connect(VfsStand stand, string trustFile)
    {
        var profile = stand.Profile(Protocol, RemoteAuth.Password, PortKey);
        try
        {
            return await FtpProvider.ConnectAsync(profile, stand["password"], trustFile, None);
        }
        catch (RemoteTrustException ex)
        {
            ex.Accept();
            return await FtpProvider.ConnectAsync(profile, stand["password"], trustFile, None);
        }
    }

    private protected override async Task<VfsSandbox> OpenAsync()
    {
        var stand = Stand();
        var temp = new VfsTemp();
        var provider = await Connect(stand, temp.File("certs"));
        var name = "t-" + Guid.NewGuid().ToString("N");
        var root = stand["root"].TrimEnd('/') + "/" + name;
        await provider.CreateDirectoryAsync(root, None);
        var raw = await VfsStand.Require("BC_TEST_SFTP").RawSftp();
        var visible = stand["sftproot"].TrimEnd('/') + "/" + name;
        return new VfsSandbox(provider, root)
        {
            Link = (target, at) =>
            {
                VfsStand.Symlink(raw, visible + target[root.Length..], visible + at[root.Length..]);
                return Task.CompletedTask;
            },
            Cleanup = async () =>
            {
                // Помилка прибирання не повинна ховати помилку самого тесту.
                try { await VfsStand.Remove(provider, root); }
                catch (IOException) { }
                finally
                {
                    raw.Dispose();
                    temp.Dispose();
                }
            },
        };
    }

    [VfsFact]
    public async Task Wrong_password_is_an_authentication_error()
    {
        var stand = Stand();
        using var temp = new VfsTemp();
        (await Connect(stand, temp.File("certs"))).Dispose();
        var profile = stand.Profile(Protocol, RemoteAuth.Password, PortKey);
        await Assert.ThrowsAsync<RemoteAuthException>(() => FtpProvider.ConnectAsync(profile, "неправильний", temp.File("certs"), None));
    }
}

public sealed class VfsFtpContractTests : VfsFtpContract
{
    private protected override RemoteProtocol Protocol => RemoteProtocol.Ftp;
}

[VfsRequires("BC_TEST_FTP", "tlsport")]
public sealed class VfsFtpsContractTests : VfsFtpContract
{
    private protected override RemoteProtocol Protocol => RemoteProtocol.Ftps;

    [VfsFact]
    public async Task Self_signed_certificate_is_refused_until_accepted()
    {
        var stand = Stand();
        using var temp = new VfsTemp();
        var profile = stand.Profile(Protocol, RemoteAuth.Password, PortKey);
        var refused = await Assert.ThrowsAsync<RemoteTrustException>(
            () => FtpProvider.ConnectAsync(profile, stand["password"], temp.File("certs"), None));
        Assert.Contains("SHA256", refused.Message);
        Assert.False(File.Exists(temp.File("certs")));

        refused.Accept();
        using var provider = await FtpProvider.ConnectAsync(profile, stand["password"], temp.File("certs"), None);
        Assert.True(provider.IsConnected);
    }

    [VfsFact]
    public async Task Another_trusted_certificate_does_not_cover_this_one()
    {
        var stand = Stand();
        using var temp = new VfsTemp();
        var profile = stand.Profile(Protocol, RemoteAuth.Password, PortKey);
        File.WriteAllText(temp.File("certs"), $"{profile.Host}:{profile.Port} {new string('0', 64)}\n");
        await Assert.ThrowsAsync<RemoteTrustException>(
            () => FtpProvider.ConnectAsync(profile, stand["password"], temp.File("certs"), None));
    }
}

/// <summary>Сервер без MLSD (як vsftpd): тип і час запису відомі лише з LIST.</summary>
[VfsRequires("BC_TEST_FTP", "listport")]
[VfsInexactNames]
public sealed class VfsFtpListOnlyContractTests : VfsFtpContract
{
    private protected override RemoteProtocol Protocol => RemoteProtocol.Ftp;
    private protected override string PortKey => "listport";
    // LIST для старих файлів показує лише дату.
    private protected override TimeSpan TimePrecision => TimeSpan.FromDays(1);
}

/// <summary>Сервер, що не перейменовує поверх наявного (і відмовляє для джерел з «refuse» в імені).</summary>
[VfsRequires("BC_TEST_FTP", "host", "user", "password", "root", "strictport")]
public sealed class VfsFtpStrictRenameTests
{
    static CancellationToken None => CancellationToken.None;

    [VfsTheory]
    [InlineData("source", true)]
    [InlineData("refuse", false)]
    public async Task Overwrite_without_atomic_rename_never_loses_the_old_file(string source, bool succeeds)
    {
        var stand = VfsStand.Require("BC_TEST_FTP");
        using var temp = new VfsTemp();
        var profile = stand.Profile(RemoteProtocol.Ftp, RemoteAuth.Password, "strictport");
        using var provider = await FtpProvider.ConnectAsync(profile, stand["password"], temp.File("certs"), None);
        var root = stand["root"].TrimEnd('/') + "/t-" + Guid.NewGuid().ToString("N");
        await provider.CreateDirectoryAsync(root, None);
        try
        {
            await provider.UploadAsync(new MemoryStream("new"u8.ToArray()), root + "/" + source, None);
            await provider.UploadAsync(new MemoryStream("old"u8.ToArray()), root + "/target", None);

            var rename = provider.RenameAsync(root + "/" + source, root + "/target", true, None);
            if (succeeds) await rename;
            else await Assert.ThrowsAnyAsync<IOException>(() => rename);

            var content = new MemoryStream();
            await provider.DownloadAsync(root + "/target", content, None);
            Assert.Equal(succeeds ? "new"u8.ToArray() : "old"u8.ToArray(), content.ToArray());
            var names = (await provider.ListAsync(root, None)).Select(e => e.Name).Order(StringComparer.Ordinal);
            Assert.Equal(succeeds ? ["target"] : ["refuse", "target"], names);
        }
        finally
        {
            await VfsStand.Remove(provider, root);
        }
    }
}
