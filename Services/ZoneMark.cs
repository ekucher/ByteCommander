namespace ByteCommander.Services;

/// <summary>
/// Позначка «з інтернету» (потік Zone.Identifier). Файли з позначеного архіву мають її успадкувати: інакше
/// SmartScreen і «Захищений перегляд» Office не попередять про програму чи документ, розпаковані із завантаженого архіву.
/// </summary>
static class ZoneMark
{
    const string StreamName = ":Zone.Identifier";
    const int MaxLength = 64 * 1024;

    /// <summary>Вміст позначки <paramref name="archive"/>; null — позначки немає (або її не вдалося прочитати).</summary>
    public static byte[]? Read(string archive)
    {
        try
        {
            using var input = SharedFile.OpenShared(archive + StreamName);
            if (input.Length is 0 or > MaxLength) return null;
            var mark = new byte[input.Length];
            input.ReadExactly(mark);
            return mark;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Поставити позначку на розпакований файл. Де потоків немає (FAT32, exFAT), файл лишається без неї, як у Провіднику.</summary>
    public static void Apply(byte[]? mark, string file)
    {
        if (mark == null) return;
        try
        {
            using var output = new FileStream(file + StreamName, FileMode.Create, FileAccess.Write);
            output.Write(mark);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // носій не зберігає іменованих потоків: розпакування через це не зриваємо
        }
    }
}
