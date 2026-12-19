namespace ByteCommander.Core.Git;

/// <summary>
/// Запитує в git стан каталогу. Лише читання, і нічого з репозиторію не запускається: панель показує чужі теки
/// (розпаковані архіви, завантажені репозиторії), а <c>git status</c> без захисту виконує команди з їхнього
/// <c>.git/config</c> (<c>core.fsmonitor</c>, clean-фільтри).
/// </summary>
public sealed class GitStatusService(IGitCommandRunner runner)
{
    static readonly string[] LocationArgs =
        ["rev-parse", "--show-prefix", "--path-format=absolute", "--git-dir", "--git-common-dir"];
    static readonly string[] FilterArgs =
        ["config", "--show-scope", "--name-only", "-z", "--get-regexp", @"^(core\.fsmonitor|filter\..*\.(clean|smudge|process|required))$"];
    // Підмодулі порівнюються лише за комітом: перевірка їхніх файлів запустила б git із власною конфігурацією кожного.
    static readonly string[] StatusArgs =
        ["status", "--porcelain=v2", "--branch", "-z", "--untracked-files=normal", "--ignore-submodules=dirty"];

    static readonly string[] IgnoredArgs = ["ls-files", "-z", "--others", "--ignored", "--exclude-standard", "--directory"];

    static readonly GitSetting[] Safe =
    [
        new("core.fsmonitor", "false"),
        new("core.hooksPath", "NUL"),
        new("core.quotepath", "off"),
        new("protocol.allow", "never"),
        new("safe.bareRepository", "explicit"),
    ];

    /// <returns>null — каталог не в репозиторії, git завершився помилкою чи перевищив час.</returns>
    /// <exception cref="GitUnavailableException">git не встановлено.</exception>
    public async Task<GitRepoStatus?> QueryAsync(string directory, CancellationToken ct)
    {
        var location = await runner.RunAsync(directory, LocationArgs, Safe, ct).ConfigureAwait(false);
        // Три рядки: префікс (у корені порожній), каталог git цього дерева, спільний каталог git.
        var lines = location.Output.Split('\n');
        if (location.ExitCode != 0 || lines.Length < 3) return null;

        // Якщо список не прочитано або git не бачить наших параметрів (старший за 2.31 ігнорує їх мовчки),
        // невідомо, що запустив би status, тому не запускаємо.
        var filters = await runner.RunAsync(directory, FilterArgs, Safe, ct).ConfigureAwait(false);
        if (filters.ExitCode != 0 || !SettingsApplied(filters.Output)) return null;

        GitSetting[] settings = [.. Safe, .. DisableRepositoryFilters(filters.Output)];
        var status = await runner.RunAsync(directory, StatusArgs, settings, ct).ConfigureAwait(false);
        if (status.ExitCode != 0) return null;
        // Прибирається лише кінець рядка: пробіли можуть бути частиною імені теки.
        var repo = new GitRepoStatus(lines[0].TrimEnd('\r'), GitStatusParser.Parse(status.Output),
            lines[1].TrimEnd('\r'), lines[2].TrimEnd('\r'));
        if (!repo.Status.IsInsideUntracked(repo.Prefix)) return repo;

        var ignored = await runner.RunAsync(directory, IgnoredArgs, settings, ct).ConfigureAwait(false);
        // Без списку ігнорованих краще не позначати нічого, ніж позначити зайве.
        return repo with { Ignored = ignored.ExitCode == 0 ? ignored.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries) : ["./"] };
    }

    /// <summary>Чи є серед прочитаного параметр, переданий саме нами (область «command»).</summary>
    static bool SettingsApplied(string output) => output.Contains("command\0core.fsmonitor\0", StringComparison.Ordinal);

    /// <summary>
    /// Вимикає фільтри, оголошені самим репозиторієм. Фільтри з налаштувань користувача чи системи (наприклад,
    /// Git LFS) лишаються: їх установив власник комп’ютера.
    /// </summary>
    /// <param name="output">Пари «область, ім’я параметра», розділені NUL.</param>
    static IEnumerable<GitSetting> DisableRepositoryFilters(string output)
    {
        var parts = output.Split('\0');
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            if (parts[i] is not ("local" or "worktree")) continue;
            var key = parts[i + 1];
            int dot = key.LastIndexOf('.');
            if (dot > 0 && key.StartsWith("filter.", StringComparison.Ordinal)) names.Add(key[..dot]);
        }
        return names.SelectMany(filter => new GitSetting[]
        {
            new(filter + ".clean", ""),
            new(filter + ".smudge", ""),
            new(filter + ".process", ""),
            new(filter + ".required", "false"),
        });
    }
}
