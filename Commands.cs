using System.Windows.Input;
using ByteCommander.Core.Commands;
using ByteCommander.Services;

namespace ByteCommander;

/// <summary>Комбінація клавіш (модифікатори + клавіша) з людським підписом.</summary>
public readonly record struct Hotkey(ModifierKeys Modifiers, Key Key)
{
    public static Hotkey Of(Key key, ModifierKeys modifiers = ModifierKeys.None) => new(modifiers, key);

    public bool IsFunctionKey => Key is >= Key.F1 and <= Key.F24;

    public override string ToString()
    {
        var parts = new List<string>(4);
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    static string KeyName(Key k) => k switch
    {
        Key.Add => "Num +",
        Key.Subtract => "Num −",
        Key.Multiply => "Num *",
        Key.OemPlus => "=",
        Key.Oem3 => "`",
        Key.Oem5 => "\\",
        Key.Delete => "Del",
        Key.Apps => "Menu",
        Key.PageUp => "PgUp",
        Key.PageDown => "PgDn",
        Key.Left => "←",
        Key.Right => "→",
        Key.Up => "↑",
        Key.Down => "↓",
        Key.Return => "Enter",
        _ => k.ToString(),
    };
}

/// <summary>
/// Обробка натискання у вікнах зі своїми гарячими клавішами (порівняння тощо): визначає комбінацію
/// (Alt-комбінації WPF віддає як Key.System), питає у вікна дію й виконує її.
/// </summary>
public static class HotkeyDispatch
{
    public static void Handle(KeyEventArgs e, Func<Hotkey, Action?> resolve)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (resolve(Hotkey.Of(key, Keyboard.Modifiers)) is not { } action) return;
        e.Handled = true;
        action();
    }
}

/// <summary>Текст жесту команди: клавіші панелі, потім комбінації вікна (для меню й палітри).</summary>
public static class CommandGesture
{
    public static string Gesture(this Command<Hotkey> c) =>
        string.Join(" / ", (c.PanelKeys is null ? Enumerable.Empty<string>() : new[] { c.PanelKeys }).Concat(c.Keys.Select(k => k.ToString())));
}

/// <summary>
/// Таблиця команд застосунку — єдине джерело правди для обробника клавіш, панелі F-клавіш,
/// контекстних меню й палітри. Тут лише дані (Id, заголовок, піктограма, клавіші); дії надає вікно.
/// </summary>
public static class AppCommandTable
{
    /// <summary>Кнопки нижньої F-панелі: (Id команди, підпис) у порядку показу. Клавіша береться з <c>Keys[0]</c> команди.</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> FKeyBar = Array.AsReadOnly(new[]
    {
        ("app.palette", "Команди"), ("file.rename", "Перейм."), ("file.view", "Перегляд"), ("file.edit", "Редагув."),
        ("file.copy", "Копіювати"), ("file.move", "Перемістити"), ("file.mkdir", "Каталог"), ("file.delete", "Видалити"),
        ("search.files", "Пошук"), ("bookmarks.show", "Швидкі кат."),
    });

    public static string ThemeId(AppTheme theme) => "view.theme." + theme.ToString().ToLowerInvariant();

    const ModifierKeys Ctrl = ModifierKeys.Control, Alt = ModifierKeys.Alt, Shift = ModifierKeys.Shift,
        CtrlShift = ModifierKeys.Control | ModifierKeys.Shift, AltShift = ModifierKeys.Alt | ModifierKeys.Shift;

    static Hotkey K(Key key, ModifierKeys mods = ModifierKeys.None) => Hotkey.Of(key, mods);

    /// <param name="actions">Дії команд за Id; має містити рівно ті Id, що є в таблиці.</param>
    /// <exception cref="InvalidOperationException">Для Id немає дії, є зайва дія, або дубль Id чи клавіші.</exception>
    public static CommandRegistry<Hotkey> Build(IReadOnlyDictionary<string, Action> actions)
    {
        var registry = new CommandRegistry<Hotkey>();

        void A(string id, string title, string glyph, string? panelKeys, params Hotkey[] keys)
        {
            if (!actions.TryGetValue(id, out var run))
                throw new InvalidOperationException($"Для команди «{id}» немає дії.");
            registry.Add(id, title, glyph, run, panelKeys, keys);
        }

        A("file.view", "Перегляд файлу", "\uE890", null, K(Key.F3));
        A("file.edit", "Редагувати файл", "\uE70F", null, K(Key.F4));
        A("file.new", "Новий файл", "\uE8A5", null, K(Key.F4, Shift));
        A("file.copy", "Копіювати", "\uE8C8", null, K(Key.F5));
        A("file.move", "Перемістити", "\uE8DE", null, K(Key.F6));
        A("file.rename", "Перейменувати", "\uE8AC", null, K(Key.F2), K(Key.F6, Shift));
        A("file.checksum.create", "Створити файл контрольної суми…", "\uE9D5", null);
        A("file.mkdir", "Новий каталог", "\uE8F4", null, K(Key.F7), K(Key.N, CtrlShift));
        A("file.delete", "Видалити в кошик", "\uE74D", null, K(Key.F8), K(Key.Delete));
        A("file.delete.permanent", "Видалити назавжди", "\uE74D", null, K(Key.F8, Shift), K(Key.Delete, Shift));
        A("search.files", "Пошук файлів", "\uE721", null, K(Key.F7, Alt));
        A("compare.files", "Порівняти файли", "\uE7C4", null, K(Key.F2, Ctrl));
        A("compare.folders", "Порівняти каталоги", "\uE7C4", null, K(Key.F2, Shift));
        A("archive.pack", "Запакувати в ZIP", "\uE7B8", null, K(Key.F5, Alt));
        A("archive.unpack", "Розпакувати ZIP", "\uE7B8", null, K(Key.F9, Alt));
        A("file.properties", "Властивості", "\uE946", null, K(Key.Enter, Alt));
        A("panel.folder.properties", "Властивості поточного каталогу", "\uE946", null);
        A("panel.context.menu", "Контекстне меню Провідника", "\uE712", null, K(Key.F10, Shift), K(Key.Apps));
        A("panel.size.item", "Розмір каталогу під курсором", "\uEDA2", "Space");
        A("panel.size.all", "Розмір усіх каталогів", "\uEDA2", null, K(Key.Enter, AltShift));
        A("file.open", "Відкрити", "\uE8E5", "Enter");
        A("panel.tab.new", "Нова вкладка", "\uE710", null, K(Key.T, Ctrl));
        A("panel.tab.close", "Закрити вкладку", "\uE711", null, K(Key.W, Ctrl));
        A("panel.tab.next", "Наступна вкладка", "\uE72A", null, K(Key.Tab, Ctrl));
        A("panel.tab.prev", "Попередня вкладка", "\uE72B", null, K(Key.Tab, CtrlShift));
        A("panel.switch", "Інша панель", "\uE8AB", null, K(Key.Tab));
        A("nav.back", "Назад", "\uE72B", null, K(Key.Left, Alt));
        A("nav.forward", "Вперед", "\uE72A", null, K(Key.Right, Alt));
        A("nav.up", "Вгору", "\uE74A", "Backspace", K(Key.Up, Alt), K(Key.PageUp, Ctrl));
        A("nav.enter", "Увійти в каталог", "\uE76C", null, K(Key.PageDown, Ctrl));
        A("nav.root", "У корінь диска", "\uE80F", null, K(Key.Oem5, Ctrl));
        A("panel.drive.left", "Вибір диска — ліва панель", "\uEDA2", null, K(Key.F1, Alt));
        A("panel.drive.right", "Вибір диска — права панель", "\uEDA2", null, K(Key.F2, Alt));
        A("panel.drive.active", "Вибір диска — активна панель", "\uEDA2", null, K(Key.F3, Alt));
        A("nav.path.edit", "Ввести шлях", "\uE8AC", null, K(Key.L, Ctrl));
        A("bookmarks.show", "Швидкі каталоги", "\uE734", null, K(Key.D, Ctrl));
        A("bookmarks.toggle", "Додати / прибрати швидкий каталог", "\uE735", null, K(Key.D, CtrlShift));
        A("bookmarks.edit", "Налаштувати швидкі каталоги", "\uE713", null);
        A("panel.refresh", "Оновити панель", "\uE72C", null, K(Key.R, Ctrl));
        foreach (var t in new[] { AppTheme.System, AppTheme.Dark, AppTheme.Light })
            A(ThemeId(t), "Тема: " + ThemeManager.DisplayName(t), "\uE706", null);
        A("view.hidden.toggle", "Показати / сховати приховані файли", "\uE7B3", null, K(Key.H, Ctrl));
        A("panel.filter", "Фільтр у панелі", "\uE71C", null, K(Key.F, Ctrl));
        A("panel.swap", "Поміняти панелі місцями", "\uE8AB", null, K(Key.U, Ctrl));
        A("panel.mirror", "Той самий каталог в іншій панелі", "\uE8A0", null, K(Key.OemPlus, Ctrl));
        A("sort.name", "Сортувати за ім’ям", "\uE8CB", null, K(Key.F3, Ctrl));
        A("sort.ext", "Сортувати за типом", "\uE8CB", null, K(Key.F4, Ctrl));
        A("sort.date", "Сортувати за датою", "\uE8CB", null, K(Key.F5, Ctrl));
        A("sort.size", "Сортувати за розміром", "\uE8CB", null, K(Key.F6, Ctrl));
        A("select.toggle", "Позначити файл", "\uE73E", "Insert / Space / Shift+↑↓ / Ctrl+клік");
        A("select.all", "Виділити все", "\uE8B3", null, K(Key.A, Ctrl));
        A("select.none", "Зняти виділення", "\uE8E6", null, K(Key.A, CtrlShift));
        A("select.mask.add", "Виділити за маскою", "\uE710", null, K(Key.Add));
        A("select.mask.remove", "Зняти виділення за маскою", "\uE738", null, K(Key.Subtract));
        A("select.invert", "Інвертувати виділення", "\uE8AB", null, K(Key.Multiply));
        A("clipboard.copy", "Копіювати в буфер обміну", "\uE8C8", null, K(Key.C, Ctrl));
        A("clipboard.cut", "Вирізати в буфер обміну", "\uE8C6", null, K(Key.X, Ctrl));
        A("clipboard.paste", "Вставити з буфера обміну", "\uE77F", null, K(Key.V, Ctrl));
        A("clipboard.copypath", "Копіювати повний шлях", "\uE71B", null, K(Key.C, CtrlShift));
        A("cmdline.focus", "Командний рядок", "\uE756", null, K(Key.E, Ctrl));
        A("cmdline.insertname", "Вставити ім’я файлу в командний рядок", "\uE756", null, K(Key.Enter, Ctrl));
        A("terminal.open", "Термінал у поточному каталозі", "\uE756", null, K(Key.Oem3, Ctrl));
        A("explorer.open", "Відкрити в Провіднику", "\uEC50", null, K(Key.E, CtrlShift));
        A("bars.horizontal.toggle", "Горизонтальна панель кнопок: показати / сховати", "\uE700", null);
        A("bars.vertical.toggle", "Вертикальна панель кнопок: показати / сховати", "\uE784", null);
        A("bars.import", "Імпорт панелей із Total Commander…", "\uE8B5", null);
        A("bars.variables", "Змінні панелей кнопок…", "\uE943", null);
        A("net.connect", "Менеджер підключень…", "\uE968", null, K(Key.N, Ctrl));
        A("net.disconnect", "Відключитися від сервера", "\uE8CD", null);
        A("app.palette", "Палітра команд", "\uE721", null, K(Key.F1), K(Key.P, CtrlShift), K(Key.P, Ctrl));
        A("app.about", "Про програму й що нового", "\uE946", null);
        A("app.exit", "Вихід", "\uE7E8", null, K(Key.X, Alt));

        var extra = actions.Keys.FirstOrDefault(id => !registry.All.Any(c => c.Id == id));
        if (extra is not null)
            throw new InvalidOperationException($"Дію «{extra}» не прив'язано до жодної команди.");
        return registry;
    }
}
