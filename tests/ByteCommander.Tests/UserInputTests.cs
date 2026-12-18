using ByteCommander.Services;

namespace ByteCommander.Tests;

public sealed class UserInputTests : IDisposable
{
    readonly TestWorkspace ws = new();

    public void Dispose() => ws.Dispose();

    [Theory]
    [InlineData("  abc  ", "abc")]
    [InlineData("\"C:\\a b\"", "C:\\a b")]
    [InlineData("  \"x\"  ", "x")]
    public void Expand_TrimsSpacesAndQuotes(string input, string expected)
        => Assert.Equal(expected, UserInput.Expand(input));

    [Fact]
    public void Expand_ExpandsEnvironmentVariables()
    {
        var temp = Environment.GetEnvironmentVariable("TEMP");
        Assert.False(string.IsNullOrEmpty(temp));

        Assert.Equal(temp + "\\x", UserInput.Expand("%TEMP%\\x"));
    }

    [Fact]
    public void ResolveCommandTarget_Directory_IsNavigate()
    {
        var sub = Path.Combine(ws.Root, "sub");
        Directory.CreateDirectory(sub);

        Assert.Equal(new CommandTarget(CommandTargetKind.Navigate, sub), UserInput.ResolveCommandTarget(ws.Root, "sub"));
    }

    [Fact]
    public void ResolveCommandTarget_File_IsOpen_AndQuotesAreStripped()
    {
        var file = Path.Combine(ws.Root, "a b.txt");
        File.WriteAllText(file, "x");

        Assert.Equal(new CommandTarget(CommandTargetKind.Open, file), UserInput.ResolveCommandTarget(ws.Root, "\"a b.txt\""));
    }

    [Fact]
    public void ResolveCommandTarget_AbsolutePath_IgnoresCurrentDirectory()
    {
        var file = Path.Combine(ws.Root, "abs.txt");
        File.WriteAllText(file, "x");

        Assert.Equal(new CommandTarget(CommandTargetKind.Open, file), UserInput.ResolveCommandTarget("C:\\", file));
    }

    [Theory]
    [InlineData("nothing-here.exe /x")]
    [InlineData("bad|name?.txt")]
    [InlineData("a\0b")]
    public void ResolveCommandTarget_UnknownOrInvalid_IsRun(string text)
        => Assert.Equal(new CommandTarget(CommandTargetKind.Run, ""), UserInput.ResolveCommandTarget(ws.Root, text));
}
