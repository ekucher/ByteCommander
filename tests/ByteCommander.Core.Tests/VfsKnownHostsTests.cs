using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

public sealed class VfsKnownHostsTests : IDisposable
{
    readonly string temp = Directory.CreateTempSubdirectory("bc-kh-").FullName;

    public void Dispose() => Directory.Delete(temp, true);

    string Own => Path.Combine(temp, "own", "known_hosts");
    string Other => Path.Combine(temp, "user_known_hosts");

    KnownHosts Hosts(params string[] otherLines)
    {
        File.WriteAllLines(Other, otherLines);
        return new KnownHosts(Own, Other);
    }

    internal static byte[] Key(string type, byte seed)
    {
        var name = Encoding.ASCII.GetBytes(type);
        var key = new byte[4 + name.Length + 32];
        BinaryPrimitives.WriteInt32BigEndian(key, name.Length);
        name.CopyTo(key, 4);
        key.AsSpan(4 + name.Length).Fill(seed);
        return key;
    }

    static readonly byte[] A = Key("ssh-ed25519", 1);
    static readonly byte[] B = Key("ssh-ed25519", 2);
    static readonly byte[] Rsa = Key("ssh-rsa", 3);

    static string Line(string hosts, byte[] key) => $"{hosts} {KnownHosts.KeyType(key)} {Convert.ToBase64String(key)}";

    static string Hashed(string name)
    {
        var salt = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
#pragma warning disable CA5350 // формат known_hosts
        var hash = HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(name));
#pragma warning restore CA5350
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }

    [Fact]
    public void Reads_key_type_from_key_data()
    {
        Assert.Equal("ssh-ed25519", KnownHosts.KeyType(A));
        Assert.Equal("", KnownHosts.KeyType([1, 2]));
        Assert.Equal("", KnownHosts.KeyType([0x7f, 0xff, 0xff, 0xff, 1]));
    }

    [Fact]
    public void Fingerprint_matches_openssh_format() =>
        Assert.Equal("SHA256:" + Convert.ToBase64String(SHA256.HashData(A)).TrimEnd('='), KnownHosts.Fingerprint(A));

    [Fact]
    public void Missing_files_mean_unknown() =>
        Assert.Equal(HostKeyStatus.Unknown, new KnownHosts(Own, Path.Combine(temp, "nope")).Check("h", 22, A));

    [Fact]
    public void Same_type_with_other_key_is_changed_and_other_type_is_unknown()
    {
        var hosts = Hosts(Line("server", A));
        Assert.Equal(HostKeyStatus.Trusted, hosts.Check("server", 22, A));
        Assert.Equal(HostKeyStatus.Changed, hosts.Check("server", 22, B));
        Assert.Equal(HostKeyStatus.Unknown, hosts.Check("server", 22, Rsa));
        Assert.Equal(HostKeyStatus.Unknown, hosts.Check("other", 22, A));
    }

    [Fact]
    public void Non_default_port_needs_bracketed_entry()
    {
        var hosts = Hosts(Line("[server]:2222", A), Line("plain", A));
        Assert.Equal(HostKeyStatus.Trusted, hosts.Check("server", 2222, A));
        Assert.Equal(HostKeyStatus.Unknown, hosts.Check("server", 22, A));
        Assert.Equal(HostKeyStatus.Unknown, hosts.Check("plain", 2222, A));
    }

    [Theory]
    [InlineData("server", 22, "server")]
    [InlineData("server", 2222, "[server]:2222")]
    [InlineData("Server", 22, "server")] // OpenSSH хешує ім’я в нижньому регістрі
    public void Matches_hashed_host(string host, int port, string hashedName)
    {
        var hosts = Hosts(Line(Hashed(hashedName), A));
        Assert.Equal(HostKeyStatus.Trusted, hosts.Check(host, port, A));
        Assert.Equal(HostKeyStatus.Changed, hosts.Check(host, port, B));
        Assert.Equal(HostKeyStatus.Unknown, hosts.Check("elsewhere", port, A));
    }

    [Theory]
    [InlineData("*.lan", "nas.lan", HostKeyStatus.Trusted)]
    [InlineData("*.lan", "nas.wan", HostKeyStatus.Unknown)]
    [InlineData("web?", "web1", HostKeyStatus.Trusted)]
    [InlineData("web?", "web12", HostKeyStatus.Unknown)]
    [InlineData("a,b,server", "server", HostKeyStatus.Trusted)]
    [InlineData("*.lan,!bad.lan", "good.lan", HostKeyStatus.Trusted)]
    [InlineData("*.lan,!bad.lan", "bad.lan", HostKeyStatus.Unknown)]
    [InlineData("!bad.lan,*.lan", "bad.lan", HostKeyStatus.Unknown)]
    [InlineData("10.0.0.1", "10x0x0x1", HostKeyStatus.Unknown)]
    [InlineData("|1|зіпсовано|x", "server", HostKeyStatus.Unknown)]
    public void Matches_patterns(string patterns, string host, HostKeyStatus expected) =>
        Assert.Equal(expected, Hosts(Line(patterns, A)).Check(host, 22, A));

    [Fact]
    public void Revoked_key_wins_over_trusted_entry()
    {
        var hosts = Hosts(Line("server", A), "@revoked " + Line("*", A));
        Assert.Equal(HostKeyStatus.Revoked, hosts.Check("server", 22, A));
    }

    [Fact]
    public void Markers_and_comments_do_not_count_as_known_keys()
    {
        var hosts = Hosts("# " + Line("server", A), "", "@cert-authority " + Line("server", B), "@revoked " + Line("server", Rsa), "server ssh-ed25519");
        Assert.Equal(HostKeyStatus.Unknown, hosts.Check("server", 22, A));
        Assert.Empty(hosts.Types("server", 22));
    }

    [Fact]
    public void Lists_known_types_once()
    {
        var hosts = Hosts(Line("server", A), Line("server", B), Line("server", Rsa));
        Assert.Equal(["ssh-ed25519", "ssh-rsa"], hosts.Types("server", 22));
    }

    [Fact]
    public void Add_writes_only_to_own_file()
    {
        var hosts = Hosts();
        hosts.Add("Server", 2222, A);
        hosts.Add("second", 22, Rsa);
        Assert.Equal(HostKeyStatus.Trusted, hosts.Check("server", 2222, A));
        Assert.Equal(HostKeyStatus.Trusted, new KnownHosts(Own).Check("second", 22, Rsa));
        Assert.Equal(2, File.ReadAllLines(Own).Length);
        Assert.Equal(Line("[server]:2222", A), File.ReadAllLines(Own)[0]);
        Assert.Equal("", File.ReadAllText(Other).Trim());
    }

    [Fact]
    public void Add_does_not_glue_to_line_without_newline()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, Line("first", A));
        var hosts = new KnownHosts(Own);
        hosts.Add("second", 22, B);
        Assert.Equal(HostKeyStatus.Trusted, hosts.Check("first", 22, A));
        Assert.Equal(HostKeyStatus.Trusted, hosts.Check("second", 22, B));
    }

    [Fact]
    public void New_key_question_warns_when_server_was_known_with_other_key_type()
    {
        var hosts = Hosts(Line("h.test", A));

        Assert.Equal(HostKeyStatus.Unknown, hosts.Check("h.test", 22, Rsa));
        Assert.Contains("ssh-ed25519", hosts.NewKeyQuestion("h.test", 22, "ssh-rsa SHA256:x"));
        Assert.DoesNotContain("УВАГА", hosts.NewKeyQuestion("new.test", 22, "ssh-rsa SHA256:x"));
    }
}
