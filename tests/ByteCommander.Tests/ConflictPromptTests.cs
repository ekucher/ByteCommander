using ByteCommander.Dialogs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Чиста частина діалогу конфлікту (текст і відображення кнопок). Вікна не показуємо.</summary>
public sealed class ConflictPromptTests
{
    [Fact]
    public void Message_WithSourceInfo_ListsNewAndExisting()
        => Assert.Equal("Файл уже існує:\nC:\\d\\a.txt\n\nНовий:        1 КБ\nІснуючий:   2 КБ",
            ConflictPrompt.Message("C:\\d\\a.txt", "1 КБ", "2 КБ"));

    [Theory]
    [InlineData("sftp://h/a.txt", "", "sftp://h/a.txt")]
    [InlineData(@"C:\s\a.txt", "1 КБ", "C:\\s\\a.txt\n                    1 КБ")]
    public void Source_is_named_even_when_nothing_is_known_about_it(string src, string info, string expected)
        => Assert.Equal(expected, ConflictPrompt.From(src, info));

    [Fact]
    public void Message_WithoutSourceInfo_OmitsNewLine()
        => Assert.Equal("Файл уже існує:\nC:\\d\\a.txt\n\nІснуючий:   2 КБ",
            ConflictPrompt.Message("C:\\d\\a.txt", "", "2 КБ"));

    [Theory]
    [InlineData(0, ConflictChoice.Overwrite)]
    [InlineData(1, ConflictChoice.OverwriteAll)]
    [InlineData(2, ConflictChoice.Skip)]
    [InlineData(3, ConflictChoice.SkipAll)]
    [InlineData(4, ConflictChoice.Rename)]
    [InlineData(5, ConflictChoice.Cancel)]
    [InlineData(-1, ConflictChoice.Cancel)]
    [InlineData(99, ConflictChoice.Cancel)]
    public void ToChoice_MapsButtonIndex(int button, ConflictChoice expected)
        => Assert.Equal(expected, ConflictPrompt.ToChoice(button));
}

public sealed class FileSummaryTests : IDisposable
{
    readonly TestWorkspace ws = new();

    public void Dispose() => ws.Dispose();

    [Fact]
    public void Describe_ExistingFile_HasSizeAndDate()
    {
        var p = Path.Combine(ws.Root, "f.txt");
        File.WriteAllText(p, "abc");
        File.SetLastWriteTime(p, new DateTime(2024, 3, 5, 14, 7, 9));
        var s = FileSummary.Describe(p);
        Assert.EndsWith(",  05.03.2024 14:07:09", s);
        Assert.True(s.Length > ",  05.03.2024 14:07:09".Length);
    }

    [Fact]
    public void Describe_MissingFile_IsEmpty()
        => Assert.Equal("", FileSummary.Describe(Path.Combine(ws.Root, "nope.txt")));

    [Fact]
    public void Describe_InvalidPath_IsEmpty()
        => Assert.Equal("", FileSummary.Describe("bad\0path"));
}
