using System.Diagnostics;
using System.Security.Cryptography;

namespace ByteCommander.Core.Vfs;

/// <summary>
/// Читання дерева сервера одним власним з’єднанням, орендованим на весь обхід: панель і передавання беруть свої й не
/// чекають. Обірване з’єднання замінюється новим, а читання повторюється. Пароль може бути запитано лише під час
/// першого входу на сервер, посеред обходу — ніколи.
/// </summary>
/// <param name="pause">Пауза перед другою спробою під’єднатися знову; перед третьою — удвічі довша.</param>
sealed class RemoteTreeReader(ConnectionManager connections, VfsPath server, long maxFileSize, TimeSpan pause) : IFileReader, IAsyncDisposable
{
    /// <summary>У пулі буває до трьох вільних з’єднань, які сервер уже закрив; ще три спроби — на справжні обриви.</summary>
    const int MaxAttempts = 6;

    /// <summary>Сервер, що приймає вхід, але мовчить, затримує кожну спробу на свій тайм-аут, тож після цього часу — не більше трьох.</summary>
    static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    const int MaxReconnects = 3;

    /// <summary>Скільки чекати на перелік кореня, щоб вважати сервер живим.</summary>
    static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>З’єднання виконує виклики по черзі; закриття чекає на поточний.</summary>
    readonly SemaphoreSlim gate = new(1, 1);
    ConnectionLease? lease;
    bool opened, read, disposed;
    long received;

    /// <summary>Скільки байтів вмісту отримано, разом із завантаженнями, що не вдалися.</summary>
    public long Received => Interlocked.Read(ref received);

    /// <summary>Втрата остаточна: інакше кожен наступний шлях знову чекав би на сервер, якого немає.</summary>
    ConnectionLostException? lost;

    /// <summary>Відомо після першого переліку. Перепідключення цього не змінює: сервер той самий.</summary>
    public bool TimeIsApproximate { get; private set; }

    public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => ReadAsync((p, token) =>
    {
        TimeIsApproximate = p is IApproximateTime time && time.IsTimeApproximate(path);
        return p.ListAsync(path, token);
    }, ct);

    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => ReadAsync((p, token) => p.StatAsync(path, token), ct);

    public async Task DownloadAsync(string path, Stream destination, CancellationToken ct)
    {
        using var content = await OpenReadAsync(path, ct).ConfigureAwait(false);
        await content.CopyToAsync(destination, ct).ConfigureAwait(false);
    }

    /// <summary>Вміст цілком у пам’яті: потоку «на вимогу» сервери не дають, а з’єднання потрібне для наступних файлів.</summary>
    public Task<Stream> OpenReadAsync(string path, CancellationToken ct) => ReadAsync<Stream>(async (provider, token) =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Новий на кожну спробу: покинуте читання ще може дописувати у свій.
        var content = new LimitedBuffer(maxFileSize, stop, n => Interlocked.Add(ref received, n));
        try
        {
            await provider.DownloadAsync(path, content, stop.Token).WaitAsync(stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && (content.Overflowed || (content.Length > 0 && ex is IOException and not ConnectionLostException)))
        {
            // Недочитаний вміст лишився б у з’єднанні перед наступною відповіддю.
            Abandon();
            if (!content.Overflowed) throw;
        }
        // Бібліотека могла прийняти власний збій запису за вдале завершення.
        if (content.Overflowed)
        {
            Abandon();
            throw new RemoteFileTooLargeException(path);
        }
        content.Position = 0;
        return content;
    }, ct);

    /// <summary>Чи збігається вміст із файлом <paramref name="openOther"/>; читається потоком, тож розмір не обмежено.</summary>
    /// <param name="count">Скільки ще байтів отримано, разом із повторами після обриву.</param>
    public Task<bool> MatchesAsync(string path, Func<CancellationToken, Task<Stream>> openOther, Action<int> count, CancellationToken ct) => ReadAsync(async (provider, token) =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var other = await openOther(token).ConfigureAwait(false);
        await using (other.ConfigureAwait(false))
        {
            bool received = false;
            var match = new ContentMatch(other, n => { received = true; count(n); }, stop);
            try
            {
                await provider.DownloadAsync(path, match, stop.Token).WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && (match.Stopped || (received && ex is IOException and not ConnectionLostException)))
            {
                // Недочитаний вміст лишився б у з’єднанні перед наступною відповіддю.
                if (!match.Stopped)
                {
                    Abandon();
                    throw;
                }
            }
            // Бібліотека могла прийняти зупинку за вдале завершення.
            if (!match.Stopped) return match.IsSame;
            Abandon();
            return match.Failure == null ? false : throw match.Failure;
        }
    }, ct);

    /// <summary>SHA-256, порахована на самому сервері; null — він цього не вміє або не зміг, файл треба читати.</summary>
    public async Task<string?> HashAsync(string path, CancellationToken ct)
    {
        try
        {
            return await ReadAsync((provider, token) => provider is IRemoteHasher hasher
                ? hasher.HashAsync(path, HashAlgorithmName.SHA256, token) : Task.FromResult<string?>(null), ct).ConfigureAwait(false);
        }
        catch (IOException ex) when (ex is not ConnectionLostException)
        {
            return null;
        }
    }

    // Поза потоком виклику: частину роботи бібліотеки роблять синхронно.
    Task<T> ReadAsync<T>(Func<IFileProvider, CancellationToken, Task<T>> action, CancellationToken ct) => Task.Run(async () =>
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (lost != null) throw lost;
            var started = Stopwatch.StartNew();
            for (int attempt = 1; ; attempt++)
            {
                var provider = await ProviderAsync(ct).ConfigureAwait(false);
                Exception failure;
                try
                {
                    var call = action(provider, ct);
                    _ = call.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    var result = await call.WaitAsync(ct).ConfigureAwait(false);
                    read = true;
                    return result;
                }
                catch (ConnectionLostException ex)
                {
                    failure = ex;
                }
                catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
                {
                    failure = new ConnectionLostException("Сервер не відповідає.", ex);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Відповідь сервера про цей шлях або відмова локального файлу: з’єднання справне.
                    read = true;
                    throw;
                }
                catch (Exception)
                {
                    // Перервано посеред відповіді. Закриття теж може чекати на сервер, а виклик має завершитися одразу.
                    Abandon();
                    throw;
                }
                await CloseAsync().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (attempt < MaxAttempts && (attempt < 3 || started.Elapsed < Patience)) continue;
                // Інші шляхи справний сервер ще віддасть: завеликий перелік чи пошкоджений файл не зупиняє всього обходу.
                if (read && await AnswersAsync(ct).ConfigureAwait(false)) throw new IOException(failure.Message, failure);
                // Ще нічого не прочитано: причина відмови корисніша за «зв’язок втрачено».
                throw lost = read ? Lost(failure) : (ConnectionLostException)failure;
            }
        }
        finally
        {
            gate.Release();
        }
    }, ct);

    /// <summary>Чи відповідає сервер на новому з’єднанні; якщо так, воно лишається для наступних читань.</summary>
    async Task<bool> AnswersAsync(CancellationToken ct)
    {
        lease = await connections.TryRentExtraAsync(server, ct).ConfigureAwait(false);
        if (lease == null) return false;
        try
        {
            var call = lease.Provider.ListAsync("/", ct);
            _ = call.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            await call.WaitAsync(ProbeTimeout, ct).ConfigureAwait(false);
            return true;
        }
        catch (IOException ex) when (ex is not ConnectionLostException)
        {
            return true;   // відмова — теж відповідь
        }
        catch (ConnectionLostException)
        {
            await CloseAsync().ConfigureAwait(false);
            return false;
        }
        catch (Exception ex)
        {
            Abandon();
            if (ex is TimeoutException || (ex is OperationCanceledException && !ct.IsCancellationRequested)) return false;
            throw;
        }
    }

    ConnectionLostException Lost(Exception? cause) => new($"Зв’язок із {server.Endpoint} втрачено.", cause);

    async Task<IFileProvider> ProviderAsync(CancellationToken ct)
    {
        if (lease != null) return lease.Provider;
        if (!opened && !connections.IsKnown(server)) lease = await connections.RentAsync(server, ct).ConfigureAwait(false);
        else
        {
            lease = await connections.TryRentExtraAsync(server, ct).ConfigureAwait(false);
            // Сервер перезапускається, мережа зникла на кілька секунд або місце розірваного з’єднання ще не звільнилося.
            for (int retry = 1; lease == null && opened && retry < MaxReconnects; retry++)
            {
                await Task.Delay(pause * retry, ct).ConfigureAwait(false);
                lease = await connections.TryRentExtraAsync(server, ct).ConfigureAwait(false);
            }
        }
        if (lease == null)
        {
            ct.ThrowIfCancellationRequested();
            throw lost = opened ? Lost(null) : new ConnectionLostException(
                "Сервер не приймає ще одне з’єднання. Дочекайтеся завершення копіювання або закрийте зайві вкладки цього сервера.");
        }
        opened = true;
        return lease.Provider;
    }

    /// <summary>Закриває з’єднання, не повертаючи оренди: зламане не має потрапити в пул.</summary>
    Task CloseAsync()
    {
        var held = lease;
        lease = null;
        return held == null ? Task.CompletedTask : Task.Run(held.Provider.Dispose);
    }

    void Abandon() => _ = CloseAsync().ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    /// <summary>Чекає на поточне читання, тож спершу скасуйте його.</summary>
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
    /// <param name="stop">Спиняє завантаження: після відмови запису бібліотека ще чекала б на решту файлу.</param>
    sealed class LimitedBuffer(long limit, CancellationTokenSource stop, Action<int> count) : MemoryStream
    {
        volatile bool overflowed;

        public bool Overflowed => overflowed;

        void Check(int more)
        {
            count(more);
            if (Position + more <= limit) return;
            overflowed = true;
            stop.Cancel();
            throw new IOException("Файл завеликий.");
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
