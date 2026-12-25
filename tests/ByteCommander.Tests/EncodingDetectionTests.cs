using System.Text;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Автовизначення «UTF-8 чи Windows-1251», коли бачимо лише початок файлу, і коли файл читається цілком.</summary>
public sealed class EncodingDetectionTests : IDisposable
{
    const int Probe = 64 * 1024;

    readonly string dir = Path.Combine(Path.GetTempPath(), "ByteCommander.Tests", "enc-" + Guid.NewGuid().ToString("N")[..8]);

    public EncodingDetectionTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Directory.CreateDirectory(dir);
    }

    public void Dispose() => Directory.Delete(dir, true);

    static string Name(byte[] head, bool truncated) => TextEncodings.NameOf(TextEncodings.Detect(head, truncated));

    ViewerDocument Document(byte[] bytes, bool edit)
    {
        var p = Path.Combine(dir, Guid.NewGuid().ToString("N")[..8] + ".txt");
        File.WriteAllBytes(p, bytes);
        return new ViewerDocument(p, edit);
    }

    [Theory]
    [InlineData("і")]    // 2 байти
    [InlineData("€")]    // 3 байти
    [InlineData("😀")]   // 4 байти
    public void Truncated_Utf8_CutAtAnyByte_IsUtf8(string symbol)
    {
        var bytes = Encoding.UTF8.GetBytes("ab" + string.Concat(Enumerable.Repeat(symbol, 8)));

        for (int cut = 0; cut <= bytes.Length; cut++)
            Assert.Equal((cut, "UTF-8"), (cut, Name(bytes[..cut], truncated: true)));
    }

    [Theory]
    [InlineData("і")]
    [InlineData("€")]
    [InlineData("😀")]
    public void NotTruncated_IncompleteSymbolAtEnd_Is1251(string symbol)
    {
        var whole = Encoding.UTF8.GetBytes(symbol);

        for (int keep = 1; keep < whole.Length; keep++)
        {
            byte[] bytes = [(byte)'a', .. whole[..keep]];
            Assert.Equal((keep, "Windows-1251"), (keep, Name(bytes, truncated: false)));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0x61, 0x62, 0x63, 0xCF, 0xF0, 0xE8, 0xE2 })]   // «abcПрив» у 1251: помилка в останніх 4 байтах
    [InlineData(new byte[] { 0xCF, 0xF0, 0xE8, 0xE2, 0x61, 0x62, 0x63, 0x64 })]
    [InlineData(new byte[] { 0x61, 0x80 })]                                 // байт продовження без початку
    [InlineData(new byte[] { 0x61, 0xE0, 0x80 })]                           // неможливий початок 3-байтового символу
    public void Truncated_InvalidUtf8_Is1251(byte[] head) =>
        Assert.Equal("Windows-1251", Name(head, truncated: true));

    [Fact]
    public void Truncated_WithBom_IsRecognisedByBom()
    {
        Assert.Equal("UTF-8 BOM", Name([0xEF, 0xBB, 0xBF, 0xD1], truncated: true));
        Assert.Equal("UTF-16 LE", Name([0xFF, 0xFE, 0x41], truncated: true));
        Assert.Equal("UTF-16 BE", Name([0xFE, 0xFF, 0x00], truncated: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Document_Utf8LongerThanProbe_IsUtf8(bool edit)
    {
        var text = new string('a', Probe - 5) + new string('і', 100);
        var bytes = Encoding.UTF8.GetBytes(text);
        var doc = Document(bytes, edit);

        doc.Probe();

        Assert.Equal("UTF-8", TextEncodings.NameOf(doc.Encoding));
        Assert.Equal(text, doc.LoadText());
        Assert.False(doc.Lossy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Document_1251_CyrillicOnlyAfterProbe_Is1251(bool edit)
    {
        var cp1251 = Encoding.GetEncoding(1251);
        var text = new string('a', Probe + 10) + "привіт";
        var bytes = cp1251.GetBytes(text);
        var doc = Document(bytes, edit);

        var probe = doc.Probe();

        // Probe (UI-потік, також для hex) далі 64 КБ не дивиться; остаточне кодування — з прочитаного LoadText.
        Assert.Equal(Probe, probe.Head.Length);
        Assert.Equal("UTF-8", TextEncodings.NameOf(doc.Encoding));
        Assert.Equal(text, doc.LoadText());
        Assert.Equal("Windows-1251", TextEncodings.NameOf(doc.Encoding));
        Assert.False(doc.Lossy);
    }

    [Fact]
    public void Document_FollowedSmallFile_IsJudgedByWholeContent()
    {
        var doc = Document(Encoding.GetEncoding(1251).GetBytes(new string('a', Probe + 10) + "привіт"), edit: false);
        doc.Probe();

        doc.DetectFromContent();

        Assert.Equal("Windows-1251", TextEncodings.NameOf(doc.Encoding));
    }

    [Fact]
    public void Document_ChosenEncoding_IsKeptByContentDetection()
    {
        var doc = Document(Encoding.GetEncoding(1251).GetBytes("привіт"), edit: false);
        doc.ChooseEncoding(new UTF8Encoding(false));
        doc.Probe();

        doc.LoadText();
        doc.DetectFromContent();

        Assert.Equal("UTF-8", TextEncodings.NameOf(doc.Encoding));
    }

    [Fact]
    public void Document_LargeViewerFile_IsJudgedByProbeOnly()
    {
        // Неповний символ на межі фрагмента, а далі — невалідний байт: великий файл цілком не читається.
        var bytes = new byte[ViewerDocument.MaxTextBoxBytes + 1];
        Array.Fill(bytes, (byte)'a');
        Encoding.UTF8.GetBytes("іііі").CopyTo(bytes, Probe - 5);
        bytes[Probe + 100] = 0xFF;
        var doc = Document(bytes, edit: false);

        var probe = doc.Probe();
        doc.DetectFromContent();

        Assert.Equal(Probe, probe.Head.Length);
        Assert.Equal("UTF-8", TextEncodings.NameOf(doc.Encoding));
    }

    [Theory]
    [InlineData("і")]
    [InlineData("€")]
    [InlineData("😀")]
    public void NotTruncated_IncompleteTailAfterMultibyteText_IsUtf8(string symbol)
    {
        var whole = Encoding.UTF8.GetBytes(symbol);

        for (int keep = 1; keep < whole.Length; keep++)
        {
            byte[] bytes = [.. Encoding.UTF8.GetBytes("ї abc "), .. whole[..keep]];
            Assert.Equal((keep, "UTF-8"), (keep, Name(bytes, truncated: false)));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0xD1, 0x96, 0xE0, 0x80 })]         // після «і» — неможливий початок символу
    [InlineData(new byte[] { 0xD1, 0x96, 0xCF, 0xF0, 0xD1 })]   // після «і» — байти 1251, хвіст схожий на неповний
    public void NotTruncated_InvalidBytesAfterMultibyteText_Is1251(byte[] bytes) =>
        Assert.Equal("Windows-1251", Name(bytes, truncated: false));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Document_GrowingUtf8Log_WithCutLastLetter_IsUtf8(bool edit)
    {
        var bytes = Encoding.UTF8.GetBytes(new string('ж', Probe))[..^1];
        var doc = Document(bytes, edit);

        doc.Probe();
        doc.LoadText();

        Assert.Equal("UTF-8", TextEncodings.NameOf(doc.Encoding));
        Assert.Equal(edit, doc.Lossy);
    }

    [Fact]
    public void Editor_FileGrownAfterProbe_IsReadWholeAndSaveKeepsTheAddition()
    {
        var doc = Document("перший\n"u8.ToArray(), edit: true);
        doc.Probe();
        File.AppendAllText(doc.Path, "другий\n");

        var text = doc.LoadText();
        var outcome = TextSave.Run([doc.Pending(text)], _ => false, (_, _) => false);

        Assert.True(outcome.Completed);
        Assert.Equal("перший\nдругий\n", File.ReadAllText(doc.Path));
    }

    [Fact]
    public void Editor_FileGrownBeyondLimitAfterProbe_IsNotLoaded_AndSaveAsks()
    {
        var doc = Document("abc"u8.ToArray(), edit: true);
        doc.Probe();
        using (var fs = File.OpenWrite(doc.Path)) fs.SetLength(ViewerDocument.MaxTextBoxBytes + 1);

        Assert.ThrowsAny<IOException>(() => doc.LoadText());
        var asked = false;
        var outcome = TextSave.Run([doc.Pending("")], _ => { asked = true; return false; }, (_, _) => false);

        Assert.True(asked);
        Assert.True(outcome.Canceled);
    }
}
