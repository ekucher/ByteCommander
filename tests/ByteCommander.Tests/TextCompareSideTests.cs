using System.Text;
using ByteCommander.Compare;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Одна сторона текстового порівняння: читання, кодування, байти для порівняння й збереження.</summary>
public sealed class TextCompareSideTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "ByteCommander.Tests", "tcs-" + Guid.NewGuid().ToString("N")[..8]);

    public TextCompareSideTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Directory.CreateDirectory(dir);
    }

    public void Dispose() => Directory.Delete(dir, true);

    string Write(string name, byte[] bytes)
    {
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    static byte[] Utf8Bom(string text) => new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(text)).ToArray();

    [Fact]
    public void Load_Utf8Bom_DecodesTextAndKeepsEncoding()
    {
        var side = TextCompareSide.Load(Write("bom.txt", Utf8Bom("a\r\nб")));

        Assert.Equal(["a", "б"], side.Text.Lines);
        Assert.Equal(["\r\n", ""], side.Text.Endings);
        Assert.Equal(65001, side.Encoding.CodePage);
        Assert.Equal(3, side.Encoding.GetPreamble().Length);
        Assert.False(side.Dirty);
        Assert.False(side.Lossy);
    }

    [Fact]
    public void Load_Utf16Bom_DecodesText()
    {
        var bytes = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("x\ny")).ToArray();
        var side = TextCompareSide.Load(Write("u16.txt", bytes));

        Assert.Equal(["x", "y"], side.Text.Lines);
        Assert.True(TextEncodings.IsUtf16(side.Encoding));
    }

    [Fact]
    public void CurrentBytes_Unchanged_ReturnsFileBytesExactly()
    {
        var bytes = Utf8Bom("a\r\nb\nc");
        var side = TextCompareSide.Load(Write("same.txt", bytes));

        Assert.Equal(bytes, side.CurrentBytes());
    }

    [Fact]
    public void CurrentBytes_Changed_ReturnsEncodedText()
    {
        var side = TextCompareSide.Load(Write("chg.txt", Utf8Bom("a\r\nb")));

        side.Text.Lines[0] = "Z";
        side.MarkDirty();

        Assert.True(side.Dirty);
        Assert.Equal(TextEncodings.Encode("Z\r\nb", side.Encoding), side.CurrentBytes());
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, side.CurrentBytes()[..3]);
    }

    [Fact]
    public void MarkSaved_ClearsDirtyAndLossy_AndTakesNewOriginal()
    {
        var path = Write("save.txt", Encoding.UTF8.GetBytes("a\nb"));
        var side = TextCompareSide.Load(path);
        side.Text.Lines[0] = "Q";
        side.MarkDirty();
        side.MarkLossy();
        var newEnc = new UTF8Encoding(true);

        side.MarkSaved(new SavedText(path, newEnc, 0, FileStamp.Of(path)));

        Assert.False(side.Dirty);
        Assert.False(side.Lossy);
        Assert.Same(newEnc, side.Encoding);
        Assert.Equal(TextEncodings.Encode("Q\nb", newEnc), side.CurrentBytes());
    }

    [Fact]
    public void Pending_CarriesPathTextEncodingAndLossy()
    {
        var path = Write("pend.txt", Encoding.UTF8.GetBytes("a\nb"));
        var side = TextCompareSide.Load(path);
        side.MarkLossy();

        var p = side.Pending();

        Assert.Equal(path, p.Path);
        Assert.Equal("a\nb", p.Text);
        Assert.Same(side.Encoding, p.Encoding);
        Assert.True(p.Lossy);
        Assert.NotNull(p.Loaded);
    }

    [Fact]
    public void IsBinaryOrHuge_TextFalse_NulBytesTrue()
    {
        Assert.False(TextCompareSide.IsBinaryOrHuge(Write("t.txt", Encoding.UTF8.GetBytes("hello\nworld"))));
        Assert.False(TextCompareSide.IsBinaryOrHuge(Write("empty.txt", [])));
        Assert.True(TextCompareSide.IsBinaryOrHuge(Write("b.bin", [1, 2, 0, 0, 3, 0])));
    }

    [Fact]
    public void IsBinaryOrHuge_OverLimit_True()
    {
        var p = Path.Combine(dir, "huge.dat");
        using (var fs = new FileStream(p, FileMode.Create, FileAccess.Write))
            fs.SetLength(64L * 1024 * 1024 + 1);

        Assert.True(TextCompareSide.IsBinaryOrHuge(p));
    }

    [Fact]
    public void Sizes_ReturnsLengthsOfBothFiles()
    {
        var l = Write("l.txt", new byte[5]);
        var r = Write("r.txt", new byte[12]);

        Assert.Equal((5L, 12L), TextCompareSide.Sizes(l, r));
    }
}
