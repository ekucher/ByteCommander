using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ByteCommander.Services;

/// <summary>
/// Файл settings.json (ADR-0011): атомарний запис із попередньою версією в <c>.bak</c> і читання, яке не втрачає
/// даних. Нечитабельний файл відкладається поруч із позначкою часу, а налаштування беруться з уцілілих полів,
/// резервної копії чи типові; недоступний файл не перезаписується взагалі.
/// </summary>
sealed class SettingsFile(string path)
{
    const int ReadAttempts = 3;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        // Файл інколи правлять руками: коментар чи зайва кома не варті втрати налаштувань.
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Файл не прочитано й не відкладено: запис знищив би те, чого ми не бачили.</summary>
    bool readOnly;

    /// <summary>Вміст файлу придатний, тож він може стати резервною копією.</summary>
    bool healthy = true;

    string BackupPath => path + ".bak";

    /// <param name="problem">Що сказати користувачу; null — файл прочитано повністю або його ще немає.</param>
    public AppSettings Read(out string? problem)
    {
        problem = null;
        string text;
        try
        {
            text = ReadText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            readOnly = true;
            problem = $"Налаштування не прочиталися ({ex.Message}). Зміни цього запуску не зберігатимуться, щоб не зіпсувати файл:\n{path}";
            return new AppSettings();
        }

        var lost = new List<string>();
        if (Parse(text, lost) is { } settings)
        {
            if (lost.Count == 0) return settings;
            problem = $"Частину налаштувань не вдалося прочитати: {string.Join(", ", lost)}. Решту збережено.\n{SetAside()}";
            return settings;
        }

        var kept = SetAside();
        if (ReadBackup() is { } previous)
        {
            problem = $"Файл налаштувань пошкоджено. Відновлено попередню версію з резервної копії.\n{kept}";
            return previous;
        }
        problem = $"Файл налаштувань пошкоджено, резервної копії немає. Застосовано типові налаштування.\n{kept}";
        return new AppSettings();
    }

    /// <returns>null — збережено; інакше причина.</returns>
    public string? Write(AppSettings settings)
    {
        if (readOnly) return "Налаштування не зберігаються: файл не прочитався під час запуску.";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = JsonSerializer.Serialize(settings, Json);
            if (File.Exists(path))
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly)) return "Налаштування не збережено: файл лише для читання.";
                // Той самий вміст не витісняє попередню версію з резервної копії.
                if (healthy && ReadText(path) == json) return null;
                if (healthy) AtomicWrite.WriteViaTemp(BackupPath, tmp => File.Copy(path, tmp));
            }
            // Посилання на файл налаштувань (спільні між комп’ютерами) заміна не розриває.
            AtomicWrite.WriteViaTemp(path, tmp => WriteDurable(tmp, json), keepDestinationMetadata: true);
            healthy = true;
            return null;
        }
        // ArgumentException — число, якого немає в JSON (нескінченність у розмірах вікна).
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "Не вдалося зберегти налаштування: " + ex.Message;
        }
    }

    /// <summary>Дані мають бути на диску до перейменування: інакше після збою живлення під новим іменем лишилися б нулі.</summary>
    static void WriteDurable(string file, string text)
    {
        using var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(Encoding.UTF8.GetBytes(text));
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Файл на мить може тримати антивірус чи синхронізація, тому читання повторюється.</summary>
    static string ReadText(string file)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var reader = new StreamReader(SharedFile.OpenShared(file), Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (IOException ex) when (attempt < ReadAttempts && ex is not (FileNotFoundException or DirectoryNotFoundException))
            {
                Thread.Sleep(100);
            }
        }
    }

    AppSettings? ReadBackup()
    {
        try
        {
            return Parse(ReadText(BackupPath), []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // резервної копії немає або вона недоступна
        }
    }

    /// <summary>
    /// Копіює нечитабельний файл поруч: наступне збереження не повинно його знищити. Не вийшло — збереження вимикається.
    /// </summary>
    string SetAside()
    {
        healthy = false;
        var kept = $"{path}.broken-{DateTime.Now:yyyyMMdd-HHmmss}";
        try
        {
            File.Copy(path, kept, overwrite: true);
            return "Копія вихідного файлу: " + kept;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            readOnly = true;
            return $"Копію вихідного файлу зробити не вдалося ({ex.Message}), тому зміни не зберігатимуться.";
        }
    }

    /// <summary>null — це не JSON-об’єкт. Нечитабельні поля (напр., значення з новішої версії) потрапляють у <paramref name="lost"/>.</summary>
    static AppSettings? Parse(string text, List<string> lost)
    {
        try
        {
            if (JsonSerializer.Deserialize<AppSettings>(text, Json) is { } whole) return WithoutNulls(whole);
        }
        catch (JsonException)
        {
            // Нижче — поле за полем: одна помилка не повинна забрати всі налаштування.
        }

        var good = new JsonObject();
        try
        {
            if (JsonNode.Parse(text, documentOptions: Lenient) is not JsonObject root) return null;
            foreach (var (name, value) in root)
            {
                if (Fits(name, value)) good[name] = value?.DeepClone();
                else if (value is JsonArray items)
                {
                    var readable = items.Where(item => Fits(name, new JsonArray(item?.DeepClone()))).Select(item => item?.DeepClone()).ToArray();
                    good[name] = new JsonArray(readable);
                    lost.Add($"{name} ({items.Count - readable.Length} з {items.Count})");
                }
                else lost.Add(name);
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) // ArgumentException — повторені імена полів
        {
            return null;
        }
        return good.Deserialize<AppSettings>(Json) is { } settings ? WithoutNulls(settings) : null;
    }

    static bool Fits(string name, JsonNode? value)
    {
        try
        {
            new JsonObject { [name] = value?.DeepClone() }.Deserialize<AppSettings>(Json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>«"Bookmarks": null» — це «немає», а не привід упасти під час запуску.</summary>
    static AppSettings WithoutNulls(AppSettings s)
    {
        s.Left = Panel(s.Left);
        s.Right = Panel(s.Right);
        s.Bookmarks ??= [];
        s.CommandHistory ??= [];
        s.ToolbarOrder ??= [];
        s.Features ??= new();
        s.Shares ??= [];
        return s;
    }

    static PanelState Panel(PanelState? state)
    {
        state ??= new();
        state.Tabs ??= [];
        return state;
    }
}
