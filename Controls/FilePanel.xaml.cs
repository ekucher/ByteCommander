using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>Одна файлова панель: вкладки, хлібні крихти, список, позначення, швидкий пошук, фільтр, drag&amp;drop.</summary>
public partial class FilePanel : UserControl, IPanelNavigationHost, IDisposable
{
    PanelNavigation nav = null!;
    PanelSources? sources;
    public ObservableCollection<PanelTab> Tabs { get; } = new();
    public PanelTab ActiveTab { get; private set; } = new();
    public string CurrentPath => ActiveTab.Location;
    public FileItem? CurrentItem => List.SelectedItem as FileItem;

    public event EventHandler? Activated;
    public event EventHandler? PathChanged;
    /// <summary>Правий клік на порожньому місці / «..» — меню каталогу будує головне вікно зі своїх команд.</summary>
    public event Action<FilePanel>? BackgroundMenuRequested;
    /// <summary>У контекстному меню Провідника вибрано «Перейменувати».</summary>
    public event Action<FilePanel>? RenameRequested;
    /// <summary>(панель, файли, каталог призначення, переміщення?)</summary>
    public event Action<FilePanel, string[], string, bool>? FilesDropped;

    List<FileItem> allItems = new();
    readonly GitColumn git;
    ObservableCollection<FileItem> items = new();
    /// <summary>Показаний перегляд: сортування й фільтр панелі (з прапорцем AsyncNavigation — перегляд моделі активної вкладки).</summary>
    Core.Navigation.PanelView<FileItem> view = new(new NaturalNameComparer());
    readonly Dictionary<SortKey, (GridViewColumn column, string title)> sortColumns;
    readonly DirectoryWatcher watcher = new();
    readonly DispatcherTimer refreshTimer;
    readonly DispatcherTimer quickTimer;
    string quick = "";
    bool isActivePanel;
    Point dragStart;
    FileItem? dragItem;
    /// <summary>Формат даних перетягування з Id панелі-джерела: скидання на ту саму панель не має ефекту.</summary>
    const string DragSourceFormat = "ByteCommander.DragSourcePanel";
    readonly string dragId = Guid.NewGuid().ToString("N");

    public FilePanel()
    {
        InitializeComponent();
        Strip.SetTabs(Tabs);
        Strip.NewTabRequested += StripNewTab;
        Strip.TabClicked += StripTabClicked;
        Strip.TabCloseRequested += t => CloseTab(t);
        Filter.FilterChanged += FilterChanged;
        Filter.CloseRequested += CloseFilter;
        Filter.FocusListRequested += FocusList;
        PathBar.CurrentPath = () => CurrentPath;
        PathBar.NavigateRequested += (path, selectName) => Navigate(path, selectName);
        PathBar.PathTyped += path => nav.NavigateTyped(path);
        PathBar.FocusListRequested += FocusList;
        PathBar.ConnectRequested += () => ConnectRequested?.Invoke(this);
        sortColumns = new()
        {
            [SortKey.Name] = (ColName, "Ім’я"),
            [SortKey.Ext] = (ColExt, "Тип"),
            [SortKey.Size] = (ColSize, "Розмір"),
            [SortKey.Date] = (ColDate, "Змінено"),
        };
        git = new(List, ColGit, PathBar.BranchText, () => CurrentPath, () => List_SizeChanged(List, null!));
        watcher.Changed += () => Dispatcher.InvokeAsync(ScheduleRefresh);
        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        refreshTimer.Tick += (_, _) =>
        {
            refreshTimer.Stop();
            Refresh();
        };
        quickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        quickTimer.Tick += (_, _) => ClearQuickSearch();
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if ((bool)e.NewValue) Activated?.Invoke(this, EventArgs.Empty);
        };
    }

    public bool IsActivePanel
    {
        get => isActivePanel;
        set
        {
            isActivePanel = value;
            Root.SetResourceReference(Border.BorderBrushProperty, value ? ThemeKeys.AccentBrush : ThemeKeys.LineBrush);
        }
    }

    Window? Owner => Window.GetWindow(this);

    // =====================================================================
    // Стан
    // =====================================================================

    public void Init(PanelState state, string fallback, Core.Navigation.PanelOptions panelOptions, FeatureFlags features, PanelSources? sources = null)
    {
        nav = new PanelNavigation(this, panelOptions, features, this.sources = sources);
        view.SetSort((Enum.IsDefined(state.SortBy) ? state.SortBy : SortKey.Name).ToPanel(), state.SortDesc);
        foreach (var p in state.Tabs)
            if (!string.IsNullOrWhiteSpace(p) && (Platform.Windows.UncPath.IsUnc(p) || Core.Vfs.VfsPath.IsRemote(p) || LocalPaths.DirectoryExists(p) || LocalPaths.InArchive(p)))
                Tabs.Add(new PanelTab(p));
        if (Tabs.Count == 0) Tabs.Add(new PanelTab(fallback));
        UpdateHeaders();
        ActivateTab(Tabs[Math.Clamp(state.ActiveTab, 0, Tabs.Count - 1)]);
    }

    public PanelState GetState() => new()
    {
        Tabs = Tabs.Select(t => t.Location).ToList(),
        ActiveTab = Math.Max(0, Tabs.IndexOf(ActiveTab)),
        SortBy = view.SortBy.ToSetting(),
        SortDesc = view.SortDescending,
    };

    // =====================================================================
    // Навігація
    // =====================================================================

    Core.Navigation.PanelView<FileItem> IPanelNavigationHost.View { get => view; set => view = value; }
    bool IPanelNavigationHost.HasFocus => IsKeyboardFocusWithin;
    (string? Name, int Index, bool Focus) IPanelNavigationHost.Cursor => (CurrentItem?.Name, Math.Max(List.SelectedIndex, 0), List.IsKeyboardFocusWithin);
    void IPanelNavigationHost.ShowError(string message) => Prompts.Error(Owner, message);

    /// <summary>Перехід користувача (addHistory) або без запису «назад» (фолбеки). Логіка — у <see cref="PanelNavigation"/>.</summary>
    public bool Navigate(string path, string? selectName = null, bool addHistory = true) => nav.Navigate(path, selectName, addHistory);

    /// <summary>Показати щойно завантажений каталог (спільне для обох шляхів <see cref="PanelNavigation"/>).</summary>
    void IPanelNavigationHost.ShowDirectory(string full, List<FileItem> list, string? selectName, bool focus, bool changed)
    {
        if (changed)
        {
            Filter.Reset();
            view.SetFilter("");
            ClearQuickSearch();
            watcher.Watch(full);
        }

        allItems = list;
        view.SetItems(list);
        Apply(selectName, focus);
        PathBar.Update();
        UpdateStatus();
        PathChanged?.Invoke(this, EventArgs.Empty);
    }

    void Apply(string? selectName, bool focus, int fallbackIndex = 0)
    {
        items = new ObservableCollection<FileItem>(view.Items);
        List.ItemsSource = items;

        int idx = fallbackIndex;
        if (selectName != null && IndexOfName(selectName) is >= 0 and var found) idx = found;
        Select(idx, focus);
    }

    public void Refresh(string? select = null) => nav.Refresh(select);

    /// <summary>
    /// Показати перечитаний поточний каталог: позначки з показаного списку (якщо їх ще не переніс <c>PanelModel</c>)
    /// і пораховані розміри каталогів — зі старого.
    /// </summary>
    void IPanelNavigationHost.ShowRefreshed(List<FileItem> list, string? curName, bool focus, int curIdx, bool carryMarks)
    {
        FileItem.CarryOver(carryMarks ? items : Enumerable.Empty<FileItem>(), allItems, list);
        allItems = list;
        view.SetItems(list);
        Apply(curName, focus, curIdx);
        PathBar.UpdateFree();
        UpdateStatus();
    }

    void ScheduleRefresh()
    {
        if (!refreshTimer.IsEnabled) refreshTimer.Start();
    }

    public void OpenCurrent()
    {
        var it = CurrentItem;
        if (it == null) return;
        if (it.IsParent) GoUp();
        else if (IsBrowsable(it)) Navigate(it.FullPath);
        else if (sources?.Verify?.Invoke(it) == true) return;
        else if (it.IsVirtual) sources?.Open(it);
        else ShellLauncher.ShellOpen(it.FullPath, CurrentPath);
    }

    public void EnterCurrentDir()
    {
        var it = CurrentItem;
        if (it == null) return;
        if (it.IsParent) GoUp();
        else if (IsBrowsable(it)) Navigate(it.FullPath);
    }

    static bool IsBrowsable(FileItem it) => it.IsDirectory || (!it.IsVirtual && Core.Archives.ArchivePath.IsArchiveName(it.Name));

    public void GoUp()
    {
        var share = Platform.Windows.UncPath.SplitShareRoot(CurrentPath);
        var parent = ExactPath.ParentOf(CurrentPath) ?? Platform.Windows.UncPath.ServerRootOf(CurrentPath);
        if (parent == null) return;
        var name = share?.Share ?? ExactPath.Segments(CurrentPath)[^1].Name;
        // Корінь завантаженого з сервера архіву: «..» веде назад на сервер, а не в тимчасовий каталог.
        if (sources?.OriginOf?.Invoke(parent) is { } origin) parent = ExactPath.ParentOf(origin)!;
        Navigate(parent, name);
    }

    public void GoRoot()
    {
        var r = ExactPath.Segments(CurrentPath)[0].Path;
        Navigate(r);
    }

    public void GoBack() => nav.Back();
    public void GoForward() => nav.Forward();

    // =====================================================================
    // Вкладки
    // =====================================================================

    void ActivateTab(PanelTab tab)
    {
        if (Tabs.Contains(ActiveTab)) ActiveTab.SelectedName = CurrentItem?.Name;
        foreach (var t in Tabs) t.IsActive = t == tab;
        ActiveTab = tab;
        nav.OpenTab(tab);
    }

    public void NewTab(string? path = null, bool activate = true)
    {
        var t = new PanelTab(path ?? CurrentPath);
        Tabs.Insert(Tabs.IndexOf(ActiveTab) + 1, t);
        if (activate) ActivateTab(t);
    }

    public void CloseTab(PanelTab? tab = null)
    {
        tab ??= ActiveTab;
        if (Tabs.Count <= 1) return;
        int idx = Tabs.IndexOf(tab);
        Tabs.Remove(tab);
        if (tab == ActiveTab) ActivateTab(Tabs[Math.Min(idx, Tabs.Count - 1)]);
    }

    public void NextTab(int dir)
    {
        if (Tabs.Count < 2) return;
        int i = (Tabs.IndexOf(ActiveTab) + dir + Tabs.Count) % Tabs.Count;
        ActivateTab(Tabs[i]);
    }

    void StripNewTab()
    {
        NewTab();
        FocusList();
    }

    void StripTabClicked(PanelTab t)
    {
        if (t != ActiveTab) ActivateTab(t);
        FocusList();
    }

    // =====================================================================
    // Курсор і фокус
    // =====================================================================

    void Select(int idx, bool focus)
    {
        if (items.Count == 0) return;
        idx = Math.Clamp(idx, 0, items.Count - 1);
        List.SelectedIndex = idx;
        List.ScrollIntoView(items[idx]);
        if (focus) FocusCurrent();
    }

    void FocusCurrent()
    {
        if (List.SelectedIndex < 0)
        {
            List.Focus();
            return;
        }
        List.UpdateLayout();
        if (List.ItemContainerGenerator.ContainerFromIndex(List.SelectedIndex) is ListViewItem c) c.Focus();
        else List.Focus();
    }

    public void FocusList()
    {
        if (List.SelectedIndex < 0 && items.Count > 0) List.SelectedIndex = 0;
        FocusCurrent();
    }

    void MoveCursor(int delta) => Select(List.SelectedIndex + delta, true);

    public void SelectByName(string name, bool focus = true)
    {
        if (IndexOfName(name) is >= 0 and var i) Select(i, focus);
        else if (focus) FocusList();
    }

    /// <summary>Спершу точний збіг (на сервері «README» і «Readme» — різні файли), потім без урахування регістру; -1 — немає.</summary>
    int IndexOfName(string name)
    {
        var found = items.FirstOrDefault(x => x.Name == name)
                    ?? items.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        return found == null ? -1 : items.IndexOf(found);
    }

    // =====================================================================
    // Позначення
    // =====================================================================

    /// <summary>Позначені елементи, а якщо їх немає — елемент під курсором.</summary>
    public List<FileItem> GetTargets() => Platform.Windows.UncPath.ServerOf(CurrentPath) != null ? [] : view.Targets(CurrentItem).ToList();

    void ToggleMark(FileItem? it)
    {
        if (it == null || it.IsParent) return;
        it.IsMarked = !it.IsMarked;
        UpdateStatus();
    }

    public void MarkAll(bool mark)
    {
        view.MarkAll(mark);
        UpdateStatus();
    }

    public void InvertMarks()
    {
        view.Invert();
        UpdateStatus();
    }

    public void MarkByMask(string mask, bool mark)
    {
        view.MarkByMask(mask, mark);
        UpdateStatus();
    }

    public void CalcSize(FileItem it)
    {
        if (!it.IsDirectory || it.IsParent || it.IsSizeCalculating || it.IsVirtual) return;
        it.IsSizeCalculating = true;
        var path = it.FullPath;
        Task.Run(() => SharedFile.DirectorySize(path)).ContinueWith(t =>
        {
            it.DirSize = t.IsCompletedSuccessfully ? t.Result : null;
            UpdateStatus();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void CalcAllSizes()
    {
        foreach (var i in items) if (i.IsDirectory && !i.IsParent) CalcSize(i);
    }

    /// <summary>Позначити / зняти позначку з елемента під курсором і перейти до наступного (як Insert).</summary>
    public void ToggleMarkCurrent()
    {
        ToggleMark(CurrentItem);
        MoveCursor(1);
    }

    public void SetSort(SortKey key)
    {
        view.ToggleSort(key.ToPanel());
        UpdateHeaders();
        Apply(CurrentItem?.Name, List.IsKeyboardFocusWithin);
    }

    void UpdateHeaders()
    {
        foreach (var (key, (column, title)) in sortColumns)
            column.Header = title + (key.ToPanel() == view.SortBy ? (view.SortDescending ? "  ↓" : "  ↑") : "");
    }

    void Header_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader h || h.Column == null) return;
        foreach (var (key, (column, _)) in sortColumns)
        {
            if (column == h.Column)
            {
                SetSort(key);
                return;
            }
        }
    }

    // =====================================================================
    // Статус і смуга шляху
    // =====================================================================

    void UpdateStatus()
    {
        StatusLeft.Text = view.Status();
        StatusRight.Text = view.FilterStatus();
    }

    public void BeginEditPath() => PathBar.BeginEditPath();

    public void ShowDriveMenu() => PathBar.ShowDriveMenu();

    // =====================================================================
    // Фільтр і швидкий пошук
    // =====================================================================

    public void ShowFilter() => Filter.Show();

    void CloseFilter()
    {
        Filter.Reset();
        view.SetFilter("");
        Apply(CurrentItem?.Name, false);
        UpdateStatus();
        FocusList();
    }

    void FilterChanged(string text)
    {
        view.SetFilter(text);
        Apply(CurrentItem?.Name, false);
        UpdateStatus();
    }

    void DoQuickSearch()
    {
        quickTimer.Stop();
        quickTimer.Start();
        QuickSearchText.Text = "Пошук: " + quick;
        QuickSearchBorder.Visibility = Visibility.Visible;
        int idx = view.QuickFind(quick) ?? -1;
        QuickSearchBorder.SetResourceReference(Border.BackgroundProperty, idx >= 0 ? ThemeKeys.AccentBrush : ThemeKeys.DangerBrush);
        if (idx >= 0) Select(idx, true);
    }

    void ClearQuickSearch()
    {
        quick = "";
        quickTimer.Stop();
        QuickSearchBorder.Visibility = Visibility.Collapsed;
    }

    // =====================================================================
    // Клавіатура
    // =====================================================================

    void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var m = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Enter when m == ModifierKeys.None:
                e.Handled = true;
                ClearQuickSearch();
                OpenCurrent();
                break;
            case Key.Back when m == ModifierKeys.None:
                e.Handled = true;
                if (quick.Length > 0)
                {
                    quick = quick[..^1];
                    if (quick.Length == 0) ClearQuickSearch();
                    else DoQuickSearch();
                }
                else GoUp();
                break;
            case Key.Insert when m == ModifierKeys.None:
                e.Handled = true;
                ToggleMark(CurrentItem);
                MoveCursor(1);
                break;
            case Key.Space when m == ModifierKeys.None:
                e.Handled = true;
                if (quick.Length > 0)
                {
                    // під час швидкого пошуку пробіл — частина імені
                    quick += " ";
                    DoQuickSearch();
                    break;
                }
                if (CurrentItem is not { } it) break;
                if (it.IsDirectory && !it.IsParent && it.DirSize is null && !it.IsSizeCalculating && !it.IsMarked) CalcSize(it);
                ToggleMark(it);
                MoveCursor(1);
                break;
            case Key.Up or Key.Down when m == ModifierKeys.Shift:
                e.Handled = true;
                ToggleMark(CurrentItem);
                MoveCursor(e.Key == Key.Up ? -1 : 1);
                break;
            case Key.Escape when m == ModifierKeys.None:
                if (quick.Length > 0)
                {
                    ClearQuickSearch();
                    e.Handled = true;
                }
                else if (Filter.IsOpen)
                {
                    CloseFilter();
                    e.Handled = true;
                }
                break;
            case Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End:
                ClearQuickSearch();
                break;
        }
    }

    void List_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        var t = e.Text;
        // пробіл обробляється в List_PreviewKeyDown
        if (string.IsNullOrEmpty(t) || char.IsControl(t[0]) || t == " ") return;
        // + − * з цифрового блоку — команди виділення (їх уже виконало головне вікно), а не символи пошуку.
        // Ті самі символи з основної клавіатури, напр. «-», шукаються як звичайно.
        if (Keyboard.IsKeyDown(Key.Add) || Keyboard.IsKeyDown(Key.Subtract) || Keyboard.IsKeyDown(Key.Multiply)) return;
        quick += t;
        DoQuickSearch();
        e.Handled = true;
    }

    // =====================================================================
    // Миша, контекстне меню, drag & drop
    // =====================================================================

    static FileItem? ItemFromEvent(RoutedEventArgs e) =>
        UiKit.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext as FileItem;

    void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && ItemFromEvent(e) != null) OpenCurrent();
    }

    void List_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var it = ItemFromEvent(e);
        dragStart = e.GetPosition(List);
        dragItem = it;
        if (it == null) return;

        var m = Keyboard.Modifiers;
        if (m == ModifierKeys.Control)
        {
            ToggleMark(it);
            Select(items.IndexOf(it), true);
            e.Handled = true;
            dragItem = null;
        }
        else if (m == ModifierKeys.Shift && CurrentItem != null)
        {
            int a = items.IndexOf(CurrentItem), b = items.IndexOf(it);
            for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++)
                if (!items[i].IsParent) items[i].IsMarked = true;
            Select(b, true);
            UpdateStatus();
            e.Handled = true;
            dragItem = null;
        }
    }

    void List_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => dragItem = null;

    void List_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || dragItem == null || dragItem.IsParent || dragItem.IsVirtual || Platform.Windows.UncPath.ServerOf(CurrentPath) != null) return;
        var p = e.GetPosition(List);
        if (Math.Abs(p.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var targets = dragItem.IsMarked ? items.Where(i => i.IsMarked).ToList() : new List<FileItem> { dragItem };
        dragItem = null;
        var data = new DataObject(DataFormats.FileDrop, targets.Select(t => t.FullPath).ToArray());
        data.SetData(DragSourceFormat, dragId);
        DragDrop.DoDragDrop(List, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
    }

    void List_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Середня кнопка на каталозі — відкрити у фоновій вкладці.
        if (e.ChangedButton == MouseButton.Middle && ItemFromEvent(e) is { IsDirectory: true, IsParent: false } it)
        {
            NewTab(it.FullPath, activate: false);
            e.Handled = true;
        }
    }

    void List_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var it = ItemFromEvent(e);
        if (it == null || it.IsParent || Platform.Windows.UncPath.ServerOf(CurrentPath) != null)
        {
            ShowBackgroundMenu();
            return;
        }
        List<FileItem> targets;
        if (it.IsMarked) targets = items.Where(i => i.IsMarked).ToList();
        else
        {
            Select(items.IndexOf(it), true);
            targets = new List<FileItem> { it };
        }
        ShowShellMenu(targets, null);
    }

    public void ShowContextMenuForCurrent()
    {
        var targets = GetTargets();
        if (targets.Count == 0)
        {
            ShowBackgroundMenu();
            return;
        }
        Point pt;
        if (List.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, List.SelectedIndex)) is ListViewItem c)
            pt = c.PointToScreen(new Point(40, c.ActualHeight));
        else
            pt = List.PointToScreen(new Point(40, 40));
        ShowShellMenu(targets, pt);
    }

    void ShowShellMenu(List<FileItem> targets, Point? screenPt)
    {
        if (Owner is not { } w || targets.Any(t => t.IsVirtual) || ExactNames.RefuseShellMenu(w, targets)) return;
        var verb = ShellContextMenu.Show(w, targets.Select(t => t.FullPath).ToList(), screenPt);
        if (verb == "rename") RenameRequested?.Invoke(this);
    }

    void ShowBackgroundMenu() => BackgroundMenuRequested?.Invoke(this);

    string? DropTargetDir(DragEventArgs e)
    {
        if (Platform.Windows.UncPath.ServerOf(CurrentPath) != null || LocalPaths.InArchive(CurrentPath)) return null; // архів і список шар — лише для читання
        var it = ItemFromEvent(e);
        if (it is { IsDirectory: true }) return it.FullPath;
        if (e.Data.GetDataPresent(DragSourceFormat) && e.Data.GetData(DragSourceFormat) is string id && id == dragId) return null; // на порожнє місце своєї ж панелі — нічого
        return CurrentPath;
    }

    void List_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && DropTargetDir(e) is { } target)
            e.Effects = DropEffects.Choose(e, files, target);
        e.Handled = true;
    }

    void List_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        if (DropTargetDir(e) is not { } target) return;
        var eff = DropEffects.Choose(e, files, target);
        if (eff == DragDropEffects.None) return;
        // Джерелу повідомляємо «копію»: переміщення виконуємо самі, щоб Провідник нічого не видаляв.
        e.Effects = DragDropEffects.Copy;
        bool move = eff == DragDropEffects.Move;
        Dispatcher.BeginInvoke(() => FilesDropped?.Invoke(this, files, target, move));
    }

    void List_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double others = ColExt.ActualWidth + ColSize.ActualWidth + ColDate.ActualWidth + ColAttr.ActualWidth + ColGit.ActualWidth;
        ColName.Width = Math.Max(140, List.ActualWidth - others - 24);
    }
}
