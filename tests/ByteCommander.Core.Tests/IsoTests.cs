using System.IO.Compression;
using System.Text;
using ByteCommander.Core.Archives;
using DiscUtils.Iso9660;

namespace ByteCommander.Core.Tests;

public sealed class IsoTests : IDisposable
{
    sealed class NoStore : IArchivePasswordStore
    {
        public IReadOnlyList<string> Load() => [];
        public void Add(string password) { }
    }

    readonly string image = Path.Combine(Path.GetTempPath(), $"bc-{Guid.NewGuid():N}.iso");

    public IsoTests()
    {
        var builder = new CDBuilder { UseJoliet = true };
        builder.AddFile(@"Тека\Довге ім'я файлу.txt", Encoding.UTF8.GetBytes("вміст"));
        builder.Build(image);
    }

    public void Dispose() => File.Delete(image);

    [Fact]
    public void Iso_is_listed_and_read_like_an_archive()
    {
        var session = new ArchiveSession(Encoding.UTF8, new NoStore(), (_, _) => null);

        var index = session.Open(image);
        string? text = null;
        session.Read(image, session.PasswordFor(image), e => !e.IsDirectory,
            (_, s) => { text = new StreamReader(s).ReadToEnd(); return false; });

        Assert.True(ArchivePath.IsArchiveName(image));
        Assert.Equal("Тека", Assert.Single(index.List("")!).Name);
        Assert.Equal("Довге ім'я файлу.txt", Assert.Single(index.List("Тека")!).Name);
        Assert.Equal("вміст", text);
    }

    /// <summary>Образ зроблено засобами Windows (IMAPI2, UDF 1.02): <c>dir\long file name udf.txt</c>.</summary>
    [Fact]
    public void Udf_is_listed_and_read()
    {
        var udf = image + ".udf.iso";
        using (var source = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "udf102.iso.gz")), CompressionMode.Decompress))
        using (var target = File.Create(udf))
            source.CopyTo(target);
        try
        {
            var session = new ArchiveSession(Encoding.UTF8, new NoStore(), (_, _) => null);
            string? text = null;

            var file = Assert.Single(session.Open(udf).List("dir")!);
            session.Read(udf, null, e => !e.IsDirectory, (_, s) => { text = new StreamReader(s).ReadToEnd(); return false; });

            Assert.Equal("long file name udf.txt", file.Name);
            Assert.Equal("udf-content", text);
        }
        finally
        {
            File.Delete(udf);
        }
    }
}
