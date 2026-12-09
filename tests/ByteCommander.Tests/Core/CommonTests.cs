using System.Globalization;
using ByteCommander.Core.Common;

namespace ByteCommander.Tests.Core;

/// <summary>
/// Чисті функції, винесені з Util у ByteCommander.Core.Common. Очікувані значення — явні літерали,
/// зняті зі старої реалізації Util.
/// </summary>
public sealed class SizeFormatTests
{
    [Theory]
    [InlineData(0L, "0 Б")]
    [InlineData(1L, "1 Б")]
    [InlineData(1023L, "1023 Б")]
    [InlineData(1024L, "1 КБ")]
    [InlineData(1025L, "1 КБ")]
    [InlineData(1536L, "1,5 КБ")]
    [InlineData(10240L, "10 КБ")]
    [InlineData(102400L, "100 КБ")]
    [InlineData(1048576L, "1 МБ")]
    [InlineData(1572864L, "1,5 МБ")]
    [InlineData(1073741824L, "1 ГБ")]
    [InlineData(1099511627776L, "1 ТБ")]
    [InlineData(1125899906842624L, "1 ПБ")]
    [InlineData(long.MaxValue, "8192 ПБ")]
    [InlineData(-1L, "-1 Б")]
    public void FormatSize_UkrainskaKultura(long bytes, string expected) =>
        WithCulture("uk-UA", () => Assert.Equal(expected, SizeFormat.FormatSize(bytes)));

    [Fact]
    public void FormatSize_InvariantnaKultura_KrapkaYakRozdilnyk() =>
        WithCulture("", () => Assert.Equal("1.5 КБ", SizeFormat.FormatSize(1536)));

    /// <summary>Десятковий роздільник залежить від культури, тож культуру фіксуємо й відновлюємо.</summary>
    static void WithCulture(string name, Action action)
    {
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(name);
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
        }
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
    public void Plural_Etalony(long n, string expected) =>
        Assert.Equal(expected, SizeFormat.Plural(n, "файл", "файли", "файлів"));

    [Theory]
    [InlineData(0L, "0 файлів")]
    [InlineData(1L, "1 файл")]
    [InlineData(2L, "2 файли")]
    [InlineData(5L, "5 файлів")]
    [InlineData(11L, "11 файлів")]
    [InlineData(21L, "21 файл")]
    [InlineData(25L, "25 файлів")]
    [InlineData(1000000L, "1000000 файлів")]
    [InlineData(-3L, "-3 файли")]
    [InlineData(long.MinValue + 1, "-9223372036854775807 файлів")]
    public void Count_Etalony(long n, string expected) =>
        Assert.Equal(expected, SizeFormat.Count(n, "файл", "файли", "файлів"));

    [Fact]
    public void Describe_OdneImya_ABagato()
    {
        Assert.Equal("«a.txt»", SizeFormat.Describe(["a.txt"]));
        Assert.Equal("2 об’єкти", SizeFormat.Describe(["a", "b"]));
        Assert.Equal("5 об’єктів", SizeFormat.Describe(["a", "b", "c", "d", "e"]));
        Assert.Equal("0 об’єктів", SizeFormat.Describe([]));
        Assert.Equal("2 об’єкти", SizeFormat.Describe(["x", "y"]));
        Assert.Equal("«Файл ї»", SizeFormat.Describe(["Файл ї"]));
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
    public void SplitMasks_Etalony(string input, string[] expected) =>
        Assert.Equal(expected, NameMask.SplitMasks(input));

    [Theory]
    [InlineData("*.txt", "A.TXT", true)]
    [InlineData("*.txt", "a.log", false)]
    [InlineData("*звіт*", "Мій ЗВІТ.docx", true)]
    [InlineData("a?c", "abc", true)]
    [InlineData("a?c", "abbc", false)]
    public void MatchAny_Etalony(string mask, string name, bool expected) =>
        Assert.Equal(expected, NameMask.MatchAny([mask], name));

    [Fact]
    public void MatchAny_BezMasok_False_ABagatoMasok_Odna()
    {
        Assert.False(NameMask.MatchAny([], "a"));
        Assert.True(NameMask.MatchAny(["*.log", "*.txt"], "a.txt"));
    }
}
