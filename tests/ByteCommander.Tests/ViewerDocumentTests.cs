using System.Text;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Документ переглядача / редактора: кодування, втрати, знімок файлу й збереження.</summary>
public sealed class ViewerDocumentTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "ByteCommander.Tests", "vd-" + Guid.NewGuid().ToString("N")[..8]);

    public ViewerDocumentTests()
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

    static bool Never(string path) => throw new Xunit.Sdk.XunitException("не мало питати про " + path);
    static bool NeverUtf8(string path, string bad) => throw new Xunit.Sdk.XunitException("не мало питати про кодування");

    [Fact]
    public void Probe_DetectsEncoding_AndReportsLength()
    {
        var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("привіт")).ToArray();
        var doc = new ViewerDocument(Write("bom.txt", bytes), edit: false);

        var probe = doc.Probe();

        Assert.Equal(bytes.Length, probe.Length);
        Assert.Equal(bytes, probe.Head);
        Assert.False(probe.LooksBinary);
        Assert.Equal("utf-8", doc.Encoding.WebName);
        Assert.False(doc.EncodingChosen);
    }

    [Fact]
    public void Probe_BinaryHead_LooksBinary()
    {
        var doc = new ViewerDocument(Write("bin.dat", [1, 2, 0, 0, 3, 0, 4, 0, 0, 5]), edit: false);

        Assert.True(doc.Probe().LooksBinary);
    }

    [Fact]
    public void Probe_ChosenEncoding_IsNotOverriddenByDetection()
    {
        var doc = new ViewerDocument(Write("a.txt", Encoding.UTF8.GetBytes("привіт")), edit: false);
        var cp1251 = Encoding.GetEncoding(1251);

        Assert.True(doc.ChooseEncoding(cp1251));
        doc.Probe();

        Assert.True(doc.EncodingChosen);
        Assert.Equal(1251, doc.Encoding.CodePage);
    }

    [Fact]
    public void Probe_EditorRejectsTooLargeFile_WithoutReading()
    {
        var p = Path.Combine(dir, "big.txt");
        using (var fs = File.Create(p)) fs.SetLength(ViewerDocument.MaxTextBoxBytes + 1);

        var edit = new ViewerDocument(p, edit: true).Probe();
        var view = new ViewerDocument(p, edit: false).Probe();

        Assert.True(edit.TooLargeForEditor);
        Assert.Empty(edit.Head);
        Assert.False(view.TooLargeForEditor);
        Assert.Equal(64 * 1024, view.Head.Length);
    }

    [Fact]
    public void LoadText_Editor_MarksLossyOnlyWhenBytesAreLost()
    {
        var bad = new byte[] { (byte)'a', 0xFF, (byte)'b' };
        var lossy = new ViewerDocument(Write("bad.txt", bad), edit: true);
        lossy.ChooseEncoding(new UTF8Encoding(false));
        lossy.Probe();
        lossy.LoadText(bad.Length);

        var clean = new ViewerDocument(Write("ok.txt", "abc"u8.ToArray()), edit: true);
        clean.Probe();
        clean.LoadText(3);

        var viewer = new ViewerDocument(Write("bad2.txt", bad), edit: false);
        viewer.ChooseEncoding(new UTF8Encoding(false));
        viewer.Probe();
        viewer.LoadText(bad.Length);

        Assert.True(lossy.Lossy);
        Assert.False(clean.Lossy);
        Assert.False(viewer.Lossy);
    }

    [Fact]
    public void LoadText_TakesStampBeforeReading_SoLaterChangeIsNoticed()
    {
        var p = Write("s.txt", "old"u8.ToArray());
        var doc = new ViewerDocument(p, edit: true);
        doc.Probe();

        var text = doc.LoadText(3);
        Assert.Equal("old", text);
        Assert.Equal(FileStamp.Of(p), doc.LoadedStamp);

        File.WriteAllText(p, "changed by someone");
        var asked = false;
        var outcome = TextSave.Run([doc.Pending("mine")], _ => { asked = true; return false; }, NeverUtf8);

        Assert.True(asked);
        Assert.True(outcome.Canceled);
        Assert.Equal("changed by someone", File.ReadAllText(p));
    }

    [Fact]
    public void MarkEdited_OnlyInEditor_AndOnlyOnce()
    {
        var viewer = new ViewerDocument(Write("v.txt", "x"u8.ToArray()), edit: false);
        var editor = new ViewerDocument(Write("e.txt", "x"u8.ToArray()), edit: true);

        Assert.False(viewer.MarkEdited());
        Assert.False(viewer.Dirty);
        Assert.True(editor.MarkEdited());
        Assert.False(editor.MarkEdited());
        Assert.True(editor.Dirty);
    }

    [Fact]
    public void ChooseEncoding_AsksToReload_OnlyWhenNotDirty()
    {
        var doc = new ViewerDocument(Write("c.txt", "x"u8.ToArray()), edit: true);

        Assert.True(doc.ChooseEncoding(Encoding.GetEncoding(1251)));
        doc.MarkEdited();
        Assert.False(doc.ChooseEncoding(Encoding.UTF8));
        Assert.True(doc.EncodingChosen);
    }

    [Fact]
    public void Save_ThenMarkSaved_ClearsDirtyAndLossy_AndAllowsNextSaveWithoutQuestions()
    {
        var bad = new byte[] { (byte)'a', 0xFF, (byte)'b' };
        var p = Write("save.txt", bad);
        var doc = new ViewerDocument(p, edit: true);
        doc.ChooseEncoding(new UTF8Encoding(false));
        doc.Probe();
        doc.LoadText(bad.Length);
        doc.MarkEdited();
        Assert.True(doc.Lossy);

        var first = TextSave.Run([doc.Pending("новий")], Never, NeverUtf8, _ => true);
        Assert.True(first.Completed);
        doc.MarkSaved(first.Saved[0]);

        Assert.False(doc.Dirty);
        Assert.False(doc.Lossy);
        Assert.True(doc.EncodingChosen);
        Assert.Equal(first.Saved[0].Stamp, doc.LoadedStamp);

        var second = TextSave.Run([doc.Pending("ще новіший")], Never, NeverUtf8);
        Assert.True(second.Completed);
        Assert.Equal("ще новіший", File.ReadAllText(p));
    }

    [Theory]
    [InlineData("a.PNG", true)]
    [InlineData("b.jpeg", true)]
    [InlineData("c.txt", false)]
    [InlineData("noext", false)]
    public void IsImage_ByExtension(string name, bool expected) =>
        Assert.Equal(expected, ViewerDocument.IsImage(name));

    [Fact]
    public void ImageNeighbor_IsNaturalOrder_AndWrapsAround()
    {
        var a = Write("img2.png", [0]);
        var b = Write("img10.png", [0]);
        Write("notes.txt", [0]);

        Assert.Equal(b, ImageFiles.Neighbor(a, 1));
        Assert.Equal(a, ImageFiles.Neighbor(b, 1));
        Assert.Equal(b, ImageFiles.Neighbor(a, -1));
    }
}
