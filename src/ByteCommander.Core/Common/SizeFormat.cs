namespace ByteCommander.Core.Common;

/// <summary>Форматування розмірів і кількостей для показу користувачу.</summary>
public static class SizeFormat
{
    static readonly string[] Units = { "Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ" };

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} Б";
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < Units.Length - 1) { v /= 1024; i++; }
        return v >= 100 ? $"{v:0} {Units[i]}" : $"{v:0.#} {Units[i]}";
    }

    /// <summary>Українська множина: 1 файл, 2 файли, 5 файлів.</summary>
    public static string Plural(long n, string one, string few, string many)
    {
        n = Math.Abs(n) % 100;
        var n1 = n % 10;
        if (n > 10 && n < 20) return many;
        if (n1 > 1 && n1 < 5) return few;
        if (n1 == 1) return one;
        return many;
    }

    public static string Count(long n, string one, string few, string many) => $"{n} {Plural(n, one, few, many)}";

    public static string Describe(IReadOnlyList<string> names) =>
        names.Count == 1 ? $"«{names[0]}»" : Count(names.Count, "об’єкт", "об’єкти", "об’єктів");
}
