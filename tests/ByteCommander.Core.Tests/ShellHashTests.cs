using System.Security.Cryptography;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

public sealed class ShellHashTests
{
    [Fact]
    public void Quote_keeps_shell_characters_literal() =>
        Assert.Equal(@"'a'\''; rm -rf ~; $(x) `y`'", ShellHash.Quote("a'; rm -rf ~; $(x) `y`"));

    [Fact]
    public void Sum_is_read_from_the_output()
    {
        var hex = new string('a', 64);

        Assert.Equal(hex.ToUpperInvariant(), ShellHash.Parse($"{hex}  /db/a b\n", HashAlgorithmName.SHA256));
        Assert.Equal(hex.ToUpperInvariant(), ShellHash.Parse($"\\{hex}  a\\\\b\n", HashAlgorithmName.SHA256));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sha256sum: /a: No such file or directory")]
    [InlineData("abc  a")]
    public void Anything_else_is_not_a_sum(string output) =>
        Assert.Null(ShellHash.Parse(output, HashAlgorithmName.SHA256));

    [Fact]
    public void Size_is_read_from_ls()
    {
        Assert.Equal(312_000_000_000, ShellHash.Size("-rw-r--r--    1 1000     1000     312000000000 Dec 17 23:27 /db/a b\n"));
        Assert.Null(ShellHash.Size("ls: cannot access"));
    }
}
