using ByteCommander.Services;

namespace ByteCommander.Tests;

public sealed class LocalPathsTests : IDisposable
{
    readonly string temp = Directory.CreateTempSubdirectory("bc-localpaths-").FullName;

    public void Dispose() => Directory.Delete(temp, true);

    [Fact]
    public void Plain_file_is_local()
    {
        var file = Path.Combine(temp, "a.txt");
        File.WriteAllText(file, "x");

        Assert.True(LocalPaths.IsPlainLocal(file));
    }

    [Theory]
    [InlineData("sftp://u@host/dir/a.txt")]
    [InlineData("ftp://u@host/a.txt")]
    [InlineData("ftps://u@host/a.txt")]
    public void Server_path_is_not_local(string path) => Assert.False(LocalPaths.IsPlainLocal(path));

    [Fact]
    public void Path_inside_archive_is_not_local()
    {
        var zip = Path.Combine(temp, "pack.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            archive.CreateEntry("inner/a.txt");

        Assert.False(LocalPaths.IsPlainLocal(Path.Combine(zip, "inner", "a.txt")));
        Assert.True(LocalPaths.IsPlainLocal(zip));
    }
}
