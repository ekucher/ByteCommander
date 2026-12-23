using ByteCommander.Compare;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Tests;

public sealed class CompareNodeMapperTests
{
    static VfsEntry File(string name) => new(name, false, 1, default, false);
    static VfsEntry Folder(string name) => new(name, true, 0, default, false);

    static FolderEntry Entry(string rel, bool dir, EntryStatus status, VfsEntry? left, VfsEntry? right) => new()
    {
        Name = rel[(rel.LastIndexOf('\\') + 1)..],
        RelativePath = rel,
        IsDirectory = dir,
        Left = left,
        Right = right,
        Status = status,
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ToNode_MapsSideDependentFields(bool toRight)
    {
        var l = File("l.txt");
        var e = Entry("a\\f.txt", false, EntryStatus.Different, l, null);
        e.LeftNewer = true;
        var n = CompareNodeMapper.ToNode(e, toRight);
        Assert.Equal(toRight, n.OnSource);
        Assert.True(n.Differs);
        Assert.Equal(!toRight, n.TargetNewer); // ціль зліва → LeftNewer
        Assert.False(n.Incomplete);
    }

    [Fact]
    public void ToNode_SameAndNotCompared_DoNotDiffer_AndErrorMarksDirectoryIncomplete()
    {
        var f = File("x");
        Assert.False(CompareNodeMapper.ToNode(Entry("s", false, EntryStatus.Same, f, f), true).Differs);
        Assert.False(CompareNodeMapper.ToNode(Entry("n", false, EntryStatus.NotCompared, f, f), true).Differs);
        var d = Entry("d", true, EntryStatus.Different, Folder("d"), Folder("d"));
        d.Error = "denied";
        Assert.True(CompareNodeMapper.ToNode(d, true).Incomplete);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ToNode_FileThatIsALinkOnEitherSide_IsALink(bool left)
    {
        VfsEntry f = File("x"), link = f with { IsLink = true };
        var e = Entry("x", false, EntryStatus.Different, left ? link : f, left ? f : link);
        Assert.True(CompareNodeMapper.ToNode(e, true).IsLink);
    }

    [Fact]
    public void Plan_FromMappedSelection_PicksSourceDiffsAndDropsNested()
    {
        var f = File("x");
        var dir = Entry("d", true, EntryStatus.Different, Folder("d"), Folder("d"));
        var inner = Entry("d\\in.txt", false, EntryStatus.Different, f, f);
        dir.Children.Add(inner);
        var top = Entry("top.txt", false, EntryStatus.Different, f, null);
        var same = Entry("same.txt", false, EntryStatus.Same, f, f);
        var onlyRight = Entry("r.txt", false, EntryStatus.Different, null, f);

        var plan = CompareCopyPlanner.Plan(new[] { dir, inner, top, same, onlyRight }
            .Select(e => CompareNodeMapper.ToNode(e, toRight: true)).ToList());

        Assert.Equal(new[] { "" }, plan.Groups.Select(g => g.RelativeDir));
        Assert.Equal(new[] { "d", "top.txt" }, plan.Groups[0].RelativeSources);
    }
}
