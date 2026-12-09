using ByteCommander.Core.Operations;
using ByteCommander.Platform.Windows;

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
    [InlineData("a.")] // кінцева крапка дозволена: точні шляхи \\?\ її підтримують
    [InlineData("a ")] // кінцевий пробіл дозволений з тієї самої причини
    [InlineData("ConsoleX")] // зарезервована назва — лише точний збіг базового імені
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
    [InlineData("a\\\\b")] // порожній сегмент
    [InlineData("\\a")] // ведучий роздільник
    [InlineData("a\\")] // кінцевий роздільник
    [InlineData("a\\ \\b")] // сегмент із самих пробілів
    [InlineData("CON\\a")]
    [InlineData("a\\nul.txt")]
    [InlineData("a\\b<c")]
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
    public void TrailingDotAndSpace_AreAllowed_BecauseExactPathHandlesThem()
    {
        // Регресійна прив’язка до коду: якщо ExactPath перестане вважати такі імена «точними», дозвіл стане помилковим.
        Assert.True(ExactPath.NeedsExact(@"C:\dir\a."));
        Assert.StartsWith(@"\\?\", ExactPath.Exact(@"C:\dir\a."), StringComparison.Ordinal);
        Assert.True(NameValidator.Validate("a.", NameKind.Segment).Ok);
        Assert.True(NameValidator.Validate("a ", NameKind.Segment).Ok);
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
