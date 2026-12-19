using Microsoft.Win32;

namespace ByteCommander.Services;

/// <summary>
/// Теки синхронізації Nextcloud, які клієнт показує в боковій панелі Провідника. Читається лише реєстр поточного
/// користувача, без звернення до самих тек.
/// </summary>
public static class CloudFolders
{
    /// <summary>Пункт простору імен Провідника: назва, значок і тека, на яку він веде.</summary>
    internal readonly record struct ShellFolder(string? Name, string? Icon, string? Target);

    const string Entries = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace";

    public static IReadOnlyList<(string Title, string Path)> Nextcloud() => Nextcloud(Read());

    internal static IReadOnlyList<(string Title, string Path)> Nextcloud(IEnumerable<ShellFolder> folders) => folders
        .Where(f => f.Icon?.Contains("nextcloud", StringComparison.OrdinalIgnoreCase) == true && !string.IsNullOrWhiteSpace(f.Target))
        .Select(f => (Title: string.IsNullOrWhiteSpace(f.Name) ? "Nextcloud" : f.Name, Path: f.Target!))
        .DistinctBy(f => f.Path.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase)
        .OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    static List<ShellFolder> Read()
    {
        var result = new List<ShellFolder>();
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
            System.Diagnostics.Trace.TraceWarning("Хмарні теки з реєстру не прочитано: " + ex.Message);
        }
        return result;
    }
}
