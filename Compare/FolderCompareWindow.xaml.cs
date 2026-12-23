using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Compare;

/// <summary>
/// Порівняння каталогів (як у Beyond Compare): дерево з усіх файлів обох боків, статуси, фільтр відмінностей,
/// копіювання вибраного в будь-який бік, відкриття порівняння файлів.
/// </summary>
public partial class FolderCompareWindow : Window
{
    readonly FileSources files;
    readonly TransferPreferences transfer;
    FolderEntry? root;
    readonly Dictionary<string, bool> expanded = new(StringComparer.Ordinal);   // на сервері «a» і «A» — різні каталоги
    List<FolderRow> rows = new();
    CancellationTokenSource? scanCts;
    int requests;
    /// <summary>Показане дерево застаріло, нове ще будується: копіювати за ним не можна.</summary>
    bool comparing;
    bool copying;
    /// <summary>Каталоги показаного дерева і час, коли його побудовано.</summary>
    CompareSide? comparedLeft, comparedRight;
    DateTime comparedAt;

    public FolderCompareWindow(string left, string right, FileSources files, TransferPreferences transfer)
    {
        this.files = files;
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

    // =====================================================================
    // Порівняння
    // =====================================================================

    async Task CompareAsync()
    {
        int request = ++requests;
        // Попереднє порівняння скасовано ще до перевірки каталогів: інакше його результат з'явився б під новими шляхами,
        // і копіювання взяло б файли, яких ніхто не порівнював.
        scanCts?.Cancel();
        scanCts = null;
        CompareSide l, r;
        try
        {
            (l, r) = (CompareSide.Parse(LeftPath.Text), CompareSide.Parse(RightPath.Text));
        }
        catch (Exception ex)
        {
            DropResult("Некоректний шлях: " + ex.Message);
            return;
        }
        ByContentBox.IsEnabled = l.Server == null && r.Server == null;
        if (l.Server != null && r.Server != null)
        {
            DropResult("Два сервери порівняти не можна: один із каталогів має бути на цьому комп’ютері.");
            return;
        }
        SetComparing(true);
        StatusText.Text = "Порівняння…";
        // Каталог сервера окремо не перевіряється: про відсутній чи закритий скаже перше ж читання.
        var missing = !await ExistsAsync(l) ? l : !await ExistsAsync(r) ? r : null;
        if (request != requests) return;   // поки перевіряли, порівняння запустили знову, зупинили або вікно закрили
        if (missing != null)
        {
            DropResult($"Каталог не існує: {missing.Path}");
            return;
        }

        var cts = scanCts = new CancellationTokenSource();
        Title = $"Порівняння каталогів: {l.Text} ↔ {r.Text}";
        var options = new FolderCompareOptions(ByContent: ByContentBox is { IsEnabled: true, IsChecked: true });
        var progressTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        FolderCompareProgress? current = null;
        object sync = new();
        progressTimer.Tick += (_, _) =>
        {
            // Замінене порівняння може ще чекати на диск, що не відповідає: стан нового воно не показує.
            if (cts != scanCts) return;
            lock (sync)
                if (current is { } p) StatusText.Text = $"Порівняння…  {p.Folder}  ·  порівняно: {p.Compared:N0}";
        };
        progressTimer.Start();
        try
        {
            var result = await Task.Run(async () =>
            {
                await using var left = Open(l);
                await using var right = Open(r);
                return await FolderComparer.CompareAsync(left, l.Path, right, r.Path, options, new NaturalNameComparer(),
                    p => { lock (sync) current = p; }, cts.Token);
            });
            if (cts != scanCts) return;
            (root, comparedLeft, comparedRight, comparedAt) = (result, l, r, DateTime.Now);
            CopyRight.IsEnabled = CopyLeft.IsEnabled = !WithServer;
            Rebuild();
            UpdateStatus();
            List.Focus();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Про зупинку вже сказано, а замінене порівняння нового не стосується.
        }
        catch (OperationCanceledException)
        {
            DropResult("Вхід на сервер скасовано.");
        }
        catch (ConnectionLostException ex)
        {
            if (cts == scanCts) DropResult(ex.Message + (current is { Compared: > 0 } ? " Порівняння неповне." : "") + " F5 — порівняти знову.");
        }
        catch (Exception ex)
        {
            if (cts == scanCts) DropResult("Помилка: " + ExactPath.PlainMessage(ex.Message));
        }
        finally
        {
            progressTimer.Stop();
            if (cts == scanCts)
            {
                scanCts = null;
                SetComparing(false);
            }
        }
    }

    /// <summary>Вміст файлів сервера порівняння не читає, тож межа розміру нульова.</summary>
    FileSource Open(CompareSide side) => side.Server == null ? files.Local : files.Server(side.Server, maxFileSize: 0);

    async Task<bool> ExistsAsync(CompareSide side) => side.Server != null || await IsFolderAsync(files.Local, side.Path);

    void SetComparing(bool on)
    {
        comparing = on;
        StopButton.IsEnabled = on;
    }

    void Stop()
    {
        requests++;
        scanCts?.Cancel();
        scanCts = null;
        SetComparing(false);
        // Недочитане дерево не показується. Попереднє лишається, тільки якщо воно про ті самі каталоги.
        if (root != null && IsShown(LeftPath.Text, comparedLeft) && IsShown(RightPath.Text, comparedRight))
            StatusText.Text = $"Порівняння зупинено. Показано результат від {comparedAt:HH:mm:ss}.";
        else DropResult("Порівняння зупинено.");
    }

    static bool IsShown(string text, CompareSide? side)
    {
        try { return side != null && CompareSide.Parse(text).Text == side.Text; }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or NotSupportedException) { return false; }
    }

    bool WithServer => comparedLeft?.Server != null || comparedRight?.Server != null;

    /// <summary>Порівняння не вдалося: попередній результат уже не відповідає шляхам у полях, тож копіювати за ним не можна.</summary>
    void DropResult(string status)
    {
        SetComparing(false);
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
        if (root != null) StatusText.Text = CompareSummary.Of(root, ByContentBox is { IsEnabled: true, IsChecked: true });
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
            list.Add(new FolderRow { Entry = e, Depth = depth, Expanded = open, LeftOnServer = comparedLeft?.Server != null, RightOnServer = comparedRight?.Server != null });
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
        else if (row.Entry is { Left: not null, Right: not null }) StatusText.Text = "Один із файлів на сервері: щоб порівняти вміст, спершу скопіюйте його (F5 у панелі).";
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
        if (WithServer)
        {
            StatusText.Text = "Копіювати між сервером і цим комп’ютером з порівняння поки не можна: скористайтеся панелями.";
            return;
        }
        var copy = new CompareCopy(files.Local, root, List.SelectedItems.Cast<FolderRow>().Select(r => r.Entry), toRight);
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
            if (CompareCopyPrompt.Ask(this, toRight, files.Local.Display(copy.From), files.Local.Display(copy.To), plan) is not { } includeNewer) return;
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
            (Key.Escape, ModifierKeys.None) => comparing ? Stop : Close,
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

    void Stop_Click(object sender, RoutedEventArgs e) => Stop();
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
