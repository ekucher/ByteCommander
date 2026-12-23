using ByteCommander.Core.Vfs;

namespace ByteCommander.Services;

// Передавання вмісту між локальним диском і серверами: продовження перерваного, повтор після обриву зв’язку.
public sealed partial class FileOperation
{
    /// <summary>Мережа повільна: після збою живлення повторюється небагато.</summary>
    const long RemoteCheckpoint = 16L << 20;

    const int MaxAttempts = 4;

    /// <summary>Пауза перед повтором після обриву; збільшується з кожною спробою.</summary>
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <param name="key">Джерело; розмір -1 — невідомий (посилання).</param>
    /// <param name="replaces">Наявний файл, який дозволено замінити, яким його бачили; null — файл, що з’явився тим часом, лишається, а передавання — помилка.</param>
    /// <param name="have">Скільки байтів уже лежить на сервері у недопереданому файлі.</param>
    void CopyContent(RemoteRun run, Node src, Node target, PartialKey key, VfsEntry? replaces, long have, FileProgress progress)
    {
        if (src.Remote == null)
        {
            Upload(run, () => SharedFile.OpenShared(src.Local, FileOptions.SequentialScan), target, key.ModifiedUtc, progress, replaces,
                partial: key.Usable ? (key, have) : null);
        }
        else if (target.Remote == null)
        {
            using var part = PartialFile.Open(target.Local, key, RemoteCheckpoint, st);
            Download(run, src, part, key, progress);
            part.Commit(target.Local, replace: replaces != null, tmp =>
            {
                if (IsRealDate(key.ModifiedUtc)) File.SetLastWriteTimeUtc(tmp, key.ModifiedUtc);
                if (replaces != null) EnsureUnchanged(run, target.Parent!, replaces);
            });
        }
        else
        {
            // Між серверами (або копія на тому самому): через тимчасовий файл на цьому ПК.
            var relay = Path.Combine(Path.GetTempPath(), $"ByteCommander-{Guid.NewGuid():N}.bctmp");
            try
            {
                using (var part = PartialFile.Open(relay, key with { Source = null }, RemoteCheckpoint, st))
                {
                    progress.Stage(0, 2);
                    Download(run, src, part, key, progress);
                    part.Commit(relay, replace: false);
                }
                progress.Stage(1, 2);
                Upload(run, () => SharedFile.OpenShared(relay, FileOptions.SequentialScan), target, key.ModifiedUtc, progress, replaces);
            }
            finally
            {
                AtomicWrite.TryDelete(relay);
            }
        }
    }

    void Download(RemoteRun run, Node src, PartialFile part, PartialKey key, FileProgress progress)
    {
        var at = src.Remote!;
        progress.Reset(part.Length);
        // resuming — у цій операції зв’язок уже обривався посеред файлу, і передавання продовжується.
        bool resuming = false, changed = false;
        for (int attempt = 1; part.Length == 0 || part.Length != key.Size; attempt++)
        {
            long before = part.Length;
            bool canResume = false;
            var counting = new CountingStream(part.Stream, n =>
            {
                progress.Moved(n);
                part.Written(n);
            }, st.Control, run.Ct);
            try
            {
                // Поки зв’язку не було, файл на сервері могли змінити: далі пішов би вже інший вміст.
                if (resuming && (Stat(run, at) is not { } now || now.Size != key.Size || now.ModifiedUtc != key.ModifiedUtc))
                {
                    changed = true;
                    part.Discard();
                    throw new IOException("файл на сервері змінився під час передавання");
                }
                run.Session.Transfer(at, p =>
                {
                    canResume = p is IResumableDownload;
                    if (part.Length > 0 && p is IResumableDownload resume)
                        return resume.DownloadFromAsync(at.Path, part.Length, counting, run.Ct);
                    if (part.Length > 0) StartOver();
                    return p.DownloadAsync(at.Path, counting, run.Ct);
                }, run.Ct);
                break;
            }
            catch (NotSupportedException) when (before > 0 && part.Length == before)
            {
                StartOver();
            }
            catch (Exception ex) when (ex is IOException or RemoteLostException && !run.Ct.IsCancellationRequested)
            {
                if (counting.LocalFailure is { } local && PartialFile.IsDiskFull(local)) part.Discard();
                resuming |= canResume && part.Length > before;
                if (!resuming || changed || !part.Resumable || counting.LocalFailure != null) throw;
                attempt = BeforeRetry(run, at, attempt, part.Length - before);
                if (attempt >= MaxAttempts) throw;
            }
        }
        if (key.Size >= 0 && part.Length != key.Size)
        {
            part.Discard();
            throw new IOException($"отримано {part.Length} байт із {key.Size} — файл не збережено");
        }

        void StartOver()
        {
            part.Restart();
            progress.Reset(0);
        }
    }

    /// <summary>Чекає перед повтором. Поки передавання просувається, спроби не вичерпуються.</summary>
    int BeforeRetry(RemoteRun run, VfsPath at, int attempt, long moved)
    {
        if (moved >= PartialKey.MinSize) attempt = 1;
        if (attempt >= MaxAttempts) return attempt;
        if (run.Ct.WaitHandle.WaitOne(RetryDelay * attempt)) run.Ct.ThrowIfCancellationRequested();
        run.Session.AllowReconnect(at);
        return attempt;
    }

    /// <summary>Запис на сервер: тимчасовий файл поруч, перевірка розміру, заміна перейменуванням.</summary>
    /// <param name="replaces">Наявний файл, який дозволено замінити; null — замінювати нічого не можна.</param>
    /// <param name="partial">Джерело, для якого можна лишити й продовжити недопередане; null — не можна.</param>
    void Upload(RemoteRun run, Func<Stream> open, Node target, DateTime modified, FileProgress progress, VfsEntry? replaces,
        (PartialKey Key, long Have)? partial = null)
    {
        var at = target.Remote!;
        var name = partial?.Key.NameFor(at.Name, PartialKey.Extension) ?? AtomicWrite.TempNameFor(at.Name);
        var tmp = target.Parent!.Child(name).Remote!;
        bool renaming = false, keep = false;
        try
        {
            long sent = Send(run, open, tmp, partial, progress, ref keep);
            var stat = run.Session.Read(tmp, p => p.StatAsync(tmp.Path, run.Ct), run.Ct);
            if (stat == null || stat.Size != sent)
            {
                keep = false;
                throw new IOException($"{target.Display}: на сервері {stat?.Size ?? 0} байт із {sent} — файл не замінено");
            }
            if (IsRealDate(modified)) SetRemoteTime(run, tmp, modified);
            run.Ct.ThrowIfCancellationRequested();
            if (replaces != null) EnsureUnchanged(run, target.Parent!, replaces);
            renaming = true;
            run.Session.Run(at, p => p.RenameAsync(tmp.Path, at.Path, replaces != null, run.Ct), run.Ct);
        }
        catch
        {
            CleanUp(run, tmp, at, renaming, keep && st.Control.KeepPartial);
            throw;
        }
    }

    /// <param name="keep">Стає true, якщо недопередане на сервері можна буде продовжити.</param>
    long Send(RemoteRun run, Func<Stream> open, VfsPath tmp, (PartialKey Key, long Have)? partial, FileProgress progress, ref bool keep)
    {
        long offset = partial?.Have ?? 0;
        // Збій чи скасування ще до з’єднання не повинні знищити накопичене раніше.
        keep = offset > 0;
        bool resuming = false;
        for (int attempt = 1; ; attempt++)
        {
            using var input = open();
            // Джерело змінилося після переліку: на сервері початок іншого вмісту, і продовжувати його не можна.
            if (partial is { } listed && !IsUnchanged(input, listed.Key)) (partial, keep) = (null, false);
            bool canResume = false;
            var counting = new CountingStream(input, progress.Moved, st.Control, run.Ct);
            try
            {
                if (resuming) offset = Stat(run, tmp)?.Size ?? 0;
                if (partial == null || offset > input.Length) offset = 0;
                run.Session.Transfer(tmp, p =>
                {
                    canResume = partial != null && p is IResumableUpload;
                    if (offset > 0 && p is IResumableUpload resume)
                    {
                        progress.Reset(offset);
                        // Навіть коли розмір повний: чи дописано кінець, знає лише провайдер.
                        return resume.AppendAsync(counting, tmp.Path, offset, run.Ct);
                    }
                    progress.Reset(0);
                    return p.UploadAsync(counting, tmp.Path, run.Ct);
                }, run.Ct);
                keep = canResume;
                return input.Length;
            }
            catch (Exception ex)
            {
                keep |= canResume;
                resuming |= canResume && counting.Counted > 0;
                if (ex is not (IOException or RemoteLostException) || run.Ct.IsCancellationRequested
                    || !resuming || partial == null || counting.LocalFailure != null) throw;
                attempt = BeforeRetry(run, tmp, attempt, counting.Counted);
                if (attempt >= MaxAttempts) throw;
            }
        }
    }

    static bool IsUnchanged(Stream input, PartialKey key) =>
        input.Length == key.Size && (input is not FileStream file || File.GetLastWriteTimeUtc(file.SafeFileHandle) == key.ModifiedUtc);

    void CleanUp(RemoteRun run, VfsPath tmp, VfsPath target, bool renaming, bool keep)
    {
        try
        {
            if (run.Session.Read(tmp, p => p.StatAsync(tmp.Path, CancellationToken.None), CancellationToken.None) is not { } left) return;
            if (!renaming && keep && left.Size >= PartialKey.MinSize)
            {
                Interlocked.Increment(ref st.KeptPartials);
                return;
            }
            // Сервер без атомарної заміни міг уже видалити старий файл: тоді тимчасовий — єдина копія.
            if (renaming && run.Session.Read(target,
                    p => p.StatAsync(target.Path, CancellationToken.None), CancellationToken.None) == null)
            {
                Errors.Add($"{target}: заміна не вдалася, новий вміст залишено у файлі {tmp}");
                return;
            }
            run.Session.Run(tmp, p => p.DeleteFileAsync(tmp.Path, CancellationToken.None), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Сервер недоступний, але недопередане там лежить: це не сміття, а початок для наступної спроби.
            if (keep && !renaming) Interlocked.Increment(ref st.KeptPartials);
            else Errors.Add($"{tmp}: тимчасовий файл не прибрано ({ex.Message})");
        }
    }
}
