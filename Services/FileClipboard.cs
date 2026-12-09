using System.Collections.Specialized;
using System.IO;
using System.Windows;

namespace ByteCommander.Services;

/// <summary>
/// Тонка обгортка над буфером обміну WPF для файлів: формати FileDrop + «Preferred DropEffect»
/// (2 = перемістити, 5 = копіювати). Без власного стану.
/// </summary>
internal static class FileClipboard
{
    const string DropEffectFormat = "Preferred DropEffect";

    /// <summary>Чи містить буфер список файлів (буфер зайнятий іншим процесом — вважаємо, що ні).</summary>
    public static bool CanPaste()
    {
        try { return Clipboard.ContainsFileDropList(); }
        catch { return false; }
    }

    /// <summary>Кладе файли в буфер. Кидає виняток, якщо буфер зайнятий — показ помилки лишається на UI.</summary>
    public static void SetFiles(IReadOnlyList<string> paths, bool cut)
    {
        var sc = new StringCollection();
        sc.AddRange(paths.ToArray());
        var data = new DataObject();
        data.SetFileDropList(sc);
        data.SetData(DropEffectFormat, new MemoryStream(DropEffect(cut)));
        Clipboard.SetDataObject(data, true);
    }

    /// <summary>Файли з буфера й ознака «перемістити»; null — буфер без файлів або недоступний.</summary>
    public static (string[] Files, bool Move)? TryGetFiles()
    {
        try
        {
            if (!Clipboard.ContainsFileDropList()) return null;
            var files = Clipboard.GetFileDropList().Cast<string>().ToArray();
            bool move = false;
            if (Clipboard.GetData(DropEffectFormat) is MemoryStream ms && ms.Length >= 4)
            {
                var b = new byte[4];
                ms.Read(b, 0, 4);
                move = IsMove(b);
            }
            return (files, move);
        }
        catch
        {
            // буфер зайнятий або дані пошкоджені — вставляти нічого
            return null;
        }
    }

    /// <summary>Очищає буфер; помилку ігноруємо.</summary>
    public static void TryClear()
    {
        try { Clipboard.Clear(); }
        catch
        {
            // буфер зайнятий — очищення не критичне
        }
    }

    /// <summary>Кладе текст у буфер; false — буфер недоступний.</summary>
    public static bool TrySetText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch
        {
            // буфер зайнятий — тихо пропускаємо, тост не показуємо
            return false;
        }
    }

    internal static byte[] DropEffect(bool cut) => BitConverter.GetBytes(cut ? 2 : 5);

    internal static bool IsMove(ReadOnlySpan<byte> effect) => (BitConverter.ToInt32(effect) & 2) != 0;
}
