using System.Text;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace ByteCommander.Core.Archives;

/// <summary>Читання архіву через SharpCompress; типи бібліотеки за межі цього файлу не виходять.</summary>
static class ArchiveReading
{
    const int MaxEntries = 200_000;

    public static ArchiveIndex ReadIndex(string archive, string? password, Encoding zipNames)
    {
        if (ArchivePath.IsDiscImage(archive)) return new ArchiveIndex(IsoReading.ReadIndex(archive, MaxEntries));
        var result = new List<(string, ArchiveEntry)>();
        void Add(IEntry e)
        {
            if (result.Count >= MaxEntries) throw new InvalidDataException($"в архіві понад {MaxEntries} записів");
            result.Add((e.Key ?? "", Map(e, e.Key ?? "")));
        }

        try
        {
            if (ArchivePath.IsCompressedTar(archive))
            {
                using var reader = ReaderFactory.OpenReader(archive, Options(archive, password, zipNames));
                while (reader.MoveToNextEntry()) Add(reader.Entry);
            }
            else
            {
                using var a = ArchiveFactory.OpenArchive(archive, Options(archive, password, zipNames));
                foreach (var e in a.Entries) Add(e);
            }
        }
        catch (CryptographicException ex)
        {
            throw new ArchivePasswordException("Потрібен пароль архіву або він неправильний.", ex);
        }
        return new ArchiveIndex(result);
    }

    /// <summary>
    /// Читає за один прохід записи, для яких <paramref name="wanted"/> істинна (важливо для solid-архівів),
    /// і віддає кожен у <paramref name="consume"/>. <paramref name="consume"/> = false — зупинитися.
    /// </summary>
    public static void Read(string archive, string? password, Encoding zipNames,
        Func<ArchiveEntry, bool> wanted, Func<ArchiveEntry, Stream, bool> consume, CancellationToken ct)
    {
        if (ArchivePath.IsDiscImage(archive))
        {
            IsoReading.Read(archive, wanted, consume, ct);
            return;
        }
        bool Visit(IEntry e, Func<Stream> open)
        {
            ct.ThrowIfCancellationRequested();
            if (e.IsDirectory || ArchiveIndex.Normalize(e.Key ?? "") is not { Length: > 0 } path) return true;
            var entry = Map(e, path);
            if (!wanted(entry)) return true;
            using var s = open();
            return consume(entry, s);
        }

        void Drain(IReader reader)
        {
            while (reader.MoveToNextEntry())
                if (!Visit(reader.Entry, reader.OpenEntryStream)) break;
        }

        try
        {
            if (ArchivePath.IsCompressedTar(archive))
            {
                using var reader = ReaderFactory.OpenReader(archive, Options(archive, password, zipNames));
                Drain(reader);
                return;
            }

            using var a = ArchiveFactory.OpenArchive(archive, Options(archive, password, zipNames));
            if (a.Type == ArchiveType.SevenZip || a.IsSolid)
            {
                using var reader = a.ExtractAllEntries();
                Drain(reader);
            }
            else
            {
                foreach (var e in a.Entries)
                    if (!Visit(e, e.OpenEntryStream)) break;
            }
        }
        catch (CryptographicException ex)
        {
            throw new ArchivePasswordException("Потрібен пароль архіву або він неправильний.", ex);
        }
    }

    static ReaderOptions Options(string archive, string? password, Encoding zipNames)
    {
        var options = ReaderOptions.ForFilePath with { Password = password };
        // Кодування задаємо лише для ZIP без прапорця UTF-8: у tar імена зазвичай UTF-8.
        return archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            ? options with { ArchiveEncoding = new ArchiveEncoding { Default = zipNames } }
            : options;
    }

    static ArchiveEntry Map(IEntry e, string path) => new(path, e.IsDirectory, e.IsDirectory ? 0 : e.Size,
        e.LastModifiedTime ?? DateTime.MinValue, e.IsEncrypted, unchecked((uint)e.Crc), !string.IsNullOrEmpty(e.LinkTarget));
}
