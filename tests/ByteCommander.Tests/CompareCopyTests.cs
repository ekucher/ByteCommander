using ByteCommander.Compare;
using ByteCommander.Core.Compare;
using ByteCommander.Dialogs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Копіювання з порівняння каталогів на справжньому диску: що передається, що замінюється, а що ні.</summary>
public sealed class CompareCopyTests : IDisposable
{
    static readonly DateTime Old = new(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc), New = Old.AddDays(30);

    readonly string root = Path.Combine(Path.GetTempPath(), "ByteCommander.Tests", "cc-" + Guid.NewGuid().ToString("N")[..8]);
    string L => Path.Combine(root, "L");
    string R => Path.Combine(root, "R");

    public CompareCopyTests()
    {
        Directory.CreateDirectory(L);
        Directory.CreateDirectory(R);
    }

    public void Dispose() => Directory.Delete(root, true);

    static string Write(string dir, string name, string text, DateTime? time = null)
    {
        var path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, time ?? Old);
        return path;
    }

    string Left(string name) => File.ReadAllText(Path.Combine(L, name));
    string Right(string name) => File.ReadAllText(Path.Combine(R, name));

    async Task<CompareCopy> Compare(bool toRight = true, params string[] names)
    {
        var tree = await LocalCompare.RunAsync(L, R, new FolderCompareOptions());
        return new CompareCopy(new FileSources().Local, tree, names.Length == 0 ? tree.Children : tree.Children.Where(c => names.Contains(c.Name)), toRight);
    }

    static (ProgressState State, string[] Errors) Run(CompareCopy copy, bool includeNewer = false)
    {
        var state = new ProgressState();
        var op = new FileOperation(state, copy.Confirm);
        copy.Run(copy.Plan(includeNewer), op, default);
        return (state, op.Errors.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_the_differences_of_a_folder_are_copied(bool toRight)
    {
        var (from, to) = toRight ? (L, R) : (R, L);
        for (int i = 0; i < 100; i++)
        {
            Write(from, $@"d\{i}.txt", "same");
            Write(to, $@"d\{i}.txt", "same");
        }
        Write(from, @"d\changed.txt", "нове", New);
        Write(to, @"d\changed.txt", "старе");
        Write(to, @"d\theirs.txt", "лишається");

        var (state, errors) = Run(await Compare(toRight));

        Assert.Empty(errors);
        Assert.Equal(1, state.DoneFiles);
        Assert.Equal("нове", File.ReadAllText(Path.Combine(to, @"d\changed.txt")));
        Assert.Equal("лишається", File.ReadAllText(Path.Combine(to, @"d\theirs.txt")));
        Assert.False(File.Exists(Path.Combine(from, @"d\theirs.txt")));
    }

    [Theory]
    [InlineData(false, "новіше", 1)]
    [InlineData(true, "моє", 2)]
    public async Task Newer_file_is_replaced_only_when_allowed(bool includeNewer, string expected, int done)
    {
        Write(L, @"d\a.txt", "моє");
        Write(R, @"d\a.txt", "новіше", New);
        Write(L, @"d\b.txt", "b");

        var (state, errors) = Run(await Compare(), includeNewer);

        Assert.Empty(errors);
        Assert.Equal(done, state.DoneFiles);
        Assert.Equal(expected, Right(@"d\a.txt"));
        Assert.Equal("b", Right(@"d\b.txt"));
    }

    [Fact]
    public async Task New_folder_keeps_empty_folders_and_dates()
    {
        Write(L, @"n\s\a.txt", "a");
        Directory.CreateDirectory(Path.Combine(L, @"n\empty"));
        Directory.SetLastWriteTimeUtc(Path.Combine(L, "n"), Old);

        var copy = await Compare();
        var plan = copy.Plan(false);
        Assert.Equal((1, 1), (plan.NewFiles, plan.NewFolders));
        Assert.Empty(Run(copy).Errors);

        Assert.Equal("a", Right(@"n\s\a.txt"));
        Assert.True(Directory.Exists(Path.Combine(R, @"n\empty")));
        Assert.Equal(Old, Directory.GetLastWriteTimeUtc(Path.Combine(R, "n")));
    }

    [Fact]
    public async Task File_changed_after_the_comparison_is_not_replaced()
    {
        foreach (var name in new[] { "source.txt", "target.txt", "ok.txt" })
        {
            Write(L, name, "ліве", New);
            Write(R, name, "праве");
        }
        Write(L, "appeared.txt", "ліве");
        var copy = await Compare();
        Write(L, "source.txt", "ще раз змінене", New.AddHours(1));
        Write(R, "target.txt", "чужа робота", New.AddHours(1));
        Write(R, "appeared.txt", "щойно з'явився");

        var (_, errors) = Run(copy);

        Assert.Equal(("праве", "чужа робота", "щойно з'явився", "ліве"), (Right("source.txt"), Right("target.txt"), Right("appeared.txt"), Right("ok.txt")));
        Assert.Equal(3, copy.Changed.Count);
        Assert.Equal(3, errors.Length);
        Assert.All(errors, e => Assert.Contains("змінився чи з’явився після порівняння — пропущено", e));
    }

    /// <summary>Непрочитаний каталог не копіюється ні сам, ні в складі нового.</summary>
    [Fact]
    public async Task Unread_folder_is_skipped()
    {
        Write(L, @"d\bad\a.txt", "ліве", New);
        Write(R, @"d\bad\a.txt", "праве");
        Write(L, @"d\good.txt", "добре");
        var tree = await LocalCompare.RunAsync(L, R, new FolderCompareOptions());
        var bad = tree.Children.Single().Children.Single(c => c.Name == "bad");
        bad.Children.Clear();
        bad.Error = "немає доступу";
        var copy = new CompareCopy(new FileSources().Local, tree, tree.Children, toRight: true);

        Assert.Equal([@"d\bad"], copy.Plan(false).Skipped);
        Assert.Empty(Run(copy).Errors);
        Assert.Equal(("праве", "добре"), (Right(@"d\bad\a.txt"), Right(@"d\good.txt")));
    }

    [Fact]
    public async Task Names_ending_with_a_dot_go_to_the_same_names()
    {
        foreach (var side in new[] { L, R })
        {
            Directory.CreateDirectory(@"\\?\" + side + @"\a.");
            File.WriteAllText(@"\\?\" + side + @"\a.\f.", side == L ? "ліве, довше" : "праве");
            Write(side, @"a\f", "сусід");
        }

        Assert.Empty(Run(await Compare(), includeNewer: true).Errors);

        Assert.Equal("ліве, довше", File.ReadAllText(@"\\?\" + R + @"\a.\f."));
        Assert.Equal("сусід", Right(@"a\f"));
        foreach (var side in new[] { L, R }) Directory.Delete(@"\\?\" + side + @"\a.", true);
    }

    /// <summary>Файл стоїть там, де мав бути каталог: решта все одно копіюється.</summary>
    [Fact]
    public async Task Folder_blocked_by_a_file_does_not_stop_the_rest()
    {
        Write(L, @"x\a.txt", "a");
        Write(R, "x", "файл");
        Write(L, "z.txt", "z");

        var (_, errors) = Run(await Compare());

        Assert.Single(errors);
        Assert.Equal(("файл", "z"), (Right("x"), Right("z.txt")));
    }

    /// <summary>Каталог, якого під час порівняння на цілі не було, встиг там з’явитися разом із файлами.</summary>
    [Fact]
    public async Task New_folder_that_appeared_on_the_target_keeps_its_files()
    {
        Write(L, @"n\a.txt", "ліве", New);
        Write(L, @"n\b.txt", "b");
        var copy = await Compare();
        Write(R, @"n\a.txt", "чужа робота");

        Assert.Single(Run(copy).Errors);
        Assert.Equal(("чужа робота", "b"), (Right(@"n\a.txt"), Right(@"n\b.txt")));
    }

    /// <summary>Невдалі файли рушій теж рахує, тож «Скопійовано: 1» було б неправдою.</summary>
    [Fact]
    public async Task Summary_does_not_call_a_failed_file_copied()
    {
        Write(L, "a.txt", "ліве", New);
        var target = Write(R, "a.txt", "праве");
        Write(L, "old.txt", "старе");
        Write(R, "old.txt", "новіше", New);
        var copy = await Compare();
        var plan = copy.Plan(false);

        ProgressState state;
        using (TestWorkspace.LockExclusively(target)) state = Run(copy).State;
        Assert.Equal("Копіювання завершено з помилками: 1  ·  новіших не замінено: 1", copy.Summary(plan, new(false, false, state)));

        copy = await Compare();
        Assert.Equal("Скопійовано: 1 файл  ·  новіших не замінено: 1", copy.Summary(plan, new(true, false, Run(copy).State)));
        Assert.Equal("ліве", Right("a.txt"));
    }

    [Fact]
    public async Task Only_selected_rows_are_copied()
    {
        Write(L, "a.txt", "a");
        Write(L, "b.txt", "b");

        Run(await Compare(true, "b.txt"));

        Assert.False(File.Exists(Path.Combine(R, "a.txt")));
        Assert.Equal("b", Right("b.txt"));
        Assert.Equal("a", Left("a.txt"));
    }

    [Fact]
    public void Message_has_the_numbers()
    {
        var plan = new FileCopyPlan { Groups = [], NewFiles = 3, NewFolders = 0, Replaced = ["a", "b"], NewerOnTarget = ["c"], Skipped = ["d"] };
        var text = CompareCopyPrompt.Message(@"C:\l", @"D:\r", plan);
        Assert.Equal("Звідки:  C:\\l\nКуди:     D:\\r\n\nНових файлів: 3\nБуде замінено: 2\nНовіші з того боку: 1 — не замінюються\nПропущено: 1 (помилки читання, посилання)", text);
    }
}
