using ByteCommander.Core.Vfs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Копіювання, переміщення й видалення між локальним диском і «серверами» в пам’яті.</summary>
public sealed class RemoteTransferTests : IDisposable
{
    const string A = "sftp://u@a.test", B = "sftp://u@b.test";
    static readonly DateTime Stamp = new(2024, 3, 2, 10, 20, 30, DateTimeKind.Utc);

    readonly string temp = Directory.CreateTempSubdirectory("bc-remote-").FullName;
    readonly Dictionary<string, FakeServer> servers = new() { ["a.test"] = new(), ["b.test"] = new() };
    readonly ConnectionManager connections;
    readonly ProgressState state = new();
    readonly List<(string Source, string Target)> asked = [];
    ConflictChoice answer = ConflictChoice.Cancel;
    FileOperation op;

    public RemoteTransferTests()
    {
        connections = new ConnectionManager(
            (profile, _, _) => servers.TryGetValue(profile.Host, out var s) && !s.Down
                ? Task.FromResult<IFileProvider>(new FakeProvider(s))
                : Task.FromException<IFileProvider>(new IOException("сервер недоступний")),
            new NoSecrets(), new NoInteraction(), []);
        op = NewOperation();
    }

    public void Dispose()
    {
        connections.Dispose();
        Directory.Delete(temp, true);
    }

    FakeServer SA => servers["a.test"];
    FakeServer SB => servers["b.test"];

    FileOperation NewOperation() => new(state, (s, d) => { asked.Add((s, d)); return answer; });

    string Local(string relative) => Path.Combine(temp, relative);

    string WriteLocal(string relative, string text)
    {
        var path = Local(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, Stamp);
        return path;
    }

    void Copy(string source, string dest, bool move = false) => op.TransferRemote(connections, [source], dest, move, default);

    void NoServiceFiles()
    {
        Assert.DoesNotContain(SA.Files.Keys.Concat(SB.Files.Keys), k => k.Contains(".bctmp"));
        Assert.True(TestWorkspace.NoTempFiles(temp));
    }

    [Fact]
    public void Uploads_tree_with_dates_and_progress()
    {
        WriteLocal(@"src\one.txt", "one");
        WriteLocal(@"src\sub\двійка.txt", "two!");
        Directory.CreateDirectory(Local(@"src\empty"));

        Copy(Local("src"), A + "/in/");

        Assert.Empty(op.Errors);
        Assert.Equal("one", SA.Text("/in/src/one.txt"));
        Assert.Equal("two!", SA.Text("/in/src/sub/двійка.txt"));
        Assert.True(SA.Files["/in/src/empty"].Dir);
        Assert.Equal(Stamp, SA.Files["/in/src/one.txt"].Modified);
        Assert.Equal((2, 2, 7L, 7L), (state.TotalFiles, state.DoneFiles, state.TotalBytes, state.DoneBytes));
        NoServiceFiles();
    }

    [Fact]
    public void Downloads_tree_and_moves_it()
    {
        SA.Put("/data/x/a.txt", "aaa");
        SA.Put("/data/x/deep/b.txt", "bb");

        Copy(A + "/data/x", Local("out") + @"\", move: true);

        Assert.Empty(op.Errors);
        Assert.Equal("aaa", File.ReadAllText(Local(@"out\x\a.txt")));
        Assert.Equal("bb", File.ReadAllText(Local(@"out\x\deep\b.txt")));
        Assert.Equal(Stamp, File.GetLastWriteTimeUtc(Local(@"out\x\a.txt")));
        Assert.False(SA.Files.ContainsKey("/data/x"));
        Assert.True(SA.Files.ContainsKey("/data"));
        NoServiceFiles();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Server_file_changed_during_the_transfer_is_not_replaced(bool move)
    {
        var src = WriteLocal("a.txt", "mine");
        SA.Put("/d/a.txt", "old");
        SA.OnChunk = () => SA.Put("/d/a.txt", "theirs!");
        answer = ConflictChoice.Overwrite;

        Copy(src, A + "/d/", move);

        Assert.Contains("змінився під час операції", Assert.Single(op.Errors));
        Assert.Equal("theirs!", SA.Text("/d/a.txt"));
        Assert.True(File.Exists(src));
        NoServiceFiles();
    }

    [Fact]
    public void Local_file_changed_during_the_download_is_not_replaced()
    {
        SA.Put("/a.txt", "mine");
        var dst = WriteLocal(@"d\a.txt", "old");
        SA.OnChunk = () => File.WriteAllText(dst, "new");   // той самий розмір, інша дата
        answer = ConflictChoice.Overwrite;

        Copy(A + "/a.txt", Local("d") + @"\", move: true);

        Assert.Contains("змінився під час операції", Assert.Single(op.Errors));
        Assert.Equal("new", File.ReadAllText(dst));
        Assert.Equal("mine", SA.Text("/a.txt"));
        NoServiceFiles();
    }

    [Fact]
    public void Move_within_a_server_does_not_replace_a_file_changed_since_the_question()
    {
        SA.Put("/a.txt", "mine");
        SA.Put("/d/a.txt", "old");
        op = new(state, (_, _) => { SA.Put("/d/a.txt", "theirs!"); return ConflictChoice.Overwrite; });

        Copy(A + "/a.txt", A + "/d/", move: true);

        Assert.Contains("змінився під час операції", Assert.Single(op.Errors));
        Assert.Equal(("mine", "theirs!"), (SA.Text("/a.txt"), SA.Text("/d/a.txt")));
    }

    [Fact]
    public void Edited_file_does_not_replace_the_one_changed_during_saving()
    {
        SA.Put("/d/a.txt", "old");
        SA.OnChunk = () => SA.Put("/d/a.txt", "theirs!");

        var error = Assert.Throws<IOException>(() => op.UploadReplace(connections, WriteLocal("a.txt", "mine"), A + "/d/a.txt", default));

        Assert.Contains("змінився під час операції", error.Message);
        Assert.Equal("theirs!", SA.Text("/d/a.txt"));
        NoServiceFiles();
    }

    [Fact]
    public void Target_deleted_during_the_transfer_does_not_stop_it()
    {
        SA.Put("/d/a.txt", "old");
        SA.OnChunk = () => SA.Files.Remove("/d/a.txt");
        answer = ConflictChoice.Overwrite;

        Copy(WriteLocal("a.txt", "mine"), A + "/d/");

        Assert.Empty(op.Errors);
        Assert.Equal("mine", SA.Text("/d/a.txt"));
    }

    [Fact]
    public void Single_file_to_missing_local_path_gets_new_name()
    {
        SA.Put("/a.txt", "data");

        Copy(A + "/a.txt", Local(@"view\other.txt"));

        Assert.Empty(op.Errors);
        Assert.Equal("data", File.ReadAllText(Local(@"view\other.txt")));
    }

    [Fact]
    public void Copies_and_moves_between_servers()
    {
        SA.Put("/d/a.txt", "payload");

        Copy(A + "/d", B + "/target/");
        Assert.Equal("payload", SB.Text("/target/d/a.txt"));
        Assert.Equal(Stamp, SB.Files["/target/d/a.txt"].Modified);
        Assert.Equal(7, state.DoneBytes);

        Copy(A + "/d/a.txt", B + "/moved.txt", move: true);
        Assert.Empty(op.Errors);
        Assert.Equal("payload", SB.Text("/moved.txt"));
        Assert.False(SA.Files.ContainsKey("/d/a.txt"));
        NoServiceFiles();
    }

    [Fact]
    public void Move_within_server_renames_without_transfer()
    {
        SA.Put("/d/a.txt", "1");
        SA.Put("/e/d/b.txt", "2");
        SA.Put("/f.txt", "3");
        SA.Fail = (verb, path) => verb == "download" && !path.Contains("BCPROBE");

        op.TransferRemote(connections, [A + "/d", A + "/f.txt"], A + "/e/", true, default);

        Assert.Empty(op.Errors);
        Assert.Equal("1", SA.Text("/e/d/a.txt"));
        Assert.Equal("2", SA.Text("/e/d/b.txt"));
        Assert.Equal("3", SA.Text("/e/f.txt"));
        Assert.False(SA.Files.ContainsKey("/d"));
        Assert.False(SA.Files.ContainsKey("/f.txt"));
    }

    [Theory]
    [InlineData("download")]
    [InlineData("delete")]
    public void Failed_file_keeps_source_and_its_directory(string failing)
    {
        SA.Put("/m/a.txt", "a");
        SA.Put("/m/bad.txt", "bad");
        SA.Put("/m/c.txt", "c");
        SA.Fail = (verb, path) => verb == failing && path.EndsWith("/bad.txt");

        Copy(A + "/m", Local("out") + @"\", move: true);

        Assert.Single(op.Errors);
        Assert.True(SA.Files.ContainsKey("/m/bad.txt"));
        Assert.False(SA.Files.ContainsKey("/m/a.txt"));
        Assert.False(SA.Files.ContainsKey("/m/c.txt"));
        Assert.Equal("c", File.ReadAllText(Local(@"out\m\c.txt")));
        NoServiceFiles();
    }

    [Fact]
    public void Move_keeps_remote_source_rewritten_with_same_size_during_download()
    {
        SA.Put("/m/a.txt", "old");
        SA.OnChunk = () => SA.Files["/m/a.txt"] = new FakeFile(false, "new"u8.ToArray(), Stamp.AddHours(1));

        Copy(A + "/m/a.txt", Local("out") + @"\", move: true);

        Assert.Single(op.Errors);
        Assert.Equal("new", SA.Text("/m/a.txt"));
        NoServiceFiles();
    }

    [Fact]
    public void Truncated_upload_does_not_replace_file_or_delete_source()
    {
        SA.Put("/a.txt", "old");
        var source = WriteLocal("a.txt", "new content");
        SA.Truncate = true;
        answer = ConflictChoice.Overwrite;

        Copy(source, A + "/", move: true);

        Assert.Single(op.Errors);
        Assert.Equal("old", SA.Text("/a.txt"));
        Assert.True(File.Exists(source));
        NoServiceFiles();
    }

    [Fact]
    public void Truncated_download_keeps_existing_local_file()
    {
        SA.Put("/a.txt", "new content");
        SA.Truncate = true;
        WriteLocal("a.txt", "old");
        answer = ConflictChoice.Overwrite;

        Copy(A + "/a.txt", temp, move: true);

        Assert.Single(op.Errors);
        Assert.Equal("old", File.ReadAllText(Local("a.txt")));
        Assert.True(SA.Files.ContainsKey("/a.txt"));
        NoServiceFiles();
    }

    [Fact]
    public void Lost_server_is_not_reported_as_success()
    {
        SA.Put("/m/a.txt", "a");
        SA.Put("/m/b.txt", "b");
        SA.Fail = (verb, path) =>
        {
            if (verb != "download" || !path.EndsWith("/a.txt")) return false;
            SA.Down = SA.Broken = true;
            return true;
        };

        var error = Assert.ThrowsAny<Exception>(() => Copy(A + "/m", Local("out") + @"\", move: true));

        Assert.Contains("a.test", error.Message);
        Assert.True(SA.Files.ContainsKey("/m/a.txt"));
        Assert.True(SA.Files.ContainsKey("/m/b.txt"));
    }

    [Fact]
    public void Dangerous_server_names_stay_inside_destination()
    {
        SA.Put("/x/good.txt", "g");
        SA.Extra["/x"] = ["..", @"..\evil.txt", "NUL", "com1.log", "f:stream", "trail.", "a/b", "q?"];

        Copy(A + "/x", Local(@"deep\out") + @"\", move: true);

        Assert.Equal(["good.txt"], Directory.GetFiles(Local("deep"), "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.Equal(8, op.Errors.Count);
        Assert.True(SA.Files.ContainsKey("/x"));
    }

    [Fact]
    public void Names_differing_only_by_case_do_not_overwrite_each_other_on_disk()
    {
        SA.Put("/x/a.txt", "lower");
        SA.Put("/x/A.txt", "upper");
        answer = ConflictChoice.OverwriteAll;

        Copy(A + "/x", temp + @"\", move: true);

        Assert.Empty(op.Errors);
        Assert.Equal(["lower", "upper"], Directory.GetFiles(Local("x")).Select(File.ReadAllText).Order());
        Assert.False(SA.Files.ContainsKey("/x"));
    }

    [Fact]
    public void Links_inside_tree_are_skipped_but_selected_file_link_is_followed()
    {
        SA.Put("/secret/s.txt", "secret");
        SA.Put("/t/a.txt", "a");
        SA.Link("/t/dirlink", "/secret");
        SA.Link("/t/filelink", "/secret/s.txt");

        Copy(A + "/t", Local("out") + @"\");
        Assert.Equal(2, op.Errors.Count);
        Assert.Equal(["a.txt"], Directory.GetFileSystemEntries(Local(@"out\t")).Select(Path.GetFileName));

        op = NewOperation();
        Copy(A + "/t/filelink", Local("view.txt"));
        Assert.Empty(op.Errors);
        Assert.Equal("secret", File.ReadAllText(Local("view.txt")));

        op = NewOperation();
        Copy(A + "/t/filelink", Local("moved.txt"), move: true);
        Assert.Single(op.Errors);
        Assert.True(SA.Files.ContainsKey("/t/filelink"));
    }

    [Fact]
    public void Delete_removes_links_but_not_their_targets()
    {
        SA.Put("/keep/k.txt", "k");
        SA.Put("/t/sub/a.txt", "a");
        SA.Link("/t/dirlink", "/keep");
        SA.Link("/top", "/keep");

        op.DeleteRemote(connections, [A + "/t", A + "/top"], default);

        Assert.Empty(op.Errors);
        Assert.Equal(["/", "/keep", "/keep/k.txt"], SA.Files.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(ConflictChoice.Skip, "old", null)]
    [InlineData(ConflictChoice.Overwrite, "new", null)]
    [InlineData(ConflictChoice.Rename, "old", "new")]
    public void Remote_conflicts(ConflictChoice choice, string kept, string? renamed)
    {
        SA.Put("/a.txt", "old");
        var source = WriteLocal("a.txt", "new");
        answer = choice;

        Copy(source, A + "/");

        Assert.Single(asked);
        Assert.Equal(kept, SA.Text("/a.txt"));
        Assert.Equal(renamed, SA.Files.ContainsKey("/a (2).txt") ? SA.Text("/a (2).txt") : null);
        NoServiceFiles();
    }

    /// <summary>Знайдене пошуком: однойменні файли з різних каталогів і ім’я, якого серверу не передати.</summary>
    [Theory]
    [InlineData(ConflictChoice.Overwrite, "2")]
    [InlineData(ConflictChoice.Skip, "1")]
    [InlineData(ConflictChoice.Rename, "1", "2")]
    public void Found_files_with_one_name_are_a_conflict_and_an_impossible_name_does_not_stop_them(ConflictChoice choice, params string[] kept)
    {
        SA.Put("/a/x.txt", "1");
        SA.Put("/b/x.txt", "2");

        answer = choice;
        op.TransferRemote(connections, [A + "/a/x.txt", A + "/bad\nname", A + "/b/x.txt"], Local("found") + "\\", false, default);

        Assert.Contains("пропущено", Assert.Single(op.Errors));
        Assert.Equal((A + "/b/x.txt", Local(@"found\x.txt")), Assert.Single(asked));
        Assert.Equal(kept, Directory.GetFiles(Local("found")).Select(File.ReadAllText).Order());
    }

    /// <summary>Те саме в інший бік і для вкладеного: каталоги зливаються, а однойменні файли в них — конфлікт.</summary>
    [Fact]
    public void Files_with_one_name_from_merged_folders_are_a_conflict_on_the_server()
    {
        var first = WriteLocal(@"a\d\x.txt", "1");
        var second = WriteLocal(@"b\d\x.txt", "2");
        WriteLocal(@"b\d\y.txt", "3");
        answer = ConflictChoice.Skip;

        op.TransferRemote(connections, [Path.GetDirectoryName(first)!, Path.GetDirectoryName(second)!], A + "/", false, default);

        Assert.Empty(op.Errors);
        Assert.Equal((second, A + "/d/x.txt"), Assert.Single(asked));
        Assert.Equal(("1", "3"), (SA.Text("/d/x.txt"), SA.Text("/d/y.txt")));
    }

    [Fact]
    public void Case_insensitive_server_asks_before_replacing()
    {
        SA.IgnoreCase = true;
        SA.Put("/A.TXT", "old");
        answer = ConflictChoice.Skip;

        Copy(WriteLocal("a.txt", "new"), A + "/");

        Assert.Single(asked);
        Assert.Equal("old", SA.Text("/A.TXT"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Directory_is_not_copied_into_itself(bool move)
    {
        SA.Put("/d/a.txt", "a");

        Assert.Throws<IOException>(() => Copy(A + "/d", A + "/d/inner/", move));
        Assert.False(SA.Files.ContainsKey("/d/inner"));
    }

    [Fact]
    public void Same_file_through_another_address_is_not_lost()
    {
        servers["alias.test"] = SA;
        SA.Put("/d/a.txt", "only copy");
        answer = ConflictChoice.Overwrite;

        Copy(A + "/d/a.txt", "sftp://u@alias.test/d/", move: true);
        Assert.Single(op.Errors);
        Assert.Equal("only copy", SA.Text("/d/a.txt"));

        op = NewOperation();
        Copy(A + "/d", "sftp://u@alias.test/d/", move: true);
        Assert.NotEmpty(op.Errors);
        Assert.Equal("only copy", SA.Text("/d/a.txt"));
        NoServiceFiles();
    }

    [Fact]
    public void Move_into_the_same_directory_behind_unmarked_link_keeps_source()
    {
        // /home/u/data — той самий каталог, що й /srv/data, але сервер не каже, що це посилання.
        servers["alias.test"] = SA;
        SA.Put("/srv/data/f.txt", "only copy");
        SA.Link("/home/u/data", "/srv/data", marked: false);
        answer = ConflictChoice.OverwriteAll;

        Copy(A + "/srv/data", "sftp://u@alias.test/home/u/", move: true);

        Assert.NotEmpty(op.Errors);
        Assert.Equal("only copy", SA.Text("/srv/data/f.txt"));
        NoServiceFiles();
    }

    [Fact]
    public void Short_name_alias_does_not_replace_file_written_by_the_same_move()
    {
        // На томі з іменами 8.3 «LONGFI~1.TXT» — друге ім’я щойно записаного «longfilename.txt».
        SA.Put("/x/longfilename.txt", "long");
        SA.Put("/x/LONGFI~1.TXT", "short");
        answer = ConflictChoice.OverwriteAll;

        Copy(A + "/x", temp + @"\", move: true);

        Assert.Empty(op.Errors);
        Assert.Equal(["long", "short"], Directory.GetFiles(Local("x")).Select(File.ReadAllText).Order());
        Assert.False(SA.Files.ContainsKey("/x"));
    }

    [Fact]
    public void Long_name_is_not_cut_inside_a_surrogate_pair()
    {
        var name = new string('a', 59) + "😀.txt";
        var source = WriteLocal(name, "emoji");

        Copy(source, A + "/");

        Assert.Empty(op.Errors);
        Assert.Equal("emoji", SA.Text("/" + name));
        NoServiceFiles();
    }

    [Fact]
    public void Copy_onto_itself_makes_a_copy()
    {
        SA.Put("/a.txt", "x");

        Copy(A + "/a.txt", A + "/");

        Assert.Empty(op.Errors);
        Assert.Equal("x", SA.Text("/a - копія.txt"));
    }

    [Theory]
    [InlineData("upload")]
    [InlineData("download")]
    public void Cancel_in_the_middle_of_a_file_leaves_no_partial_result(string direction)
    {
        var big = new string('z', 100_000);
        using var cts = new CancellationTokenSource();
        SA.OnChunk = cts.Cancel;
        string source, dest;
        if (direction == "upload") (source, dest) = (WriteLocal("big.bin", big), A + "/up/");
        else
        {
            SA.Put("/big.bin", big);
            (source, dest) = (A + "/big.bin", Local("down") + @"\");
        }

        Assert.ThrowsAny<OperationCanceledException>(() => op.TransferRemote(connections, [source], dest, true, cts.Token));

        Assert.True(direction == "upload" ? File.Exists(source) : SA.Files.ContainsKey("/big.bin"));
        Assert.False(SA.Files.ContainsKey("/up/big.bin"));
        Assert.False(File.Exists(Local(@"down\big.bin")));
        NoServiceFiles();
    }

    [Fact]
    public void Creates_renames_and_replaces()
    {
        FileOperation.CreateRemoteDirectory(connections, A + "/", "a/b/c", default);
        Assert.True(SA.Files["/a/b/c"].Dir);

        op.CreateRemoteFile(connections, A + "/a", "new.txt", default);
        Assert.Equal("", SA.Text("/a/new.txt"));
        SA.Put("/a/new.txt", "filled");
        op.CreateRemoteFile(connections, A + "/a", "new.txt", default);
        Assert.Equal("filled", SA.Text("/a/new.txt"));

        SA.Put("/a/other.txt", "o");
        Assert.Throws<IOException>(() => FileOperation.RenameRemote(connections, A + "/a/new.txt", "other.txt", default));
        Assert.Throws<IOException>(() => FileOperation.RenameRemote(connections, A + "/a/new.txt", "../x", default));
        FileOperation.RenameRemote(connections, A + "/a/new.txt", "renamed.txt", default);
        Assert.Equal("filled", SA.Text("/a/renamed.txt"));

        op.UploadReplace(connections, WriteLocal("edit.txt", "edited"), A + "/a/renamed.txt", default);
        Assert.Equal("edited", SA.Text("/a/renamed.txt"));
        Assert.Empty(asked);

        SA.Link("/a/link", "/a/other.txt");
        Assert.Throws<IOException>(() => op.UploadReplace(connections, Local("edit.txt"), A + "/a/link", default));
        Assert.Equal("o", SA.Text("/a/other.txt"));
        NoServiceFiles();
    }

    // =====================================================================

    sealed class NoSecrets : IRemoteSecretStore
    {
        public string? Read(string key) => null;
        public void Write(string key, string secret) { }
        public void Delete(string key) { }
    }

    sealed class NoInteraction : IRemoteInteraction
    {
        public SecretAnswer? AskSecret(string prompt, bool retry) => null;
        public bool Trust(string question) => false;
    }

    /// <param name="Unmarked">Посилання, яке сервер у переліку не позначає (bind mount, FTP без ознаки посилань).</param>
    sealed record FakeFile(bool Dir, byte[] Data, DateTime Modified, string? Target = null, bool Unmarked = false);

    sealed class FakeServer
    {
        public readonly Dictionary<string, FakeFile> Files = new(StringComparer.Ordinal) { ["/"] = new(true, [], Stamp) };
        /// <summary>Зайві імена в переліку каталогу — «ворожий» сервер.</summary>
        public readonly Dictionary<string, string[]> Extra = new();
        public Func<string, string, bool> Fail = (_, _) => false;
        public bool Down, Broken, Truncate, IgnoreCase;
        public Action? OnChunk;

        public string Text(string path) => System.Text.Encoding.UTF8.GetString(Files[path].Data);

        public static string ParentOf(string path) => path.LastIndexOf('/') is var i && i > 0 ? path[..i] : "/";

        void Parents(string path)
        {
            if (path == "/") return;
            var parent = ParentOf(path);
            Parents(parent);
            Files.TryAdd(parent, new FakeFile(true, [], Stamp));
        }

        public void Put(string path, string text)
        {
            Parents(path);
            Files[path] = new FakeFile(false, System.Text.Encoding.UTF8.GetBytes(text), Stamp);
        }

        public void Link(string path, string target, bool marked = true)
        {
            Parents(path);
            Files[path] = new FakeFile(false, [], Stamp, target, !marked);
        }
    }

    sealed class FakeProvider(FakeServer server) : IFileProvider
    {
        bool disposed;

        public bool IsConnected => !disposed && !server.Broken;

        void Check(string verb, string path)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (server.Broken || server.Fail(verb, path)) throw new IOException($"{verb} {path}: збій");
            // Справжній клієнт кодує шлях в UTF-8: половинка сурогатної пари стала б іншим іменем.
            if (System.Text.Unicode.Utf8.FromUtf16(path, new byte[path.Length * 3], out _, out _, replaceInvalidSequences: false)
                != System.Buffers.OperationStatus.Done)
                throw new IOException($"{verb} {path}: некоректне ім’я");
        }

        /// <summary>Шлях із пройденими посиланнями на каталоги; останній компонент — як є.</summary>
        string Real(string path)
        {
            if (path == "/") return path;
            var parent = Follow(FakeServer.ParentOf(path));
            var full = parent.TrimEnd('/') + path[path.LastIndexOf('/')..];
            if (server.IgnoreCase)
                full = server.Files.Keys.FirstOrDefault(k => k.Equals(full, StringComparison.OrdinalIgnoreCase)) ?? full;
            return full;
        }

        string Follow(string path)
        {
            var real = Real(path);
            return server.Files.TryGetValue(real, out var f) && f.Target != null ? Follow(f.Target) : real;
        }

        VfsEntry Entry(string name, FakeFile f) => f.Target == null
            ? new VfsEntry(name, f.Dir, f.Data.Length, f.Modified, false)
            : new VfsEntry(name, server.Files[Follow(f.Target)].Dir, 0, f.Modified, !f.Unmarked);

        public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct)
        {
            Check("list", path);
            var dir = Follow(path);
            if (!server.Files.TryGetValue(dir, out var d) || !d.Dir) throw new DirectoryNotFoundException(path);
            var list = server.Files.Where(p => p.Key != "/" && FakeServer.ParentOf(p.Key) == dir)
                .Select(p => Entry(p.Key[(p.Key.LastIndexOf('/') + 1)..], p.Value)).ToList();
            foreach (var name in server.Extra.GetValueOrDefault(dir, []))
                list.Add(new VfsEntry(name, false, 1, Stamp, false));
            return Task.FromResult<IReadOnlyList<VfsEntry>>(list);
        }

        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct)
        {
            Check("stat", path);
            return Task.FromResult(server.Files.TryGetValue(Follow(path), out var f)
                ? Entry(path[(path.LastIndexOf('/') + 1)..], f)
                : null);
        }

        public async Task DownloadAsync(string path, Stream destination, CancellationToken ct)
        {
            Check("download", path);
            if (!server.Files.TryGetValue(Follow(path), out var f)) throw new FileNotFoundException(path);
            var data = server.Truncate && f.Data.Length > 0 ? f.Data[..^1] : f.Data;
            for (int i = 0; i < data.Length; i += 4096)
            {
                await destination.WriteAsync(data.AsMemory(i, Math.Min(4096, data.Length - i)), ct);
                server.OnChunk?.Invoke();
            }
        }

        public async Task UploadAsync(Stream source, string path, CancellationToken ct)
        {
            Check("upload", path);
            var target = Real(path);
            var data = new MemoryStream();
            server.Files[target] = new FakeFile(false, [], Stamp);
            var buffer = new byte[4096];
            int n;
            while ((n = await source.ReadAsync(buffer, ct)) > 0)
            {
                data.Write(buffer, 0, n);
                server.OnChunk?.Invoke();
            }
            var bytes = data.ToArray();
            server.Files[target] = new FakeFile(false, server.Truncate && bytes.Length > 0 ? bytes[..^1] : bytes, DateTime.UtcNow);
        }

        public Task CreateDirectoryAsync(string path, CancellationToken ct)
        {
            Check("mkdir", path);
            var real = Real(path);
            if (server.Files.ContainsKey(real) || !server.Files.ContainsKey(FakeServer.ParentOf(real)))
                throw new IOException($"mkdir {path}");
            server.Files[real] = new FakeFile(true, [], Stamp);
            return Task.CompletedTask;
        }

        public Task DeleteFileAsync(string path, CancellationToken ct)
        {
            Check("delete", path);
            var real = Real(path);
            if (!server.Files.TryGetValue(real, out var f) || f.Dir) throw new IOException($"delete {path}");
            server.Files.Remove(real);
            return Task.CompletedTask;
        }

        public Task DeleteDirectoryAsync(string path, CancellationToken ct)
        {
            Check("rmdir", path);
            var real = Real(path);
            if (!server.Files.TryGetValue(real, out var f) || !f.Dir || server.Files.Keys.Any(k => k.StartsWith(real + "/")))
                throw new IOException($"rmdir {path}");
            server.Files.Remove(real);
            return Task.CompletedTask;
        }

        public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct)
        {
            Check("rename", to);
            var (source, target) = (Real(from), Real(to));
            if (!server.Files.ContainsKey(source) || (!overwrite && server.Files.ContainsKey(target)))
                throw new IOException($"rename {from} {to}");
            if (source == target) return Task.CompletedTask;
            foreach (var key in server.Files.Keys.Where(k => k == source || k.StartsWith(source + "/")).ToList())
            {
                var file = server.Files[key];
                server.Files.Remove(key);
                server.Files[target + key[source.Length..]] = file;
            }
            return Task.CompletedTask;
        }

        public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct)
        {
            Check("touch", path);
            var real = Real(path);
            server.Files[real] = server.Files[real] with { Modified = utc };
            return Task.CompletedTask;
        }

        public void Dispose() => disposed = true;
    }
}
