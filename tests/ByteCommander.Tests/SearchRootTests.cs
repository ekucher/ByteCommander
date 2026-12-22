using ByteCommander.Dialogs;

namespace ByteCommander.Tests;

/// <summary>Поле «Де шукати»: набране стає повним шляхом, як раніше його доповнював System.IO.</summary>
public sealed class SearchRootTests
{
    [Theory]
    [InlineData(@"Q:\a\", @"Q:\a")]
    [InlineData(@"Q:\", @"Q:\")]
    [InlineData("Q:/a/../b", @"Q:\b")]
    [InlineData(@"Q:\a.", @"Q:\a")]
    [InlineData(@"\\srv\share\", @"\\srv\share")]
    [InlineData(@"\\?\Q:\a.", @"\\?\Q:\a.")]
    [InlineData(@"\\?\Q:\", @"\\?\Q:\")]
    public void Root_is_made_full(string typed, string root) => Assert.Equal(root, SearchWindow.FullRoot(typed));

    [Fact]
    public void Relative_root_starts_from_the_current_folder() =>
        Assert.Equal(Path.Join(Environment.CurrentDirectory, "a"), SearchWindow.FullRoot("a"));
}
