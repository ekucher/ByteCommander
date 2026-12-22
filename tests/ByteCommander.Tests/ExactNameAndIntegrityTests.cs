using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using ByteCommander.Core.Compare;
using ByteCommander.Platform.Windows;
using ByteCommander.Core.Common;
using ByteCommander.Services;
using static ByteCommander.Tests.TestWorkspace;

namespace ByteCommander.Tests;

/// <summary>Імена з крапкою чи пробілом у кінці, пошкоджені тексти й архіви, недоступні каталоги в ZIP.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class ExactNameAndIntegrityTests(TestWorkspace ws)
{
    static string Raw(string path) => @"\\?\" + path;

    /// <summary>Каталог зі звичайним файлом «a» та сусідом з незвичайним іменем.</summary>
    (string d, string src, string listed) Pair(string name, string odd)
    {
        var d = ws.Fresh(name);
        var src = Path.Combine(d, "src");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(Path.Combine(d, "dst"));
        File.WriteAllText(Path.Combine(src, "a"), "NEIGHBOUR");
        File.WriteAllText(Raw(Path.Combine(src, odd)), "ODD");
        var listed = new DirectoryInfo(src).GetFiles().Single(f => f.Name == odd).FullName;
        return (d, src, listed);
    }

    static void Cleanup(string d)
    {
        foreach (var f in Directory.EnumerateFiles(Raw(d), "*", SearchOption.AllDirectories)) File.Delete(f);
        Directory.Delete(Raw(d), true);
    }

    [Theory]
    [InlineData("a.", false)]
    [InlineData("a ", false)]
    [InlineData("a.", true)]
    [InlineData("a ", true)]
    public void DeletePermanent_RemovesExactlyTheOddFile(string odd, bool viaPanelPath)
    {
        var (d, src, listed) = Pair($"odd-del-{odd.Length}-{(int)odd[1]}-{viaPanelPath}", odd);
        var op = Op(ConflictChoice.Cancel);

        op.DeletePermanent([viaPanelPath ? ExactPath.Exact(listed) : listed], default);

        Assert.Empty(op.Errors);
        Assert.Equal("NEIGHBOUR", File.ReadAllText(Path.Combine(src, "a")));
        Assert.False(File.Exists(Raw(Path.Combine(src, odd))));
        Cleanup(d);
    }

    [Theory]
    [InlineData("a.", false, false)]
    [InlineData("a ", false, false)]
    [InlineData("a.", true, false)]
    [InlineData("a ", true, false)]
    [InlineData("a.", true, true)]
    [InlineData("a.", false, true)]
    public void Transfer_TakesTheOddFile_AndKeepsItsName(string odd, bool move, bool otherVolume)
    {
        var (d, src, listed) = Pair($"odd-tr-{(int)odd[1]}-{move}-{otherVolume}", odd);
        var dst = Path.Combine(d, "dst");
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer([listed], ExactPath.AsDirTarget(otherVolume ? ws.ViaOtherVolume(dst) : dst), move, default);

        Assert.Empty(op.Errors);
        Assert.Equal("NEIGHBOUR", File.ReadAllText(Path.Combine(src, "a")));
        Assert.Equal("ODD", File.ReadAllText(Raw(Path.Combine(dst, odd))));
        Assert.False(File.Exists(Path.Combine(dst, "a")));
        Assert.Equal(!move, File.Exists(Raw(Path.Combine(src, odd))));
        Cleanup(d);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Transfer_DirectoryWithBothNames_KeepsBoth(bool move)
    {
        var d = ws.Fresh($"odd-dir-{move}");
        var box = Path.Combine(d, "src", "box.");
        Directory.CreateDirectory(Raw(box));
        Directory.CreateDirectory(Path.Combine(d, "src", "box"));
        File.WriteAllText(Path.Combine(d, "src", "box", "other"), "OTHER");
        File.WriteAllText(Raw(box + @"\a"), "NEIGHBOUR");
        File.WriteAllText(Raw(box + @"\a."), "ODD");
        var listed = new DirectoryInfo(Path.Combine(d, "src")).GetDirectories().Single(x => x.Name == "box.").FullName;
        var dst = Path.Combine(d, "dst");
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer([listed], ExactPath.AsDirTarget(dst), move, default);

        Assert.Empty(op.Errors);
        Assert.Equal("ODD", File.ReadAllText(Raw(Path.Combine(dst, "box.") + @"\a.")));
        Assert.Equal("NEIGHBOUR", File.ReadAllText(Raw(Path.Combine(dst, "box.") + @"\a")));
        Assert.False(Directory.Exists(Path.Combine(dst, "box")));
        Assert.Equal("OTHER", File.ReadAllText(Path.Combine(d, "src", "box", "other")));
        Assert.Equal(!move, Directory.Exists(Raw(box)));
        Cleanup(d);
    }

    [Fact]
    public void Pack_UsesTheOddFileContent()
    {
        var (d, src, _) = Pair("odd-zip", "a.");
        var zip = Path.Combine(d, "a.zip");
        var op = Op(ConflictChoice.Cancel);

        op.Pack([src], zip, default);

        Assert.Empty(op.Errors);
        using (var a = ZipFile.OpenRead(zip))
        {
            string Read(string name) { using var r = new StreamReader(a.GetEntry(name)!.Open()); return r.ReadToEnd(); }
            Assert.Equal("ODD", Read("src/a."));
            Assert.Equal("NEIGHBOUR", Read("src/a"));
        }
        Cleanup(d);
    }

    [Fact]
    public async Task FolderCompare_ComparesOddFilesThemselves()
    {
        var (d, src, _) = Pair("odd-cmp", "a.");
        var dst = Path.Combine(d, "dst");
        File.WriteAllText(Path.Combine(dst, "a"), "NEIGHBOUR");
        File.WriteAllText(Raw(Path.Combine(dst, "a.")), "XXX");

        var root = await LocalCompare.RunAsync(src, dst, new(true));

        Assert.Equal(EntryStatus.Same, root.Children.Single(c => c.Name == "a").Status);
        Assert.Equal(EntryStatus.Different, root.Children.Single(c => c.Name == "a.").Status);
        Cleanup(d);
    }

    [Fact]
    public void Recycle_RefusesOddName_AndDeletesNothing()
    {
        var (d, src, listed) = Pair("odd-recycle", "a.");

        var rc = NativeMethods.Recycle([ExactPath.Exact(listed)]);

        Assert.Equal(NativeMethods.RecycleUnsupportedName, rc);
        Assert.True(File.Exists(Path.Combine(src, "a")));
        Assert.True(File.Exists(Raw(Path.Combine(src, "a."))));
        Cleanup(d);
    }

    [Theory]
    [InlineData(@"C:\a\b", false)]
    [InlineData(@"C:\a\..\b", false)]
    [InlineData(@"C:\a.\b", true)]
    [InlineData(@"C:\a \b", true)]
    [InlineData(@"\\server\share\x.", true)]
    public void Exact_AddsPrefixOnlyWhenNeeded(string path, bool needed)
    {
        var exact = ExactPath.Exact(path);

        Assert.Equal(needed, exact.StartsWith(@"\\?\"));
        Assert.Equal(path, ExactPath.Plain(exact));
    }

    [Fact]
    public void NormalizeDir_KeepsOddDirectory_AndDropsNeedlessPrefix()
    {
        Assert.Equal(@"\\?\C:\a\b ", ExactPath.NormalizeDir(@"\\?\C:\a\b "));
        Assert.Equal(@"C:\a", ExactPath.NormalizeDir(@"\\?\C:\a"));
        Assert.Equal(@"C:\a", ExactPath.NormalizeDir("  C:\\a  "));
    }

    // ------------------------------------------------------------------ пошкоджений текст

    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x61, 0xFF, 0x62 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x61, 0x00, 0x62 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0xD8, 0x61, 0x00 })]
    public void DamagedText_IsNotSavedWithoutConsent(byte[] original)
    {
        var path = Path.Combine(ws.Fresh($"lossy-{original.Length}-{original[3]}"), "f.txt");
        File.WriteAllBytes(path, original);
        var (text, enc) = TextEncodings.Decode(File.ReadAllBytes(path));
        Assert.False(TextEncodings.IsLossless(original, enc));
        var item = new PendingText(path, text, enc, FileStamp.Of(path), Lossy: true);

        var silent = TextSave.Run([item], _ => false, (_, _) => false);
        var refused = TextSave.Run([item], _ => false, (_, _) => false, _ => false);
        Assert.Equal(original, File.ReadAllBytes(path));
        var agreed = TextSave.Run([item], _ => false, (_, _) => false, _ => true);

        Assert.True(silent.Canceled && refused.Canceled);
        Assert.True(agreed.Completed);
    }

    [Theory]
    [InlineData("utf-8", true)]
    [InlineData("utf-8", false)]
    [InlineData("utf-16", true)]
    public void SoundText_IsLossless(string name, bool bom)
    {
        Encoding enc = name == "utf-8" ? new UTF8Encoding(bom) : new UnicodeEncoding(false, bom);
        var bytes = TextEncodings.Encode("Привіт 😀\r\nсвіт", enc);

        Assert.True(TextEncodings.IsLossless(bytes, enc));
        // Вибране вручну кодування з BOM для файлу без BOM — не пошкодження.
        Assert.True(TextEncodings.IsLossless(TextEncodings.Encode("abc", new UTF8Encoding(false)), new UTF8Encoding(true)));
    }

    // ------------------------------------------------------------------ ZIP

    [Fact]
    public void Crc32_MatchesTheOneZipStores()
    {
        var d = ws.Fresh("crc");
        var random = new Random(3);
        var zip = Path.Combine(d, "a.zip");
        var sizes = new[] { 0, 1, 7, 8, 9, 1000, 65537 };
        var data = sizes.Select(n => { var b = new byte[n]; random.NextBytes(b); return b; }).ToArray();
        using (var a = ZipFile.Open(zip, ZipArchiveMode.Create))
            for (int i = 0; i < data.Length; i++) { using var s = a.CreateEntry("f" + i).Open(); s.Write(data[i]); }

        using var read = ZipFile.OpenRead(zip);
        for (int i = 0; i < data.Length; i++)
        {
            var crc = new Crc32();
            crc.Append(data[i].AsSpan(0, data[i].Length / 3));
            crc.Append(data[i].AsSpan(data[i].Length / 3));
            Assert.Equal(read.GetEntry("f" + i)!.Crc32, crc.Value);
        }
    }

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public void Unpack_CorruptedEntry_KeepsExistingFile(CompressionLevel level)
    {
        var d = ws.Fresh($"corrupt-{level}");
        var zip = Path.Combine(d, "a.zip");
        using (var a = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(a.CreateEntry("f", level).Open());
            for (int i = 0; i < 2000; i++) w.Write($"рядок {i} {i * 7919 % 1009}\n");
        }
        var bytes = File.ReadAllBytes(zip);
        int start = 30 + BitConverter.ToUInt16(bytes, 26) + BitConverter.ToUInt16(bytes, 28);
        bytes[start + 200] ^= 0x01;
        File.WriteAllBytes(zip, bytes);
        var dst = Path.Combine(d, "dst");
        Directory.CreateDirectory(dst);
        File.WriteAllText(Path.Combine(dst, "f"), "GOOD OLD");
        var op = Op(ConflictChoice.Overwrite);

        op.Unpack([zip], dst, default);

        Assert.Single(op.Errors);
        Assert.Equal("GOOD OLD", File.ReadAllText(Path.Combine(dst, "f")));
        Assert.True(NoTempFiles(d));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pack_InaccessibleDirectory_IsReported(bool replacing)
    {
        var d = ws.Fresh($"closed-{replacing}");
        var closed = Path.Combine(d, "src", "closed");
        Directory.CreateDirectory(closed);
        File.WriteAllText(Path.Combine(d, "src", "a"), "A");
        File.WriteAllText(Path.Combine(closed, "f"), "F");
        var zip = Path.Combine(d, "out.zip");
        if (replacing) File.WriteAllText(zip, "OLD ARCHIVE");
        var info = new DirectoryInfo(closed);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(rule);
        info.SetAccessControl(acl);
        var op = Op(ConflictChoice.Overwrite);
        try
        {
            if (replacing)
            {
                var ex = Assert.Throws<IOException>(() => op.Pack([Path.Combine(d, "src")], zip, default));
                Assert.Contains("closed", ex.Message);
                Assert.Equal("OLD ARCHIVE", File.ReadAllText(zip));
            }
            else
            {
                op.Pack([Path.Combine(d, "src")], zip, default);
                Assert.Contains("closed", Assert.Single(op.Errors));
            }
        }
        finally
        {
            acl.RemoveAccessRule(rule);
            info.SetAccessControl(acl);
        }
    }
}
