using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Search;

/// <summary>Пошук тексту у вмісті файлів одного джерела.</summary>
sealed class ContentSearch(FileSource source, IReadOnlyList<Encoding> legacyEncodings, string text, long maxBytes, Action<SearchSkip> skipped)
{
    const int BufferSize = 1 << 16;

    /// <summary>Скільки байтів завантажено із сервера.</summary>
    public long Downloaded { get; private set; }

    /// <param name="listed">Запис із переліку. Сервер окремо про розмір не питають: це ще один обмін на кожен файл.</param>
    public async Task<bool> IsInAsync(string path, VfsEntry? listed, CancellationToken ct)
    {
        try
        {
            // На диску розмір із переліку може бути застарілим, поки файл хтось пише.
            var file = source.IsRemote && listed != null ? listed : await source.StatAsync(path, ct).ConfigureAwait(false);
            if (file == null) return false;
            if (file.Size > maxBytes)
            {
                skipped(new(path, SearchSkipReason.TooLarge));
                return false;
            }
            // Нуль із сервера — це й порожній файл, і невідомий розмір (WebDAV без довжини, посилання на недоступне), тож читається.
            var content = await source.OpenReadAsync(path, ct).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                if (source.IsRemote) Downloaded += content.Length;
                return await IsInAsync(content, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or ConnectionLostException))
        {
            // Недоступний, заблокований чи пошкоджений файл не є збігом і не повинен зупиняти пошук.
            skipped(new(path, SearchSkipReason.Unreadable, ex.Message));
            return false;
        }
    }

    async Task<bool> IsInAsync(Stream content, CancellationToken ct)
    {
        var (found, detected) = await ScanAsync(content, Encoding.UTF8, detectBom: true, ct).ConfigureAwait(false);
        if (found) return true;
        if (text.All(c => c < 128)) return false;
        if (detected != null && (detected is not UTF8Encoding || await HasUtf8BomAsync(content, ct).ConfigureAwait(false))) return false;
        foreach (var enc in legacyEncodings)
            if ((await ScanAsync(content, enc, detectBom: false, ct).ConfigureAwait(false)).Found) return true;
        return false;
    }

    /// <summary>Шукає від початку потоку. <c>Detected</c> — кодування, яким файл прочитано; null, якщо тексту в ньому немає.</summary>
    async Task<(bool Found, Encoding? Detected)> ScanAsync(Stream content, Encoding encoding, bool detectBom, CancellationToken ct)
    {
        content.Position = 0;
        using var reader = new StreamReader(content, encoding, detectBom, BufferSize, leaveOpen: true);
        var buf = new char[BufferSize];
        string carry = "";
        int n;
        Encoding? detected = null;
        while ((n = await reader.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            // StreamReader змінює CurrentEncoding лише якщо знайшов BOM (UTF-8 з BOM, UTF-16, UTF-32).
            detected = reader.CurrentEncoding;
            var chunk = carry + new string(buf, 0, n);
            if (chunk.Contains(text, StringComparison.OrdinalIgnoreCase)) return (true, detected);
            int keep = Math.Min(chunk.Length, text.Length - 1);
            carry = chunk[^keep..];
        }
        return (false, detected);
    }

    static async Task<bool> HasUtf8BomAsync(Stream content, CancellationToken ct)
    {
        var b = new byte[3];
        content.Position = 0;
        return await content.ReadAtLeastAsync(b, b.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false) == 3 && b.AsSpan().SequenceEqual(Encoding.UTF8.Preamble);
    }
}
