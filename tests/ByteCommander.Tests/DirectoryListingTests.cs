using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Завантаження каталогу панелі (DirectoryListing) і перевірки локальних шляхів (LocalPaths) на реальній ФС.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class DirectoryListingTests(TestWorkspace ws)
{
    static string Raw(string path) => @"\\?\" + path;

    [Fact]
    public void Load_PutsParentEntryFirst_AndListsFilesAndDirectories()
    {
        var d = ws.Fresh("listing-basic");
        Directory.CreateDirectory(Path.Combine(d, "sub"));
        File.WriteAllText(Path.Combine(d, "a.txt"), "12345");

        var list = DirectoryListing.Load(d, showHidden: false);

        Assert.Equal("..", list[0].Name);
        Assert.True(list[0].IsParent);
        Assert.True(list[0].IsDirectory);
        Assert.Equal(Directory.GetParent(d)!.FullName, list[0].FullPath);
        Assert.Equal(["a.txt", "sub"], list.Skip(1).Select(i => i.Name).Order().ToArray());
        var file = list.Single(i => i.Name == "a.txt");
        Assert.False(file.IsDirectory);
        Assert.Equal(5, file.Size);
        Assert.True(list.Single(i => i.Name == "sub").IsDirectory);
    }

    [Fact]
    public void Load_RootDirectory_HasNoParentEntry()
    {
        var root = Path.GetPathRoot(ws.Root)!;

        var list = DirectoryListing.Load(root, showHidden: true);

        Assert.DoesNotContain(list, i => i.IsParent);
        Assert.DoesNotContain(list, i => i.Name == "..");
    }

    [Fact]
    public void Load_HidesHiddenAndSystem_UnlessShowHidden()
    {
        var d = ws.Fresh("listing-hidden");
        File.WriteAllText(Path.Combine(d, "plain.txt"), "x");
        var hidden = Path.Combine(d, "hidden.txt");
        var system = Path.Combine(d, "system.txt");
        File.WriteAllText(hidden, "x");
        File.WriteAllText(system, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        File.SetAttributes(system, FileAttributes.System);

        var without = DirectoryListing.Load(d, showHidden: false).Select(i => i.Name).ToArray();
        var with = DirectoryListing.Load(d, showHidden: true).Select(i => i.Name).ToArray();

        Assert.Contains("plain.txt", without);
        Assert.DoesNotContain("hidden.txt", without);
        Assert.DoesNotContain("system.txt", without);
        Assert.Contains("hidden.txt", with);
        Assert.Contains("system.txt", with);
    }

    [Fact]
    public void Load_MissingDirectory_ThrowsDirectoryNotFound_WithOriginalMessage()
    {
        var missing = Path.Combine(ws.Root, "listing-missing-" + Guid.NewGuid().ToString("N"));

        var ex = Assert.Throws<DirectoryNotFoundException>(() => DirectoryListing.Load(missing, showHidden: false));

        Assert.Equal("Каталог не існує.", ex.Message);
    }

    [Theory]
    [InlineData("odd.")]
    [InlineData("odd ")]
    public void Load_NameWithTrailingDotOrSpace_GetsExactPath(string odd)
    {
        var d = ws.Fresh($"listing-odd-{(int)odd[^1]}");
        File.WriteAllText(Path.Combine(d, "normal.txt"), "x");
        File.WriteAllText(Raw(Path.Combine(d, odd)), "ODD");

        var item = DirectoryListing.Load(d, showHidden: false).Single(i => i.Name == odd);

        Assert.Equal(ExactPath.Exact(Path.Combine(d, odd)), item.FullPath);
        Assert.Equal("ODD", File.ReadAllText(item.FullPath));

        foreach (var f in Directory.EnumerateFiles(Raw(d))) File.Delete(f);
    }

    [Fact]
    public void LocalPaths_ExistenceChecks()
    {
        var d = ws.Fresh("localpaths-exists");
        var file = Path.Combine(d, "f.txt");
        File.WriteAllText(file, "x");

        Assert.True(LocalPaths.DirectoryExists(d));
        Assert.False(LocalPaths.DirectoryExists(file));
        Assert.False(LocalPaths.DirectoryExists(null));
        Assert.True(LocalPaths.FileExists(file));
        Assert.False(LocalPaths.FileExists(d));
        Assert.False(LocalPaths.FileExists(Path.Combine(d, "nope.txt")));
    }

    [Fact]
    public void LocalPaths_NearestExistingDirectory_ClimbsToFirstExistingAncestor()
    {
        var d = ws.Fresh("localpaths-nearest");

        Assert.Equal(d, LocalPaths.NearestExistingDirectory(d));
        Assert.Equal(d, LocalPaths.NearestExistingDirectory(Path.Combine(d, "gone", "deeper", "still")));
        Assert.Null(LocalPaths.NearestExistingDirectory(null));
    }
}
