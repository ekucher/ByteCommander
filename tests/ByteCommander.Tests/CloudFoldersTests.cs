using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

public sealed class CloudFoldersTests
{
    static ExplorerFolder Folder(string? name, string? icon, string? target) => new(name, icon, target);

    const string Icon = @"C:\Program Files\Nextcloud\nextcloud.exe";

    [Fact]
    public void Only_Nextcloud_entries_with_a_folder_are_listed()
    {
        var found = CloudFolders.Nextcloud(
        [
            Folder("Nextcloud2", Icon, @"E:\Work"),
            Folder("OneDrive - Personal", @"C:\Program Files\OneDrive\OneDrive.exe,5", null),
            Folder("Phone", @"C:\icons\phone.ico", @"C:\Phone"),
            Folder("Nextcloud", Icon, @"D:\NC"),
            Folder("Nextcloud", Icon, null),
        ]);

        Assert.Equal([("Nextcloud", @"D:\NC"), ("Nextcloud2", @"E:\Work")], found);
    }

    [Fact]
    public void Folder_is_offered_without_looking_at_its_drive()
    {
        var places = Drives.Places([("Nextcloud", @"\\no-such-server.invalid\share")]);

        Assert.Contains(places, p => p.Title == "Nextcloud" && p.Path == @"\\no-such-server.invalid\share");
    }

    [Fact]
    public void Same_folder_is_listed_once_and_a_missing_name_has_a_default()
    {
        var found = CloudFolders.Nextcloud([Folder(null, Icon, @"D:\NC"), Folder("Nextcloud", Icon, @"d:\nc\")]);

        Assert.Equal([("Nextcloud", @"D:\NC")], found);
    }
}
