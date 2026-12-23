using ByteCommander.Core.Navigation;

namespace ByteCommander.Core.Tests;

public sealed class DriveChoiceTests
{
    [Theory]
    [InlineData(@"D:\", @"C:\Projects\App", @"C:\", true)]              // сусідня на цьому диску
    [InlineData(@"C:\Windows", @"C:\Projects\App", @"c:\", true)]       // обидві на ньому, каталоги різні
    [InlineData(@"C:\Projects\App", @"c:\projects\app\", @"C:\", false)] // уже там — у корінь
    [InlineData(@"C:\Windows", @"D:\Data", @"D:\", false)]
    [InlineData(@"D:\", @"\\server\C\Data", @"\\server\C", false)]
    [InlineData(@"D:\", "sftp://user@host/x", "", false)]
    [InlineData(@"D:\", "", null, false)]
    public void Follows_other_panel_on_same_drive(string current, string other, string? otherRoot, bool expected) =>
        Assert.Equal(expected, DriveChoice.FollowsOther(@"C:\", current, other, otherRoot));
}
