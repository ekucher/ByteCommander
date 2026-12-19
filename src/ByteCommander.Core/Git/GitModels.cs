namespace ByteCommander.Core.Git;

/// <summary>Стан файла чи каталогу відносно git (спрощено до того, що показує колонка панелі).</summary>
public enum GitFileState
{
    None,
    Modified,
    Added,
    Deleted,
    Renamed,
    Untracked,
    Conflict,
    /// <summary>Каталог, усередині якого є зміни.</summary>
    ContainsChanges,
}

/// <summary>Запис зі статусу. <see cref="Path"/> — відносно кореня репозиторію, з «/»; для некерованого каталогу закінчується на «/».</summary>
public sealed record GitEntry(string Path, GitFileState State);

/// <summary>Результат розбору <c>git status --porcelain=v2 --branch -z</c>.</summary>
public sealed record GitStatus(
    string Head,
    string? Oid,
    string? Upstream,
    int Ahead,
    int Behind,
    IReadOnlyList<GitEntry> Entries)
{
    public bool IsDetached => Head == "(detached)";

    /// <summary>Короткий підпис для заголовка панелі: «main ↑1 ↓2» або «abc1234 (відокремлений HEAD)».</summary>
    public string BranchText
    {
        get
        {
            if (IsDetached)
                return (Oid is { Length: >= 7 } oid ? oid[..7] : "HEAD") + " (відокремлений HEAD)";
            var text = Head;
            if (Ahead > 0) text += $" ↑{Ahead}";
            if (Behind > 0) text += $" ↓{Behind}";
            return text;
        }
    }
}

/// <summary>
/// Статус репозиторію разом зі шляхом перегляданого каталогу відносно кореня («» або «src/app/») і каталогами git:
/// власним для робочого дерева (index, HEAD) та спільним (refs; у worktree вони різні).
/// </summary>
public sealed record GitRepoStatus(string Prefix, GitStatus Status, string GitDirectory, string CommonDirectory)
{
    /// <summary>
    /// Ігноровані записи відносно перегляданого каталогу, як їх називає <c>git ls-files</c> (каталоги — з «/»,
    /// «./» — увесь каталог). Заповнюється лише всередині невідстежуваного каталогу.
    /// </summary>
    public IReadOnlyList<string> Ignored { get; init; } = [];
}

public sealed record GitCommandResult(int ExitCode, string Output);

/// <summary>Git не встановлено або недоступний.</summary>
public sealed class GitUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
