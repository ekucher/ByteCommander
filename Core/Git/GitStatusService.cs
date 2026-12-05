namespace ByteCommander.Core.Git;

/// <summary>Запитує в git стан каталогу. Лише читання: нічого не змінює в репозиторії.</summary>
public sealed class GitStatusService(IGitCommandRunner runner)
{
    static readonly string[] PrefixArgs = ["rev-parse", "--show-prefix"];
    static readonly string[] StatusArgs = ["status", "--porcelain=v2", "--branch", "-z", "--untracked-files=normal"];

    /// <returns>null — каталог не в репозиторії, git завершився помилкою чи перевищив час.</returns>
    /// <exception cref="GitUnavailableException">git не встановлено.</exception>
    public async Task<GitRepoStatus?> QueryAsync(string directory, CancellationToken ct)
    {
        var prefix = await runner.RunAsync(directory, PrefixArgs, ct).ConfigureAwait(false);
        if (prefix.ExitCode != 0) return null;
        var status = await runner.RunAsync(directory, StatusArgs, ct).ConfigureAwait(false);
        if (status.ExitCode != 0) return null;
        return new GitRepoStatus(prefix.Output.Trim(), GitStatusParser.Parse(status.Output));
    }
}
