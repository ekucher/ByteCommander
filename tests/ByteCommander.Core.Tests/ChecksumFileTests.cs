using System.Security.Cryptography;
using ByteCommander.Core.Operations;

namespace ByteCommander.Core.Tests;

public sealed class ChecksumFileTests
{
    static readonly string Md5 = new('a', 32);
    static readonly string Sha512 = new('b', 128);

    [Theory]
    [InlineData("a.gz.sha512", true)]
    [InlineData("SHA256SUMS", true)]
    [InlineData("a.MD5", true)]
    [InlineData(".sha512", false)]
    [InlineData("a.gz", false)]
    public void Checksum_files_are_recognised(string name, bool expected) =>
        Assert.Equal(expected, ChecksumFile.IsChecksumFile(name));

    [Fact]
    public void Gnu_bsd_and_bare_formats_are_read()
    {
        var entries = ChecksumFile.Parse("x.iso.sha512",
            $"# коментар\r\n{Sha512}  a b.tar\r\n{Md5} *./sub/c\r\nSHA512 (d e) = {Sha512}\r\n{Sha512}\r\n");

        Assert.Equal(["a b.tar", "sub/c", "d e", "x.iso"], entries.Select(e => e.File));
        Assert.Equal(HashAlgorithmName.MD5, entries[1].Algorithm);
        Assert.Equal(Sha512.ToUpperInvariant(), entries[0].Hex);
    }

    [Theory]
    [InlineData("/var/backups/a.sql")]
    [InlineData(@"C:\backups\a.sql")]
    [InlineData("../../a.sql")]
    public void Foreign_paths_are_reduced_to_the_name(string path) =>
        Assert.Equal("a.sql", ChecksumFile.Parse("a.md5", $"{Md5}  {path}")[0].File);

    [Fact]
    public void Written_line_is_read_back()
    {
        var entry = ChecksumFile.Parse("a b.tar.sha512", ChecksumFile.Format(Sha512.ToUpperInvariant(), "a b.tar"))[0];

        Assert.Equal("a b.tar", entry.File);
        Assert.Equal(".sha512", ChecksumFile.Extension(entry.Algorithm));
    }

    [Fact]
    public void Text_without_sums_is_an_error() =>
        Assert.Throws<FormatException>(() => ChecksumFile.Parse("a.md5", "привіт"));
}
