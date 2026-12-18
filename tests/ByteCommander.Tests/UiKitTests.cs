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
        Assert.Equal(expected, Util.EscapeAccess(input));
    }
}
