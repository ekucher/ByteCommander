using System.Text;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Збереження з редактора й порівняння: чужі зміни та узгодженість двох файлів.</summary>
public sealed class TextSaveTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "ByteCommander.Tests", "ts-" + Guid.NewGuid().ToString("N")[..8]);
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    public TextSaveTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Directory.CreateDirectory(dir);
    }

    public void Dispose() => Directory.Delete(dir, true);

    PendingText Loaded(string name, string newText, Encoding? encoding = null)
    {
        var p = Path.Combine(dir, name);
        File.WriteAllText(p, "ORIGINAL");
        return new PendingText(p, newText, encoding ?? Utf8, FileStamp.Of(p));
    }

    static bool Never(string path) => throw new Xunit.Sdk.XunitException("не мало питати про " + path);
    static bool NeverUtf8(string path, string bad) => throw new Xunit.Sdk.XunitException("не мало питати про кодування");

    [Fact]
    public void Unchanged_IsSavedWithoutQuestions_AndStampAllowsNextSave()
    {
        var item = Loaded("a.txt", "NEW");

        var first = TextSave.Run([item], Never, NeverUtf8);
        var second = TextSave.Run([item with { Text = "NEWER", Loaded = first.Saved[0].Stamp }], Never, NeverUtf8);

        Assert.True(second.Completed);
        Assert.Equal("NEWER", File.ReadAllText(item.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangedOnDisk_AsksBeforeOverwriting(bool agree)
    {
        var item = Loaded("a.txt", "MINE");
        File.WriteAllText(item.Path, "SOMEONE ELSE");
        string? asked = null;

        var outcome = TextSave.Run([item], p => { asked = p; return agree; }, NeverUtf8);

        Assert.Equal(item.Path, asked);
        Assert.Equal(!agree, outcome.Canceled);
        Assert.Equal(agree ? "MINE" : "SOMEONE ELSE", File.ReadAllText(item.Path));
    }

    [Fact]
    public void SameSizeLaterChange_IsNoticed()
    {
        var item = Loaded("a.txt", "MINE");
        File.WriteAllText(item.Path, "REPLACED");
        File.SetLastWriteTimeUtc(item.Path, item.Loaded!.Value.ModifiedUtc.AddSeconds(2));

        Assert.True(TextSave.Run([item], _ => false, NeverUtf8).Canceled);
    }

    [Fact]
    public void DeletedOnDisk_Asks()
    {
        var item = Loaded("a.txt", "MINE");
        File.Delete(item.Path);

        Assert.True(TextSave.Run([item], _ => false, NeverUtf8).Canceled);
        Assert.False(File.Exists(item.Path));
    }

    [Fact]
    public void RefusalForSecondFile_LeavesFirstUnchanged()
    {
        var left = Loaded("left.txt", "NEW LEFT");
        var right = Loaded("right.txt", "emoji \U0001F600", TextEncodings.CodePage(1251));

        var outcome = TextSave.Run([left, right], Never, (_, _) => false);

        Assert.True(outcome.Canceled);
        Assert.Empty(outcome.Saved);
        Assert.Equal("ORIGINAL", File.ReadAllText(left.Path));
        Assert.Equal("ORIGINAL", File.ReadAllText(right.Path));
    }

    [Fact]
    public void WriteFailureOfSecondFile_ReportsWhatWasSaved()
    {
        var left = Loaded("left.txt", "NEW LEFT");
        var right = Loaded("right.txt", "NEW RIGHT");

        SaveOutcome outcome;
        using (new FileStream(right.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            outcome = TextSave.Run([left, right], Never, NeverUtf8);

        Assert.False(outcome.Completed);
        Assert.Equal(right.Path, outcome.FailedPath);
        Assert.Equal(left.Path, Assert.Single(outcome.Saved).Path);
        Assert.Equal("ORIGINAL", File.ReadAllText(right.Path));
    }
}
