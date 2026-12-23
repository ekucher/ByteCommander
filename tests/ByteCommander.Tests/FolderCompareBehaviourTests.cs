using System.Security.AccessControl;
using System.Security.Principal;
using ByteCommander.Compare;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>
/// Поведінка порівняння каталогів на справжньому диску, яку зміна джерела читання (ADR-0028, крок C3) не повинна зачепити.
/// Літера subst тут не потрібна, тож і <see cref="TestWorkspace"/> теж.
/// </summary>
public sealed class FolderCompareBehaviourTests : IDisposable
{
    static readonly DateTime Noon = new(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    readonly string dir = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "bc-compare-" + Guid.NewGuid().ToString("N"));
    readonly string left, right;

    public FolderCompareBehaviourTests()
    {
        (left, right) = (Path.Combine(dir, "L"), Path.Combine(dir, "R"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
    }

    public void Dispose()
    {
        foreach (var link in new DirectoryInfo(Raw(dir)).EnumerateDirectories("*", SharedFile.DeepScan)
                     .Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint)).ToList())
            link.Delete();
        Directory.Delete(Raw(dir), true);
    }

    Task<FolderEntry> Compare(bool byContent = false, Action<string>? progress = null, CancellationToken ct = default) =>
        Compare(left, right, byContent, progress, ct);

    static Task<FolderEntry> Compare(string left, string right, bool byContent = false, Action<string>? progress = null, CancellationToken ct = default) =>
        LocalCompare.RunAsync(left, right, new FolderCompareOptions(byContent), progress, ct);

    static string? LeftPath(FolderEntry e) => new FolderRow { Entry = e }.LeftPath;
    static string? RightPath(FolderEntry e) => new FolderRow { Entry = e }.RightPath;

    static string Raw(string path) => @"\\?\" + path;

    static string Put(string root, string relative, string text = "x", DateTime? time = null)
    {
        var path = Raw(root + "\\" + relative);
        Directory.CreateDirectory(path[..path.LastIndexOf('\\')]);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, time ?? Noon);
        return root + "\\" + relative;
    }

    static FolderEntry Find(FolderEntry root, string relative) =>
        All(root).Single(e => e.RelativePath == relative);

    static IEnumerable<FolderEntry> All(FolderEntry e) => e.Children.SelectMany(c => All(c).Prepend(c));

    static string Text(FolderEntry e) => new FolderRow { Entry = e }.StatusText;

    static CopyPlan Plan(FolderEntry e, bool toRight = true) => CompareCopyPlanner.Plan([CompareNodeMapper.ToNode(e, toRight)]);

    /// <summary>Забирає в поточного користувача право читати перелік каталогу.</summary>
    sealed class Closed : IDisposable
    {
        readonly DirectoryInfo dir;
        readonly FileSystemAccessRule rule = new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);

        public Closed(string path)
        {
            dir = new DirectoryInfo(path);
            var acl = dir.GetAccessControl();
            acl.AddAccessRule(rule);
            dir.SetAccessControl(acl);
        }

        public void Dispose()
        {
            var acl = dir.GetAccessControl();
            acl.RemoveAccessRule(rule);
            dir.SetAccessControl(acl);
        }
    }

    [Fact]
    public async Task Names_are_paired_ignoring_case_and_shown_as_on_the_left()
    {
        Put(left, @"Docs\ReadMe.txt");
        Put(right, @"DOCS\README.TXT");
        Put(right, "Only.txt");

        var root = await Compare();

        Assert.Equal(["Docs", @"Docs\ReadMe.txt", "Only.txt"], All(root).Select(e => e.RelativePath));
        var file = Find(root, @"Docs\ReadMe.txt");
        Assert.Equal((EntryStatus.Same, "ReadMe.txt", "ReadMe.txt", "README.TXT"), (file.Status, file.Name, file.Left!.Name, file.Right!.Name));
        Assert.Equal((left + @"\Docs\ReadMe.txt", right + @"\DOCS\README.TXT"), (LeftPath(file), RightPath(file)));
    }

    [Fact]
    public async Task File_and_folder_with_one_name_are_two_rows()
    {
        Put(left, "item", "text");
        Put(right, @"item\inner.txt");

        var root = await Compare();

        Assert.Equal([(true, EntryStatus.RightOnly), (false, EntryStatus.LeftOnly)], root.Children.Select(e => (e.IsDirectory, e.Status)));
        Assert.Equal(EntryStatus.RightOnly, Find(root, @"item\inner.txt").Status);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Unreadable_folder_shows_no_children_from_either_side(bool closeLeft, bool closeRight)
    {
        foreach (var side in new[] { left, right })
        {
            Put(side, @"a\closed\both.txt");
            Put(side, @"a\closed\sub\deep.txt");
            Put(side, @"a\open.txt");
        }
        Put(left, @"a\closed\left.txt");
        Put(right, @"a\closed\right.txt");
        string l = left + @"\a\closed", r = right + @"\a\closed";

        FolderEntry root;
        using (closeLeft ? new Closed(l) : null)
        using (closeRight ? new Closed(r) : null)
            root = await Compare();

        var closed = Find(root, @"a\closed");
        Assert.Empty(closed.Children);
        Assert.Equal(EntryStatus.Different, closed.Status);
        Assert.Equal([EntryStatus.Different, EntryStatus.Different], new[] { root.Status, Find(root, "a").Status });
        Assert.Equal(EntryStatus.Same, Find(root, @"a\open.txt").Status);
        Assert.DoesNotContain(All(root), e => e.Status is EntryStatus.LeftOnly or EntryStatus.RightOnly);

        var denied = new[] { (closeLeft, l), (closeRight, r) }.Where(x => x.Item1).Select(x => $"Access to the path '{x.Item2}' is denied.");
        Assert.Equal($"Є відмінності всередині ({string.Join("; ", denied)})", Text(closed));

        foreach (bool toRight in new[] { true, false })
        {
            Assert.True(CompareNodeMapper.ToNode(closed, toRight).Incomplete);
            Assert.Equal([@"a\closed"], Plan(Find(root, "a"), toRight).UnverifiedOnTarget);
        }
        Assert.Equal((1, 0, 0, 0, 0), FolderComparer.Count(root));   // сам непрочитаний каталог не рахується
    }

    [Fact]
    public async Task Unreadable_root_is_an_error_without_children()
    {
        Put(left, "a.txt");
        Put(right, "a.txt");

        FolderEntry root;
        using (new Closed(right)) root = await Compare();

        Assert.Empty(root.Children);
        Assert.NotNull(root.Error);
        Assert.Equal(EntryStatus.Different, root.Status);
    }

    [Fact]
    public async Task Folder_on_one_side_that_cannot_be_read_stays_one_sided_with_an_error()
    {
        Put(left, @"closed\a.txt");

        FolderEntry root;
        using (new Closed(left + @"\closed")) root = await Compare();

        var closed = Assert.Single(root.Children);
        Assert.Equal(EntryStatus.LeftOnly, closed.Status);
        Assert.NotNull(closed.Error);
        Assert.Empty(closed.Children);
        Assert.Equal(["closed"], Plan(closed).UnverifiedOnTarget);
    }

    [Fact]
    public async Task Links_are_not_entered_except_the_root_itself()
    {
        var target = Path.Combine(dir, "T");
        Put(target, "inside.txt");
        TestWorkspace.CreateJunction(left + @"\both", target);
        TestWorkspace.CreateJunction(right + @"\both", target);
        TestWorkspace.CreateJunction(left + @"\one", target);
        TestWorkspace.CreateJunction(left + @"\mixed", target);
        Put(right, @"mixed\inside.txt");

        var root = await Compare();

        Assert.Equal([("both", EntryStatus.NotCompared), ("mixed", EntryStatus.NotCompared), ("one", EntryStatus.LeftOnly)],
            All(root).Select(e => (e.RelativePath, e.Status)));
        Assert.All(root.Children, e => Assert.True(e.IsLink));
        Assert.Equal((0, 0, 1, 0, 2), FolderComparer.Count(root));

        TestWorkspace.CreateJunction(Path.Combine(dir, "RootLink"), target);
        Assert.Equal(EntryStatus.Same, Assert.Single((await Compare(Path.Combine(dir, "RootLink"), target)).Children).Status);
    }

    [Theory]
    [InlineData(0, EntryStatus.Same, false, false)]
    [InlineData(2, EntryStatus.Same, false, false)]
    [InlineData(-2, EntryStatus.Same, false, false)]
    [InlineData(2.1, EntryStatus.Different, false, true)]
    [InlineData(-2.1, EntryStatus.Different, true, false)]
    public async Task Time_within_two_seconds_is_the_same(double rightLater, EntryStatus status, bool leftNewer, bool rightNewer)
    {
        Put(left, "a.txt");
        Put(right, "a.txt", time: Noon.AddSeconds(rightLater));

        var file = Assert.Single((await Compare()).Children);
        Assert.Equal((status, leftNewer, rightNewer), (file.Status, file.LeftNewer, file.RightNewer));
        var same = Assert.Single((await Compare(byContent: true)).Children);   // за вмістом час не важить, і «новішого» в однакових немає
        Assert.Equal((EntryStatus.Same, false, false), (same.Status, same.LeftNewer, same.RightNewer));
    }

    [Fact]
    public async Task Newer_side_is_known_only_when_both_content_and_time_differ()
    {
        Put(left, "same-time.txt", "1");
        Put(right, "same-time.txt", "2");
        Put(left, "newer.txt", "1", Noon.AddHours(1));
        Put(right, "newer.txt", "2");
        Put(left, "size.txt", "1");
        Put(right, "size.txt", "22");

        var root = await Compare(byContent: true);

        Assert.Equal([("newer.txt", EntryStatus.Different, true, false), ("same-time.txt", EntryStatus.Different, false, false), ("size.txt", EntryStatus.Different, false, false)],
            root.Children.Select(e => (e.Name, e.Status, e.LeftNewer, e.RightNewer)));
        Assert.Equal([EntryStatus.Different, EntryStatus.Same, EntryStatus.Different], (await Compare()).Children.Select(e => e.Status));
        Assert.Equal("Різні — лівий новіший", Text(root.Children[0]));
    }

    [Fact]
    public async Task Content_is_read_only_when_sizes_match_and_a_failure_means_different()
    {
        string busy = Put(left, "busy.txt", "same");
        Put(right, "busy.txt", "same", Noon.AddHours(1));
        string size = Put(left, "size.txt", "1");
        Put(right, "size.txt", "22");

        FolderEntry root;
        using (TestWorkspace.LockExclusively(busy))
        using (TestWorkspace.LockExclusively(size))
            root = await Compare(byContent: true);

        var failed = Find(root, "busy.txt");
        Assert.Equal((EntryStatus.Different, false, true), (failed.Status, failed.LeftNewer, failed.RightNewer));
        Assert.Equal($"Різні — правий новіший (The process cannot access the file '{busy}' because it is being used by another process.)", Text(failed));
        Assert.Equal((EntryStatus.Different, null), (Find(root, "size.txt").Status, Find(root, "size.txt").Error));
        Assert.True(CompareNodeMapper.ToNode(failed, true).Incomplete);   // не порівняно — не копіюється
    }

    [Fact]
    public async Task Large_files_are_compared_to_the_last_byte()
    {
        var bytes = new byte[(1 << 20) * 2 + 7];
        foreach (var name in new[] { "equal", "tail" }) File.WriteAllBytes(Path.Combine(left, name), bytes);
        File.WriteAllBytes(Path.Combine(right, "equal"), bytes);
        bytes[^1] = 1;
        File.WriteAllBytes(Path.Combine(right, "tail"), bytes);

        Assert.Equal([EntryStatus.Same, EntryStatus.Different], (await Compare(byContent: true)).Children.Select(e => e.Status));
    }

    [Fact]
    public async Task Folders_come_first_and_numbers_sort_naturally()
    {
        foreach (var name in new[] { "f10.txt", "f2.txt", "F1.txt", @"z\a", @"d10\a", @"d9\a" }) Put(left, name);

        Assert.Equal(["d9", "d10", "z", "F1.txt", "f2.txt", "f10.txt"], (await Compare()).Children.Select(e => e.Name));
    }

    [Fact]
    public async Task Progress_names_every_folder_and_cancellation_stops_there()
    {
        foreach (var side in new[] { left, right }) Put(side, @"a\b\f.txt");
        Put(right, @"c\f.txt");

        var seen = new List<string>();
        await Compare(progress: seen.Add);
        Assert.Equal(["", "a", @"a\b", "c"], seen);

        seen.Clear();
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Compare(progress: p =>
        {
            seen.Add(p);
            if (p == "a") cancel.Cancel();
        }, ct: cancel.Token));
        Assert.Equal(["", "a"], seen);
    }

    [Fact]
    public async Task Odd_names_lead_to_their_own_files()
    {
        foreach (var side in new[] { left, right })
        {
            Put(side, @"box.\a", "NEIGHBOUR");
            Put(side, @"box\a.", "OTHER");
        }
        Put(left, @"box.\a.", "ODD");
        Put(right, @"box.\a.", "XXX");
        Put(left, @"box.\f ", "same");
        Put(right, @"box.\f ", "same");

        var root = await Compare(byContent: true);

        Assert.Equal(EntryStatus.Same, Find(root, @"box.\a").Status);
        Assert.Equal(EntryStatus.Same, Find(root, @"box.\f ").Status);
        Assert.Equal(EntryStatus.Same, Find(root, @"box\a.").Status);
        var odd = Find(root, @"box.\a.");
        Assert.Equal(EntryStatus.Different, odd.Status);
        Assert.Equal((Raw(left + @"\box.\a."), Raw(right + @"\box.\a.")), (LeftPath(odd), RightPath(odd)));
        Assert.Equal(right + @"\box\a.", ExactPath.Plain(RightPath(Find(root, @"box\a."))!));
    }

    [Fact]
    public async Task Row_shows_local_time_and_size()
    {
        Put(left, "a.txt", "12345");
        Put(left, @"d\x");
        Directory.SetLastWriteTimeUtc(left + @"\d", Noon.AddMonths(6));

        var rows = (await Compare()).Children.Select(e => new FolderRow { Entry = e }).ToList();

        Assert.Equal([("<DIR>", Noon.AddMonths(6).ToLocalTime().ToString("dd.MM.yyyy HH:mm"), "", ""),
                ("5 Б", Noon.ToLocalTime().ToString("dd.MM.yyyy HH:mm"), "", "")],
            rows.Select(r => (r.LeftSize, r.LeftDate, r.RightSize, r.RightDate)));
    }

    /// <summary>Джерело віддає невідомий час (нульовий у Windows) як <c>default</c>, а в рядку, як і раніше, 1601 рік.</summary>
    [Fact]
    public void Row_shows_unknown_time_as_the_start_of_the_windows_epoch()
    {
        var entry = new FolderEntry { Name = "f", RelativePath = "f", Left = new VfsEntry("f", false, 0, default, false) };
        Assert.Equal(DateTime.FromFileTimeUtc(0).ToLocalTime().ToString("dd.MM.yyyy HH:mm"), new FolderRow { Entry = entry }.LeftDate);
    }

    /// <summary>Перевірка коренів у вікні: відповідь та сама, що й у <see cref="Directory.Exists(string)"/>, і так само без винятків.</summary>
    [Fact]
    public async Task Window_accepts_the_same_folders_as_before()
    {
        Put(left, "file");
        Put(left, @"odd.\f");
        TestWorkspace.CreateJunction(left + @"\link", right);
        var gone = Directory.CreateDirectory(Path.Combine(dir, "gone"));
        TestWorkspace.CreateJunction(left + @"\broken", gone.FullName);
        gone.Delete();

        string[] folders = [left, Path.GetPathRoot(left)!, left + @"\link", left + @"\broken", Raw(left + @"\odd.")];
        string[] others = [left + @"\file", left + @"\none", left + @"\none\deep", left + @"\a?b", left + @"\file:x", @"\\localhost", "sftp://host/dir", @"\\.\NUL"];
        var source = new FileSources().Local;
        foreach (var path in folders.Concat(others))
        {
            Assert.Equal((path, folders.Contains(path)), (path, Directory.Exists(path)));
            Assert.Equal((path, folders.Contains(path)), (path, await FolderCompareWindow.IsFolderAsync(source, path)));
        }

        using (new Closed(left)) Assert.True(await FolderCompareWindow.IsFolderAsync(source, left));
    }
}
