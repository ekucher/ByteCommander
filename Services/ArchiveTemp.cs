using System.Diagnostics;

namespace ByteCommander.Services;

/// <summary>
/// Тимчасові копії файлів з архівів (перегляд і відкриття). Це може бути розшифрований вміст, тому
/// каталог процесу видаляється при виході, а залишки аварійно завершених процесів — при наступному запуску.
/// </summary>
static class ArchiveTemp
{
    const string Prefix = "ByteCommander-arc-";

    static string ProcessRoot => Path.Combine(Path.GetTempPath(), Prefix + Environment.ProcessId);

    public static string NewDirectory() => Directory.CreateDirectory(Path.Combine(ProcessRoot, Guid.NewGuid().ToString("N"))).FullName;

    public static void Cleanup()
    {
        Delete(ProcessRoot);
        try
        {
            foreach (var dir in Directory.GetDirectories(Path.GetTempPath(), Prefix + "*"))
                if (int.TryParse(Path.GetFileName(dir)[Prefix.Length..], out var pid) && !IsRunning(pid))
                    Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // прибирання залишків не критичне
        }
    }

    static bool IsRunning(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static void Delete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // файл ще відкритий сторонньою програмою — приберемо наступного разу
        }
    }
}
