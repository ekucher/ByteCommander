using System.IO.Compression;
using System.Text;
using ByteCommander.Core.Archives;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Розпакування й перегляд архівів на справжній ФС (фікстури спільні з Core.Tests).</summary>
public sealed class ArchiveExtractTests : IDisposable
{
    readonly string temp = Directory.CreateTempSubdirectory("bc-extract-").FullName;

    public void Dispose() => Directory.Delete(temp, true);

    static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    sealed class NoStore : IArchivePasswordStore
    {
        public IReadOnlyList<string> Load() => [];
        public void Add(string password) { }
    }

    static ArchiveSession Session() => new(Encoding.UTF8, new NoStore(), (_, _) => new ArchivePasswordAnswer("secret", false));

    static FileOperation Op(ConflictChoice answer) => new(new ProgressState(), (_, _) => answer);

    string Out(string name) => Path.Combine(temp, name);

    [Theory]
    [InlineData("plain.mdz")]
    [InlineData("enc.mdz")]
    [InlineData("enchdr.mdz")]
    [InlineData("aes.zip")]
    [InlineData("t.tar")]
    [InlineData("t.tar.gz")]
    public void Extracts_whole_archive(string name)
    {
        var op = Op(ConflictChoice.Cancel);
        op.Extract(Session(), Fixture(name), [], "", Out("all"), default);

        Assert.Empty(op.Errors);
        Assert.Equal("hello\n", File.ReadAllText(Out(@"all\a.txt")));
        Assert.Equal(3000, new FileInfo(Out(@"all\docs\деталі\b.bin")).Length);
    }

    [Fact]
    public void Extracts_selected_directory_relative_to_current_one()
    {
        var op = Op(ConflictChoice.Cancel);
        op.Extract(Session(), Fixture("enc.mdz"), ["docs/деталі"], "docs", Out("sel"), default);

        Assert.Empty(op.Errors);
        Assert.True(File.Exists(Out(@"sel\деталі\b.bin")));
        Assert.False(File.Exists(Out(@"sel\нотатка.md")));
        Assert.False(File.Exists(Out(@"sel\a.txt")));
    }

    [Fact]
    public void Single_file_can_get_new_name()
    {
        Op(ConflictChoice.Cancel).Extract(Session(), Fixture("plain.mdz"), ["a.txt"], "", Out("one"), default, "renamed.txt");
        Assert.Equal("hello\n", File.ReadAllText(Out(@"one\renamed.txt")));
    }

    [Fact]
    public void Skipped_conflict_keeps_file_and_extracts_the_rest_of_solid_archive()
    {
        Directory.CreateDirectory(Out("skip"));
        File.WriteAllText(Out(@"skip\a.txt"), "mine");
        var state = new ProgressState();
        var op = new FileOperation(state, (_, _) => ConflictChoice.Skip);

        op.Extract(Session(), Fixture("plain.mdz"), [], "", Out("skip"), default);

        Assert.Equal("mine", File.ReadAllText(Out(@"skip\a.txt")));
        Assert.True(File.Exists(Out(@"skip\docs\нотатка.md")));
        Assert.Equal(state.TotalFiles, state.DoneFiles);
    }

    [Fact]
    public void Dangerous_entries_stay_inside_destination()
    {
        var zipPath = Out("slip.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            foreach (var name in new[] { "../evil.txt", "NUL", "sub/com1.log", "file.txt:stream", "good.txt" })
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write("data");
            }

        var op = Op(ConflictChoice.Overwrite);
        op.Extract(Session(), zipPath, [], "", Out(@"slip\dest"), default);

        Assert.Equal(["good.txt"], Directory.GetFiles(Out(@"slip\dest"), "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.False(File.Exists(Out(@"slip\evil.txt")));
        Assert.Equal(4, op.Errors.Count);
    }

    [Fact]
    public void Corrupted_data_does_not_replace_existing_file()
    {
        var zipPath = Out("crc.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var s = zip.CreateEntry("a.txt", CompressionLevel.NoCompression).Open())
            s.Write("AAAAAAAAAAAAAAAA"u8);
        var bytes = File.ReadAllBytes(zipPath);
        bytes[bytes.AsSpan().IndexOf("AAAA"u8) + 2] = (byte)'B';
        File.WriteAllBytes(zipPath, bytes);
        Directory.CreateDirectory(Out("crc"));
        File.WriteAllText(Out(@"crc\a.txt"), "original");

        var op = Op(ConflictChoice.Overwrite);
        op.Extract(Session(), zipPath, [], "", Out("crc"), default);

        Assert.Single(op.Errors);
        Assert.Equal("original", File.ReadAllText(Out(@"crc\a.txt")));
    }

    [Fact]
    public void Entry_larger_than_declared_is_stopped_at_declared_size()
    {
        // Заявлено 1000 байтів, насправді 8 МіБ: без межі на диск записалося б усе, а помилка з’явилася б аж потім.
        var zipPath = Out("bomb.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var s = zip.CreateEntry("a.txt").Open())
            s.Write(new byte[8 << 20]);
        var bytes = File.ReadAllBytes(zipPath);
        int central = bytes.AsSpan().LastIndexOf(new byte[] { 0x50, 0x4B, 1, 2 });
        BitConverter.GetBytes(1000).CopyTo(bytes, 22);              // розмір у локальному заголовку
        BitConverter.GetBytes(1000).CopyTo(bytes, central + 24);    // і в центральному каталозі
        File.WriteAllBytes(zipPath, bytes);

        var state = new ProgressState();
        var op = new FileOperation(state, (_, _) => ConflictChoice.Overwrite);
        op.Extract(Session(), zipPath, [], "", Out("bomb"), default);

        Assert.Single(op.Errors);
        Assert.Empty(Directory.GetFiles(Out("bomb")));
        Assert.True(state.DoneBytes <= 1000, $"записано {state.DoneBytes} байтів");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Files_inherit_mark_of_the_web_from_archive(bool marked)
    {
        const string Zone = ":Zone.Identifier", Mark = "[ZoneTransfer]\r\nZoneId=3\r\n";
        var zipPath = Out("web.zip");
        var written = new DateTime(2024, 5, 6, 7, 8, 10);
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("sub/setup.exe");
            entry.LastWriteTime = written;
            using var s = entry.Open();
            s.Write("MZ"u8);
        }
        if (marked) File.WriteAllText(zipPath + Zone, Mark);

        var extract = Op(ConflictChoice.Cancel);
        extract.Extract(Session(), zipPath, [], "", Out("web1"), default);
        var unpack = Op(ConflictChoice.Cancel);
        unpack.Unpack([zipPath], Out("web2"), default);

        Assert.Empty(extract.Errors.Concat(unpack.Errors));
        foreach (var file in new[] { Out(@"web1\sub\setup.exe"), Out(@"web2\sub\setup.exe") })
        {
            Assert.Equal(marked, File.Exists(file + Zone));
            if (marked) Assert.Equal(Mark, File.ReadAllText(file + Zone));
            Assert.Equal(written, File.GetLastWriteTime(file));
        }
    }

    [Fact]
    public void Panel_lists_archive_like_a_directory()
    {
        var archive = Out("data.mdz");
        File.Copy(Fixture("enc.mdz"), archive);
        var s = Session();

        var root = DirectoryListing.Load(archive, false, s);
        var docs = DirectoryListing.Load(Path.Combine(archive, "docs"), false, s);

        Assert.Equal(temp, root.Single(i => i.IsParent).FullPath);
        Assert.Equal(archive, docs.Single(i => i.IsParent).FullPath);
        Assert.All(docs.Where(i => !i.IsParent), i => Assert.True(i.IsArchiveEntry));
        Assert.Equal(3000, docs.Single(i => i.Name == "деталі").DirSize);
    }

    [Fact]
    public void Dpapi_store_keeps_passwords_encrypted()
    {
        var file = Out("pw.dat");
        var store = new global::ByteCommander.Platform.Windows.DpapiArchivePasswordStore(file);
        store.Add("дуже-таємно");
        store.Add("дуже-таємно");

        Assert.Equal(["дуже-таємно"], new global::ByteCommander.Platform.Windows.DpapiArchivePasswordStore(file).Load());
        Assert.DoesNotContain("таємно", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }
}
