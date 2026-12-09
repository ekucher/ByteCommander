using System.Runtime.ExceptionServices;
using System.Windows.Controls;
using System.Windows.Documents;
using ByteCommander.Themes;

namespace ByteCommander.Tests;

/// <summary>Чисті функції UiKit, що не потребують вікон і ресурсів застосунку.</summary>
public sealed class UiKitTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("abc", "abc")]
    [InlineData("a_b", "a__b")]
    [InlineData("_a_", "__a__")]
    public void EscapeAccess_подвоює_підкреслення(string input, string expected)
    {
        Assert.Equal(expected, UiKit.EscapeAccess(input));
    }

    /// <summary>Елементи WPF вимагають STA-потоку; xUnit запускає тести в MTA.</summary>
    static void OnSta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    [Fact]
    public void FindAncestor_Null_ReturnsNull() =>
        OnSta(() => Assert.Null(UiKit.FindAncestor<Border>(null)));

    [Fact]
    public void FindAncestor_StartElementOfTheType_ReturnsItself() => OnSta(() =>
    {
        var border = new Border();

        Assert.Same(border, UiKit.FindAncestor<Border>(border));
    });

    [Fact]
    public void FindAncestor_WalksVisualTree_AndReturnsNearest() => OnSta(() =>
    {
        var text = new TextBlock();
        var inner = new Border { Child = text };
        _ = new Border { Child = inner };

        Assert.Same(inner, UiKit.FindAncestor<Border>(text));
    });

    [Fact]
    public void FindAncestor_NoSuchAncestor_ReturnsNull() => OnSta(() =>
    {
        var text = new TextBlock();
        _ = new Border { Child = text };

        Assert.Null(UiKit.FindAncestor<Button>(text));
    });

    [Fact]
    public void FindAncestor_NonVisualElement_UsesLogicalTree() => OnSta(() =>
    {
        var run = new Run("x");
        var text = new TextBlock();
        text.Inlines.Add(run);

        Assert.Same(text, UiKit.FindAncestor<TextBlock>(run));
    });
}