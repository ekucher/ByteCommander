using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ByteCommander.Core.Vfs;
using ByteCommander.Core.Vfs.Local;

namespace ByteCommander.Core.Tests;

/// <summary>Тимчасовий каталог, у якому можливі будь-які імена, дозволені NTFS.</summary>
sealed class LocalTemp : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "bc-local-" + Guid.NewGuid().ToString("N"));

    public LocalTemp() => Directory.CreateDirectory(Root);

    /// <summary>Шлях для підготовки тесту: створити «a.» чи «nul» звичайним шляхом Windows не дає.</summary>
    public static string Raw(string path) => OperatingSystem.IsWindows() ? @"\\?\" + path.Replace('/', '\\') : path;

    public string At(string name) => Root + Path.DirectorySeparatorChar + name;

    public string File(string name, string text = "")
    {
        System.IO.File.WriteAllText(Raw(At(name)), text);
        return At(name);
    }

    public string Folder(string name)
    {
        Directory.CreateDirectory(Raw(At(name)));
        return At(name);
    }

    /// <summary>Посилання на каталог, для якого у Windows не потрібні права.</summary>
    public static void LinkDirectory(string target, string link)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link.Replace('/', '\\')}\" \"{target.Replace('/', '\\')}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    public void Dispose()
    {
        // Junction .NET рекурсивно видаляє як точку монтування тому, а на це потрібні права.
        foreach (var link in new DirectoryInfo(Raw(Root)).EnumerateDirectories().Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint)).ToList())
            link.Delete();
        Directory.Delete(Raw(Root), recursive: true);
    }
}

[VfsLocalLinks]
public sealed class LocalFileContractTests : VfsReaderContract
{
    private protected override Task<VfsSandbox> OpenAsync()
    {
        var temp = new LocalTemp();
        return Task.FromResult(new VfsSandbox(new LocalFileProvider(), temp.Root)
        {
            StoreRoot = Path.GetPathRoot(temp.Root)!,
            Write = (path, data) => File.WriteAllBytesAsync(path, data),
            MakeDirectory = path =>
            {
                Directory.CreateDirectory(path);
                return Task.CompletedTask;
            },
            Link = (target, link) =>
            {
                if (Directory.Exists(target)) LocalTemp.LinkDirectory(target, link);
                else File.CreateSymbolicLink(link, target);
                return Task.CompletedTask;
            },
            Cleanup = () =>
            {
                temp.Dispose();
                return ValueTask.CompletedTask;
            },
        });
    }
}

/// <summary>Поведінка локального джерела, однакова в усіх системах.</summary>
public sealed class LocalFileProviderTests : IDisposable
{
    static CancellationToken None => CancellationToken.None;

    readonly LocalTemp temp = new();
    readonly LocalFileProvider provider = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public async Task Time_is_exact_and_the_same_in_listing_and_details()
    {
        var path = temp.File("f");
        var time = new DateTime(2020, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234567);
        File.SetLastWriteTimeUtc(path, time);
        var listed = Assert.Single(await provider.ListAsync(temp.Root, None));
        Assert.Equal((time, DateTimeKind.Utc), (listed.ModifiedUtc, listed.ModifiedUtc.Kind));
        Assert.Equal(listed, await provider.StatAsync(path, None));
    }

    /// <summary>Записати нульовий час .NET не дає, тож перевіряється саме правило.</summary>
    [Fact]
    public void Zero_file_time_is_unknown()
    {
        var zero = new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(default, LocalFileProvider.KnownTime(zero));
        Assert.Equal(zero.AddTicks(1), LocalFileProvider.KnownTime(zero.AddTicks(1)));
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("")]
    public Task Path_must_be_full(string path) =>
        Assert.ThrowsAsync<ArgumentException>(() => provider.StatAsync(path, None));

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    public Task Dot_segments_are_refused_not_expanded(string segment) =>
        Assert.ThrowsAsync<ArgumentException>(() => provider.ListAsync(temp.Root + "/" + segment + "/x", None));

    [Fact]
    public async Task Missing_and_unreadable_are_told_apart()
    {
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => provider.ListAsync(temp.At("нема"), None));
        await Assert.ThrowsAsync<FileNotFoundException>(() => provider.DownloadAsync(temp.At("нема"), new MemoryStream(), None));
        await Assert.ThrowsAsync<FileNotFoundException>(() => LocalFileProvider.OpenReadAsync(temp.At("нема"), None));
    }

    [Fact]
    public async Task Open_file_is_read_on_demand()
    {
        var path = temp.File("f", "початок і решта");
        var start = new byte[14];
        await using (var file = await LocalFileProvider.OpenReadAsync(path, None))
        {
            await file.ReadExactlyAsync(start);
            Assert.Equal("початок", System.Text.Encoding.UTF8.GetString(start));
            file.Position = 0; // друге читання в іншому кодуванні не потребує нового відкриття
            await file.ReadExactlyAsync(start);
        }
        Assert.Equal("початок", System.Text.Encoding.UTF8.GetString(start));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LocalFileProvider.OpenReadAsync(path, new CancellationToken(true)));
    }

    [Fact]
    public async Task Listing_a_file_is_an_error() =>
        await Assert.ThrowsAnyAsync<IOException>(() => provider.ListAsync(temp.File("f"), None));

    [Fact]
    public async Task Reading_a_directory_is_access_denied() =>
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.DownloadAsync(temp.Root, new MemoryStream(), None));

    /// <summary>Потік призначення, що викликає <paramref name="onWrite"/> замість запису.</summary>
    sealed class Probe(Action onWrite) : MemoryStream
    {
        public int Writes { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes++;
            onWrite();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task Cancellation_in_the_middle_stops_reading()
    {
        File.WriteAllBytes(temp.At("f"), new byte[4 * 1024 * 1024]);
        using var cts = new CancellationTokenSource();
        var probe = new Probe(cts.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.DownloadAsync(temp.At("f"), probe, cts.Token));
        Assert.Equal(1, probe.Writes);
    }

    /// <summary>Пошук за вмістом припиняє читання після першого збігу саме так.</summary>
    [Fact]
    public async Task Error_of_the_destination_reaches_the_caller_unchanged()
    {
        var stop = new InvalidOperationException("досить");
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.DownloadAsync(temp.File("f", "1"), new Probe(() => throw stop), None));
        Assert.Same(stop, thrown);
        File.Delete(temp.At("f")); // файл уже закрито
    }

    /// <summary>Копіювання питає CanWrite одразу після відкриття файлу, ще до першого очікування.</summary>
    sealed class OpenedOn : MemoryStream
    {
        public bool? Pool { get; private set; }

        public override bool CanWrite
        {
            get
            {
                Pool ??= Thread.CurrentThread.IsThreadPoolThread;
                return true;
            }
        }
    }

    [Fact]
    public async Task File_is_opened_outside_the_calling_thread()
    {
        var path = temp.File("f", "1");
        var opened = new OpenedOn();
        var done = new TaskCompletionSource();
        new Thread(() => provider.DownloadAsync(path, opened, None).ContinueWith(_ => done.SetResult(), TaskScheduler.Default)).Start();
        await done.Task;
        Assert.True(opened.Pool);
    }
}

/// <summary>Тест лише для Windows; на Linux позначається пропущеним.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Лише для Windows.";
    }
}

/// <summary>
/// Потрібна адміністративна шара тимчасового диска на цьому ж комп’ютері («\\localhost\C$»): справжній UNC-шлях без мережі.
/// Без прав адміністратора чи служби спільного доступу тест пропускається.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LocalShareFactAttribute : FactAttribute
{
    public static string Share { get; } = @"\\localhost\" + Path.GetPathRoot(Path.GetTempPath())!.TrimEnd('\\').Replace(':', '$');

    static readonly bool Available = OperatingSystem.IsWindows() && Directory.Exists(Share);

    public LocalShareFactAttribute()
    {
        if (!Available) Skip = $"Шара «{Share}» недоступна.";
    }
}

/// <summary>Особливості файлової системи Windows. Прав адміністратора й певної літери диска не потребують.</summary>
[Trait("os", "windows")]
[SupportedOSPlatform("windows")]
public sealed class LocalFileProviderWindowsTests : IDisposable
{
    static CancellationToken None => CancellationToken.None;

    readonly LocalTemp temp = new();
    readonly LocalFileProvider provider = new();

    public void Dispose() => temp.Dispose();

    async Task<VfsEntry> Listed(string name) => Assert.Single(await provider.ListAsync(temp.Root, None), e => e.Name == name);

    async Task<string> Text(string path)
    {
        var result = new MemoryStream();
        await provider.DownloadAsync(path, result, None);
        return System.Text.Encoding.UTF8.GetString(result.ToArray());
    }

    [WindowsFact]
    public async Task Windows_attributes_are_kept()
    {
        const FileAttributes Set = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.ReadOnly;
        var path = temp.File("f", "12");
        File.SetAttributes(path, Set);
        try
        {
            var listed = await Listed("f");
            Assert.Equal(Set, listed.Attributes & Set);
            Assert.Equal(listed, await provider.StatAsync(path, None));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
        temp.Folder("d");
        Assert.True((await Listed("d")).Attributes.HasFlag(FileAttributes.Directory));
    }

    [WindowsFact]
    public async Task Names_ending_with_dot_or_space_are_not_confused_with_neighbours()
    {
        foreach (var name in new[] { "a", "a.", "a " }) temp.File(name, "файл «" + name + "»");
        foreach (var name in new[] { "d", "d.", "d " })
        {
            temp.Folder(name);
            temp.File(name + @"\in " + name.Length + name[^1], name);
        }
        Assert.Equal(["a", "a ", "a.", "d", "d ", "d."], (await provider.ListAsync(temp.Root, None)).Select(e => e.Name).Order(StringComparer.Ordinal));
        foreach (var name in new[] { "a", "a.", "a " })
        {
            Assert.Equal("файл «" + name + "»", await Text(temp.At(name)));
            Assert.Equal(name, (await provider.StatAsync(temp.At(name), None))!.Name);
        }
        foreach (var name in new[] { "d", "d.", "d " })
        {
            var inner = Assert.Single(await provider.ListAsync(temp.At(name), None));
            Assert.Equal(name, await Text(temp.At(name) + @"\" + inner.Name));
        }
        Assert.Null(await provider.StatAsync(temp.At("a..."), None));
    }

    [WindowsFact]
    public async Task Device_names_are_ordinary_files()
    {
        temp.File("nul", "не пристрій");
        Assert.Equal("не пристрій", await Text(temp.At("nul")));
        Assert.Equal("nul", (await Listed("nul")).Name);
        Assert.Null(await provider.StatAsync(temp.At("con"), None));
    }

    [WindowsFact]
    public async Task Path_may_be_long_prefixed_or_with_any_separators()
    {
        var part = new string('д', 100);
        var folder = part + @"\" + part + @"\" + part;
        temp.Folder(folder);
        var path = temp.File(folder + @"\f", "глибоко");
        Assert.True(path.Length > 300);
        foreach (var form in new[] { path, @"\\?\" + path, path.Replace('\\', '/'), path.Replace(@"\", @"\\") })
        {
            Assert.Equal("глибоко", await Text(form));
            Assert.Equal("f", (await provider.StatAsync(form, None))!.Name);
        }
        Assert.Equal("f", Assert.Single(await provider.ListAsync(Path.GetDirectoryName(path)! + @"\", None)).Name);
    }

    /// <summary>Лише рядки: до мережі тест не звертається.</summary>
    [WindowsFact]
    public void Path_forms_lead_to_the_same_exact_path()
    {
        foreach (var form in new[] { @"\\srv\share\d.\\f ", "//srv/share/d./f /", @"\\?\UNC\srv\share\d.\f ", @"\\?\unc\srv\share\d.\f " })
            Assert.Equal(@"\\?\UNC\srv\share\d.\f ", LocalFileProvider.Exact(form));
        foreach (var form in new[] { @"Q:\", @"\\?\Q:\", @"\\?\Q:" })
            Assert.Equal(@"\\?\Q:\", LocalFileProvider.Exact(form));
        Assert.Equal(@"\\?\Volume{1}\a", LocalFileProvider.Exact(@"\\?\Volume{1}\a"));
        foreach (var form in new[] { "Q:", "Q:a", @"\a", @"\\.\pipe\a" })
            Assert.Throws<ArgumentException>(() => LocalFileProvider.Exact(form));
    }

    [WindowsFact]
    public async Task Drive_root_is_readable()
    {
        var root = Path.GetPathRoot(temp.Root)!;
        foreach (var form in new[] { root, @"\\?\" + root, @"\\?\" + root.TrimEnd('\\') })
        {
            Assert.NotEmpty(await provider.ListAsync(form, None));
            Assert.Equal(("", true), await Kind(form));
        }

        async Task<(string, bool)> Kind(string path) => (await provider.StatAsync(path, None)) is { } e ? (e.Name, e.IsDirectory) : default;
    }

    [LocalShareFact]
    public async Task Share_root_and_its_folders_are_readable()
    {
        var share = LocalShareFactAttribute.Share;
        var expected = (await provider.ListAsync(Path.GetPathRoot(temp.Root)!, None)).Select(e => e.Name).ToHashSet();
        foreach (var form in new[] { share, share + @"\", @"\\?\UNC" + share[1..] })
        {
            // Корінь диска може змінитися між двома переліками, тож порівнюється не весь склад.
            Assert.True((await provider.ListAsync(form, None)).Count(e => expected.Contains(e.Name)) > expected.Count / 2, form);
            Assert.True((await provider.StatAsync(form, None))!.IsDirectory);
        }

        temp.File("a.", "за мережевим шляхом");
        var folder = Path.Join(share, temp.Root[Path.GetPathRoot(temp.Root)!.Length..]);
        foreach (var form in new[] { folder, folder + @"\" })
            Assert.Equal("a.", Assert.Single(await provider.ListAsync(form, None)).Name);
        Assert.Equal("за мережевим шляхом", await Text(Path.Join(folder, "a.")));
    }

    [WindowsFact]
    public async Task Names_impossible_in_Windows_do_not_exist()
    {
        var path = temp.File("f", "1");
        File.WriteAllText(path + ":потік", "прихований");
        foreach (var name in new[] { "f:потік", "f?", "*", "a|b" })
        {
            Assert.Null(await provider.StatAsync(temp.At(name), None));
            await Assert.ThrowsAnyAsync<IOException>(() => Text(temp.At(name)));
        }
    }

    [WindowsFact]
    public async Task Junction_is_a_link_and_a_directory_even_when_broken()
    {
        var target = temp.Folder("target");
        temp.File(@"target\f", "1");
        LocalTemp.LinkDirectory(target, temp.At("junction"));
        foreach (bool broken in new[] { false, true })
        {
            if (broken) Directory.Delete(target, true);
            var listed = await Listed("junction");
            Assert.Equal((true, true), (listed.IsLink, listed.IsDirectory));
            Assert.True(listed.Attributes.HasFlag(FileAttributes.ReparsePoint));
            Assert.Equal(listed, await provider.StatAsync(temp.At("junction"), None));
            if (broken) await Assert.ThrowsAnyAsync<IOException>(() => provider.ListAsync(temp.At("junction"), None));
            else Assert.Equal("f", Assert.Single(await provider.ListAsync(temp.At("junction"), None)).Name);
        }
    }

    /// <summary>Сокет — точка повторного аналізу, яку можна створити без прав; так само позначені хмарні й стиснені файли.</summary>
    [WindowsFact]
    public async Task Other_reparse_points_are_not_links()
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(temp.At("s")));
        var listed = await Listed("s");
        Assert.True(listed.Attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal((false, false), (listed.IsLink, listed.IsDirectory));
    }

    [WindowsFact]
    public async Task No_access_is_reported_and_does_not_hide_the_entry()
    {
        var folder = new DirectoryInfo(temp.Folder("closed"));
        var file = new FileInfo(temp.File("secret", "1"));
        using var identity = WindowsIdentity.GetCurrent();
        var deny = new FileSystemAccessRule(identity.User!, FileSystemRights.ReadData, AccessControlType.Deny);
        var folderAccess = folder.GetAccessControl();
        folderAccess.AddAccessRule(deny);
        folder.SetAccessControl(folderAccess);
        var fileAccess = file.GetAccessControl();
        fileAccess.AddAccessRule(deny);
        file.SetAccessControl(fileAccess);
        try
        {
            Assert.Equal(["closed", "secret"], (await provider.ListAsync(temp.Root, None)).Select(e => e.Name).Order(StringComparer.Ordinal));
            Assert.True((await provider.StatAsync(folder.FullName, None))!.IsDirectory);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.ListAsync(folder.FullName, None));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Text(file.FullName));
        }
        finally
        {
            folderAccess.RemoveAccessRule(deny);
            folder.SetAccessControl(folderAccess);
            fileAccess.RemoveAccessRule(deny);
            file.SetAccessControl(fileAccess);
        }
    }

    [WindowsFact]
    public async Task File_open_for_writing_is_readable_and_exclusively_locked_is_not()
    {
        var path = temp.At("log");
        using (var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete))
        {
            writer.Write("рядок"u8);
            writer.Flush();
            Assert.Equal("рядок", await Text(path));
        }
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAnyAsync<IOException>(() => Text(path));
    }

    /// <summary>Поки файл читається, інша програма може його дописати й видалити.</summary>
    [WindowsFact]
    public async Task Reading_does_not_block_other_programs()
    {
        var path = temp.File("f", "1");
        await provider.DownloadAsync(path, new Hook(() =>
        {
            using (new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { }
            File.Delete(path);
        }), None);
        Assert.False(File.Exists(path));
    }

    // ----- Де читається диск -----

    [Fact]
    public async Task Outside_the_pool_the_disk_is_read_in_the_pool()
    {
        var read = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var caller = new Thread(() => _ = LocalFileProvider.InBackground(() => read.TrySetResult(Thread.CurrentThread.IsThreadPoolThread), None));
        caller.Start();
        Assert.True(await read.Task.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    /// <summary>Контекст синхронізації означає, що потік комусь належить: чекати на диск у ньому не можна.</summary>
    [Fact]
    public Task Under_a_synchronization_context_the_disk_is_read_elsewhere() => Task.Run(async () =>
    {
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        try
        {
            Assert.Null(await LocalFileProvider.InBackground(() => SynchronizationContext.Current, None).ConfigureAwait(false));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }
    });

    [Fact]
    public Task In_the_pool_the_disk_is_read_in_place() => Task.Run(() =>
    {
        int caller = Environment.CurrentManagedThreadId;
        var read = LocalFileProvider.InBackground(() => Environment.CurrentManagedThreadId, None);
        Assert.True(read.IsCompletedSuccessfully);
        Assert.Equal(caller, read.Result);
    });

    [Fact]
    public Task In_the_pool_errors_and_cancellation_come_through_the_task() => Task.Run(async () =>
    {
        var failed = LocalFileProvider.InBackground<int>(() => throw new IOException("x"), None);
        await Assert.ThrowsAsync<IOException>(() => failed);

        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        bool read = false;
        var canceled = LocalFileProvider.InBackground(() => read = true, stopped.Token);
        Assert.True(canceled.IsCanceled);
        Assert.False(read);
    });

    sealed class Hook(Action onWrite) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            onWrite();
            return ValueTask.CompletedTask;
        }
    }
}
