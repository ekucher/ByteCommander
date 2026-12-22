using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ByteCommander.Controls;
using ByteCommander.Core.ButtonBars;
using ByteCommander.Dialogs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;
using Microsoft.Win32;

namespace ByteCommander;

/// <summary>Панелі кнопок головного вікна: показ, запуск, редагування, імпорт.</summary>
sealed partial class ButtonBarCommands
{
    /// <summary>Одна зі смуг: яка панель у ній зараз і звідки до неї прийшли.</summary>
    sealed class Slot(ButtonStrip strip, bool vertical)
    {
        public readonly ButtonStrip Strip = strip;
        public readonly bool Vertical = vertical;
        public readonly Stack<string> Back = new();
        public string Current = "";
    }

    readonly Window owner;
    readonly Func<FilePanel> active, other;
    readonly Action<string> toast;
    readonly ButtonBarStore store;
    readonly Slot horizontal, vertical;
    readonly string? loadProblem;
    ButtonBarSet set;
    readonly Dictionary<string, string?> exported = new(StringComparer.OrdinalIgnoreCase);
    bool importing;

    public ButtonBarCommands(Window owner, Func<FilePanel> active, Func<FilePanel> other, Action<string> toast,
        ButtonBarStore store, ButtonStrip top, ButtonStrip side)
    {
        this.owner = owner;
        this.active = active;
        this.other = other;
        this.toast = toast;
        this.store = store;
        side.Vertical = true;
        horizontal = new Slot(top, false);
        vertical = new Slot(side, true);
        set = store.Load(out loadProblem);
        foreach (var slot in new[] { horizontal, vertical })
        {
            var s = slot;
            s.Strip.Clicked += button => Click(s, button);
            s.Strip.MenuRequested += button => ShowMenu(s, button);
            s.Strip.FilesDropped += (button, files) => Drop(s, button, files);
            s.Strip.Moved += (from, to) => Move(s, from, to);
        }
        ShowStartBars();
    }

    public void ReportLoadProblem()
    {
        if (loadProblem != null) Prompts.Error(owner, loadProblem);
    }

    public void ToggleHorizontal() => Toggle(horizontal);

    public void ToggleVertical() => Toggle(vertical);

    public void EditVariables()
    {
        if (ButtonDialogs.Variables(owner, set.Variables) is not { } changed) return;
        set.Variables = changed;
        ExportVariables();
        SaveAndRender();
    }

    public async void Import()
    {
        if (importing) return;
        var picker = new OpenFolderDialog { Title = "Каталог Total Commander із файлами .bar" };
        if (picker.ShowDialog(owner) != true) return;
        importing = true;
        try
        {
            var result = await Task.Run(() => TotalCommanderImport.Import(picker.FolderName));
            // Питаємо після читання: відповідь стосується всього, що є в панелях на цю мить.
            if (set.Bars.Count > 0 && !Prompts.Confirm(owner, "Імпорт панелей",
                    "Наявні панелі кнопок буде замінено (копія лишиться у файлі .bak). Продовжити?", "Замінити")) return;
            // Власні значення змінних переживають повторний імпорт.
            foreach (var (name, value) in set.Variables)
                if (!name.StartsWith("COMMANDER_", StringComparison.OrdinalIgnoreCase)) result.Set.Variables[name] = value;
            set = result.Set;
            ShowStartBars();
            Save();
            var summary = $"Панелей: {set.Bars.Count}, кнопок: {set.Bars.Sum(b => b.Buttons.Count(x => x.Kind != ButtonKind.Separator))}.";
            string[] head = [summary, "", $"Пропущено або не підтримується: {result.Skipped.Count}"];
            ButtonDialogs.Report(owner, "Імпорт панелей", string.Join(Environment.NewLine, head.Concat(result.Skipped)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Prompts.Error(owner, ex.Message);
        }
        finally
        {
            importing = false;
        }
    }

    bool Shown(Slot slot) => slot.Vertical ? set.ShowVertical : set.ShowHorizontal;

    void Toggle(Slot slot)
    {
        bool show = !(Shown(slot) && slot.Strip.Visibility == Visibility.Visible);
        if (slot.Vertical) set.ShowVertical = show;
        else set.ShowHorizontal = show;
        if (show && set.Find(slot.Current) == null)
        {
            var bar = NewBar(slot.Vertical ? "Вертикальна" : "Горизонтальна");
            SetStart(slot, bar.Id);
            slot.Current = bar.Id;
        }
        SaveAndRender();
    }

    void SetStart(Slot slot, string id)
    {
        if (slot.Vertical) set.Vertical = id;
        else set.Horizontal = id;
    }

    ButtonBarDefinition NewBar(string name)
    {
        var bar = new ButtonBarDefinition { Id = Guid.NewGuid().ToString("N"), Name = name };
        set.Bars.Add(bar);
        return bar;
    }

    void ShowStartBars()
    {
        ExportVariables();
        foreach (var slot in new[] { horizontal, vertical })
        {
            slot.Back.Clear();
            slot.Current = slot.Vertical ? set.Vertical : set.Horizontal;
        }
        Render();
    }

    public void Flush() => store.Flush();

    async void Save()
    {
        if (await store.SaveAsync(set) is { } error) toast(error);
    }

    void SaveAndRender()
    {
        Save();
        Render();
    }

    void Render()
    {
        foreach (var slot in new[] { horizontal, vertical })
        {
            var bar = set.Find(slot.Current);
            slot.Strip.Visibility = bar != null && Shown(slot) ? Visibility.Visible : Visibility.Collapsed;
            if (bar == null) continue;
            var s = slot;
            Action? back = slot.Back.Count == 0 ? null : () =>
            {
                s.Current = s.Back.Pop();
                Render();
            };
            slot.Strip.Show(bar.Buttons, Icon, back);
        }
    }

    string Expand(string text) => ButtonCommand.ExpandVariables(text, set, Lookup).Trim().Trim('"');

    // %$DESKTOP% і подібні — спеціальні теки в записі Total Commander.
    static string? Lookup(string name)
    {
        if (!name.StartsWith('$')) return Environment.GetEnvironmentVariable(name);
        var folder = name[1..].Replace("_", "");
        if (folder.Equals("APPDATA", StringComparison.OrdinalIgnoreCase)) folder = nameof(Environment.SpecialFolder.ApplicationData);
        if (folder.Equals("LOCALAPPDATA", StringComparison.OrdinalIgnoreCase)) folder = nameof(Environment.SpecialFolder.LocalApplicationData);
        return Enum.TryParse<Environment.SpecialFolder>(folder, ignoreCase: true, out var special)
            ? Environment.GetFolderPath(special) : null;
    }

    // Скрипти й програми панелей читають %P% тощо самі, тому змінні передаються їм через оточення (як у TC).
    // Запущені від адміністратора їх не успадковують.
    void ExportVariables()
    {
        foreach (var (name, previous) in exported) Environment.SetEnvironmentVariable(name, previous);
        exported.Clear();
        foreach (var (name, value) in set.Variables)
        {
            if (name.Length == 0 || name.Contains('=')) continue;
            exported[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    Task<ImageSource?> Icon(BarButton button)
    {
        var spec = button.Icon.Length > 0 ? button.Icon : button.Kind == ButtonKind.Bar ? "" : button.Target;
        if (spec.Length == 0 || Core.Vfs.VfsPath.IsRemote(spec)) return Task.FromResult<ImageSource?>(null);
        int index = 0;
        int comma = spec.LastIndexOf(',');
        if (comma > 0 && int.TryParse(spec[(comma + 1)..], out var number))
        {
            index = number;
            spec = spec[..comma];
        }
        return LargeIcons.LoadAsync(Expand(spec), index, 32);
    }

    void Click(Slot slot, BarButton button)
    {
        switch (button.Kind)
        {
            case ButtonKind.Bar:
                Open(slot, button.Target);
                break;
            case ButtonKind.Folder:
                active().Navigate(Expand(button.Target));
                active().FocusList();
                break;
            case ButtonKind.Launch:
                Launch(button, null);
                break;
        }
    }

    void Open(Slot slot, string id)
    {
        if (set.Find(id) == null)
        {
            toast("Такої панелі немає");
            return;
        }
        if (id == slot.Current) return;
        if (set.Find(slot.Current) != null) slot.Back.Push(slot.Current);
        slot.Current = id;
        Render();
    }

    async void Launch(BarButton button, string[]? dropped)
    {
        var panel = active();
        if (panel.IsNavigating || (other().IsNavigating && UsesOtherPanel(button, set, dropped)))
        {
            toast(FileCommands.NavigatingMessage);
            return;
        }
        var path = panel.CurrentPath;
        var otherPath = other().CurrentPath;
        var current = panel.CurrentItem is { IsVirtual: false, Name: not ".." } item ? item.Name : null;
        var targets = panel.GetTargets().Where(t => !t.IsVirtual).Select(t => t.Name).ToList();
        var snapshot = set;
        // Перевірки диска (зокрема мережевого) — поза UI-потоком.
        var request = await Task.Run(() =>
        {
            bool local = !Core.Vfs.VfsPath.IsRemote(path) && ButtonBarStore.IsDirectory(path);
            // На сервері чи в архіві файлів для програми немає: мітка покаже, чи кнопка їх просить.
            const string Missing = "\u0001";
            var context = new PanelContext(
                local ? path : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                local ? current : Missing,
                local ? targets : [Missing],
                Core.Vfs.VfsPath.IsRemote(otherPath) ? Missing : otherPath);
            var built = ButtonCommand.Build(button, snapshot, context, dropped,
                Lookup, ButtonBarStore.FileExists);
            return built.Arguments.Contains(Missing) ? null : built;
        });
        if (request == null)
        {
            toast("Кнопка бере файли з панелі, а на сервері чи в архіві це недоступно");
            return;
        }
        if (ProcessLauncher.Start(request.FileName, request.Arguments, request.WorkingDirectory, request.RunAsAdmin) is { } error)
            Prompts.Error(owner, error);
    }

    async void Drop(Slot slot, BarButton? target, string[] files)
    {
        var bar = set.Find(slot.Current);
        if (bar == null) return;
        if (target is { Kind: ButtonKind.Launch })
        {
            Launch(target, files);
            return;
        }
        var folders = await Task.Run(() => files.Where(ButtonBarStore.IsDirectory).ToHashSet());
        if (!set.Bars.Contains(bar)) return;
        int at = target == null ? -1 : bar.Buttons.IndexOf(target);
        if (at < 0) at = bar.Buttons.Count;
        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            bar.Buttons.Insert(at++, new BarButton
            {
                Kind = folders.Contains(file) ? ButtonKind.Folder : ButtonKind.Launch,
                Title = name.Length > 0 ? name : file,
                Target = file,
            });
        }
        SaveAndRender();
    }

    void Move(Slot slot, BarButton moved, BarButton target)
    {
        var buttons = set.Find(slot.Current)?.Buttons;
        if (buttons == null) return;
        int from = buttons.IndexOf(moved), to = buttons.IndexOf(target);
        if (from < 0 || to < 0) return;
        buttons.RemoveAt(from);
        buttons.Insert(to, moved);
        SaveAndRender();
    }

    void ShowMenu(Slot slot, BarButton? button)
    {
        if (set.Find(slot.Current) is not { } bar) return;
        var menu = new ContextMenu { PlacementTarget = slot.Strip };
        void Item(string glyph, string title, Action run) => menu.Items.Add(UiKit.MakeMenuItem(glyph, title, null, run));

        if (button != null)
        {
            Item("\uE70F", "Змінити…", () => EditButton(bar, button, button));
            Item("\uE74D", "Прибрати кнопку", () => { bar.Buttons.Remove(button); SaveAndRender(); });
            menu.Items.Add(new Separator());
        }
        // Позицію рахуємо в мить дії: поки меню відкрите, набір міг змінитися.
        int At() => button != null && bar.Buttons.IndexOf(button) is var i && i >= 0 ? i + 1 : bar.Buttons.Count;
        Item("\uE710", "Додати кнопку…", () => EditButton(bar, null, new BarButton(), At()));
        Item("\uE949", "Додати роздільник", () =>
        {
            bar.Buttons.Insert(At(), new BarButton { Kind = ButtonKind.Separator });
            SaveAndRender();
        });
        menu.Items.Add(new Separator());

        var open = new MenuItem { Header = "Відкрити панель" };
        foreach (var candidate in set.Bars.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = candidate.Id;
            var item = new MenuItem { Header = candidate.Name.Replace("_", "__"), IsChecked = id == slot.Current };
            item.Click += (_, _) => Open(slot, id);
            open.Items.Add(item);
        }
        menu.Items.Add(open);
        Item("\uE8F4", "Нова панель…", () =>
        {
            if (Prompts.Input(owner, "Нова панель", "Назва панелі:", "") is not { Length: > 0 } name) return;
            Open(slot, NewBar(name).Id);
            Save();
        });
        Item("\uE8AC", "Перейменувати панель…", () =>
        {
            if (Prompts.Input(owner, "Перейменувати панель", "Назва панелі:", bar.Name) is not { Length: > 0 } name) return;
            bar.Name = name;
            SaveAndRender();
        });
        Item("\uE840", "Відкривати цю панель при запуску", () =>
        {
            SetStart(slot, bar.Id);
            SaveAndRender();
        });
        Item("\uE74D", "Видалити панель…", () => Remove(bar));
        menu.Items.Add(new Separator());
        Item("\uE8B5", "Імпорт із Total Commander…", Import);
        Item("\uE943", "Змінні…", EditVariables);
        Item("\uE8BB", "Сховати панель", () => Toggle(slot));
        menu.IsOpen = true;
    }

    void EditButton(ButtonBarDefinition bar, BarButton? replaced, BarButton source, int at = 0)
    {
        if (ButtonDialogs.Edit(owner, source, set) is not { } edited) return;
        if (replaced == null) bar.Buttons.Insert(Math.Min(at, bar.Buttons.Count), edited);
        else if (bar.Buttons.IndexOf(replaced) is var i && i >= 0) bar.Buttons[i] = edited;
        SaveAndRender();
    }

    void Remove(ButtonBarDefinition bar)
    {
        if (!Prompts.Confirm(owner, "Видалити панель", $"Видалити панель «{bar.Name}» з усіма кнопками?", "Видалити")) return;
        set.Bars.Remove(bar);
        if (set.Horizontal == bar.Id) set.Horizontal = "";
        if (set.Vertical == bar.Id) set.Vertical = "";
        foreach (var slot in new[] { horizontal, vertical })
        {
            if (slot.Current != bar.Id) continue;
            slot.Back.Clear();
            slot.Current = slot.Vertical ? set.Vertical : set.Horizontal;
        }
        SaveAndRender();
    }
}
