using System.Text;
using ByteCommander.Compare;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Перенесення в порівнянні рядків із файлу, частину байтів якого не вдалося прочитати.</summary>
public sealed class UnreadableTransferTests
{
    static (TextLines left, TextLines right, TextDiffResult diff) Compare(string left, string right)
    {
        var l = TextLines.Parse(left);
        var r = TextLines.Parse(right);
        return (l, r, TextDiff.Compare(l.Lines, r.Lines, new(false, false)));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void HunkCarriesUnreadable_ChecksOnlyTheSourceSide(bool toRight, bool expected)
    {
        // Знак «�» є лише зліва: загрозу несе тільки перенесення зліва направо.
        var (_, _, diff) = Compare("same\nbad � line\n", "same\ngood line\n");

        Assert.Equal(expected, TextDiff.HunkCarriesUnreadable(diff, 0, toRight));
    }

    [Fact]
    public void HunkCarriesUnreadable_IgnoresOtherBlocksAndCommonLines()
    {
        var (_, _, diff) = Compare("�\nclean\nsame\nbad �\n", "�\nother\nsame\nfine\n");

        Assert.False(TextDiff.HunkCarriesUnreadable(diff, 0, toRight: true));
        Assert.True(TextDiff.HunkCarriesUnreadable(diff, 1, toRight: true));
    }

    [Fact]
    public void InsertionWithoutUnreadableLines_IsClean()
    {
        var (_, _, diff) = Compare("a\nnew\n", "a\n");

        Assert.False(TextDiff.HunkCarriesUnreadable(diff, 0, toRight: true));
        Assert.False(TextDiff.HunkCarriesUnreadable(diff, 0, toRight: false));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void MissingBlock_IsClean(int hunk)
    {
        var (_, _, diff) = Compare("a\n", "b\n");

        Assert.False(TextDiff.HunkCarriesUnreadable(diff, hunk, toRight: true));
    }
}
