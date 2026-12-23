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

    [Theory]
    [InlineData(" sftp://u@h/a ", "sftp://u@h/a ")]
    [InlineData("sftp://u@h/6\"", "sftp://u@h/6\"")]
    [InlineData(" \"sftp://u@h/a\" ", "sftp://u@h/a")]
    [InlineData(" \"C:\\a b\" ", @"C:\a b")]
    public void Name_on_the_server_keeps_its_end(string typed, string expected) => Assert.Equal(expected, SearchWindow.Unquoted(typed));

    [Fact]
    public void Contents_of_a_found_folder_are_copied_once() => Assert.Equal(
        ["sftp://h/a", "sftp://h/ab/c", @"C:\x"],
        SearchWindow.Outermost(["sftp://h/a", "sftp://h/a/b", "sftp://h/ab/c", @"C:\x", @"C:\x\y\z.txt"]));

    [Fact]
    public void Relative_root_starts_from_the_current_folder() =>
        Assert.Equal(Path.Join(Environment.CurrentDirectory, "a"), SearchWindow.FullRoot("a"));
}
