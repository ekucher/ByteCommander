namespace ByteCommander.Services;

public enum ChangeKind { Text, Heading, Item }

/// <summary>Рядок списку змін: абзац, заголовок розділу або пункт.</summary>
public sealed record ChangeLine(ChangeKind Kind, string Text);

/// <summary>Зміни однієї версії.</summary>
public sealed record ReleaseNotes(string Version, string Date, IReadOnlyList<ChangeLine> Lines);

/// <summary>Список змін із <c>CHANGELOG.md</c>, вбудованого в програму: працює без мережі й відповідає саме цій версії.</summary>
public static class Changelog
{
    /// <summary>Версії від найновішої.</summary>
    public static IReadOnlyList<ReleaseNotes> Load()
    {
        using var stream = typeof(Changelog).Assembly.GetManifestResourceStream("CHANGELOG.md")!;
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Розуміє лише те, що є у файлі: «## версія — дата», «**заголовок**», «- пункт» і абзаци; `код` — без лапок.</summary>
    public static IReadOnlyList<ReleaseNotes> Parse(string markdown)
    {
        var releases = new List<ReleaseNotes>();
        List<ChangeLine>? lines = null;
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var title = line[3..].Split(" — ", 2);
                releases.Add(new(title[0].Trim(), title.Length > 1 ? title[1].Trim() : "", lines = []));
            }
            // До першої версії — вступ для тих, хто редагує файл.
            else if (lines != null && line.Length > 0) lines.Add(LineOf(line.Replace("`", "")));
        }
        return releases;
    }

    static ChangeLine LineOf(string line) =>
        line.StartsWith("- ", StringComparison.Ordinal) ? new(ChangeKind.Item, line[2..].Trim())
        : line.Length > 4 && line.StartsWith("**", StringComparison.Ordinal) && line.EndsWith("**", StringComparison.Ordinal)
            ? new(ChangeKind.Heading, line[2..^2])
            : new(ChangeKind.Text, line);
}
