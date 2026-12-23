using System.Net.Sockets;
using FluentFTP;
using FluentFTP.Exceptions;

namespace ByteCommander.Core.Vfs;

/// <summary>FTP і явний FTPS через FluentFTP.</summary>
public sealed class FtpProvider : IFileProvider, IResumableDownload, IResumableUpload, IApproximateTime
{
    readonly AsyncFtpClient client;

    FtpProvider(AsyncFtpClient client) => this.client = client;

    public bool IsConnected => client.IsConnected;

    /// <param name="trustFile">Файл із відбитками сертифікатів, яким користувач довірився.</param>
    /// <exception cref="RemoteTrustException">Сертифікат не пройшов перевірку Windows і ще не прийнятий.</exception>
    /// <exception cref="RemoteAuthException">Вхід відхилено.</exception>
    public static Task<FtpProvider> ConnectAsync(ConnectionProfile profile, string? password, string trustFile, CancellationToken ct) =>
        ConnectAsync(profile, password, trustFile, TimeSpan.FromMinutes(1), ct);

    internal static async Task<FtpProvider> ConnectAsync(ConnectionProfile profile, string? password, string trustFile, TimeSpan readTimeout,
        CancellationToken ct)
    {
        var user = profile.User.Length > 0 ? profile.User : "anonymous";
        var client = new AsyncFtpClient(profile.Host, user, password ?? "", profile.Port);
        client.Config.EncryptionMode = profile.Protocol == RemoteProtocol.Ftps ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None;
        client.Config.ConnectTimeout = 20_000;
        client.Config.ReadTimeout = (int)readTimeout.TotalMilliseconds;
        client.Config.DataConnectionConnectTimeout = 20_000;
        client.Config.DataConnectionReadTimeout = (int)readTimeout.TotalMilliseconds;
        // Санітайзер відхиляє звичайні для файлів «%», «;» тощо; від ін’єкції команд захищає Check.
        client.Config.SanitizeMode = FtpSanitize.Disabled;

        Exception? refused = null;
        client.ValidateCertificate += (_, e) =>
        {
            refused = CertificateTrust.Check(profile.Host, profile.Port, e.Certificate, e.PolicyErrors, trustFile);
            e.Accept = refused == null;
        };

        try
        {
            await client.Connect(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (refused != null) throw refused;
            throw ex switch
            {
                FtpAuthenticationException => new RemoteAuthException("Сервер відхилив вхід: " + ex.Message, ex),
                FtpException or SocketException or TimeoutException => new IOException("Не вдалося підключитися: " + ex.Message, ex),
                _ => ex,
            };
        }
        return new FtpProvider(client);
    }

    /// <summary>LIST показує час без секунд, для торішніх файлів — без годин, і в поясі, якого не називає.</summary>
    bool IApproximateTime.IsTimeApproximate(string path) => !client.Capabilities.Contains(FtpCapability.MLST);

    public async Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct)
    {
        Check(path);
        var result = new List<VfsEntry>();
        await Guard(path, async () =>
        {
            // LIST неіснуючого каталогу багато серверів вважають порожнім.
            if (path != "/" && !await client.DirectoryExists(path, ct).ConfigureAwait(false))
                throw new DirectoryNotFoundException($"{path}: каталог не існує або недоступний.");
            foreach (var item in await ListItemsAsync(path, ct).ConfigureAwait(false))
            {
                if (item.Name is "." or ".." || item.Name.Contains('/') || item.Name.Length == 0) continue;
                bool isLink = item.Type == FtpObjectType.Link;
                bool isDir = item.Type == FtpObjectType.Directory
                             || (isLink && await client.DirectoryExists(Join(path, item.Name), ct).ConfigureAwait(false));
                var modified = item.Modified.Year < 1980 ? default : DateTime.SpecifyKind(item.Modified, DateTimeKind.Utc);
                result.Add(new VfsEntry(item.Name, isDir, isDir ? 0 : Math.Max(0, item.Size), modified, isLink));
            }
        }).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// MLSD дає точний час, але деякі сервери показують у ньому посилання як звичайний каталог — рекурсивне
    /// видалення зайшло б у чужий вміст. Тому посилання додатково визначаються за LIST.
    /// </summary>
    async Task<IEnumerable<FtpListItem>> ListItemsAsync(string path, CancellationToken ct)
    {
        var items = await GetListingAsync(path, default, ct).ConfigureAwait(false);
        if (!client.Capabilities.Contains(FtpCapability.MLST)) return items;
        var links = (await GetListingAsync(path, FtpListOption.ForceList, ct).ConfigureAwait(false))
            .Where(i => i.Type == FtpObjectType.Link).ToList();
        if (links.Count == 0) return items;
        var names = links.Select(l => l.Name).ToHashSet(StringComparer.Ordinal);
        return items.Where(i => !names.Contains(i.Name)).Concat(links);
    }

    /// <summary>
    /// «LIST -a шлях» розуміють не всі сервери: дехто вважає «-a» частиною шляху, і перелік мовчки виходить
    /// порожнім. Тоді запитуємо без «-a» — для справді порожнього каталогу це лише зайвий запит.
    /// </summary>
    async Task<FtpListItem[]> GetListingAsync(string path, FtpListOption option, CancellationToken ct)
    {
        var items = await client.GetListing(path, option | FtpListOption.AllFiles, ct).ConfigureAwait(false);
        if (items.Length == 0) items = await client.GetListing(path, option, ct).ConfigureAwait(false);
        // Відмову 550 FluentFTP перетворює на порожній перелік, а дехто з серверів так відповідає й на порожній каталог.
        // vsftpd про каталог, який заборонено читати, каже «226 … (but failed to open directory)».
        if (items.Length == 0 && client.LastReply is { Message: { } reason } && IsDenied(reason)) throw new RemoteAccessDeniedException($"{path}: {reason}");
        return items;
    }

    internal static bool IsDenied(string reason) =>
        reason.Contains("failed to open", StringComparison.OrdinalIgnoreCase) || reason.Contains("denied", StringComparison.OrdinalIgnoreCase) || reason.Contains("permi", StringComparison.OrdinalIgnoreCase);

    /// <summary>Перенос рядка в шляху дав би серверу другу команду.</summary>
    static void Check(string path)
    {
        if (path.AsSpan().ContainsAny('\r', '\n', '\0')) throw new IOException("Ім’я містить керівні символи.");
    }

    static string Join(string directory, string name) => directory.TrimEnd('/') + "/" + name;

    public async Task<VfsEntry?> StatAsync(string path, CancellationToken ct)
    {
        Check(path);
        if (path == "/") return new VfsEntry("", true, 0, default, false);
        int slash = path.LastIndexOf('/');
        var name = path[(slash + 1)..];
        // MLST є не всюди, тож шукаємо в переліку батьківського каталогу.
        try
        {
            var siblings = await ListAsync(slash == 0 ? "/" : path[..slash], ct).ConfigureAwait(false);
            return siblings.FirstOrDefault(e => e.Name == name);
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => DownloadFromAsync(path, 0, destination, ct);

    public Task DownloadFromAsync(string path, long offset, Stream destination, CancellationToken ct) => Guard(path, async () =>
    {
        Check(path);
        if (!await client.DownloadStream(destination, path, offset, token: ct).ConfigureAwait(false))
            throw new IOException($"{path}: сервер не передав файл.");
    });

    public Task UploadAsync(Stream source, string path, CancellationToken ct) => SendAsync(source, path, FtpRemoteExists.NoCheck, ct);

    /// <summary>Скільки вже є на сервері, FluentFTP перевіряє сам і починає <paramref name="source"/> з цього місця.</summary>
    public Task AppendAsync(Stream source, string path, long offset, CancellationToken ct) =>
        // FTP пише лише підряд, тож файл повного розміру вже цілий; FluentFTP повідомив би про нього як про пропущений.
        offset == source.Length ? Task.CompletedTask : SendAsync(source, path, FtpRemoteExists.Resume, ct);

    Task SendAsync(Stream source, string path, FtpRemoteExists mode, CancellationToken ct) => Guard(path, async () =>
    {
        Check(path);
        var status = await client.UploadStream(source, path, mode, false, token: ct).ConfigureAwait(false);
        if (status != FtpStatus.Success) throw new IOException($"{path}: сервер не прийняв файл.");
    });

    public Task CreateDirectoryAsync(string path, CancellationToken ct) => Command("MKD", path, ct);

    public Task DeleteFileAsync(string path, CancellationToken ct) => Command("DELE", path, ct);

    // Не client.DeleteDirectory: він рекурсивний і за посиланням видалив би чужий вміст.
    public Task DeleteDirectoryAsync(string path, CancellationToken ct) => Command("RMD", path, ct);

    Task Command(string verb, string path, CancellationToken ct) => Guard(path, async () =>
    {
        Check(path);
        var reply = await client.Execute($"{verb} {path}", ct).ConfigureAwait(false);
        if (!reply.Success) throw new IOException($"{path}: {reply.Code} {reply.Message}");
    });

    public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct) => Guard(to, async () =>
    {
        Check(from);
        var target = await StatAsync(to, ct).ConfigureAwait(false);
        if (target != null && !overwrite) throw new IOException($"{to}: вже існує.");
        try
        {
            await client.Rename(from, to, ct).ConfigureAwait(false);
        }
        catch (FtpException) when (target is { } old && (!old.IsDirectory || old.IsLink))
        {
            // Сервер не перейменовує поверх наявного. Джерело має існувати, інакше чіпати призначення нема чого.
            if (await StatAsync(from, ct).ConfigureAwait(false) is null) throw;
            ct.ThrowIfCancellationRequested();
            await SwapAsync(from, to).ConfigureAwait(false);
        }
    });

    /// <summary>
    /// Заміна без атомарного перейменування: старий файл відходить у резервне ім’я й повертається, якщо не вийшло.
    /// Скасування тут не враховується — зупинка посередині лишила б призначення відсутнім.
    /// </summary>
    async Task SwapAsync(string from, string to)
    {
        var backup = $"{to}.bc-old-{Guid.NewGuid():N}";
        await client.Rename(to, backup, CancellationToken.None).ConfigureAwait(false);
        try
        {
            await client.Rename(from, to, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            try
            {
                await client.Rename(backup, to, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new ReplaceFailedException(to, backup, ex, failure);
            }
            throw;
        }
        try
        {
            await client.DeleteFile(backup, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FtpException or IOException or TimeoutException)
        {
            // Новий файл уже на місці; зайва резервна копія не є помилкою перейменування.
        }
    }

    public async Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct)
    {
        Check(path);
        try { await client.SetModifiedTime(path, utc, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is FtpException or IOException) { /* не критично */ }
    }

    async Task Guard(string path, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ReplaceFailedException or ConnectionLostException)
        {
            throw;
        }
        // Після обриву FluentFTP звертається до вже закритого з'єднання й кидає ще й ці два.
        catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException || ConnectionLostException.IsCause(ex))
        {
            throw new ConnectionLostException($"{path}: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
        catch (Exception ex) when (ex is FtpException || (ex is IOException && !client.IsConnected))
        {
            var message = $"{path}: {ex.InnerException?.Message ?? ex.Message}";
            throw client.IsConnected ? IsDenied(message) ? new RemoteAccessDeniedException(message, ex) : new IOException(message, ex) : new ConnectionLostException(message, ex);
        }
    }

    public void Dispose() => client.Dispose();
}
