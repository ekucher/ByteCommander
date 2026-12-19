using System.Diagnostics;
using System.Text;
using ByteCommander.Core.Git;

namespace ByteCommander.Platform.Windows;

/// <summary>Запускає системний git.exe через <c>ArgumentList</c> (без оболонки й без розбору рядка команди).</summary>
public sealed class GitProcessRunner : IGitCommandRunner
{
    const int TimeoutSeconds = 10;

    readonly Lazy<string?> git = new(() => FindOnPath(Environment.GetEnvironmentVariable("PATH") ?? "", File.Exists));

    /// <summary>
    /// Повний шлях до git.exe. Запуск за самим іменем шукав би його і в поточній теці застосунку, тож лише
    /// абсолютні каталоги з PATH.
    /// </summary>
    internal static string? FindOnPath(string path, Func<string, bool> exists) =>
        path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(dir => dir.Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(dir => Path.Combine(dir, "git.exe"))
            .FirstOrDefault(exists);

    public async Task<GitCommandResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments,
        IReadOnlyList<GitSetting> settings, CancellationToken ct)
    {
        var exe = git.Value ?? throw new GitUnavailableException("git не знайдено в PATH.");
        if (!Directory.Exists(workingDirectory)) return new GitCommandResult(-1, "");

        using var process = Process.Start(StartInfo(exe, workingDirectory, arguments, settings))
                            ?? throw new GitUnavailableException("Не вдалося запустити git.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        var output = process.StandardOutput.ReadToEndAsync(cts.Token);
        var errors = process.StandardError.ReadToEndAsync(cts.Token); // зливаємо stderr, щоб git не зависнув на повному каналі
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var text = await output.ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            return new GitCommandResult(process.ExitCode, text);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // процес уже завершився між перевіркою тайм-ауту й завершенням
            }
            ct.ThrowIfCancellationRequested();
            return new GitCommandResult(-1, ""); // тайм-аут
        }
    }

    static ProcessStartInfo StartInfo(string exe, string workingDirectory, IReadOnlyList<string> arguments,
        IReadOnlyList<GitSetting> settings)
    {
        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--no-optional-locks");
        foreach (var a in arguments) psi.ArgumentList.Add(a);

        // Успадковані змінні могли б підмінити репозиторій, для якого запитано стан.
        foreach (var name in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR", "GIT_CONFIG_PARAMETERS" })
            psi.Environment.Remove(name);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["GIT_NO_LAZY_FETCH"] = "1";
        // Через змінні, а не «-c ключ=значення»: ім’я фільтра з репозиторію може містити «=».
        psi.Environment["GIT_CONFIG_COUNT"] = settings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        for (int i = 0; i < settings.Count; i++)
        {
            psi.Environment[$"GIT_CONFIG_KEY_{i}"] = settings[i].Key;
            psi.Environment[$"GIT_CONFIG_VALUE_{i}"] = settings[i].Value;
        }
        return psi;
    }
}
