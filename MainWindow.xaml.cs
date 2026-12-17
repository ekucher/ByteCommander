using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ByteCommander.Controls;
using ByteCommander.Core.Commands;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Navigation;
using ByteCommander.Core.Operations;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander;

public partial class MainWindow : Window
{
    readonly AppSettings settings;
    CommandRegistry<Hotkey> commands = null!;
    readonly PanelOptions panelOptions;
    readonly FeatureFlags features;
    readonly BookmarkList bookmarks;
    readonly DispatcherTimer toastTimer;
    FilePanel active;
    readonly CommandHistory history;
    readonly FileCommands fileCmd;

    FilePanel Other => active == LeftPanel ? RightPanel : LeftPanel;
    IntPtr Hwnd => new WindowInteropHelper(this).Handle;

    public MainWindow(AppSettings settings, PanelOptions panelOptions, FeatureFlags features, BookmarkList bookmarks, CommandHistory history, Core.Archives.ArchiveSession archives)
    {
        InitializeComponent();
        this.settings = settings;
        this.panelOptions = panelOptions;
        this.features = features;
        this.bookmarks = bookmarks;
        this.history = history;
        active = LeftPanel;
        fileCmd = new FileCommands(this, () => active, () => Other,
            () => { LeftPanel.Refresh(); RightPanel.Refresh(); }, ShowToast,
            (path, mode) => new ViewerWindow(path, mode) { Owner = this }.Show(), archives);

        foreach (var p in new[] { LeftPanel, RightPanel })
        {
            p.Activated += (s, _) => SetActive((FilePanel)s!);
            p.PathChanged += (s, _) => { if (s == active) UpdatePrompt(); };
            p.BackgroundMenuRequested += ShowBackgroundMenu;
            p.RenameRequested += panel => { SetActive(panel); fileCmd.Rename(); };
            p.FilesDropped += (_, files, dir, move) => { var _t = fileCmd.Transfer(files, ExactPath.AsDirTarget(dir), move); };
        }

        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        toastTimer.Tick += (_, _) =>
        {
            toastTimer.Stop();
            Toast.Visibility = Visibility.Collapsed;
        };

        BuildCommands();
        foreach (var (id, label) in AppCommandTable.FKeyBar)
            FKeyBar.Children.Add(UiKit.MakeFKeyButton(commands.Get(id), label));
        UpdateHiddenButton();
        WindowPlacement.Restore(this, settings);
    }

    // =====================================================================
    // Запуск / завершення
    // =====================================================================

    void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sys = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var args = Environment.GetCommandLineArgs().Skip(1).Where(LocalPaths.DirectoryExists).ToList();

        LeftPanel.Init(settings.Left, home, panelOptions, features, fileCmd.PanelArchives);
        RightPanel.Init(settings.Right, sys, panelOptions, features, fileCmd.PanelArchives);
        if (args.Count > 0) LeftPanel.Navigate(args[0]);
        if (args.Count > 1) RightPanel.Navigate(args[1]);

        var start = settings.RightPanelActive && args.Count == 0 ? RightPanel : LeftPanel;
        SetActive(start);
        start.FocusList();
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        settings.Left = LeftPanel.GetState();
        settings.Right = RightPanel.GetState();
        settings.RightPanelActive = active == RightPanel;
        settings.ShowHidden = panelOptions.ShowHidden;
        settings.Theme = ThemeManager.Current;
        WindowPlacement.Capture(this, settings);
        settings.CommandHistory = CommandHistory.Trim(settings.CommandHistory, 100);
        settings.Save();
    }

    void SetActive(FilePanel p)
    {
        active = p;
        LeftPanel.IsActivePanel = p == LeftPanel;
        RightPanel.IsActivePanel = p == RightPanel;
        UpdatePrompt();
    }

    void UpdatePrompt() => PromptText.Text = active.CurrentPath + ">";

    void ShowToast(string message)
    {
        ToastText.Text = message;
        Toast.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }

    // =====================================================================
    // Команди — єдиний реєстр: клавіші, палітра, F-панель і меню беруться звідси
    // =====================================================================

    void InPanel(FilePanel p, Action<FilePanel> action)
    {
        SetActive(p);
        p.FocusList();
        action(p);
    }

    void BuildCommands()
    {
        var actions = new Dictionary<string, Action>
        {
            ["file.view"] = View,
            ["file.edit"] = Edit,
            ["file.new"] = fileCmd.NewFile,
            ["file.copy"] = () => fileCmd.CopyMove(false),
            ["file.move"] = () => fileCmd.CopyMove(true),
            ["file.rename"] = fileCmd.Rename,
            ["file.mkdir"] = fileCmd.MakeDir,
            ["file.delete"] = () => fileCmd.Delete(false),
            ["file.delete.permanent"] = () => fileCmd.Delete(true),
            ["search.files"] = ShowSearch,
            ["compare.files"] = CompareFiles,
            ["compare.folders"] = CompareFolders,
            ["archive.pack"] = fileCmd.Pack,
            ["archive.unpack"] = fileCmd.Unpack,
            ["file.properties"] = Properties,
            ["panel.folder.properties"] = () => NativeMethods.ShowProperties(active.CurrentPath, Hwnd),
            ["panel.context.menu"] = () => active.ShowContextMenuForCurrent(),
            ["panel.size.item"] = () => { if (active.CurrentItem is { } it) active.CalcSize(it); },
            ["panel.size.all"] = () => active.CalcAllSizes(),
            ["file.open"] = () => active.OpenCurrent(),
            ["panel.tab.new"] = () => { active.NewTab(); active.FocusList(); },
            ["panel.tab.close"] = () => { active.CloseTab(); active.FocusList(); },
            ["panel.tab.next"] = () => { active.NextTab(1); active.FocusList(); },
            ["panel.tab.prev"] = () => { active.NextTab(-1); active.FocusList(); },
            ["panel.switch"] = SwitchPanel,
            ["nav.back"] = () => active.GoBack(),
            ["nav.forward"] = () => active.GoForward(),
            ["nav.up"] = () => active.GoUp(),
            ["nav.enter"] = () => active.EnterCurrentDir(),
            ["nav.root"] = () => active.GoRoot(),
            ["panel.drive.left"] = () => InPanel(LeftPanel, p => p.ShowDriveMenu()),
            ["panel.drive.right"] = () => InPanel(RightPanel, p => p.ShowDriveMenu()),
            ["nav.path.edit"] = () => active.BeginEditPath(),
            ["bookmarks.show"] = ShowBookmarks,
            ["bookmarks.toggle"] = ToggleBookmark,
            ["panel.refresh"] = () => active.Refresh(),
            ["view.hidden.toggle"] = ToggleHidden,
            ["panel.filter"] = () => active.ShowFilter(),
            ["panel.swap"] = SwapPanels,
            ["panel.mirror"] = () => Other.Navigate(active.CurrentPath, active.CurrentItem?.Name),
            ["sort.name"] = () => active.SetSort(SortKey.Name),
            ["sort.ext"] = () => active.SetSort(SortKey.Ext),
            ["sort.date"] = () => active.SetSort(SortKey.Date),
            ["sort.size"] = () => active.SetSort(SortKey.Size),
            ["select.toggle"] = () => active.ToggleMarkCurrent(),
            ["select.all"] = () => active.MarkAll(true),
            ["select.none"] = () => active.MarkAll(false),
            ["select.mask.add"] = () => MarkByMask(true),
            ["select.mask.remove"] = () => MarkByMask(false),
            ["select.invert"] = () => active.InvertMarks(),
            ["clipboard.copy"] = () => fileCmd.ClipboardCopy(false),
            ["clipboard.cut"] = () => fileCmd.ClipboardCopy(true),
            ["clipboard.paste"] = fileCmd.ClipboardPaste,
            ["clipboard.copypath"] = fileCmd.CopyPath,
            ["cmdline.focus"] = FocusCommandLine,
            ["cmdline.insertname"] = PutNameToCommandLine,
            ["terminal.open"] = OpenTerminal,
            ["explorer.open"] = OpenExplorer,
            ["app.palette"] = ShowPalette,
            ["app.exit"] = Close,
        };
        foreach (var t in new[] { AppTheme.System, AppTheme.Dark, AppTheme.Light })
            actions[AppCommandTable.ThemeId(t)] = () => SetTheme(t);
        commands = AppCommandTable.Build(fileCmd.GuardArchive(actions));
    }

    MenuItem MenuItemFor(string id, bool enabled = true)
    {
        var c = commands.Get(id);
        return UiKit.MakeMenuItem(c.Glyph, c.Title, c.Gesture(), c.Run, enabled);
    }

    /// <summary>Меню каталогу (правий клік на порожньому місці панелі).</summary>
    void ShowBackgroundMenu(FilePanel panel)
    {
        SetActive(panel);
        bool canPaste = FileClipboard.CanPaste();
        var m = new ContextMenu();
        m.Items.Add(MenuItemFor("file.mkdir"));
        m.Items.Add(MenuItemFor("file.new"));
        m.Items.Add(MenuItemFor("clipboard.paste", canPaste));
        m.Items.Add(new Separator());
        m.Items.Add(MenuItemFor("panel.refresh"));
        m.Items.Add(MenuItemFor("terminal.open"));
        m.Items.Add(MenuItemFor("explorer.open"));
        m.Items.Add(MenuItemFor("panel.folder.properties"));
        m.PlacementTarget = panel;
        m.Placement = PlacementMode.MousePoint;
        m.IsOpen = true;
    }

    // =====================================================================
    // Клавіатура
    // =====================================================================

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var hotkey = Hotkey.Of(key, Keyboard.Modifiers);
        if (!commands.TryGetByKey(hotkey, out var cmd)) return;
        // У полях вводу працюють лише F-клавіші та палітра команд; решта — редагування тексту.
        if (Keyboard.FocusedElement is TextBox && !hotkey.IsFunctionKey && cmd.Id != "app.palette") return;

        e.Handled = true;
        // Модальні діалоги відкриваємо після обробки поточного натискання,
        // щоб символ клавіші (наприклад «+») не потрапив у поле вводу діалогу.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, cmd.Run);
    }

    void SwitchPanel() => InPanel(Other, static _ => { });

    // =====================================================================
    // Командний рядок
    // =====================================================================

    void FocusCommandLine()
    {
        CommandLine.Focus();
        CommandLine.CaretIndex = CommandLine.Text.Length;
    }

    void PutNameToCommandLine()
    {
        if (active.CurrentItem is not { IsParent: false } it) return;
        CommandLine.Text = CommandLineParser.AppendName(CommandLine.Text, it.Name);
        FocusCommandLine();
    }

    void CommandLine_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when Keyboard.Modifiers == ModifierKeys.None:
                e.Handled = true;
                var c = CommandLine.Text;
                CommandLine.Text = "";
                RunCommandLine(c);
                break;
            case Key.Escape:
                e.Handled = true;
                if (CommandLine.Text.Length > 0) CommandLine.Text = "";
                else active.FocusList();
                break;
            case Key.Tab:
                e.Handled = true;
                active.FocusList();
                break;
            case Key.Up when history.Count > 0:
                e.Handled = true;
                CommandLine.Text = history.Older();
                CommandLine.CaretIndex = CommandLine.Text.Length;
                break;
            case Key.Down when history.Count > 0:
                e.Handled = true;
                CommandLine.Text = history.Newer();
                CommandLine.CaretIndex = CommandLine.Text.Length;
                break;
        }
    }

    void RunCommandLine(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.Length == 0) return;
        history.Add(cmd);
        var dir = active.CurrentPath;

        switch (CommandLineParser.Parse(cmd))
        {
            case CommandLineIntent.Drive d:
                active.Navigate(d.Root);
                return;
            case CommandLineIntent.ChangeDir cd:
                active.Navigate(Path.Combine(dir, UserInput.Expand(cd.RawArg)));
                return;
        }

        var target = UserInput.ResolveCommandTarget(dir, cmd);
        try
        {
            switch (target.Kind)
            {
                case CommandTargetKind.Navigate:
                    active.Navigate(target.Path);
                    return;
                case CommandTargetKind.Open:
                    ShellLauncher.ShellOpen(target.Path, dir);
                    return;
            }
        }
        catch
        {
            // не вдалося перейти чи відкрити — виконуємо як команду (як і раніше)
        }

        try
        {
            ShellProcesses.RunInCmd(cmd, dir);
        }
        catch (Exception ex)
        {
            Prompts.Error(this, ex.Message);
        }
    }

    // =====================================================================
    // Файлові операції
    // =====================================================================

    void View()
    {
        if (active.CurrentItem is not { IsParent: false } it) return;
        if (it.IsDirectory)
        {
            active.CalcSize(it);
            return;
        }
        new ViewerWindow(it.FullPath, ViewerMode.View) { Owner = this }.Show();
    }

    void Edit()
    {
        if (active.CurrentItem is not { IsParent: false, IsDirectory: false } it) return;
        new ViewerWindow(it.FullPath, ViewerMode.Edit) { Owner = this }.Show();
    }

    void Properties()
    {
        var it = active.CurrentItem;
        NativeMethods.ShowProperties(it == null || it.IsParent ? active.CurrentPath : it.FullPath, Hwnd);
    }

    void MarkByMask(bool mark)
    {
        var mask = Prompts.Input(this, mark ? "Виділити" : "Зняти виділення",
            mark ? "Виділити файли за маскою (наприклад *.jpg; *.png):" : "Зняти виділення за маскою:", "*.*");
        if (!string.IsNullOrWhiteSpace(mask)) active.MarkByMask(mask, mark);
        active.FocusList();
    }

    // =====================================================================
    // Інше
    // =====================================================================

    void ToggleHidden()
    {
        panelOptions.ShowHidden = !panelOptions.ShowHidden;
        UpdateHiddenButton();
        LeftPanel.Refresh();
        RightPanel.Refresh();
        ShowToast(panelOptions.ShowHidden ? "Приховані файли показано" : "Приховані файли сховано");
    }

    void UpdateHiddenButton()
    {
        HiddenButton.Content = panelOptions.ShowHidden ? "\uE7B3" : "\uED1A";
        HiddenButton.SetResourceReference(ForegroundProperty, panelOptions.ShowHidden ? ThemeKeys.AccentBrush : ThemeKeys.TextDimBrush);
    }

    void SetTheme(AppTheme theme)
    {
        ThemeManager.Apply(theme);
        settings.Theme = theme;
        settings.Save();
        ShowToast("Тема: " + ThemeManager.DisplayName(theme));
    }

    /// <summary>Кнопка теми: як у системі → темна → світла → …</summary>
    void CycleTheme() => SetTheme(ThemeManager.Next(ThemeManager.Current));

    void SwapPanels()
    {
        var l = LeftPanel.CurrentPath;
        var r = RightPanel.CurrentPath;
        LeftPanel.Navigate(r);
        RightPanel.Navigate(l);
        active.FocusList();
    }

    void OpenTerminal()
    {
        try
        {
            ShellProcesses.OpenTerminal(active.CurrentPath);
        }
        catch (Exception ex)
        {
            Prompts.Error(this, ex.Message);
        }
    }

    void OpenExplorer()
    {
        var it = active.CurrentItem;
        ShellProcesses.OpenExplorer(active.CurrentPath, it == null || it.IsParent ? null : it.FullPath);
    }

    void ShowSearch() => new SearchWindow(this, active.CurrentPath, GoToFile).Show();

    // =====================================================================
    // Порівняння
    // =====================================================================

    /// <summary>
    /// Ctrl+F2: два виділені файли в активній панелі — їх; інакше файл під курсором і файл з тим самим ім’ям
    /// в іншій панелі (або файл під курсором там). Каталог під курсором — порівняння каталогів.
    /// Лівий файл завжди з лівої панелі.
    /// </summary>
    void CompareFiles()
    {
        switch (ComparePairResolver.Resolve(Snapshot(active), Snapshot(Other, withTargets: false), active == LeftPanel,
                    LocalPaths.FileExists, LocalPaths.DirectoryExists))
        {
            case CompareRequest.Files f:
                OpenFileCompare(f.Left, f.Right);
                break;
            case CompareRequest.Folders d:
                OpenFolderCompare(d.Left, d.Right);
                break;
            case CompareRequest.AskFile ask:
                var input = Prompts.Input(this, "Порівняти з…", $"Порівняти «{active.CurrentItem!.Name}» з файлом:", ask.Suggested);
                if (fileCmd.ResolveInputPath(input) is not { } path) { active.FocusList(); return; }
                if (!LocalPaths.FileExists(path)) { Prompts.Error(this, $"Файл не знайдено:\n{path}"); return; }
                var pair = ask.Complete(path);
                OpenFileCompare(pair.Left, pair.Right);
                break;
        }
    }

    /// <summary>Знімок панелі для резолвера; цілі потрібні лише активній панелі.</summary>
    static PanelSnapshot Snapshot(FilePanel p, bool withTargets = true) => new(p.CurrentPath,
        withTargets ? p.GetTargets().Select(Entry).ToList() : [], p.CurrentItem is { } it ? Entry(it) : null);

    static PanelEntry Entry(FileItem it) => new(it.Name, it.FullPath, it.IsDirectory, it.IsParent);

    /// <summary>Shift+F2: каталоги обох панелей.</summary>
    void CompareFolders() => OpenFolderCompare(LeftPanel.CurrentPath, RightPanel.CurrentPath);

    void OpenFileCompare(string left, string right) =>
        new Compare.TextCompareWindow(left, right) { Owner = this }.Show();

    void OpenFolderCompare(string left, string right) =>
        new Compare.FolderCompareWindow(left, right) { Owner = this }.Show();

    public void GoToFile(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (dir == null) return;
        if (active.Navigate(dir, Path.GetFileName(path))) active.FocusList();
    }

    void ShowPalette()
    {
        var entries = commands.All.Select(c => new PaletteEntry(c.Title, c.Gesture(), c.Glyph, c.Run)).ToList();
        entries.AddRange(PaletteEntries.Navigation(bookmarks.Items, Drives.Roots(), GoTo));
        new PaletteWindow(this, entries).Show();
    }

    void ShowBookmarks() =>
        BookmarksMenu.Show(active, bookmarks, active.CurrentPath, commands.Get("bookmarks.toggle").Gesture(), GoTo, ToggleBookmark);

    void GoTo(string path) { active.Navigate(path); active.FocusList(); }

    void ToggleBookmark()
    {
        var p = active.CurrentPath;
        ShowToast((bookmarks.Toggle(p) == BookmarkChange.Removed ? "Закладку прибрано: " : "Закладку додано: ") + p);
        settings.Save();
    }

    // ---------- Кнопки панелі інструментів ----------
    void Toolbar_Click(object s, RoutedEventArgs e) => commands.Get((string)((FrameworkElement)s).Tag).Run();
    void Theme_Click(object s, RoutedEventArgs e) => CycleTheme();
}
