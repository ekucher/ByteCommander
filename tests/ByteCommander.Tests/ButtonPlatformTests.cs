using System.Windows.Media.Imaging;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Tests;

/// <summary>Значки кнопок і запуск програм; сторонні програми тут не запускаються.</summary>
public class ButtonPlatformTests
{
    static string System32(string name) => Path.Combine(Environment.SystemDirectory, name);

    [Theory]
    [InlineData("shell32.dll", 0)]
    [InlineData("shell32.dll", 3)]
    [InlineData("notepad.exe", 0)]
    public async Task LoadAsync_IconFromLibrary_HasRequestedSizeAndIsFrozen(string file, int index)
    {
        var image = Assert.IsAssignableFrom<BitmapSource>(await LargeIcons.LoadAsync(System32(file), index, 48));

        Assert.True(image.IsFrozen);
        Assert.Equal(48, image.PixelWidth);
        Assert.Equal(48, image.PixelHeight);
    }

    [Fact]
    public async Task LoadAsync_DirectoryAndOrdinaryFile_GiveShellIcon()
    {
        using var ws = new TestWorkspace();
        var file = Path.Combine(ws.Root, "a.txt");
        File.WriteAllText(file, "x");

        foreach (var path in new[] { ws.Root, file })
        {
            var image = Assert.IsAssignableFrom<BitmapSource>(await LargeIcons.LoadAsync(path, 0, 32));
            Assert.True(image.IsFrozen);
            Assert.Equal(32, image.PixelWidth);
        }
    }

    [Fact]
    public async Task LoadAsync_SameRequest_IsCached()
    {
        var first = await LargeIcons.LoadAsync(System32("shell32.dll"), 5, 32);
        var second = await LargeIcons.LoadAsync(System32("SHELL32.DLL"), 5, 32);

        Assert.NotNull(first);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task LoadAsync_MissingFileOrIndex_GivesNull()
    {
        Assert.Null(await LargeIcons.LoadAsync(System32("немає-такого-файлу.exe"), 0, 32));
        Assert.Null(await LargeIcons.LoadAsync(System32("shell32.dll"), 100_000, 32));
        Assert.Null(await LargeIcons.LoadAsync("", 0, 32));
    }

    [Fact]
    public void Start_MissingProgram_ReturnsMessage()
    {
        using var ws = new TestWorkspace();
        var missing = Path.Combine(ws.Root, "немає.exe");

        var error = ProcessLauncher.Start(missing, "", "", runAsAdmin: false);

        Assert.NotNull(error);
        Assert.Contains(missing, error);
    }

    [Fact]
    public void Start_EmptyOrInexactName_ReturnsMessage()
    {
        Assert.NotNull(ProcessLauncher.Start(" ", "", "", runAsAdmin: false));
        Assert.NotNull(ProcessLauncher.Start(System32("notepad.exe."), "", "", runAsAdmin: false));
    }

    [Fact]
    public void WorkingDirectoryFor_MissingDirectory_FallsBackToProgramDirectory()
    {
        using var ws = new TestWorkspace();
        var program = System32("notepad.exe");

        Assert.Equal(ws.Root, ProcessLauncher.WorkingDirectoryFor(program, ws.Root));
        Assert.Equal(Environment.SystemDirectory, ProcessLauncher.WorkingDirectoryFor(program, Path.Combine(ws.Root, "нема")));
        Assert.Equal(Environment.SystemDirectory, ProcessLauncher.WorkingDirectoryFor(program, ""));
        Assert.Equal("", ProcessLauncher.WorkingDirectoryFor("notepad.exe", ""));
    }
}
