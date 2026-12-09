using ByteCommander.Platform.Windows;

namespace ByteCommander.Tests.Platform;

/// <summary>Лише чисті збирачі рядків аргументів; процеси в тестах не запускаються.</summary>
public sealed class ShellProcessesTests
{
    [Fact]
    public void CmdArguments_KeepsWindowOpen()
        => Assert.Equal("/k dir /w", ShellProcesses.CmdArguments("dir /w"));

    [Theory]
    [InlineData("C:\\work", "-d \"C:\\work\"")]
    [InlineData("C:\\", "-d \"C:\\.\"")]
    [InlineData("C:\\a b\\", "-d \"C:\\a b\\.\"")]
    public void TerminalArguments_AvoidsTrailingBackslashBeforeQuote(string dir, string expected)
        => Assert.Equal(expected, ShellProcesses.TerminalArguments(dir));

    [Fact]
    public void ExplorerArguments_WithoutSelection_OpensDirectory()
        => Assert.Equal("\"C:\\a b\"", ShellProcesses.ExplorerArguments("C:\\a b", null));

    [Fact]
    public void ExplorerArguments_WithSelection_SelectsItem()
        => Assert.Equal("/select,\"C:\\a b\\f.txt\"", ShellProcesses.ExplorerArguments("C:\\a b", "C:\\a b\\f.txt"));
}
