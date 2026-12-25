using System.Windows;
using System.Windows.Controls;
using ByteCommander.Compare;
using ByteCommander.Core.Commands;
using ByteCommander.Core.Navigation;
using ByteCommander.Dialogs;
using ByteCommander.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ByteCommander.Tests;

/// <summary>
/// Закриття вікна-власника не повинно мовчки знищувати незбережені правки в дочірніх вікнах:
/// WPF ігнорує e.Cancel вікон, що мають власника, тож власник опитує їх сам, до свого закриття.
/// </summary>
[Collection(nameof(CloseOwnerUnsavedTests))]
public sealed class CloseOwnerUnsavedTests(WpfHost wpf) : IClassFixture<WpfHost>, IDisposable
{
    const string Save = "Зберегти", Discard = "Не зберігати", Cancel = "Скасувати";

    readonly string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bc-close-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        wpf.Run(() =>
        {
            using var answers = new Answers(Enumerable.Repeat(Discard, 10).ToArray());
            foreach (var w in Application.Current.Windows.Cast<Window>().ToList()) w.Close();
        });
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        // Панелі головного вікна дочитують каталог у фоні й ще мить можуть тримати його.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (Directory.Exists(dir))
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }
        }
    }

    string Put(string name, string text)
    {
        var path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static Window Plain() => WpfHost.Show(new Window { Width = 300, Height = 200 });

    static ViewerWindow DirtyEditor(Window owner, string path)
    {
        var editor = WpfHost.Show(new ViewerWindow(path, ViewerMode.Edit), owner);
        TextBox text = null!;
        WpfHost.Until(() => (text = WpfHost.Descendants<TextBox>(editor).FirstOrDefault(t => t.AcceptsReturn && t.Text.Length > 0)!) != null);
        text.Text += " edited";
        Assert.StartsWith("●", editor.Title);
        return editor;
    }

    TextCompareWindow DirtyCompare(Window owner)
    {
        var compare = WpfHost.Show(new TextCompareWindow(Put("a.txt", "left\n"), Put("b.txt", "right\n")), owner);
        WpfHost.Until(() => compare.Rows.SelectedItem != null);
        WpfHost.Click(compare.ToRight);
        WpfHost.Until(() => compare.RightHeader.Text.StartsWith('●'));
        return compare;
    }

    SearchWindow Search(Window owner) =>
        WpfHost.Show(new SearchWindow(owner, new FileSources(), dir, _ => { }, (_, _) => { }, _ => { }));

    static void AllOpen(params Window[] windows) => Assert.All(windows, w => Assert.True(w.IsVisible, w.Title + " закрито"));

    static void AllClosed(params Window[] windows) => Assert.All(windows, w => Assert.False(w.IsVisible, w.Title + " лишилося"));

    /// <summary>Той самий екземпляр, що в головного вікна, створеного останнім.</summary>
    OpenServerEdits serverEdits = null!;

    MainWindow Main(string settingsPath)
    {
        var settings = AppSettings.Load(settingsPath);
        settings.Left.Tabs.Add(dir);
        settings.Right.Tabs.Add(dir);
        var services = CompositionRoot.Build(settings);
        var main = new MainWindow(settings,
            services.GetRequiredService<PanelOptions>(),
            services.GetRequiredService<BookmarkList>(),
            services.GetRequiredService<CommandHistory>(),
            services.GetRequiredService<Core.Archives.ArchiveSession>(),
            services.GetRequiredService<RemoteBrowser>(),
            services.GetRequiredService<Core.Vfs.ConnectionCatalog>(),
            new ButtonBarStore(dir, dir),
            services.GetRequiredService<FileSources>(),
            services.GetRequiredService<OpenServerEdits>());
        main.Closed += (_, _) => services.Dispose();
        serverEdits = services.GetRequiredService<OpenServerEdits>();
        return WpfHost.Show(main);
    }

    [Fact]
    public void Main_window_Cancel_keeps_everything_open_and_saves_nothing_of_its_own() => wpf.Run(() =>
    {
        var file = Put("f.txt", "text");
        var settings = Path.Combine(dir, "settings.json");
        var main = Main(settings);
        var editor = DirtyEditor(main, file);

        using var answers = new Answers(Cancel);
        main.Close();

        AllOpen(main, editor);
        Assert.Equal(["Незбережені зміни"], answers.Asked);
        Assert.False(File.Exists(settings));   // перевірка — до збереження стану й Dispose панелей
        Assert.Equal("text", File.ReadAllText(file));
    });

    /// <summary>Та сама перевірка, якою App.OnSessionEnding блокує кінець сеансу.</summary>
    [Fact]
    public void Open_server_editor_blocks_exit() => wpf.Run(() =>
    {
        var main = Main(Path.Combine(dir, "settings.json"));
        serverEdits.Opened();

        using var answers = new Answers("OK", "OK");
        Assert.True(serverEdits.RefuseExit(main));
        main.Close();
        AllOpen(main);
        Assert.Equal(["Помилка", "Помилка"], answers.Asked);

        serverEdits.Closed();
        Assert.False(serverEdits.RefuseExit(main));
        main.Close();
        AllClosed(main);
    });

    [Theory]
    [InlineData(Discard, "text")]
    [InlineData(Save, "text edited")]
    public void Main_window_asks_once_and_closes(string answer, string expected) => wpf.Run(() =>
    {
        var file = Put("f.txt", "text");
        var main = Main(Path.Combine(dir, "settings.json"));
        var editor = DirtyEditor(main, file);

        using var answers = new Answers(answer);
        main.Close();

        AllClosed(main, editor);
        Assert.Equal(["Незбережені зміни"], answers.Asked);
        Assert.Equal(expected, File.ReadAllText(file));
    });

    [Fact]
    public void Failed_save_keeps_everything_open() => wpf.Run(() =>
    {
        var file = Put("f.txt", "text");
        var owner = Plain();
        var editor = DirtyEditor(owner, file);
        File.SetAttributes(file, FileAttributes.ReadOnly);

        using var search = new Answers(Save, Cancel);   // «Зберегти», а на запитання про «лише читання» — «Скасувати»
        var window = Search(owner);
        editor.Owner = window;
        window.Close();

        AllOpen(owner, window, editor);
        Assert.Equal(["Незбережені зміни", "Лише читання"], search.Asked);
    });

    [Theory]
    [InlineData(Cancel, true)]
    [InlineData(Discard, false)]
    public void Search_window_asks_about_its_editor(string answer, bool stays) => wpf.Run(() =>
    {
        var search = Search(Plain());
        var editor = DirtyEditor(search, Put("f.txt", "text"));

        using var answers = new Answers(answer);
        search.Close();

        if (stays) AllOpen(search, editor);
        else AllClosed(search, editor);
        Assert.Equal(["Незбережені зміни"], answers.Asked);
    });

    [Theory]
    [InlineData(Cancel, true)]
    [InlineData(Discard, false)]
    public void Folder_compare_asks_about_its_file_compare(string answer, bool stays) => wpf.Run(() =>
    {
        Directory.CreateDirectory(Path.Combine(dir, "L"));
        Directory.CreateDirectory(Path.Combine(dir, "R"));
        var folders = WpfHost.Show(new FolderCompareWindow(Path.Combine(dir, "L"), Path.Combine(dir, "R"),
            new FileSources(), new(new TransferSettings(), () => { })), Plain());
        var compare = DirtyCompare(folders);

        using var answers = new Answers(answer);
        folders.Close();

        if (stays) AllOpen(folders, compare);
        else AllClosed(folders, compare);
        Assert.Equal(["Незбережені зміни"], answers.Asked);
    });

    [Fact]
    public void Windows_several_levels_deep_are_asked() => wpf.Run(() =>
    {
        var main = Main(Path.Combine(dir, "settings.json"));
        var search = Search(main);
        var editor = DirtyEditor(search, Put("f.txt", "text"));

        using (var answers = new Answers(Cancel))
        {
            main.Close();
            AllOpen(main, search, editor);
            Assert.Equal(["Незбережені зміни"], answers.Asked);
        }
        using (var answers = new Answers(Discard))
        {
            main.Close();
            AllClosed(main, search, editor);
            Assert.Equal(["Незбережені зміни"], answers.Asked);
        }
    });

    /// <summary>
    /// Перевірка, якою користується App.OnSessionEnding (саму подію тест не викликає): відповідь дозволяє чи
    /// забороняє вихід, а подальше закриття вікна не питає вдруге.
    /// </summary>
    [Theory]
    [InlineData(Cancel, false)]
    [InlineData(Discard, true)]
    public void Check_of_all_windows_asks_once(string answer, bool allowed) => wpf.Run(() =>
    {
        var owner = Plain();
        var editor = DirtyEditor(owner, Put("f.txt", "text"));

        using var answers = new Answers(answer);
        Assert.Equal(allowed, CloseGuard.MayCloseAll([owner]));
        if (allowed) owner.Close();
        else AllOpen(owner, editor);

        Assert.Equal(["Незбережені зміни"], answers.Asked);
    });

    [Fact]
    public void Closing_again_while_asking_shows_no_second_question() => wpf.Run(() =>
    {
        var search = Search(Plain());
        var editor = DirtyEditor(search, Put("f.txt", "text"));
        bool? mayExit = null;

        using var answers = new Answers(Cancel, Cancel, Cancel);
        answers.WhileAsking = () =>
        {
            mayExit = CloseGuard.MayCloseAll([search]);
            search.Close();
        };
        editor.Close();

        Assert.False(mayExit);
        Assert.Equal(["Незбережені зміни"], answers.Asked);
        AllOpen(search, editor);
    });

    [Fact]
    public void Minimized_windows_are_restored_before_the_question() => wpf.Run(() =>
    {
        var search = Search(Plain());
        var editor = DirtyEditor(search, Put("f.txt", "text"));
        editor.WindowState = WindowState.Maximized;
        editor.WindowState = WindowState.Minimized;
        search.WindowState = WindowState.Minimized;
        (WindowState Search, WindowState Editor)? asked = null;

        using var answers = new Answers(Cancel);
        answers.WhileAsking = () => asked = (search.WindowState, editor.WindowState);
        search.Close();

        Assert.Equal((WindowState.Normal, WindowState.Maximized), asked);
    });

    [Fact]
    public void Unanswered_window_fails_the_test_instead_of_hanging()
    {
        var failure = Record.Exception(() => wpf.Run(() =>
            new Window { Title = "Незнане вікно", Width = 200, Height = 100, Left = -20000, Top = -20000, ShowInTaskbar = false }.ShowDialog()));

        Assert.Contains("Незнане вікно", failure?.Message);
    }

    [Fact]
    public void Answer_is_forgotten_when_another_window_cancels() => wpf.Run(() =>
    {
        var owner = Plain();
        var search = Search(owner);
        var first = DirtyEditor(search, Put("1.txt", "one"));
        var second = DirtyEditor(search, Put("2.txt", "two"));

        using (var answers = new Answers(Discard, Cancel))
        {
            search.Close();
            AllOpen(search, first, second);
            Assert.Equal(2, answers.Asked.Count);
        }
        using (var answers = new Answers(Discard, Discard))
        {
            search.Close();
            AllClosed(search, first, second);
            Assert.Equal(2, answers.Asked.Count);
        }
    });
}

[CollectionDefinition(nameof(CloseOwnerUnsavedTests), DisableParallelization = true)]
public sealed class CloseOwnerUnsavedCollection;
