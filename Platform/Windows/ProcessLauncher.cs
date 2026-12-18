using System.ComponentModel;
using System.Diagnostics;

namespace ByteCommander.Platform.Windows;

/// <summary>Запуск програм і файлів з кнопок панелей через оболонку Windows.</summary>
public static class ProcessLauncher
{
    const int NoAssociation = 1155, Cancelled = 1223;

    /// <summary>
    /// Запустити <paramref name="fileName"/> (програму, документ, скрипт чи ярлик). Повертає null, якщо запущено
    /// або користувач сам відмовився (зокрема у вікні UAC), інакше — текст помилки для користувача.
    /// </summary>
    public static string? Start(string fileName, string arguments, string workingDirectory, bool runAsAdmin)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return "Не вказано, що запускати.";
        // Оболонка Windows узяла б інший файл чи каталог — з тим самим ім’ям без крапки.
        if (ExactPath.NeedsExact(fileName) || ExactPath.NeedsExact(workingDirectory))
            return $"Не вдалося запустити «{fileName}»: Windows не може працювати з іменами, "
                   + "що закінчуються крапкою чи пробілом. Перейменуйте файл або каталог (F2).";

        var directory = WorkingDirectoryFor(fileName, workingDirectory);
        try
        {
            var info = new ProcessStartInfo(fileName, arguments) { UseShellExecute = true, WorkingDirectory = directory };
            if (runAsAdmin) info.Verb = "runas";
            using var process = Process.Start(info);
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Cancelled)
        {
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == NoAssociation && !runAsAdmin)
        {
            return OpenWith(Path.GetFullPath(fileName, directory.Length > 0 ? directory : Environment.CurrentDirectory));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return Failure(fileName, ex);
        }
    }

    /// <summary>Заданий каталог, а якщо його не задано чи не існує — каталог програми (порожньо, якщо й він невідомий).</summary>
    internal static string WorkingDirectoryFor(string fileName, string workingDirectory)
    {
        if (Directory.Exists(workingDirectory)) return workingDirectory;
        var own = Path.IsPathFullyQualified(fileName) ? Path.GetDirectoryName(fileName) : null;
        return Directory.Exists(own) ? own : "";
    }

    /// <summary>Вікно «Відкрити за допомогою».</summary>
    static string? OpenWith(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "rundll32.exe"), $"shell32.dll,OpenAs_RunDLL {path}"));
            return null;
        }
        catch (Win32Exception ex)
        {
            return Failure(path, ex);
        }
    }

    static string Failure(string fileName, Exception ex) => $"Не вдалося запустити «{fileName}»: {ex.Message}";
}
