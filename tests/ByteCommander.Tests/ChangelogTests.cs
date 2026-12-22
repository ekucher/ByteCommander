using ByteCommander.Dialogs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

public sealed class ChangelogTests
{
    /// <summary>Нову версію не можна випустити без опису: інакше «Що нового» показувало б попередню.</summary>
    [Fact]
    public void NewestRelease_IsTheVersionOfTheProgram_AndIsDescribed()
    {
        var releases = Changelog.Load();

        Assert.Equal(AboutWindow.AppVersion, releases[0].Version);
        Assert.All(releases, r =>
        {
            Assert.NotEmpty(r.Date);
            Assert.Contains(r.Lines, l => l.Kind == ChangeKind.Item);
            Assert.DoesNotContain(r.Lines, l => l.Text.Contains('`') || l.Text.Contains("**"));
        });
        Assert.Equal(releases.OrderByDescending(r => Version.Parse(r.Version)), releases);
    }

    [Fact]
    public void Parse_KeepsHeadingsItemsAndText_AndSkipsTheIntroduction()
    {
        var release = Assert.Single(Changelog.Parse("# Зміни\r\n\r\nвступ\r\n\r\n## 1.2.3 — 01.02.2026\r\n\r\nАбзац.\r\n\r\n**Нове**\r\n- файл `a.txt`\r\n"));

        Assert.Equal(("1.2.3", "01.02.2026"), (release.Version, release.Date));
        Assert.Equal([new(ChangeKind.Text, "Абзац."), new(ChangeKind.Heading, "Нове"), new(ChangeKind.Item, "файл a.txt")], release.Lines);
    }
}
