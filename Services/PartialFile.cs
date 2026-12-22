using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ByteCommander.Services;

/// <summary>
/// Що саме передається. Відбиток входить в ім’я недопереданого файлу, тож продовжити можна лише той самий файл:
/// змінене джерело дає інше ім’я й передається з початку.
/// </summary>
readonly record struct PartialKey(string? Source, long Size, DateTime ModifiedUtc)
{
    /// <summary>Менші частки не варті зайвого файлу поруч.</summary>
    public const long MinSize = 1 << 20;

    /// <summary>Ім’я файлу, який чекає на продовження.</summary>
    public const string Extension = ".bcpart";

    /// <summary>Без розміру чи дати не відрізнити змінене джерело.</summary>
    public bool Usable => Source != null && Size > MinSize && ModifiedUtc.Year >= 1980;

    public string NameFor(string target, string extension)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"{target}\n{Source}\n{Size}\n{ModifiedUtc.Ticks}");
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16);
        return AtomicWrite.TempNameFor(target, id, extension);
    }
}

/// <summary>
/// Тимчасовий файл призначення, з якого можна продовжити перерване копіювання. Поки пишеться, має розширення
/// <c>.bctmp</c>; якщо запис зупинено коректно — <c>.bcpart</c>, і тоді його довжині можна вірити. Після падіння
/// програми чи живлення лишається <c>.bctmp</c>: останні дані могли не дійти до диска, тож він продовжується з місця,
/// яке вже точно було записано.
/// </summary>
sealed class PartialFile : IDisposable
{
    readonly ProgressState st;
    readonly string path;
    readonly string? stopped;
    readonly long checkpoint;
    long unflushed;
    bool intact = true, committed;

    /// <param name="checkpoint">Як часто скидати дані на диск, у байтах.</param>
    PartialFile(ProgressState st, string path, string? stopped, long checkpoint, FileStream stream)
    {
        (this.st, this.path, this.stopped, this.checkpoint, Stream) = (st, path, stopped, checkpoint, stream);
    }

    public FileStream Stream { get; }

    /// <summary>Скільки байтів файлу вже є.</summary>
    public long Length => Stream.Position;

    public bool Resumable => stopped != null;

    /// <summary>Відкриває наявний недопереданий файл або створює новий.</summary>
    public static PartialFile Open(string dst, PartialKey key, long checkpoint, ProgressState st)
    {
        var (dir, name) = (Path.GetDirectoryName(dst)!, Path.GetFileName(dst));
        if (key.Usable)
        {
            var working = Path.Combine(dir, key.NameFor(name, AtomicWrite.TempExtension));
            var stopped = Path.Combine(dir, key.NameFor(name, PartialKey.Extension));
            try
            {
                return new PartialFile(st, working, stopped, checkpoint, Reopen(working, stopped, key.Size, checkpoint) ?? Create(working, key.Size));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !IsDiskFull(ex))
            {
                // Той самий файл уже копіює інше вікно: пишемо в окремий, без продовження.
            }
        }
        var path = Path.Combine(dir, AtomicWrite.TempNameFor(name));
        return new PartialFile(st, path, null, checkpoint, Create(path, key.Size));
    }

    // Місце резервується без зміни довжини: довжина завжди означає «стільки вже записано».
    static FileStream Create(string path, long size) => new(path, new FileStreamOptions
    {
        Mode = FileMode.CreateNew,
        Access = FileAccess.Write,
        Share = FileShare.None,
        BufferSize = 1,
        PreallocationSize = Math.Max(0, size),
    });

    static FileStream? Reopen(string working, string stopped, long size, long checkpoint)
    {
        bool clean = File.Exists(stopped);
        if (clean) File.Move(stopped, working, overwrite: true);
        // Посилання з таким іменем створили не ми: запис пішов би в його ціль.
        if (!File.Exists(working) || new FileInfo(working).LinkTarget != null) return null;
        var stream = new FileStream(working, FileMode.Open, FileAccess.Write, FileShare.None, 1);
        long valid = clean ? stream.Length : Math.Max(0, stream.Length - checkpoint - PartialKey.MinSize);
        if (valid > size) valid = 0;
        stream.SetLength(valid);
        stream.Position = valid;
        return stream;
    }

    /// <summary>Наявна частина не годиться: писати з початку.</summary>
    public void Restart()
    {
        Stream.SetLength(0);
        Stream.Position = 0;
    }

    /// <summary>Повідомити про записане: час від часу дані скидаються на диск.</summary>
    public void Written(int bytes)
    {
        if (!Resumable || (unflushed += bytes) < checkpoint) return;
        unflushed = 0;
        Stream.Flush(flushToDisk: true);
    }

    /// <summary>Записане не можна чи не варто продовжувати.</summary>
    public void Discard() => intact = false;

    /// <summary>Файл готовий: <paramref name="finish"/> доповнює його (дати, потоки), далі він займає місце призначення.</summary>
    /// <param name="replace">Замінити наявний файл. Інакше поява файлу з таким іменем — помилка, а не мовчазна заміна.</param>
    public void Commit(string dst, bool replace, Action<string>? finish = null)
    {
        Stream.Dispose();
        finish?.Invoke(path);
        AtomicWrite.WithoutReadOnly(dst, () => File.Move(path, dst, replace));
        committed = true;
    }

    public void Dispose()
    {
        if (committed) return;
        if (Keep())
        {
            Interlocked.Increment(ref st.KeptPartials);
            return;
        }
        Stream.Dispose();
        AtomicWrite.TryDelete(path);
    }

    bool Keep()
    {
        if (stopped == null || !intact || !st.Control.KeepPartial) return false;
        try
        {
            if (Stream.CanWrite) Stream.Flush(flushToDisk: true);
            Stream.Dispose();
            if (new FileInfo(path).Length < PartialKey.MinSize) return false;
            File.Move(path, stopped, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Недописаний файл на заповненому диску лише заважав би звільнити місце.</summary>
    public static bool IsDiskFull(Exception ex) => ex.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027);
}
