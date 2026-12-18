using System.Security.Cryptography;
using System.Text;
using ByteCommander.Core.Operations;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Services;

/// <summary>Підсумок перевірки одного файлу; <see cref="Problem"/> = null — сума збігається.</summary>
public sealed record ChecksumResult(string File, string? Problem, bool OnServer = false);

public sealed partial class FileOperation
{
    public const string ServerHashPhase = "Обчислення на сервері…";
    const int MaxChecksumFile = 1024 * 1024;

    /// <summary>
    /// Звіряє файли з їх контрольними сумами. Файл на сервері читається потоком і на диск не записується.
    /// </summary>
    /// <param name="checksumFiles">Повні локальні чи віддалені шляхи файлів сум.</param>
    public IReadOnlyList<ChecksumResult> VerifyChecksums(ConnectionManager connections, IReadOnlyList<string> checksumFiles,
        CancellationToken ct)
    {
        using var session = new RemoteSession(connections);
        var results = new List<ChecksumResult>();
        var work = new List<(string Path, string Name, ChecksumEntry Entry, long Size)>();
        st.Phase = "Підготовка…";
        foreach (var list in checksumFiles)
        {
            ct.ThrowIfCancellationRequested();
            var name = FileNameOf(list);
            try
            {
                foreach (var entry in ChecksumFile.Parse(name, ReadText(session, list, ct)))
                {
                    var path = Beside(list, entry.File);
                    if (SizeOf(session, path, ct) is { } size) work.Add((path, entry.File, entry, size));
                    else results.Add(new ChecksumResult(entry.File, "файлу немає"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                results.Add(new ChecksumResult(name, ex.Message));
            }
        }

        st.Phase = "Перевірка контрольних сум";
        st.TotalFiles = work.Count;
        st.TotalBytes = work.Sum(w => w.Size);
        foreach (var (path, name, entry, size) in work)
        {
            ct.ThrowIfCancellationRequested();
            st.Current = name;
            try
            {
                var (hex, onServer) = Hash(session, path, size, entry.Algorithm, ct);
                results.Add(new ChecksumResult(name, hex == entry.Hex ? null : "сума НЕ збігається", onServer));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add(new ChecksumResult(name, ex.Message));
            }
            Interlocked.Increment(ref st.DoneFiles);
        }
        return results;
    }

    /// <summary>
    /// Для кожного файлу пише поруч «ім’я.алгоритм» у форматі sha512sum. Наявний файл сум без
    /// <paramref name="replace"/> не чіпається й повертається в <c>Existing</c>.
    /// </summary>
    public (IReadOnlyList<ChecksumResult> Results, IReadOnlyList<string> Existing) CreateChecksums(ConnectionManager connections,
        IReadOnlyList<string> files, HashAlgorithmName algorithm, bool replace, CancellationToken ct)
    {
        using var session = new RemoteSession(connections);
        var results = new List<ChecksumResult>();
        var existing = new List<string>();
        var work = new List<(string Path, string Target, long Size)>();
        st.Phase = "Підготовка…";
        foreach (var path in files)
        {
            ct.ThrowIfCancellationRequested();
            var target = path + ChecksumFile.Extension(algorithm);
            try
            {
                if (SizeOf(session, path, ct) is not { } size) results.Add(new ChecksumResult(FileNameOf(path), "файлу немає"));
                else if (!replace && SizeOf(session, target, ct) != null) existing.Add(path);
                else work.Add((path, target, size));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add(new ChecksumResult(FileNameOf(path), ex.Message));
            }
        }

        st.Phase = "Обчислення контрольних сум";
        st.TotalFiles = work.Count;
        st.TotalBytes = work.Sum(w => w.Size);
        foreach (var (path, target, size) in work)
        {
            ct.ThrowIfCancellationRequested();
            var name = FileNameOf(path);
            st.Current = name;
            try
            {
                var (hex, onServer) = Hash(session, path, size, algorithm, ct);
                Write(session, target, ChecksumFile.Format(hex, name), ct);
                results.Add(new ChecksumResult(name, null, onServer));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add(new ChecksumResult(name, ex.Message));
            }
            Interlocked.Increment(ref st.DoneFiles);
        }
        return (results, existing);
    }

    /// <summary>Файл на SFTP спершу пробує порахувати сам сервер; не вміє — файл читається сюди.</summary>
    (string Hex, bool OnServer) Hash(RemoteSession session, string path, long size, HashAlgorithmName algorithm, CancellationToken ct)
    {
        if (VfsPath.IsRemote(path))
        {
            var at = VfsPath.Parse(path);
            string? remote = null;
            st.Phase = ServerHashPhase;
            session.Transfer(at, async p =>
            {
                if (p is IRemoteHasher hasher) remote = await hasher.HashAsync(at.Path, algorithm, ct).ConfigureAwait(false);
            }, ct);
            if (remote != null)
            {
                Interlocked.Add(ref st.DoneBytes, size);
                return (remote, true);
            }
            st.Phase = "Читання з сервера…";
        }
        using var hash = IncrementalHash.CreateHash(algorithm);
        Read(session, path, new HashStream(hash, n => Interlocked.Add(ref st.DoneBytes, n), ct), ct);
        return (Convert.ToHexString(hash.GetHashAndReset()), false);
    }

    static void Write(RemoteSession session, string path, string text, CancellationToken ct)
    {
        if (!VfsPath.IsRemote(path))
        {
            AtomicWrite.WriteViaTemp(path, tmp => File.WriteAllText(tmp, text));
            return;
        }
        var at = VfsPath.Parse(path);
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(text));
        session.Transfer(at, p => p.UploadAsync(source, at.Path, ct), ct);
    }

    static string FileNameOf(string path) =>
        VfsPath.IsRemote(path) ? VfsPath.Parse(path).Name : Path.GetFileName(path);

    static string Beside(string list, string relative)
    {
        if (!VfsPath.IsRemote(list)) return Path.Combine(Path.GetDirectoryName(list)!, relative.Replace('/', '\\'));
        var text = list[..(list.LastIndexOf('/') + 1)];
        return text + relative;
    }

    static long? SizeOf(RemoteSession session, string path, CancellationToken ct)
    {
        if (!VfsPath.IsRemote(path)) return File.Exists(path) ? new FileInfo(path).Length : null;
        var at = VfsPath.Parse(path);
        var entry = session.Read(at, p => p.StatAsync(at.Path, ct), ct);
        return entry is { IsDirectory: false } ? entry.Size : null;
    }

    static void Read(RemoteSession session, string path, Stream destination, CancellationToken ct)
    {
        if (VfsPath.IsRemote(path))
        {
            var at = VfsPath.Parse(path);
            session.Transfer(at, p => p.DownloadAsync(at.Path, destination, ct), ct);
            return;
        }
        using var source = SharedFile.OpenShared(path, FileOptions.SequentialScan);
        source.CopyTo(destination, 1 << 20);
    }

    static string ReadText(RemoteSession session, string path, CancellationToken ct)
    {
        if (SizeOf(session, path, ct) is not { } size) throw new FileNotFoundException("файлу немає");
        if (size > MaxChecksumFile) throw new FormatException("завеликий для файлу контрольних сум");
        using var buffer = new MemoryStream();
        Read(session, path, buffer, ct);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Приймач, що лише рахує суму.</summary>
    sealed class HashStream(IncrementalHash hash, Action<int> count, CancellationToken ct) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int length)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer, offset, length);
            count(length);
        }
    }
}
