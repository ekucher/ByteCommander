using System.Globalization;
using ByteCommander.Core.Navigation;

namespace ByteCommander.Tests.Core;

public sealed class PanelViewTests
{
    sealed class TestEntry : IPanelEntry
    {
        public required string Name { get; init; }
        public bool IsDirectory { get; init; }
        public bool IsParent { get; init; }
        public long EffectiveSize { get; init; }
        public DateTime Modified { get; init; }
        public string Extension => IsDirectory ? "" : Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();
        public bool IsMarked { get; set; }
    }

    /// <summary>Фейковий натуральний порівнювач: числа в іменах порівнюються як числа.</summary>
    sealed class NaturalComparer : IComparer<string>
    {
        public int Compare(string? x, string? y)
        {
            var (a, b) = (Split(x!), Split(y!));
            return a.n != b.n ? a.n.CompareTo(b.n) : string.Compare(a.s, b.s, StringComparison.OrdinalIgnoreCase);
        }

        static (string s, int n) Split(string v)
        {
            var digits = new string(v.Where(char.IsDigit).ToArray());
            return (new string(v.Where(c => !char.IsDigit(c)).ToArray()), digits.Length == 0 ? 0 : int.Parse(digits, CultureInfo.InvariantCulture));
        }
    }

    static TestEntry File(string name, long size = 0, int day = 1) =>
        new() { Name = name, EffectiveSize = size, Modified = new DateTime(2024, 1, day) };

    static TestEntry Dir(string name) => new() { Name = name, IsDirectory = true };

    static readonly TestEntry Up = new() { Name = "..", IsDirectory = true, IsParent = true };

    static PanelView<TestEntry> View(params TestEntry[] items)
    {
        var v = new PanelView<TestEntry>(new NaturalComparer());
        v.SetItems(items);
        return v;
    }

    static string[] Names(PanelView<TestEntry> v) => v.Items.Select(i => i.Name).ToArray();

    [Fact]
    public void Sort_ParentFirst_DirectoriesBeforeFiles_NaturalNames()
    {
        var v = View(File("file10.txt"), File("file2.txt"), Dir("zdir"), Up, Dir("adir"));
        Assert.Equal(new[] { "..", "adir", "zdir", "file2.txt", "file10.txt" }, Names(v));
    }

    [Fact]
    public void Sort_Descending_KeepsParentFirstAndDirectoriesFirst()
    {
        var v = View(File("a.txt"), File("b.txt"), Dir("d1"), Dir("d2"), Up);
        v.SetSort(PanelSortKey.Name, true);
        Assert.Equal(new[] { "..", "d2", "d1", "b.txt", "a.txt" }, Names(v));
    }

    [Fact]
    public void Sort_ByExtSizeDate_TiesBrokenByName()
    {
        var v = View(File("b.zip", 5, 3), File("a.txt", 9, 1), File("c.txt", 9, 2));
        v.SetSort(PanelSortKey.Ext, false);
        Assert.Equal(new[] { "a.txt", "c.txt", "b.zip" }, Names(v));
        v.SetSort(PanelSortKey.Size, false);
        Assert.Equal(new[] { "b.zip", "a.txt", "c.txt" }, Names(v));
        v.SetSort(PanelSortKey.Date, false);
        Assert.Equal(new[] { "a.txt", "c.txt", "b.zip" }, Names(v));
    }

    [Fact]
    public void ToggleSort_NewKeySizeAndDateDescending_SameKeyFlips()
    {
        var v = View(File("a"));
        v.ToggleSort(PanelSortKey.Size);
        Assert.True(v.SortDescending);
        v.ToggleSort(PanelSortKey.Size);
        Assert.False(v.SortDescending);
        v.ToggleSort(PanelSortKey.Ext);
        Assert.Equal(PanelSortKey.Ext, v.SortBy);
        Assert.False(v.SortDescending);
    }

    [Fact]
    public void Filter_ContainsIgnoreCase_ParentAlwaysKept()
    {
        var v = View(File("Report.txt"), File("notes.txt"), Up);
        v.SetFilter("REP");
        Assert.Equal(new[] { "..", "Report.txt" }, Names(v));
        Assert.Equal("фільтр: «REP»", v.FilterStatus());
        v.SetFilter(null);
        Assert.Equal(3, v.Items.Count);
        Assert.Equal("", v.FilterStatus());
    }

    [Fact]
    public void Targets_Marked_ReturnsMarked()
    {
        var a = File("a"); var b = File("b");
        var v = View(a, b, Up);
        b.IsMarked = true;
        Assert.Same(b, Assert.Single(v.Targets(a)));
    }

    [Fact]
    public void Targets_NoMarks_ReturnsCursorExceptParent()
    {
        var a = File("a");
        var v = View(a, Up);
        Assert.Same(a, Assert.Single(v.Targets(a)));
        Assert.Empty(v.Targets(Up));
        Assert.Empty(v.Targets(null));
    }

    [Fact]
    public void MarkAll_SkipsParent_AndCanClear()
    {
        var v = View(File("a"), Dir("d"), Up);
        v.MarkAll(true);
        Assert.False(Up.IsMarked);
        Assert.All(v.Items.Where(i => !i.IsParent), i => Assert.True(i.IsMarked));
        v.MarkAll(false);
        Assert.All(v.Items, i => Assert.False(i.IsMarked));
    }

    [Fact]
    public void Invert_TouchesOnlyFiles()
    {
        var a = File("a"); var b = File("b"); var d = Dir("d");
        var up = new TestEntry { Name = "..", IsDirectory = true, IsParent = true };
        var v = View(a, b, d, up);
        a.IsMarked = true;
        d.IsMarked = true;
        v.Invert();
        Assert.False(a.IsMarked);
        Assert.True(b.IsMarked);
        Assert.True(d.IsMarked);
        Assert.False(up.IsMarked);
    }

    [Fact]
    public void MarkByMask_SelectSkipsDirectories_DeselectDoesNot()
    {
        var f = File("x.txt"); var o = File("y.log"); var d = Dir("dir.txt");
        var v = View(f, o, d);
        v.MarkByMask("*.txt", true);
        Assert.True(f.IsMarked);
        Assert.False(o.IsMarked);
        Assert.False(d.IsMarked);
        d.IsMarked = true;
        v.MarkByMask("*.txt", false);
        Assert.False(f.IsMarked);
        Assert.False(d.IsMarked);
    }

    [Fact]
    public void Status_NoMarks_CountsAndTotal()
    {
        WithUk(() =>
        {
            var v = View(File("a", 1024), File("b", 1024), Dir("d"), Up);
            Assert.Equal("1 каталог, 2 файли  ·  2 КБ", v.Status());
        });
    }

    [Fact]
    public void Status_WithMarks_ShowsSelection()
    {
        WithUk(() =>
        {
            var a = File("a", 1024);
            var v = View(a, File("b", 1), Up);
            a.IsMarked = true;
            Assert.Equal("Виділено 1 з 2  ·  1 КБ", v.Status());
        });
    }

    [Fact]
    public void QuickFind_PrefixIgnoreCase_ThenContains_ElseNull()
    {
        var v = View(File("alpha.txt"), File("beta.txt"), File("Gamma.txt"));
        Assert.Equal(2, v.QuickFind("gam"));
        Assert.Equal(1, v.QuickFind("eta"));
        Assert.Null(v.QuickFind("zzz"));
    }

    [Fact]
    public void QuickFind_PrefixWinsOverEarlierContains()
    {
        var v = View(File("aab.txt"), File("ab.txt"));
        Assert.Equal(1, v.QuickFind("ab"));
    }

    [Fact]
    public void QuickFind_StartIndexSkipsEarlierItems()
    {
        var v = View(File("a1"), File("a2"));
        Assert.Equal(1, v.QuickFind("a", 1));
        Assert.Null(v.QuickFind("a", 2));
    }

    [Fact]
    public void PanelOptions_Changed_OnlyOnRealChange()
    {
        var o = new PanelOptions();
        int n = 0;
        o.Changed += () => n++;
        o.ShowHidden = false;
        Assert.Equal(0, n);
        o.ShowHidden = true;
        Assert.Equal(1, n);
        o.ShowHidden = true;
        Assert.Equal(1, n);
        o.ShowHidden = false;
        Assert.Equal(2, n);
    }

    static void WithUk(Action action)
    {
        var c = CultureInfo.CurrentCulture;
        var ui = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("uk-UA");
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = c;
            CultureInfo.CurrentUICulture = ui;
        }
    }
}
