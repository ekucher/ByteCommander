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

        op.Transfer(new[] { Path.Combine(real, "a.txt") }, Util.AsDirTarget(alias), move, default);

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
        op.Transfer(new[] { real }, Util.AsDirTarget(Path.GetDirectoryName(alias)!), move, default);

        AssertIntact(real, op);
    }
}
