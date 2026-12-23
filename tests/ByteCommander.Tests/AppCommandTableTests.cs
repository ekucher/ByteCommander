using ByteCommander.Core.Commands;

namespace ByteCommander.Tests;

/// <summary>
/// Golden-тест таблиці команд: знімок «клавіші (текст жесту) → заголовок → піктограма» знято з таблиці,
/// що була в MainWindow до винесення в <see cref="AppCommandTable"/>; колонка Id нова.
/// Порядок рядків = порядок команд у меню, палітрі й F-панелі.
/// </summary>
public sealed class AppCommandTableTests
{
    static readonly (string Id, string Gesture, string Title, string Glyph)[] Golden =
    {
        ("file.view", "F3", "Перегляд файлу", "\uE890"),
        ("file.edit", "F4", "Редагувати файл", "\uE70F"),
        ("file.new", "Shift+F4", "Новий файл", "\uE8A5"),
        ("file.copy", "F5", "Копіювати", "\uE8C8"),
        ("file.move", "F6", "Перемістити", "\uE8DE"),
        ("file.rename", "F2 / Shift+F6", "Перейменувати", "\uE8AC"),
        ("file.checksum.create", "", "Створити файл контрольної суми…", "\uE9D5"),
        ("file.mkdir", "F7 / Ctrl+Shift+N", "Новий каталог", "\uE8F4"),
        ("file.delete", "F8 / Del", "Видалити в кошик", "\uE74D"),
        ("file.delete.permanent", "Shift+F8 / Shift+Del", "Видалити назавжди", "\uE74D"),
        ("search.files", "Alt+F7", "Пошук файлів", "\uE721"),
        ("compare.files", "Ctrl+F2", "Порівняти файли", "\uE7C4"),
        ("compare.folders", "Shift+F2", "Порівняти каталоги", "\uE7C4"),
        ("archive.pack", "Alt+F5", "Запакувати в ZIP", "\uE7B8"),
        ("archive.unpack", "Alt+F9", "Розпакувати ZIP", "\uE7B8"),
        ("file.properties", "Alt+Enter", "Властивості", "\uE946"),
        ("panel.folder.properties", "", "Властивості поточного каталогу", "\uE946"),
        ("panel.context.menu", "Shift+F10 / Menu", "Контекстне меню Провідника", "\uE712"),
        ("panel.size.item", "Space", "Розмір каталогу під курсором", "\uEDA2"),
        ("panel.size.all", "Alt+Shift+Enter", "Розмір усіх каталогів", "\uEDA2"),
        ("file.open", "Enter", "Відкрити", "\uE8E5"),
        ("panel.tab.new", "Ctrl+T", "Нова вкладка", "\uE710"),
        ("panel.tab.close", "Ctrl+W", "Закрити вкладку", "\uE711"),
        ("panel.tab.next", "Ctrl+Tab", "Наступна вкладка", "\uE72A"),
        ("panel.tab.prev", "Ctrl+Shift+Tab", "Попередня вкладка", "\uE72B"),
        ("panel.switch", "Tab", "Інша панель", "\uE8AB"),
        ("nav.back", "Alt+←", "Назад", "\uE72B"),
        ("nav.forward", "Alt+→", "Вперед", "\uE72A"),
        ("nav.up", "Backspace / Alt+↑ / Ctrl+PgUp", "Вгору", "\uE74A"),
        ("nav.enter", "Ctrl+PgDn", "Увійти в каталог", "\uE76C"),
        ("nav.root", "Ctrl+\\", "У корінь диска", "\uE80F"),
        ("panel.drive.left", "Alt+F1", "Вибір диска — ліва панель", "\uEDA2"),
        ("panel.drive.right", "Alt+F2", "Вибір диска — права панель", "\uEDA2"),
        ("panel.drive.active", "Alt+F3", "Вибір диска — активна панель", "\uEDA2"),
        ("nav.path.edit", "Ctrl+L", "Ввести шлях", "\uE8AC"),
        ("bookmarks.show", "Ctrl+D", "Швидкі каталоги", "\uE734"),
        ("bookmarks.toggle", "Ctrl+Shift+D", "Додати / прибрати швидкий каталог", "\uE735"),
        ("bookmarks.edit", "", "Налаштувати швидкі каталоги", "\uE713"),
        ("panel.refresh", "Ctrl+R", "Оновити панель", "\uE72C"),
        ("view.theme.system", "", "Тема: як у системі", "\uE706"),
        ("view.theme.dark", "", "Тема: темна", "\uE706"),
        ("view.theme.light", "", "Тема: світла", "\uE706"),
        ("view.hidden.toggle", "Ctrl+H", "Показати / сховати приховані файли", "\uE7B3"),
        ("panel.filter", "Ctrl+F", "Фільтр у панелі", "\uE71C"),
        ("panel.swap", "Ctrl+U", "Поміняти панелі місцями", "\uE8AB"),
        ("panel.mirror", "Ctrl+=", "Той самий каталог в іншій панелі", "\uE8A0"),
        ("sort.name", "Ctrl+F3", "Сортувати за ім’ям", "\uE8CB"),
        ("sort.ext", "Ctrl+F4", "Сортувати за типом", "\uE8CB"),
        ("sort.date", "Ctrl+F5", "Сортувати за датою", "\uE8CB"),
        ("sort.size", "Ctrl+F6", "Сортувати за розміром", "\uE8CB"),
        ("select.toggle", "Insert / Space / Shift+↑↓ / Ctrl+клік", "Позначити файл", "\uE73E"),
        ("select.all", "Ctrl+A", "Виділити все", "\uE8B3"),
        ("select.none", "Ctrl+Shift+A", "Зняти виділення", "\uE8E6"),
        ("select.mask.add", "Num +", "Виділити за маскою", "\uE710"),
        ("select.mask.remove", "Num −", "Зняти виділення за маскою", "\uE738"),
        ("select.invert", "Num *", "Інвертувати виділення", "\uE8AB"),
        ("clipboard.copy", "Ctrl+C", "Копіювати в буфер обміну", "\uE8C8"),
        ("clipboard.cut", "Ctrl+X", "Вирізати в буфер обміну", "\uE8C6"),
        ("clipboard.paste", "Ctrl+V", "Вставити з буфера обміну", "\uE77F"),
        ("clipboard.copypath", "Ctrl+Shift+C", "Копіювати повний шлях", "\uE71B"),
        ("cmdline.focus", "Ctrl+E", "Командний рядок", "\uE756"),
        ("cmdline.insertname", "Ctrl+Enter", "Вставити ім’я файлу в командний рядок", "\uE756"),
        ("terminal.open", "Ctrl+`", "Термінал у поточному каталозі", "\uE756"),
        ("explorer.open", "Ctrl+Shift+E", "Відкрити в Провіднику", "\uEC50"),
        ("bars.horizontal.toggle", "", "Горизонтальна панель кнопок: показати / сховати", "\uE700"),
        ("bars.vertical.toggle", "", "Вертикальна панель кнопок: показати / сховати", "\uE784"),
        ("bars.import", "", "Імпорт панелей із Total Commander…", "\uE8B5"),
        ("bars.variables", "", "Змінні панелей кнопок…", "\uE943"),
        ("net.connect", "Ctrl+N", "Менеджер підключень…", "\uE968"),
        ("net.disconnect", "", "Відключитися від сервера", "\uE8CD"),
        ("app.palette", "F1 / Ctrl+Shift+P / Ctrl+P", "Палітра команд", "\uE721"),
        ("app.about", "", "Про програму й що нового", "\uE946"),
        ("app.exit", "Alt+X", "Вихід", "\uE7E8"),
    };

    static CommandRegistry<Hotkey> Build() =>
        AppCommandTable.Build(Golden.ToDictionary(g => g.Id, _ => (Action)(() => { })));

    [Fact]
    public void Table_MatchesGolden_InOrder()
    {
        var actual = Build().All.Select(c => (c.Id, c.Gesture(), c.Title, c.Glyph)).ToArray();

        Assert.Equal(Golden.Select(g => (g.Id, g.Gesture, g.Title, g.Glyph)).ToArray(), actual);
    }

    [Fact]
    public void Ids_AreUnique_AndFollowGroupDotActionFormat()
    {
        var ids = Build().All.Select(c => c.Id).ToArray();

        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.All(ids, id => Assert.Matches("^[a-z]+(\\.[a-z]+)+$", id));
    }

    [Fact]
    public void FKeyBar_UsesFirstKeyOfEachCommand()
    {
        var r = Build();
        var expected = new[] { "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "Alt+F7", "Ctrl+D" };
        var ids = new[] { "app.palette", "file.rename", "file.view", "file.edit", "file.copy", "file.move", "file.mkdir", "file.delete", "search.files", "bookmarks.show" };

        Assert.Equal(expected, ids.Select(id => r.Get(id).Keys[0].ToString()).ToArray());
    }

    [Fact]
    public void FKeyBar_EveryCommand_IsKnown_AndHasAKey()
    {
        var r = Build();

        Assert.NotEmpty(AppCommandTable.FKeyBar);
        Assert.All(AppCommandTable.FKeyBar, e =>
        {
            Assert.NotEmpty(e.Label);
            Assert.True(r.Get(e.Id).Keys.Count >= 1, $"У команди «{e.Id}» немає клавіш: F-панель бере Keys[0].");
        });
    }

    [Fact]
    public void FKeyBar_KeepsOrderAndLabels()
        => Assert.Equal(new[]
        {
            ("app.palette", "Команди"), ("file.rename", "Перейм."), ("file.view", "Перегляд"), ("file.edit", "Редагув."),
            ("file.copy", "Копіювати"), ("file.move", "Перемістити"), ("file.mkdir", "Каталог"), ("file.delete", "Видалити"),
            ("search.files", "Пошук"), ("bookmarks.show", "Швидкі кат."),
        }, AppCommandTable.FKeyBar.ToArray());

    [Fact]
    public void ToolbarTags_InMainWindowXaml_AreKnownCommandIds()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "FileManager.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);

        var xaml = System.Xml.Linq.XDocument.Load(Path.Combine(dir.FullName, "MainWindow.xaml"));
        var tags = xaml.Descendants().Select(e => e.Attribute("Tag")?.Value).Where(t => t != null).ToArray();
        var r = Build();

        Assert.NotEmpty(tags);
        Assert.All(tags, t => Assert.Contains(r.All, c => c.Id == t));
    }

    [Fact]
    public void ToolbarButtons_WithToolbarClick_AllHaveTag()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "FileManager.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);

        var xaml = System.Xml.Linq.XDocument.Load(Path.Combine(dir.FullName, "MainWindow.xaml"));
        var clickable = xaml.Descendants().Where(e => e.Attribute("Click")?.Value == "Toolbar_Click").ToArray();

        Assert.NotEmpty(clickable);
        Assert.All(clickable, e => Assert.False(string.IsNullOrEmpty(e.Attribute("Tag")?.Value)));
    }

    [Fact]
    public void Build_MissingAction_Throws()
    {
        var actions = Golden.Skip(1).ToDictionary(g => g.Id, _ => (Action)(() => { }));

        var ex = Assert.Throws<InvalidOperationException>(() => AppCommandTable.Build(actions));

        Assert.Contains("file.view", ex.Message);
    }

    [Fact]
    public void Build_ExtraAction_Throws()
    {
        var actions = Golden.ToDictionary(g => g.Id, _ => (Action)(() => { }));
        actions["zzz.unknown"] = () => { };

        var ex = Assert.Throws<InvalidOperationException>(() => AppCommandTable.Build(actions));

        Assert.Contains("zzz.unknown", ex.Message);
    }
}
