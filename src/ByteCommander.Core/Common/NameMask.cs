using System.IO.Enumeration;

namespace ByteCommander.Core.Common;

/// <summary>Маски імен файлів: розбір рядка масок і перевірка імені.</summary>
public static class NameMask
{
    /// <summary>"*.txt; *.log" → ["*.txt","*.log"]. Маска без * і ? шукається як підрядок.</summary>
    public static string[] SplitMasks(string s)
    {
        var parts = s.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(m => m == "*.*" ? "*" : m)
            .Select(m => m.IndexOfAny(new[] { '*', '?' }) < 0 ? $"*{m}*" : m)
            .ToArray();
        return parts.Length == 0 ? new[] { "*" } : parts;
    }

    public static bool MatchAny(string[] masks, string name)
    {
        foreach (var m in masks)
            if (FileSystemName.MatchesSimpleExpression(m, name, ignoreCase: true)) return true;
        return false;
    }
}
