using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>
/// Смуга шляху панелі: кнопка й меню дисків, хлібні крихти, редагування шляху, вільне місце.
/// Не знає про панель: поточний шлях бере в делегата <see cref="CurrentPath"/>, а наміри
/// (перейти, повернути фокус у список) повідомляє подіями.
/// </summary>
public partial class PathBar : UserControl, IBookmarkStar
{
    /// <summary>Поточний каталог панелі; задає панель.</summary>
    public Func<string> CurrentPath { get; set; } = () => "";
    /// <summary>Поточний каталог сусідньої панелі: туди веде вибір того самого диска.</summary>
    public Func<string> OtherPath { get; set; } = () => "";
    /// <summary>(шлях, ім’я для виділення після переходу).</summary>
    public event Action<string, string?>? NavigateRequested;
    /// <summary>Шлях, уведений вручну: чи це тека, чи файл, з’ясовує навігація.</summary>
    public event Action<string>? PathTyped;
    /// <summary>Після переходу, скасування чи порожнього введення фокус вертається в список.</summary>
    public event Action? FocusListRequested;
    /// <summary>У меню дисків вибрано «Підключитися до сервера».</summary>
    public event Action? ConnectRequested;
    /// <summary>Чи є каталог серед швидких; задає вікно.</summary>
    public Func<string, bool> IsBookmarked { get; set; } = _ => false;
    /// <summary>Натиснуто зірочку: додати цей каталог до швидких або прибрати.</summary>
    public event Action<string>? BookmarkToggled;
    /// <summary>Збережені підключення для меню дисків.</summary>
    public Func<IReadOnlyList<Dialogs.SavedConnection>>? SavedConnections { get; set; }

    public PathBar() => InitializeComponent();

    /// <summary>Перебудовує диск, хлібні крихти й вільне місце для <see cref="CurrentPath"/>.</summary>
    public void Update()
    {
        var path = CurrentPath();
        if (Core.Vfs.VfsPath.IsRemote(path))
        {
            DriveText.Text = Core.Vfs.VfsPath.Label(Core.Vfs.VfsPath.Parse(path).Protocol);
            DriveImage.Clear(DriveIcon);
        }
        else
        {
            var root = Path.GetPathRoot(ExactPath.Plain(path)) ?? path;
            DriveText.Text = root.TrimEnd('\\');
            DriveImage.Show(DriveIcon, root, Drives.TypeOf(path));
        }

        CrumbPanel.Children.Clear();
        var segs = ExactPath.Segments(path);

        for (int i = 0; i < segs.Count; i++)
        {
            if (i > 0)
            {
                var sep = UiKit.Glyph("", 9);
                sep.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
                sep.Margin = new Thickness(1, 1, 1, 0);
                CrumbPanel.Children.Add(sep);
            }
            var target = segs[i].Path;
            var b = new Button { Content = new TextBlock { Text = segs[i].Name }, Style = (Style)FindResource(StyleKeys.CrumbButton) };
            if (i == segs.Count - 1) b.FontWeight = FontWeights.SemiBold;
            b.Click += (_, _) =>
            {
                NavigateRequested?.Invoke(target, null);
                FocusListRequested?.Invoke();
            };
            CrumbPanel.Children.Add(b);
        }
        CrumbScroll.UpdateLayout();
        CrumbScroll.ScrollToRightEnd();
        UpdateStar();
        UpdateFree();
    }

    /// <summary>Зафарбована зірочка — каталог уже серед швидких.</summary>
    public void UpdateStar()
    {
        bool has = IsBookmarked(CurrentPath());
        var title = has ? "Прибрати зі швидких каталогів" : "Додати до швидких каталогів";
        StarButton.Content = has ? "\uE735" : "\uE734";
        StarButton.ToolTip = title + " (Ctrl+Shift+D)";
        System.Windows.Automation.AutomationProperties.SetName(StarButton, title);
        StarButton.SetResourceReference(ForegroundProperty, has ? ThemeKeys.AccentBrush : ThemeKeys.TextDimBrush);
    }

    void StarButton_Click(object sender, RoutedEventArgs e) => BookmarkToggled?.Invoke(CurrentPath());

    /// <summary>Диск, для якого показано вільне місце.</summary>
    string freeRoot = "";
    /// <summary>Диски, які ще не відповіли; true — за цей час попросили оновити ще раз.</summary>
    readonly Dictionary<string, bool> freeAsked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Питає вільне місце у фоні: мережевий чи сплячий диск може відповідати десятки секунд.
    /// До диска йде не більше одного запиту водночас.
    /// </summary>
    public async void UpdateFree()
    {
        var root = Path.GetPathRoot(CurrentPath()) ?? "";
        if (root != freeRoot) ShowFree(null);
        freeRoot = root;
        if (freeAsked.ContainsKey(root))
        {
            freeAsked[root] = true;
            return;
        }
        (string, long, long)? info;
        do
        {
            freeAsked[root] = false;
            info = await Task.Run(() => Drives.Free(root));
        }
        while (freeAsked[root]);
        freeAsked.Remove(root);
        if (root == freeRoot) ShowFree(info);
    }

    void ShowFree((string Label, long Free, long Total)? info)
    {
        if (info is var (label, free, total))
        {
            FreeText.Text = $"{SizeFormat.FormatSize(free)} вільно";
            FreeText.ToolTip = $"{label}  ·  вільно {SizeFormat.FormatSize(free)} з {SizeFormat.FormatSize(total)}";
        }
        else
        {
            FreeText.Text = "";
            FreeText.ToolTip = null;
        }
    }

    public void BeginEditPath()
    {
        PathBox.Text = CurrentPath();
        PathBox.Visibility = Visibility.Visible;
        CrumbScroll.Visibility = Visibility.Hidden;
        PathBox.Focus();
        PathBox.SelectAll();
    }

    void EndEditPath()
    {
        PathBox.Visibility = Visibility.Collapsed;
        CrumbScroll.Visibility = Visibility.Visible;
    }

    void PathBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        BeginEditPath();
        e.Handled = true;
    }

    void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var t = UserInput.Expand(PathBox.Text);
            EndEditPath();
            if (t.Length == 0) { FocusListRequested?.Invoke(); return; }
            string full;
            try { full = LocalPaths.Combine(CurrentPath(), t); }
            catch { full = t; }
            PathTyped?.Invoke(full);
            FocusListRequested?.Invoke();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            EndEditPath();
            FocusListRequested?.Invoke();
        }
    }

    void PathBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EndEditPath();

    void DriveButton_Click(object sender, RoutedEventArgs e) => ShowDriveMenu();

    public void ShowDriveMenu()
    {
        var menu = new ContextMenu();
        foreach (var d in Drives.List())
        {
            var root = d.Root;
            var icon = new Image { Width = 16, Height = 16 };
            DriveImage.Show(icon, root, d.Type);
            var mi = new MenuItem { Header = DriveHeader(root, Drives.TypeName(d.Type)), Icon = icon };
            mi.Click += (_, _) =>
            {
                NavigateRequested?.Invoke(Drives.Target(root, CurrentPath(), OtherPath()), null);
                FocusListRequested?.Invoke();
            };
            menu.Items.Add(mi);
            _ = FillDriveAsync(mi, d);
        }
        var saved = SavedConnections?.Invoke() ?? [];
        if (saved.Count > 0) menu.Items.Add(new Separator());
        foreach (var connection in saved) menu.Items.Add(ConnectionItem(connection));
        menu.Items.Add(UiKit.MakeMenuItem("\uE968", "Менеджер підключень…", null, () => ConnectRequested?.Invoke()));
        menu.Items.Add(new Separator());
        foreach (var (glyph, title, path) in Drives.Places())
        {
            menu.Items.Add(UiKit.MakeMenuItem(glyph, title, null, () =>
            {
                NavigateRequested?.Invoke(path, null);
                FocusListRequested?.Invoke();
            }));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(UiKit.MakeMenuItem("\uE8CE", "Підключити мережевий диск…", null,
            () => NetworkShares.ShowMapDriveDialog(OwnerHandle)));
        menu.Items.Add(UiKit.MakeMenuItem("\uE8CD", "Відключити мережевий диск…", null,
            () => NetworkShares.ShowDisconnectDialog(OwnerHandle)));

        menu.PlacementTarget = DriveButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Пункт збереженого підключення; вільне місце не питається, щоб меню не чекало на мережу.</summary>
    MenuItem ConnectionItem(Dialogs.SavedConnection connection)
    {
        var item = new MenuItem
        {
            Header = UiKit.EscapeAccess(connection.Name),
            InputGestureText = connection.Location,
            Icon = connection.IsShare
                ? new Image { Source = ShellIcons.GetDrive(DriveType.Network), Width = 16, Height = 16 }
                : UiKit.Glyph("\uE968"),
        };
        item.Click += (_, _) =>
        {
            NavigateRequested?.Invoke(connection.Location, null);
            FocusListRequested?.Invoke();
        };
        return item;
    }

    IntPtr OwnerHandle => Window.GetWindow(this) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;

    static string DriveHeader(string root, string label) => $"_{root[0]}:   {UiKit.EscapeAccess(label)}";

    /// <summary>Меню вже відкрите; мітка й вільне місце з'являються, коли диск відповість.</summary>
    static async Task FillDriveAsync(MenuItem item, DriveEntry drive)
    {
        var info = await Task.Run(() => Drives.Describe(drive));
        item.Header = DriveHeader(drive.Root, info.Label);
        item.InputGestureText = info.Extra;
    }
}
