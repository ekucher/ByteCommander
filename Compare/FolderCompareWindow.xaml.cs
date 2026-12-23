using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Compare;

/// <summary>Рядок дерева порівняння каталогів.</summary>
public sealed class FolderRow : INotifyPropertyChanged
{
    OwnIcon? ownIcon;

    public required FolderEntry Entry { get; init; }
    public int Depth { get; init; }
    public bool Expanded { get; init; }

    public EntryStatus Status => Entry.Status;
    public string Name => Entry.Name;
    public Thickness Indent => new(Depth * 18, 0, 0, 0);
    public string Expander => Entry.IsDirectory && Entry.Children.Count > 0 ? (Expanded ? "" : "") : "";

    /// <summary>Загальна іконка типу, а для .exe, .lnk тощо — власна, щойно завантажиться у фоні.</summary>
    public ImageSource? Icon
    {
        get
        {
            var common = ShellIcons.Get(Entry.Name, Entry.IsDirectory);
            if (Entry.IsDirectory || (Entry.Left ?? Entry.Right) is not { } file || !ShellIcons.IsPerFile(Path.GetExtension(file.Name))) return common;
            ownIcon ??= new OwnIcon((LeftPath ?? RightPath)!, () => PropertyChanged?.Invoke(this, new(nameof(Icon))), OwnIconLoader.Shared);
            return ownIcon.Image ?? common;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string LeftSize => Size(Entry.Left);
    public string RightSize => Size(Entry.Right);
    public string LeftDate => Date(Entry.Left);
    public string RightDate => Date(Entry.Right);

    /// <summary>Точний шлях файлу з кожного боку — для вікон і оболонки, які префікса <c>\\?\</c> самі не додають.</summary>
    public string? LeftPath => Entry.LeftPath is { } path ? ExactPath.Exact(path) : null;
    public string? RightPath => Entry.RightPath is { } path ? ExactPath.Exact(path) : null;

    public bool IsLink => Entry.IsLink;

    public string StatusMark => Entry.Status == EntryStatus.Different
        ? (Entry.LeftNewer ? "≠ ◀" : Entry.RightNewer ? "≠ ▶" : "≠")
        : EntryStatusInfo.Of(Entry.Status).Mark;

    public string StatusText
    {
        get
        {
            var info = EntryStatusInfo.Of(Entry.Status);
            string text = Entry.IsLink && Entry.Status == EntryStatus.NotCompared ? EntryStatusInfo.LinkText
                : Entry.IsDirectory ? info.DirectoryText : info.Text;
            if (Entry.Status == EntryStatus.Different && !Entry.IsDirectory)
                text += Entry.LeftNewer ? " — лівий новіший" : Entry.RightNewer ? " — правий новіший" : "";
            return text + (Entry.Error != null ? $" ({ExactPath.PlainMessage(Entry.Error)})" : "");
        }
    }

    static string Size(VfsEntry? f) => f == null ? "" : f.IsDirectory ? "<DIR>" : SizeFormat.FormatSize(f.Size);

    /// <summary>Невідомий час показується початком відліку Windows — так його завжди віддавала файлова система.</summary>
    static string Date(VfsEntry? f) => f == null ? ""
        : (f.ModifiedUtc == default ? DateTime.FromFileTimeUtc(0) : f.ModifiedUtc).ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}

/// <summary>
/// Порівняння каталогів (як у Beyond Compare): дерево з усіх файлів обох боків, статуси, фільтр відмінностей,
/// копіювання вибраного в будь-який бік, відкриття порівняння файлів.
/// </summary>
public partial class FolderCompareWindow : Window
{
    readonly FileSource source;
    readonly TransferPreferences transfer;
    FolderEntry? root;
    readonly Dictionary<string, bool> expanded = new(StringComparer.OrdinalIgnoreCase);
    List<FolderRow> rows = new();
    CancellationTokenSource? scanCts;
    int requests;
    /// <summary>Показане дерево застаріло, нове ще будується: копіювати за ним не можна.</summary>
    bool comparing;
    bool copying;

    public FolderCompareWindow(string left, string right, FileSource source, TransferPreferences transfer)
    {
        this.source = source;
        this.transfer = transfer;
        InitializeComponent();
        UiKit.ApplyWindowTheme(this);
        LeftPath.Text = left;
        RightPath.Text = right;
        LeftPath.KeyDown += PathBox_KeyDown;
        RightPath.KeyDown += PathBox_KeyDown;
        Loaded += async (_, _) => await CompareAsync();
    }

    void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _ = CompareAsync();
    }

    string LeftRoot => ExactPath.NormalizeDir(LeftPath.Text);
    string RightRoot => ExactPath.NormalizeDir(RightPath.Text);

    // =====================================================================
    // Сканування
    // =====================================================================

    async Task CompareAsync()
    {
        int request = ++requests;
        // Попереднє порівняння скасовано ще до перевірки каталогів: інакше його результат з'явився б під новими шляхами,
        // і копіювання взяло б файли, яких ніхто не порівнював.
        scanCts?.Cancel();
        scanCts = null;
        string l, r;
        try
        {
            (l, r) = (LeftRoot, RightRoot);
        }
        catch (Exception ex)
        {
            DropResult("Некоректний шлях: " + ex.Message);
            return;
        }
        StatusText.Text = "Порівняння…";
        comparing = true;
        var missing = !await IsFolderAsync(source, l) ? l : !await IsFolderAsync(source, r) ? r : null;
        if (request != requests) return;   // поки перевіряли, порівняння запустили знову або вікно закрили
        if (missing != null)
        {
            DropResult($"Каталог не існує: {missing}");
            return;
        }

        var cts = scanCts = new CancellationTokenSource();
        Title = $"Порівняння каталогів: {l} ↔ {r}";
        var options = new FolderCompareOptions(ByContent: ByContentBox.IsChecked == true);
        var progressTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        string current = "";
        progressTimer.Tick += (_, _) =>
        {
            // Замінене порівняння може ще чекати на диск, що не відповідає: стан нового воно не показує.
            if (cts == scanCts) StatusText.Text = "Порівняння…  " + current;
        };
        progressTimer.Start();
        try
        {
            var result = await Task.Run(() => FolderComparer.CompareAsync(source, l, source, r, options, new NaturalNameComparer(), p => current = p, cts.Token));
            if (cts != scanCts) return;
            root = result;
            Rebuild();
            UpdateStatus();
            List.Focus();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Помилка вже заміненого порівняння нового не стосується.
            if (cts == scanCts) DropResult("Помилка: " + ExactPath.PlainMessage(ex.Message));
        }
        finally
        {
            progressTimer.Stop();
            if (cts == scanCts) comparing = false;
        }
    }

    /// <summary>Порівняння не вдалося: попередній результат уже не відповідає шляхам у полях, тож копіювати за ним не можна.</summary>
    void DropResult(string status)
    {
        comparing = false;
        root = null;
        rows = new List<FolderRow>();
        List.ItemsSource = rows;
        StatusText.Text = status;
    }

    /// <summary>
    /// Чи є такий каталог. Як і <see cref="System.IO.Directory.Exists(string)"/>, не розрізняє «немає», «немає доступу» й «це не шлях
    /// цього джерела» (сервер без шари, sftp://): користувач бачить те саме повідомлення.
    /// </summary>
    internal static async Task<bool> IsFolderAsync(FileSource source, string path)
    {
        try
        {
            return await source.StatAsync(path, CancellationToken.None) is { IsDirectory: true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    void UpdateStatus()
    {
        if (root == null) return;
        if (root.Error != null)
        {
            StatusText.Text = "Не вдалося прочитати: " + ExactPath.PlainMessage(root.Error);
            return;
        }
        var (s, d, lo, ro, nc) = FolderComparer.Count(root);
        StatusText.Text = root.Status == EntryStatus.Same
            ? $"Каталоги однакові  ·  {SizeFormat.Count(s, "файл", "файли", "файлів")}"
            : $"однакових {s}  ·  різних {d}  ·  лише зліва {lo}  ·  лише справа {ro}" + (nc > 0 ? $"  ·  не порівнювано (посилань) {nc}" : "") +
              (ByContentBox.IsChecked == true ? "  ·  порівняно за вмістом" : "  ·  порівняно за розміром і датою");
    }

    // =====================================================================
    // Дерево
    // =====================================================================

    bool IsExpanded(FolderEntry e) =>
        expanded.TryGetValue(e.RelativePath, out var v) ? v : e.Status != EntryStatus.Same;   // відмінності розгорнуто одразу

    void Rebuild(FolderEntry? select = null)
    {
        if (root == null) return;
        var keep = select ?? (List.SelectedItem as FolderRow)?.Entry;
        bool onlyDiffs = OnlyDiffsBox.IsChecked == true;
        var list = new List<FolderRow>();
        void Add(FolderEntry e, int depth)
        {
            if (onlyDiffs && e.Status == EntryStatus.Same) return;
            bool open = e.IsDirectory && IsExpanded(e);
            list.Add(new FolderRow { Entry = e, Depth = depth, Expanded = open });
            if (open) foreach (var c in e.Children) Add(c, depth + 1);
        }
        foreach (var c in root.Children) Add(c, 0);
        rows = list;
        List.ItemsSource = rows;
        var again = keep == null ? null : rows.FirstOrDefault(x => ReferenceEquals(x.Entry, keep));
        if (again != null)
        {
            List.SelectedItem = again;
            List.ScrollIntoView(again);
        }
        else if (rows.Count > 0) List.SelectedIndex = 0;
    }

    void Toggle(FolderRow row, bool? open = null)
    {
        if (!row.Entry.IsDirectory || row.Entry.Children.Count == 0) return;
        expanded[row.Entry.RelativePath] = open ?? !row.Expanded;
        Rebuild(row.Entry);
    }

    void SetAll(bool open)
    {
        if (root == null) return;
        void Walk(FolderEntry e)
        {
            foreach (var c in e.Children.Where(c => c.IsDirectory))
            {
                expanded[c.RelativePath] = open;
                Walk(c);
            }
        }
        Walk(root);
        Rebuild();
    }

    void Expander_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FolderRow row)
        {
            Toggle(row);
            e.Handled = true;
        }
    }

    void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) is ListViewItem { DataContext: FolderRow row })
            OpenRow(row);
    }

    void OpenRow(FolderRow row)
    {
        if (row.Entry.IsDirectory) Toggle(row);
        else OpenFiles(row);
    }

    void OpenFiles(FolderRow row)
    {
        if (row is { LeftPath: { } l, RightPath: { } r })
            new TextCompareWindow(l, r) { Owner = this }.Show();
        else StatusText.Text = "Файл є лише з одного боку — порівнювати нема з чим.";
    }

    /// <summary>Запас під вертикальну смугу прокрутки й відступи рамки.</summary>
    const double ListChrome = 30;
    const double MinNameWidth = 240;

    void List_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double others = ((GridView)List.View).Columns.Where(c => c != ColName).Sum(c => c.ActualWidth);
        ColName.Width = Math.Max(MinNameWidth, List.ActualWidth - others - ListChrome);
    }

    // =====================================================================
    // Копіювання
    // =====================================================================

    async Task CopyAsync(bool toRight)
    {
        if (root == null || copying) return;
        if (comparing)
        {
            StatusText.Text = "Дочекайтеся завершення порівняння.";
            return;
        }
        var copy = new CompareCopy(source, root, List.SelectedItems.Cast<FolderRow>().Select(r => r.Entry), toRight);
        var plan = copy.Plan(includeNewer: false);
        if (plan.Groups.Count == 0 && plan.NewerOnTarget.Count == 0)
        {
            StatusText.Text = plan.Skipped.Count > 0 ? $"Нічого копіювати: пропущено {plan.Skipped.Count} (помилки читання, посилання)."
                : toRight ? "Немає вибраних відмінностей, які є зліва." : "Немає вибраних відмінностей, які є справа.";
            return;
        }
        copying = true;
        try
        {
            if (CompareCopyPrompt.Ask(this, toRight, source.Display(copy.From), source.Display(copy.To), plan) is not { } includeNewer) return;
            if (includeNewer) plan = copy.Plan(includeNewer: true);
            if (plan.Groups.Count == 0)
            {
                StatusText.Text = "Нічого не скопійовано: усі вибрані файли новіші з того боку.";
                return;
            }
            var outcome = await new OperationRunner(new ProgressPresenter(this, transfer)).RunAsync("Копіювання", copy.Confirm, (op, ct) => copy.Run(plan, op, ct));
            await CompareAsync();
            StatusText.Text = copy.Summary(plan, outcome) + "  ·  " + StatusText.Text;
        }
        finally
        {
            copying = false;
        }
    }

    // =====================================================================
    // Клавіші й кнопки
    // =====================================================================

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool inText = Keyboard.FocusedElement is TextBox;
        var row = List.SelectedItem as FolderRow;
        HotkeyDispatch.Handle(e, hk => (hk.Key, hk.Modifiers) switch
        {
            (Key.F5, ModifierKeys.None) => () => _ = CompareAsync(),
            (Key.Right, ModifierKeys.Alt) => () => _ = CopyAsync(toRight: true),
            (Key.Left, ModifierKeys.Alt) => () => _ = CopyAsync(toRight: false),
            (Key.Escape, ModifierKeys.None) => Close,
            (Key.Enter, ModifierKeys.None) when !inText && row != null => () => OpenRow(row),
            (Key.Right, ModifierKeys.None) when !inText && row is { Entry.IsDirectory: true, Expanded: false } => () => Toggle(row, true),
            (Key.Left, ModifierKeys.None) when !inText && row is { Entry.IsDirectory: true, Expanded: true } => () => Toggle(row, false),
            _ => (Action?)null,
        });
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        requests++;
        scanCts?.Cancel();
    }

    async void Compare_Click(object sender, RoutedEventArgs e) => await CompareAsync();
    async void ByContent_Click(object sender, RoutedEventArgs e) => await CompareAsync();
    void OnlyDiffs_Click(object sender, RoutedEventArgs e) => Rebuild();
    async void CopyRight_Click(object sender, RoutedEventArgs e) => await CopyAsync(toRight: true);
    async void CopyLeft_Click(object sender, RoutedEventArgs e) => await CopyAsync(toRight: false);
    void ExpandAll_Click(object sender, RoutedEventArgs e) => SetAll(true);
    void CollapseAll_Click(object sender, RoutedEventArgs e) => SetAll(false);

    void OpenFiles_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is FolderRow row) OpenRow(row);
    }

    async void Swap_Click(object sender, RoutedEventArgs e)
    {
        (LeftPath.Text, RightPath.Text) = (RightPath.Text, LeftPath.Text);
        expanded.Clear();
        await CompareAsync();
    }
}
