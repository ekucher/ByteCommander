using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace ByteCommander.Core.Vfs;

/// <summary>Розбір відповіді PROPFIND (207 Multi-Status).</summary>
static class WebDavXml
{
    public const string PropFind =
        """<?xml version="1.0" encoding="utf-8"?><propfind xmlns="DAV:"><prop><resourcetype/><getcontentlength/><getlastmodified/></prop></propfind>""";

    static readonly XNamespace Dav = "DAV:";

    /// <summary>Запис <paramref name="path"/> і його прямі нащадки.</summary>
    /// <exception cref="IOException">Відповідь не описує запитаний шлях.</exception>
    public static (VfsEntry Self, List<VfsEntry> Children) Read(Stream xml, string path)
    {
        // DTD заборонено (типове), розмір обмежено: відповідь приходить від сервера, якому не обов'язково довіряти.
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { MaxCharactersInDocument = 64 * 1024 * 1024 });
        var items = XDocument.Load(reader).Descendants(Dav + "response")
            .Select(Parse).Where(i => i.Segments != null).Select(i => (Segments: i.Segments!, i.Entry, i.TypeKnown)).ToList();
        var wanted = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Зворотний проксі може переписати початок шляху: тоді «сам запис» — найкоротший у відповіді.
        var self = items.FirstOrDefault(i => i.Segments.SequenceEqual(wanted, StringComparer.Ordinal));
        if (self.Segments == null) self = items.OrderBy(i => i.Segments.Length).FirstOrDefault();
        if (self.Segments == null) throw new IOException($"{path}: порожня відповідь сервера.");
        var children = items.Where(i => i.Segments.Length == self.Segments.Length + 1
                                        && i.Segments.Take(self.Segments.Length).SequenceEqual(self.Segments, StringComparer.Ordinal))
            .ToList();
        // Каталог, прийнятий за файл, видалився б рекурсивним DELETE разом із вмістом.
        foreach (var item in children.Append(self))
            if (!item.TypeKnown) throw new IOException($"{path}: сервер не повідомив тип «{item.Entry.Name}».");
        return (self.Entry with { Name = wanted.Length > 0 ? wanted[^1] : "" }, children.Select(i => i.Entry).ToList());
    }

    static (string[]? Segments, VfsEntry Entry, bool TypeKnown) Parse(XElement response)
    {
        var href = response.Element(Dav + "href")?.Value;
        if (string.IsNullOrEmpty(href)) return (null, default!, false);
        // href буває повною адресою або лише шляхом.
        if (href.IndexOf("://", StringComparison.Ordinal) is var scheme && scheme > 0 && href.IndexOf('/') == scheme + 1)
            href = new Uri(href).AbsolutePath;
        var segments = href.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();

        var properties = response.Elements(Dav + "propstat")
            .Where(p => p.Element(Dav + "status")?.Value.Contains(" 200", StringComparison.Ordinal) != false)
            .SelectMany(p => p.Elements(Dav + "prop")).Elements().ToList();
        XElement? Property(string name) => properties.FirstOrDefault(e => e.Name == Dav + name);

        var type = Property("resourcetype");
        bool directory = type?.Element(Dav + "collection") != null;
        long size = long.TryParse(Property("getcontentlength")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : 0;
        var modified = DateTimeOffset.TryParse(Property("getlastmodified")?.Value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var m) ? m.UtcDateTime : default;
        return (segments, new VfsEntry(segments.Length > 0 ? segments[^1] : "", directory, directory ? 0 : size, modified, false), type != null);
    }

    /// <summary>Чи можна показати ім'я: зі слешем чи «..» воно стало б іншим шляхом.</summary>
    public static bool IsPlainName(VfsEntry entry) =>
        entry.Name is not ("" or "." or "..") && !entry.Name.Contains('/') && !entry.Name.Any(char.IsControl);
}
