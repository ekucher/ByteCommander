using System.Collections.Specialized;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ByteCommander.Controls;
using ByteCommander.Core.Commands;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander;

public partial class MainWindow : Window
{
    readonly AppSettings settings;
    CommandRegistry<Hotkey> commands = null!;
    readonly DispatcherTimer toastTimer;
    FilePanel active;
    int historyIndex;

    FilePanel Other => active == LeftPanel ? RightPanel : LeftPanel;
    IntPtr Hwnd => new WindowInteropHelper(this).Handle;

    public MainWindow(AppSettings settings)
    {
        InitializeComponent();
        this.settings = settings;
        FilePanel.ShowHidden = settings.ShowHidden;
        active = LeftPanel;
        historyIndex = settings.CommandHistory.Count;

        foreach (var p in new[] { LeftPanel, RightPanel })
        {
            p.Activated += (s, _) => SetActive((FilePanel)s!);
            p.PathChanged += (s, _) => { if (s == active) UpdatePrompt(); };
            p.BackgroundMenuRequested += ShowBackgroundMenu;
            p.RenameRequested += panel => { SetActive(panel); Rename(); };
            p.FilesDropped += (_, files, dir, move) => { var _t = Transfer(files, ExactPath.AsDirTarget(dir), move); };
        }

        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        toastTimer.Tick += (_, _) =>
        {
            toastTimer.Stop();
            Toast.Visibility = Visibility.Collapsed;
        };

        BuildCommands();
        BuildFKeyBar();
        UpdateHiddenButton();
        RestoreWindowBounds();
    }

    // =====================================================================
    // Запуск / завершення
    // =====================================================================

    void RestoreWindowBounds()
    {
        if (settings.Window is { } b)
        {
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (vs.IntersectsWith(new Rect(b.X, b.Y, b.Width, b.Height)) && b.Width > 400 && b.Height > 300)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = b.X;
                Top = b.Y;
                Width = b.Width;
                Height = b.Height;
            }
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (settings.Maximized) WindowState = WindowState.Maximized;
    }

    void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sys = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var args = Environment.GetCommandLineArgs().Skip(1).Where(Directory.Exists).ToList();

        LeftPanel.Init(settings.Left, home);
        RightPanel.Init(settings.Right, sys);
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
        settings.ShowHidden = FilePanel.ShowHidden;
        settings.Theme = ThemeManager.Current;
        settings.Maximized = WindowState == WindowState.Maximized;
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        settings.Window = new WindowBounds { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height };
        if (settings.CommandHistory.Count > 100)
            settings.CommandHistory = settings.CommandHistory.Skip(settings.CommandHistory.Count - 100).ToList();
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
            ["file.new"] = NewFile,
            ["file.copy"] = () => CopyMove(false),
            ["file.move"] = () => CopyMove(true),
            ["file.rename"] = Rename,
            ["file.mkdir"] = MakeDir,
            ["file.delete"] = () => Delete(false),
            ["file.delete.permanent"] = () => Delete(true),
            ["search.files"] = ShowSearch,
            ["compare.files"] = CompareFiles,
            ["compare.folders"] = CompareFolders,
            ["archive.pack"] = Pack,
            ["archive.unpack"] = Unpack,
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
            ["clipboard.copy"] = () => ClipboardCopy(false),
            ["clipboard.cut"] = () => ClipboardCopy(true),
            ["clipboard.paste"] = ClipboardPaste,
            ["clipboard.copypath"] = CopyPath,
            ["cmdline.focus"] = FocusCommandLine,
            ["cmdline.insertname"] = PutNameToCommandLine,
            ["terminal.open"] = OpenTerminal,
            ["explorer.open"] = OpenExplorer,
            ["app.palette"] = ShowPalette,
            ["app.exit"] = Close,
        };
        foreach (var t in new[] { AppTheme.System, AppTheme.Dark, AppTheme.Light })
            actions[AppCommandTable.ThemeId(t)] = () => SetTheme(t);
        commands = AppCommandTable.Build(actions);
    }

    void BuildFKeyBar()
    {
        (Command<Hotkey> cmd, string label)[] bar =
        {
            (commands.Get("app.palette"), "Команди"), (commands.Get("file.rename"), "Перейм."), (commands.Get("file.view"), "Перегляд"), (commands.Get("file.edit"), "Редагув."),
            (commands.Get("file.copy"), "Копіювати"), (commands.Get("file.move"), "Перемістити"), (commands.Get("file.mkdir"), "Каталог"), (commands.Get("file.delete"), "Видалити"),
            (commands.Get("search.files"), "Пошук"), (commands.Get("bookmarks.show"), "Закладки"),
        };
        foreach (var (cmd, label) in bar)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var keyText = new TextBlock { Text = cmd.Keys[0].ToString(), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 6, 0) };
            keyText.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.AccentBrush);
            sp.Children.Add(keyText);
            var labelText = new TextBlock { Text = label };
            labelText.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
            sp.Children.Add(labelText);
            var b = new Button { Content = sp, Style = (Style)FindResource(StyleKeys.FKeyButton), ToolTip = cmd.Title };
            b.Click += (_, _) => cmd.Run();
            FKeyBar.Children.Add(b);
        }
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
        bool canPaste;
        try { canPaste = Clipboard.ContainsFileDropList(); } catch { canPaste = false; }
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

    void SwitchPanel()
    {
        var o = Other;
        SetActive(o);
        o.FocusList();
    }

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
        var name = it.Name.Contains(' ') ? $"\"{it.Name}\"" : it.Name;
        if (CommandLine.Text.Length > 0 && !CommandLine.Text.EndsWith(' ')) CommandLine.Text += " ";
        CommandLine.Text += name + " ";
        FocusCommandLine();
    }

    void CommandLine_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var hist = settings.CommandHistory;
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
            case Key.Up when hist.Count > 0:
                e.Handled = true;
                historyIndex = Math.Max(0, historyIndex - 1);
                CommandLine.Text = hist[historyIndex];
                CommandLine.CaretIndex = CommandLine.Text.Length;
                break;
            case Key.Down when hist.Count > 0:
                e.Handled = true;
                historyIndex = Math.Min(hist.Count, historyIndex + 1);
                CommandLine.Text = historyIndex < hist.Count ? hist[historyIndex] : "";
                CommandLine.CaretIndex = CommandLine.Text.Length;
                break;
        }
    }

    void RunCommandLine(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.Length == 0) return;
        var hist = settings.CommandHistory;
        hist.Remove(cmd);
        hist.Add(cmd);
        historyIndex = hist.Count;
        var dir = active.CurrentPath;

        if (Regex.IsMatch(cmd, @"^[a-zA-Z]:$"))
        {
            active.Navigate(cmd + "\\");
            return;
        }
        var cd = Regex.Match(cmd, @"^cd(?:\s+/d)?(?:\s+|(?=[\\./]))(.+)$", RegexOptions.IgnoreCase);
        if (cd.Success)
        {
            var arg = Environment.ExpandEnvironmentVariables(cd.Groups[1].Value.Trim().Trim('"'));
            active.Navigate(Path.Combine(dir, arg));
            return;
        }

        try
        {
            var candidate = Path.Combine(dir, cmd.Trim('"'));
            if (Directory.Exists(candidate))
            {
                active.Navigate(candidate);
                return;
            }
            if (File.Exists(candidate))
            {
                ShellLauncher.ShellOpen(candidate, dir);
                return;
            }
        }
        catch
        {
            // не шлях — виконуємо як команду
        }

        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", "/k " + cmd) { WorkingDirectory = dir, UseShellExecute = true });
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

    void NewFile()
    {
        var name = Prompts.Input(this, "Новий файл", "Ім’я нового файлу:", "новий.txt", selectStem: true)?.Trim();
        if (string.IsNullOrEmpty(name)) { active.FocusList(); return; }
        try
        {
            var full = Path.Combine(active.CurrentPath, name);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (!File.Exists(full)) File.WriteAllBytes(full, Array.Empty<byte>());
            active.Refresh();
            active.SelectByName(Path.GetFileName(full));
            new ViewerWindow(full, ViewerMode.Edit) { Owner = this }.Show();
        }
        catch (Exception ex)
        {
            Prompts.Error(this, ex.Message);
        }
    }

    void MakeDir()
    {
        var suggestion = active.CurrentItem is { IsParent: false } cur && !cur.IsDirectory ? Path.GetFileNameWithoutExtension(cur.Name) : "";
        var name = Prompts.Input(this, "Новий каталог", "Ім’я нового каталогу (можна вкладені: a\\b\\c):", suggestion)?.Trim();
        if (string.IsNullOrEmpty(name)) { active.FocusList(); return; }
        try
        {
            Directory.CreateDirectory(Path.Combine(active.CurrentPath, name));
            active.Refresh();
            active.SelectByName(name.Split('\\', '/')[0]);
        }
        catch (Exception ex)
        {
            Prompts.Error(this, ex.Message);
        }
    }

    void Rename()
    {
        if (active.CurrentItem is not { IsParent: false } it) return;
        var newName = Prompts.Input(this, "Перейменування", $"Нове ім’я для «{it.Name}»:", it.Name, selectStem: !it.IsDirectory)?.Trim();
        if (string.IsNullOrEmpty(newName) || newName == it.Name) { active.FocusList(); return; }
        try
        {
            var dst = Path.Combine(ExactNames.Parent(it.FullPath), newName);
            if (it.IsDirectory)
            {
                if (string.Equals(it.Name, newName, StringComparison.OrdinalIgnoreCase))
                {
                    var tmp = it.FullPath + ".~" + Guid.NewGuid().ToString("N")[..6];
                    Directory.Move(it.FullPath, tmp);
                    Directory.Move(tmp, dst);
                }
                else Directory.Move(it.FullPath, dst);
            }
            else File.Move(it.FullPath, dst);
            active.Refresh();
            active.SelectByName(Path.GetFileName(dst));
        }
        catch (Exception ex)
        {
            Prompts.Error(this, ex.Message);
        }
    }

    void CopyMove(bool move)
    {
        var targets = active.GetTargets();
        if (targets.Count == 0) return;
        var verb = move ? "Перемістити" : "Копіювати";
        var input = Prompts.Input(this, verb, $"{verb} {SizeFormat.Describe(targets.Select(t => t.Name).ToList())} до:", ExactPath.AsDirTarget(Other.CurrentPath));
        if (ResolveInputPath(input) is not { } full) { active.FocusList(); return; }
        _ = Transfer(targets.Select(t => t.FullPath).ToArray(), full, move);
    }

    /// <summary>
    /// Шлях, введений у діалозі, відносно активної панелі: розкриває %ЗМІННІ%, знімає лапки,
    /// зберігає кінцевий «\» (ознака каталогу). null — скасовано, порожньо або некоректний шлях.
    /// </summary>
    string? ResolveInputPath(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var text = Environment.ExpandEnvironmentVariables(input.Trim().Trim('"'));
        try
        {
            var full = Path.Combine(active.CurrentPath, text);
            return text.EndsWith('\\') || text.EndsWith('/') ? ExactPath.AsDirTarget(full) : full;
        }
        catch (Exception ex)
        {
            Prompts.Error(this, ex.Message);
            return null;
        }
    }

    Task<bool> Transfer(string[] sources, string dest, bool move) =>
        RunOperation(move ? "Переміщення" : "Копіювання", (op, ct) => op.Transfer(sources, dest, move, ct));

    async void Delete(bool permanent)
    {
        var targets = active.GetTargets();
        if (targets.Count == 0) return;
        var what = SizeFormat.Describe(targets.Select(t => t.Name).ToList());
        var ok = permanent
            ? Prompts.Confirm(this, "Видалення назавжди", $"Видалити {what} НАЗАВЖДИ?\nЦю дію неможливо скасувати.", "Видалити назавжди")
            : Prompts.Confirm(this, "Видалення", $"Перемістити {what} до кошика?", "До кошика");
        if (!ok) { active.FocusList(); return; }

        var paths = targets.Select(t => t.FullPath).ToList();
        var panel = active;
        if (permanent)
        {
            await RunOperation("Видалення", (op, ct) => op.DeletePermanent(paths, ct));
        }
        else
        {
            int rc = await Task.Run(() => NativeMethods.Recycle(paths));
            if (rc != 0 && rc != 0x4C7 /* скасовано */) ExactNames.RecycleError(this, rc);
            LeftPanel.Refresh();
            RightPanel.Refresh();
        }
        panel.FocusList();
    }

    /// <returns>true — операцію завершено повністю: без скасування, без фатальної помилки й без помилок по файлах.</returns>
    async Task<bool> RunOperation(string title, Action<FileOperation, CancellationToken> work)
    {
        var outcome = await new OperationRunner(new ProgressPresenter(this)).RunAsync(title, AskConflict, work);
        if (outcome.Canceled) ShowToast("Операцію скасовано");
        else if (outcome.Completed) ShowToast($"{title}: готово  ·  {outcome.Summary}");
        LeftPanel.Refresh();
        RightPanel.Refresh();
        active.FocusList();
        return outcome.Completed;
    }

    ConflictChoice AskConflict(string src, string dst) => Dispatcher.Invoke(() =>
    {
        static string Info(string p)
        {
            try
            {
                var fi = new FileInfo(p);
                return fi.Exists ? $"{SizeFormat.FormatSize(fi.Length)},  {fi.LastWriteTime:dd.MM.yyyy HH:mm:ss}" : "";
            }
            catch
            {
                return "";
            }
        }
        var srcInfo = Info(src);
        var msg = $"Файл уже існує:\n{dst}\n\n" +
                  (srcInfo.Length > 0 ? $"Новий:        {srcInfo}\n" : "") +
                  $"Існуючий:   {Info(dst)}";
        int r = Prompts.Ask(this, "Конфлікт імен", msg,
            new[] { "Замінити", "Замінити всі", "Пропустити", "Пропустити всі", "Перейменувати", "Скасувати" }, 0, 5);
        return r switch
        {
            0 => ConflictChoice.Overwrite,
            1 => ConflictChoice.OverwriteAll,
            2 => ConflictChoice.Skip,
            3 => ConflictChoice.SkipAll,
            4 => ConflictChoice.Rename,
            _ => ConflictChoice.Cancel,
        };
    });

    void Pack()
    {
        var targets = active.GetTargets();
        if (targets.Count == 0) return;
        var baseName = targets.Count == 1
            ? (targets[0].IsDirectory ? targets[0].Name : Path.GetFileNameWithoutExtension(targets[0].Name))
            : new DirectoryInfo(active.CurrentPath).Name.TrimEnd(':', '\\');
        if (baseName.Length == 0) baseName = "архів";
        var dest = Prompts.Input(this, "Пакування", $"Запакувати {SizeFormat.Describe(targets.Select(t => t.Name).ToList())} в архів:",
            Path.Combine(Other.CurrentPath, baseName + ".zip"), selectStem: true);
        if (ResolveInputPath(dest) is not { } full) { active.FocusList(); return; }
        if (!full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) full += ".zip";
        var paths = targets.Select(t => t.FullPath).ToList();
        _ = RunOperation("Пакування", (op, ct) => op.Pack(paths, full, ct));
    }

    void Unpack()
    {
        var zips = active.GetTargets().Where(t => !t.IsDirectory && t.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                         .Select(t => t.FullPath).ToList();
        if (zips.Count == 0)
        {
            ShowToast("Виберіть ZIP-архів(и) для розпакування");
            return;
        }
        var suggested = ExactPath.AsDirTarget(zips.Count == 1
            ? Path.Combine(Other.CurrentPath, Path.GetFileNameWithoutExtension(zips[0]))
            : Other.CurrentPath);
        var dest = Prompts.Input(this, "Розпакування", $"Розпакувати {SizeFormat.Describe(zips.Select(Path.GetFileName).ToList()!)} до:", suggested);
        if (ResolveInputPath(dest) is not { } full) { active.FocusList(); return; }
        _ = RunOperation("Розпакування", (op, ct) => op.Unpack(zips, full, ct));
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
    // Буфер обміну
    // =====================================================================

    void ClipboardCopy(bool cut)
    {
        var targets = active.GetTargets();
        if (targets.Count == 0) return;
        var sc = new StringCollection();
        sc.AddRange(targets.Select(t => t.FullPath).ToArray());
        var data = new DataObject();
        data.SetFileDropList(sc);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
        try
        {
            Clipboard.SetDataObject(data, true);
            ShowToast($"{(cut ? "Вирізано" : "Скопійовано")} у буфер: {SizeFormat.Describe(targets.Select(t => t.Name).ToList())}");
        }
        catch (Exception ex)
        {
            Prompts.Error(this, "Буфер обміну зайнятий: " + ex.Message);
        }
    }

    void ClipboardPaste()
    {
        string[] files;
        bool move = false;
        try
        {
            if (!Clipboard.ContainsFileDropList()) return;
            files = Clipboard.GetFileDropList().Cast<string>().ToArray();
            if (Clipboard.GetData("Preferred DropEffect") is MemoryStream ms && ms.Length >= 4)
            {
                var b = new byte[4];
                ms.Read(b, 0, 4);
                move = (BitConverter.ToInt32(b, 0) & 2) != 0;
            }
        }
        catch
        {
            return;
        }
        if (files.Length == 0) return;
        _ = PasteAsync(files, move);
    }

    async Task PasteAsync(string[] files, bool move)
    {
        bool completed = await Transfer(files, ExactPath.AsDirTarget(active.CurrentPath), move);
        // «Вирізати» знімаємо з буфера лише після повного успіху — інакше користувач може повторити вставку.
        if (move && completed)
        {
            try { Clipboard.Clear(); } catch { }
        }
    }

    void CopyPath()
    {
        var targets = active.GetTargets();
        var text = targets.Count == 0 ? active.CurrentPath : string.Join(Environment.NewLine, targets.Select(t => t.FullPath));
        try
        {
            Clipboard.SetText(text);
            ShowToast(targets.Count > 1 ? $"Скопійовано {targets.Count} шляхів" : "Шлях скопійовано: " + text);
        }
        catch { }
    }

    // =====================================================================
    // Інше
    // =====================================================================

    void ToggleHidden()
    {
        FilePanel.ShowHidden = !FilePanel.ShowHidden;
        UpdateHiddenButton();
        LeftPanel.Refresh();
        RightPanel.Refresh();
        ShowToast(FilePanel.ShowHidden ? "Приховані файли показано" : "Приховані файли сховано");
    }

    void UpdateHiddenButton()
    {
        HiddenButton.Content = FilePanel.ShowHidden ? "\uE7B3" : "\uED1A";
        HiddenButton.SetResourceReference(ForegroundProperty, FilePanel.ShowHidden ? ThemeKeys.AccentBrush : ThemeKeys.TextDimBrush);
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
        var dir = active.CurrentPath;
        try
        {
            Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{(dir.EndsWith('\\') ? dir + "." : dir)}\"") { UseShellExecute = true });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo("powershell.exe") { WorkingDirectory = dir, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Prompts.Error(this, ex.Message);
            }
        }
    }

    void OpenExplorer()
    {
        var it = active.CurrentItem;
        if (it == null || it.IsParent) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{active.CurrentPath}\"") { UseShellExecute = true });
        else Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{it.FullPath}\"") { UseShellExecute = true });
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
        var files = active.GetTargets().Where(t => !t.IsDirectory).ToList();
        if (active.GetTargets().Count == 2 && files.Count == 2)
        {
            OpenFileCompare(files[0].FullPath, files[1].FullPath);
            return;
        }
        if (active.CurrentItem is not { IsParent: false } cur)
        {
            CompareFolders();
            return;
        }
        string sameName = Path.Combine(Other.CurrentPath, cur.Name);
        if (cur.IsDirectory)
        {
            var otherDir = Directory.Exists(sameName) ? sameName : Other.CurrentPath;
            OpenFolderCompare(active == LeftPanel ? cur.FullPath : otherDir, active == LeftPanel ? otherDir : cur.FullPath);
            return;
        }
        string? other = File.Exists(sameName) ? sameName
            : Other.CurrentItem is { IsDirectory: false, IsParent: false } oi ? oi.FullPath : null;
        if (other == null)
        {
            var input = Prompts.Input(this, "Порівняти з…", $"Порівняти «{cur.Name}» з файлом:", sameName);
            if (ResolveInputPath(input) is not { } path) { active.FocusList(); return; }
            if (!File.Exists(path)) { Prompts.Error(this, $"Файл не знайдено:\n{path}"); return; }
            other = path;
        }
        if (active == LeftPanel) OpenFileCompare(cur.FullPath, other);
        else OpenFileCompare(other, cur.FullPath);
    }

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
        foreach (var b in settings.Bookmarks)
        {
            var p = b;
            entries.Add(new PaletteEntry("Перейти: " + p, "закладка", "\uE734", () => { active.Navigate(p); active.FocusList(); }));
        }
        foreach (var d in DriveInfo.GetDrives())
        {
            var root = d.Name;
            entries.Add(new PaletteEntry("Диск " + root, "", "\uEDA2", () => { active.Navigate(root); active.FocusList(); }));
        }
        new PaletteWindow(this, entries).Show();
    }

    void ShowBookmarks()
    {
        var m = new ContextMenu();
        int n = 1;
        foreach (var b in settings.Bookmarks)
        {
            var path = b;
            var mi = new MenuItem
            {
                Header = (n <= 9 ? $"_{n}   " : "     ") + UiKit.EscapeAccess(path),
                Icon = UiKit.Glyph("\uE734"),
                IsEnabled = Directory.Exists(path),
            };
            mi.Click += (_, _) =>
            {
                active.Navigate(path);
                active.FocusList();
            };
            m.Items.Add(mi);
            n++;
        }
        if (settings.Bookmarks.Count > 0) m.Items.Add(new Separator());
        bool has = settings.Bookmarks.Contains(active.CurrentPath, StringComparer.OrdinalIgnoreCase);
        m.Items.Add(UiKit.MakeMenuItem(has ? "\uE735" : "\uE734",
            has ? "Прибрати поточний каталог із закладок" : "Додати поточний каталог до закладок", commands.Get("bookmarks.toggle").Gesture(), ToggleBookmark));
        m.PlacementTarget = active;
        m.Placement = PlacementMode.Relative;
        m.HorizontalOffset = 60;
        m.VerticalOffset = 80;
        m.IsOpen = true;
    }

    void ToggleBookmark()
    {
        var p = active.CurrentPath;
        var existing = settings.Bookmarks.FirstOrDefault(b => string.Equals(b, p, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            settings.Bookmarks.Remove(existing);
            ShowToast("Закладку прибрано: " + p);
        }
        else
        {
            settings.Bookmarks.Add(p);
            ShowToast("Закладку додано: " + p);
        }
        settings.Save();
    }

    // ---------- Кнопки панелі інструментів ----------
    void Back_Click(object s, RoutedEventArgs e) => active.GoBack();
    void Forward_Click(object s, RoutedEventArgs e) => active.GoForward();
    void Up_Click(object s, RoutedEventArgs e) => active.GoUp();
    void Refresh_Click(object s, RoutedEventArgs e) => active.Refresh();
    void MkDir_Click(object s, RoutedEventArgs e) => MakeDir();
    void Copy_Click(object s, RoutedEventArgs e) => CopyMove(false);
    void Move_Click(object s, RoutedEventArgs e) => CopyMove(true);
    void Rename_Click(object s, RoutedEventArgs e) => Rename();
    void Delete_Click(object s, RoutedEventArgs e) => Delete(false);
    void Search_Click(object s, RoutedEventArgs e) => ShowSearch();
    void Bookmarks_Click(object s, RoutedEventArgs e) => ShowBookmarks();
    void Pack_Click(object s, RoutedEventArgs e) => Pack();
    void Swap_Click(object s, RoutedEventArgs e) => SwapPanels();
    void Hidden_Click(object s, RoutedEventArgs e) => ToggleHidden();
    void Terminal_Click(object s, RoutedEventArgs e) => OpenTerminal();
    void Palette_Click(object s, RoutedEventArgs e) => ShowPalette();
    void Compare_Click(object s, RoutedEventArgs e) => CompareFiles();
    void Theme_Click(object s, RoutedEventArgs e) => CycleTheme();
}
