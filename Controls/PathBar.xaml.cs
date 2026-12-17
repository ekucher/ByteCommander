using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>
/// Смуга шляху панелі: кнопка й меню дисків, хлібні крихти, редагування шляху, вільне місце.
/// Не знає про панель: поточний шлях бере в делегата <see cref="CurrentPath"/>, а наміри
/// (перейти, повернути фокус у список) повідомляє подіями.
/// </summary>
public partial class PathBar : UserControl
{
    /// <summary>Поточний каталог панелі; задає панель.</summary>
    public Func<string> CurrentPath { get; set; } = () => "";
    /// <summary>(шлях, ім’я для виділення після переходу).</summary>
    public event Action<string, string?>? NavigateRequested;
    /// <summary>Після переходу, скасування чи порожнього введення фокус вертається в список.</summary>
    public event Action? FocusListRequested;
    /// <summary>У меню дисків вибрано «Підключитися до сервера».</summary>
    public event Action? ConnectRequested;

    public PathBar() => InitializeComponent();

    /// <summary>Перебудовує диск, хлібні крихти й вільне місце для <see cref="CurrentPath"/>.</summary>
    public void Update()
    {
        var path = CurrentPath();
        if (Core.Vfs.VfsPath.IsRemote(path))
        {
            DriveText.Text = Core.Vfs.VfsPath.Parse(path).Protocol.ToString().ToUpperInvariant();
            DriveIcon.Source = null;
        }
        else
        {
            var root = Path.GetPathRoot(ExactPath.Plain(path)) ?? path;
            DriveText.Text = root.TrimEnd('\\');
            DriveIcon.Source = ShellIcons.GetDrive(root);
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
        UpdateFree();
    }

    public void UpdateFree()
    {
        if (Drives.Free(CurrentPath()) is var (label, free, total))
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
            if (LocalPaths.FileExists(full)) NavigateRequested?.Invoke(Path.GetDirectoryName(full)!, Path.GetFileName(full));
            else NavigateRequested?.Invoke(full, null);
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
            var mi = new MenuItem
            {
                Header = $"_{root[0]}:   {UiKit.EscapeAccess(d.Label)}",
                InputGestureText = d.Extra,
                Icon = new Image { Source = ShellIcons.GetDrive(root), Width = 16, Height = 16 },
            };
            mi.Click += (_, _) =>
            {
                NavigateRequested?.Invoke(root, null);
                FocusListRequested?.Invoke();
            };
            menu.Items.Add(mi);
        }
        menu.Items.Add(UiKit.MakeMenuItem("\uE968", "Підключитися до сервера…", null, () => ConnectRequested?.Invoke()));
        menu.Items.Add(new Separator());
        foreach (var (glyph, title, path) in Drives.Places())
        {
            menu.Items.Add(UiKit.MakeMenuItem(glyph, title, null, () =>
            {
                NavigateRequested?.Invoke(path, null);
                FocusListRequested?.Invoke();
            }));
        }

        menu.PlacementTarget = DriveButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
