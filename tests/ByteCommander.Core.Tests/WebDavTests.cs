using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>
/// Контракт на справжньому сервері:
/// <code>BC_TEST_WEBDAV=host=…;port=80;tlsport=443;user=u;password=…;root=/каталог</code>
/// </summary>
public abstract class VfsWebDavContract : VfsProviderContract
{
    private protected abstract RemoteProtocol Protocol { get; }

    string PortKey => Protocol == RemoteProtocol.WebDavs ? "tlsport" : "port";

    static VfsStand Stand() => VfsStand.Require("BC_TEST_WEBDAV");

    async Task<WebDavProvider> Connect(VfsStand stand, string? password, string trustFile)
    {
        var profile = stand.Profile(Protocol, RemoteAuth.Password, PortKey);
        try
        {
            return await WebDavProvider.ConnectAsync(profile, password, trustFile, None);
        }
        catch (RemoteTrustException ex)
        {
            ex.Accept();
            return await WebDavProvider.ConnectAsync(profile, password, trustFile, None);
        }
    }

    private protected override async Task<VfsSandbox> OpenAsync()
    {
        var stand = Stand();
        var temp = new VfsTemp();
        var provider = await Connect(stand, stand["password"], temp.File("certs"));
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

    [VfsFact]
    public async Task Wrong_password_is_an_authentication_error()
    {
        using var temp = new VfsTemp();
        await Assert.ThrowsAsync<RemoteAuthException>(() => Connect(Stand(), "неправильний", temp.File("certs")));
    }
}

[VfsRequires("BC_TEST_WEBDAV", "host", "port", "user", "password", "root")]
[VfsNoLinks, VfsNoTime]
public sealed class VfsWebDavContractTests : VfsWebDavContract
{
    private protected override RemoteProtocol Protocol => RemoteProtocol.WebDav;
}

[VfsRequires("BC_TEST_WEBDAV", "host", "tlsport", "user", "password", "root")]
[VfsNoLinks, VfsNoTime]
public sealed class VfsWebDavsContractTests : VfsWebDavContract
{
    private protected override RemoteProtocol Protocol => RemoteProtocol.WebDavs;

    [VfsFact]
    public async Task Self_signed_certificate_is_refused_until_accepted()
    {
        var stand = VfsStand.Require("BC_TEST_WEBDAV");
        using var temp = new VfsTemp();
        var profile = stand.Profile(Protocol, RemoteAuth.Password, "tlsport");
        var refused = await Assert.ThrowsAsync<RemoteTrustException>(
            () => WebDavProvider.ConnectAsync(profile, stand["password"], temp.File("certs"), None));
        Assert.Contains("SHA256", refused.Message);

        refused.Accept();
        using var provider = await WebDavProvider.ConnectAsync(profile, stand["password"], temp.File("certs"), None);
        Assert.True(provider.IsConnected);
    }
}

/// <summary>Розбір відповідей сервера без мережі.</summary>
public sealed class WebDavResponseTests
{
    static (VfsEntry Self, List<VfsEntry> Children) Read(string path, params string[] responses) => WebDavXml.Read(
        new MemoryStream(Encoding.UTF8.GetBytes("<D:multistatus xmlns:D=\"DAV:\">" + string.Concat(responses) + "</D:multistatus>")), path);

    static string Item(string href, bool directory = false, long size = 3) =>
        $"<D:response><D:href>{href}</D:href><D:propstat><D:prop>"
        + $"<D:resourcetype>{(directory ? "<D:collection/>" : "")}</D:resourcetype><D:getcontentlength>{size}</D:getcontentlength>"
        + "<D:getlastmodified>Wed, 04 Mar 2020 05:06:07 GMT</D:getlastmodified></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>";

    [Fact]
    public void Children_are_decoded_and_only_direct()
    {
        var (self, children) = Read("/dav", Item("/dav/", true), Item("/dav/%D0%B7%D0%B2%D1%96%D1%82%20%231.txt"),
            Item("https://host:8443/dav/sub/", true), Item("/dav/sub/deeper"));

        Assert.True(self.IsDirectory);
        Assert.Equal(["звіт #1.txt", "sub"], children.Select(c => c.Name));
        Assert.Equal((3L, new DateTime(2020, 3, 4, 5, 6, 7, DateTimeKind.Utc)), (children[0].Size, children[0].ModifiedUtc));
    }

    [Fact]
    public void Rewritten_prefix_still_finds_children()
    {
        var (self, children) = Read("/files", Item("/proxy/files/", true), Item("/proxy/files/a"));

        Assert.Equal("files", self.Name);
        Assert.Equal("a", Assert.Single(children).Name);
    }

    [Fact]
    public void Names_that_would_become_another_path_are_not_shown()
    {
        var (_, children) = Read("/d", Item("/d/", true), Item("/d/a%2Fb"), Item("/d/%2E%2E"), Item("/d/ok"));

        // Залишаються в переліку для перевірки «каталог порожній», але не показуються.
        Assert.Equal(3, children.Count);
        Assert.Equal(["ok"], children.Where(WebDavXml.IsPlainName).Select(c => c.Name));
    }

    [Theory]
    [InlineData("/d/")]
    [InlineData("/d/hidden")]
    public void Unknown_resource_type_is_an_error_and_not_a_file(string forbidden)
    {
        string Item403(string href) => $"<D:response><D:href>{href}</D:href><D:propstat><D:prop><D:resourcetype/></D:prop>"
                                       + "<D:status>HTTP/1.1 403 Forbidden</D:status></D:propstat></D:response>";
        var responses = forbidden == "/d/"
            ? new[] { Item403("/d/") }
            : new[] { Item("/d/", true), Item403("/d/hidden") };

        var error = Assert.Throws<IOException>(() => Read("/d", responses));

        Assert.Contains("тип", error.Message);
    }

    [Fact]
    public void Document_type_definitions_are_refused() =>
        Assert.ThrowsAny<System.Xml.XmlException>(() => WebDavXml.Read(
            new MemoryStream("<!DOCTYPE x [<!ENTITY a \"b\">]><D:multistatus xmlns:D=\"DAV:\">&a;</D:multistatus>"u8.ToArray()), "/"));

    [Theory]
    [InlineData("davs://u@nas/share", RemoteProtocol.WebDavs, 443)]
    [InlineData("dav://nas:8080/", RemoteProtocol.WebDav, 8080)]
    [InlineData("DAV://NAS", RemoteProtocol.WebDav, 80)]
    public void Paths_of_both_schemes_are_parsed(string text, RemoteProtocol protocol, int port)
    {
        var path = VfsPath.Parse(text);

        Assert.Equal((protocol, port), (path.Protocol, path.Port));
        Assert.Equal(path, VfsPath.Parse(path.ToString()));
    }
}
