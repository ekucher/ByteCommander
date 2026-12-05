using System.Diagnostics;
using ByteCommander.Core.Git;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Tests;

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
                new GitEntry("conflict.txt", GitFileState.Conflict),
                new GitEntry("untracked dir/", GitFileState.Untracked),
            ],
            s.Entries);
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

public sealed class GitStatusServiceTests
{
    sealed class FakeRunner(Func<IReadOnlyList<string>, GitCommandResult> reply) : IGitCommandRunner
    {
        public List<string> Calls { get; } = [];
        public Task<GitCommandResult> RunAsync(string wd, IReadOnlyList<string> args, CancellationToken ct)
        {
            Calls.Add(string.Join(' ', args));
            return Task.FromResult(reply(args));
        }
    }

    [Fact]
    public async Task Outside_repository_returns_null_without_asking_for_status()
    {
        var r = new FakeRunner(_ => new GitCommandResult(128, ""));
        Assert.Null(await new GitStatusService(r).QueryAsync("C:\\x", CancellationToken.None));
        Assert.Equal(["rev-parse --show-prefix"], r.Calls);
    }

    [Fact]
    public async Task Inside_repository_combines_prefix_and_status()
    {
        var r = new FakeRunner(a => a[0] == "rev-parse"
            ? new GitCommandResult(0, "src/app/\n")
            : new GitCommandResult(0, "# branch.head dev\0"));
        var res = await new GitStatusService(r).QueryAsync("C:\\x", CancellationToken.None);
        Assert.Equal("src/app/", res!.Prefix);
        Assert.Equal("dev", res.Status.Head);
        Assert.Contains("--porcelain=v2", r.Calls[1]);
        Assert.Contains("-z", r.Calls[1]);
    }

    [Fact]
    public async Task Failed_status_returns_null()
    {
        var r = new FakeRunner(a => a[0] == "rev-parse" ? new GitCommandResult(0, "\n") : new GitCommandResult(-1, ""));
        Assert.Null(await new GitStatusService(r).QueryAsync("C:\\x", CancellationToken.None));
    }
}

/// <summary>Інтеграційні перевірки з реальним git. Без git у PATH пропускаються (на CI-раннері Windows git є).</summary>
public sealed class GitProcessRunnerTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "bc-git-" + Guid.NewGuid().ToString("N"));
    readonly GitProcessRunner runner = new();

    public GitProcessRunnerTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
        catch (IOException)
        {
            // тимчасовий каталог — залишок не шкодить
        }
    }

    static bool GitInstalled()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("git", "--version") { RedirectStandardOutput = true, UseShellExecute = false })!;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    async Task Git(params string[] args)
    {
        var r = await runner.RunAsync(dir, ["-c", "user.name=t", "-c", "user.email=t@example.com", .. args], CancellationToken.None);
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)} → {r.ExitCode}");
    }

    [Fact]
    public async Task Real_repository_status_is_read_with_unicode_names_and_subdirectory_prefix()
    {
        if (!GitInstalled()) return;
        await Git("init", "-q", "-b", "main");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "tracked.txt"), "1");
        File.WriteAllText(Path.Combine(dir, "sub", "файл.txt"), "1");
        await Git("add", ".");
        await Git("commit", "-q", "-m", "init");
        File.WriteAllText(Path.Combine(dir, "tracked.txt"), "2");
        File.WriteAllText(Path.Combine(dir, "sub", "файл.txt"), "2");
        File.WriteAllText(Path.Combine(dir, "new file.txt"), "x");

        var service = new GitStatusService(runner);
        var root = await service.QueryAsync(dir, CancellationToken.None);
        Assert.NotNull(root);
        Assert.Equal("main", root.Status.Head);
        var states = root.Status.ForDirectory(root.Prefix);
        Assert.Equal(GitFileState.Modified, states["tracked.txt"]);
        Assert.Equal(GitFileState.Untracked, states["new file.txt"]);
        Assert.Equal(GitFileState.ContainsChanges, states["sub"]);

        var sub = await service.QueryAsync(Path.Combine(dir, "sub"), CancellationToken.None);
        Assert.NotNull(sub);
        Assert.Equal("sub/", sub.Prefix);
        Assert.Equal(GitFileState.Modified, sub.Status.ForDirectory(sub.Prefix)["файл.txt"]);
    }

    [Fact]
    public async Task Directory_outside_repository_and_missing_directory_return_null()
    {
        if (!GitInstalled()) return;
        var service = new GitStatusService(runner);
        Assert.Null(await service.QueryAsync(dir, CancellationToken.None));
        Assert.Null(await service.QueryAsync(Path.Combine(dir, "немає"), CancellationToken.None));
    }

    [Fact]
    public async Task Canceled_token_throws()
    {
        if (!GitInstalled()) return;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(dir, ["--version"], cts.Token));
    }
}
