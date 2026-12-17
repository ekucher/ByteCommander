using System.Text;
using System.Text.RegularExpressions;

namespace ByteCommander.Core.ButtonBars;

/// <summary>Результат імпорту панелей Total Commander.</summary>
public sealed class TotalCommanderImportResult
{
    internal TotalCommanderImportResult(ButtonBarSet set, IReadOnlyList<string> skipped) => (Set, Skipped) = (set, skipped);

    public ButtonBarSet Set { get; }
    /// <summary>Пропущене чи імпортоване не повністю: «панель: кнопка — причина».</summary>
    public IReadOnlyList<string> Skipped { get; }
}

/// <summary>Імпорт панелей кнопок (.bar) із каталогу Total Commander.</summary>
public static partial class TotalCommanderImport
{
    const int MaxButtons = 1000;

    // Команди самого TC, записані словом: без TC виконати їх нічим.
    static readonly HashSet<string> InternalWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "LOADSEARCH", "OPENBAR", "LOADTABS", "APPENDTABS", "SAVETABS", "LOADSELECTION", "SAVESELECTION", "LOADLIST",
    };

    /// <param name="tcDirectory">Каталог, де лежать Default.bar і VERTICAL.BAR.</param>
    /// <exception cref="DirectoryNotFoundException">Каталогу немає.</exception>
    public static TotalCommanderImportResult Import(string tcDirectory)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tcDirectory));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Каталог Total Commander не знайдено: {root}");

        var importer = new Importer(root);
        importer.ReadVariables();
        importer.ReadUserCommands();
        importer.Set.Horizontal = importer.ImportRoot("Default.bar");
        importer.Set.Vertical = importer.ImportRoot("VERTICAL.BAR");
        return new TotalCommanderImportResult(importer.Set, importer.Skipped);
    }

    sealed class Importer
    {
        readonly string root;
        readonly Dictionary<string, ButtonBarDefinition> bars = new(StringComparer.OrdinalIgnoreCase);

        public Importer(string root)
        {
            this.root = root;
            Set.Variables["COMMANDER_PATH"] = root;
            Set.Variables["COMMANDER_DRIVE"] = (Path.GetPathRoot(root) ?? "").TrimEnd('\\', '/');
        }

        // Команди користувача TC (em_*), що лише перемикають панель: ім’я → файл .bar.
        readonly Dictionary<string, string> openBar = new(StringComparer.OrdinalIgnoreCase);

        public ButtonBarSet Set { get; } = new();
        public List<string> Skipped { get; } = [];

        // Змінні панелей (%P%, %I% тощо) задає плагін Autorun під час старту TC: «SetEnv /EV ім’я значення».
        public void ReadVariables()
        {
            var config = Resolve(root, @"Plugins\wdx\autorun\autorun.cfg");
            if (config == null) return;
            var text = TryRead(config, "autorun.cfg");
            if (text == null) return;

            // Для кожного вкладеного If — чи виконуються рядки поточної гілки; null — умову не розпізнано.
            var conditions = new Stack<bool?>();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("If ", StringComparison.OrdinalIgnoreCase))
                {
                    var condition = ArchCondition().Match(line);
                    conditions.Push(condition.Success
                        ? (condition.Groups[1].Value == "64") == Environment.Is64BitOperatingSystem
                        : null);
                }
                else if (line.Equals("Else", StringComparison.OrdinalIgnoreCase) && conditions.Count > 0)
                    conditions.Push(!conditions.Pop());
                else if (line.Equals("EndIf", StringComparison.OrdinalIgnoreCase))
                    conditions.TryPop(out _);
                else if (conditions.All(c => c == true) && SetEnv().Match(line) is { Success: true } set
                    && !set.Groups[1].Value.Equals("PATH", StringComparison.OrdinalIgnoreCase))
                    // Підстановка в кнопках однопрохідна, тому вкладені змінні розгортаються тут.
                    Set.Variables[set.Groups[1].Value] =
                        ButtonCommand.ExpandVariables(set.Groups[2].Value, Set, Environment.GetEnvironmentVariable);
            }
        }

        public void ReadUserCommands()
        {
            var config = Resolve(root, "Usercmd.ini");
            var text = config == null ? null : TryRead(config, "Usercmd.ini");
            if (text == null) return;
            var section = "";
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith('[')) section = line.Trim('[', ']');
                else if (line.StartsWith("cmd=openbar ", StringComparison.OrdinalIgnoreCase))
                    openBar.TryAdd(section, line["cmd=openbar ".Length..].Trim().Trim('"'));
            }
        }

        // Перемикач панелей буває самою командою em_* або параметром лаунчера («ButtonBar eXtended.exe» em_bar1>1),
        // тоді дія без клавіш-модифікаторів — секція «ім’я__1».
        string? BarSwitch(string command, string parameters)
        {
            var key = command.StartsWith("em_", StringComparison.OrdinalIgnoreCase) ? command : parameters.Trim();
            if (!key.StartsWith("em_", StringComparison.OrdinalIgnoreCase)) return null;
            return openBar.GetValueOrDefault(key + "__1") ?? openBar.GetValueOrDefault(key);
        }

        public string ImportRoot(string name)
        {
            var path = Resolve(root, name);
            if (path != null) return ImportBar(path)?.Id ?? "";
            Skipped.Add($"{name}: панель не знайдено");
            return "";
        }

        ButtonBarDefinition? ImportBar(string path)
        {
            var id = Path.GetRelativePath(root, path).Replace('/', '\\');
            if (bars.TryGetValue(id, out var existing)) return existing;
            var text = TryRead(path, id);
            if (text == null) return null;

            var bar = new ButtonBarDefinition { Id = id, Name = Path.GetFileNameWithoutExtension(path) };
            // Реєструється до кнопок: панелі посилаються одна на одну по колу.
            bars.Add(id, bar);
            Set.Bars.Add(bar);

            var values = Section(text);
            int.TryParse(values.GetValueOrDefault("Buttoncount"), out var count);
            var folder = Path.GetDirectoryName(path)!;
            // Порожні кнопки не мають ключів, тому їх кількість відома лише з Buttoncount; межа — від зіпсованого файлу.
            for (int i = 1; i <= Math.Min(count, MaxButtons); i++)
            {
                string Value(string key) => values.GetValueOrDefault(key + i, "").Trim();
                var button = Button(bar, folder, i, Value);
                if (button == null) continue;
                if (button.Kind == ButtonKind.Separator && (bar.Buttons.Count == 0 || bar.Buttons[^1].Kind == ButtonKind.Separator))
                    continue;
                bar.Buttons.Add(button);
            }
            if (bar.Buttons.Count > 0 && bar.Buttons[^1].Kind == ButtonKind.Separator) bar.Buttons.RemoveAt(bar.Buttons.Count - 1);
            return bar;
        }

        BarButton? Button(ButtonBarDefinition bar, string folder, int number, Func<string, string> value)
        {
            var command = value("cmd");
            if (command.Length == 0) return new BarButton { Kind = ButtonKind.Separator };
            if (command == "-2") return null;

            var menu = value("menu");
            var admin = false;
            var quotes = command.Length - command.TrimStart('"').Length;
            if (command[quotes..].StartsWith('*'))
            {
                admin = true;
                command = command[..quotes] + command[quotes..].TrimStart('*');
            }
            var bare = command.Trim('"').Trim();
            var label = menu.Length > 0 ? menu : FileName(bare);

            void Report(string reason) =>
                Skipped.Add($"{bar.Id}: {(label.Length > 0 ? label : "кнопка " + number)} — {reason}");

            var switched = BarSwitch(bare, value("param"));
            if (switched != null) bare = switched;

            var word = bare.Split(' ', 2)[0];
            if (InternalCommand().IsMatch(bare) || InternalWords.Contains(word))
            {
                Report($"внутрішня команда TC {word}");
                return null;
            }

            var button = new BarButton
            {
                Title = menu,
                Icon = Anchor(value("button"), icon: true),
                RunAsAdmin = admin,
                WorkingDirectory = value("path"),
            };

            if (word.Equals("cd", StringComparison.OrdinalIgnoreCase) && bare.Length > 2)
            {
                var target = bare[2..].Trim().Trim('"');
                if (target.StartsWith(@"\\\", StringComparison.Ordinal))
                {
                    Report("віртуальний каталог плагіна TC");
                    return null;
                }
                button.Kind = ButtonKind.Folder;
                button.Target = target;
                if (menu.Length == 0) button.Title = FileName(target);
                return button;
            }

            if (bare.EndsWith(".bar", StringComparison.OrdinalIgnoreCase))
            {
                var file = ButtonCommand.ExpandVariables(bare, Set, Environment.GetEnvironmentVariable);
                var path = Resolve(folder, file) ?? Resolve(root, file);
                var child = path == null ? null : ImportBar(path);
                if (child == null)
                {
                    Report($"панель {bare} не знайдено");
                    return null;
                }
                button.Kind = ButtonKind.Bar;
                button.WorkingDirectory = "";
                button.Target = child.Id;
                if (menu.Length == 0) button.Title = child.Name;
                return button;
            }

            button.Kind = ButtonKind.Launch;
            button.Target = Anchor(command, icon: false);
            if (menu.Length == 0) button.Title = Path.GetFileNameWithoutExtension(label);

            var arguments = value("param");
            // «%%ІМ’Я%%» у TC передає програмі %ІМ’Я%, яке вона розгортає сама; тут змінну підставляє кнопка.
            foreach (var name in Set.Variables.Keys)
                arguments = arguments.Replace($"%%{name}%%", $"%{name}%", StringComparison.OrdinalIgnoreCase);
            button.Arguments = arguments;

            var unsupported = Unsupported(arguments);
            if (unsupported.Length > 0) Report($"параметр {unsupported} не підтримується");
            return button;
        }

        string Unsupported(string arguments)
        {
            if (arguments.StartsWith('?')) return "?";
            // Спершу прибираються змінні, щоб %R% чи %DATE% не прочиталися як параметри TC.
            var rest = Variable().Replace(arguments, m =>
                m.Groups[1].Length > 1 || Set.Variables.ContainsKey(m.Groups[1].Value) ? " " : m.Value);
            return string.Join(" ", TcParameter().Matches(rest).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase));
        }

        // Відносний значок чи команда з каталогу TC прив’язуються до %COMMANDER_PATH%.
        string Anchor(string text, bool icon)
        {
            var bare = text.TrimStart('"');
            if (bare.Length == 0 || bare.StartsWith('\\') || bare.StartsWith('/') || bare.Contains('%')
                || (bare.Length > 1 && bare[1] == ':'))
                return text;

            var file = bare.TrimEnd('"');
            if (icon)
            {
                var comma = file.LastIndexOf(',');
                if (comma > 0 && int.TryParse(file[(comma + 1)..], out _)) file = file[..comma];
            }
            var found = Resolve(root, file) != null;
            // Команда без лапок може мати аргументи після шляху.
            for (int space = file.IndexOf(' '); !found && !icon && space > 0; space = file.IndexOf(' ', space + 1))
                found = Resolve(root, file[..space].TrimEnd('"')) != null;
            return found ? text[..(text.Length - bare.Length)] + @"%COMMANDER_PATH%\" + bare : text;
        }

        string? TryRead(string path, string name)
        {
            try
            {
                return Decode(File.ReadAllBytes(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Skipped.Add($"{name}: файл не прочитано ({e.Message})");
                return null;
            }
        }
    }

    // Наявний файл за шляхом із «\» без огляду на регістр; повертає справжнє написання імен.
    static string? Resolve(string directory, string file)
    {
        if (file.Length == 0 || file.IndexOf('\0') >= 0) return null;
        try
        {
            var full = Path.GetFullPath(file.Replace('\\', Path.DirectorySeparatorChar), directory);
            var current = Path.GetPathRoot(full)!;
            var parts = full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                var next = Directory.EnumerateFileSystemEntries(current)
                    .FirstOrDefault(e => string.Equals(Path.GetFileName(e), part, StringComparison.OrdinalIgnoreCase));
                if (next == null) return null;
                current = next;
            }
            return File.Exists(current) ? current : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    static string Decode(byte[] bytes)
    {
        var (encoding, bom) = bytes switch
        {
            [0xFF, 0xFE, ..] => (Encoding.Unicode, 2),
            [0xFE, 0xFF, ..] => (Encoding.BigEndianUnicode, 2),
            [0xEF, 0xBB, 0xBF, ..] => (Encoding.UTF8, 3),
            _ => (CodePagesEncodingProvider.Instance.GetEncoding(1251)!, 0),
        };
        return encoding.GetString(bytes, bom, bytes.Length - bom);
    }

    static Dictionary<string, string> Section(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var inside = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) inside = line.Equals("[Buttonbar]", StringComparison.OrdinalIgnoreCase);
            else if (inside && line.IndexOf('=') is > 0 and var at)
                values.TryAdd(line[..at].TrimEnd(), line[(at + 1)..]);
        }
        return values;
    }

    // Ім’я без каталогу; шляхи TC мають «\», тож Path.GetFileName поза Windows не годиться.
    static string FileName(string path)
    {
        var trimmed = path.TrimEnd('\\', '"');
        return trimmed[(trimmed.LastIndexOf('\\') + 1)..];
    }

    [GeneratedRegex(@"^((cm|em|mm)_|-?\d+$|\$\d+$)", RegexOptions.IgnoreCase)]
    private static partial Regex InternalCommand();

    [GeneratedRegex(@"^SetEnv\s+/EV\s+(\w+)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SetEnv();

    [GeneratedRegex(@"^If\s+%SYSINFO_OSARCH%\s*=\s*(32|64)\s+Then$", RegexOptions.IgnoreCase)]
    private static partial Regex ArchCondition();

    // Однолітерне «%X%», за яким іде P, N, T чи S, — це два параметри, а не змінна (як у ButtonCommand).
    [GeneratedRegex(@"%([A-Za-z_$]\w+|[A-Za-z](?=%(?![PNTSpnts])))%")]
    private static partial Regex Variable();

    // Параметри TC, яких не вміє ButtonCommand: списки файлів і частини імені.
    [GeneratedRegex(@"%([WUwu]?[LlFfDd]|[OoEeMRrC])")]
    private static partial Regex TcParameter();
}
