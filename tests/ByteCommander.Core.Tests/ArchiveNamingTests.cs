using ByteCommander.Core.Operations;

namespace ByteCommander.Core.Tests;

/// <summary>Правила імен ZIP-архівів: підказка основи, розширення, впізнавання.</summary>
public sealed class ArchiveNamingTests
{
    static IReadOnlyList<(string, bool)> T(params (string, bool)[] items) => items;

    [Fact]
    public void SingleFile_DropsExtension() =>
        Assert.Equal("report", ArchiveNaming.SuggestBaseName(T(("report.docx", false)), "dir"));

    [Fact]
    public void SingleFile_OnlyLastExtensionDropped() =>
        Assert.Equal("a.tar", ArchiveNaming.SuggestBaseName(T(("a.tar.gz", false)), "dir"));

    [Fact]
    public void SingleDirectory_KeepsFullName() =>
        Assert.Equal("my.folder", ArchiveNaming.SuggestBaseName(T(("my.folder", true)), "dir"));

    [Fact]
    public void Several_UseCurrentDirectoryName() =>
        Assert.Equal("photos", ArchiveNaming.SuggestBaseName(T(("a", false), ("b", true)), "photos"));

    [Theory]
    [InlineData("C:\\", "C")]
    [InlineData("D:", "D")]
    [InlineData("work\\", "work")]
    public void Several_TrimsDriveColonAndBackslash(string dirName, string expected) =>
        Assert.Equal(expected, ArchiveNaming.SuggestBaseName(T(("a", false), ("b", false)), dirName));

    [Fact]
    public void EmptyResult_FallsBackToArchive()
    {
        Assert.Equal("архів", ArchiveNaming.SuggestBaseName(T(("a", false), ("b", false)), ""));
        Assert.Equal("архів", ArchiveNaming.SuggestBaseName(T((".zip", false)), "dir"));
    }

    [Theory]
    [InlineData("a.zip", "a.zip")]
    [InlineData("a.ZIP", "a.ZIP")]
    [InlineData("a", "a.zip")]
    [InlineData("a.zip.bak", "a.zip.bak.zip")]
    [InlineData("a.rar", "a.rar.zip")]
    public void WithZipExtension_AppendsOnlyWhenMissing(string path, string expected) =>
        Assert.Equal(expected, ArchiveNaming.WithZipExtension(path));

    [Theory]
    [InlineData("a.zip", true)]
    [InlineData("A.Zip", true)]
    [InlineData("zip", false)]
    [InlineData("a.zipx", false)]
    [InlineData("a.zip ", false)]
    public void IsZip_MatchesExtensionIgnoringCase(string name, bool expected) =>
        Assert.Equal(expected, ArchiveNaming.IsZip(name));
}
