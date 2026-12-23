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

    PendingText ReadOnly(string name, string newText)
    {
        var item = Loaded(name, newText);
        File.SetAttributes(item.Path, FileAttributes.ReadOnly | FileAttributes.Hidden);
        return item;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadOnly_AsksAndKeepsTheAttributes(bool agree)
    {
        var item = ReadOnly("a.txt", "NEW");
        string? asked = null;

        var outcome = TextSave.Run([item], Never, NeverUtf8, confirmReadOnly: p => { asked = p; return agree; });

        Assert.Equal(item.Path, asked);
        Assert.Null(outcome.Error);
        Assert.Equal(!agree, outcome.Canceled);
        Assert.Equal(agree ? "NEW" : "ORIGINAL", File.ReadAllText(item.Path));
        Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Hidden, File.GetAttributes(item.Path) & (FileAttributes.ReadOnly | FileAttributes.Hidden));
        File.SetAttributes(item.Path, FileAttributes.Normal);
    }

    [Fact]
    public void ReadOnly_AsksOnlyOnce()
    {
        var item = ReadOnly("a.txt", "NEW");
        var saved = TextSave.Run([item], Never, NeverUtf8, confirmReadOnly: _ => true).Saved[0];

        var again = TextSave.Run([item with { Text = "NEWER", Loaded = saved.Stamp, OverReadOnly = saved.OverReadOnly }], Never, NeverUtf8, confirmReadOnly: Never);

        Assert.True(again.Completed);
        Assert.Equal("NEWER", File.ReadAllText(item.Path));
        File.SetAttributes(item.Path, FileAttributes.Normal);
    }

    [Fact]
    public void ReadOnly_WithoutAnAnswerIsNotSaved()
    {
        var item = ReadOnly("a.txt", "NEW");

        Assert.True(TextSave.Run([item], Never, NeverUtf8).Canceled);

        Assert.Equal("ORIGINAL", File.ReadAllText(item.Path));
        File.SetAttributes(item.Path, FileAttributes.Normal);
    }

    /// <summary>Файл зайнятий: запис не вдався, але захист від змін лишився.</summary>
    [Fact]
    public void ReadOnly_FailedSaveKeepsTheAttribute()
    {
        var item = ReadOnly("a.txt", "NEW");
        using (new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.NotNull(TextSave.Run([item], Never, NeverUtf8, confirmReadOnly: _ => true).Error);

        Assert.True(File.GetAttributes(item.Path).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal("ORIGINAL", File.ReadAllText(item.Path));
        File.SetAttributes(item.Path, FileAttributes.Normal);
    }

    [Fact]
    public void ReadOnly_WithTwoHardLinksChangesBothNames()
    {
        var item = ReadOnly("a.txt", "NEW");
        var other = Path.Combine(dir, "b.txt");
        TestWorkspace.CreateHardLink(other, item.Path);

        Assert.True(TextSave.Run([item], Never, NeverUtf8, confirmReadOnly: _ => true).Completed);

        Assert.Equal("NEW", File.ReadAllText(other));
        Assert.True(File.GetAttributes(other).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(item.Path, FileAttributes.Normal);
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
    public void DeletedOnDisk_IsCreatedAgain()
    {
        var item = Loaded("a.txt", "MINE");
        File.Delete(item.Path);

        var outcome = TextSave.Run([item], _ => true, NeverUtf8, confirmReadOnly: Never);

        Assert.Null(outcome.Error);
        Assert.Equal("MINE", File.ReadAllText(item.Path));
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
