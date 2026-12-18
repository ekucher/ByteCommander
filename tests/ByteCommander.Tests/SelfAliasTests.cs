using System.Diagnostics;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;
using static ByteCommander.Tests.TestWorkspace;

namespace ByteCommander.Tests;

/// <summary>
/// P0-OPS-005: джерело й ціль — той самий об’єкт, доступний двома різними шляхами (subst, junction).
/// Операція може відмовити з помилкою, але не має права знищити чи змінити дані.
/// </summary>
[Collection(WorkspaceCollection.Name)]
public sealed class SelfAliasTests(TestWorkspace ws)
{
    public enum Alias { Subst, Junction }

    /// <summary>Каталог data з файлом, вкладеним файлом і порожнім підкаталогом; повертає шлях до нього та його псевдонім.</summary>
    (string real, string alias) Arrange(string name, Alias kind)
    {
        var d = ws.Fresh(name);
        var real = Path.Combine(d, "real", "data");
        Directory.CreateDirectory(Path.Combine(real, "sub"));
        Directory.CreateDirectory(Path.Combine(real, "empty"));
        File.WriteAllText(Path.Combine(real, "a.txt"), "DATA-A");
        File.WriteAllText(Path.Combine(real, "sub", "b.txt"), "DATA-B");

        if (kind == Alias.Subst) return (real, ws.ViaOtherVolume(real));

        var link = Path.Combine(d, "link");
        CreateJunction(link, Path.Combine(d, "real"));
        return (real, Path.Combine(link, "data"));
    }

    static void AssertIntact(string real, FileOperation op)
    {
        var state = string.Join("; ",
            Directory.EnumerateFileSystemEntries(real, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(real, p)).Order());
        var info = $"Залишилось: [{state}]. Помилки операції: [{string.Join("; ", op.Errors)}]";

        Assert.True(File.Exists(Path.Combine(real, "a.txt")), "Зник a.txt. " + info);
        Assert.True(File.Exists(Path.Combine(real, "sub", "b.txt")), "Зник sub\\b.txt. " + info);
        Assert.True(Directory.Exists(Path.Combine(real, "empty")), "Зник порожній каталог empty. " + info);
        Assert.Equal("DATA-A", File.ReadAllText(Path.Combine(real, "a.txt")));
        Assert.Equal("DATA-B", File.ReadAllText(Path.Combine(real, "sub", "b.txt")));
        Assert.True(NoTempFiles(real), "Лишився тимчасовий файл. " + info);
    }

    [Theory]
    [InlineData(Alias.Subst, true, ConflictChoice.Overwrite)]
    [InlineData(Alias.Subst, true, ConflictChoice.OverwriteAll)]
    [InlineData(Alias.Subst, true, ConflictChoice.Skip)]
    [InlineData(Alias.Subst, false, ConflictChoice.Overwrite)]
    [InlineData(Alias.Junction, true, ConflictChoice.Overwrite)]
    [InlineData(Alias.Junction, false, ConflictChoice.Overwrite)]
    public void File_OntoItself_ViaAlias_KeepsData(Alias kind, bool move, ConflictChoice answer)
    {
        var (real, alias) = Arrange($"alias-file-{kind}-{move}-{answer}", kind);
        var op = Op(answer);

        op.Transfer(new[] { Path.Combine(real, "a.txt") }, ExactPath.AsDirTarget(alias), move, default);

        AssertIntact(real, op);
    }

    [Theory]
    [InlineData(Alias.Subst, true, ConflictChoice.Overwrite)]
    [InlineData(Alias.Subst, true, ConflictChoice.Skip)]
    [InlineData(Alias.Subst, false, ConflictChoice.Overwrite)]
    [InlineData(Alias.Junction, true, ConflictChoice.Overwrite)]
    [InlineData(Alias.Junction, true, ConflictChoice.Skip)]
    [InlineData(Alias.Junction, false, ConflictChoice.Overwrite)]
    public void Directory_OntoItself_ViaAlias_KeepsData(Alias kind, bool move, ConflictChoice answer)
    {
        var (real, alias) = Arrange($"alias-dir-{kind}-{move}-{answer}", kind);
        var op = Op(answer);

        // Ціль — батько псевдоніма: каталог data «переноситься» туди, де він уже лежить.
        op.Transfer(new[] { real }, ExactPath.AsDirTarget(Path.GetDirectoryName(alias)!), move, default);

        AssertIntact(real, op);
    }

    [Theory]
    [InlineData(Alias.Subst)]
    [InlineData(Alias.Junction)]
    public void Move_OntoItself_ViaAlias_IsReported(Alias kind)
    {
        var (real, alias) = Arrange($"alias-report-{kind}", kind);
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer(new[] { Path.Combine(real, "a.txt") }, ExactPath.AsDirTarget(alias), true, default);

        Assert.Single(op.Errors);
        AssertIntact(real, op);
    }

    [Theory]
    [InlineData(Alias.Subst, true)]
    [InlineData(Alias.Subst, false)]
    [InlineData(Alias.Junction, true)]
    [InlineData(Alias.Junction, false)]
    public void Directory_IntoOwnSubdirectory_ViaAlias_Throws(Alias kind, bool move)
    {
        var (real, alias) = Arrange($"alias-inside-{kind}-{move}", kind);
        var op = Op(ConflictChoice.Overwrite);

        Assert.Throws<IOException>(() =>
            op.Transfer(new[] { real }, ExactPath.AsDirTarget(Path.Combine(alias, "sub")), move, default));

        AssertIntact(real, op);
        Assert.False(Directory.Exists(Path.Combine(real, "sub", "data")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Directory_IntoSubstOfOwnSubdirectory_Throws(bool move)
    {
        var (real, _) = Arrange($"alias-deep-subst-{move}", Alias.Subst);
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var drive = "NUVWXOPSRQ".First(c => !used.Contains(c)) + ":";
        Subst($"{drive} \"{Path.Combine(real, "sub")}\"");
        try
        {
            // Літерні предки «X:\» ніяк не вказують, що він лежить усередині data.
            var op = Op(ConflictChoice.Overwrite);
            Assert.Throws<IOException>(() => op.Transfer(new[] { real }, drive + "\\", move, default));
            AssertIntact(real, op);
            Assert.False(Directory.Exists(Path.Combine(real, "sub", "data")));
        }
        finally
        {
            Subst($"{drive} /d");
        }
    }

    /// <summary>Вище за все збігаються лише вкладені каталоги: dst\data\sub — junction на src\sub.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NestedDirectory_ThatIsAliasOfSource_IsNotDestroyed(bool move)
    {
        var d = ws.Fresh($"alias-nested-{move}");
        var src = Path.Combine(d, "src", "data");
        Directory.CreateDirectory(Path.Combine(src, "sub", "empty"));
        File.WriteAllText(Path.Combine(src, "sub", "b.txt"), "DATA-B");
        var dstData = Path.Combine(d, "dst", "data");
        Directory.CreateDirectory(dstData);
        CreateJunction(Path.Combine(dstData, "sub"), Path.Combine(src, "sub"));
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer(new[] { src }, ExactPath.AsDirTarget(Path.Combine(d, "dst")), move, default);

        Assert.Equal("DATA-B", File.ReadAllText(Path.Combine(src, "sub", "b.txt")));
        Assert.True(Directory.Exists(Path.Combine(src, "sub", "empty")));
        Assert.NotEmpty(op.Errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void File_OntoItsHardLink_KeepsBothNames(bool move)
    {
        var d = ws.Fresh($"alias-hardlink-{move}");
        var src = Path.Combine(d, "src", "a.txt");
        var dst = Path.Combine(d, "dst", "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.WriteAllText(src, "DATA");
        CreateHardLink(dst, src);

        Op(ConflictChoice.Overwrite).Transfer(new[] { src }, ExactPath.AsDirTarget(Path.Combine(d, "dst")), move, default);

        Assert.Equal("DATA", File.ReadAllText(src));
        Assert.Equal("DATA", File.ReadAllText(dst));
    }

    [Fact]
    public void LongPath_MoveOntoItself_ViaSubst_KeepsData()
    {
        var d = ws.Fresh("alias-long");
        var deep = Path.Combine(d, new string('a', 120), new string('b', 120));
        Directory.CreateDirectory(deep);
        var file = Path.Combine(deep, "a.txt");
        File.WriteAllText(file, "DATA");
        Assert.True(file.Length > 260);

        Op(ConflictChoice.Overwrite).Transfer(new[] { file }, ExactPath.AsDirTarget(ws.ViaOtherVolume(deep)), true, default);

        Assert.Equal("DATA", File.ReadAllText(file));
    }

    // --------------------------- звичайні операції не мають постраждати

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Overwrite_DifferentFile_ViaSubst_StillWorks(bool move)
    {
        var d = ws.Fresh($"alias-other-file-{move}");
        var src = Path.Combine(d, "src", "a.txt");
        var dst = Path.Combine(d, "dst", "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.WriteAllText(src, "NEW");
        File.WriteAllText(dst, "OLD");
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer(new[] { src }, ExactPath.AsDirTarget(ws.ViaOtherVolume(Path.Combine(d, "dst"))), move, default);

        Assert.Empty(op.Errors);
        Assert.Equal("NEW", File.ReadAllText(dst));
        Assert.Equal(!move, File.Exists(src));
    }

    [Fact]
    public void MoveJunction_IntoItsOwnTarget_MovesOnlyTheLink()
    {
        var d = ws.Fresh("alias-move-link");
        var target = Path.Combine(d, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "a.txt"), "DATA");
        var link = Path.Combine(d, "link");
        CreateJunction(link, target);
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer(new[] { link }, ExactPath.AsDirTarget(target), true, default);

        Assert.Empty(op.Errors);
        Assert.False(Directory.Exists(link));
        Assert.True(File.GetAttributes(Path.Combine(target, "link")).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("DATA", File.ReadAllText(Path.Combine(target, "a.txt")));
        Directory.Delete(Path.Combine(target, "link")); // прибрати цикл до очищення робочого каталогу
    }

    static void Subst(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("subst.exe", args) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
    }
}
