using ByteCommander.Core.Common;

namespace ByteCommander.Core.Tests;

public sealed class LaunchPolicyTests
{
    [Theory]
    [InlineData("photo.png")]
    [InlineData("PHOTO.JPG")]
    [InlineData("notes.txt")]
    [InlineData("report.pdf")]
    [InlineData("clip.mp4")]
    [InlineData("a.b.c.json")]
    public void Safe_types_open_without_confirmation(string name) => Assert.False(LaunchPolicy.NeedsConfirmation(name));

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("invoice.vbe")]
    [InlineData("update.wsh")]
    [InlineData("tool.msc")]
    [InlineData("old.pif")]
    [InlineData("app.application")]
    [InlineData("x.settingcontent-ms")]
    [InlineData("macro.docm")]
    [InlineData("page.html")]
    [InlineData("vector.svg")]
    [InlineData("unknown.xyz")]
    public void Everything_else_needs_confirmation(string name) => Assert.True(LaunchPolicy.NeedsConfirmation(name));

    [Theory]
    [InlineData("README")]
    [InlineData("")]
    [InlineData("evil.vbe.")]
    [InlineData("evil.txt ")]
    [InlineData("evil.txt.vbe")]
    public void Names_without_a_clean_safe_extension_fail_closed(string name) => Assert.True(LaunchPolicy.NeedsConfirmation(name));

    [Theory]
    [InlineData(".png"), InlineData(".jpg"), InlineData(".jpeg"), InlineData(".gif"), InlineData(".bmp"), InlineData(".webp")]
    [InlineData(".ico"), InlineData(".tif"), InlineData(".tiff"), InlineData(".txt"), InlineData(".md"), InlineData(".log")]
    [InlineData(".csv"), InlineData(".json"), InlineData(".xml"), InlineData(".ini"), InlineData(".yaml"), InlineData(".yml")]
    [InlineData(".toml"), InlineData(".mp3"), InlineData(".flac"), InlineData(".wav"), InlineData(".ogg"), InlineData(".m4a")]
    [InlineData(".aac"), InlineData(".mp4"), InlineData(".m4v"), InlineData(".mkv"), InlineData(".avi"), InlineData(".mov")]
    [InlineData(".webm"), InlineData(".wmv"), InlineData(".mpg"), InlineData(".mpeg"), InlineData(".pdf")]
    public void Whole_allow_list_is_pinned(string extension) => Assert.False(LaunchPolicy.NeedsConfirmation("file" + extension));

    [Theory]
    [InlineData("dir.txt/evil.exe")]
    [InlineData("a/b/evil.vbe")]
    [InlineData("a.txt:evil.exe")]
    [InlineData("a.png:payload.vbs")]
    [InlineData("EVIL.VBE")]
    [InlineData("evil.txt..")]
    [InlineData("evil.txt. ")]
    public void Path_streams_and_trailing_dots_fail_closed(string name) => Assert.True(LaunchPolicy.NeedsConfirmation(name));

    [Theory]
    [InlineData("dir.exe/a.txt")]
    [InlineData(".gitignore.txt")]
    public void Only_the_last_extension_decides(string name) => Assert.False(LaunchPolicy.NeedsConfirmation(name));
}
