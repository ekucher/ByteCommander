using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>Теки синхронізації Nextcloud серед пунктів бокової панелі Провідника.</summary>
public static class CloudFolders
{
    public static IReadOnlyList<(string Title, string Path)> Nextcloud() => Nextcloud(ExplorerFolders.Read());

    internal static IReadOnlyList<(string Title, string Path)> Nextcloud(IEnumerable<ExplorerFolder> folders) => folders
        .Where(f => f.Icon?.Contains("nextcloud", StringComparison.OrdinalIgnoreCase) == true && !string.IsNullOrWhiteSpace(f.Target))
        .Select(f => (Title: string.IsNullOrWhiteSpace(f.Name) ? "Nextcloud" : f.Name, Path: f.Target!))
        .DistinctBy(f => f.Path.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase)
        .OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase)
        .ToList();
}
