using ByteCommander.Core.Navigation;

namespace ByteCommander.Core.Tests;

/// <summary>
/// Історія переходів вкладки. Поведінку знято з FilePanel.Navigate (addHistory), HistoryStep і фолбеків.
/// Делегат переходу подається тестом, тож диск не використовується.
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
    public void Visit_RemotePathsDifferingOnlyByCase_AreDifferentDirectories()
    {
        var h = new NavigationHistory();
        h.Visit("sftp://u@host/a");

        h.Visit("sftp://u@host/A");

        Assert.True(h.CanGoBack);
        Assert.Equal("sftp://u@host/A", h.Current);
    }

    [Fact]
    public void Visit_LocalPathsDifferingOnlyByCase_AreSameDirectory()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\Data");

        h.Visit(@"C:\DATA");

        Assert.False(h.CanGoBack);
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
    public void Peek_FindsTheTargetWithoutMoving()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Visit(@"C:\c");

        Assert.Equal(@"C:\b", h.PeekBack(1));
        Assert.Equal(@"C:\a", h.PeekBack(2));
        Assert.Null(h.PeekBack(3));
        Assert.Null(h.PeekBack(0));
        Assert.Null(h.PeekForward(1));
        Assert.Equal(@"C:\c", h.Current);

        h.Back(Always);
        h.Back(Always);
        Assert.Equal(@"C:\b", h.PeekForward(1));
        Assert.Equal(@"C:\c", h.PeekForward(2));
    }

    [Fact]
    public void Back_SkipsFailedNavigationAndDropsIt()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Visit(@"C:\c");

        var result = h.Back(p => p != @"C:\b");

        Assert.Equal(@"C:\a", result);
        Assert.Equal(@"C:\a", h.Current);
        Assert.False(h.CanGoBack);
        // Невдалий «b» відкинутий, тому вперед іде лише поточний «c».
        Assert.Equal(@"C:\c", h.Forward(Always));
        Assert.Null(h.Forward(Always));
    }

    [Fact]
    public void Back_WhenNoNavigationSucceeds_ReturnsNullAndKeepsCurrent()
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
    public void Forward_SkipsFailedNavigationAndDropsIt()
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
    public void Forward_AfterPartialSkip_LandsOnFirstSuccessfulEntry()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Visit(@"C:\c");
        h.Visit(@"C:\d");
        h.Back(Always);
        h.Back(Always);
        h.Back(Always);
        // Стан: Current=a, вперед = [b, c, d] (верх — b).

        var result = h.Forward(p => p != @"C:\b");

        Assert.Equal(@"C:\c", result);
        Assert.Equal(@"C:\c", h.Current);
        // Невдалий «b» відкинуто; «a» лишився в «назад» як попередній стан.
        Assert.True(h.CanGoForward);
        Assert.Equal(@"C:\d", h.Forward(Always));
        Assert.False(h.CanGoForward);
        Assert.Equal(@"C:\c", h.Back(Always));
    }

    [Fact]
    public void BackDelegate_IsCalledPerEntryUntilSuccess()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Visit(@"C:\c");
        var attempted = new List<string>();

        h.Back(p => { attempted.Add(p); return p == @"C:\a"; });

        Assert.Equal(new[] { @"C:\b", @"C:\a" }, attempted);
    }

    [Fact]
    public void Replace_SetsCurrentWithoutTouchingStacks()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");
        h.Visit(@"C:\b");
        h.Visit(@"C:\c");
        h.Back(Always);
        // Стан: Current=b, назад=[a], вперед=[c].

        h.Replace(@"C:\parent");

        Assert.Equal(@"C:\parent", h.Current);
        Assert.True(h.CanGoBack);
        Assert.True(h.CanGoForward);
        Assert.Equal(@"C:\c", h.Forward(Always));
        // Після Forward поточний «parent» іде в «назад» (звідки й повертається).
        Assert.Equal(@"C:\parent", h.Back(Always));
        Assert.Equal(@"C:\a", h.Back(Always));
    }

    [Fact]
    public void Replace_DoesNotAddToBackStack()
    {
        var h = new NavigationHistory();
        h.Visit(@"C:\a");

        h.Replace(@"C:\b");

        Assert.False(h.CanGoBack);
        Assert.Equal(@"C:\b", h.Current);
    }

    [Fact]
    public void Replace_OnEmptyHistory_SetsCurrent()
    {
        var h = new NavigationHistory();

        h.Replace(@"C:\profile");

        Assert.Equal(@"C:\profile", h.Current);
        Assert.False(h.CanGoBack);
        Assert.False(h.CanGoForward);
    }
}
