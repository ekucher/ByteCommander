using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ByteCommander.Services;
using ByteCommander.Viewer;

namespace ByteCommander.Dialogs;

/// <summary>
/// Переглядач (F3, лише читання), редактор (F4) чи переглядач, що завжди відкриває файл у hex
/// (незалежно від розширення й розміру — напр. для порівняння двійкових файлів).
/// </summary>
public enum ViewerMode { View, Edit, Hex }

/// <summary>
/// Переглядач (F3) і простий редактор (F4).
/// Невеликі текстові файли — у звичайному TextBox (виділення, копіювання, редагування);
/// великі файли й hex — у віртуальному <see cref="LargeFileView"/>, який читає з диска лише видиме.
/// </summary>
public sealed class ViewerWindow : Window
{
    /// <summary>Що зараз показано: текстове поле, віртуальний перегляд чи зображення.</summary>
    enum Display { Text, Large, Image }

    readonly ViewerDocument doc;
    readonly bool edit;
    readonly TextBox text;
    readonly LargeFileView large = new();
    readonly TextBlock info = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Grid content = new();
    readonly TextBox findBox = new() { Width = 320 };
    readonly Border findBar;
    readonly Button encButton, wrapButton, hexButton, saveButton, followButton;
    bool hex, hexDecided, loading;
    Display display;
    CancellationTokenSource? findCts;
    string baseInfo = "";
    /// <summary>Під час стеження файл за шляхом зник (видалили; при ротації новий може з’явитися).</summary>
    bool fileMissing;
    /// <summary><see cref="HighlightOffset"/> уже показано (не повторювати при перевідкритті / F4).</summary>
    bool offsetShown;
    const string FollowHint = "  ·  Ctrl+End — стежити за змінами";

    /// <summary>
    /// Байт, який показати й підсвітити в hex одразу після відкриття (напр. перша відмінність при порівнянні).
    /// Зміщення за кінцем файлу (файл коротший) — прокрутка в кінець без підсвічування.
    /// </summary>
    public long? HighlightOffset { get; init; }

    public ViewerWindow(string path, ViewerMode mode)
    {
        edit = mode == ViewerMode.Edit;
        doc = new ViewerDocument(path, edit);
        if (mode == ViewerMode.Hex) hex = hexDecided = true;
        Width = 1040;
        Height = 740;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UiKit.ApplyWindowTheme(this);
        UseLayoutRounding = true;

        text = new TextBox
        {
            FontFamily = UiKit.Resource<FontFamily>(StyleKeys.MonoFont),
            FontSize = 13,
            AcceptsReturn = true,
            AcceptsTab = true,
            IsReadOnly = !edit,
            IsUndoEnabled = edit,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 6, 4, 4),
            IsInactiveSelectionHighlightEnabled = true,
        };
        text.TextChanged += (_, _) =>
        {
            if (!loading && doc.MarkEdited()) UpdateTitle();
        };
        large.StatusChanged += UpdateLargeInfo;
        large.FollowChanged += UpdateLargeInfo;
        // Ротація логу (обрізали, підмінили новим) — відкриваємо заново, стеження лишається.
        // Файл видалили — показуємо це й чекаємо: при ротації новий файл з’явиться за тим самим шляхом.
        large.SourceLost += change =>
        {
            if (display != Display.Large) return;
            if (change == SourceChange.Reset) Load();
            else if (!fileMissing)
            {
                fileMissing = true;
                UpdateLargeInfo();
            }
        };

        // Панель інструментів
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 8, 8, 6) };
        encButton = ToolButton("", "Кодування");
        encButton.Click += (_, _) => ShowEncodingMenu();
        wrapButton = ToolButton("", "Перенос рядків");
        wrapButton.Click += (_, _) => ToggleWrap();
        hexButton = ToolButton("", "Hex (F4)");
        hexButton.Click += (_, _) => ToggleHex();
        followButton = ToolButton("\uE8B1", "Стежити (Ctrl+End)");
        followButton.Click += (_, _) => ToggleFollow();
        var findButton = ToolButton("", "Пошук (Ctrl+F)");
        findButton.Click += (_, _) => ShowFind();
        saveButton = ToolButton("", "Зберегти (Ctrl+S)");
        saveButton.Click += (_, _) => Save();
        if (edit) bar.Children.Add(saveButton);
        bar.Children.Add(encButton);
        bar.Children.Add(wrapButton);
        if (!edit) bar.Children.Add(hexButton);
        if (!edit) bar.Children.Add(followButton);
        bar.Children.Add(findButton);

        // Рядок пошуку
        var findPanel = new StackPanel { Orientation = Orientation.Horizontal };
        findPanel.Children.Add(new TextBlock { Text = "Знайти:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        findPanel.Children.Add(findBox);
        var findHint = new TextBlock
        {
            Text = "Enter / F3 — далі, Esc — закрити (у hex: текст або байти, напр. «4D 5A»)",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        findHint.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
        findPanel.Children.Add(findHint);
        findBar = new Border { Padding = new Thickness(10, 6, 10, 0), Child = findPanel, Visibility = Visibility.Collapsed };
        findBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                FindNext();
                e.Handled = true;
            }
        };
        findBox.TextChanged += (_, _) =>
        {
            findBox.ClearValue(BorderBrushProperty);
            if (display == Display.Large) large.ClearMatch();
        };

        info.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
        var status = new Border { Padding = new Thickness(12, 5, 12, 7), Child = info };

        var host = new Border
        {
            Margin = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = content,
        };
        host.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.LineBrush);
        host.SetResourceReference(Border.BackgroundProperty, ThemeKeys.InputBrush);

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        DockPanel.SetDock(findBar, Dock.Bottom);
        dock.Children.Add(bar);
        dock.Children.Add(status);
        dock.Children.Add(findBar);
        dock.Children.Add(host);
        Content = dock;

        PreviewKeyDown += OnKey;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            findCts?.Cancel();
            large.SetSource(null);
        };
        Loaded += (_, _) => Load();
        UpdateTitle();
    }

    static Button ToolButton(string glyph, string label)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(UiKit.Glyph(glyph, 13));
        sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(7, 0, 0, 0) });
        return new Button { Content = sp, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 0), Focusable = false };
    }

    void UpdateTitle() =>
        Title = (doc.Dirty ? "● " : "") + Path.GetFileName(doc.Path) + (edit ? " — редактор" : " — перегляд") + "  ·  " + Path.GetDirectoryName(doc.Path);

    // ------------------------------------------------------------------ завантаження

    void Load()
    {
        try
        {
            if (!edit && !hex && ViewerDocument.IsImage(doc.Path) && TryShowImage()) return;

            var probe = doc.Probe();
            if (probe.TooLargeForEditor)
            {
                Prompts.Error(this, $"Файл завеликий для вбудованого редактора (понад {SizeFormat.FormatSize(ViewerDocument.MaxTextBoxBytes)}). Відкрийте його на перегляд (F3).");
                Close();
                return;
            }

            if (!edit && !hexDecided)
            {
                hex = probe.LooksBinary;
                hexDecided = true;
            }

            // Поки ввімкнене стеження, файл лишається у віртуальному режимі (переживає ротацію, F4, кодування).
            if (!edit && (hex || large.Follow || probe.Length > ViewerDocument.MaxTextBoxBytes)) ShowLarge();
            else ShowSmallText(probe.Length);
        }
        catch (Exception ex)
        {
            loading = false;
            info.Text = "Помилка: " + ex.Message;
        }
        hexButton.Visibility = edit || display == Display.Image ? Visibility.Collapsed : Visibility.Visible;
        followButton.Visibility = hexButton.Visibility;
        encButton.Visibility = display == Display.Image || hex ? Visibility.Collapsed : Visibility.Visible;
        wrapButton.Visibility = display == Display.Text ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowSmallText(long length)
    {
        SetContent(Display.Text, text);
        var decoded = doc.LoadText();
        loading = true;
        text.Text = decoded;
        loading = false;
        text.CaretIndex = 0;
        text.ScrollToHome();
        info.Text = $"{SizeFormat.FormatSize(length)}  ·  {TextEncodings.NameOf(doc.Encoding)}  ·  {Rows(TextEncodings.CountLines(text.Text))}"
                    + (edit ? "" : FollowHint)
                    + (doc.Lossy ? "  ·  ⚠ не всі байти прочитано — перевірте кодування" : "");
        text.Focus();
    }

    void ShowLarge()
    {
        fileMissing = false;
        SetContent(Display.Large, large);
        baseInfo = !hex ? TextEncodings.NameOf(doc.DetectFromContent())
            : HighlightOffset is long off ? $"HEX  ·  перша відмінність — байт {off:N0} (0x{off:X})"
            : "HEX";
        large.SetSource(hex ? new HexRowSource(doc.Path) : new TextRowSource(doc.Path, doc.Encoding));
        large.Focus();
        if (hex && HighlightOffset is long at && !offsetShown)
        {
            offsetShown = true;
            // Після розмітки: прокрутка залежить від висоти видимої області.
            Dispatcher.InvokeAsync(() => ShowOffset(at), System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>Показати байт <paramref name="at"/> у hex і підсвітити його (за кінцем файлу — просто кінець).</summary>
    void ShowOffset(long at)
    {
        if (display != Display.Large || large.Source is not HexRowSource src) return;
        long row = at / HexRowSource.BytesPerRow;
        if (at < src.Length) large.ShowMatch(new TextMatch(row, (int)(at % HexRowSource.BytesPerRow), 1));
        else large.ScrollTo(Math.Max(0, row - 3));
    }

    static string Rows(long n) => $"{n:N0} {SizeFormat.Plural(n, "рядок", "рядки", "рядків")}";

    void UpdateLargeInfo()
    {
        if (display != Display.Large || large.Source is not { } src) return;
        info.Text = $"{SizeFormat.FormatSize(src.Length)}  ·  {baseInfo}  ·  {Rows(src.RowCount)}"
                    + (src.IsComplete ? "" : "  ·  індексація…")
                    + (large.Follow ? "  ·  ● стеження за кінцем файлу (↑ / PgUp — зупинити)" : FollowHint)
                    + (fileMissing ? "  ·  ⚠ файл видалено — чекаю, поки з’явиться знову" : "");
    }

    void SetContent(Display m, UIElement element)
    {
        // Новий вміст (hex / кодування / інший файл) — незавершений пошук по старому вже не актуальний.
        findCts?.Cancel();
        if (display == Display.Large && m != Display.Large) large.SetSource(null);
        display = m;
        if (content.Children.Count == 1 && content.Children[0] == element) return;
        content.Children.Clear();
        content.Children.Add(element);
    }

    bool TryShowImage()
    {
        if (ImageFiles.Load(doc.Path) is not { } loaded) return false;
        var img = new Image { Source = loaded.Bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(8) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        SetContent(Display.Image, img);
        info.Text = $"{loaded.Bitmap.PixelWidth} × {loaded.Bitmap.PixelHeight} px  ·  {SizeFormat.FormatSize(loaded.Length)}  ·  ← → — попереднє / наступне зображення";
        UpdateTitle();
        return true;
    }

    void NextImage(int dir)
    {
        if (ImageFiles.Neighbor(doc.Path, dir) is not { } next) return;
        doc.Path = next;
        if (!TryShowImage()) info.Text = "Не вдалося відкрити " + Path.GetFileName(doc.Path);
    }

    // ------------------------------------------------------------------ дії

    void ShowEncodingMenu()
    {
        var m = new ContextMenu();
        foreach (var choice in TextEncodings.Choices)
        {
            m.Items.Add(UiKit.MakeMenuItem(TextEncodings.NameOf(doc.Encoding) == choice.Name ? "\uE73E" : "", choice.Name, null, () =>
            {
                if (doc.ChooseEncoding(choice.Create())) Load();
            }));
        }
        m.PlacementTarget = encButton;
        m.Placement = PlacementMode.Bottom;
        m.IsOpen = true;
    }

    void ToggleWrap() => text.TextWrapping = text.TextWrapping == TextWrapping.NoWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

    /// <summary>Кінець файлу й стеження за змінами (як Ctrl+End у Far). Малий файл для цього переходить у віртуальний режим.</summary>
    void StartFollow()
    {
        if (edit || display == Display.Image) return;
        if (display != Display.Large)
        {
            large.Follow = true;   // спершу — щоб Load вибрав віртуальний режим
            Load();
        }
        large.Follow = true;
        large.Focus();
    }

    void ToggleFollow()
    {
        if (display == Display.Large && large.Follow) large.Follow = false;
        else StartFollow();
    }

    void ToggleHex()
    {
        if (edit || display == Display.Image) return;
        hex = !hex;
        hexDecided = true;
        Load();
    }

    void ShowFind()
    {
        findBar.Visibility = Visibility.Visible;
        if (display == Display.Text && text.SelectionLength > 0 && text.SelectionLength < 200) findBox.Text = text.SelectedText;
        findBox.Focus();
        findBox.SelectAll();
    }

    void FindNext()
    {
        var q = findBox.Text;
        if (q.Length == 0) return;
        if (display == Display.Large) _ = FindNextLarge(q);
        else if (display == Display.Text) FindNextText(q);
    }

    void FindNextText(string q)
    {
        var t = text.Text;
        int start = Math.Min(text.SelectionStart + (text.SelectionLength > 0 ? 1 : 0), t.Length);
        int idx = t.IndexOf(q, start, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) idx = t.IndexOf(q, 0, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            findBox.SetResourceReference(BorderBrushProperty, ThemeKeys.DangerBrush);
            return;
        }
        findBox.ClearValue(BorderBrushProperty);
        text.Select(idx, q.Length);
        text.ScrollToLine(Math.Max(0, text.GetLineIndexFromCharacterIndex(idx) - 3));
        var r = text.GetRectFromCharacterIndex(idx);
        if (!r.IsEmpty && (r.Left < 0 || r.Left > text.ViewportWidth - 40))
            text.ScrollToHorizontalOffset(Math.Max(0, text.HorizontalOffset + r.Left - 80));
    }

    async Task FindNextLarge(string q)
    {
        if (large.Source is not { } src) return;
        findCts?.Cancel();
        var cts = findCts = new CancellationTokenSource();
        var (row, col) = large.Match is { } m ? (m.Row, m.Column + 1) : (large.TopRow, 0);
        void Progress(double p) => Dispatcher.InvokeAsync(() => { if (findCts == cts) info.Text = $"Пошук «{q}»…  {p:P0}  ·  Esc — зупинити"; });
        try
        {
            var found = await Task.Run(() => src.Find(q, row, col, cts.Token, Progress));
            bool wrapped = false;
            if (found == null && (row > 0 || col > 0))
            {
                found = await Task.Run(() => src.Find(q, 0, 0, cts.Token, Progress));
                wrapped = true;
            }
            if (cts.IsCancellationRequested || large.Source != src) return;
            UpdateLargeInfo();
            if (found is { } f)
            {
                // Пошук іде по файлу незалежно від індексу; прокрутка ж обмежена вже проіндексованими рядками.
                while (large.Source == src && !src.IsComplete && src.RowCount <= f.Row + 1)
                {
                    info.Text = $"Знайдено в рядку {f.Row + 1:N0} — чекаю індексацію ({src.RowCount:N0})…  ·  Esc — зупинити";
                    await Task.Delay(100, cts.Token);
                }
                if (large.Source != src) return;
                findBox.ClearValue(BorderBrushProperty);
                large.ShowMatch(f);
                if (wrapped) info.Text += "  ·  пошук продовжено з початку";
            }
            else
            {
                findBox.SetResourceReference(BorderBrushProperty, ThemeKeys.DangerBrush);
                info.Text += $"  ·  «{q}» не знайдено";
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Скасовано або джерело закрили посеред пошуку (ротація логу, F4, інше кодування).
            UpdateLargeInfo();
        }
        finally
        {
            if (findCts == cts) findCts = null;
        }
    }

    bool Save()
    {
        if (!edit) return true;
        var outcome = TextSaveDialogs.Run(this, [doc.Pending(text.Text)]);
        if (outcome.Error != null) Prompts.Error(this, "Не вдалося зберегти файл:\n" + outcome.Error);
        if (!outcome.Completed) return false;

        var saved = outcome.Saved[0];
        doc.MarkSaved(saved);
        UpdateTitle();
        info.Text = $"Збережено о {DateTime.Now:HH:mm:ss}  ·  {TextEncodings.NameOf(doc.Encoding)}  ·  {SizeFormat.FormatSize(saved.Size)}";
        return true;
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!doc.Dirty) return;
        int r = Prompts.Ask(this, "Незбережені зміни", $"Зберегти зміни у «{Path.GetFileName(doc.Path)}»?",
            new[] { "Зберегти", "Не зберігати", "Скасувати" }, 0, 2);
        if (r == 2 || (r == 0 && !Save())) e.Cancel = true;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        var m = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Escape:
                if (findCts != null) findCts.Cancel();
                else if (findBar.Visibility == Visibility.Visible)
                {
                    findBar.Visibility = Visibility.Collapsed;
                    if (display == Display.Large) large.Focus(); else text.Focus();
                }
                else Close();
                e.Handled = true;
                break;
            case Key.End when m == ModifierKeys.Control && !edit && display == Display.Text:
                // Як у Far: кінець файлу й стеження за ним. У віртуальному режимі Ctrl+End обробляє сам LargeFileView.
                StartFollow();
                e.Handled = true;
                break;
            case Key.F3 when m == ModifierKeys.None:
                if (findBox.Text.Length > 0 && findBar.Visibility == Visibility.Visible) FindNext();
                else if (!edit) Close();
                e.Handled = true;
                break;
            case Key.F4 when m == ModifierKeys.None && !edit:
                ToggleHex();
                e.Handled = true;
                break;
            case Key.F when m == ModifierKeys.Control:
                ShowFind();
                e.Handled = true;
                break;
            case Key.S when m == ModifierKeys.Control && edit:
            case Key.F2 when m == ModifierKeys.None && edit:
                Save();
                e.Handled = true;
                break;
            case Key.Right or Key.PageDown or Key.Space when display == Display.Image:
                NextImage(1);
                e.Handled = true;
                break;
            case Key.Left or Key.PageUp or Key.Back when display == Display.Image:
                NextImage(-1);
                e.Handled = true;
                break;
        }
    }
}
