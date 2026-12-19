using Microsoft.Win32;

namespace ByteCommander.Platform.Windows;

/// <summary>Пункт простору імен Провідника: назва, значок і тека, на яку він веде.</summary>
public readonly record struct ExplorerFolder(string? Name, string? Icon, string? Target);

/// <summary>
/// Пункти, додані програмами в бокову панель Провідника. Читається лише реєстр поточного користувача, без
/// звернення до самих тек.
/// </summary>
public static class ExplorerFolders
{
    const string Entries = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace";

    public static IReadOnlyList<ExplorerFolder> Read()
    {
        var result = new List<ExplorerFolder>();
        try
        {
            using var entries = Registry.CurrentUser.OpenSubKey(Entries);
            foreach (var id in entries?.GetSubKeyNames() ?? [])
            {
                using var folder = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID\" + id);
                if (folder == null) continue;
                using var icon = folder.OpenSubKey("DefaultIcon");
                using var bag = folder.OpenSubKey(@"Instance\InitPropertyBag");
                result.Add(new(folder.GetValue(null) as string, icon?.GetValue(null) as string,
                    bag?.GetValue("TargetFolderPath") as string));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            System.Diagnostics.Trace.TraceWarning("Пункти Провідника з реєстру не прочитано: " + ex.Message);
        }
        return result;
    }
}
