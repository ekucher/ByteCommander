using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ByteCommander.Core.Search;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Dialogs;

public sealed class SearchHit
{
    public required string Name { get; init; }
    public required string Folder { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public string SizeText { get; init; } = "";
    public string DateText { get; init; } = "";
}

/// <summary>Пошук файлів (Alt+F7): маски імен, текст усередині файлів, рекурсивно, у фоні.</summary>
public sealed class SearchWindow : Window
{
    /// <summary>Типова межа вмісту файлу на сервері, МБ: кожен перевірений файл завантажується.</summary>
    const int ServerLimitMb = 16, MaxServerLimitMb = 1024;

    readonly Action<string> goToFile;
    readonly Action<string, ViewerMode> openFromServer;
    readonly TextBox where = new(), mask = new() { Text = "*" }, needle = new(), limit = new() { Text = ServerLimitMb.ToString(), Width = 60, HorizontalAlignment = HorizontalAlignment.Left };
    readonly CheckBox subdirs = new() { Content = "У підкаталогах", IsChecked = true, Margin = new Thickness(0, 0, 18, 0) };
    readonly Button go;
    readonly ListView results = new() { Margin = new Thickness(0, 12, 0, 0) };
    readonly TextBlock status = new() { Margin = new Thickness(2, 8, 0, 0) };
    readonly ObservableCollection<SearchHit> hits = new();
    readonly ResultFeed<SearchHit> pending = new();
    readonly DispatcherTimer flush;
    readonly Stopwatch sw = new();
    readonly SearchEngine engine = new(TextEncodings.LegacyCyrillic);
    readonly FileSources files;
    CancellationTokenSource? cts;
    int scanned, skipped;
    long downloaded;
    volatile string folder = "";

    /// <param name="owner">Головне вікно; до нього прив’язується власник і активація після переходу.</param>
    /// <param name="files">Джерела, у яких шукати.</param>
    /// <param name="goToFile">Перехід панелі до знайденого файла (надається власником).</param>
    /// <param name="openFromServer">Перегляд чи редагування файлу сервера за його адресою.</param>
    public SearchWindow(Window owner, FileSources files, string startDir, Action<string> goToFile, Action<string, ViewerMode> openFromServer)
    {
        this.openFromServer = openFromServer;
        this.files = files;
        this.goToFile = goToFile;
        Owner = owner;
        Title = "Пошук файлів";
        Width = 960;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UiKit.ApplyWindowTheme(this);
        UseLayoutRounding = true;
        where.Text = startDir;
        status.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);

        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TextBlock Row(int r, string label, FrameworkElement input, string? hint = null)
        {
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };
            Grid.SetRow(l, r);
            Grid.SetRow(input, r);
            Grid.SetColumn(input, 1);
            input.Margin = new Thickness(0, 4, 0, 4);
            if (hint != null) input.ToolTip = hint;
            form.Children.Add(l);
            form.Children.Add(input);
            return l;
        }
        Row(0, "Де шукати:", where);
        Row(1, "Ім’я / маска:", mask, "Наприклад: *.cs; *.xaml  або просто частина імені");
        Row(2, "Містить текст:", needle, "Необов’язково. Без урахування регістру; UTF-8, UTF-16, а також Windows-1251 / CP866");
        var limitLabel = Row(3, "Не більше, МБ:", limit, "Більші файли на сервері не завантажуються й за вмістом не перевіряються");
        void ShowLimit() => limitLabel.Visibility = limit.Visibility =
            VfsPath.IsRemote(Typed) && needle.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        where.TextChanged += (_, _) => ShowLimit();
        needle.TextChanged += (_, _) => ShowLimit();
        ShowLimit();

        go = new Button { Content = "Знайти", MinWidth = 120, IsDefault = true, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        go.Click += (_, _) => StartOrStop();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(subdirs);
        actions.Children.Add(go);

        var gv = new GridView();
        gv.Columns.Add(new GridViewColumn { Header = "Ім’я", Width = 260, DisplayMemberBinding = new Binding(nameof(SearchHit.Name)) });
        gv.Columns.Add(new GridViewColumn { Header = "Каталог", Width = 400, DisplayMemberBinding = new Binding(nameof(SearchHit.Folder)) });
        gv.Columns.Add(new GridViewColumn { Header = "Розмір", Width = 90, DisplayMemberBinding = new Binding(nameof(SearchHit.SizeText)) });
        gv.Columns.Add(new GridViewColumn { Header = "Змінено", Width = 130, DisplayMemberBinding = new Binding(nameof(SearchHit.DateText)) });
        results.View = gv;
        results.ItemsSource = hits;
        results.MouseDoubleClick += (_, _) => GoToSelected();
        results.KeyDown += Results_KeyDown;

        var resultsHost = new Border
        {
            Child = results,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(2),
        };
        resultsHost.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.LineBrush);
        resultsHost.SetResourceReference(Border.BackgroundProperty, ThemeKeys.PanelBrush);
        results.Margin = new Thickness(0);

        var root = new DockPanel { Margin = new Thickness(16) };
        var top = new StackPanel();
        top.Children.Add(form);
        top.Children.Add(actions);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(status);
        root.Children.Add(resultsHost);
        Content = root;

        status.Text = "Enter — шукати · у результатах: Enter — перейти до файлу, F3 — перегляд, F4 — редагування";

        flush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        flush.Tick += (_, _) => Flush();
        Closing += (_, _) => cts?.Cancel();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { if (cts != null) cts.Cancel(); else Close(); e.Handled = true; } };
        Loaded += (_, _) =>
        {
            mask.Focus();
            mask.SelectAll();
        };
    }

    void Results_KeyDown(object sender, KeyEventArgs e)
    {
        if (results.SelectedItem is not SearchHit h) return;
        switch (e.Key)
        {
            case Key.Enter:
                GoToSelected();
                e.Handled = true;
                break;
            case Key.F3 when !h.IsDirectory:
                Open(h, ViewerMode.View);
                e.Handled = true;
                break;
            case Key.F4 when !h.IsDirectory:
                Open(h, ViewerMode.Edit);
                e.Handled = true;
                break;
        }
    }

    void Open(SearchHit hit, ViewerMode mode)
    {
        if (VfsPath.IsRemote(hit.FullPath)) openFromServer(hit.FullPath, mode);
        else new ViewerWindow(hit.FullPath, mode) { Owner = this }.Show();
    }

    void GoToSelected()
    {
        if (results.SelectedItem is not SearchHit h) return;
        goToFile(h.FullPath);
        Owner?.Activate();
    }

    async void StartOrStop()
    {
        if (cts != null)
        {
            cts.Cancel();
            return;
        }
        var typed = Typed;
        VfsPath? server = null;
        long maxBytes = SearchEngine.DefaultMaxContentBytes;
        if (VfsPath.IsRemote(typed) && !TryReadServer(typed, out server, out maxBytes)) return;
        var masks = NameMask.SplitMasks(mask.Text);
        var text = needle.Text;
        bool recurse = subdirs.IsChecked == true;

        cts = new CancellationTokenSource();
        var token = cts.Token;
        go.Content = "Зупинити"; // диск чи мережа може відповідати довго, тож і перевірку каталогу можна зупинити
        // Каталог сервера окремо не перевіряється: про відсутній чи закритий скаже перше ж читання.
        var root = server?.Path ?? await FindRootAsync(typed, token);
        if (root == null || token.IsCancellationRequested)
        {
            bool stopped = token.IsCancellationRequested;
            Finish();
            if (stopped) status.Text = "Зупинено.";
            else Prompts.Error(this, $"Каталог «{ExactPath.Plain(typed)}» не існує.");
            return;
        }

        hits.Clear();
        pending.Clear();
        (scanned, skipped, downloaded, folder) = (0, 0, 0, "");
        sw.Restart();
        flush.Start();

        string outcome;
        bool failed = false;
        try
        {
            await using var source = server == null ? files.Local : files.Server(server, maxBytes);
            await Task.Run(() => Worker(source, new SearchQuery(root, masks, text, recurse, maxBytes), token), token);
            outcome = "Готово. ";
        }
        catch (OperationCanceledException) when (server != null) { outcome = "Вхід на сервер скасовано. "; }
        catch (ConnectionLostException ex) { failed = true; outcome = ex.Message + (scanned > 0 ? " Результат неповний. " : " "); }
        catch (OperationCanceledException) { outcome = "Помилка: система перервала читання. "; }
        catch (Exception ex) { failed = true; outcome = "Помилка: " + ExactPath.PlainMessage(ex.Message).TrimEnd('.') + ". "; }
        sw.Stop();
        flush.Stop();
        // Рушій знаходить швидше, ніж список приймає: решту дописати порціями, не зупиняючи вікна.
        await ResultFeed<SearchHit>.DrainAsync(Flush, async () => await Dispatcher.Yield(DispatcherPriority.Background), token);
        if (token.IsCancellationRequested && !failed) outcome = "Зупинено. ";
        Finish();
        status.Text = outcome + StatusLine();
        if (hits.Count > 0 && results.SelectedIndex < 0) results.SelectedIndex = 0;
    }

    void Finish()
    {
        cts?.Dispose();
        cts = null;
        go.Content = "Знайти";
    }

    string Typed => where.Text.Trim().Trim('"');

    /// <returns>false — адреса чи межа розміру некоректна; про це вже повідомлено.</returns>
    bool TryReadServer(string typed, out VfsPath? server, out long maxBytes)
    {
        (server, maxBytes) = (null, 0);
        int mb = 1;   // без шуканого тексту вміст не читається, а поле межі приховане
        if (needle.Text.Length > 0 && (!int.TryParse(limit.Text, out mb) || mb is < 1 or > MaxServerLimitMb))
        {
            Prompts.Error(this, $"Найбільший розмір файлу — від 1 до {MaxServerLimitMb} МБ.");
            return false;
        }
        maxBytes = mb * 1024L * 1024;
        try
        {
            server = VfsPath.Parse(typed);
            return true;
        }
        catch (FormatException ex)
        {
            Prompts.Error(this, ex.Message);
            return false;
        }
    }

    /// <summary>Повний шлях каталогу, у якому шукати, або null, якщо такого немає чи його не прочитати.</summary>
    async Task<string?> FindRootAsync(string typed, CancellationToken ct)
    {
        try
        {
            var root = FullRoot(typed);
            return await files.Local.StatAsync(root, ct) is { IsDirectory: true } ? root : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Набране може бути відносним, з «..», «/» чи зайвим «\» у кінці; джерелу потрібен повний шлях.</summary>
    internal static string FullRoot(string typed) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(typed));

    string StatusLine() =>
        $"Знайдено: {hits.Count:N0}  ·  переглянуто: {scanned:N0}"
        + (Volatile.Read(ref skipped) is > 0 and var n ? $"  ·  пропущено: {n:N0}" : "")
        + (Interlocked.Read(ref downloaded) is > 0 and var bytes ? $"  ·  завантажено: {SizeFormat.FormatSize(bytes)}" : "")
        + $"  ·  {sw.Elapsed.TotalSeconds:0.0} с";

    /// <returns>true — показано ще не все знайдене.</returns>
    bool Flush()
    {
        bool more = pending.MoveTo(hits);
        if (cts != null) status.Text = "Пошук…  " + StatusLine() + (folder.Length > 0 ? "  ·  " + folder : "");
        return more;
    }

    async Task Worker(FileSource source, SearchQuery query, CancellationToken ct)
    {
        string? last = null;
        void Progress(SearchProgress p)
        {
            Volatile.Write(ref scanned, p.Scanned);
            Interlocked.Exchange(ref downloaded, p.Downloaded);
            if (!ReferenceEquals(last, p.Folder)) folder = source.Display(last = p.Folder);
        }
        await foreach (var h in engine.SearchAsync(source, query, Progress, _ => Interlocked.Increment(ref skipped), ct).ConfigureAwait(false))
        {
            pending.Enqueue(new SearchHit
            {
                Name = h.Name,
                Folder = source.Display(h.Folder),
                FullPath = source.IsRemote ? source.Display(h.FullPath) : ExactPath.Exact(h.FullPath),
                IsDirectory = h.IsDirectory,
                SizeText = h.IsDirectory ? "<DIR>" : SizeFormat.FormatSize(h.Size),
                DateText = h.Modified.ToString("dd.MM.yyyy HH:mm"),
            });
        }
    }
}
