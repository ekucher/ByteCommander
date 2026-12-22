using System.Text;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Поведінка SharedFile і AtomicWrite на реальній файловій системі з явними очікуваннями.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class SharedFileAndAtomicWriteTests(TestWorkspace ws)
{
    string Group(string name) => ws.Fresh("SharedAtomic_" + name);

    [Fact]
    public void FirstDifference_reports_offset_prefix_and_equality()
    {
        var d = Group("diff");
        var a = Path.Combine(d, "a"); var same = Path.Combine(d, "same");
        var b = Path.Combine(d, "b"); var shorter = Path.Combine(d, "short");
        var data = new byte[(1 << 20) + 10];
        File.WriteAllBytes(a, data);
        File.WriteAllBytes(same, data);
        var changed = (byte[])data.Clone();
        changed[(1 << 20) + 5] = 1; // відмінність у другому блоці читання
        File.WriteAllBytes(b, changed);
        File.WriteAllBytes(shorter, data[..100]);

        Assert.Null(SharedFile.FirstDifference(a, same));
        Assert.True(SharedFile.FilesEqual(a, same));
        Assert.Equal((1L << 20) + 5, SharedFile.FirstDifference(a, b));
        Assert.False(SharedFile.FilesEqual(a, b));
        Assert.Equal(100L, SharedFile.FirstDifference(a, shorter));
        Assert.Equal(100L, SharedFile.FirstDifference(shorter, a));
    }

    [Fact]
    public void ScanFiles_and_DirectorySize_walk_nested_dirs_including_hidden()
    {
        var d = Group("scan");
        Directory.CreateDirectory(Path.Combine(d, "x", "y"));
        File.WriteAllBytes(Path.Combine(d, "r.bin"), new byte[3]);
        File.WriteAllBytes(Path.Combine(d, "x", "a.bin"), new byte[5]);
        var hidden = Path.Combine(d, "x", "y", "h.bin");
        File.WriteAllBytes(hidden, new byte[7]);
        File.SetAttributes(hidden, FileAttributes.Hidden);

        var names = SharedFile.ScanFiles(d).Select(f => f.Name).Order().ToArray();

        Assert.Equal(new[] { "a.bin", "h.bin", "r.bin" }, names);
        Assert.Equal(15L, SharedFile.DirectorySize(d));
    }

    [Fact]
    public void ScanFiles_honours_cancellation()
    {
        var d = Group("scancancel");
        File.WriteAllBytes(Path.Combine(d, "a"), [1]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => SharedFile.ScanFiles(d, cts.Token).ToList());
    }

    [Fact]
    public void OpenShared_reads_file_that_another_handle_holds_for_writing_and_does_not_block_delete()
    {
        var d = Group("shared");
        var p = Path.Combine(d, "f.txt");
        File.WriteAllText(p, "abc");
        using var writer = new FileStream(p, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);

        using (var r = SharedFile.OpenShared(p))
            Assert.Equal("abc", new StreamReader(r, Encoding.UTF8).ReadToEnd());

        using var reader = SharedFile.OpenShared(p);
        File.Delete(p); // FileShare.Delete: відкрите читання видаленню не заважає
        Assert.False(File.Exists(p));
    }

    [Fact]
    public void OpenSharedHandle_allows_random_access_read()
    {
        var d = Group("handle");
        var p = Path.Combine(d, "f.bin");
        File.WriteAllBytes(p, [10, 20, 30, 40]);
        using var h = SharedFile.OpenSharedHandle(p);
        var buf = new byte[2];

        int n = RandomAccess.Read(h, buf, 2);

        Assert.Equal(2, n);
        Assert.Equal(new byte[] { 30, 40 }, buf);
    }

    [Fact]
    public void WriteViaTemp_replaces_content_and_leaves_no_temp_file()
    {
        var d = Group("atomic_ok");
        var p = Path.Combine(d, "f.txt");
        File.WriteAllText(p, "old");

        AtomicWrite.WriteViaTemp(p, tmp => File.WriteAllText(tmp, "new"));

        Assert.Equal("new", File.ReadAllText(p));
        Assert.True(TestWorkspace.NoTempFiles(d));
    }

    [Fact]
    public void WriteViaTemp_creates_missing_destination()
    {
        var d = Group("atomic_new");
        var p = Path.Combine(d, "created.txt");

        AtomicWrite.WriteViaTemp(p, tmp => File.WriteAllText(tmp, "fresh"));

        Assert.Equal("fresh", File.ReadAllText(p));
        Assert.True(TestWorkspace.NoTempFiles(d));
    }

    [Fact]
    public void WriteViaTemp_failure_keeps_original_and_removes_partial_temp()
    {
        var d = Group("atomic_fail");
        var p = Path.Combine(d, "f.txt");
        File.WriteAllText(p, "original");

        var ex = Assert.Throws<IOException>(() => AtomicWrite.WriteViaTemp(p, tmp =>
        {
            File.WriteAllText(tmp, "partial");
            throw new IOException("збій посеред запису");
        }));

        Assert.Equal("збій посеред запису", ex.Message);
        Assert.Equal("original", File.ReadAllText(p));
        Assert.True(TestWorkspace.NoTempFiles(d));
    }

    [Fact]
    public void WriteViaTemp_replaces_readonly_file_without_keeping_metadata()
    {
        var d = Group("atomic_ro");
        var p = Path.Combine(d, "f.txt");
        File.WriteAllText(p, "old");
        File.SetAttributes(p, FileAttributes.ReadOnly);

        AtomicWrite.WriteViaTemp(p, tmp => File.WriteAllText(tmp, "new"));

        // Без keepDestinationMetadata атрибути призначення виставляє викликач: новий файл не ReadOnly.
        Assert.Equal("new", File.ReadAllText(p));
        Assert.False(File.GetAttributes(p).HasFlag(FileAttributes.ReadOnly));
        Assert.True(TestWorkspace.NoTempFiles(d));
    }

    [Theory]
    [InlineData(216)]
    [InlineData(255)]
    public void WriteViaTemp_accepts_names_up_to_file_system_limit(int length)
    {
        var d = Group("long" + length);
        var dst = Path.Combine(d, new string('n', length - 4) + ".txt");

        AtomicWrite.WriteViaTemp(dst, tmp => File.WriteAllText(tmp, "NEW"));

        Assert.Equal("NEW", File.ReadAllText(dst));
        Assert.True(TestWorkspace.NoTempFiles(d));
    }

    [Fact]
    public void TempNameFor_does_not_split_surrogate_pair()
    {
        var name = AtomicWrite.TempNameFor(new string('a', 59) + "😀" + new string('b', 30));

        Assert.StartsWith("." + new string('a', 59) + ".", name);
        Assert.EndsWith(".bctmp", name);
    }

    [Fact]
    public void WithoutReadOnly_restores_attribute_when_action_fails()
    {
        var d = Group("noro");
        var p = Path.Combine(d, "f.txt");
        File.WriteAllText(p, "x");
        File.SetAttributes(p, FileAttributes.ReadOnly);
        bool wasWritableInside = false;

        Assert.Throws<InvalidOperationException>(() => AtomicWrite.WithoutReadOnly(p, () =>
        {
            wasWritableInside = !File.GetAttributes(p).HasFlag(FileAttributes.ReadOnly);
            throw new InvalidOperationException();
        }));

        Assert.True(wasWritableInside);
        Assert.True(File.GetAttributes(p).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(p, FileAttributes.Normal);
    }

    [Fact]
    public void TryDelete_removes_file_and_swallows_missing_or_locked()
    {
        var d = Group("trydel");
        var p = Path.Combine(d, "f.txt");
        File.WriteAllText(p, "x");

        AtomicWrite.TryDelete(p);
        Assert.False(File.Exists(p));

        AtomicWrite.TryDelete(Path.Combine(d, "missing.txt")); // не кидає

        var locked = Path.Combine(d, "locked.txt");
        File.WriteAllText(locked, "x");
        using (var h = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            AtomicWrite.TryDelete(locked); // не кидає, файл лишається
        Assert.True(File.Exists(locked));
    }
}
