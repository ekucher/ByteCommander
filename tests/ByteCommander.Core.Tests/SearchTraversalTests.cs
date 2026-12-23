using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ByteCommander.Core.Search;

namespace ByteCommander.Core.Tests;

/// <summary>
/// Обхід дерева пошуком: порядок, посилання, недоступне, помилки. Очікування записано з фактичної поведінки рушія,
/// що читав диск одним рекурсивним переліком.
/// </summary>
public abstract class SearchTraversalTests(SearchRunner engine) : IDisposable
{
    readonly LocalTemp temp = new();

    public void Dispose() => temp.Dispose();

    SearchQuery Query(string text = "", bool recurse = true, string mask = "*", string? root = null) => new(root ?? temp.Root, [mask], text, recurse);

    async Task<List<SearchHit>> Run(SearchQuery query, Action<int>? scanned = null)
    {
        var hits = new List<SearchHit>();
        await foreach (var hit in engine.Search(query, scanned ?? (_ => { }), default)) hits.Add(hit);
        return hits;
    }

    async Task<string[]> Names(SearchQuery query) => (await Run(query)).Select(h => h.Name).Order(StringComparer.Ordinal).ToArray();

    void Tree()
    {
        temp.Folder(Path.Join("a", "x", "deep"));
        temp.Folder(Path.Join("c", "y"));
        foreach (var file in new[] { "b", Path.Join("a", "z"), Path.Join("a", "x", "1"), Path.Join("a", "x", "deep", "2"), Path.Join("c", "0"), Path.Join("c", "y", "3") })
            temp.File(file);
    }

    /// <summary>Спершу все з каталогу в порядку файлової системи, потім його підкаталоги в тому самому порядку — вшир.</summary>
    [Fact]
    public async Task Results_come_level_by_level_in_the_order_of_the_file_system()
    {
        Tree();
        var expected = new List<string>();
        var queue = new Queue<string>([temp.Root]);
        while (queue.TryDequeue(out var folder))
            foreach (var path in Directory.GetFileSystemEntries(folder))
            {
                expected.Add(path);
                if (Directory.Exists(path)) queue.Enqueue(path);
            }
        Assert.Equal(11, expected.Count);
        Assert.Equal(expected, (await Run(Query())).Select(h => h.FullPath));
    }

    [Fact]
    public async Task Every_seen_entry_is_numbered_even_when_the_mask_rejects_it()
    {
        Tree();
        var numbers = new List<int>();
        Assert.Empty(await Run(Query(mask: "*.нема"), numbers.Add));
        Assert.Equal(Enumerable.Range(1, 11), numbers);
    }

    /// <summary>Вікно показує збіги, поки пошук іще йде.</summary>
    [Fact]
    public async Task Hits_come_during_the_walk()
    {
        Tree();
        int seen = 0;
        await foreach (var hit in engine.Search(Query(), n => seen = n, default))
        {
            Assert.Equal(1, seen);
            break;
        }
    }

    [Fact]
    public async Task Cancellation_is_noticed_at_the_next_entry()
    {
        Tree();
        using var cts = new CancellationTokenSource();
        int seen = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in engine.Search(Query(mask: "*.нема"), n => { seen = n; if (n == 2) cts.Cancel(); }, cts.Token)) { }
        });
        Assert.Equal(2, seen);
    }

    [Fact]
    public async Task Flat_search_does_not_open_subfolders()
    {
        Tree();
        int seen = 0;
        Assert.Equal(["a", "b", "c"], (await Run(Query(recurse: false), n => seen = n)).Select(h => h.Name).Order());
        Assert.Equal(3, seen);
    }

    [Fact]
    public async Task Hit_describes_the_entry()
    {
        temp.Folder("d");
        var file = temp.File(Path.Join("d", "f"), "12345");
        var time = new DateTime(2020, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, time);
        Directory.SetLastWriteTimeUtc(temp.At("d"), time);

        var hits = await Run(Query());
        Assert.Equal(new SearchHit("d", temp.Root, temp.At("d"), true, 0, time.ToLocalTime()), hits[0]);
        Assert.Equal(new SearchHit("f", temp.At("d"), file, false, 5, time.ToLocalTime()), hits[1]);
        Assert.All(hits, h => Assert.Equal(DateTimeKind.Local, h.Modified.Kind));
    }

    [Fact]
    public async Task Separator_at_the_end_of_the_root_changes_nothing()
    {
        Tree();
        Assert.Equal(await Paths(temp.Root), await Paths(temp.Root + Path.DirectorySeparatorChar));

        async Task<List<(string, string)>> Paths(string root) => (await Run(Query(root: root))).ConvertAll(h => (h.Folder, h.FullPath));
    }

    [Fact]
    public async Task Files_in_the_drive_root_belong_to_the_root()
    {
        var root = Path.GetPathRoot(temp.Root)!;
        var hits = await Run(Query(root: root, recurse: false));
        Assert.NotEmpty(hits);
        Assert.All(hits, h => Assert.Equal((root, root + h.Name), (h.Folder, h.FullPath)));
    }

    [Fact]
    public async Task Search_goes_64_folders_deep()
    {
        temp.Folder(Path.Join(Enumerable.Repeat("d", 70).ToArray()));
        Assert.Equal(65, (await Run(Query())).Count);
    }

    [Fact]
    public Task Missing_root_is_an_error() =>
        Assert.ThrowsAsync<DirectoryNotFoundException>(() => Run(Query(root: temp.At("нема"))));

    [Fact]
    public Task Root_that_is_a_file_is_an_error() =>
        Assert.ThrowsAsync(OperatingSystem.IsWindows() ? typeof(IOException) : typeof(DirectoryNotFoundException), () => Run(Query(root: temp.File("f"))));

    [Trait("os", "windows")]
    [WindowsFact]
    public async Task Hidden_and_system_entries_are_found()
    {
        temp.File("f");
        temp.Folder("d");
        temp.File(@"d\in");
        foreach (var name in new[] { "f", "d" }) File.SetAttributes(temp.At(name), FileAttributes.Hidden | FileAttributes.System);
        Assert.Equal(["d", "f", "in"], await Names(Query()));
    }

    /// <summary>«a.» і «a» — різні каталоги, і в кожному свій вміст.</summary>
    [Trait("os", "windows")]
    [WindowsFact]
    public async Task Names_ending_with_dot_or_space_are_exact()
    {
        temp.Folder("a");
        temp.File(@"a\one", "сусід");
        temp.Folder("a.");
        temp.File(@"a.\two ", "голка");
        temp.File(@"a.\two", "сусід");
        Assert.Equal(["a", "a.", "one", "two", "two "], await Names(Query()));

        var hit = Assert.Single(await Run(Query("голка")));
        Assert.Equal(("two ", temp.At("a.")), (hit.Name, hit.Folder));
        Assert.Equal(LocalTemp.Raw(temp.At(@"a.\two ")), hit.FullPath);

        // З панелі такий каталог приходить точним шляхом.
        hit = Assert.Single(await Run(Query("голка", root: LocalTemp.Raw(temp.At("a.")))));
        Assert.Equal(LocalTemp.Raw(temp.At(@"a.\two ")), hit.FullPath);
    }

    [Fact]
    public async Task Links_to_folders_are_found_but_not_entered_except_the_root_itself()
    {
        temp.Folder("target");
        temp.File(Path.Join("target", "in"), "голка");
        LocalTemp.LinkDirectory(temp.At("target"), temp.At("link"));
        Assert.Equal(["in", "link", "target"], await Names(Query()));
        Assert.Equal(temp.At("target"), Assert.Single(await Run(Query("голка"))).Folder);
        Assert.Equal(temp.At("link"), Assert.Single(await Run(Query("голка", root: temp.At("link")))).Folder);
    }

    [Trait("os", "windows")]
    [WindowsFact]
    public async Task Link_to_an_ancestor_does_not_repeat_its_content()
    {
        temp.File("f");
        LocalTemp.LinkDirectory(temp.Root, temp.At("loop"));
        int seen = 0;
        Assert.Single(await Run(Query(mask: "f"), n => seen = n));
        Assert.Equal(2, seen);
    }

    [Trait("os", "windows")]
    [WindowsFact]
    public async Task Broken_link_is_found_and_skipped()
    {
        temp.Folder("target");
        temp.File("z");
        foreach (var (link, target) in new[] { ("folder", temp.At("target")), ("file", temp.At("z")) })
            LocalTemp.LinkDirectory(target, temp.At(link));
        Directory.Delete(temp.At("target"));
        Assert.Equal(["file", "folder", "z"], await Names(Query()));
    }

    /// <summary>Посилання по колу не заважає пошуку поруч, але як корінь — помилка.</summary>
    [Trait("os", "windows")]
    [WindowsFact]
    public async Task Circular_link_is_an_error_only_as_the_root()
    {
        var self = temp.At("self");
        temp.Folder("other");
        LocalTemp.LinkDirectory(self, temp.At("mid"));
        LocalTemp.LinkDirectory(temp.At("mid"), self);
        var error = await Assert.ThrowsAsync<IOException>(() => Run(Query(root: self)));
        Assert.Equal(["mid", "other", "self"], await Names(Query()));
        Assert.Equal(unchecked((int)0x80070781), error.HResult);   // ERROR_CANT_RESOLVE_FILENAME
    }

    [Trait("os", "windows")]
    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public async Task Folder_without_access_is_found_and_skipped_silently()
    {
        temp.Folder("closed");
        temp.File(@"closed\in");
        temp.File("open");
        using var _ = Deny(temp.At("closed"));
        Assert.Equal(["closed", "open"], await Names(Query()));
        Assert.Empty(await Run(Query(root: temp.At("closed"))));
    }

    [Trait("os", "windows")]
    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public async Task File_without_access_is_found_by_name_but_not_by_text()
    {
        temp.File("closed", "голка");
        temp.File("open", "голка");
        using var _ = Deny(temp.At("closed"));
        Assert.Equal(["closed", "open"], await Names(Query()));
        Assert.Equal(["open"], await Names(Query("голка")));
    }

    [SupportedOSPlatform("windows")]
    static Undo Deny(string path)
    {
        FileSystemInfo item = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        using var identity = WindowsIdentity.GetCurrent();
        var rule = new FileSystemAccessRule(identity.User!, FileSystemRights.ReadData, AccessControlType.Deny);
        Change(security => security.AddAccessRule(rule));
        return new Undo(() => Change(security => security.RemoveAccessRule(rule)));

        void Change(Action<FileSystemSecurity> change)
        {
            FileSystemSecurity security = item is DirectoryInfo d ? d.GetAccessControl() : ((FileInfo)item).GetAccessControl();
            change(security);
            if (item is DirectoryInfo directory) directory.SetAccessControl((DirectorySecurity)security);
            else ((FileInfo)item).SetAccessControl((FileSecurity)security);
        }
    }

    sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}

/// <summary>Те, для чого потрібне символьне посилання на файл; Windows дозволяє його не кожному користувачеві.</summary>
[VfsLocalLinks]
public abstract class SearchFileLinkTests(SearchRunner engine) : IDisposable
{
    readonly LocalTemp temp = new();

    public void Dispose() => temp.Dispose();

    [VfsFact, VfsNeedsFileLinks]
    public async Task Link_to_a_file_has_its_own_size_but_the_text_of_the_target()
    {
        var target = temp.File("target", "голка");
        File.CreateSymbolicLink(temp.At("link"), target);
        var hits = new List<SearchHit>();
        await foreach (var hit in engine.Search(new SearchQuery(temp.Root, ["link"], "голка", true), _ => { }, default)) hits.Add(hit);
        // На Linux розмір посилання — довжина записаного в ньому шляху.
        Assert.Equal(OperatingSystem.IsWindows() ? 0 : target.Length, Assert.Single(hits).Size);
    }
}
