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
                var lost = CopyContent(key, dst, seen, progress, ct);
                File.SetAttributes(dst, File.GetAttributes(src) & CopyableAttrs);
                if (lost.Count > 0)
                {
                    Errors.Add(LostStreamsError(src, lost, move));
                    progress.Finish();
                    return false;
                }
                if (move) AtomicWrite.WithoutReadOnly(src, () => File.Delete(src));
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
            Errors.Add($"{src}: {ex.Message}");
            progress.Finish();
            return false;
        }
    }

    /// <returns>Іменовані потоки, які не вдалося перенести.</returns>
    List<string> CopyContent(PartialKey key, string dst, VfsEntry? seen, FileProgress progress, CancellationToken ct)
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
