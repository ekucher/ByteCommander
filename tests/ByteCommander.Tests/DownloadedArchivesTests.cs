using ByteCommander.Services;

namespace ByteCommander.Tests;

public sealed class DownloadedArchivesTests : IDisposable
{
    const string Origin = "sftp://u@h/a.mdz";
    static readonly DateTime T = new(2026, 12, 18, 2, 0, 0);
    readonly string dir = Directory.CreateTempSubdirectory("bc-dl-").FullName;
    readonly DownloadedArchives archives = new(TimeSpan.FromMinutes(10));
    readonly string file;

    public DownloadedArchivesTests()
    {
        file = Path.Combine(dir, "a.mdz");
        File.WriteAllText(file, "x");
        archives.Add(dir, Origin, file, 1, T, T);
    }

    public void Dispose()
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    [Fact]
    public void Same_file_is_reused_and_changed_one_is_not()
    {
        Assert.Equal(file, archives.Find(Origin, 1, T, T));
        Assert.Null(archives.Find(Origin, 2, T, T));
        Assert.Null(archives.Find(Origin, 1, T.AddSeconds(1), T));
    }

    [Fact]
    public async Task Copy_is_deleted_only_after_being_left_long_enough()
    {
        await archives.Sweep([file + @"\inside"], T.AddHours(1));
        await archives.Sweep([], T.AddHours(1).AddMinutes(9));
        Assert.True(File.Exists(file));

        await archives.Sweep([], T.AddHours(1).AddMinutes(10));

        Assert.False(Directory.Exists(dir));
        Assert.Null(archives.OriginOf(dir));
    }
}
