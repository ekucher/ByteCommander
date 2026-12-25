using ByteCommander.Core.Operations;
using ByteCommander.Core.Vfs;
using static ByteCommander.Platform.Windows.ExactPath;

namespace ByteCommander.Services;

// Передавання вмісту локальних файлів: робочі потоки, продовження перерваного.
public sealed partial class FileOperation
{
    /// <summary>Швидкий диск: часте скидання сповільнило б копіювання.</summary>
    const long LocalCheckpoint = 256L << 20;

    /// <summary>Вирішує (в потоці обходу), куди писати, і передає файл тут або в робочому потоці.</summary>
    void CopyFile(string src, string dst, bool move, TransferPool pool, DirectoryEnd<object?>? parent)
    {
        bool parallel = pool.WaitSlot();
        // Два джерела з одним іменем: другому потрібно побачити вже готовий файл першого.
        if (pool.IsBusy(dst)) pool.Drain();
        st.Current = src;
        var (len, modified) = (0L, default(DateTime));
        try
        {
            var info = new FileInfo(src);
            (len, modified) = (info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Справжню причину повідомить відкриття файлу.
        }

        if (Directory.Exists(dst))
        {
            Errors.Add($"{dst}: вже існує каталог з таким ім’ям");
            SkipProgress(len);
            parent?.Fail();
            return;
        }
        if (File.Exists(dst) && IsUnsafeTarget(src, dst, move))
        {
            SkipProgress(len);
            parent?.Fail();
            return;
        }
        if (!ClaimTarget(src, ref dst, len, out var seen, pool.Drain))
        {
            parent?.Fail();
            return;
        }

        var key = new PartialKey(src, len, modified);
        var target = dst;
        parent?.Add();
        void Job()
        {
            // Окремо: з «?.» аргументи не обчислюються, і без каталогу файл не передався б.
            bool ok = WriteFile(key, target, seen, move, pool.Token);
            parent?.Done(null, ok);
        }

        if (parallel) pool.Start(target, Job);
        else Job();
    }

    /// <summary>Передає один файл; виконується в робочому потоці.</summary>
    /// <param name="seen">Наявний файл, який дозволено замінити; null — його не було.</param>
    bool WriteFile(PartialKey key, string dst, VfsEntry? seen, bool move, CancellationToken ct)
    {
        var src = key.Source!;
        var progress = new FileProgress(st, key.Size);
        try
        {
            if (move && SameVolume(src, dst))
            {
                // MoveFileEx атомарний: при збої наявний файл призначення лишається цілим.
                EnsureUnchanged(dst, seen);
                AtomicWrite.WithoutReadOnly(dst, () => File.Move(src, dst, overwrite: seen != null));
            }
            else
            {
                // Дескриптор нікому не заважає; за ним перед видаленням видно, чи за шляхом досі той самий файл.
                using var original = move ? SharedFile.OpenShared(src) : null;
                // Розмір і дата — з дескриптора тут: перелік був до запиту «замінити?» і міг застаріти (на SMB — і кеш).
                var before = original == null ? default : (original.Length, ModifiedUtc: File.GetLastWriteTimeUtc(original.SafeFileHandle));
                // Ціль посилання питаємо лише в точки повторного аналізу: деякі файлові системи цей запит відхиляють.
                bool link = move && File.GetAttributes(src).HasFlag(FileAttributes.ReparsePoint) && new FileInfo(src).LinkTarget != null;
                var lost = CopyContent(key, dst, seen, progress, ct, out long copied);
                File.SetAttributes(dst, File.GetAttributes(src) & CopyableAttrs);
                if (lost.Count > 0)
                {
                    Errors.Add(LostStreamsError(src, lost, move));
                    progress.Finish();
                    return false;
                }
                if (original != null) DeleteMovedSource(src, before, copied, original, link);
            }
            progress.Finish();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Errors.Add($"{src}: {(File.Exists(src) ? ex.Message : "файл зник або став недоступним під час передавання")}");
            progress.Finish();
            return false;
        }
    }

    /// <summary>
    /// Видаляє переміщене джерело, лише якщо це досі те, що скопійовано. Поки триває перевірка й видалення, дескриптор
    /// без <see cref="FileShare.Write"/> не дає нікому писати у файл; відкритий кимось на запис він не відкриється.
    /// </summary>
    /// <param name="before">Розмір і дата файлу перед копіюванням.</param>
    /// <param name="copied">Скільки байтів є в копії, разом із продовженою частиною.</param>
    /// <param name="original">Файл, відкритий до копіювання.</param>
    /// <param name="link">Символьне посилання: видаляється лише воно, вміст лишається в цілі.</param>
    static void DeleteMovedSource(string src, (long Length, DateTime ModifiedUtc) before, long copied, FileStream original, bool link)
    {
        if (link && new FileInfo(src).LinkTarget != null)
        {
            AtomicWrite.WithoutReadOnly(src, () => File.Delete(src));
            return;
        }
        FileStream guard;
        try
        {
            guard = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
        }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020))
        {
            throw new IOException("файл відкритий на запис іншою програмою — джерело не видалено", ex);
        }
        using (guard)
        {
            // Порівнюємо з джерелом, не з копією; перейменування з новим файлом на місці видає ідентифікатор.
            if (copied != before.Length || guard.Length != before.Length || File.GetLastWriteTimeUtc(guard.SafeFileHandle) != before.ModifiedUtc
                || NativeMethods.IsSameFile(original.SafeFileHandle, src) != true)
                throw new IOException("файл змінився під час передавання — джерело не видалено, перевірте копію");
            AtomicWrite.WithoutReadOnly(src, () => File.Delete(src));
        }
    }

    /// <returns>Іменовані потоки, які не вдалося перенести.</returns>
    List<string> CopyContent(PartialKey key, string dst, VfsEntry? seen, FileProgress progress, CancellationToken ct, out long copied)
    {
        var src = key.Source!;
        var lost = new List<string>();
        using var part = PartialFile.Open(dst, key, LocalCheckpoint, st);
        using (var input = SharedFile.OpenShared(src, FileOptions.SequentialScan))
        {
            // Джерело могло змінитися вже після переліку: наявна частина була б від іншого вмісту.
            if (part.Length > 0 && (input.Length != key.Size || File.GetLastWriteTimeUtc(src) != key.ModifiedUtc)) part.Restart();
            input.Position = part.Length;
            progress.Reset(part.Length);
            try
            {
                Pump(input, part.Stream, ct, moved: n =>
                {
                    progress.Moved(n);
                    part.Written(n);
                });
            }
            catch (IOException ex) when (PartialFile.IsDiskFull(ex))
            {
                part.Discard();
                throw;
            }
            copied = input.Position;
        }
        part.Commit(dst, replace: seen != null, tmp =>
        {
            lost = CopyStreams(src, tmp, ct);
            File.SetCreationTimeUtc(tmp, File.GetCreationTimeUtc(src));
            File.SetLastWriteTimeUtc(tmp, File.GetLastWriteTimeUtc(src));
            EnsureUnchanged(dst, seen);
        });
        return lost;
    }
}
