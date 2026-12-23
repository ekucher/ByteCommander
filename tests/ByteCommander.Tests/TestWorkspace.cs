using System.Diagnostics;
using System.Text;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>
/// Тимчасовий робочий каталог для тестів + той самий каталог, доступний через інший диск (subst),
/// щоб перевіряти переміщення між томами. Після тестів subst знімається, каталог видаляється.
/// </summary>
public sealed class TestWorkspace : IDisposable
{
    public string Root { get; }
    /// <summary>Корінь <see cref="Root"/>, видимий як окремий том (наприклад "T:\").</summary>
    public string OtherVolumeRoot { get; }

    readonly string driveLetter;

    static readonly object SubstGate = new();

    public TestWorkspace()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Root = Path.Combine(Path.GetTempPath(), "ByteCommander.Tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Root);

        // xUnit запускає тестові класи паралельно: вибір вільної літери і subst мають бути атомарними,
        // інакше два робочі каталоги беруть ту саму літеру і другий subst перекриває перший.
        lock (SubstGate)
        {
            var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
            var free = "TQRSPOVWXUN".FirstOrDefault(c => !used.Contains(c));
            if (free == default) throw new InvalidOperationException("Немає вільної літери диска для subst.");
            driveLetter = free + ":";
            RunSubst($"{driveLetter} \"{Root}\"");
            OtherVolumeRoot = driveLetter + "\\";
            if (!Directory.Exists(OtherVolumeRoot)) throw new InvalidOperationException("subst не спрацював.");
        }
    }

    public string Fresh(string name)
    {
        var d = Path.Combine(Root, name);
        if (Directory.Exists(d)) Directory.Delete(d, true);
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>Записати файл у підкаталог робочого каталогу (підкаталог — зазвичай ім'я тестового класу).</summary>
    public string WriteFile(string group, string name, byte[] bytes)
    {
        var dir = Path.Combine(Root, group);
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    /// <summary>Той самий каталог, але шлях через інший том.</summary>
    public string ViaOtherVolume(string pathUnderRoot) =>
        Path.Combine(OtherVolumeRoot, Path.GetRelativePath(Root, pathUnderRoot));

    public static bool NoTempFiles(string dir) =>
        !Directory.EnumerateFiles(dir, "*.bctmp", SearchOption.AllDirectories).Any();

    public static FileOperation Op(ConflictChoice answer) => new(new ProgressState(), (_, _) => answer);

    /// <summary>
    /// Відкрити файл так, щоб ніхто інший не міг його прочитати. Щойно записаний файл на мить може тримати сторонній
    /// процес (антивірус, індексатор), тому монопольний доступ запитується повторно, доки не вдасться.
    /// </summary>
    public static FileStream LockExclusively(string path)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException) when (deadline.Elapsed < TimeSpan.FromSeconds(10)) { Thread.Sleep(20); }
        }
    }

    public static void CreateJunction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.WaitForExit();
        if (!Directory.Exists(link)) throw new InvalidOperationException("Не вдалося створити junction.");
    }

    public static void CreateHardLink(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /H \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.WaitForExit();
        if (!File.Exists(link)) throw new InvalidOperationException("Не вдалося створити жорстке посилання.");
    }

    static void RunSubst(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("subst.exe", args) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
    }

    /// <summary>
    /// Прибрати посилання, не заходячи в них (ціль може бути на вже від’єднаному диску), і позначку «лише читання»:
    /// один такий файл зриває видалення всього каталогу, а це до 180 МБ на кожен прогін.
    /// </summary>
    static void Unlock(DirectoryInfo folder)
    {
        foreach (var item in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 }).ToList())
        {
            if (item is FileInfo) item.Attributes &= ~FileAttributes.ReadOnly;
            else if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) item.Delete();
            else Unlock((DirectoryInfo)item);
        }
    }

    public void Dispose()
    {
        RunSubst($"{driveLetter} /d");
        try
        {
            // Префікс — для імен на кшталт «a.», на яких звичайний обхід падає.
            var root = @"\\?\" + Root;
            Unlock(new DirectoryInfo(root));
            Directory.Delete(root, true);
        }
        catch
        {
            // тимчасовий каталог — не критично
        }
    }
}

[CollectionDefinition(Name)]
public sealed class WorkspaceCollection : ICollectionFixture<TestWorkspace>
{
    public const string Name = "workspace";
}
