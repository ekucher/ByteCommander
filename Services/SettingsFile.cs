using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ByteCommander.Services;

/// <summary>
/// Файл settings.json (ADR-0011): атомарний запис із попередньою версією в <c>.bak</c> і читання, яке не втрачає
/// даних. Нечитабельний файл відкладається поруч із позначкою часу, а налаштування беруться з уцілілих полів,
/// резервної копії чи типові; недоступний файл не перезаписується взагалі. Кілька відкритих вікон програми не
/// затирають змін одне одного: перед записом зміни цього вікна накладаються на поточний вміст файлу.
/// </summary>
/// <typeparam name="T">Модель налаштувань. Файл про неї не знає, тож залежність іде лише від моделі до файлу (AR-08).</typeparam>
/// <param name="mergedLists">
/// Списки, у яких різні вікна додають і прибирають окремі записи. Значення — поле, за яким запис у списку єдиний
/// (змінений у двох вікнах — лишається збережений останнім); null — змінений у двох вікнах лишається двома записами.
/// </param>
/// <param name="normalize">Приводить прочитане до придатного стану (напр., null замість списку).</param>
sealed class SettingsFile<T>(string path, IReadOnlyDictionary<string, string?> mergedLists, Action<T> normalize) where T : class, new()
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

    /// <summary>Наші налаштування під час читання чи останнього запису: різниця з ними — зміни саме цього вікна.</summary>
    JsonObject? baseline;

    string BackupPath => path + ".bak";

    /// <param name="problem">Що сказати користувачу; null — файл прочитано повністю або його ще немає.</param>
    public T Read(out string? problem)
    {
        var settings = ReadSettings(out problem);
        // Пошкоджений файл замінюється цілком, тож накладати зміни немає на що.
        baseline = healthy ? ToNode(settings) : null;
        return settings;
    }

    T ReadSettings(out string? problem)
    {
        problem = null;
        string text;
        try
        {
            text = ReadText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new T();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            readOnly = true;
            problem = $"Налаштування не прочиталися ({ex.Message}). Зміни цього запуску не зберігатимуться, щоб не зіпсувати файл:\n{path}";
            return new T();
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
        return new T();
    }

    /// <returns>null — збережено; інакше причина.</returns>
    public string? Write(T settings)
    {
        if (readOnly) return "Налаштування не зберігаються: файл не прочитався під час запуску.";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var mine = ToNode(settings);
            using var turn = Turn.Wait(path);
            var json = Merge(mine).ToJsonString(Json);
            if (File.Exists(path))
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly)) return "Налаштування не збережено: файл лише для читання.";
                // Той самий вміст не витісняє попередню версію з резервної копії.
                if (healthy && ReadText(path) == json)
                {
                    baseline = mine;
                    return null;
                }
                if (healthy) AtomicWrite.WriteViaTemp(BackupPath, tmp => File.Copy(path, tmp));
            }
            // Посилання на файл налаштувань (спільні між комп’ютерами) заміна не розриває.
            AtomicWrite.WriteViaTemp(path, tmp => WriteDurable(tmp, json), keepDestinationMetadata: true);
            healthy = true;
            baseline = mine;
            return null;
        }
        // ArgumentException — число, якого немає в JSON (нескінченність у розмірах вікна).
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "Не вдалося зберегти налаштування: " + ex.Message;
        }
    }

    static JsonObject ToNode(T settings) => JsonSerializer.SerializeToNode(settings, Json)!.AsObject();

    /// <summary>
    /// Зміни цього вікна поверх файлу, який могло переписати інше. Не змінене тут поле лишається таким, як у файлі
    /// (зокрема невідоме цій версії); змінене — наше; у списках підключень, шар і закладок додане й прибране тут
    /// накладається на список із файлу.
    /// </summary>
    JsonObject Merge(JsonObject mine)
    {
        if (baseline == null || ReadCurrent() is not { } result) return mine;
        foreach (var (name, value) in mine)
        {
            var before = baseline[name];
            if (JsonNode.DeepEquals(value, before) && result.ContainsKey(name)) continue;
            result[name] = mergedLists.TryGetValue(name, out var key) && (value, before, result[name]) is (JsonArray ours, JsonArray old, JsonArray theirs)
                ? MergeList(ours, old, theirs, key)
                : value?.DeepClone();
        }
        return result;
    }

    static JsonArray MergeList(JsonArray ours, JsonArray old, JsonArray theirs, string? key)
    {
        // Інше вікно списку не чіпало: беремо наш цілком, інакше загубилася б зміна порядку.
        if (JsonNode.DeepEquals(old, theirs)) return ours.DeepClone().AsArray();
        static bool Has(JsonArray list, JsonNode? item) => list.Any(x => JsonNode.DeepEquals(x, item));
        if (key != null)
        {
            string? Key(JsonNode? item) => (item as JsonObject)?[key] is JsonValue v && v.TryGetValue(out string? text) ? text : null;
            var mine = ours.Where(item => !Has(old, item)).ToList();
            var touched = mine.Concat(old.Where(item => !Has(ours, item))).Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new JsonArray(theirs.Where(item => !touched.Contains(Key(item))).Concat(mine).Select(item => item?.DeepClone()).ToArray());
        }
        var kept = theirs.Where(item => Has(ours, item) || !Has(old, item));
        var added = ours.Where(item => !Has(old, item) && !Has(theirs, item));
        return new JsonArray(kept.Concat(added).Select(item => item?.DeepClone()).ToArray());
    }

    /// <summary>Файл, як він є зараз; null — його немає або це вже не JSON.</summary>
    JsonObject? ReadCurrent()
    {
        try
        {
            var node = JsonNode.Parse(ReadText(path), documentOptions: Lenient) as JsonObject;
            _ = node?.Count; // повторені імена полів виявляються лише під час звернення
            return node;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Черга вікон програми до файлу: читання, злиття й запис — одна дія.</summary>
    sealed class Turn(Mutex mutex, bool owned) : IDisposable
    {
        public static Turn Wait(string path)
        {
            var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())), 0, 8);
            var mutex = new Mutex(false, @"Local\ByteCommander.settings." + id);
            try
            {
                // Інше вікно зависло посеред запису: краще записати без черги, ніж утратити зміни.
                return new Turn(mutex, mutex.WaitOne(TimeSpan.FromSeconds(3)));
            }
            catch (AbandonedMutexException)
            {
                return new Turn(mutex, true);
            }
        }

        public void Dispose()
        {
            if (owned) mutex.ReleaseMutex();
            mutex.Dispose();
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

    T? ReadBackup()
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
    T? Parse(string text, List<string> lost)
    {
        try
        {
            if (JsonSerializer.Deserialize<T>(text, Json) is { } whole) return Normalized(whole);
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
        return good.Deserialize<T>(Json) is { } settings ? Normalized(settings) : null;
    }

    T Normalized(T settings)
    {
        normalize(settings);
        return settings;
    }

    static bool Fits(string name, JsonNode? value)
    {
        try
        {
            new JsonObject { [name] = value?.DeepClone() }.Deserialize<T>(Json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
