using System.Text;

namespace ByteCommander.Core.ButtonBars;

/// <summary>Стан панелей на момент натискання кнопки; у каталогах-джерелах лише локальні шляхи.</summary>
public sealed record PanelContext(string Directory, string? CurrentName, IReadOnlyList<string> SelectedNames, string OtherDirectory);

/// <summary>Що саме запустити.</summary>
public sealed record LaunchRequest(string FileName, string Arguments, string WorkingDirectory, bool RunAsAdmin);

/// <summary>Підстановка змінних і параметрів кнопки.</summary>
public static class ButtonCommand
{
    /// <summary>Замінює %ІМ’Я% власною змінною чи змінною середовища; невідоме лишає як є.</summary>
    public static string ExpandVariables(string text, ButtonBarSet set, Func<string, string?> environment) =>
        Expand(text, set, environment, null);

    /// <param name="dropped">Повні шляхи перетягнутих на кнопку файлів; null — звичайне натискання.</param>
    /// <param name="fileExists">Потрібен, щоб відділити програму від аргументів у команді без лапок.</param>
    public static LaunchRequest Build(BarButton button, ButtonBarSet set, PanelContext panel,
        IReadOnlyList<string>? dropped, Func<string, string?> environment, Func<string, bool> fileExists)
    {
        var (program, inline) = Split(ExpandVariables(button.Target, set, environment).Trim(), fileExists);
        var arguments = button.Arguments;
        string expanded;
        if (dropped is { Count: > 0 })
        {
            // Перетягнуті файли замінюють параметри з %: інакше вийшла б суміш файлів панелі й перетягнутих.
            // Їх дописано після розгортання: % в іменах файлів — дані, а не змінні.
            var files = string.Join(" ", dropped.Select(Quote));
            expanded = HasPlaceholder(arguments, set, environment) ? files
                : Join(Expand(arguments, set, environment, null), files);
        }
        else expanded = Expand(arguments, set, environment, panel);
        var directory = ExpandVariables(button.WorkingDirectory, set, environment).Trim().Trim('"');
        if (directory.Length == 0) directory = panel.Directory;
        return new LaunchRequest(program, Join(inline, expanded), directory, button.RunAsAdmin);
    }

    static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + " " + b;

    static bool HasPlaceholder(string arguments, ButtonBarSet set, Func<string, string?> environment)
    {
        var probe = new PanelContext("\u0001", "\u0001", ["\u0001"], "\u0001");
        return Expand(arguments, set, environment, probe).Contains('\u0001');
    }

    // Один прохід: підставлене значення вдруге не розгортається, тож % в іменах файлів нічого не ламає.
    static string Expand(string text, ButtonBarSet set, Func<string, string?> environment, PanelContext? panel)
    {
        var result = new StringBuilder();
        // Останній %P/%T/%N без лапок і де він стоїть у result — щоб доклеїти до нього наступний параметр.
        string? previous = null;
        int previousStart = 0, previousEnd = -1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c != '%' || i + 1 == text.Length) { result.Append(c); continue; }

            int end = text.IndexOf('%', i + 1);
            if (end > i + 1)
            {
                var name = text[(i + 1)..end];
                // «%P%S» — два параметри, а «%P%\x» — змінна P.
                bool parameters = panel != null && name.Length == 1 && IsPlaceholder(name[0])
                    && end + 1 < text.Length && IsPlaceholder(text[end + 1]);
                if (!parameters && (set.Variables.TryGetValue(name, out var value) || (value = environment(name)) != null))
                {
                    result.Append(value);
                    i = end;
                    continue;
                }
                // Невідома змінна лишається цілою: інакше %NOPE% прочиталося б як параметр %N.
                if (name.Length > 1 && name.All(x => char.IsAsciiLetterOrDigit(x) || x == '_'))
                {
                    result.Append(text, i, end - i + 1);
                    i = end;
                    continue;
                }
            }

            char next = text[i + 1];
            if (panel != null && IsPlaceholder(next))
            {
                // %P%N, %T%N, %P%S — суміжні параметри дають один шлях і беруться в лапки разом.
                string glued = "";
                if (previous != null && previousEnd == result.Length)
                {
                    glued = previous;
                    result.Length = previousStart;
                }
                int start = result.Length;
                char kind = char.ToUpperInvariant(next);
                if (kind == 'S')
                {
                    result.Append(Names(panel, glued, text, i, result));
                    previous = null;
                }
                else
                {
                    var raw = glued + kind switch
                    {
                        'P' => WithSeparator(panel.Directory),
                        'T' => WithSeparator(panel.OtherDirectory),
                        _ => panel.CurrentName ?? "",
                    };
                    result.Append(Format(raw, text, i, result));
                    (previous, previousStart, previousEnd) = (raw, start, result.Length);
                }
                i++;
            }
            else result.Append(c);
        }
        return result.ToString();
    }

    static bool IsPlaceholder(char c) => char.ToUpperInvariant(c) is 'P' or 'N' or 'T' or 'S';

    static string WithSeparator(string directory) =>
        directory.Length == 0 || directory.EndsWith('\\') ? directory : directory + "\\";

    static string Format(string value, string text, int at, StringBuilder result)
    {
        if (!InsideQuotes(result)) return Argument(value);
        // «"%P"»: кінцевий \ перед лапкою користувача подвоюється, щоб не екранувати її для CommandLineToArgvW.
        bool closes = at + 2 < text.Length && text[at + 2] == '"';
        return closes && value.EndsWith('\\') ? value + "\\" : value;
    }

    // Лапки рахуються так, як їх бачить cmd: усередині них & | < > ^ не виконуються.
    static bool InsideQuotes(StringBuilder result)
    {
        int count = 0;
        for (int i = 0; i < result.Length; i++)
            if (result[i] == '"') count++;
        return count % 2 == 1;
    }

    // %S — виділені (або поточний), з префіксом %P/%T — повні шляхи кожного.
    static string Names(PanelContext panel, string prefix, string text, int at, StringBuilder result)
    {
        var names = panel.SelectedNames.Count > 0 ? panel.SelectedNames
            : panel.CurrentName == null ? [] : [panel.CurrentName];
        if (names.Count == 0) return Format(prefix, text, at, result);
        // Усередині лапок користувача власні лапки закрили б їхні.
        if (InsideQuotes(result)) return string.Join(" ", names.Select(n => prefix + n));
        return string.Join(" ", names.Select(n => Argument(prefix + n)));
    }

    // Пробіли ділять аргументи для CommandLineToArgvW, а & | < > ^ ( ) , ; = — ще й команди й аргументи для cmd
    // (.bat/.cmd запускаються через cmd /c): в лапках вони — звичайні символи імені.
    static string Argument(string value) => value.AsSpan().IndexOfAny(" \t&|<>^(),;=") >= 0 ? Quote(value) : value;

    // «C:\dir\» у лапках: кінцевий \ перед лапкою треба подвоїти, інакше він її екранує.
    static string EndQuote(string value) => value.EndsWith('\\') ? "\\\"" : "\"";

    public static string Quote(string value) => "\"" + value + EndQuote(value);

    static (string Program, string Arguments) Split(string command, Func<string, bool> fileExists)
    {
        if (command.StartsWith('"'))
        {
            // TC-панелі трапляються з подвоєними лапками: ""C:\a b\x.exe"".
            var trimmed = command.TrimStart('"');
            int close = trimmed.IndexOf('"');
            return close < 0 ? (trimmed, "") : (trimmed[..close], trimmed[close..].TrimStart('"').Trim());
        }
        if (fileExists(command)) return (command, "");
        for (int space = command.IndexOf(' '); space > 0; space = command.IndexOf(' ', space + 1))
            if (fileExists(command[..space])) return (command[..space], command[(space + 1)..].Trim());
        int first = command.IndexOf(' ');
        return first < 0 ? (command, "") : (command[..first], command[(first + 1)..].Trim());
    }
}
