using System.ComponentModel;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Tests;

/// <summary>Розбір UNC-шляхів і мережевих помилок для підтримки NAS (ADR-0024).</summary>
public sealed class UncPathTests
{
    [Theory]
    [InlineData(@"\\nas", "nas")]
    [InlineData(@"\\nas\", "nas")]
    [InlineData(@" ""\\nas"" ", "nas")]
    [InlineData("//nas/", "nas")]
    [InlineData(@"\\nas\video", null)]
    [InlineData(@"\\nas\video\2024", null)]
    [InlineData(@"C:\", null)]
    [InlineData(@"\\?\C:\x", null)]
    [InlineData(@"\\?\UNC\nas", null)]
    [InlineData(@"\\.\pipe", null)]
    [InlineData(@"\\", null)]
    [InlineData("", null)]
    public void ServerOf_RecognizesServerRootOnly(string path, string? expected) =>
        Assert.Equal(expected, UncPath.ServerOf(path));

    [Fact]
    public void SplitShareRoot_ReturnsServerAndShare_ForShareRootOnly()
    {
        Assert.Equal(("nas", "video"), UncPath.SplitShareRoot(@"\\nas\video\"));
        Assert.Null(UncPath.SplitShareRoot(@"\\nas\video\2024"));
        Assert.Null(UncPath.SplitShareRoot(@"\\nas"));
        Assert.Null(UncPath.SplitShareRoot(@"D:\video"));
    }

    [Theory]
    [InlineData(@"\\nas\video\2024\a.mkv", @"\\nas\video")]
    [InlineData(@"\\nas\video", @"\\nas\video")]
    [InlineData(@"\\nas", null)]
    [InlineData(@"C:\Users", null)]
    public void ShareRootOf_ReturnsShareRoot(string path, string? expected) =>
        Assert.Equal(expected, UncPath.ShareRootOf(path));

    [Theory]
    [InlineData(@"\\nas\video", @"\\nas")]
    [InlineData(@"\\nas\video\2024", null)]
    [InlineData(@"\\nas", null)]
    public void ServerRootOf_IsParentOfShareRoot(string path, string? expected) =>
        Assert.Equal(expected, UncPath.ServerRootOf(path));

    [Theory]
    [InlineData(@"\\nas\video\2024", 1326, false, @"\\nas\video")]
    [InlineData(@"\\nas\video\2024", 5, false, @"\\nas\video")]
    [InlineData(@"\\nas\video\private", 5, true, null)]   // шара відкривається: відмова — права на каталог
    [InlineData(@"\\nas\video", 5, true, @"\\nas\video")] // сам корінь: перевіряти нема чим
    [InlineData(@"\\nas", 5, false, @"\\nas\IPC$")]
    [InlineData(@"\\nas\video", 53, false, null)]         // сервер не знайдено
    [InlineData(@"C:\secret", 5, false, null)]
    public void LogonTarget_PromptsOnlyWhenTheShareItselfRefuses(string path, int error, bool shareListable, string? expected) =>
        Assert.Equal(expected, UncPath.LogonTarget(path, error, _ => shareListable));

    [Theory]
    [InlineData(@"\\nas", true)]
    [InlineData(@"\\nas\video\a", true)]
    [InlineData(@"C:\x", false)]
    [InlineData(@"\\?\C:\x", false)]
    [InlineData("sftp://nas/x", false)]
    public void IsUnc_OnlyForPlainNetworkPaths(string path, bool expected) =>
        Assert.Equal(expected, UncPath.IsUnc(path));

    [Theory]
    [InlineData(@"\\nas\", @"\\nas")]
    [InlineData("//nas/", @"\\nas")]
    [InlineData(@"\\nas\video\", @"\\nas\video")]
    public void NormalizeDir_KeepsServerAndShareRootsWithoutTrailingSeparator(string path, string expected) =>
        Assert.Equal(expected, ExactPath.NormalizeDir(path).TrimEnd('\\'));

    [Theory]
    [InlineData(5, true)]
    [InlineData(86, true)]
    [InlineData(1244, true)]
    [InlineData(1326, true)]
    [InlineData(53, false)]   // ERROR_BAD_NETPATH: сервер не знайдено — пароль не допоможе
    [InlineData(1219, false)] // ERROR_SESSION_CREDENTIAL_CONFLICT
    [InlineData(0, false)]
    public void NeedsCredentials_OnlyForLogonErrors(int error, bool expected) =>
        Assert.Equal(expected, UncPath.NeedsCredentials(error));

    [Fact]
    public void Win32ErrorOf_ReadsCodeFromDotNetExceptions()
    {
        Assert.Equal(5, UncPath.Win32ErrorOf(new UnauthorizedAccessException()));
        Assert.Equal(1326, UncPath.Win32ErrorOf(new IOException("x", unchecked((int)0x8007052E))));
        Assert.Equal(53, UncPath.Win32ErrorOf(new Win32Exception(53)));
        Assert.Equal(0, UncPath.Win32ErrorOf(new InvalidOperationException()));
    }

    [Fact]
    public void VisibleShares_ShowsDiskSharesAndHidesAdminOnesUnlessRequested()
    {
        (string, uint)[] shares =
        [
            ("video", 0),
            ("photo", 0),
            ("IPC$", 0x80000003),   // IPC, спеціальна
            ("ADMIN$", 0x80000000), // диск, спеціальна
            ("backup$", 0),         // прихована вручну
            ("printer", 1),         // черга друку
        ];

        Assert.Equal(["video", "photo"], UncPath.VisibleShares(shares, includeHidden: false));
        Assert.Equal(["video", "photo", "ADMIN$", "backup$"], UncPath.VisibleShares(shares, includeHidden: true));
    }

    [Fact]
    public void DateText_IsEmptyForAnEntryWithoutDate_SuchAsAShare()
    {
        var share = new Models.FileItem { Name = "video", FullPath = @"\\nas\video", IsDirectory = true };

        Assert.Equal("", share.DateText);
    }
}
