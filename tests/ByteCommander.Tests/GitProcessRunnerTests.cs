using System.Diagnostics;
using ByteCommander.Core.Git;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Інтеграційні перевірки з реальним git (на CI-раннері Windows він є).</summary>
public sealed class GitProcessRunnerTests : IDisposable
{
    readonly TestWorkspace ws = new();
    string dir;
    readonly GitStatusService service = new(new GitProcessRunner());

    public GitProcessRunnerTests()
    {
        dir = Path.Combine(ws.Root, "repo");
        Directory.CreateDirectory(dir);
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(ws.Root, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        ws.Dispose();
    }

    /// <summary>Підготовка репозиторію звичайним git: сам runner навмисно вимикає все, що тут налаштовується.</summary>
    void Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, UseShellExecute = false, RedirectStandardError = true };
        foreach (var a in new[] { "-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false" }.Concat(args))
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var errors = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {errors}");
    }

    void Write(string name, string text) => File.WriteAllText(Path.Combine(dir, name), text);

    void CommitFile(string name)
    {
        Git("init", "-q", "-b", "main");
        Write(name, "1");
        Git("add", ".");
        Git("commit", "-q", "-m", "init");
    }

    [Fact]
    public async Task Real_repository_status_is_read_with_unicode_names_and_subdirectory_prefix()
    {
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        Write("sub/файл.txt", "1");
        CommitFile("tracked.txt");
        Write("tracked.txt", "22");
        Write("sub/файл.txt", "22");
        Write("new file.txt", "x");

        var root = await service.QueryAsync(dir, CancellationToken.None);
        Assert.NotNull(root);
        Assert.Equal("main", root.Status.Head);
        var states = root.Status.ForDirectory(root.Prefix);
        Assert.Equal(GitFileState.Modified, states["tracked.txt"]);
        Assert.Equal(GitFileState.Untracked, states["new file.txt"]);
        Assert.Equal(GitFileState.ContainsChanges, states["sub"]);

        var sub = await service.QueryAsync(Path.Combine(dir, "sub"), CancellationToken.None);
        Assert.Equal("sub/", sub!.Prefix);
        Assert.Equal(GitFileState.Modified, sub.Status.ForDirectory(sub.Prefix)["файл.txt"]);
    }

    /// <summary>Конфігурація чужого репозиторію не повинна нічого запускати: її команда лишила б файл-мітку.</summary>
    [Theory]
    [InlineData("core.fsmonitor")]
    [InlineData("filter.evil.clean")]
    [InlineData("filter.evil.process")]
    public async Task Commands_from_repository_config_are_not_run(string key)
    {
        Write(".gitattributes", "*.txt filter=evil");
        CommitFile("a.txt");
        var marker = Path.Combine(ws.Root, "ran.txt");
        Git("config", key, $"echo x > '{marker.Replace('\\', '/')}'; false");
        if (key.StartsWith("filter.", StringComparison.Ordinal)) Git("config", "filter.evil.required", "true");
        // Той самий розмір, інший час: щоб дізнатися, чи файл змінено, git мусить прочитати його вміст.
        Write("a.txt", "2");
        File.SetLastWriteTimeUtc(Path.Combine(dir, "a.txt"), DateTime.UtcNow.AddMinutes(5));

        var result = await service.QueryAsync(dir, CancellationToken.None);

        Assert.False(File.Exists(marker), $"git виконав команду з {key}");
        Assert.Equal(GitFileState.Modified, result!.Status.ForDirectory("")["a.txt"]);
    }

    [Fact]
    public async Task Ignored_files_in_an_untracked_folder_are_not_marked()
    {
        Write(".gitignore", "*.log\ncache/\n");
        CommitFile("root.txt");
        foreach (var folder in new[] { "new/logs", "new/cache" }) Directory.CreateDirectory(Path.Combine(dir, folder));
        foreach (var file in new[] { "new/a.txt", "new/debug.log", "new/logs/keep.txt", "new/cache/e.txt" }) Write(file, "1");

        var inside = await service.QueryAsync(Path.Combine(dir, "new"), CancellationToken.None);
        var states = inside!.ForListing(["a.txt", "debug.log", "logs", "cache"]);
        Assert.Equal(["a.txt", "logs"], states.Keys.Order().ToArray());

        var ignored = await service.QueryAsync(Path.Combine(dir, "new", "cache"), CancellationToken.None);
        Assert.Empty(ignored!.ForListing(["e.txt"]));
    }

    [Theory]
    [InlineData(".git/info/exclude")]
    [InlineData(".gitignore")]
    [InlineData("sub/.gitignore")]
    public async Task Ignore_rules_above_the_viewed_folder_change_the_stamp(string rules)
    {
        CommitFile("root.txt");
        var viewed = Directory.CreateDirectory(Path.Combine(dir, "sub", "deeper")).FullName;
        Write("sub/deeper/a.log", "1");
        var repo = await service.QueryAsync(viewed, CancellationToken.None);
        long before = GitMetadata.Stamp(repo!, viewed);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, rules))!);
        File.AppendAllText(Path.Combine(dir, rules), "\n*.log\n");

        Assert.NotEqual(before, GitMetadata.Stamp(repo!, viewed));
    }

    [Fact]
    public async Task Leading_spaces_in_the_folder_name_are_kept()
    {
        Directory.CreateDirectory(Path.Combine(dir, " leading"));
        Write(" leading/file.txt", "1");
        CommitFile("root.txt");
        Write(" leading/file.txt", "22");

        var result = await service.QueryAsync(ExactPath.Exact(Path.Combine(dir, " leading")), CancellationToken.None);

        Assert.Equal(" leading/", result!.Prefix);
        Assert.Equal(GitFileState.Modified, result.Status.ForDirectory(result.Prefix)["file.txt"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commit_made_elsewhere_changes_the_metadata_stamp(bool worktree)
    {
        CommitFile("a.txt");
        if (worktree)
        {
            var other = Path.Combine(ws.Root, "tree");
            Git("worktree", "add", "-q", "-b", "side", other);
            dir = other;
        }
        Write("a.txt", "22");
        Git("add", ".");
        var repo = await service.QueryAsync(dir, CancellationToken.None);
        long before = GitMetadata.Stamp(repo!, dir);

        await service.QueryAsync(dir, CancellationToken.None);
        Assert.Equal(before, GitMetadata.Stamp(repo, dir)); // власний запит нічого не міняє

        Git("commit", "-q", "-m", "second");
        Assert.NotEqual(before, GitMetadata.Stamp(repo, dir));
    }

    [Fact]
    public async Task Directory_outside_repository_and_missing_directory_return_null()
    {
        Assert.Null(await service.QueryAsync(dir, CancellationToken.None));
        Assert.Null(await service.QueryAsync(Path.Combine(dir, "немає"), CancellationToken.None));
    }

    [Fact]
    public async Task Canceled_token_throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.QueryAsync(dir, cts.Token));
    }

    [Fact]
    public void Git_is_taken_only_from_absolute_path_entries() =>
        Assert.Equal(@"C:\tools\git.exe",
            GitProcessRunner.FindOnPath(@".;bin;""C:\tools"";C:\other", p => p.EndsWith("git.exe", StringComparison.Ordinal)));
}
