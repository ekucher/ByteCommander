using System.Text;
using System.Text.Json;
using System.Windows.Input;
using ByteCommander.Core.Common;
using ByteCommander.Core.Search;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

[Collection(WorkspaceCollection.Name)]
public sealed class ContentSearchTests(TestWorkspace ws)
{
    readonly SearchEngine engine = new(ExactPath.Exact, p => SharedFile.OpenShared(p, FileOptions.SequentialScan), TextEncodings.LegacyCyrillic);

    [Theory]
    [InlineData("u8.txt", "СВІТ")]
    [InlineData("w1251.txt", "світ")]
    [InlineData("cp866.txt", "привет")]
    public void FindsTextInEncoding(string file, string query)
    {
        var d = Prepare();
        Assert.True(engine.FileContains(Path.Combine(d, file), query, default));
    }

    [Theory]
    [InlineData("other.txt", "світ")]
    [InlineData("w1251.txt", "zzz")]
    public void NoFalsePositives(string file, string query)
    {
        var d = Prepare();
        Assert.False(engine.FileContains(Path.Combine(d, file), query, default));
    }

    string Prepare()
    {
        var d = Path.Combine(ws.Root, nameof(ContentSearchTests));
        if (Directory.Exists(d)) return d;
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "u8.txt"), "початок Привіт світ кінець", new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(d, "w1251.txt"), Encoding.GetEncoding(1251).GetBytes("початок Привіт світ кінець"));
        File.WriteAllBytes(Path.Combine(d, "cp866.txt"), Encoding.GetEncoding(866).GetBytes("начало Привет мир"));
        File.WriteAllText(Path.Combine(d, "other.txt"), "nothing here");
        return d;
    }
}

public sealed class SettingsTests
{
    [Fact]
    public void OldSettingsWithStringSortKey_AreReadIntoEnum()
    {
        var ps = JsonSerializer.Deserialize<PanelState>("""{"Tabs":["C:\\"],"ActiveTab":0,"SortBy":"Size","SortDesc":true}""")!;

        Assert.Equal(SortKey.Size, ps.SortBy);
        Assert.True(ps.SortDesc);
        Assert.Contains("\"SortBy\":\"Size\"", JsonSerializer.Serialize(ps));
    }

    // settings.json до G4-5: без об'єкта Features.
    const string OldSettingsJson = """
        {
          "Left": { "Tabs": ["C:\\a", "C:\\b"], "ActiveTab": 1, "SortBy": "Date", "SortDesc": true },
          "Right": { "Tabs": ["D:\\"], "ActiveTab": 0, "SortBy": "Name", "SortDesc": false },
          "RightPanelActive": true,
          "ShowHidden": true,
          "Bookmarks": ["C:\\bm"],
          "CommandHistory": ["dir"],
          "Maximized": true
        }
        """;

    [Fact]
    public void OldSettingsWithoutFeatures_GetDefaultFlags_AndKeepOtherFields()
    {
        var s = JsonSerializer.Deserialize<AppSettings>(OldSettingsJson)!;

        Assert.NotNull(s.Features);
        Assert.False(s.Features.AsyncNavigation);
        Assert.Equal([@"C:\a", @"C:\b"], s.Left.Tabs);
        Assert.Equal(1, s.Left.ActiveTab);
        Assert.Equal(SortKey.Date, s.Left.SortBy);
        Assert.True(s.Left.SortDesc);
        Assert.True(s.RightPanelActive);
        Assert.True(s.ShowHidden);
        Assert.Equal([@"C:\bm"], s.Bookmarks);
        Assert.True(s.Maximized);
    }

    [Fact]
    public void FeaturesObjectWithoutField_GetsDefault()
    {
        var s = JsonSerializer.Deserialize<AppSettings>("""{ "Features": {} }""")!;

        Assert.False(s.Features.AsyncNavigation);
    }

    [Fact]
    public void Features_RoundTrip_PreservesFlagAndExistingFields()
    {
        var s = JsonSerializer.Deserialize<AppSettings>(OldSettingsJson)!;
        s.Features.AsyncNavigation = true;

        var json = JsonSerializer.Serialize(s);
        var back = JsonSerializer.Deserialize<AppSettings>(json)!;

        Assert.True(back.Features.AsyncNavigation);
        Assert.Contains("\"Features\":{\"AsyncNavigation\":true}", json);
        Assert.Equal(JsonSerializer.Serialize(s.Left), JsonSerializer.Serialize(back.Left));
        Assert.Equal(JsonSerializer.Serialize(s.Right), JsonSerializer.Serialize(back.Right));
        Assert.Equal(s.Bookmarks, back.Bookmarks);
        Assert.Equal(s.CommandHistory, back.CommandHistory);
        Assert.Equal(s.ShowHidden, back.ShowHidden);
        Assert.Equal(s.Maximized, back.Maximized);
    }
}

public sealed class FormattingAndPathTests
{
    [Theory]
    [InlineData(1, "файл")]
    [InlineData(3, "файли")]
    [InlineData(5, "файлів")]
    [InlineData(11, "файлів")]
    [InlineData(21, "файл")]
    [InlineData(112, "файлів")]
    public void Plural_Ukrainian(long n, string expected) =>
        Assert.Equal(expected, SizeFormat.Plural(n, "файл", "файли", "файлів"));

    [Theory]
    [InlineData("*.*", "report.txt", true)]
    [InlineData("*.cs; *.xaml", "App.xaml", true)]
    [InlineData("report", "my-report.txt", true)]
    [InlineData("*.cs", "App.xaml", false)]
    public void Masks(string mask, string name, bool expected) =>
        Assert.Equal(expected, NameMask.MatchAny(NameMask.SplitMasks(mask), name));

    [Theory]
    [InlineData(@"C:\a\b\", @"C:\a", true)]
    [InlineData(@"C:\ab", @"C:\a", false)]
    public void IsSubPathOf(string child, string parent, bool expected) =>
        Assert.Equal(expected, ExactPath.IsSubPathOf(child, parent));

    [Theory]
    [InlineData(Key.F5, ModifierKeys.None, "F5")]
    [InlineData(Key.P, ModifierKeys.Control | ModifierKeys.Shift, "Ctrl+Shift+P")]
    [InlineData(Key.Add, ModifierKeys.None, "Num +")]
    [InlineData(Key.Oem3, ModifierKeys.Control, "Ctrl+`")]
    public void HotkeyDisplay(Key key, ModifierKeys mods, string expected) =>
        Assert.Equal(expected, Hotkey.Of(key, mods).ToString());
}
