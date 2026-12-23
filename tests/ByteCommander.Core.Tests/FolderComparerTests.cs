using System.Text;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

public sealed class FolderComparerTests
{
    static readonly DateTime Noon = new(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    readonly Side left = new(), right = new();

    /// <summary>Дерево в пам’яті, якому можна наказати відмовити, підмінити запис чи скасувати порівняння посеред читання.</summary>
    sealed class Side : IFileReader
    {
        readonly VfsMemoryProvider files = new();

        public Dictionary<string, Exception> Failures { get; } = [];
        public Dictionary<string, Func<VfsEntry, VfsEntry>> Entries { get; } = [];
        public Action<string>? Listing { get; set; }
        public Func<Stream, Stream> Wrap { get; set; } = s => s;
        public List<string> Listed { get; } = [];
        public List<string> Opened { get; } = [];
        public int StillOpen { get; private set; }

        public FileSource Source => FileSource.Local(this, OpenAsync, p => p);

        // Локальне джерело складає шляхи роздільником системи, а дерево в пам’яті знає лише «/».
        static string Own(string path) => path.Replace('\\', '/');

        public Side Folder(string path)
        {
            files.CreateDirectoryAsync("/" + path, default).GetAwaiter().GetResult();
            return this;
        }

        public Side File(string path, string text = "x", DateTime? time = null)
        {
            files.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), "/" + path, default).GetAwaiter().GetResult();
            files.SetModifiedAsync("/" + path, time ?? Noon, default).GetAwaiter().GetResult();
            return this;
        }

        public Side Link(string target, string path)
        {
            files.CreateLinkAsync("/" + target, "/" + path, default).GetAwaiter().GetResult();
            return this;
        }

        public async Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct)
        {
            path = Own(path);
            Listed.Add(path);
            Listing?.Invoke(path);
            ct.ThrowIfCancellationRequested();
            if (Failures.TryGetValue(path, out var failure)) throw failure;
            return (await files.ListAsync(path, ct))
                .Select(e => Entries.TryGetValue(path.TrimEnd('/') + "/" + e.Name, out var change) ? change(e) : e).ToList();
        }

        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => files.StatAsync(Own(path), ct);

        public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => files.DownloadAsync(Own(path), destination, ct);

        async Task<Stream> OpenAsync(string path, CancellationToken ct)
        {
            path = Own(path);
            Opened.Add(path);
            if (Failures.TryGetValue(path, out var failure)) throw failure;
            var content = new MemoryStream();
            await files.DownloadAsync(path, content, ct);
            StillOpen++;
            return Wrap(new Tracked(content.ToArray(), () => StillOpen--));
        }

        sealed class Tracked(byte[] data, Action closed) : MemoryStream(data)
        {
            bool done;

            protected override void Dispose(bool disposing)
            {
                if (!done) closed();
                done = true;
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>Віддає по кілька байтів за раз, як мережа, і повідомляє про кожне читання.</summary>
    sealed class Slow(Stream inner, int portion, Action? read = null) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("лише асинхронно");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            read?.Invoke();
            return inner.ReadAsync(buffer[..Math.Min(portion, buffer.Length)], CancellationToken.None);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    Task<FolderEntry> Compare(bool byContent = false, Action<string>? progress = null, CancellationToken ct = default) =>
        FolderComparer.CompareAsync(left.Source, "/", right.Source, "/", new FolderCompareOptions(byContent), StringComparer.Ordinal,
            progress == null ? null : p => progress(p.Folder), ct);

    static IEnumerable<FolderEntry> All(FolderEntry e) => e.Children.SelectMany(c => All(c).Prepend(c));

    static (string, EntryStatus)[] Rows(FolderEntry root) => All(root).Select(e => (e.RelativePath, e.Status)).ToArray();

    // ------------------------------------------------------------------ захист від утрати даних

    /// <summary>
    /// Каталог, що не прочитався хоч з одного боку. Якби вміст другого боку лишився видимим, усе в ньому було б «лише там»,
    /// і копіювання замінило б файли, про які порівняння нічого не знає.
    /// </summary>
    [Theory]
    [InlineData(true, false, "a/b", "L")]
    [InlineData(false, true, "a/b", "R")]
    [InlineData(true, true, "a/b", "L; R")]
    [InlineData(true, false, "a", "L")]
    [InlineData(false, true, "a", "R")]
    [InlineData(true, true, "a", "L; R")]
    [InlineData(true, false, "", "L")]
    [InlineData(false, true, "", "R")]
    [InlineData(true, true, "", "L; R")]
    public async Task Folder_unread_on_any_side_has_an_error_and_no_children(bool failLeft, bool failRight, string failed, string error)
    {
        foreach (var side in new[] { left, right })
            side.Folder("a").Folder("a/b").File("a/b/both.txt").Folder("a/b/deep").File("a/b/deep/f.txt").File("next.txt");
        left.File("a/b/left.txt");
        right.File("a/b/right.txt");
        if (failLeft) left.Failures["/" + failed] = new IOException("L");
        if (failRight) right.Failures["/" + failed] = new UnauthorizedAccessException("R");

        var root = await Compare(byContent: true);

        var folder = All(root).Prepend(root).Single(e => e.RelativePath == failed.Replace('/', '\\'));
        Assert.Equal((error, EntryStatus.Different, 0), (folder.Error, folder.Status, folder.Children.Count));
        Assert.Equal(EntryStatus.Different, root.Status);
        Assert.DoesNotContain(All(root), e => e.Status is EntryStatus.LeftOnly or EntryStatus.RightOnly);
        Assert.Equal(failed == "" ? 0 : 1, All(root).Count(e => e.Name == "next.txt" && e.Status == EntryStatus.Same));   // решта дерева ціла
        Assert.Single(All(root).Prepend(root), e => e.Error != null);
    }

    /// <summary>Невідомий виняток — помилка порівняння загалом, а не мовчки порожній каталог.</summary>
    [Fact]
    public async Task Unexpected_failure_stops_the_comparison()
    {
        left.Folder("a").File("a/f.txt");
        right.Folder("a").File("a/f.txt");
        right.Failures["/a"] = new InvalidOperationException();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Compare());
    }

    /// <summary>Скасування між боками одного каталогу: лівий уже прочитано, правий — ні. Дерева, навіть часткового, немає.</summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/a")]
    public async Task Cancellation_while_a_side_is_read_gives_no_tree(string at)
    {
        left.Folder("a").File("a/f.txt");
        right.Folder("a").File("a/f.txt");
        using var cancel = new CancellationTokenSource();
        right.Listing = path =>
        {
            if (path == at) cancel.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Compare(ct: cancel.Token));
        Assert.Equal(at, left.Listed[^1]);
    }

    [Fact]
    public async Task Cancellation_stops_inside_a_file()
    {
        left.File("big", new string('x', 3 << 20));
        right.File("big", new string('x', 3 << 20));
        using var cancel = new CancellationTokenSource();
        int reads = 0;
        left.Wrap = s => new Slow(s, 1 << 20, () =>
        {
            reads++;
            cancel.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Compare(byContent: true, ct: cancel.Token));
        Assert.Equal(1, reads);
        Assert.Equal((0, 0), (left.StillOpen, right.StillOpen));
    }

    // ------------------------------------------------------------------ обхід

    [Fact]
    public async Task Relative_path_uses_backslash_and_side_paths_use_their_own_names()
    {
        left.Folder("Docs").Folder("Docs/Sub").File("Docs/Sub/ReadMe.txt");
        right.Folder("DOCS").Folder("DOCS/sub").File("DOCS/sub/README.TXT");

        var file = All(await Compare(byContent: true)).Single(e => !e.IsDirectory);

        Assert.Equal((@"Docs\Sub\ReadMe.txt", "ReadMe.txt", EntryStatus.Same), (file.RelativePath, file.Name, file.Status));
        Assert.Equal(("ReadMe.txt", "README.TXT"), (file.Left!.Name, file.Right!.Name));
        Assert.Equal(["/Docs/Sub/ReadMe.txt"], left.Opened);
        Assert.Equal(["/DOCS/sub/README.TXT"], right.Opened);
    }

    [Fact]
    public async Task One_sided_folder_is_shown_with_its_content()
    {
        left.Folder("only").File("only/f.txt");
        right.File("only.txt");

        var root = await Compare();

        Assert.Equal([("only", EntryStatus.LeftOnly), (@"only\f.txt", EntryStatus.LeftOnly), ("only.txt", EntryStatus.RightOnly)], Rows(root));
        Assert.Equal((null, "/"), (root.Children[0].RightPath, Assert.Single(right.Listed)));
    }

    /// <summary>
    /// Каталог не обходиться, якщо це посилання (так його позначає сервер) або будь-яка інша точка повторного аналізу
    /// (її видно лише з атрибутів Windows).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Linked_folders_are_never_entered(bool byAttribute)
    {
        foreach (var side in new[] { left, right }) side.Folder("target").File("target/f.txt");
        Mark(left, "both");
        Mark(right, "both");
        Mark(left, "one");
        Mark(right, "mixed");
        left.Folder("mixed").File("mixed/f.txt");

        var root = await Compare();

        Assert.Equal([("both", EntryStatus.NotCompared), ("mixed", EntryStatus.NotCompared), ("one", EntryStatus.LeftOnly),
            ("target", EntryStatus.Same), (@"target\f.txt", EntryStatus.Same)], Rows(root));
        Assert.Equal(["both", "mixed", "one"], root.Children.Where(e => e.IsLink).Select(e => e.Name));
        Assert.Equal(["/", "/target"], left.Listed);
        Assert.Equal(["/", "/target"], right.Listed);

        void Mark(Side side, string name)
        {
            if (byAttribute) side.Folder(name).File(name + "/inside.txt").Entries["/" + name] = e => e with { Attributes = FileAttributes.Directory | FileAttributes.ReparsePoint };
            else side.Link("target", name);
        }
    }

    [Fact]
    public async Task Linked_file_is_compared_as_a_file()
    {
        foreach (var side in new[] { left, right })
        {
            side.File("f");
            side.Entries["/f"] = e => e with { IsLink = true, Attributes = FileAttributes.ReparsePoint };
        }

        var file = Assert.Single((await Compare(byContent: true)).Children);

        Assert.Equal((EntryStatus.Same, false), (file.Status, file.IsLink));
        Assert.Equal(["/f"], left.Opened);
    }

    [Fact]
    public async Task File_and_folder_with_one_name_are_two_rows()
    {
        left.File("item");
        right.Folder("item").File("item/f.txt");

        Assert.Equal([("item", EntryStatus.RightOnly), (@"item\f.txt", EntryStatus.RightOnly), ("item", EntryStatus.LeftOnly)], Rows(await Compare()));
    }

    // ------------------------------------------------------------------ файли

    /// <summary>Допуск — 2 с включно; «новіший» буває лише серед різних.</summary>
    [Theory]
    [InlineData(2, EntryStatus.Same, false, false)]
    [InlineData(2.1, EntryStatus.Different, false, true)]
    [InlineData(-2.1, EntryStatus.Different, true, false)]
    public async Task Time_decides_only_when_content_is_not_read(double rightLater, EntryStatus status, bool leftNewer, bool rightNewer)
    {
        left.File("f");
        right.File("f", time: Noon.AddSeconds(rightLater));

        var file = Assert.Single((await Compare()).Children);
        Assert.Equal((status, leftNewer, rightNewer), (file.Status, file.LeftNewer, file.RightNewer));
        file = Assert.Single((await Compare(byContent: true)).Children);
        Assert.Equal((EntryStatus.Same, false, false), (file.Status, file.LeftNewer, file.RightNewer));
    }

    [Fact]
    public async Task Content_is_opened_only_when_asked_and_sizes_match()
    {
        left.File("same").File("size", "1");
        right.File("same").File("size", "22");

        await Compare();
        Assert.Empty(left.Opened.Concat(right.Opened));

        await Compare(byContent: true);
        Assert.Equal(["/same"], left.Opened);
        Assert.Equal(["/same"], right.Opened);
        Assert.Equal((0, 0), (left.StillOpen, right.StillOpen));
    }

    /// <summary>Різниця за межею першого блока; боки віддають дані різними порціями, тож блоки мають дочитуватися.</summary>
    [Fact]
    public async Task Content_is_compared_whatever_portions_come()
    {
        var text = new string('x', (1 << 20) + 10);
        left.File("equal", text).File("tail", text);
        right.File("equal", text).File("tail", text[..^1] + "y");
        left.Wrap = s => new Slow(s, 70_001);
        right.Wrap = s => new Slow(s, 300_007);

        Assert.Equal([("equal", EntryStatus.Same), ("tail", EntryStatus.Different)], Rows(await Compare(byContent: true)));
    }

    /// <summary>Файл змінився між переліком і читанням: розмір у переліку той самий, а вмісту менше.</summary>
    [Fact]
    public async Task Content_shorter_than_listed_is_different()
    {
        left.File("f", "abcd");
        right.File("f", "abc");
        right.Entries["/f"] = e => e with { Size = 4 };

        Assert.Equal(EntryStatus.Different, Assert.Single((await Compare(byContent: true)).Children).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unreadable_file_is_different_with_an_error(bool onLeft)
    {
        left.File("f");
        right.File("f", time: Noon.AddMinutes(1));
        (onLeft ? left : right).Failures["/f"] = new UnauthorizedAccessException("закрито");

        var file = Assert.Single((await Compare(byContent: true)).Children);

        Assert.Equal((EntryStatus.Different, "закрито", false, true), (file.Status, file.Error, file.LeftNewer, file.RightNewer));
        Assert.Equal((0, 0), (left.StillOpen, right.StillOpen));
    }

    [Fact]
    public async Task Names_are_sorted_by_the_given_order_after_folders()
    {
        left.File("a").File("b").Folder("c").Folder("d");
        var reverse = Comparer<string>.Create((x, y) => string.CompareOrdinal(y, x));

        var root = await FolderComparer.CompareAsync(left.Source, "/", right.Source, "/", new FolderCompareOptions(), reverse, null, default);

        Assert.Equal(["d", "c", "b", "a"], root.Children.Select(e => e.Name));
    }
}
