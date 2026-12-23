using ByteCommander.Compare;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Tests;

/// <summary>Рядок порівняння, один бік якого — на сервері.</summary>
public sealed class FolderRowTests
{
    static VfsEntry File(string name) => new(name, false, 1, default, false);

    static FolderRow Row(string? left, string? right) => new()
    {
        Entry = new FolderEntry
        {
            Name = (left ?? right)!,
            RelativePath = (left ?? right)!,
            Left = left == null ? null : File(left),
            Right = right == null ? null : File(right),
            LeftPath = left == null ? null : @"C:\x\" + left,
            RightPath = right == null ? null : "/x/" + right,
        },
        RightOnServer = true,
    };

    /// <summary>«/x/setup.exe» без цього був би файлом поточного диска: вікно показало б чужу іконку чи відкрило б чужий файл.</summary>
    [Fact]
    public void Server_path_is_never_a_local_one()
    {
        var row = Row("setup.exe", "setup.exe");
        Assert.Null(row.RightPath);
        Assert.EndsWith(@"C:\x\setup.exe", row.LeftPath);
        Assert.Null(Row(null, "setup.exe").RightPath);
    }

    [Theory]
    [InlineData("Readme.md", "README.md", "Readme.md ↔ README.md")]
    [InlineData("a", "a", "a")]
    [InlineData(null, "b", "b")]
    public void Both_spellings_are_shown(string? left, string? right, string name) => Assert.Equal(name, Row(left, right).Name);

    [Theory]
    [InlineData(null, "con", true)]
    [InlineData(null, "a:b", true)]
    [InlineData(null, "a.", true)]
    [InlineData(null, @"a\b", true)]
    [InlineData(null, "a.txt", false)]
    [InlineData("a.txt", null, false)]
    public void Name_impossible_in_windows_is_explained(string? left, string? right, bool explained) =>
        Assert.Equal(explained, Row(left, right).StatusText.Contains("неприпустиме у Windows"));

    [Theory]
    [InlineData("sftp://u@h/var/www", "/var/www", "sftp://u@h/var/www")]
    [InlineData(" sftp://u@h/www/site ", "/www/site ", "sftp://u@h/www/site ")]
    [InlineData("sftp://u@h/www/6\"", "/www/6\"", "sftp://u@h/www/6\"")]
    [InlineData("\"sftp://u@h/www\" ", "/www", "sftp://u@h/www")]
    [InlineData(" \"C:\\Windows\\\" ", null, null)]
    public void Typed_side_is_a_server_or_a_local_folder(string typed, string? path, string? text)
    {
        var side = CompareSide.Parse(typed);
        Assert.Equal(path != null, side.Server != null);
        if (path != null) Assert.Equal((path, text), (side.Path, side.Text));
        else Assert.EndsWith(@"C:\Windows", side.Path.TrimEnd('\\'));
    }
}
