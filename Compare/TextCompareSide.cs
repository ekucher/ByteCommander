using System.Text;
using ByteCommander.Services;

namespace ByteCommander.Compare;

/// <summary>
/// Одна сторона порівняння: файл, його рядки з власними переносами й кодування (з BOM чи без),
/// щоб незмінений файл зберігся байт у байт так само.
/// </summary>
internal sealed class TextCompareSide
{
    public required string Path { get; set; }
    /// <summary>Адреса на сервері, якщо <see cref="Path"/> — завантажена копія: зміни в ній на сервер не потрапили б.</summary>
    public string? Origin { get; init; }
    public bool ReadOnly => Origin != null;
    /// <summary>Шлях, відомий користувачеві.</summary>
    public string Shown => Origin ?? Path;
    public TextLines Text { get; private set; } = new();
    public Encoding Encoding { get; set; } = new UTF8Encoding(false);
    /// <summary>Байти файлу, як їх прочитано (поки сторону не змінено) — для перевірки «файли однакові».</summary>
    byte[] original = Array.Empty<byte>();
    public bool Dirty { get; private set; }
    /// <summary>Стан файлу, коли його читали або востаннє записали.</summary>
    FileStamp? stamp;
    /// <summary>Користувач погодився змінювати файл попри атрибут «Лише читання».</summary>
    bool overReadOnly;
    /// <summary>Частину байтів (своїх чи перенесених) не вдалося прочитати: збереження записало б не їх.</summary>
    public bool Lossy { get; private set; }

    public static TextCompareSide Load(string path, string? origin = null)
    {
        var stamp = FileStamp.Of(path);
        var bytes = File.ReadAllBytes(path);
        var (text, enc) = TextEncodings.Decode(bytes);
        return new TextCompareSide
        {
            Path = path,
            Origin = origin,
            Encoding = enc,
            Text = TextLines.Parse(text),
            original = bytes,
            stamp = stamp,
            Lossy = !TextEncodings.IsLossless(bytes, enc),
        };
    }

    public void MarkDirty() => Dirty = true;

    /// <summary>Поточний вміст у байтах: незмінений — як на диску, змінений — як буде збережено.</summary>
    public byte[] CurrentBytes() => Dirty ? TextEncodings.Encode(Text.Join(), Encoding) : original;

    public void MarkLossy() => Lossy = true;

    public PendingText Pending() => new(Path, Text.Join(), Encoding, stamp, Lossy, overReadOnly);

    public void MarkSaved(SavedText saved)
    {
        Encoding = saved.Encoding;
        Dirty = false;
        stamp = saved.Stamp;
        Lossy = false;
        overReadOnly = saved.OverReadOnly;
        original = TextEncodings.Encode(Text.Join(), Encoding);
    }

    /// <summary>Більші файли порівнюються лише побайтно (без порядкового вигляду).</summary>
    const long MaxTextBytes = 64L * 1024 * 1024;

    public static bool IsBinaryOrHuge(string path)
    {
        var fi = new FileInfo(path);
        if (fi.Length > MaxTextBytes) return true;
        using var fs = SharedFile.OpenShared(path);
        var head = new byte[(int)Math.Min(fi.Length, 8192)];
        int n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return TextEncodings.LooksBinary(head.AsSpan(0, n));
    }

    /// <summary>Розміри двох файлів у байтах.</summary>
    public static (long Left, long Right) Sizes(string leftPath, string rightPath) =>
        (new FileInfo(leftPath).Length, new FileInfo(rightPath).Length);
}
