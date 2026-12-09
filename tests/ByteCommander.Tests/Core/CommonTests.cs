using ByteCommander.Core.Common;

namespace ByteCommander.Tests.Core;

/// <summary>
/// Винесені з Util чисті функції (ByteCommander.Core.Common): поведінка рівна переадресаціям у Util
/// і незалежним еталонним значенням.
/// </summary>
public sealed class SizeFormatTests
{
    [Theory]
    [InlineData(0L, "0 Б")]
    [InlineData(1023L, "1023 Б")]
    [InlineData(1024L, "1 КБ")]
    [InlineData(1536L, "1,5 КБ")]
    [InlineData(102400L, "100 КБ")]
    [InlineData(1048576L, "1 МБ")]
    [InlineData(long.MaxValue, "8192 ПБ")]
    public void FormatSize_RivnaUtil(long bytes, string expectedInvariantOrUk)
    {
        var actual = SizeFormat.FormatSize(bytes);
        Assert.Equal(Util.FormatSize(bytes), actual);
        // \u0414\u0435\u0441\u044f\u0442\u043a\u043e\u0432\u0438\u0439 \u0440\u043e\u0437\u0434\u0456\u043b\u044c\u043d\u0438\u043a \u0437\u0430\u043b\u0435\u0436\u0438\u0442\u044c \u0432\u0456\u0434 \u043a\u0443\u043b\u044c\u0442\u0443\u0440\u0438, \u0442\u043e\u0436 \u0437\u0432\u0456\u0440\u044f\u0454\u043c\u043e \u043b\u0438\u0448\u0435 \u0447\u0438\u0441\u043b\u043e \u0437 \u043e\u0434\u0438\u043d\u0438\u0446\u0435\u044e: \u0437\u043d\u0430\u0447\u0435\u043d\u043d\u044f \u0437 Util \u0443\u0436\u0435 \u0440\u0456\u0432\u043d\u0435.
        Assert.EndsWith(expectedInvariantOrUk[^2..], actual);
    }

    [Theory]
    [InlineData(1, "файл")]
    [InlineData(2, "файли")]
    [InlineData(4, "файли")]
    [InlineData(5, "файлів")]
    [InlineData(11, "файлів")]
    [InlineData(12, "файлів")]
    [InlineData(21, "файл")]
    [InlineData(22, "файли")]
    [InlineData(111, "файлів")]
    [InlineData(0, "файлів")]
    [InlineData(-3, "файли")]
    [InlineData(long.MinValue + 1, "файлів")]
    public void Plural_RivnaUtil(long n, string expected)
    {
        var actual = SizeFormat.Plural(n, "файл", "файли", "файлів");
        Assert.Equal(expected, actual);
        Assert.Equal(Util.Plural(n, "файл", "файли", "файлів"), actual);
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(3L)]
    [InlineData(25L)]
    public void Count_RivnaUtil(long n)
    {
        Assert.Equal(Util.Count(n, "файл", "файли", "файлів"), SizeFormat.Count(n, "файл", "файли", "файлів"));
        Assert.StartsWith($"{n} ", SizeFormat.Count(n, "файл", "файли", "файлів"));
    }

    [Fact]
    public void Describe_OdneImya_ABagato()
    {
        Assert.Equal("«a.txt»", SizeFormat.Describe(["a.txt"]));
        Assert.Equal("2 об’єкти", SizeFormat.Describe(["a", "b"]));
        Assert.Equal("5 об’єктів", SizeFormat.Describe(["a", "b", "c", "d", "e"]));
        Assert.Equal("0 об’єктів", SizeFormat.Describe([]));
        Assert.Equal(Util.Describe(["x", "y"]), SizeFormat.Describe(["x", "y"]));
        Assert.Equal(Util.Describe(["Файл ї"]), SizeFormat.Describe(["Файл ї"]));
    }
}

public sealed class NameMaskTests
{
    [Theory]
    [InlineData("*.txt; *.log", new[] { "*.txt", "*.log" })]
    [InlineData("abc", new[] { "*abc*" })]
    [InlineData("*.*", new[] { "*" })]
    [InlineData("", new[] { "*" })]
    [InlineData("  ;, ", new[] { "*" })]
    [InlineData("a?c,b", new[] { "a?c", "*b*" })]
    [InlineData("звіт", new[] { "*звіт*" })]
    public void SplitMasks_RivnaUtil(string input, string[] expected)
    {
        Assert.Equal(expected, NameMask.SplitMasks(input));
        Assert.Equal(Util.SplitMasks(input), NameMask.SplitMasks(input));
    }

    [Theory]
    [InlineData("*.txt", "A.TXT", true)]
    [InlineData("*.txt", "a.log", false)]
    [InlineData("*звіт*", "Мій ЗВІТ.docx", true)]
    [InlineData("a?c", "abc", true)]
    [InlineData("a?c", "abbc", false)]
    public void MatchAny_RivnaUtil(string mask, string name, bool expected)
    {
        var masks = new[] { mask };
        Assert.Equal(expected, NameMask.MatchAny(masks, name));
        Assert.Equal(Util.MatchAny(masks, name), NameMask.MatchAny(masks, name));
    }

    [Fact]
    public void MatchAny_BezMasok_False_ABagatoMasok_Odna()
    {
        Assert.False(NameMask.MatchAny([], "a"));
        Assert.True(NameMask.MatchAny(["*.log", "*.txt"], "a.txt"));
    }
}

public sealed class ExactPathTests
{
    static readonly string Long = new('d', 120);

    public static TheoryData<string> Paths => new()
    {
        @"C:\a\b.txt",
        @"C:\a\b.",
        @"C:\a \b",
        @"C:\a\..\b.",
        @"C:\a/b/c ",
        @"\\server\share\dir.\f",
        @"\\?\C:\a\b.",
        @"\\?\C:\a\b",
        @"\\?\UNC\server\share\x ",
        @"relative\a.",
        @"C:\папка.\файл ",
        @"C:\Ünïcödé\日本語.txt",
        @"C:\" + @"dd\" + "",
        @"C:\" + "d\\",
    };

    public static TheoryData<string> LongPaths => new()
    {
        @"C:\" + new string('d', 120) + @"\" + new string('e', 120) + @"\" + new string('f', 120) + ".",
        @"C:\" + new string('ж', 130) + @"\" + new string('я', 130) + " ",
        @"\\?\C:\" + new string('d', 200) + @"\" + new string('e', 200),
    };

    [Theory]
    [MemberData(nameof(Paths))]
    [MemberData(nameof(LongPaths))]
    public void NeedsExact_Exact_Plain_RivniUtil(string path)
    {
        Assert.Equal(Util.NeedsExact(path), ExactPath.NeedsExact(path));
        Assert.Equal(Util.Exact(path), ExactPath.Exact(path));
        Assert.Equal(Util.Plain(path), ExactPath.Plain(path));
    }

    [Fact]
    public void NeedsExact_Exact_Plain_Etalony()
    {
        Assert.True(ExactPath.NeedsExact(@"C:\a\b."));
        Assert.True(ExactPath.NeedsExact(@"C:\a \b"));
        Assert.False(ExactPath.NeedsExact(@"C:\a\..\b"));
        Assert.False(ExactPath.NeedsExact(@"C:\a\b.txt"));
        Assert.Equal(@"\\?\C:\a\b.", ExactPath.Exact(@"C:\a\b."));
        Assert.Equal(@"\\?\C:\a\b.", ExactPath.Exact(@"C:/a/b."));
        Assert.Equal(@"\\?\UNC\srv\sh\x.", ExactPath.Exact(@"\\srv\sh\x."));
        Assert.Equal(@"C:\a\b", ExactPath.Exact(@"C:\a\b"));
        Assert.Equal(@"rel\a.", ExactPath.Exact(@"rel\a."));
        Assert.Equal(@"\\srv\sh\x", ExactPath.Plain(@"\\?\UNC\srv\sh\x"));
        Assert.Equal(@"C:\a", ExactPath.Plain(@"\\?\C:\a"));
        Assert.Equal(@"C:\a", ExactPath.Plain(@"C:\a"));
    }

    [Theory]
    [MemberData(nameof(Paths))]
    [MemberData(nameof(LongPaths))]
    [InlineData("C:")]
    [InlineData(@"""C:\Program Files""")]
    [InlineData(@"  C:\temp\  ")]
    [InlineData(@"C:\temp\..\x\")]
    [InlineData(@"C:\")]
    public void NormalizeDir_AsDirTarget_RivniUtil(string path)
    {
        Assert.Equal(Util.AsDirTarget(path), ExactPath.AsDirTarget(path));
        string? expected = null, actual = null;
        Exception? e1 = null, e2 = null;
        try { expected = Util.NormalizeDir(path); } catch (Exception e) { e1 = e; }
        try { actual = ExactPath.NormalizeDir(path); } catch (Exception e) { e2 = e; }
        Assert.Equal(expected, actual);
        Assert.Equal(e1?.GetType(), e2?.GetType());
    }

    [Fact]
    public void NormalizeDir_AsDirTarget_Etalony()
    {
        Assert.Equal(@"C:\", ExactPath.NormalizeDir("C:"));
        Assert.Equal(@"C:\Program Files", ExactPath.NormalizeDir(@"""C:\Program Files\"""));
        Assert.Equal(@"\\?\C:\a\b ", ExactPath.NormalizeDir(@"\\?\C:\a\b \"));
        Assert.Equal(@"C:\a\b", ExactPath.NormalizeDir(@"\\?\C:\a\b"));
        Assert.Equal(@"C:\a\", ExactPath.AsDirTarget(@"C:\a"));
        Assert.Equal(@"C:\a\", ExactPath.AsDirTarget(@"C:\a\\/"));
    }

    [Theory]
    [InlineData(@"C:\A\b", @"c:\a\B\")]
    [InlineData(@"C:\a\b", @"C:\a\c")]
    [InlineData(@"\\?\C:\a\b.", @"C:\a\b.")]
    [InlineData(@"C:\a\b\c", @"C:\a\b")]
    [InlineData(@"C:\a\bc", @"C:\a\b")]
    [InlineData(@"C:\a", @"D:\a")]
    [InlineData(@"\\?\UNC\srv\sh\x", @"\\srv\sh\x")]
    [InlineData(@"C:\папка\Файл", @"c:\ПАПКА\файл")]
    [InlineData(@"C:\a\..\b", @"C:\b")]
    public void Comparisons_RivniUtil(string a, string b)
    {
        Assert.Equal(Util.PathEquals(a, b), ExactPath.PathEquals(a, b));
        Assert.Equal(Util.PathEquals(b, a), ExactPath.PathEquals(b, a));
        Assert.Equal(Util.IsSubPathOf(a, b), ExactPath.IsSubPathOf(a, b));
        Assert.Equal(Util.IsSubPathOf(b, a), ExactPath.IsSubPathOf(b, a));
        Assert.Equal(Util.SameVolume(a, b), ExactPath.SameVolume(a, b));
    }

    [Fact]
    public void Comparisons_Etalony()
    {
        Assert.True(ExactPath.PathEquals(@"C:\A\b", @"c:\a\B\"));
        Assert.False(ExactPath.PathEquals(@"C:\a\b", @"C:\a\c"));
        Assert.True(ExactPath.PathEquals(@"\\?\C:\a", @"C:\a"));
        Assert.True(ExactPath.IsSubPathOf(@"C:\a\b\c", @"C:\a\b"));
        Assert.False(ExactPath.IsSubPathOf(@"C:\a\bc", @"C:\a\b"));
        Assert.True(ExactPath.IsSubPathOf(@"C:\a\b", @"C:\a\b"));
        Assert.True(ExactPath.SameVolume(@"C:\a", @"c:\b\c"));
        Assert.False(ExactPath.SameVolume(@"C:\a", @"D:\a"));
    }
}
