using System.Text;
using ByteCommander.Core.Common;

namespace ByteCommander.Core.Archives;

/// <summary>Пароля немає або він не підійшов.</summary>
public sealed class ArchivePasswordException : Exception
{
    /// <summary>Помилка з поясненням для користувача.</summary>
    public ArchivePasswordException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Відповідь користувача на запит пароля; <paramref name="Save"/> — зберегти між запусками.</summary>
public sealed record ArchivePasswordAnswer(string Password, bool Save);

/// <summary>Захищене сховище паролів між запусками (реалізація — у застосунку, ADR-0007).</summary>
public interface IArchivePasswordStore
{
    /// <summary>Усі збережені паролі.</summary>
    IReadOnlyList<string> Load();

    /// <summary>Додає пароль до збережених.</summary>
    void Add(string password);
}

/// <summary>
/// Відкриті в цьому запуску архіви: кеш вмісту й спільний пул паролів. Спершу мовчки пробуються
/// вже відомі паролі, і лише коли жоден не підійшов — запит до користувача.
/// </summary>
public sealed class ArchiveSession
{
    readonly Encoding zipNames;
    readonly IArchivePasswordStore store;
    readonly Func<string, bool, ArchivePasswordAnswer?> ask;
    readonly object gate = new();
    readonly List<string> pool = [];
    readonly Dictionary<string, (DateTime Time, long Length, ArchiveIndex Index)> cache = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> known = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Task> opening = new(StringComparer.OrdinalIgnoreCase);
    bool storeLoaded;

    /// <param name="zipNames">Кодування імен ZIP без прапорця UTF-8.</param>
    /// <param name="store">Сховище паролів між запусками.</param>
    /// <param name="ask">(файл архіву, попередній пароль не підійшов) → відповідь або null, якщо скасовано.</param>
    public ArchiveSession(Encoding zipNames, IArchivePasswordStore store, Func<string, bool, ArchivePasswordAnswer?> ask)
    {
        this.zipNames = zipNames;
        this.store = store;
        this.ask = ask;
    }

    /// <summary>
    /// Те саме, що <see cref="Open"/>, але поза викликаючим потоком (UI не чекає диск, розпакування й запит пароля):
    /// прочитаний вміст лишається в кеші, тож наступний <see cref="Open"/> повертає його одразу.
    /// Скасування відпускає чекаючого, а вже розпочате читання доходить до кінця й теж потрапляє в кеш.
    /// </summary>
    public Task OpenAsync(string archive, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Task running;
        lock (gate)
        {
            // Одне читання на архів: повторний запит (напр., після скасованого) чекає його, а не відкриває ще один запит пароля.
            if (!opening.TryGetValue(archive, out running!))
            {
                running = Task.Run(() =>
                {
                    try { Open(archive); }
                    finally { lock (gate) opening.Remove(archive); }
                }, CancellationToken.None);
                // Якщо всі чекаючі скасували очікування, помилку читання все одно хтось має спостерігати.
                running.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                opening[archive] = running;
            }
        }
        return running.WaitAsync(ct);
    }

    /// <summary>Вміст архіву; перечитується, лише якщо файл змінився.</summary>
    public ArchiveIndex Open(string archive)
    {
        var info = new FileInfo(archive);
        var stamp = (info.LastWriteTimeUtc, info.Length);
        lock (gate)
        {
            if (cache.TryGetValue(archive, out var c) && (c.Time, c.Length) == stamp) return c.Index;
            known.Remove(archive);
        }
        // Без пароля читаються всі архіви, крім тих, де зашифровано й імена.
        ArchiveIndex index;
        try { index = ArchiveReading.ReadIndex(archive, null, zipNames); }
        catch (ArchivePasswordException)
        {
            index = Try(archive, password =>
            {
                var read = ArchiveReading.ReadIndex(archive, password, zipNames);
                lock (gate) known[archive] = password;
                return read;
            });
        }
        lock (gate) cache[archive] = (stamp.LastWriteTimeUtc, stamp.Length, index);
        return index;
    }

    /// <summary>
    /// Пароль, яким справді читається вміст; null — шифрування немає. Перевіряється на першому зашифрованому
    /// файлі разом із контрольною сумою, щоб неправильний пароль не дав сміття замість даних.
    /// </summary>
    public string? PasswordFor(string archive, CancellationToken ct = default)
    {
        var index = Open(archive);
        if (index.Files.FirstOrDefault(f => f.IsEncrypted && f.Size > 0) is not { } probe) return null;
        lock (gate)
            if (known.TryGetValue(archive, out var k)) return k;

        return Try(archive, password =>
        {
            Verify(archive, password, probe, ct);
            lock (gate) known[archive] = password;
            return password;
        });
    }

    /// <summary>Один прохід по архіву; див. <c>ArchiveReading.Read</c>.</summary>
    public void Read(string archive, string? password, Func<ArchiveEntry, bool> wanted,
        Func<ArchiveEntry, Stream, bool> consume, CancellationToken ct = default) =>
        ArchiveReading.Read(archive, password, zipNames, wanted, consume, ct);

    void Verify(string archive, string password, ArchiveEntry probe, CancellationToken ct)
    {
        const string Wrong = "Неправильний пароль або пошкоджені дані.";
        try
        {
            bool ok = false;
            Read(archive, password, e => e.Path == probe.Path, (e, s) =>
            {
                var crc = new Crc32();
                var buffer = new byte[81920];
                long length = 0;
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    crc.Append(buffer.AsSpan(0, n));
                    length += n;
                }
                ok = length == e.Size && (e.Crc == 0 || crc.Value == e.Crc);
                return false;
            }, ct);
            if (!ok) throw new ArchivePasswordException(Wrong);
        }
        // Неправильний пароль виявляється по-різному: від винятку шифрування до збою розпакувальника.
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException or OperationCanceledException
                                              or OutOfMemoryException or ArchivePasswordException))
        {
            throw new ArchivePasswordException(Wrong, ex);
        }
    }

    T Try<T>(string archive, Func<string, T> attempt)
    {
        List<string> candidates;
        lock (gate)
        {
            if (!storeLoaded)
            {
                pool.AddRange(store.Load());
                storeLoaded = true;
            }
            candidates = pool.Distinct().ToList();
        }
        foreach (var password in candidates)
        {
            try { return attempt(password); }
            catch (ArchivePasswordException) { /* пробуємо наступний */ }
        }

        for (bool retry = false; ; retry = true)
        {
            var answer = ask(archive, retry) ?? throw new ArchivePasswordException("Пароль архіву не введено.");
            T result;
            try { result = attempt(answer.Password); }
            catch (ArchivePasswordException) { continue; }
            lock (gate) pool.Add(answer.Password);
            if (answer.Save) store.Add(answer.Password);
            return result;
        }
    }
}
