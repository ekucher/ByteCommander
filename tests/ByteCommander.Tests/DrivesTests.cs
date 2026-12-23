using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Диски й типові місця (Drives): назви типів — unit, решта — на реальній системі.</summary>
public sealed class DrivesTests
{
    [Theory]
    [InlineData(DriveType.Fixed, "Локальний диск")]
    [InlineData(DriveType.Removable, "Знімний диск")]
    [InlineData(DriveType.Network, "Мережевий диск")]
    [InlineData(DriveType.CDRom, "Оптичний привід")]
    [InlineData(DriveType.Ram, "RAM-диск")]
    [InlineData(DriveType.Unknown, "Диск")]
    [InlineData(DriveType.NoRootDirectory, "Диск")]
    public void TypeName_MapsDriveType(DriveType type, string expected) =>
        Assert.Equal(expected, Drives.TypeName(type));

    [Theory]
    [InlineData(@"D:\", @"C:\Projects\App", @"C:\Projects\App")]           // сусідня на цьому диску
    [InlineData(@"C:\Windows", @"C:\Projects\App", @"C:\Projects\App")]    // обидві на ньому, каталоги різні
    [InlineData(@"C:\Projects\App", @"c:\projects\app\", @"C:\")]         // уже там — у корінь
    [InlineData(@"C:\Windows", @"C:\", @"C:\")]
    [InlineData(@"C:\Windows", @"D:\Data", @"C:\")]
    [InlineData(@"D:\", @"\\?\C:\Projects", @"\\?\C:\Projects")]
    [InlineData(@"D:\", @"\\server\C\Data", @"C:\")]
    [InlineData(@"D:\", "sftp://user@host/C:/x", @"C:\")]
    [InlineData(@"D:\", "", @"C:\")]
    public void Target_FollowsOtherPanel_OnSameDrive(string current, string other, string expected) =>
        Assert.Equal(expected, Drives.Target(@"C:\", current, other));

    [Fact]
    public void Roots_ContainSystemDriveRoot_AndMatchList()
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory)!;

        var roots = Drives.Roots();

        Assert.Contains(roots, r => string.Equals(r, systemRoot, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Drives.List().Select(d => d.Root), roots);
    }

    [Fact]
    public void List_ContainsSystemDrive()
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory)!;

        var entry = Assert.Single(Drives.List(), d => string.Equals(d.Root, systemRoot, StringComparison.OrdinalIgnoreCase));

        Assert.False(string.IsNullOrEmpty(Drives.Describe(entry).Label));
    }

    [Fact]
    public void Free_SystemDirectory_ReturnsSizes()
    {
        var free = Drives.Free(Environment.SystemDirectory);

        Assert.NotNull(free);
        Assert.True(free.Value.Total > 0);
        Assert.InRange(free.Value.Free, 0, free.Value.Total);
    }

    [Fact]
    public void Places_AreExistingDirectories_AndIncludeTemp()
    {
        var places = Drives.Places();

        Assert.All(places, p => Assert.True(Directory.Exists(p.Path)));
        Assert.Contains(places, p => p.Path == Path.GetTempPath());
    }
}
