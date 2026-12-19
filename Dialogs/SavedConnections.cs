using ByteCommander.Core.Vfs;

namespace ByteCommander.Dialogs;

/// <summary>Збережене підключення для меню дисків і палітри команд.</summary>
public sealed record SavedConnection(string Name, string Location, bool IsShare)
{
    public static IReadOnlyList<SavedConnection> From(ConnectionCatalog catalog) =>
        catalog.Items.Select(TryServer).OfType<SavedConnection>()
            .Concat(catalog.Shares?.Items.Select(s => new SavedConnection(s.Name, s.Path, true)) ?? [])
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    static SavedConnection? TryServer(ConnectionProfile profile)
    {
        try
        {
            return new SavedConnection(profile.Name, profile.ToPath().ToString(), false);
        }
        catch (FormatException)
        {
            return null; // зіпсований вручну запис у settings.json не повинен ламати меню
        }
    }
}
