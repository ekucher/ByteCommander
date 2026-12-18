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
}
