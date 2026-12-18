using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ByteCommander.Core.Vfs;

// Контрольна сума на сервері (ADR-0022).
public sealed partial class SftpProvider : IRemoteHasher
{
    /// <summary>Скільки чекати короткої команди: сервер лише з SFTP може прийняти її й не відповісти ніколи.</summary>
    static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Сервери («host:port»), що не виконують команд. Спільний для з’єднань одного менеджера, щоб не чекати щоразу.
    /// </summary>
    internal ConcurrentDictionary<string, bool> NoShell { get; set; } = new();
    string server = "";

    void GiveUpShell()
    {
        shellUnavailable = true;
        NoShell[server] = true;
    }

    /// <summary>Друге з’єднання для команд; створюється на першу потребу.</summary>
    SshClient? shell;
    bool shellUnavailable;

    public async Task<string?> HashAsync(string path, HashAlgorithmName algorithm, CancellationToken ct)
    {
        if (shellUnavailable || NoShell.ContainsKey(server) || ShellHash.Program(algorithm) is not { } program) return null;
        if (shell is not { IsConnected: true })
        {
            shell?.Dispose();
            shell = newShell();
            try
            {
                await shell.ConnectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SshException or SocketException or ProxyException)
            {
                GiveUpShell();
                return null;
            }
        }

        var attributes = await StatAsync(path, ct).ConfigureAwait(false);
        if (attributes == null) return null;
        try
        {
            // Шлях SFTP не конче той самий, що в оболонці (сервер може замикати SFTP у своєму каталозі):
            // пробуємо як є та відносно домашнього каталогу й звіряємо розмір, щоб не порахувати чужий файл.
            foreach (var candidate in new[] { path, "." + path })
            {
                var quoted = ShellHash.Quote(candidate);
                var (listed, listing) = await ExecuteAsync($"ls -lnL -- {quoted}", ProbeTimeout, ct).ConfigureAwait(false);
                if (listed == 127) break;
                if (listed != 0 || ShellHash.Size(listing) != attributes.Size) continue;
                var (status, output) = await ExecuteAsync($"{program} -- {quoted}", Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                if (status == 0 && ShellHash.Parse(output, algorithm) is { } hex) return hex;
                if (status == 127) GiveUpShell();
                return null;
            }
            return null;
        }
        catch (TimeoutException)
        {
            GiveUpShell();
            return null;
        }
        catch (Exception ex) when (ex is SshException or SocketException or ObjectDisposedException)
        {
            throw new IOException($"{path}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Чекаємо не довше за <paramref name="timeout"/> і до скасування. Сервер може не відреагувати ні на що,
    /// тому покинуте з’єднання закривається у фоні.
    /// </summary>
    async Task<(int? Status, string Output)> ExecuteAsync(string text, TimeSpan timeout, CancellationToken ct)
    {
        var client = shell!;
        var command = client.CreateCommand(text);
        var run = command.ExecuteAsync(CancellationToken.None);
        try
        {
            await run.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            shell = null;
            _ = run.ContinueWith(t => t.Exception, TaskScheduler.Default);
            _ = Task.Run(() =>
            {
                command.Dispose();
                client.Dispose();
            });
            throw;
        }
        using (command) return (command.ExitStatus, command.Result);
    }
}
