using ByteCommander.Core.Compare;

namespace ByteCommander.Core.Tests;

public sealed class CompareCopyPlannerTests
{
    static readonly IReadOnlyList<CompareNode> NoChildren = [];

    static CompareNode File(string path, bool onSource = true, bool differs = true, bool targetNewer = false) =>
        new(path, false, onSource, differs, targetNewer, NoChildren);

    static CompareNode Dir(string path, params CompareNode[] children) =>
        new(path, true, true, true, false, children);

    [Fact]
    public void EmptySelection_GivesEmptyPlan()
    {
        var plan = CompareCopyPlanner.Plan([]);
        Assert.Empty(plan.Groups);
        Assert.Empty(plan.NewerOnTarget);
    }

    [Fact]
    public void SameAndNotComparedNodes_AreSkipped()
    {
        var plan = CompareCopyPlanner.Plan([File("a.txt", differs: false), File("b.txt")]);
        var g = Assert.Single(plan.Groups);
        Assert.Equal(["b.txt"], g.RelativeSources);
    }

    [Fact]
    public void NodesMissingOnSource_AreSkipped()
    {
        var plan = CompareCopyPlanner.Plan([File("only-target.txt", onSource: false)]);
        Assert.Empty(plan.Groups);
    }

    [Fact]
    public void NodeInsideSelectedDirectory_IsNotDuplicated()
    {
        var plan = CompareCopyPlanner.Plan([Dir("d"), File("d\\x.txt"), File("d\\sub\\y.txt"), File("e.txt")]);
        var g = Assert.Single(plan.Groups);
        Assert.Equal(["d", "e.txt"], g.RelativeSources);
    }

    [Fact]
    public void SiblingWithSamePrefix_IsNotTreatedAsNested()
    {
        var plan = CompareCopyPlanner.Plan([Dir("d"), File("d2\\x.txt")]);
        Assert.Equal(["d"], plan.Groups[0].RelativeSources);
        Assert.Equal(["d2\\x.txt"], plan.Groups[1].RelativeSources);
    }

    [Fact]
    public void Nodes_AreGroupedByTargetDirectory_InFirstSeenOrder()
    {
        var plan = CompareCopyPlanner.Plan([File("a.txt"), File("s\\b.txt"), File("c.txt"), File("s\\d.txt")]);
        Assert.Equal(2, plan.Groups.Count);
        Assert.Equal("", plan.Groups[0].RelativeDir);
        Assert.Equal(["a.txt", "c.txt"], plan.Groups[0].RelativeSources);
        Assert.Equal("s", plan.Groups[1].RelativeDir);
        Assert.Equal(["s\\b.txt", "s\\d.txt"], plan.Groups[1].RelativeSources);
    }

    [Fact]
    public void DirectoryIsGroupedByItsParent()
    {
        var plan = CompareCopyPlanner.Plan([Dir("p\\q")]);
        Assert.Equal("p", Assert.Single(plan.Groups).RelativeDir);
    }

    [Fact]
    public void BothDirections_AreDrivenByOnSource()
    {
        // Напрямок задає виклик через OnSource: ті самі два вузли дають протилежні джерела.
        var leftToRight = CompareCopyPlanner.Plan([File("l.txt"), File("r.txt", onSource: false)]);
        Assert.Equal(["l.txt"], Assert.Single(leftToRight.Groups).RelativeSources);
        var rightToLeft = CompareCopyPlanner.Plan([File("l.txt", onSource: false), File("r.txt")]);
        Assert.Equal(["r.txt"], Assert.Single(rightToLeft.Groups).RelativeSources);
    }

    [Fact]
    public void NewerOnTarget_ListsDirectFile()
    {
        var plan = CompareCopyPlanner.Plan([File("a.txt", targetNewer: true), File("b.txt")]);
        Assert.Equal(["a.txt"], plan.NewerOnTarget);
    }

    [Fact]
    public void NewerOnTarget_FindsFileDeepInsideSelectedDirectory()
    {
        var deep = File("d\\x\\y\\z.txt", targetNewer: true);
        var tree = Dir("d", File("d\\ok.txt"), Dir("d\\x", Dir("d\\x\\y", deep)));
        var plan = CompareCopyPlanner.Plan([tree]);
        Assert.Equal(["d\\x\\y\\z.txt"], plan.NewerOnTarget);
    }

    [Fact]
    public void NewerOnTarget_IgnoresFilesThatAreNotCopied()
    {
        var plan = CompareCopyPlanner.Plan([File("a.txt", differs: false, targetNewer: true)]);
        Assert.Empty(plan.NewerOnTarget);
    }

    [Fact]
    public void DirectoryWithoutDifferences_GivesNoGroups()
    {
        var d = new CompareNode("d", true, true, false, false, [File("d\\a.txt", differs: false)]);
        var plan = CompareCopyPlanner.Plan([d]);
        Assert.Empty(plan.Groups);
        Assert.Empty(plan.NewerOnTarget);
    }

    [Fact]
    public void SelectedDirectoryAndNewerFileInside_FileListedExactlyOnce()
    {
        var f = File("d\\n.txt", targetNewer: true);
        var plan = CompareCopyPlanner.Plan([Dir("d", f), f]);
        Assert.Equal(["d\\n.txt"], plan.NewerOnTarget);
    }

    [Fact]
    public void NestedCheck_IgnoresCase()
    {
        var plan = CompareCopyPlanner.Plan([Dir("D"), File("d\\x")]);
        Assert.Equal(["D"], Assert.Single(plan.Groups).RelativeSources);
    }

    [Fact]
    public void NodeUnderSelectedButNotPickedDirectory_IsDropped()
    {
        // Як в оригіналі: вкладеність звіряється з усім вибором, а не лише з відібраним.
        var dirSame = new CompareNode("d", true, true, false, false, NoChildren);
        var plan = CompareCopyPlanner.Plan([dirSame, File("d\\x.txt")]);
        Assert.Empty(plan.Groups);
    }

    [Fact]
    public void TargetNewerOnDirectoryNode_IsIgnored()
    {
        var d = new CompareNode("d", true, true, true, true, NoChildren);
        Assert.Empty(CompareCopyPlanner.Plan([d]).NewerOnTarget);
    }

    [Fact]
    public void NewerFileUnderDirectoryMissingOnSource_IsNotListed()
    {
        var d = new CompareNode("d", true, false, true, false, [File("d\\n.txt", targetNewer: true)]);
        Assert.Empty(CompareCopyPlanner.Plan([d]).NewerOnTarget);
    }

    [Fact]
    public void IncompleteDirectory_IsReportedAsUnverified()
    {
        var d = new CompareNode("d", true, true, true, false, NoChildren, Incomplete: true);
        var plan = CompareCopyPlanner.Plan([d]);
        Assert.Equal(["d"], plan.UnverifiedOnTarget);
        Assert.Equal(["d"], Assert.Single(plan.Groups).RelativeSources);
    }

    [Fact]
    public void CompleteDirectory_IsNotUnverified()
    {
        Assert.Empty(CompareCopyPlanner.Plan([Dir("d", File("d\\a.txt"))]).UnverifiedOnTarget);
    }

    [Fact]
    public void IncompleteDirectoryNotPicked_IsNotReported()
    {
        var d = new CompareNode("d", true, false, true, false, NoChildren, Incomplete: true);
        Assert.Empty(CompareCopyPlanner.Plan([d]).UnverifiedOnTarget);
    }

    [Fact]
    public void IncompleteDirectoryDeepInsidePickedDirectory_IsReported()
    {
        var inner = new CompareNode("d\\i", true, true, true, false, NoChildren, Incomplete: true);
        Assert.Equal(["d\\i"], CompareCopyPlanner.Plan([Dir("d", inner)]).UnverifiedOnTarget);
    }

    // ----- PlanFiles -----

    static CompareNode Both(CompareNode node) => node with { OnTarget = true };

    static IEnumerable<string> Sources(FileCopyPlan plan) => plan.Groups.SelectMany(g => g.RelativeSources);

    [Fact]
    public void Files_OfAFolderOnBothSides_OnlyDifferences()
    {
        var plan = CompareCopyPlanner.PlanFiles([Both(Dir("d", Both(File("d\\same", differs: false)), Both(File("d\\diff")), File("d\\new"),
            File("d\\theirs", onSource: false)))], false);

        var group = Assert.Single(plan.Groups);
        Assert.Equal("d", group.RelativeDir);
        Assert.Equal(["d\\diff", "d\\new"], group.RelativeSources);
        Assert.Equal(1, plan.NewFiles);
        Assert.Equal(["d\\diff"], plan.Replaced);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Files_NewerOnTarget_NeedPermission(bool allowed)
    {
        var plan = CompareCopyPlanner.PlanFiles([Both(File("a", targetNewer: true))], allowed);

        Assert.Equal(["a"], plan.NewerOnTarget);
        Assert.Equal(allowed ? ["a"] : [], Sources(plan));
        Assert.Equal(allowed ? ["a"] : [], plan.Replaced);
    }

    [Fact]
    public void Files_NewFolder_IsCopiedWhole()
    {
        var plan = CompareCopyPlanner.PlanFiles([Dir("n", File("n\\a"), Dir("n\\s", File("n\\s\\b")), Dir("n\\empty"))], false);

        Assert.Equal(["n"], Sources(plan));
        Assert.Equal((2, 1), (plan.NewFiles, plan.NewFolders));
    }

    [Fact]
    public void Files_NewFolderWithSomethingUnreadOrALinkInside_IsCopiedByParts()
    {
        var plan = CompareCopyPlanner.PlanFiles([Dir("n", File("n\\a"), Dir("n\\bad") with { Incomplete = true }, Dir("n\\link") with { IsLink = true }, Dir("n\\s"))], false);

        Assert.Equal(["n\\a", "n\\s"], Sources(plan));
        Assert.Equal(["n\\bad", "n\\link"], plan.Skipped);
    }

    [Fact]
    public void Files_LinkIsCopiedOnlyWhenPickedAndNew()
    {
        var link = Dir("l") with { IsLink = true };
        Assert.Equal(["l"], Sources(CompareCopyPlanner.PlanFiles([link], false)));
        Assert.Equal(["l"], CompareCopyPlanner.PlanFiles([Both(link)], true).Skipped);
    }

    /// <summary>Обидва боки можуть бути тим самим файлом, а час — самого посилання.</summary>
    [Fact]
    public void Files_LinkedFile_IsNeverReplaced()
    {
        var link = File("a") with { IsLink = true };
        Assert.Equal(["a"], CompareCopyPlanner.PlanFiles([Both(link)], true).Skipped);
        Assert.Equal(["a"], Sources(CompareCopyPlanner.PlanFiles([link], false)));
    }

    [Fact]
    public void Files_UnreadFile_IsSkipped()
    {
        var plan = CompareCopyPlanner.PlanFiles([Both(File("a")) with { Incomplete = true }], true);
        Assert.Empty(plan.Groups);
        Assert.Equal(["a"], plan.Skipped);
    }

    [Fact]
    public void Files_RowInsideASelectedFolder_IsNotDuplicated()
    {
        var inner = Both(File("d\\x"));
        var plan = CompareCopyPlanner.PlanFiles([inner, Both(Dir("d", inner)), Both(File("d2\\y"))], false);
        Assert.Equal(["d\\x", "d2\\y"], Sources(plan));
    }
}
