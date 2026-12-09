namespace ByteCommander.Core.Operations;

/// <summary>Вид імені, яке перевіряється: один сегмент (ім’я файлу чи каталогу) або відносний шлях з роздільниками.</summary>
public enum NameKind
{
    /// <summary>Ім’я одного елемента каталогу: без «\» і «/».</summary>
    Segment,

    /// <summary>Відносний шлях, де «\» і «/» розділяють сегменти (наприклад, для створення вкладених каталогів).</summary>
    RelativePath,
}

/// <summary>Результат перевірки імені: <see cref="Ok"/> або короткий текст причини українською у <see cref="Error"/>.</summary>
public sealed record NameCheck(bool Ok, string? Error);

/// <summary>
/// Перевірка імені, яке користувач вводить для перейменування, створення файлу чи каталогу.
/// Чиста функція: без доступу до диска й без залежностей від платформи.
/// </summary>
/// <remarks>
/// Кінцеві крапка й пробіл у сегменті ДОЗВОЛЕНІ: програма підтримує такі імена через точні шляхи <c>\\?\</c>
/// (Platform/Windows/ExactPath.cs, ExactNames.cs), тому відхиляти їх тут не можна.
/// </remarks>
public static class NameValidator
{
    const string SeparatorChars = "\\/";
    const string ForbiddenChars = "<>\"|?*:";

    static readonly HashSet<string> ReservedBaseNames = BuildReservedNames();

    /// <summary>Перевіряє <paramref name="name"/> як <paramref name="kind"/>; повертає <see cref="NameCheck"/> з причиною відмови.</summary>
    public static NameCheck Validate(string? name, NameKind kind)
    {
        if (string.IsNullOrWhiteSpace(name)) return Fail("Ім’я не може бути порожнім.");

        if (kind == NameKind.Segment)
        {
            if (name.IndexOfAny(SeparatorChars.ToCharArray()) >= 0)
                return Fail("Ім’я не може містити роздільник «\\» або «/».");
            return CheckSegment(name);
        }

        foreach (var segment in name.Split(SeparatorChars.ToCharArray()))
        {
            var check = CheckSegment(segment);
            if (!check.Ok) return check;
        }
        return Ok();
    }

    /// <summary>Перевірка одного сегмента, який уже не містить роздільників.</summary>
    static NameCheck CheckSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
            return Fail("Порожній елемент шляху: зайвий роздільник «\\» або «/».");

        // «.», «..», «...» і подібні: посилання на каталоги, а не імена. «..» вивело б за межі батьківського каталогу.
        if (segment.All(c => c is '.' or ' '))
            return Fail($"Ім’я «{segment}» не можна використати: це посилання на каталог.");

        foreach (var c in segment)
        {
            if (c < ' ') return Fail("Ім’я містить керівний символ.");
            if (ForbiddenChars.Contains(c)) return Fail($"Ім’я містить недопустимий символ «{c}».");
        }

        // Windows вважає зарезервованою назву до першої крапки й без пробілів перед нею: «nul.txt», «Com1» теж.
        var baseName = segment.Split('.')[0].TrimEnd(' ');
        if (ReservedBaseNames.Contains(baseName))
            return Fail($"«{baseName}» — зарезервована назва Windows.");

        return Ok();
    }

    static HashSet<string> BuildReservedNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL" };
        for (var i = 1; i <= 9; i++)
        {
            names.Add("COM" + i);
            names.Add("LPT" + i);
        }
        return names;
    }

    static NameCheck Ok() => new(true, null);

    static NameCheck Fail(string error) => new(false, error);
}
