using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

public sealed class VfsPathTests
{
    [Theory]
    [InlineData("sftp://host", RemoteProtocol.Sftp, "", "host", 22, "/")]
    [InlineData("ftp://host/", RemoteProtocol.Ftp, "", "host", 21, "/")]
    [InlineData("ftps://anna@host/pub", RemoteProtocol.Ftps, "anna", "host", 21, "/pub")]
    [InlineData("SFTP://User@HOST.Example:2222/A/B", RemoteProtocol.Sftp, "User", "host.example", 2222, "/A/B")]
    [InlineData("sftp://a@b@host/x", RemoteProtocol.Sftp, "a@b", "host", 22, "/x")]
    [InlineData("sftp://[::1]/x", RemoteProtocol.Sftp, "", "::1", 22, "/x")]
    [InlineData("sftp://u@[FE80::1]:2200/x", RemoteProtocol.Sftp, "u", "fe80::1", 2200, "/x")]
    public void Parses_address_parts(string text, RemoteProtocol protocol, string user, string host, int port, string path)
    {
        var parsed = VfsPath.Parse(text);
        Assert.Equal((protocol, user, host, port, path), (parsed.Protocol, parsed.User, parsed.Host, parsed.Port, parsed.Path));
    }

    [Theory]
    [InlineData("sftp://host/")]
    [InlineData("sftp://u@host:2222/каталог з пробілом/#1?.txt")]
    [InlineData("ftp://host/100%25/a%20b")]
    [InlineData("ftps://u@[::1]:990/x@y:z")]
    public void Formats_back_to_the_same_text(string text) => Assert.Equal(text, VfsPath.Parse(text).ToString());

    [Fact]
    public void Default_port_is_omitted() => Assert.Equal("sftp://h/a", VfsPath.Parse("sftp://H:22/a").ToString());

    [Theory]
    [InlineData("/a/./b//c/", "/a/b/c")]
    [InlineData("/a/b/../c", "/a/c")]
    [InlineData("/../../a", "/a")]
    [InlineData("/a/..", "/")]
    [InlineData("/.../..a", "/.../..a")]
    public void Normalizes_dot_segments(string input, string expected) =>
        Assert.Equal(expected, VfsPath.Parse("sftp://h" + input).Path);

    [Theory]
    [InlineData("C:\\temp")]
    [InlineData("http://host/")]
    [InlineData("sftp://")]
    [InlineData("sftp://user@/x")]
    [InlineData("sftp://ho st/")]
    [InlineData("sftp://host\\share/")]
    [InlineData("sftp://host:0/")]
    [InlineData("sftp://host:65536/")]
    [InlineData("sftp://host:99999999999/")]
    [InlineData("sftp://host:abc/")]
    [InlineData("sftp://host:-1/")]
    [InlineData("sftp://host:/")]
    [InlineData("sftp://user:secret@host/")]
    [InlineData("ftp://host/a\r\nDELE b")]
    [InlineData("ftp://host/a\nb")]
    [InlineData("ftp://host/a\0b")]
    [InlineData("ftp://us\r\ner@host/")]
    [InlineData("ftp://ho\0st/")]
    public void Rejects_invalid_address(string text) => Assert.Throws<FormatException>(() => VfsPath.Parse(text));

    [Theory]
    [InlineData("domain/user")]
    [InlineData("a:b")]
    public void Create_rejects_user_that_would_not_survive_parsing(string user) =>
        Assert.Throws<FormatException>(() => VfsPath.Create(RemoteProtocol.Sftp, user, "h", 22));

    [Fact]
    public void Password_is_never_part_of_the_error_or_path()
    {
        var error = Assert.Throws<FormatException>(() => VfsPath.Parse("sftp://user:topsecret@host/"));
        Assert.DoesNotContain("topsecret", error.Message);
    }

    [Theory]
    [InlineData("c", "/a/b/c")]
    [InlineData("..", "/a")]
    [InlineData("../x/y", "/a/x/y")]
    [InlineData("/root", "/root")]
    [InlineData("../../../..", "/")]
    public void Combines_relative_and_absolute(string relative, string expected) =>
        Assert.Equal(expected, VfsPath.Parse("sftp://h/a/b").Combine(relative).Path);

    [Fact]
    public void Combine_rejects_control_characters() =>
        Assert.Throws<FormatException>(() => VfsPath.Parse("ftp://h/").Combine("a\r\nQUIT"));

    [Fact]
    public void Walks_up_to_the_root()
    {
        var path = VfsPath.Parse("sftp://u@h/a/b");
        Assert.Equal("b", path.Name);
        Assert.Equal("/a", path.Parent!.Path);
        Assert.Equal("/", path.Parent!.Parent!.Path);
        Assert.Null(path.Parent!.Parent!.Parent);
        Assert.True(path.Root.IsRoot);
        Assert.Equal("", path.Root.Name);
        Assert.Equal("sftp://u@h", path.Endpoint);
        Assert.Equal(path.Root, path.Parent!.Parent);
    }

    [Theory]
    [InlineData("sftp://x", true)]
    [InlineData("FTPS://x", true)]
    [InlineData("C:\\x", false)]
    [InlineData(null, false)]
    public void Recognizes_remote_scheme(string? text, bool expected) => Assert.Equal(expected, VfsPath.IsRemote(text));
}
