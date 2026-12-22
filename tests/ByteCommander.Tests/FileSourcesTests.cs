using ByteCommander.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ByteCommander.Tests;

public class FileSourcesTests
{
    [Fact]
    public async Task Local_source_reads_this_computer()
    {
        using var services = CompositionRoot.Build(new AppSettings());
        var source = services.GetRequiredService<FileSources>().Local;
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "вміст");
            var folder = Path.GetDirectoryName(file)!;
            Assert.Contains(await source.ListAsync(folder, default), e => e.Name == Path.GetFileName(file));
            using var text = new StreamReader(await source.OpenReadAsync(source.Combine(folder, Path.GetFileName(file)), default));
            Assert.Equal("вміст", await text.ReadToEndAsync());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData(@"\\?\Q:\a.\b", @"Q:\a.\b")]
    [InlineData(@"\\?\UNC\srv\share\a ", @"\\srv\share\a ")]
    [InlineData(@"\\srv\share", @"\\srv\share")]
    public void Path_is_shown_without_the_device_prefix(string path, string shown) => Assert.Equal(shown, new FileSources().Local.Display(path));
}
