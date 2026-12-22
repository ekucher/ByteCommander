using System.Collections.Concurrent;

namespace ByteCommander.Core.Vfs;

/// <summary>Підключення за профілем; <c>secret</c> — пароль або парольна фраза.</summary>
public delegate Task<IFileProvider> ProviderFactory(ConnectionProfile profile, string? secret, CancellationToken ct);

/// <summary>
/// Усі відкриті з’єднання. З’єднання видається в оренду на одну операцію й повертається в пул, тому перегляд,
/// копіювання й інші сервери працюють одночасно: зайняте з’єднання не блокує нового.
/// </summary>
public sealed class ConnectionManager(
    ProviderFactory factory,
    IRemoteSecretStore secrets,
    IRemoteInteraction interaction,
    IList<ConnectionProfile> profiles) : IDisposable
{
    sealed class Server
    {
        public readonly SemaphoreSlim Connecting = new(1, 1);
        public readonly Stack<IFileProvider> Idle = new();
        public string? Secret;
        public bool SaveSecret;
        public ConnectionProfile? Profile;
        /// <summary>Зростає з кожним Use/Disconnect: з’єднання попередніх поколінь у пул не повертаються.</summary>
        public int Generation;
    }

    readonly ConcurrentDictionary<string, Server> servers = new(StringComparer.Ordinal);
    volatile bool disposed;

    /// <summary>Типова фабрика: SFTP з перевіркою ключа сервера, FTP і FTPS з перевіркою сертифіката.</summary>
    public static ProviderFactory DefaultFactory(KnownHosts hosts, string certificateTrustFile)
    {
        // Сервери, що не виконують команд (див. IRemoteHasher): спільне для з’єднань цієї фабрики.
        var noShell = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        return async (profile, secret, ct) =>
        {
            if (profile.Protocol is RemoteProtocol.WebDavs or RemoteProtocol.WebDav)
                return await WebDavProvider.ConnectAsync(profile, secret, certificateTrustFile, ct).ConfigureAwait(false);
            if (profile.Protocol != RemoteProtocol.Sftp)
                return await FtpProvider.ConnectAsync(profile, secret, certificateTrustFile, ct).ConfigureAwait(false);
            var provider = await SftpProvider.ConnectAsync(profile, secret, hosts, ct).ConfigureAwait(false);
            provider.NoShell = noShell;
            return provider;
        };
    }

    internal static string SecretKey(VfsPath path) => "ByteCommander:" + path.Endpoint;

    Server ServerOf(VfsPath path) => servers.GetOrAdd(path.Endpoint, _ => new Server());

    /// <summary>Чи було вже успішне підключення до цього сервера.</summary>
    public bool IsKnown(VfsPath path) => servers.TryGetValue(path.Endpoint, out var s) && s.Profile != null;

    /// <summary>Задає параметри входу для наступного підключення (вікно «Підключитися»).</summary>
    public void Use(ConnectionProfile profile, string? secret, bool save = false)
    {
        Reset(ServerOf(profile.ToPath()), profile, secret, save && profile.Auth == RemoteAuth.Password);
    }

    // Не чекає Connecting: виклик іде з UI, а підключення може саме чекати відповіді користувача.
    static void Reset(Server server, ConnectionProfile? profile, string? secret, bool save)
    {
        lock (server.Idle)
        {
            server.Generation++;
            server.Profile = profile;
            server.Secret = secret;
            server.SaveSecret = save;
            Drop(server);
        }
    }

    public async Task<ConnectionLease> RentAsync(VfsPath path, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var server = ServerOf(path);
        lock (server.Idle)
        {
            int current = server.Generation;
            while (server.Idle.TryPop(out var idle))
            {
                if (idle.IsConnected) return new ConnectionLease(idle, p => Return(server, p, current));
                idle.Dispose();
            }
        }
        // Поза UI-потоком: бібліотеки частину роботи роблять синхронно, а запитання чекають на відповідь.
        var (provider, generation) = await Task.Run(() => ConnectAsync(server, path, ct), ct).ConfigureAwait(false);
        return new ConnectionLease(provider, p => Return(server, p, generation));
    }

    /// <summary>
    /// Ще одне з’єднання із сервером, до якого вже входили, — для паралельного передавання. Нічого не питає: сервер,
    /// що обмежує кількість з’єднань, відмовляє так само, як через неправильний пароль.
    /// </summary>
    /// <returns>null — сервер більше з’єднань не приймає.</returns>
    public async Task<ConnectionLease?> TryRentExtraAsync(VfsPath path, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var server = ServerOf(path);
        ConnectionProfile? profile;
        string? secret;
        int generation;
        lock (server.Idle)
        {
            generation = server.Generation;
            while (server.Idle.TryPop(out var idle))
            {
                if (idle.IsConnected) return new ConnectionLease(idle, p => Return(server, p, generation));
                idle.Dispose();
            }
            (profile, secret) = (server.Profile, server.Secret);
        }
        if (profile == null) return null;
        await server.Connecting.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var provider = await Task.Run(() => factory(profile, secret, ct), ct).ConfigureAwait(false);
            return new ConnectionLease(provider, p => Return(server, p, generation));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            server.Connecting.Release();
        }
    }

    /// <summary>Операція з тимчасово орендованим з’єднанням.</summary>
    public async Task<T> RunAsync<T>(VfsPath path, Func<IFileProvider, Task<T>> action, CancellationToken ct)
    {
        using var lease = await RentAsync(path, ct).ConfigureAwait(false);
        return await action(lease.Provider).ConfigureAwait(false);
    }

    ConnectionProfile ProfileFor(VfsPath path)
    {
        var saved = profiles.FirstOrDefault(p =>
            p.Protocol == path.Protocol && p.Port == path.Port && p.User == path.User
            && string.Equals(p.Host, path.Host, StringComparison.OrdinalIgnoreCase));
        // Шлях, набраний вручну: для SFTP спершу пробуємо агент, для FTP — пароль.
        return saved ?? new ConnectionProfile
        {
            Protocol = path.Protocol,
            Host = path.Host,
            Port = path.Port,
            User = path.User,
            Auth = path.Protocol == RemoteProtocol.Sftp ? RemoteAuth.Agent : RemoteAuth.Password,
            // WebDAV буває лише за вкладеним шляхом, тож перевіряється саме запитаний.
            Directory = path.Path,
        };
    }

    async Task<(IFileProvider Provider, int Generation)> ConnectAsync(Server server, VfsPath path, CancellationToken ct)
    {
        // Одне підключення за раз на сервер, щоб дві вкладки не питали пароль двічі.
        await server.Connecting.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ConnectionProfile profile;
            string? secret;
            bool save, asked = false;
            int generation;
            lock (server.Idle)
            {
                generation = server.Generation;
                profile = server.Profile ?? ProfileFor(path);
                secret = server.Secret;
                save = server.SaveSecret;
            }
            var key = SecretKey(path);
            secret ??= secrets.Read(key);

            // Пароль потрібен одразу; парольну фразу питаємо лише коли ключ не відкрився.
            if (profile.Auth == RemoteAuth.Password && secret == null && !(profile.Protocol != RemoteProtocol.Sftp && profile.User.Length == 0))
                (secret, save, asked) = Ask(path, profile, false);

            for (int attempt = 1; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var provider = await factory(profile, secret, ct).ConfigureAwait(false);
                    Remember(server, generation, key, profile, secret, save);
                    return (provider, generation);
                }
                catch (RemoteTrustException ex)
                {
                    if (attempt > 3 || !interaction.Trust(ex.Message)) throw new OperationCanceledException();
                    ex.Accept();
                }
                catch (RemoteAuthException) when (profile.Auth != RemoteAuth.Agent && attempt <= 3)
                {
                    // Збережений секрет більше не підходить — запитуємо новий.
                    lock (server.Idle)
                    {
                        if (server.Generation == generation) server.Secret = null;
                    }
                    (secret, save, asked) = Ask(path, profile, asked);
                }
            }
        }
        finally
        {
            server.Connecting.Release();
        }
    }

    /// <summary>Запам’ятовує вдалий вхід, якщо поки підключалися, не було Use чи Disconnect.</summary>
    void Remember(Server server, int generation, string key, ConnectionProfile profile, string? secret, bool save)
    {
        lock (server.Idle)
        {
            if (server.Generation != generation) return;
            server.Profile = profile;
            server.Secret = secret;
            server.SaveSecret = false;
        }
        if (!save || secret == null) return;
        try
        {
            secrets.Write(key, secret);
        }
        catch (Exception)
        {
            // Сховище не прийняло пароль: з’єднання вже є, спробуємо зберегти при наступному підключенні.
            lock (server.Idle)
            {
                if (server.Generation == generation) server.SaveSecret = true;
            }
        }
    }

    (string Secret, bool Save, bool Asked) Ask(VfsPath path, ConnectionProfile profile, bool retry)
    {
        var what = profile.Auth == RemoteAuth.KeyFile ? $"Парольна фраза ключа «{profile.KeyPath}»" : $"Пароль для {path.Endpoint}";
        var answer = interaction.AskSecret(what, retry) ?? throw new OperationCanceledException();
        // Парольні фрази ключів не зберігаються (ADR-0005).
        return (answer.Secret, answer.Save && profile.Auth == RemoteAuth.Password, true);
    }

    void Return(Server server, IFileProvider provider, int generation)
    {
        lock (server.Idle)
        {
            if (!disposed && generation == server.Generation && provider.IsConnected && server.Idle.Count < 3) server.Idle.Push(provider);
            else provider.Dispose();
        }
    }

    static void Drop(Server server)
    {
        lock (server.Idle)
        {
            while (server.Idle.TryPop(out var p)) p.Dispose();
        }
    }

    /// <summary>Закриває вільні з’єднання із сервером і забуває введений у цій сесії пароль.</summary>
    public void Disconnect(VfsPath path)
    {
        if (!servers.TryGetValue(path.Endpoint, out var server)) return;
        Reset(server, null, null, false);
    }

    public void Dispose()
    {
        disposed = true;
        foreach (var server in servers.Values) Drop(server);
    }
}

/// <summary>Орендоване з’єднання; <see cref="Dispose"/> повертає його в пул.</summary>
public sealed class ConnectionLease : IDisposable
{
    readonly Action<IFileProvider> release;
    int released;

    internal ConnectionLease(IFileProvider provider, Action<IFileProvider> release)
    {
        Provider = provider;
        this.release = release;
    }

    public IFileProvider Provider { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref released, 1) == 0) release(Provider);
    }
}
