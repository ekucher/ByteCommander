using ByteCommander.Core.Operations;

namespace ByteCommander.Tests.Core;

/// <summary>
/// Перевірка імен у ByteCommander.Core.Operations. Очікування зняті з правил AGENTS/F-05/F-06; регресійні кейси позначені.
/// </summary>
public sealed class NameValidatorTests
{
    [Theory]
    [InlineData("новий.txt")]
    [InlineData("file name")]
    [InlineData("a")]
    [InlineData("a.b.c")]
    [InlineData("a.")] // кінцева крапка не відхиляється (поведінка поза F-05/F-06 не змінюється)
    [InlineData("a ")] // кінцевий пробіл не відхиляється з тієї самої причини
    [InlineData("ConsoleX")] // зарезервована назва — лише точний збіг базового імені
    [InlineData(".gitignore")]
    [InlineData("..a")]
    [InlineData("a..b")]
    public void Segment_ValidNames_Pass(string name)
    {
        var check = NameValidator.Validate(name, NameKind.Segment);
        Assert.True(check.Ok, check.Error);
        Assert.Null(check.Error);
    }

    [Theory]
    [InlineData("a\\b")] // F-06: роздільник у сегменті
    [InlineData("a/b")]
    [InlineData("..\\x")] // F-06: вихід за межі каталогу
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("...")]
    [InlineData("x:y")] // F-05: потік NTFS
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a\"b")]
    [InlineData("a|b")]
    [InlineData("a?b")]
    [InlineData("a*b")]
    [InlineData("a\tb")] // керівний символ
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("Com1")]
    [InlineData("COM1 ")]
    [InlineData("lpt9.log")]
    [InlineData("COM¹")] // надрядкова цифра: зарезервована
    [InlineData("lpt³.txt")]
    [InlineData(" ")]
    [InlineData("")]
    [InlineData(null)]
    public void Segment_InvalidNames_Fail(string? name)
    {
        var check = NameValidator.Validate(name, NameKind.Segment);
        Assert.False(check.Ok);
        Assert.False(string.IsNullOrWhiteSpace(check.Error));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("a\\b\\c")] // MkDir: вкладені каталоги дозволені
    [InlineData("a/b")]
    [InlineData("a.")]
    [InlineData("папка\\файл.txt")]
    [InlineData("a\\b.c\\d ")]
    [InlineData("a\\\\b")] // подвійний роздільник: пропускається, як сьогодні в MkDir
    [InlineData("a\\")] // кінцевий роздільник: пропускається
    [InlineData("a/")]
    [InlineData(".gitignore")]
    [InlineData("..a")]
    [InlineData("a..b")]
    public void RelativePath_ValidPaths_Pass(string name)
    {
        var check = NameValidator.Validate(name, NameKind.RelativePath);
        Assert.True(check.Ok, check.Error);
        Assert.Null(check.Error);
    }

    [Theory]
    [InlineData("..\\x")] // F-06
    [InlineData("..")] // F-06
    [InlineData("a\\..\\b")] // F-06: «..» в середині теж виводить за межі
    [InlineData("a\\.\\b")]
    [InlineData("x:y")] // F-05
    [InlineData("\\a")] // ведучий роздільник
    [InlineData("/a")]
    [InlineData("a\\ \\b")] // сегмент із самих пробілів
    [InlineData("a\\ ")] // кінцевий сегмент із самих пробілів
    [InlineData("CON\\a")]
    [InlineData("a\\nul.txt")]
    [InlineData("a\\b<c")]
    [InlineData("COM²\\x")] // надрядкова цифра в сегменті шляху
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void RelativePath_InvalidPaths_Fail(string? name)
    {
        var check = NameValidator.Validate(name, NameKind.RelativePath);
        Assert.False(check.Ok);
        Assert.False(string.IsNullOrWhiteSpace(check.Error));
    }

    [Fact]
    public void TrailingDot_IsNotRejected()
    {
        Assert.True(NameValidator.Validate("a.", NameKind.Segment).Ok);
    }

    [Fact]
    public void Error_IsNonEmpty_ForEachRejectionKind()
    {
        var samples = new[] { "a\\b", "x:y", "..", "CON", "a<b", " " };
        foreach (var s in samples)
        {
            var check = NameValidator.Validate(s, NameKind.Segment);
            Assert.False(check.Ok);
            Assert.NotNull(check.Error);
            Assert.NotEmpty(check.Error!);
        }
    }
}
