using ByteCommander.Core.Commands;

namespace ByteCommander.Tests.Core;

/// <summary>Розбір командного рядка й історія. Регулярні вирази й поведінку знято з MainWindow.RunCommandLine.</summary>
public sealed class CommandLineParserTests
{
    [Theory]
    [InlineData("C:", "C:\\")]
    [InlineData("d:", "d:\\")]
    public void Parse_DriveLetter_IsDrive(string line, string root)
        => Assert.Equal(new CommandLineIntent.Drive(root), CommandLineParser.Parse(line));

    [Theory]
    [InlineData("C:\\", "C:\\")]
    [InlineData("CC:", "CC:")]
    [InlineData("1:", "1:")]
    public void Parse_NotBareDrive_IsOther(string line, string text)
        => Assert.Equal(new CommandLineIntent.Other(text), CommandLineParser.Parse(line));

    [Theory]
    [InlineData("cd X", "X")]
    [InlineData("cd   X Y", "X Y")]
    [InlineData("CD X", "X")]
    [InlineData("cd /d X", "X")]
    [InlineData("cd /D \"C:\\Program Files\"", "\"C:\\Program Files\"")]
    [InlineData("cd..", "..")]
    [InlineData("cd\\", "\\")]
    [InlineData("cd\\Windows", "\\Windows")]
    [InlineData("cd/Windows", "/Windows")]
    [InlineData("cd .", ".")]
    public void Parse_Cd_IsChangeDirWithRawArgument(string line, string arg)
        => Assert.Equal(new CommandLineIntent.ChangeDir(arg), CommandLineParser.Parse(line));

    [Theory]
    [InlineData("cdx")]
    [InlineData("cd")]
    [InlineData("cd ")]
    [InlineData("cdrom.exe")]
    [InlineData("dir")]
    [InlineData("\"C:\\a b\\x.exe\"")]
    public void Parse_Other_KeepsText(string line)
        => Assert.Equal(new CommandLineIntent.Other(line), CommandLineParser.Parse(line));

    [Theory]
    [InlineData("", "a.txt", "a.txt ")]
    [InlineData("copy", "a.txt", "copy a.txt ")]
    [InlineData("copy ", "a.txt", "copy a.txt ")]
    [InlineData("copy", "my file.txt", "copy \"my file.txt\" ")]
    [InlineData("", "my file.txt", "\"my file.txt\" ")]
    public void AppendName_QuotesNamesWithSpaces_AndSeparates(string line, string name, string expected)
        => Assert.Equal(expected, CommandLineParser.AppendName(line, name));
}

public sealed class CommandHistoryTests
{
    [Fact]
    public void Empty_HasNoEntries()
        => Assert.Equal(0, new CommandHistory([]).Count);

    [Fact]
    public void Add_MovesDuplicateToEnd_AndResetsIndex()
    {
        var list = new List<string> { "a", "b", "c" };
        var h = new CommandHistory(list);
        h.Older();
        h.Add("a");

        Assert.Equal(new[] { "b", "c", "a" }, list);
        Assert.Equal(3, h.Count);
        Assert.Equal("a", h.Older());
    }

    [Fact]
    public void Older_StopsAtFirstEntry()
    {
        var h = new CommandHistory(["a", "b"]);

        Assert.Equal("b", h.Older());
        Assert.Equal("a", h.Older());
        Assert.Equal("a", h.Older());
    }

    [Fact]
    public void Newer_PastLastEntry_IsEmpty_AndStaysThere()
    {
        var h = new CommandHistory(["a", "b"]);
        h.Older();
        h.Older();

        Assert.Equal("b", h.Newer());
        Assert.Equal("", h.Newer());
        Assert.Equal("", h.Newer());
        Assert.Equal("b", h.Older());
    }

    [Fact]
    public void Newer_AtStart_IsEmptyBecauseIndexIsPastEnd()
        => Assert.Equal("", new CommandHistory(["a"]).Newer());

    [Fact]
    public void Trim_KeepsLastEntries()
    {
        var list = Enumerable.Range(0, 105).Select(i => i.ToString()).ToList();

        var trimmed = CommandHistory.Trim(list, 100);

        Assert.Equal(100, trimmed.Count);
        Assert.Equal("5", trimmed[0]);
        Assert.Equal("104", trimmed[^1]);
    }

    [Fact]
    public void Trim_WithinLimit_ReturnsSameList()
    {
        var list = new List<string> { "a", "b" };

        Assert.Same(list, CommandHistory.Trim(list, 2));
    }
}
