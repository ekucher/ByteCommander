using System.Text.Json;
using ByteCommander.Core.ButtonBars;

namespace ByteCommander.Services;

/// <summary>
/// Файл панелей кнопок: поруч із програмою (переїжджає разом із флешкою), а якщо туди не можна писати — в %APPDATA%.
/// Запис атомарний, попередній вміст лишається в .bak.
/// </summary>
public sealed class ButtonBarStore
{
    const string FileName = "buttonbars.json";

    readonly string readPath;
    readonly Lock queue = new();
    Task<string?> last = Task.FromResult<string?>(null);
    bool readOnly;

    public ButtonBarStore() : this(AppContext.BaseDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ByteCommander"))
    {
    }

    public ButtonBarStore(string programDirectory, string dataDirectory)
    {
        var portable = Path.Combine(programDirectory, FileName);
        var roaming = Path.Combine(dataDirectory, FileName);
        if (CanWrite(programDirectory))
        {
            FilePath = readPath = File.Exists(portable) || !File.Exists(roaming) ? portable : roaming;
        }
        else
        {
            // Захищений каталог: набір із нього читаємо, а зміни пишемо у свою копію.
            FilePath = roaming;
            readPath = File.Exists(roaming) || !File.Exists(portable) ? roaming : portable;
        }
    }

    public string FilePath { get; }

    /// <param name="problem">Що сказати користувачу, якщо файл не прочитався.</param>
    public ButtonBarSet Load(out string? problem)
    {
        problem = null;
        try
        {
            return File.Exists(readPath) ? ButtonBarSet.Parse(File.ReadAllText(readPath)) : new ButtonBarSet();
        }
        catch (NotSupportedException ex)
        {
            readOnly = true;
            problem = ex.Message + " Зміни панелей не зберігатимуться.";
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Пошкоджений файл відкладаємо: наступне збереження не повинно його знищити.
            var broken = FilePath + ".broken";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(broken)!);
                File.Copy(readPath, broken, overwrite: true);
                problem = $"Панелі кнопок не прочиталися ({ex.Message}). Копію збережено: {broken}";
            }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
            {
                readOnly = true;
                problem = $"Панелі кнопок не прочиталися ({ex.Message}). Зміни не зберігатимуться.";
            }
        }
        return new ButtonBarSet();
    }

    /// <summary>Записує знімок набору поза UI-потоком; записи йдуть по черзі.</summary>
    public Task<string?> SaveAsync(ButtonBarSet set)
    {
        var json = set.ToJson();
        lock (queue)
        {
            return last = last.ContinueWith(_ => Write(json), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Дочекатися записів перед виходом.</summary>
    public void Flush()
    {
        lock (queue) last.Wait(TimeSpan.FromSeconds(5));
    }

    /// <returns>null — збережено; інакше причина.</returns>
    public string? Save(ButtonBarSet set) => Write(set.ToJson());

    string? Write(string json)
    {
        if (readOnly) return "Панелі кнопок не зберігаються: файл не прочитався.";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", overwrite: true);
            AtomicWrite.WriteViaTemp(FilePath, tmp => File.WriteAllText(tmp, json));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "Не вдалося зберегти панелі кнопок: " + ex.Message;
        }
    }

    /// <summary>Чи є файл: для поділу команди кнопки на програму й аргументи.</summary>
    public static bool FileExists(string path) => path.Length > 0 && File.Exists(path);

    public static bool IsDirectory(string path) => Directory.Exists(path);

    static bool CanWrite(string directory)
    {
        var probe = Path.Combine(directory, $".{Guid.NewGuid():N}.bctmp");
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
