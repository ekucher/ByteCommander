using ByteCommander.Platform.Windows;

namespace ByteCommander.Tests.Platform;

/// <summary>
/// Шляхи Windows: точні шляхи (<c>\\?\</c>), нормалізація й порівняння. Очікувані значення — явні літерали,
/// зняті з попередньої реалізації (Util до винесення), а не обчислені новим кодом.
/// </summary>
public sealed class ExactPathTests
{
    static string R(char c, int count) => new(c, count);

    // ----- ParentForNewName -----

    [Theory]
    [InlineData(@"C:\a\b.txt", @"C:\a")]
    [InlineData(@"\\?\C:\a\b", @"C:\a")]
    [InlineData(@"\\?\C:\a.\b", @"\\?\C:\a.")]
    [InlineData(@"\\?\C:\a\b.", @"C:\a")]
    [InlineData(@"C:\a", @"C:\")]
    [InlineData(@"\\?\UNC\server\share\d\f", @"\\server\share\d")]
    public void ParentForNewName_KeepsExactOnlyWhenParentNeedsIt(string path, string expected) =>
        Assert.Equal(expected, ExactPath.ParentForNewName(path));

    [Fact]
    public void ParentForNewName_DriveRoot_Throws() =>
        Assert.ThrowsAny<Exception>(() => ExactPath.ParentForNewName(@"C:\"));

    // ----- PlainText -----

    [Theory]
    [InlineData(@"Access to the path '\\?\C:\a.\b' is denied.", @"Access to the path 'C:\a.\b' is denied.")]
    [InlineData(@"Шлях не знайдено. : '\\?\UNC\srv\share\d'", @"Шлях не знайдено. : '\\srv\share\d'")]
    [InlineData("Диск не готовий.", "Диск не готовий.")]
    public void PlainText_ShowsPathsWithoutDevicePrefix(string message, string expected) => Assert.Equal(expected, ExactPath.PlainText(message));

    // ----- DirectoryName -----

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\a", "a")]
    [InlineData(@"C:\a\b\", "b")]
    public void DirectoryName_MatchesDirectoryInfoName_RootKeepsDriveAndSlash(string path, string expected) =>
        Assert.Equal(expected, ExactPath.DirectoryName(path));

    // ----- NeedsExact / Exact / Plain -----

    [Theory]
    [InlineData(@"C:\a\b.txt", false, @"C:\a\b.txt", @"C:\a\b.txt")]
    [InlineData(@"C:\a\b.", true, @"\\?\C:\a\b.", @"C:\a\b.")]
    [InlineData(@"C:\a \b", true, @"\\?\C:\a \b", @"C:\a \b")]
    [InlineData(@"C:\a\..\b.", true, @"\\?\C:\a\..\b.", @"C:\a\..\b.")]
    [InlineData(@"C:\a/b/c ", true, @"\\?\C:\a\b\c ", @"C:\a/b/c ")]
    [InlineData(@"C:\a ", true, @"\\?\C:\a ", @"C:\a ")]
    [InlineData(@"C:\a.", true, @"\\?\C:\a.", @"C:\a.")]
    [InlineData(@"C:\a\...\b", true, @"\\?\C:\a\...\b", @"C:\a\...\b")]
    [InlineData(@"C:\a\.\b", false, @"C:\a\.\b", @"C:\a\.\b")]
    [InlineData(@"C:\a\..", false, @"C:\a\..", @"C:\a\..")]
    [InlineData(@"C:\a\.", false, @"C:\a\.", @"C:\a\.")]
    [InlineData(@"C:\", false, @"C:\", @"C:\")]
    [InlineData("C:", false, "C:", "C:")]
    [InlineData(@"\\server\share\dir.\f", true, @"\\?\UNC\server\share\dir.\f", @"\\server\share\dir.\f")]
    [InlineData(@"\\server\share\x", false, @"\\server\share\x", @"\\server\share\x")]
    [InlineData(@"\\?\C:\a\b.", true, @"\\?\C:\a\b.", @"C:\a\b.")]
    [InlineData(@"\\?\C:\a\b", false, @"\\?\C:\a\b", @"C:\a\b")]
    [InlineData(@"\\?\C:\a\b \", true, @"\\?\C:\a\b \", @"C:\a\b \")]
    [InlineData(@"\\?\UNC\server\share\x ", true, @"\\?\UNC\server\share\x ", @"\\server\share\x ")]
    [InlineData(@"\\?\UNC\server\share\x", false, @"\\?\UNC\server\share\x", @"\\server\share\x")]
    [InlineData(@"C:\папка.\файл ", true, @"\\?\C:\папка.\файл ", @"C:\папка.\файл ")]
    [InlineData(@"C:\Ünïcödé\日本語.txt", false, @"C:\Ünïcödé\日本語.txt", @"C:\Ünïcödé\日本語.txt")]
    [InlineData(@"C:\Ünïcödé.\日本語 ", true, @"\\?\C:\Ünïcödé.\日本語 ", @"C:\Ünïcödé.\日本語 ")]
    [InlineData(@"C:\é\café.", true, @"\\?\C:\é\café.", @"C:\é\café.")]
    // Відносні й неповні шляхи префікса не отримують, хоча крапка в кінці лишається «потребою».
    [InlineData(@"relative\a.", true, @"relative\a.", @"relative\a.")]
    [InlineData(@"rel\a", false, @"rel\a", @"rel\a")]
    [InlineData("a.", true, "a.", "a.")]
    [InlineData("x", false, "x", "x")]
    [InlineData(".", false, ".", ".")]
    [InlineData("..", false, "..", "..")]
    [InlineData(@"\a\b.", true, @"\a\b.", @"\a\b.")]
    [InlineData(@"  C:\temp\  ", true, @"  C:\temp\  ", @"  C:\temp\  ")]
    [InlineData("   ", true, "   ", "   ")]
    [InlineData("", false, "", "")]
    public void NeedsExact_Exact_Plain_Etalony(string path, bool needsExact, string exact, string plain)
    {
        Assert.Equal(needsExact, ExactPath.NeedsExact(path));
        Assert.Equal(exact, ExactPath.Exact(path));
        Assert.Equal(plain, ExactPath.Plain(path));
    }

    public static TheoryData<string, bool, string, string> LongPaths()
    {
        var long1 = @"C:\" + R('d', 120) + @"\" + R('e', 120) + @"\" + R('f', 120) + ".";
        var long2 = @"C:\" + R('ж', 130) + @"\" + R('я', 130) + " ";
        var long3 = @"\\?\C:\" + R('d', 200) + @"\" + R('e', 200);
        var long4 = @"C:\" + R('日', 150) + @"\" + R('本', 50) + ".txt";
        var long5 = @"C:\" + R('d', 180) + @"\f.";
        return new TheoryData<string, bool, string, string>
        {
            { long1, true, @"\\?\" + long1, long1 },
            { long2, true, @"\\?\" + long2, long2 },
            { long3, false, long3, @"C:\" + R('d', 200) + @"\" + R('e', 200) },
            { long4, false, long4, long4 },
            { long5, true, @"\\?\" + long5, long5 },
        };
    }

    [Theory]
    [MemberData(nameof(LongPaths))]
    public void NeedsExact_Exact_Plain_DovhiShliakhy(string path, bool needsExact, string exact, string plain)
    {
        Assert.Equal(needsExact, ExactPath.NeedsExact(path));
        Assert.Equal(exact, ExactPath.Exact(path));
        Assert.Equal(plain, ExactPath.Plain(path));
    }

    [Fact]
    public void NeedsExact_Exact_Plain_Null_Kyda()
    {
        Assert.ThrowsAny<Exception>(() => ExactPath.NeedsExact(null!));
        Assert.ThrowsAny<Exception>(() => ExactPath.Exact((string)null!));
        Assert.ThrowsAny<Exception>(() => ExactPath.Plain(null!));
    }

    [Fact]
    public void Exact_FileSystemInfo_без_змін_повертає_той_самий_об_єкт()
    {
        var dir = new DirectoryInfo(Path.GetTempPath());
        var file = new FileInfo(Path.Combine(Path.GetTempPath(), "a.txt"));

        Assert.Same(dir, ExactPath.Exact(dir));
        Assert.Same(file, ExactPath.Exact(file));
    }

    [Fact]
    public void Exact_FileSystemInfo_з_переліку_із_кінцевою_крапкою_повертає_новий_об_єкт_того_самого_типу()
    {
        var root = Path.Combine(Path.GetTempPath(), "bc-exact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(@"\\?\" + Path.Combine(root, "f."), "x");
            Directory.CreateDirectory(@"\\?\" + Path.Combine(root, "d."));

            var items = new DirectoryInfo(root).EnumerateFileSystemInfos().ToDictionary(i => i.Name);
            var file = items["f."];
            var dir = items["d."];

            var exactFile = ExactPath.Exact(file);
            var exactDir = ExactPath.Exact(dir);

            Assert.NotSame(file, exactFile);
            Assert.IsType<FileInfo>(exactFile);
            Assert.StartsWith(@"\\?\", exactFile.FullName);
            Assert.True(exactFile.Exists);
            Assert.NotSame(dir, exactDir);
            Assert.IsType<DirectoryInfo>(exactDir);
            Assert.True(exactDir.Exists);
        }
        finally
        {
            Directory.Delete(@"\\?\" + root, true);
        }
    }

    // ----- AsDirTarget / NormalizeDir -----

    [Theory]
    [InlineData(@"C:\a\b.txt", @"C:\a\b.txt\", @"C:\a\b.txt")]
    [InlineData(@"C:\a\b.", @"C:\a\b.\", @"C:\a\b")]
    [InlineData(@"C:\a \b", @"C:\a \b\", @"C:\a \b")]
    [InlineData(@"C:\a\..\b.", @"C:\a\..\b.\", @"C:\b")]
    [InlineData(@"C:\a/b/c ", @"C:\a/b/c \", @"C:\a\b\c")]
    [InlineData(@"C:\a ", @"C:\a \", @"C:\a")]
    [InlineData(@"C:\a.", @"C:\a.\", @"C:\a")]
    [InlineData(@"C:\a\...\b", @"C:\a\...\b\", @"C:\a\...\b")]
    [InlineData(@"C:\a\.\b", @"C:\a\.\b\", @"C:\a\b")]
    [InlineData(@"C:\a\..", @"C:\a\..\", @"C:\")]
    [InlineData(@"C:\a\.", @"C:\a\.\", @"C:\a")]
    [InlineData(@"C:\", @"C:\", @"C:\")]
    [InlineData("C:", @"C:\", @"C:\")]
    [InlineData(@"""C:\Program Files""", @"""C:\Program Files""\", @"C:\Program Files")]
    [InlineData(@"  C:\temp\  ", @"  C:\temp\  \", @"C:\temp")]
    [InlineData(@"C:\temp\..\x\", @"C:\temp\..\x\", @"C:\x")]
    [InlineData(@"C:\a\\b", @"C:\a\\b\", @"C:\a\b")]
    [InlineData(@"C:/a/b/", @"C:/a/b\", @"C:\a\b")]
    [InlineData(@"C:\a\b\\/", @"C:\a\b\", @"C:\a\b")]
    [InlineData(@"\\server\share\dir.\f", @"\\server\share\dir.\f\", @"\\server\share\dir\f")]
    [InlineData(@"\\server\share\x", @"\\server\share\x\", @"\\server\share\x")]
    [InlineData(@"\\?\C:\a\b.", @"\\?\C:\a\b.\", @"\\?\C:\a\b.")]
    [InlineData(@"\\?\C:\a\b", @"\\?\C:\a\b\", @"C:\a\b")]
    [InlineData(@"\\?\C:\a\b \", @"\\?\C:\a\b \", @"\\?\C:\a\b ")]
    [InlineData(@"\\?\UNC\server\share\x ", @"\\?\UNC\server\share\x \", @"\\?\UNC\server\share\x ")]
    [InlineData(@"\\?\UNC\server\share\x", @"\\?\UNC\server\share\x\", @"\\server\share\x")]
    [InlineData(@"C:\папка.\файл ", @"C:\папка.\файл \", @"C:\папка\файл")]
    [InlineData(@"C:\Ünïcödé\日本語.txt", @"C:\Ünïcödé\日本語.txt\", @"C:\Ünïcödé\日本語.txt")]
    [InlineData(@"C:\Ünïcödé.\日本語 ", @"C:\Ünïcödé.\日本語 \", @"C:\Ünïcödé\日本語")]
    [InlineData(@"C:\é\café.", @"C:\é\café.\", @"C:\é\café")]
    public void AsDirTarget_NormalizeDir_Etalony(string path, string asDirTarget, string normalized)
    {
        Assert.Equal(asDirTarget, ExactPath.AsDirTarget(path));
        Assert.Equal(normalized, ExactPath.NormalizeDir(path));
    }

    [Fact]
    public void NormalizeDir_RootedPathWithoutDrive_UsesCurrentDrive()
    {
        // Шлях без диска Path.GetFullPath доповнює диском поточної теки, тому очікування не можна жорстко прив'язувати до C:.
        var drive = Path.GetPathRoot(Directory.GetCurrentDirectory())!.TrimEnd('\\');
        Assert.Equal(@"\a\b.\", ExactPath.AsDirTarget(@"\a\b."));
        Assert.Equal(drive + @"\a\b", ExactPath.NormalizeDir(@"\a\b."));
    }

    public static TheoryData<string, string, string> LongDirs()
    {
        var long1 = @"C:\" + R('d', 120) + @"\" + R('e', 120) + @"\" + R('f', 120);
        var long2 = @"C:\" + R('ж', 130) + @"\" + R('я', 130);
        var long3 = @"C:\" + R('d', 200) + @"\" + R('e', 200);
        var long4 = @"C:\" + R('日', 150) + @"\" + R('本', 50) + ".txt";
        var long5 = @"C:\" + R('d', 180) + @"\f";
        return new TheoryData<string, string, string>
        {
            { long1 + ".", long1 + @".\", long1 },
            { long2 + " ", long2 + @" \", long2 },
            { @"\\?\" + long3, @"\\?\" + long3 + @"\", long3 },
            { long4, long4 + @"\", long4 },
            { long5 + ".", long5 + @".\", long5 },
        };
    }

    [Theory]
    [MemberData(nameof(LongDirs))]
    public void AsDirTarget_NormalizeDir_DovhiShliakhy(string path, string asDirTarget, string normalized)
    {
        Assert.Equal(asDirTarget, ExactPath.AsDirTarget(path));
        Assert.Equal(normalized, ExactPath.NormalizeDir(path));
    }

    [Fact]
    public void NormalizeDir_Vidnosni_vidPotochnoiTeky()
    {
        var cwd = Directory.GetCurrentDirectory();
        Assert.Equal(Path.Combine(cwd, "relative", "a"), ExactPath.NormalizeDir(@"relative\a."));
        Assert.Equal(Path.Combine(cwd, "rel", "a"), ExactPath.NormalizeDir(@"rel\a"));
        Assert.Equal(Path.Combine(cwd, "a"), ExactPath.NormalizeDir("a."));
        Assert.Equal(Path.Combine(cwd, "x"), ExactPath.NormalizeDir("x"));
        Assert.Equal(cwd, ExactPath.NormalizeDir("."));
        Assert.Equal(Path.GetDirectoryName(cwd), ExactPath.NormalizeDir(".."));
    }

    [Fact]
    public void AsDirTarget_Porozhnii_ta_Vidnosni()
    {
        Assert.Equal(@"\", ExactPath.AsDirTarget(""));
        Assert.Equal(@"rel\a.\", ExactPath.AsDirTarget(@"rel\a."));
        Assert.Equal(@".\", ExactPath.AsDirTarget("."));
        Assert.Equal(@"..\", ExactPath.AsDirTarget(".."));
        Assert.Equal(@"x\", ExactPath.AsDirTarget("x"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizeDir_PorozhniiAboProbily_ArgumentException(string path) =>
        Assert.Throws<ArgumentException>(() => ExactPath.NormalizeDir(path));

    [Fact]
    public void NormalizeDir_Null_Kyda() =>
        Assert.ThrowsAny<Exception>(() => ExactPath.NormalizeDir(null!));

    // ----- PathEquals / IsSubPathOf / SameVolume -----

    [Theory]
    [InlineData(@"C:\A\b", @"c:\a\B\", true, true, true, true)]
    [InlineData(@"C:\a\b", @"C:\a\c", false, false, false, true)]
    [InlineData(@"\\?\C:\a\b.", @"C:\a\b.", false, false, false, true)]
    [InlineData(@"C:\a\b\c", @"C:\a\b", false, true, false, true)]
    [InlineData(@"C:\a\bc", @"C:\a\b", false, false, false, true)]
    [InlineData(@"C:\a", @"D:\a", false, false, false, false)]
    [InlineData(@"\\?\UNC\srv\sh\x", @"\\srv\sh\x", true, true, true, true)]
    [InlineData(@"C:\папка\Файл", @"c:\ПАПКА\файл", true, true, true, true)]
    [InlineData(@"C:\a\..\b", @"C:\b", true, true, true, true)]
    [InlineData(@"C:\a\b", @"C:\a\b", true, true, true, true)]
    [InlineData(@"C:\a\b\", @"C:\a\b", true, true, true, true)]
    [InlineData(@"\\srv\sh\a", @"\\srv\sh\a\b", false, false, true, true)]
    [InlineData(@"\\srv\sh\a", @"\\srv2\sh\a", false, false, false, false)]
    [InlineData(@"\\?\UNC\srv\sh\a\b", @"\\srv\sh", false, true, false, true)]
    [InlineData(@"C:\Ünïcödé\日本語", @"c:\ünïcödé", false, true, false, true)]
    [InlineData(@"C:\é", @"C:\É", true, true, true, true)]
    [InlineData(@"C:\a\b.", @"C:\a\b", true, true, true, true)]
    [InlineData(@"C:\", @"C:\a", false, false, true, true)]
    [InlineData(@"C:\a", @"C:\", false, true, false, true)]
    public void Comparisons_Etalony(string a, string b, bool equals, bool aInsideB, bool bInsideA, bool sameVolume)
    {
        Assert.Equal(equals, ExactPath.PathEquals(a, b));
        Assert.Equal(equals, ExactPath.PathEquals(b, a));
        Assert.Equal(aInsideB, ExactPath.IsSubPathOf(a, b));
        Assert.Equal(bInsideA, ExactPath.IsSubPathOf(b, a));
        Assert.Equal(sameVolume, ExactPath.SameVolume(a, b));
        Assert.Equal(sameVolume, ExactPath.SameVolume(b, a));
    }

    [Fact]
    public void Comparisons_DovhiShliakhy()
    {
        var d = @"C:\" + R('d', 120);
        var de = d + @"\" + R('e', 120);
        Assert.False(ExactPath.PathEquals(de, d));
        Assert.True(ExactPath.IsSubPathOf(de, d));
        Assert.False(ExactPath.IsSubPathOf(d, de));
        Assert.True(ExactPath.SameVolume(de, d));

        var cyr = @"C:\" + R('ж', 130) + @"\" + R('я', 130);
        var cyrParent = @"c:\" + R('Ж', 130);
        Assert.False(ExactPath.PathEquals(cyr, cyrParent));
        Assert.True(ExactPath.IsSubPathOf(cyr, cyrParent));
        Assert.False(ExactPath.IsSubPathOf(cyrParent, cyr));

        var device = @"\\?\C:\" + R('d', 200);
        var plain = @"C:\" + R('D', 200);
        Assert.True(ExactPath.PathEquals(device, plain));
        Assert.True(ExactPath.IsSubPathOf(device, plain));
        Assert.True(ExactPath.IsSubPathOf(plain, device));
        Assert.True(ExactPath.SameVolume(device, plain));
    }

    [Fact]
    public void Comparisons_NullIPorozhnii_Vynyatky()
    {
        Assert.Throws<ArgumentNullException>(() => ExactPath.PathEquals(null!, @"C:\a"));
        Assert.Throws<ArgumentNullException>(() => ExactPath.PathEquals(@"C:\a", null!));
        Assert.Throws<ArgumentNullException>(() => ExactPath.IsSubPathOf(null!, @"C:\a"));
        Assert.Throws<ArgumentNullException>(() => ExactPath.IsSubPathOf(@"C:\a", null!));
        Assert.Throws<ArgumentNullException>(() => ExactPath.SameVolume(null!, @"C:\a"));
        Assert.Throws<ArgumentNullException>(() => ExactPath.SameVolume(@"C:\a", null!));
        Assert.Throws<ArgumentException>(() => ExactPath.PathEquals("", @"C:\a"));
        Assert.Throws<ArgumentException>(() => ExactPath.IsSubPathOf("", @"C:\a"));
        Assert.Throws<ArgumentException>(() => ExactPath.SameVolume("", @"C:\a"));
    }

    // ----- ParentOf / Segments: чисті рядкові операції (раніше — через DirectoryInfo) -----
    // Примітка: кейси з кінцевим роздільником (@"C:\a\b\") фіксують НОВУ поведінку (кінцевий роздільник відкидається);
    // старий DirectoryInfo давав для такого входу «C:\a\b», тобто еквівалентності зі старим кодом тут немає.
    // У панель такий вхід не потрапляє: CurrentPath завжди проходить ExactPath.NormalizeDir.

    [Theory]
    [InlineData(@"C:\", null)]
    [InlineData(@"C:\a", @"C:\")]
    [InlineData(@"C:\a\b", @"C:\a")]
    [InlineData(@"C:\a\b\", @"C:\a")]
    [InlineData(@"\\srv\sh\x", @"\\srv\sh")]
    [InlineData(@"\\srv\sh", null)]
    [InlineData(@"\\?\C:\x", @"\\?\C:\")]
    [InlineData(@"\\?\C:\", null)]
    [InlineData(@"\\?\C:\a.\b.", @"\\?\C:\a.")]
    [InlineData(@"\\?\UNC\srv\sh\x", @"\\?\UNC\srv\sh")]
    [InlineData(@"C:\a.", @"C:\")]
    public void ParentOf_IsPureStringOperation(string path, string? expected) =>
        Assert.Equal(expected, ExactPath.ParentOf(path));

    [Fact]
    public void Segments_DriveRoot_IsSingleSegmentWithoutBackslash() =>
        Assert.Equal([("C:", @"C:\")], ExactPath.Segments(@"C:\"));

    [Fact]
    public void Segments_Nested_GoesFromRootDown() =>
        Assert.Equal([("C:", @"C:\"), ("a", @"C:\a"), ("b", @"C:\a\b")], ExactPath.Segments(@"C:\a\b\"));

    [Fact]
    public void Segments_Unc_RootIsShare() =>
        Assert.Equal([(@"\\srv\sh", @"\\srv\sh"), ("x", @"\\srv\sh\x")], ExactPath.Segments(@"\\srv\sh\x"));

    [Fact]
    public void Segments_DevicePath_KeepsPrefixInPathsButNotInRootName() =>
        Assert.Equal([("C:", @"\\?\C:\"), ("x", @"\\?\C:\x")], ExactPath.Segments(@"\\?\C:\x"));

    [Fact]
    public void Segments_DeviceUnc_RootNameIsPlainUnc() =>
        Assert.Equal([(@"\\srv\sh", @"\\?\UNC\srv\sh"), ("x", @"\\?\UNC\srv\sh\x")], ExactPath.Segments(@"\\?\UNC\srv\sh\x"));

    [Fact]
    public void Segments_DevicePathWithTrailingDots_KeepsNamesVerbatim() =>
        Assert.Equal([("C:", @"\\?\C:\"), ("a.", @"\\?\C:\a."), ("b.", @"\\?\C:\a.\b.")], ExactPath.Segments(@"\\?\C:\a.\b."));

    [Fact]
    public void Segments_PlainPathWithTrailingDot_IsNormalizedLikeWindows() =>
        Assert.Equal([("C:", @"C:\"), ("a", @"C:\a")], ExactPath.Segments(@"C:\a."));
}
