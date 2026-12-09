using ByteCommander.Core.Navigation;

namespace ByteCommander.Tests.Core;

/// <summary>
/// Історія переходів вкладки. Поведінка зняту з FilePanel.Navigate (addHistory) і HistoryStep.
/// Доступність каталогу подається делегатом, тож диск не використовується.
/// </summary>
public sealed class NavigationHistoryTests
{
    static readonly Func<string, bool> Always = _ => true;

    [Fact]
    public void EmptyHistory_NothingToGoAndNullResults()
    {
        var h = new NavigationHistory();

        Assert.Null(h.Current);
        Assert.False(h.CanGoBack);
        Assert.False(h.CanGoForward);
        Assert.Null(h.Back(Always));
        Assert.Null(h.Forward(Always));
        Assert.Null(h.Current);
    }

    [Fact]
    public void FirstVisit_SetsCurrentWithoutHistory()
    {
        var h = new NavigationHistory();

        h.Visit(@"C:\a");

        Assert.Equal(@"C:\a", h.Current);
        Assert.False(h.CanGoBack);
    }

    [Fact]
    public void VisitBackForward_MovesThroughHistory()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Visit(@"C:\c");

        Assert.Equal(@"C:\b", h.Back(Always));
        Assert.Equal(@"C:\b", h.Current);
        Assert.True(h.CanGoBack);
        Assert.True(h.CanGoForward);

        Assert.Equal(@"C:\a", h.Back(Always));
        Assert.False(h.CanGoBack);

        Assert.Equal(@"C:\b", h.Forward(Always));
        Assert.Equal(@"C:\c", h.Forward(Always));
        Assert.Equal(@"C:\c", h.Current);
        Assert.False(h.CanGoForward);
        Assert.Null(h.Forward(Always));
    }

    [Fact]
    public void VisitAfterBack_ClearsForward()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Visit(@"C:\c");
        h.Back(Always);

        h.Visit(@"C:\d");

        Assert.False(h.CanGoForward);
        Assert.Null(h.Forward(Always));
        Assert.Equal(@"C:\d", h.Current);
        Assert.Equal(@"C:\b", h.Back(Always));
    }

    [Fact]
    public void VisitSamePathConsecutively_DoesNotDuplicateHistory()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\a");

        Assert.False(h.CanGoBack);
        Assert.Equal(@"C:\a", h.Current);
    }

    [Fact]
    public void VisitSamePathIgnoringCase_DoesNotPushHistory()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\Docs");
        h.Visit(@"c:\DOCS");

        Assert.False(h.CanGoBack);
        Assert.Equal(@"c:\DOCS", h.Current);
    }

    [Fact]
    public void VisitSamePathAfterBack_KeepsForward()
    {
        // Як у наявному коді: перехід на той самий шлях не очищає «вперед».
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Back(Always);

        h.Visit(@"C:\a");

        Assert.True(h.CanGoForward);
        Assert.Equal(@"C:\b", h.Forward(Always));
    }

    [Fact]
    public void Back_SkipsUnavailableDirectoryAndDropsIt()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Visit(@"C:\c");

        var result = h.Back(p => p != @"C:\b");

        Assert.Equal(@"C:\a", result);
        Assert.Equal(@"C:\a", h.Current);
        Assert.False(h.CanGoBack);
        // Недоступний «b» відкинутий, тому вперед іде лише поточний «c».
        Assert.Equal(@"C:\c", h.Forward(Always));
        Assert.Null(h.Forward(Always));
    }

    [Fact]
    public void Back_WhenNoAvailableDirectory_ReturnsNullAndKeepsCurrent()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");

        var result = h.Back(_ => false);

        Assert.Null(result);
        Assert.Equal(@"C:\b", h.Current);
        Assert.False(h.CanGoBack);
        Assert.False(h.CanGoForward);
    }

    [Fact]
    public void Forward_SkipsUnavailableDirectoryAndDropsIt()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Back(Always);

        Assert.Null(h.Forward(_ => false));

        Assert.Equal(@"C:\a", h.Current);
        Assert.False(h.CanGoForward);
    }

    [Fact]
    public void BackExistsCallback_ReceivesStoredPaths()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        var asked = new List<string>();

        h.Back(p => { asked.Add(p); return true; });

        Assert.Equal(new[] { @"C:\a" }, asked);
    }
}
