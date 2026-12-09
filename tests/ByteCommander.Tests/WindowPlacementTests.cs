using System.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Предикат придатності збережених меж вікна (без WPF-вікна).</summary>
public sealed class WindowPlacementTests
{
    static readonly Rect Screen = new(0, 0, 1920, 1080);

    [Fact]
    public void IsUsable_InsideScreen_True() =>
        Assert.True(WindowPlacement.IsUsable(new Rect(100, 100, 800, 600), Screen));

    [Fact]
    public void IsUsable_FullyOffScreen_False() =>
        Assert.False(WindowPlacement.IsUsable(new Rect(5000, 5000, 800, 600), Screen));

    [Fact]
    public void IsUsable_PartiallyOnScreen_True() =>
        Assert.True(WindowPlacement.IsUsable(new Rect(1500, 900, 800, 600), Screen));

    [Fact]
    public void IsUsable_NegativeVirtualScreen_Intersects() =>
        Assert.True(WindowPlacement.IsUsable(new Rect(-1800, 100, 800, 600), new Rect(-1920, 0, 3840, 1080)));

    [Theory]
    [InlineData(400, 600)]
    [InlineData(800, 300)]
    [InlineData(100, 100)]
    public void IsUsable_TooSmall_False(double w, double h) =>
        Assert.False(WindowPlacement.IsUsable(new Rect(100, 100, w, h), Screen));

    [Fact]
    public void IsUsable_JustAboveMinimum_True() =>
        Assert.True(WindowPlacement.IsUsable(new Rect(100, 100, 401, 301), Screen));

    [Fact]
    public void IsUsable_TouchingEdgeOnly_True() =>
        // WPF Rect.IntersectsWith інклюзивний: дотик по краю вважається перетином (як у старому коді).
        Assert.True(WindowPlacement.IsUsable(new Rect(1920, 0, 800, 600), Screen));

    [Fact]
    public void IsUsable_JustBeyondEdge_False() =>
        Assert.False(WindowPlacement.IsUsable(new Rect(1921, 0, 800, 600), Screen));
}
