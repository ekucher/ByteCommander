using System.IO.Compression;
using System.Text;
using ByteCommander.Core.Archives;

namespace ByteCommander.Core.Tests;

/// <summary>
/// Фікстури в Fixtures/ створені 7-Zip з одного дерева: a.txt, docs/нотатка.md, docs/деталі/b.bin.
/// Пароль зашифрованих — «secret»; enchdr.mdz шифрує й імена.
/// </summary>
public sealed class ArchiveTests : IDisposable
{
    readonly string temp = Directory.CreateTempSubdirectory("bc-arc-").FullName;

    public void Dispose() => Directory.Delete(temp, true);

    static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    sealed class Store(params string[] saved) : IArchivePasswordStore
    {
        public List<string> Saved { get; } = [.. saved];
        public IReadOnlyList<string> Load() => Saved;
        public void Add(string password) => Saved.Add(password);
    }

    sealed class Asker(params ArchivePasswordAnswer?[] answers)
    {
        readonly Queue<ArchivePasswordAnswer?> queue = new(answers);
        public List<bool> Retries { get; } = [];

        public ArchivePasswordAnswer? Ask(string archive, bool retry)
        {
            Retries.Add(retry);
            return queue.Count > 0 ? queue.Dequeue() : null;
        }
    }

    static ArchiveSession Session(Asker asker, Store? store = null) => new(Encoding.UTF8, store ?? new Store(), asker.Ask);

    static Dictionary<string, string> ReadAll(ArchiveSession s, string archive, string? password)
    {
        var result = new Dictionary<string, string>();
        s.Read(archive, password, _ => true, (e, stream) =>
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            result[e.Path] = reader.ReadToEnd();
            return true;
        });
        return result;
    }

    [Theory]
    [InlineData("plain.mdz")]
    [InlineData("enc.mdz")]
    [InlineData("aes.zip")]
    [InlineData("t.tar")]
    [InlineData("t.tar.gz")]
    public void Lists_every_format_without_asking_for_password(string name)
    {
        var asker = new Asker();
        var index = Session(asker).Open(Fixture(name));

        Assert.Equal(["a.txt", "docs"], index.List("")!.Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["деталі", "нотатка.md"], index.List("docs")!.Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.True(index.List("docs")!.Single(e => e.Name == "деталі").IsDirectory);
        Assert.Equal(3000, index.SizeOf("docs/деталі"));
        Assert.Null(index.List("немає"));
        Assert.Empty(asker.Retries);
    }

    [Fact]
    public async Task OpenAsync_does_not_block_the_caller_and_leaves_the_index_in_the_cache()
    {
        using var gate = new ManualResetEventSlim();
        int asked = 0;
        var session = new ArchiveSession(Encoding.UTF8, new Store(), (_, _) =>
        {
            Interlocked.Increment(ref asked);
            gate.Wait(TimeSpan.FromSeconds(10));
            return new ArchivePasswordAnswer("secret", false);
        });

        // Імена зашифровано, тож читання архіву зупиняється на запиті пароля, поки його не відпустять.
        var pending = session.OpenAsync(Fixture("enchdr.mdz"));
        Assert.False(pending.IsCompleted);

        gate.Set();
        await pending;
        var index = session.Open(Fixture("enchdr.mdz"));

        Assert.Equal(1, asked);
        Assert.Equal(["a.txt", "docs"], index.List("")!.Select(e => e.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task OpenAsync_concurrent_calls_for_one_archive_ask_for_the_password_once()
    {
        using var gate = new ManualResetEventSlim();
        int asked = 0;
        var session = new ArchiveSession(Encoding.UTF8, new Store(), (_, _) =>
        {
            Interlocked.Increment(ref asked);
            gate.Wait(TimeSpan.FromSeconds(10));
            return new ArchivePasswordAnswer("secret", false);
        });

        using var cts = new CancellationTokenSource();
        var first = session.OpenAsync(Fixture("enchdr.mdz"), cts.Token);
        // Скасовуємо вже після того, як читання дійшло до запиту пароля: інакше без дедуплікації тест проходив би й так.
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref asked) == 1, TimeSpan.FromSeconds(10)));
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var second = session.OpenAsync(Fixture("enchdr.mdz"));

        gate.Set();
        await second;

        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task OpenAsync_with_cancelled_token_does_not_read_the_archive()
    {
        var asker = new Asker();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Session(asker).OpenAsync(Fixture("enchdr.mdz"), cts.Token));

        Assert.Empty(asker.Retries);
    }

    [Theory]
    [InlineData("plain.mdz")]
    [InlineData("t.tar")]
    [InlineData("t.tar.gz")]
    public void Reads_content_of_unencrypted_archives(string name)
    {
        var s = Session(new Asker());
        Assert.Null(s.PasswordFor(Fixture(name)));
        var files = ReadAll(s, Fixture(name), null);
        Assert.Equal("hello\n", files["a.txt"]);
        Assert.StartsWith("привіт, світ\n", files["docs/нотатка.md"]);
    }

    [Theory]
    [InlineData("enc.mdz")]
    [InlineData("enchdr.mdz")]
    [InlineData("aes.zip")]
    public void Wrong_password_is_asked_again_and_right_one_opens_content(string name)
    {
        var asker = new Asker(new("wrong", true), new("secret", false));
        var store = new Store();
        var s = Session(asker, store);

        var password = s.PasswordFor(Fixture(name));

        Assert.Equal("secret", password);
        Assert.Equal([false, true], asker.Retries);
        Assert.Empty(store.Saved); // невдалий пароль не зберігається, вдалий — лише на сесію
        Assert.Equal("hello\n", ReadAll(s, Fixture(name), password)["a.txt"]);
    }

    [Fact]
    public void Password_from_pool_is_tried_silently_on_next_archive()
    {
        var asker = new Asker(new ArchivePasswordAnswer("secret", false));
        var s = Session(asker);

        s.PasswordFor(Fixture("enc.mdz"));
        s.PasswordFor(Fixture("enchdr.mdz"));

        Assert.Single(asker.Retries);
    }

    [Fact]
    public void Stored_password_needs_no_prompt_and_saved_answer_is_persisted()
    {
        var silent = new Asker();
        Assert.Equal("secret", Session(silent, new Store("old", "secret")).PasswordFor(Fixture("enc.mdz")));
        Assert.Empty(silent.Retries);

        var store = new Store();
        Session(new Asker(new ArchivePasswordAnswer("secret", true)), store).PasswordFor(Fixture("enc.mdz"));
        Assert.Equal(["secret"], store.Saved);
    }

    [Theory]
    [InlineData("enc.mdz")]
    [InlineData("enchdr.mdz")]
    public void Cancelled_prompt_throws(string name) =>
        Assert.Throws<ArchivePasswordException>(() => Session(new Asker()).PasswordFor(Fixture(name)));

    [Fact]
    public void Damaged_file_is_not_an_empty_archive()
    {
        var path = Path.Combine(temp, "broken.mdz");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5]);
        var asker = new Asker();
        Assert.ThrowsAny<Exception>(() => Session(asker).Open(path));
        Assert.Empty(asker.Retries);
    }

    [Fact]
    public void Unsafe_names_are_rejected_and_parent_directories_are_implied()
    {
        var path = Path.Combine(temp, "slip.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var name in new[] { "../evil.txt", "a/../../evil2.txt", "x:stream", "deep/er/ok.txt", "./dot.txt" })
                zip.CreateEntry(name);

        var index = Session(new Asker()).Open(path);

        Assert.Equal(3, index.Rejected.Count);
        Assert.Equal(["deep/er/ok.txt", "dot.txt"], index.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.True(index.List("deep")!.Single().IsDirectory);
    }

    [Fact]
    public void Changed_archive_is_read_again()
    {
        var path = Path.Combine(temp, "a.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) zip.CreateEntry("one");
        var s = Session(new Asker());
        Assert.Single(s.Open(path).Files);

        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.CreateEntry("two");
        Assert.Equal(2, s.Open(path).Files.Count);
    }

    [Theory]
    [InlineData("a.zip", true)]
    [InlineData("a.MDZ", true)]
    [InlineData("a.7z", true)]
    [InlineData("a.rar", true)]
    [InlineData("a.tar.gz", true)]
    [InlineData("a.gz", false)]
    [InlineData("a.docx", false)]
    public void Recognises_archive_names(string name, bool expected) => Assert.Equal(expected, ArchivePath.IsArchiveName(name));

    [Fact]
    public void Splits_path_into_archive_and_inner_part()
    {
        var folder = Path.Combine(temp, "folder.zip");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(temp, "data.mdz");
        File.WriteAllText(file, "");

        Assert.True(ArchivePath.TrySplit(Path.Combine(file, "docs", "x"), File.Exists, Directory.Exists, out var archive, out var inner));
        Assert.Equal((file, "docs/x"), (archive, inner));
        Assert.True(ArchivePath.TrySplit(file, File.Exists, Directory.Exists, out _, out inner));
        Assert.Equal("", inner);
        // Справжній каталог із «архівною» назвою — не архів.
        Assert.False(ArchivePath.TrySplit(Path.Combine(folder, "x"), File.Exists, Directory.Exists, out _, out _));
        Assert.False(ArchivePath.TrySplit(temp, File.Exists, Directory.Exists, out _, out _));
    }
}
