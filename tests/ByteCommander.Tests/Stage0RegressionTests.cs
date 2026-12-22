using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using ByteCommander.Compare;
using ByteCommander.Core.Compare;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;
using static ByteCommander.Tests.TestWorkspace;

namespace ByteCommander.Tests;

/// <summary>Порожній останній рядок, імена потоків в архіві, ReadOnly жорстких посилань, недоступні каталоги.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class Stage0RegressionTests(TestWorkspace ws)
{
    // ------------------------------------------------------------------ перенесення блоків

    [Theory]
    [InlineData("a\n\n", "a")]
    [InlineData("a\nb\n\n", "a\nb")]
    [InlineData("\n", "")]
    [InlineData("a\n\nc", "a\n")]
    [InlineData("x\n\n", "x\ny\nz")]
    public void CopyHunk_EmptyLastLine_SurvivesSaving(string source, string target)
    {
        var left = TextLines.Parse(source);
        var right = TextLines.Parse(target);

        for (int step = 0; step < 10; step++)
        {
            var diff = TextDiff.Compare(left.Lines, right.Lines, new(false, false));
            if (diff.Identical) break;
            TextDiff.CopyHunk(diff, 0, left, right, toRight: true);
        }

        Assert.Equal(left.Lines, TextLines.Parse(right.Join()).Lines);
    }

    // ------------------------------------------------------------------ ZIP

    [Theory]
    [InlineData("victim.txt:evil")]
    [InlineData("victim.txt::$DATA")]
    [InlineData("new:stream")]
    [InlineData("dir:x/file")]
    public void Unpack_StreamName_IsRejected_AndLeavesNothing(string entry)
    {
        var d = ws.Fresh("stream-" + Math.Abs(entry.GetHashCode()));
        var zip = Path.Combine(d, "a.zip");
        using (var a = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(a.CreateEntry(entry).Open());
            w.Write("EVIL");
        }
        var dst = Path.Combine(d, "dst");
        Directory.CreateDirectory(dst);
        File.WriteAllText(Path.Combine(dst, "victim.txt"), "VICTIM");
        var op = Op(ConflictChoice.OverwriteAll);

        op.Unpack([zip], dst, default);

        Assert.Single(op.Errors);
        Assert.Equal("victim.txt", Path.GetFileName(Assert.Single(Directory.EnumerateFileSystemEntries(dst))));
        Assert.Equal("VICTIM", File.ReadAllText(Path.Combine(dst, "victim.txt")));
    }

    // ------------------------------------------------------------------ жорсткі посилання

    [Theory]
    [InlineData("delete")]
    [InlineData("overwrite-copy")]
    [InlineData("overwrite-move")]
    [InlineData("move-away")]
    [InlineData("failed-delete")]
    public void ReadOnly_OfOtherHardLink_IsKept(string action)
    {
        var d = ws.Fresh("hardro-" + action);
        var keep = Path.Combine(d, "keep", "a");
        var other = Path.Combine(d, "other", "a");
        var src = Path.Combine(d, "src", "a");
        foreach (var f in new[] { keep, other, src }) Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(keep, "KEEP");
        File.WriteAllText(src, "NEW");
        CreateHardLink(other, keep);
        File.SetAttributes(keep, FileAttributes.ReadOnly);
        var op = Op(ConflictChoice.Overwrite);

        if (action == "delete") op.DeletePermanent([other], default);
        else if (action == "failed-delete")
        {
            using var hold = new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.Read);
            op.DeletePermanent([other], default);
        }
        else if (action == "move-away")
        {
            Directory.CreateDirectory(Path.Combine(d, "far"));
            op.Transfer([other], ExactPath.AsDirTarget(ws.ViaOtherVolume(Path.Combine(d, "far"))), true, default);
        }
        else op.Transfer([src], ExactPath.AsDirTarget(Path.Combine(d, "other")), action == "overwrite-move", default);

        Assert.Equal("KEEP", File.ReadAllText(keep));
        Assert.True(File.GetAttributes(keep).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal(action == "failed-delete" ? 1 : 0, op.Errors.Count);
        File.SetAttributes(keep, FileAttributes.Normal);
    }

    // ------------------------------------------------------------------ порівняння каталогів

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task FolderCompare_InaccessibleDirectory_IsDifferentWithError(bool denyLeft, bool denyRight)
    {
        var d = ws.Fresh($"cmp-denied-{denyLeft}-{denyRight}");
        var closed = new List<(DirectoryInfo dir, FileSystemAccessRule rule)>();
        foreach (var (side, deny) in new[] { ("l", denyLeft), ("r", denyRight) })
        {
            var sub = Directory.CreateDirectory(Path.Combine(d, side, "closed"));
            File.WriteAllText(Path.Combine(sub.FullName, "f"), side);
            if (deny) closed.Add((sub, new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny)));
        }
        void Change(bool add)
        {
            foreach (var (dir, rule) in closed)
            {
                var acl = dir.GetAccessControl();
                if (add) acl.AddAccessRule(rule); else acl.RemoveAccessRule(rule);
                dir.SetAccessControl(acl);
            }
        }

        FolderEntry root;
        Change(true);
        try { root = await LocalCompare.RunAsync(Path.Combine(d, "l"), Path.Combine(d, "r"), new(true)); }
        finally { Change(false); }

        var entry = Assert.Single(root.Children);
        Assert.Equal(EntryStatus.Different, entry.Status);
        Assert.NotNull(entry.Error);
        Assert.Empty(entry.Children);
        Assert.Equal(EntryStatus.Different, root.Status);
    }
}
