using System.Text;

namespace ByteCommander.Services;

/// <summary>Що з’ясовано про файл перед показом. <paramref name="Head"/> порожня, якщо файл завеликий для редактора.</summary>
/// <param name="LooksBinary">За початком файл схожий на двійковий (для режиму перегляду).</param>
public sealed record ViewerProbe(long Length, byte[] Head, bool LooksBinary)
{
    public bool TooLargeForEditor { get; init; }
}

/// <summary>
/// Документ переглядача / редактора: шлях, кодування, ознаки змін і стан файлу на диску.
/// Без UI: вікно лише показує те, що тут вирахувано.
/// </summary>
public sealed class ViewerDocument(string path, bool edit)
{
    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".ico", ".tif", ".tiff", ".webp" };

    /// <summary>Скільки байтів з початку великого файлу читається для розпізнавання.</summary>
    const int HeadBytes = 64 * 1024;

    /// <summary>До цього розміру текст відкривається в TextBox (і в редакторі); більші — віртуально.</summary>
    public const int MaxTextBoxBytes = 8 * 1024 * 1024;

    public string Path { get; set; } = path;
    public Encoding Encoding { get; private set; } = new UTF8Encoding(false);
    /// <summary>Кодування обрав користувач: автовизначення його вже не змінює.</summary>
    public bool EncodingChosen { get; private set; }
    public bool Dirty { get; private set; }
    /// <summary>Частину байтів не вдалося прочитати: збереження їх змінило б.</summary>
    public bool Lossy { get; private set; }
    /// <summary>Користувач погодився змінювати файл попри атрибут «Лише читання».</summary>
    bool overReadOnly;
    /// <summary>Стан файлу, коли редактор читав або востаннє записав його.</summary>
    public FileStamp? LoadedStamp { get; private set; }

    public static bool IsImage(string path) => ImageExt.Contains(System.IO.Path.GetExtension(path));

    /// <summary>
    /// Розмір і початок файлу. Кодування, якщо його не обрано вручну, тут визначається лише попередньо, за
    /// початком; остаточне дає <see cref="LoadText"/> або <see cref="DetectFromContent"/>.
    /// У редакторі завеликий файл не читається взагалі.
    /// </summary>
    public ViewerProbe Probe()
    {
        var length = new FileInfo(Path).Length;
        if (edit && length > MaxTextBoxBytes) return new ViewerProbe(length, [], false) { TooLargeForEditor = true };

        var head = ReadHead((int)Math.Min(length, HeadBytes));
        if (!EncodingChosen) Encoding = TextEncodings.Detect(head, truncated: length > head.Length);
        return new ViewerProbe(length, head, TextEncodings.LooksBinary(head));
    }

    /// <summary>
    /// Для віртуального перегляду тексту, що вміщується в <see cref="MaxTextBoxBytes"/> (стеження за малим файлом):
    /// кодування за всім вмістом, якщо його не обрано вручну. Більший файл лишається з визначеним за початком.
    /// </summary>
    public Encoding DetectFromContent()
    {
        if (!EncodingChosen && new FileInfo(Path).Length <= MaxTextBoxBytes)
            Encoding = TextEncodings.Detect(ReadHead(MaxTextBoxBytes), truncated: false);
        return Encoding;
    }

    /// <summary>
    /// Увесь файл (яким він є зараз, навіть якщо виріс після <see cref="Probe"/>) як текст. Якщо кодування не обрано вручну,
    /// воно визначається за прочитаним вмістом. У редакторі позначає, чи все прочитано без втрат.
    /// </summary>
    /// <exception cref="IOException">У редакторі: файл уже завеликий, щоб завантажити його цілком.</exception>
    public string LoadText()
    {
        // До читання: зміна, що трапиться посеред нього, теж буде помічена під час збереження.
        var stamp = FileStamp.Of(Path);
        // Один зайвий байт показує, що файл не вміщується: обрізаний текст редагувати не можна.
        var bytes = ReadHead(MaxTextBoxBytes + 1);
        bool truncated = bytes.Length > MaxTextBoxBytes;
        if (truncated)
        {
            if (edit) throw new IOException("Файл виріс і став завеликим для вбудованого редактора.");
            bytes = bytes[..MaxTextBoxBytes];
        }
        LoadedStamp = stamp;
        // Не за початком: кирилиця в 1251 може траплятися лише далі.
        if (!EncodingChosen) Encoding = TextEncodings.Detect(bytes, truncated);
        var text = TextEncodings.Decode(bytes, Encoding);
        Lossy = edit && !TextEncodings.IsLossless(bytes, Encoding);
        return text;
    }

    /// <summary>Користувач обрав кодування.</summary>
    /// <returns>true — треба перечитати файл (незбережених змін немає).</returns>
    public bool ChooseEncoding(Encoding encoding)
    {
        Encoding = encoding;
        EncodingChosen = true;
        return !Dirty;
    }

    /// <returns>true — документ щойно став зміненим.</returns>
    public bool MarkEdited()
    {
        if (!edit || Dirty) return false;
        Dirty = true;
        return true;
    }

    public PendingText Pending(string text) => new(Path, text, Encoding, LoadedStamp, Lossy, overReadOnly);

    public void MarkSaved(SavedText saved)
    {
        LoadedStamp = saved.Stamp;
        Lossy = false;
        overReadOnly = saved.OverReadOnly;
        Encoding = saved.Encoding;
        EncodingChosen = true;
        Dirty = false;
    }

    byte[] ReadHead(int limit)
    {
        using var fs = SharedFile.OpenShared(Path);
        // За розміром уже відкритого файлу: дописане пізніше змінить стан, і збереження перепитає.
        int count = (int)Math.Min(fs.Length, limit);
        var buf = new byte[count];
        int read = fs.ReadAtLeast(buf, count, throwOnEndOfStream: false);
        return read < count ? buf[..read] : buf;
    }
}
