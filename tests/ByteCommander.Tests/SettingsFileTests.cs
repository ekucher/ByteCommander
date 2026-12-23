using System.Text.Json;
using ByteCommander.Core.Navigation;
using ByteCommander.Core.Vfs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>settings.json не губиться: атомарний запис, резервна копія, пошкоджений і недоступний файл (F-02).</summary>
public sealed class SettingsFileTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("bc-settings-").FullName;

    string File_ => Path.Combine(dir, "settings.json");
    string Backup => File_ + ".bak";
    string[] SetAside => Directory.GetFiles(dir, "settings.json.broken-*");

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(dir)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, recursive: true);
    }

    AppSettings WithServers(params string[] names)
    {
        var settings = AppSettings.Load(File_);
        foreach (var name in names) settings.Connections.Add(new() { Name = name, Host = name, User = "u" });
        settings.Save();
        return settings;
    }

    static string[] Servers(AppSettings settings) => settings.Connections.Select(c => c.Name).ToArray();

    [Fact]
    public void Missing_file_gives_defaults_without_a_problem()
    {
        var settings = AppSettings.Load(File_);

        Assert.Null(settings.LoadProblem);
        Assert.Empty(settings.Connections);
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact]
    public void Save_keeps_previous_version_and_leaves_no_temporary_files()
    {
        var settings = WithServers("one");
        settings.Connections.Add(new() { Name = "two", Host = "two" });
        settings.Save();

        Assert.Equal(["one", "two"], Servers(AppSettings.Load(File_)));
        Assert.DoesNotContain("two", File.ReadAllText(Backup));
        Assert.Empty(Directory.GetFiles(dir, "*.bctmp"));
    }

    [Fact]
    public void Unchanged_settings_do_not_displace_the_backup()
    {
        var settings = WithServers("one");
        settings.Connections.Add(new() { Name = "two", Host = "two" });
        settings.Save();
        var backup = File.ReadAllText(Backup);

        settings.Save();

        Assert.Equal(backup, File.ReadAllText(Backup));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ \"Connections\": [ { \"Name\": \"o")]
    [InlineData("\0\0\0\0\0\0\0\0")]
    public void Broken_file_is_set_aside_and_backup_is_restored(string broken)
    {
        WithServers("one").Save();
        File.Copy(File_, Backup, overwrite: true);
        File.WriteAllText(File_, broken);

        var settings = AppSettings.Load(File_);
        settings.Save();

        Assert.Contains("резервної копії", settings.LoadProblem);
        Assert.Equal(["one"], Servers(settings));
        Assert.Equal(["one"], Servers(AppSettings.Load(File_)));
        Assert.Equal(broken, File.ReadAllText(Assert.Single(SetAside)));
    }

    [Fact]
    public void Broken_file_without_backup_gives_defaults_but_survives()
    {
        File.WriteAllText(File_, "{ зіпсовано");

        var settings = AppSettings.Load(File_);
        settings.Save();

        Assert.NotNull(settings.LoadProblem);
        Assert.Equal("{ зіпсовано", File.ReadAllText(Assert.Single(SetAside)));
        Assert.Null(AppSettings.Load(File_).LoadProblem);
    }

    [Fact]
    public void Broken_file_does_not_displace_good_backup()
    {
        WithServers("one").Save();
        File.Copy(File_, Backup, overwrite: true);
        File.WriteAllText(File_, "{");

        AppSettings.Load(File_).Save();

        Assert.Contains("one", File.ReadAllText(Backup));
    }

    [Fact]
    public void Unreadable_field_loses_only_itself()
    {
        // Протокол і тема з новішої версії, true в лапках (правка руками).
        File.WriteAllText(File_, """
            { "Theme": "Neon", "ShowHidden": "true", "Bookmarks": ["C:\\bm"],
              "Connections": [ { "Name": "ssh", "Protocol": "Sftp", "Host": "a" }, { "Name": "s3", "Protocol": "S3", "Host": "b" } ],
              "Shares": [ { "Name": "nas", "Path": "\\\\nas\\data" } ] }
            """);

        var settings = AppSettings.Load(File_);

        Assert.Equal(["ssh"], Servers(settings));
        Assert.Equal([@"C:\bm"], settings.Bookmarks);
        Assert.Equal("nas", Assert.Single(settings.Shares).Name);
        Assert.Contains("Theme", settings.LoadProblem);
        Assert.Contains("ShowHidden", settings.LoadProblem);
        Assert.Contains("Connections (1 з 2)", settings.LoadProblem);
        Assert.Contains("S3", File.ReadAllText(Assert.Single(SetAside)));
    }

    [Fact]
    public void Comments_trailing_commas_and_nulls_are_accepted()
    {
        File.WriteAllText(File_, """
            { // правлено руками
              "Left": null, "Right": { "Tabs": null }, "Bookmarks": null, "CommandHistory": null, "ToolbarOrder": null,
              "Shares": null, "Connections": null, "ShowHidden": true, }
            """);

        var settings = AppSettings.Load(File_);

        Assert.Null(settings.LoadProblem);
        Assert.True(settings.ShowHidden);
        Assert.Empty(settings.Left.Tabs);
        Assert.Empty(settings.Right.Tabs);
        Assert.Empty(settings.Bookmarks);
        Assert.Empty(settings.CommandHistory);
        Assert.Empty(settings.ToolbarOrder);
        Assert.Empty(settings.Shares);
    }

    /// <summary>Прапорці версій до 0.5.0 включно (ADR-0011): поле вже нічого не означає, у якому б вигляді не лишилося.</summary>
    [Theory]
    [InlineData("{ \"AsyncNavigation\": true }")]
    [InlineData("{ \"AsyncNavigation\": \"true\" }")]
    [InlineData("{}")]
    [InlineData("null")]
    public void Settings_with_removed_features_are_read_and_saved_without_loss(string features)
    {
        File.WriteAllText(File_, $$"""
            {
              "Left": { "Tabs": ["C:\\a", "C:\\b"], "ActiveTab": 1, "SortBy": "Date", "SortDesc": true },
              "Right": { "Tabs": ["D:\\"], "ActiveTab": 0, "SortBy": "Name", "SortDesc": false },
              "Features": {{features}},
              "RightPanelActive": true, "ShowHidden": true, "Maximized": true,
              "Bookmarks": ["C:\\bm"], "CommandHistory": ["dir"]
            }
            """);

        var settings = AppSettings.Load(File_);
        Assert.Null(settings.LoadProblem);
        settings.Bookmarks.Add(@"C:\new");
        settings.Save();
        var back = AppSettings.Load(File_);

        Assert.Null(back.LoadProblem);
        Assert.Empty(SetAside);
        Assert.Equal([@"C:\a", @"C:\b"], back.Left.Tabs);
        Assert.Equal(1, back.Left.ActiveTab);
        Assert.Equal(SortKey.Date, back.Left.SortBy);
        Assert.True(back.Left.SortDesc);
        Assert.Equal([@"D:\"], back.Right.Tabs);
        Assert.True(back.RightPanelActive);
        Assert.True(back.ShowHidden);
        Assert.True(back.Maximized);
        Assert.Equal([@"C:\bm", @"C:\new"], back.Bookmarks);
        Assert.Equal(["dir"], back.CommandHistory);
        // Невідоме поле лишається у файлі: старіша версія прочитає його, як і раніше.
        Assert.Contains("\"Features\"", File.ReadAllText(File_));
    }

    [Fact]
    public void Locked_file_is_not_overwritten_with_defaults()
    {
        WithServers("one");
        var before = File.ReadAllText(File_);

        AppSettings settings;
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None))
            settings = AppSettings.Load(File_);
        string? failure = null;
        settings.SaveFailed += reason => failure = reason;
        settings.Save();

        Assert.NotNull(settings.LoadProblem);
        Assert.NotNull(failure);
        Assert.Equal(before, File.ReadAllText(File_));
    }

    [Fact]
    public void Failed_save_is_reported_once_and_keeps_the_file()
    {
        var settings = WithServers("one");
        var before = File.ReadAllText(File_);
        var failures = new List<string>();
        settings.SaveFailed += failures.Add;
        settings.Window = new() { Width = double.PositiveInfinity };

        settings.Save();
        settings.Save();

        Assert.Single(failures);
        Assert.Equal(before, File.ReadAllText(File_));
        Assert.Empty(Directory.GetFiles(dir, "*.bctmp"));
    }

    [Fact]
    public void Read_only_file_stays_as_it_is()
    {
        var settings = WithServers("one");
        var before = File.ReadAllText(File_);
        File.SetAttributes(File_, FileAttributes.ReadOnly);
        string? failure = null;
        settings.SaveFailed += reason => failure = reason;
        settings.ShowHidden = true;

        settings.Save();

        Assert.NotNull(failure);
        Assert.Equal(before, File.ReadAllText(File_));
    }

    [Fact]
    public void Service_members_do_not_get_into_the_file()
    {
        WithServers("one");
        using var document = JsonDocument.Parse(File.ReadAllText(File_));

        Assert.False(document.RootElement.TryGetProperty("LoadProblem", out _));
        Assert.Equal(["one"], document.RootElement.GetProperty("Connections").EnumerateArray().Select(c => c.GetProperty("Name").GetString()));
    }

    [Fact]
    public void Two_windows_do_not_overwrite_each_other()
    {
        WithServers("one", "two");
        var first = AppSettings.Load(File_);
        var second = AppSettings.Load(File_);

        second.Connections.Add(new() { Name = "three", Host = "three" });
        second.Shares.Add(new() { Name = "nas", Path = @"\\nas\data" });
        second.Save();
        first.Connections.RemoveAll(c => c.Name == "one");
        first.Connections.Add(new() { Name = "cloud", Host = "c", Protocol = RemoteProtocol.WebDavs });
        first.Bookmarks.Add(@"C:\bm");
        first.ShowHidden = true;
        first.Save();

        var result = AppSettings.Load(File_);
        Assert.Equal(["two", "three", "cloud"], Servers(result));
        Assert.Single(result.Shares);
        Assert.Equal([@"C:\bm"], result.Bookmarks);
        Assert.True(result.ShowHidden);
    }

    [Fact]
    public void New_order_of_quick_folders_is_saved_with_names()
    {
        var settings = AppSettings.Load(File_);
        settings.Bookmarks.AddRange([@"C:\1", @"C:\2"]);
        settings.Save();

        new BookmarkList(settings.Bookmarks, settings.BookmarkLabels).Replace([new(@"C:\2", "Другий", "Робота"), new(@"C:\1")]);
        settings.Save();

        var back = AppSettings.Load(File_);
        Assert.Equal([new(@"C:\2", "Другий", "Робота"), new(@"C:\1")], new BookmarkList(back.Bookmarks, back.BookmarkLabels).Entries);
    }

    [Fact]
    public void Reordering_does_not_lose_a_folder_added_in_another_window()
    {
        var first = AppSettings.Load(File_);
        first.Bookmarks.AddRange([@"C:\1", @"C:\2"]);
        first.Save();
        var second = AppSettings.Load(File_);
        second.Bookmarks.Add(@"C:\3");
        second.Save();

        first.Bookmarks.Reverse();
        first.Save();

        Assert.Equal([@"C:\1", @"C:\2", @"C:\3"], AppSettings.Load(File_).Bookmarks.Order());
    }

    [Fact]
    public void Name_changed_in_two_windows_is_the_last_saved_one()
    {
        var first = AppSettings.Load(File_);
        new BookmarkList(first.Bookmarks, first.BookmarkLabels).Replace([new(@"C:\1", "Стара"), new(@"C:\2", "Два")]);
        first.Save();
        var second = AppSettings.Load(File_);

        new BookmarkList(second.Bookmarks, second.BookmarkLabels).Replace([new(@"C:\1", "Друге вікно"), new(@"C:\2", "Два-два")]);
        second.Save();
        new BookmarkList(first.Bookmarks, first.BookmarkLabels).Replace([new(@"c:\1", "Перше вікно"), new(@"C:\2", "Два")]);
        first.Save();

        var back = AppSettings.Load(File_);
        Assert.Equal(["Два-два", "Перше вікно"], back.BookmarkLabels.Select(l => l.Name).Order());

        // Прибрана тут назва не повертається через запис іншого вікна.
        back.BookmarkLabels.Clear();
        back.Save();
        Assert.Empty(AppSettings.Load(File_).BookmarkLabels);
    }

    [Fact]
    public void Damaged_names_of_quick_folders_do_not_break_the_rest()
    {
        File.WriteAllText(File_, """{ "Bookmarks": ["C:\\1"], "BookmarkLabels": [null, { "Name": "без шляху" }, { "Path": "C:\\1", "Name": "Перший", "Group": null }] }""");

        var settings = AppSettings.Load(File_);

        Assert.Equal([new BookmarkEntry(@"C:\1", "Перший")], new BookmarkList(settings.Bookmarks, settings.BookmarkLabels).Entries);
    }

    [Fact]
    public void Repeated_saves_do_not_undo_the_other_window()
    {
        WithServers("one");
        var first = AppSettings.Load(File_);
        var second = AppSettings.Load(File_);
        second.Connections.Add(new() { Name = "two", Host = "two" });
        second.Save();

        first.ShowHidden = true;
        first.Save();
        first.ShowHidden = false;
        first.Save();
        second.Connections.RemoveAll(c => c.Name == "one");
        second.Save();
        first.Save();

        Assert.Equal(["two"], Servers(AppSettings.Load(File_)));
    }

    [Fact]
    public void Fields_of_a_newer_version_survive()
    {
        File.WriteAllText(File_, """{ "ShowHidden": false, "Queue": { "Parallel": 4 } }""");

        var settings = AppSettings.Load(File_);
        settings.ShowHidden = true;
        settings.Save();

        using var document = JsonDocument.Parse(File.ReadAllText(File_));
        Assert.Equal(4, document.RootElement.GetProperty("Queue").GetProperty("Parallel").GetInt32());
        Assert.True(document.RootElement.GetProperty("ShowHidden").GetBoolean());
    }

    [Fact]
    public void Deleted_file_is_written_again_in_full()
    {
        var settings = WithServers("one");
        File.Delete(File_);

        settings.Save();

        Assert.Equal(["one"], Servers(AppSettings.Load(File_)));
    }
}
