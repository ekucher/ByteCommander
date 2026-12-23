using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using SshNet.Agent;

namespace ByteCommander.Core.Vfs;

/// <summary>SFTP через SSH.NET (ADR-0004).</summary>
public sealed partial class SftpProvider : IFileProvider
{
    readonly SftpClient client;
    readonly IReadOnlyList<IDisposable> keys;

    readonly Func<SshClient> newShell;

    SftpProvider(SftpClient client, IReadOnlyList<IDisposable> keys, Func<SshClient> newShell)
    {
        this.newShell = newShell;
        this.client = client;
        this.keys = keys;
    }

    /// <summary>Скасований синхронний виклик ще триває: з’єднання більше не придатне.</summary>
    volatile bool abandoned;

    public bool IsConnected => !abandoned && client.IsConnected;

    /// <param name="secret">Пароль (вхід паролем) або парольна фраза ключа.</param>
    /// <exception cref="RemoteTrustException">Ключ сервера ще невідомий.</exception>
    /// <exception cref="RemoteAuthException">Вхід відхилено.</exception>
    public static async Task<SftpProvider> ConnectAsync(ConnectionProfile profile, string? secret, KnownHosts hosts, CancellationToken ct)
    {
        var keys = new List<IDisposable>();
        var user = profile.User.Length > 0 ? profile.User : Environment.UserName;
        var methods = Methods(profile, user, secret, keys);
        var info = new ConnectionInfo(profile.Host, profile.Port, user, methods) { Timeout = TimeSpan.FromSeconds(20) };
        PreferKnownTypes(info, hosts.Types(profile.Host, profile.Port));

        var client = new SftpClient(info) { OperationTimeout = TimeSpan.FromSeconds(60), KeepAliveInterval = TimeSpan.FromSeconds(30) };
        Exception? refused = null;
        client.HostKeyReceived += (_, e) =>
        {
            var key = e.HostKey;
            var status = hosts.Check(profile.Host, profile.Port, key);
            e.CanTrust = status == HostKeyStatus.Trusted;
            var shown = $"{profile.Host}:{profile.Port}\n{KnownHosts.KeyType(key)} {KnownHosts.Fingerprint(key)}";
            refused = status switch
            {
                HostKeyStatus.Trusted => null,
                HostKeyStatus.Unknown => new RemoteTrustException(hosts.NewKeyQuestion(profile.Host, profile.Port, shown), () => hosts.Add(profile.Host, profile.Port, key)),
                HostKeyStatus.Revoked => new IOException($"Ключ сервера відкликано (@revoked) — підключення заборонено:\n{shown}"),
                _ => new IOException($"КЛЮЧ СЕРВЕРА ЗМІНИВСЯ — можливе перехоплення з’єднання. Підключення заборонено.\n{shown}\n\n"
                                     + "Якщо сервер справді переустановлено, приберіть старий запис із known_hosts."),
            };
        };

        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            client.Dispose();
            foreach (var key in keys) key.Dispose();
            if (refused != null) throw refused;
            throw ex switch
            {
                SshAuthenticationException => new RemoteAuthException("Сервер відхилив вхід: " + ex.Message, ex),
                SshException or SocketException or ProxyException => new IOException("Не вдалося підключитися: " + ex.Message, ex),
                _ => ex,
            };
        }
        var provider = new SftpProvider(client, keys, () =>
        {
            var ssh = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
            // Ключ уже перевірено для SFTP; тут приймається лише довірений.
            ssh.HostKeyReceived += (_, e) => e.CanTrust = hosts.Check(profile.Host, profile.Port, e.HostKey) == HostKeyStatus.Trusted;
            return ssh;
        });
        provider.server = $"{profile.Host}:{profile.Port}";
        return provider;
    }

    static AuthenticationMethod[] Methods(ConnectionProfile profile, string user, string? secret, List<IDisposable> keys)
    {
        switch (profile.Auth)
        {
            case RemoteAuth.Agent:
                SshAgentPrivateKey[] identities;
                try
                {
                    identities = new SshAgent().RequestIdentities();
                }
                catch (Exception ex)
                {
                    throw new IOException("SSH-агент недоступний. Якщо це Bitwarden — розблокуйте його.\n" + ex.Message, ex);
                }
                if (identities.Length == 0) throw new IOException("У SSH-агенті немає ключів. Якщо це Bitwarden — розблокуйте його.");
                return [new PrivateKeyAuthenticationMethod(user, identities)];

            case RemoteAuth.KeyFile:
                try
                {
                    var file = string.IsNullOrEmpty(secret) ? new PrivateKeyFile(profile.KeyPath) : new PrivateKeyFile(profile.KeyPath, secret);
                    keys.Add(file);
                    return [new PrivateKeyAuthenticationMethod(user, file)];
                }
                catch (SshPassPhraseNullOrEmptyException ex)
                {
                    throw new RemoteAuthException("Ключ захищено парольною фразою.", ex);
                }
                catch (Exception ex) when (ex is SshException or InvalidOperationException or FormatException or System.Security.Cryptography.CryptographicException)
                {
                    throw new RemoteAuthException("Не вдалося прочитати ключ (формат або парольна фраза): " + ex.Message, ex);
                }

            default:
                var password = new PasswordAuthenticationMethod(user, secret ?? "");
                var interactive = new KeyboardInteractiveAuthenticationMethod(user);
                interactive.AuthenticationPrompt += (_, e) =>
                {
                    foreach (var prompt in e.Prompts) prompt.Response = secret ?? "";
                };
                return [password, interactive];
        }
    }

    static void PreferKnownTypes(ConnectionInfo info, IReadOnlyList<string> types)
    {
        if (types.Count == 0) return;
        var all = info.HostKeyAlgorithms.ToList();
        bool Known(string algorithm) => types.Contains(algorithm) || (types.Contains("ssh-rsa") && algorithm.StartsWith("rsa-", StringComparison.Ordinal));
        info.HostKeyAlgorithms.Clear();
        foreach (var a in all.Where(a => Known(a.Key)).Concat(all.Where(a => !Known(a.Key))))
            info.HostKeyAlgorithms.Add(a.Key, a.Value);
    }

    public async Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct)
    {
        var files = new List<ISftpFile>();
        await Guard(path, async () =>
        {
            await foreach (var file in client.ListDirectoryAsync(path, ct).ConfigureAwait(false))
                if (file.Name is not ("." or "..") && !file.Name.Contains('/'))
                    files.Add(file);
        }).ConfigureAwait(false);

        var result = new List<VfsEntry>(files.Count);
        foreach (var f in files)
            await Guard(path, async () => result.Add(await DescribeAsync(f.Name, f, ct).ConfigureAwait(false))).ConfigureAwait(false);
        return result;
    }

    /// <summary>Для посилання тип, розмір і час — його цілі; атрибути самого запису описують посилання.</summary>
    async Task<VfsEntry> DescribeAsync(string name, ISftpFile file, CancellationToken ct)
    {
        var a = file.Attributes;
        if (file.IsSymbolicLink)
        {
            try
            {
                var target = await client.GetAttributesAsync(file.FullName, ct).ConfigureAwait(false);
                return new VfsEntry(name, target.IsDirectory, target.IsDirectory ? 0 : target.Size, target.LastWriteTimeUtc, true);
            }
            catch (SftpException)
            {
                // Ціль недоступна: показуємо саме посилання як файл. Обрив зв'язку сюди не належить: каталог став би файлом.
                return new VfsEntry(name, false, 0, a.LastWriteTimeUtc, true);
            }
        }
        return new VfsEntry(name, a.IsDirectory, a.IsDirectory ? 0 : a.Size, a.LastWriteTimeUtc, false);
    }

    public async Task<VfsEntry?> StatAsync(string path, CancellationToken ct)
    {
        VfsEntry? result = null;
        await Guard(path, async () =>
        {
            if (await EntryAsync(path, ct).ConfigureAwait(false) is { } file)
                result = await DescribeAsync(path[(path.LastIndexOf('/') + 1)..], file, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Запис саме за цим шляхом, без переходу за посиланням. SSH.NET перед кожною дією розкриває шлях через
    /// REALPATH, тому видалення чи перейменування посилання за шляхом діяло б на його ціль. Якщо розкритий шлях
    /// відрізняється, запис береться з переліку батьківського каталогу — там він описаний як є.
    /// </summary>
    async Task<ISftpFile?> EntryAsync(string path, CancellationToken ct)
    {
        try
        {
            var direct = await client.GetAsync(path, ct).ConfigureAwait(false);
            if (path == "/" || direct.FullName == path) return direct;
        }
        catch (SftpPathNotFoundException ex) when (ex.Path == path)
        {
            return null;
        }
        catch (SftpPathNotFoundException)
        {
            // Не знайдено не сам шлях, а ціль посилання.
        }

        int slash = path.LastIndexOf('/');
        var name = path[(slash + 1)..];
        try
        {
            await foreach (var file in client.ListDirectoryAsync(slash == 0 ? "/" : path[..slash], ct).ConfigureAwait(false))
                if (file.Name == name) return file;
        }
        catch (SftpPathNotFoundException)
        {
            // Немає й батьківського каталогу.
        }
        return null;
    }

    async Task<ISftpFile> ExistingAsync(string path, CancellationToken ct) =>
        await EntryAsync(path, ct).ConfigureAwait(false) ?? throw new FileNotFoundException($"{path}: не існує.");

    public Task DownloadAsync(string path, Stream destination, CancellationToken ct) =>
        Guard(path, () => client.DownloadFileAsync(path, destination, ct));

    public Task UploadAsync(Stream source, string path, CancellationToken ct) =>
        Guard(path, () => client.UploadFileAsync(source, path, ct));

    public Task CreateDirectoryAsync(string path, CancellationToken ct) =>
        Guard(path, () => client.CreateDirectoryAsync(path, ct));

    public Task DeleteFileAsync(string path, CancellationToken ct) => Guard(path, async () =>
    {
        var file = await ExistingAsync(path, ct).ConfigureAwait(false);
        if (file.IsDirectory) throw new IOException($"{path}: це каталог.");
        await file.DeleteAsync(ct).ConfigureAwait(false);
    });

    public Task DeleteDirectoryAsync(string path, CancellationToken ct) => Guard(path, async () =>
    {
        var file = await ExistingAsync(path, ct).ConfigureAwait(false);
        if (!file.IsDirectory) throw new IOException($"{path}: це не каталог.");
        await file.DeleteAsync(ct).ConfigureAwait(false);
    });

    public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct) => Guard(to, async () =>
    {
        var source = await ExistingAsync(from, ct).ConfigureAwait(false);
        var target = await EntryAsync(to, ct).ConfigureAwait(false);
        if (target == null)
        {
            await InterruptibleAsync(() => source.MoveTo(to), ct).ConfigureAwait(false);
            return;
        }
        if (!overwrite) throw new IOException($"{to}: вже існує.");
        if (target.IsDirectory && !source.IsDirectory) throw new IOException($"{to}: це каталог.");

        // Права замінюваного файлу (напр. виконуваного скрипта) переносяться на новий.
        int? mode = source.IsSymbolicLink || target.IsSymbolicLink || target.IsDirectory ? null : Mode(target.Attributes);
        // posix-rename атомарний, але SSH.NET розкриває в ньому посилання, тож для них він не годиться.
        bool replaced = false;
        if (!source.IsSymbolicLink && !target.IsSymbolicLink)
        {
            try
            {
                await InterruptibleAsync(() => client.RenameFile(from, to, isPosix: true), ct).ConfigureAwait(false);
                replaced = true;
            }
            catch (NotSupportedException)
            {
                // Сервер без posix-rename.
            }
        }
        if (!replaced)
        {
            if (target.IsDirectory) throw new IOException($"{to}: вже існує.");
            ct.ThrowIfCancellationRequested();
            await SwapAsync(from, to).ConfigureAwait(false);
        }
        if (mode is not { } bits) return;
        try
        {
            await InterruptibleAsync(() => client.ChangePermissions(to, (short)bits), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SshException or OperationCanceledException)
        {
            // Права не критичні: вміст уже на місці.
        }
    });

    /// <summary>
    /// Заміна без атомарного перейменування: старий запис відходить у резервне ім’я й повертається, якщо не вийшло.
    /// Скасування тут не враховується — зупинка посередині лишила б призначення відсутнім. Записи щоразу беруться
    /// наново: після MoveTo SSH.NET запам’ятовує розкритий шлях, а для посилання це була б його ціль.
    /// </summary>
    async Task SwapAsync(string from, string to)
    {
        var none = CancellationToken.None;
        var backup = $"{to}.bc-old-{Guid.NewGuid():N}";
        (await ExistingAsync(to, none).ConfigureAwait(false)).MoveTo(backup);
        try
        {
            (await ExistingAsync(from, none).ConfigureAwait(false)).MoveTo(to);
        }
        catch (Exception failure)
        {
            try
            {
                (await ExistingAsync(backup, none).ConfigureAwait(false)).MoveTo(to);
            }
            catch (Exception ex)
            {
                throw new ReplaceFailedException(to, backup, ex, failure);
            }
            throw;
        }
        try
        {
            await (await ExistingAsync(backup, none).ConfigureAwait(false)).DeleteAsync(none).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SshException or IOException)
        {
            // Новий файл уже на місці; зайва резервна копія не є помилкою перейменування.
        }
    }

    /// <summary>Права у вигляді «вісімкових цифр» (755), як їх чекає SSH.NET.</summary>
    static int Mode(SftpFileAttributes a) =>
        Digit(a.OwnerCanRead, a.OwnerCanWrite, a.OwnerCanExecute) * 100
        + Digit(a.GroupCanRead, a.GroupCanWrite, a.GroupCanExecute) * 10
        + Digit(a.OthersCanRead, a.OthersCanWrite, a.OthersCanExecute);

    static int Digit(bool r, bool w, bool x) => (r ? 4 : 0) + (w ? 2 : 0) + (x ? 1 : 0);

    public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => Guard(path, () => InterruptibleAsync(() =>
    {
        try { client.SetLastWriteTimeUtc(path, utc); }
        catch (SshException) { /* не критично */ }
    }, ct));

    /// <summary>
    /// Синхронний виклик SSH.NET, який не приймає токен. Розрив з’єднання його не будить, тож після скасування
    /// він лишається доробляти у фоні (щонайдовше до OperationTimeout), а з’єднання в пул уже не повертається.
    /// Сервер при цьому ще може встигнути виконати дію.
    /// </summary>
    async Task InterruptibleAsync(Action action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var call = Task.Run(action, CancellationToken.None);
        try
        {
            await call.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            abandoned = true;
            _ = call.ContinueWith(t => t.Exception, TaskScheduler.Default);
            throw;
        }
    }

    static async Task Guard(string path, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (SftpException ex)
        {
            throw ex is SftpPermissionDeniedException ? new RemoteAccessDeniedException($"{path}: {ex.Message}", ex) : new IOException($"{path}: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is SshException or SocketException or ObjectDisposedException)
        {
            throw new ConnectionLostException($"{path}: {ex.Message}", ex);
        }
    }

    public void Dispose()
    {
        // Закриття каналу мовчазного сервера саме може чекати, а Dispose кличуть і з UI-потоку.
        if (abandoned) _ = Task.Run(Close);
        else Close();
    }

    void Close()
    {
        shell?.Dispose();
        client.Dispose();
        foreach (var key in keys) key.Dispose();
    }
}
