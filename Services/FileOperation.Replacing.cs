using ByteCommander.Core.Vfs;

namespace ByteCommander.Services;

// Захист наявного файлу: передавання може тривати годинами, а дозвіл замінити стосувався того, що було на початку.
public sealed partial class FileOperation
{
    /// <summary>Файл призначення, яким він є зараз; null — такого немає.</summary>
    static VfsEntry? SeenFile(string path) => File.Exists(path) ? ToEntry(new FileInfo(path)) : null;

    /// <summary>Викликається впритул перед заміною. Зниклий файл не заважає: втрачати вже нічого.</summary>
    /// <param name="seen">Яким файл був, коли вирішувалося, чи його замінити; null — його не було.</param>
    static void EnsureUnchanged(string display, VfsEntry? seen, VfsEntry? now)
    {
        if (now == null) return;
        if (seen == null) throw new IOException($"{display}: файл з таким ім’ям з’явився під час операції — не замінено");
        if ((now.IsDirectory, now.Size, now.ModifiedUtc) != (seen.IsDirectory, seen.Size, seen.ModifiedUtc))
            throw new IOException($"{display}: файл змінився під час операції — не замінено");
    }

    static void EnsureUnchanged(string path, VfsEntry? seen) => EnsureUnchanged(path, seen, SeenFile(path));

    /// <summary>Те саме для каталогу <paramref name="dir"/>, який може бути й на сервері; ім’я береться з <paramref name="seen"/>.</summary>
    static void EnsureUnchanged(RemoteRun run, Node dir, VfsEntry seen)
    {
        var target = dir.Child(seen.Name);
        EnsureUnchanged(target.Display, seen, EntryAt(run, target));
    }

    /// <summary>
    /// Наявний файл, з яким звіряти перед заміною. Про записане цією ж операцією перелік знає лише властивості
    /// джерела, тож його стан читається наново.
    /// </summary>
    static VfsEntry? ToReplace(RemoteRun run, Node dir, VfsEntry existing)
    {
        var target = dir.Child(existing.Name);
        return run.Written.ContainsKey(Key(target)) ? EntryAt(run, target) is { } now ? now with { Name = existing.Name } : null : existing;
    }

    static VfsEntry? EntryAt(RemoteRun run, Node node) => node.Remote is { } at ? Stat(run, at) : LocalEntry(node);
}
