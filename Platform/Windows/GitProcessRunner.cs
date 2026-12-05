using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using ByteCommander.Core.Git;

namespace ByteCommander.Platform.Windows;

/// <summary>Запускає системний git.exe через <c>ArgumentList</c> (без оболонки й без розбору рядка команди).</summary>
public sealed class GitProcessRunner : IGitCommandRunner
{
    const int TimeoutSeconds = 10;

    public async Task<GitCommandResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        if (!Directory.Exists(workingDirectory)) return new GitCommandResult(-1, "");

        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // Не блокувати index.lock для інших програм і не показувати шляхи в лапках.
        psi.ArgumentList.Add("--no-optional-locks");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.quotepath=off");
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new GitUnavailableException("Не вдалося запустити git.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 2) // ERROR_FILE_NOT_FOUND / ENOENT: немає git.exe
        {
            throw new GitUnavailableException("git не знайдено в PATH.", ex);
        }

        using (process)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync(); // зливаємо stderr, щоб git не зависнув на повному каналі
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
                if (ct.IsCancellationRequested) throw;
                return new GitCommandResult(-1, ""); // тайм-аут
            }
        }
    }
}
