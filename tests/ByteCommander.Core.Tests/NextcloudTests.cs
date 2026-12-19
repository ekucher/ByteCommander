using System.Net;
using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Адреса Nextcloud і вхід — без мережі.</summary>
public sealed class NextcloudTests
{
    [Theory]
    [InlineData("cloud.example.com", "cloud.example.com", 443, "", "cloud.example.com")]
    [InlineData(" https://cloud.example.com/ ", "cloud.example.com", 443, "", "cloud.example.com")]
    [InlineData("example.com:8443/nextcloud/", "example.com", 8443, "/nextcloud", "example.com:8443/nextcloud")]
    [InlineData("https://example.com/nextcloud/index.php/apps/files/?dir=/x", "example.com", 443, "/nextcloud", "example.com/nextcloud")]
    [InlineData("https://cloud.example.com/apps/files", "cloud.example.com", 443, "", "cloud.example.com")]
    [InlineData("http://10.0.0.5", "10.0.0.5", 80, "", "http://10.0.0.5")]
    public void Address_is_read_as_typed_or_copied_from_a_browser(string text, string host, int port, string prefix, string shown)
    {
        var address = NextcloudAddress.Parse(text);

        Assert.Equal((host, port, prefix, shown), (address.Host, address.Port, address.Prefix, address.ToString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://cloud")]
    [InlineData("https://user:secret@cloud")]
    public void Bad_address_is_refused(string text) => Assert.Throws<FormatException>(() => NextcloudAddress.Parse(text));

    [Fact]
    public void Profile_directory_round_trips()
    {
        var address = NextcloudAddress.Parse("example.com/nextcloud");
        var profile = new ConnectionProfile
        {
            Protocol = RemoteProtocol.WebDavs,
            Host = "example.com",
            Port = 443,
            Directory = address.DirectoryFor("jan", @"\Фото\2026/"),
        };

        Assert.Equal("/nextcloud/remote.php/dav/files/jan/Фото/2026", profile.Directory);
        Assert.True(NextcloudAddress.TryRead(profile, out var read, out var user, out var folder));
        Assert.Equal(("example.com/nextcloud", "jan", "Фото/2026"), (read!.ToString(), user, folder));
    }

    [Theory]
    [InlineData(RemoteProtocol.WebDavs, "/dav")]
    [InlineData(RemoteProtocol.WebDavs, "/remote.php/dav/files/")]
    [InlineData(RemoteProtocol.Sftp, "/remote.php/dav/files/jan")]
    public void Other_profiles_are_not_Nextcloud(RemoteProtocol protocol, string directory) =>
        Assert.False(NextcloudAddress.TryRead(new ConnectionProfile { Protocol = protocol, Directory = directory }, out _, out _, out _));

    sealed class Fake(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri}");
            var (status, body) = answer(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) });
        }
    }

    static string Flow(string host) =>
        "{\"poll\":{\"token\":\"t\",\"endpoint\":\"https://cloud/index.php/login/v2/poll\"},\"login\":\"https://" + host + "/flow/1\"}";

    static string User(string id) => "{\"ocs\":{\"data\":{\"id\":\"" + id + "\"}}}";

    [Fact]
    public async Task Browser_login_waits_for_approval_and_returns_the_user_id()
    {
        int polls = 0;
        var server = new Fake(r => r.RequestUri!.AbsolutePath switch
        {
            "/index.php/login/v2" => (HttpStatusCode.OK, Flow("cloud")),
            "/index.php/login/v2/poll" => ++polls < 3
                ? (HttpStatusCode.NotFound, "[]")
                : (HttpStatusCode.OK, "{\"loginName\":\"jan@example.com\",\"appPassword\":\"p\"}"),
            _ => (HttpStatusCode.OK, User("jan")),
        });
        using var client = new HttpClient(server);
        Uri? opened = null;

        var account = await NextcloudSignIn.InBrowserAsync(client, NextcloudAddress.Parse("cloud"), url => opened = url,
            TimeSpan.FromMilliseconds(1), CancellationToken.None);

        Assert.Equal("https://cloud/flow/1", opened!.AbsoluteUri);
        Assert.Equal(("jan@example.com", "p", "jan"), (account.User, account.Password, account.UserId));
        Assert.Equal(3, polls);
    }

    [Fact]
    public async Task Login_page_on_another_server_is_not_opened()
    {
        var server = new Fake(_ => (HttpStatusCode.OK, Flow("evil")));
        using var client = new HttpClient(server);
        bool opened = false;

        await Assert.ThrowsAsync<IOException>(() => NextcloudSignIn.InBrowserAsync(client, NextcloudAddress.Parse("cloud"),
            _ => opened = true, TimeSpan.FromMilliseconds(1), CancellationToken.None));

        Assert.False(opened);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("")]
    public async Task User_id_that_would_change_the_path_is_refused(string id)
    {
        using var client = new HttpClient(new Fake(_ => (HttpStatusCode.OK, User(id))));

        await Assert.ThrowsAsync<IOException>(() =>
            NextcloudSignIn.UserIdAsync(client, NextcloudAddress.Parse("cloud"), "u", "p", CancellationToken.None));
    }

    [Fact]
    public async Task Rejected_password_is_an_authentication_error()
    {
        using var client = new HttpClient(new Fake(_ => (HttpStatusCode.Unauthorized, "")));

        await Assert.ThrowsAsync<RemoteAuthException>(() =>
            NextcloudSignIn.UserIdAsync(client, NextcloudAddress.Parse("cloud"), "u", "p", CancellationToken.None));
    }
}

/// <summary>
/// Контракт на справжньому Nextcloud:
/// <code>BC_TEST_NEXTCLOUD=host=…;port=443;user=u;password=…;root=/remote.php/dav/files/u</code>
/// </summary>
[VfsRequires("BC_TEST_NEXTCLOUD", "host", "port", "user", "password", "root")]
[VfsNoLinks]
public sealed class VfsNextcloudContractTests : VfsProviderContract
{
    const int Chunk = 5 * 1024 * 1024;

    static VfsStand Stand() => VfsStand.Require("BC_TEST_NEXTCLOUD");

    static Task<WebDavProvider> Connect(VfsStand stand, string trustFile) => WebDavProvider.ConnectAsync(
        stand.Profile(RemoteProtocol.WebDavs, RemoteAuth.Password, "port"), stand["password"], trustFile,
        new WebDavProvider.Limits(TimeSpan.FromSeconds(60), 64 * 1024 * 1024, Chunk), None);

    private protected override async Task<VfsSandbox> OpenAsync()
    {
        var stand = Stand();
        var temp = new VfsTemp();
        var provider = await Connect(stand, temp.File("certs"));
        var root = stand["root"].TrimEnd('/') + "/t-" + Guid.NewGuid().ToString("N");
        await provider.CreateDirectoryAsync(root, None);
        return new VfsSandbox(provider, root)
        {
            Link = (_, _) => throw new NotSupportedException(),
            Cleanup = async () =>
            {
                try { await VfsStand.Remove(provider, root); }
                catch (IOException) { }
                finally { temp.Dispose(); }
            },
        };
    }

    [VfsTheory]
    [InlineData(Chunk)]
    [InlineData(Chunk + 1)]
    [InlineData(2 * Chunk + 12345)]
    public async Task Large_file_goes_in_chunks_and_arrives_intact(int size)
    {
        var sandbox = await OpenAsync();
        try
        {
            var data = new byte[size];
            new Random(size).NextBytes(data);
            var path = sandbox.Root + "/великий файл #1.bin";

            // Наявний файл замінюється, як і звичайним PUT.
            await sandbox.Provider.UploadAsync(new MemoryStream([1, 2, 3]), path, None);
            await sandbox.Provider.UploadAsync(new MemoryStream(data), path, None);

            using var back = new MemoryStream();
            await sandbox.Provider.DownloadAsync(path, back, None);
            Assert.Equal(data, back.ToArray());
            Assert.Single(await sandbox.Provider.ListAsync(sandbox.Root, None));
        }
        finally
        {
            await sandbox.Cleanup();
        }
    }
}
