using System.Diagnostics;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Dialogs;

/// <summary>Відкриття файлу програмою Windows за асоціацією.</summary>
public static class ShellLauncher
{
    public static void ShellOpen(string path, string? workDir = null)
    {
        if (ExactPath.NeedsExact(path))
        {
            // Оболонка Windows відкрила б (чи запустила) інший файл — з тим самим ім’ям без крапки.
            Prompts.Error(null, $"«{Path.GetFileName(path)}»: файли з крапкою чи пробілом у кінці імені не можна відкрити "
                                + "програмою Windows. Перейменуйте файл (F2).");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = workDir ?? Path.GetDirectoryName(path) ?? "",
            });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1155) // немає асоціації
        {
            Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {path}"));
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) // скасовано користувачем
        {
        }
    }
}
