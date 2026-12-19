using ByteCommander.Core.Git;

namespace ByteCommander.Core.Tests;

public sealed class GitStatusParserTests
{
    static string Records(params string[] r) => string.Join('\0', r) + '\0';

    [Fact]
    public void Branch_headers_are_parsed()
    {
        var s = GitStatusParser.Parse(Records(
            "# branch.oid 0123456789abcdef", "# branch.head main", "# branch.upstream origin/main", "# branch.ab +2 -3"));
        Assert.Equal("main", s.Head);
        Assert.Equal("origin/main", s.Upstream);
        Assert.Equal((2, 3), (s.Ahead, s.Behind));
        Assert.Equal("main ↑2 ↓3", s.BranchText);
        Assert.Empty(s.Entries);
    }

    [Fact]
    public void Detached_head_shows_short_oid()
    {
        var s = GitStatusParser.Parse(Records("# branch.oid 0123456789abcdef", "# branch.head (detached)"));
        Assert.True(s.IsDetached);
        Assert.StartsWith("0123456 ", s.BranchText);
    }

    [Fact]
    public void Initial_commit_has_no_oid_and_no_upstream()
    {
        var s = GitStatusParser.Parse(Records("# branch.oid (initial)", "# branch.head master"));
        Assert.Null(s.Oid);
        Assert.Null(s.Upstream);
        Assert.Equal("master", s.BranchText);
    }

    [Fact]
    public void Entries_cover_every_record_kind_and_keep_spaces_in_names()
    {
        const string h = "1 {0} N... 100644 100644 100644 aaaa bbbb ";
        var s = GitStatusParser.Parse(Records(
            "# branch.head main",
            string.Format(h, ".M") + "src/a b.cs",
            string.Format(h, "A.") + "new.txt",
            string.Format(h, ".D") + "gone.txt",
            "2 R. N... 100644 100644 100644 aaaa bbbb R100 renamed to.txt", "old name.txt",
            "u UU N... 100644 100644 100644 100644 aaaa bbbb cccc conflict.txt",
            "? untracked dir/",
            "! ignored.log"));

        Assert.Equal(
            [
                new GitEntry("src/a b.cs", GitFileState.Modified),
                new GitEntry("new.txt", GitFileState.Added),
                new GitEntry("gone.txt", GitFileState.Deleted),
                new GitEntry("renamed to.txt", GitFileState.Renamed),
                new GitEntry("old name.txt", GitFileState.Deleted),
                new GitEntry("conflict.txt", GitFileState.Conflict),
                new GitEntry("untracked dir/", GitFileState.Untracked),
            ],
            s.Entries);
    }

    [Theory]
    [InlineData("R100", GitFileState.ContainsChanges)]
    [InlineData("C75", GitFileState.None)] // копія: джерело не змінилося
    public void Moving_a_file_marks_the_folder_it_left(string score, GitFileState source)
    {
        var s = GitStatusParser.Parse(Records(
            $"2 R. N... 100644 100644 100644 aaaa bbbb {score} destination/moved.txt", "source/moved.txt"));
        var states = s.ForDirectory("");
        Assert.Equal(GitFileState.ContainsChanges, states["destination"]);
        Assert.Equal(source, states.GetValueOrDefault("source"));
    }

    [Fact]
    public void Unicode_names_are_not_quoted()
    {
        var s = GitStatusParser.Parse(Records("1 .M N... 100644 100644 100644 aaaa bbbb каталог/файл.txt"));
        Assert.Equal("каталог/файл.txt", s.Entries.Single().Path);
    }

    [Fact]
    public void Garbage_and_empty_output_do_not_throw()
    {
        Assert.Empty(GitStatusParser.Parse("").Entries);
        Assert.Empty(GitStatusParser.Parse("\0\0x\0").Entries);
        Assert.Empty(GitStatusParser.Parse("1 .M truncated").Entries);
    }
}

public sealed class GitStatusExtensionsTests
{
    static GitStatus With(params GitEntry[] e) => new("main", null, null, 0, 0, e);

    [Theory]
    [InlineData("tmp/", true)]
    [InlineData("TMP/deeper/", true)]
    [InlineData("tmpx/", false)]
    [InlineData("", false)]
    public void Content_of_an_untracked_directory_is_untracked(string prefix, bool expected) =>
        Assert.Equal(expected, With(new GitEntry("tmp/", GitFileState.Untracked)).IsInsideUntracked(prefix));

    [Fact]
    public void Files_in_directory_get_their_own_state()
    {
        var m = With(new GitEntry("a.txt", GitFileState.Modified), new GitEntry("b.txt", GitFileState.Untracked)).ForDirectory("");
        Assert.Equal(GitFileState.Modified, m["a.txt"]);
        Assert.Equal(GitFileState.Untracked, m["b.txt"]);
    }

    [Fact]
    public void Directory_with_changes_inside_is_marked_and_untracked_directory_stays_untracked()
    {
        var m = With(
            new GitEntry("src/x.cs", GitFileState.Modified),
            new GitEntry("src/y.cs", GitFileState.Untracked),
            new GitEntry("tmp/", GitFileState.Untracked)).ForDirectory("");
        Assert.Equal(GitFileState.ContainsChanges, m["src"]);
        Assert.Equal(GitFileState.Untracked, m["tmp"]);
    }

    [Fact]
    public void Only_untracked_files_inside_directory_do_not_hide_tracked_changes_and_conflict_wins()
    {
        var m = With(
            new GitEntry("d/u.txt", GitFileState.Untracked),
            new GitEntry("d/c.txt", GitFileState.Conflict),
            new GitEntry("d/m.txt", GitFileState.Modified)).ForDirectory("");
        Assert.Equal(GitFileState.Conflict, m["d"]);
    }

    [Fact]
    public void Prefix_limits_result_to_the_viewed_directory()
    {
        var m = With(
            new GitEntry("src/app/a.cs", GitFileState.Modified),
            new GitEntry("src/app/sub/b.cs", GitFileState.Added),
            new GitEntry("src/other.cs", GitFileState.Modified),
            new GitEntry("readme.md", GitFileState.Modified)).ForDirectory("src/app/");
        Assert.Equal(["a.cs", "sub"], m.Keys.OrderBy(k => k).ToArray());
        Assert.Equal(GitFileState.ContainsChanges, m["sub"]);
    }
}

public sealed class GitListingTests
{
    static GitRepoStatus Inside(params string[] ignored) =>
        new("new/", new GitStatus("main", null, null, 0, 0, [new GitEntry("new/", GitFileState.Untracked)]), "g", "g")
        {
            Ignored = ignored,
        };

    [Fact]
    public void Ignored_entries_are_not_marked_inside_an_untracked_folder()
    {
        var states = Inside("debug.log", "onlylog/", "logs/x.log").ForListing(["a.txt", "debug.log", "onlylog", "logs"]);
        Assert.Equal(["a.txt", "logs"], states.Keys.Order().ToArray());
    }

    [Fact]
    public void Wholly_ignored_folder_has_no_marks() => Assert.Empty(Inside("./").ForListing(["e.txt"]));
}

public sealed class GitStatusServiceTests
{
    sealed class FakeRunner(Func<IReadOnlyList<string>, GitCommandResult> reply) : IGitCommandRunner
    {
        public List<string> Calls { get; } = [];
        public List<GitSetting> LastSettings { get; private set; } = [];

        public Task<GitCommandResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments,
            IReadOnlyList<GitSetting> settings, CancellationToken ct)
        {
            Calls.Add(string.Join(' ', arguments));
            LastSettings = settings.ToList();
            return Task.FromResult(reply(arguments));
        }
    }

    static Func<IReadOnlyList<string>, GitCommandResult> Repository(GitCommandResult filters, GitCommandResult status) =>
        a => a[0] switch
        {
            "rev-parse" => new(0, "src/app/\nC:/r/.git\nC:/r/.git\n"),
            "config" => filters,
            _ => status,
        };

    static readonly GitCommandResult NoFilters = new(0, "command\0core.fsmonitor\0");

    [Fact]
    public async Task Outside_repository_returns_null_without_asking_for_status()
    {
        var r = new FakeRunner(_ => new GitCommandResult(128, ""));
        Assert.Null(await new GitStatusService(r).QueryAsync("x", CancellationToken.None));
        Assert.StartsWith("rev-parse --show-prefix", Assert.Single(r.Calls));
    }

    [Fact]
    public async Task Inside_repository_combines_prefix_and_status()
    {
        var r = new FakeRunner(Repository(NoFilters, new(0, "# branch.head dev\0")));
        var res = await new GitStatusService(r).QueryAsync("x", CancellationToken.None);
        Assert.Equal("src/app/", res!.Prefix);
        Assert.Equal("dev", res.Status.Head);
        Assert.Contains("--porcelain=v2", r.Calls[^1]);
        Assert.Contains("--ignore-submodules=dirty", r.Calls[^1]);
        Assert.Contains(new GitSetting("core.fsmonitor", "false"), r.LastSettings);
    }

    [Fact]
    public async Task Repository_filters_are_disabled_and_user_filters_stay()
    {
        var r = new FakeRunner(Repository(
            new(0, "command\0core.fsmonitor\0local\0core.fsmonitor\0global\0filter.lfs.clean\0local\0filter.evil=1.clean\0worktree\0filter.other.process\0"),
            new(0, "# branch.head dev\0")));
        await new GitStatusService(r).QueryAsync("x", CancellationToken.None);

        Assert.Contains(new GitSetting("filter.evil=1.clean", ""), r.LastSettings);
        Assert.DoesNotContain(r.LastSettings, s => s.Key.StartsWith("core.clean", StringComparison.Ordinal));
        Assert.Contains(new GitSetting("filter.other.process", ""), r.LastSettings);
        Assert.Contains(new GitSetting("filter.other.required", "false"), r.LastSettings);
        Assert.DoesNotContain(r.LastSettings, s => s.Key.StartsWith("filter.lfs.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unreadable_filter_list_means_status_is_not_run()
    {
        var r = new FakeRunner(Repository(new(129, ""), new(0, "# branch.head dev\0")));
        Assert.Null(await new GitStatusService(r).QueryAsync("x", CancellationToken.None));
        Assert.DoesNotContain(r.Calls, c => c.StartsWith("status", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, "local\0core.fsmonitor\0")] // git старший за 2.31: наших параметрів не бачить
    [InlineData(1, "")]
    public async Task Ignored_settings_mean_status_is_not_run(int exitCode, string output)
    {
        var r = new FakeRunner(Repository(new(exitCode, output), new(0, "# branch.head dev\0")));
        Assert.Null(await new GitStatusService(r).QueryAsync("x", CancellationToken.None));
        Assert.DoesNotContain(r.Calls, c => c.StartsWith("status", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_status_returns_null()
    {
        var r = new FakeRunner(Repository(NoFilters, new(-1, "")));
        Assert.Null(await new GitStatusService(r).QueryAsync("x", CancellationToken.None));
    }
}
