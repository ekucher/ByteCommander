namespace ByteCommander.Core.Vfs;

/// <summary>
/// Читання дерева сервера одним власним з’єднанням, орендованим на весь обхід: панель і передавання беруть свої й не
/// чекають. Мертве з’єднання замінюється новим, а читання повторюється. Пароль може бути запитано лише під час
/// першого входу на сервер, посеред обходу — ніколи.
/// </summary>
sealed class RemoteTreeReader(ConnectionManager connections, VfsPath server, long maxFileSize) : IFileReader, IAsyncDisposable
{
    const string PingName = "/.bytecommander-ping";
    static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(5);

    /// <summary>У пулі буває до трьох вільних з’єднань, які сервер уже закрив; ще три спроби — на справжні обриви.</summary>
    const int MaxAttempts = 6;

    /// <summary>З’єднання виконує виклики по черзі; закриття чекає на поточний.</summary>
    readonly SemaphoreSlim gate = new(1, 1);
    ConnectionLease? lease;
    bool opened, disposed;
    /// <summary>Останній прочитаний каталог: у ньому перевіряється з’єднання, бо корінь сервера буває закритим.</summary>
    string? readable;

    public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => ReadAsync(async provider =>
    {
        var entries = await provider.ListAsync(path, ct).ConfigureAwait(false);
        readable = path;
        return entries;
    }, null, ct);

    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => ReadAsync(p => p.StatAsync(path, ct), null, ct);

    public async Task DownloadAsync(string path, Stream destination, CancellationToken ct)
    {
        using var content = await OpenReadAsync(path, ct).ConfigureAwait(false);
        await content.CopyToAsync(destination, ct).ConfigureAwait(false);
    }

    /// <summary>Вміст цілком у пам’яті: потоку «на вимогу» сервери не дають, а з’єднання потрібне для наступних файлів.</summary>
    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct)
    {
        var content = new LimitedBuffer(path, maxFileSize);
        await ReadAsync(async provider =>
        {
            content.SetLength(0);
            await provider.DownloadAsync(path, content, ct).ConfigureAwait(false);
            return true;
        }, content, ct).ConfigureAwait(false);
        content.Position = 0;
        return content;
    }

    // Поза потоком виклику: частину роботи бібліотеки роблять синхронно.
    Task<T> ReadAsync<T>(Func<IFileProvider, Task<T>> read, LimitedBuffer? content, CancellationToken ct) => Task.Run(async () =>
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            for (int attempt = 1; ; attempt++)
            {
                var provider = await ProviderAsync(ct).ConfigureAwait(false);
                IOException failure;
                try
                {
                    return await read(provider).ConfigureAwait(false);
                }
                catch (IOException ex) when (content is not { Overflowed: true })
                {
                    failure = ex;
                }
                catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
                {
                    failure = new IOException("Сервер не відповідає.", ex);
                }
                catch (Exception)
                {
                    // Перервано посеред відповіді: у якому стані з’єднання — невідомо.
                    Discard();
                    throw;
                }
                bool alive = await IsAliveAsync(provider, ct).ConfigureAwait(false);
                // Обірваний на півдорозі вміст міг лишити у з’єднанні свій залишок.
                if (!alive || content is { Length: > 0 }) Discard();
                ct.ThrowIfCancellationRequested();
                if (alive) throw failure;
                if (attempt < MaxAttempts) continue;
                // Ще нічого не прочитано: причина відмови корисніша за «зв’язок втрачено».
                throw readable == null ? failure : Lost(failure);
            }
        }
        finally
        {
            gate.Release();
        }
    }, ct);

    ConnectionLostException Lost(Exception? cause) => new($"Зв’язок із {server.Endpoint} втрачено.", cause);

    async Task<IFileProvider> ProviderAsync(CancellationToken ct)
    {
        if (lease != null) return lease.Provider;
        if (!opened && !connections.IsKnown(server)) lease = await connections.RentAsync(server, ct).ConfigureAwait(false);
        else lease = await connections.TryRentExtraAsync(server, ct).ConfigureAwait(false);
        if (lease == null)
        {
            ct.ThrowIfCancellationRequested();
            throw opened ? Lost(null) : new ConnectionLostException(
                "Сервер не приймає ще одне з’єднання. Дочекайтеся завершення копіювання або закрийте зайві вкладки цього сервера.");
        }
        opened = true;
        return lease.Provider;
    }

    async Task<bool> IsAliveAsync(IFileProvider provider, CancellationToken ct)
    {
        if (!provider.IsConnected) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PingTimeout);
        try
        {
            await provider.StatAsync(readable?.TrimEnd('/') + PingName, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Оренда не повертається: зламане з’єднання не має потрапити в пул.</summary>
    void Discard()
    {
        lease?.Provider.Dispose();
        lease = null;
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            disposed = true;
            var held = lease;
            lease = null;
            // Повернення може закривати з’єднання, а це — обмін із сервером.
            if (held != null) await Task.Run(held.Dispose).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Файл міг вирости після переліку, тож межа діє на самі дані.</summary>
    sealed class LimitedBuffer(string path, long limit) : MemoryStream
    {
        public bool Overflowed { get; private set; }

        void Check(int more)
        {
            if (Position + more <= limit) return;
            Overflowed = true;
            throw new IOException($"{path}: файл завеликий.");
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override void WriteByte(byte value)
        {
            Check(1);
            base.WriteByte(value);
        }
    }
}
