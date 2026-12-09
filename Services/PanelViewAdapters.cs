using ByteCommander.Core.Navigation;

namespace ByteCommander.Services;

/// <summary>Натуральне порівняння імен (як у Провіднику) — порт <see cref="PanelView{T}"/> на Win32.</summary>
public sealed class NaturalNameComparer : IComparer<string>
{
    public int Compare(string? x, string? y) => NativeMethods.StrCmpLogicalW(x ?? "", y ?? "");
}

/// <summary>Явний мапінг ключа сортування з налаштувань (<see cref="SortKey"/>) на ключ Core.</summary>
public static class SortKeyMap
{
    public static PanelSortKey ToPanel(this SortKey key) => key switch
    {
        SortKey.Ext => PanelSortKey.Ext,
        SortKey.Size => PanelSortKey.Size,
        SortKey.Date => PanelSortKey.Date,
        _ => PanelSortKey.Name,
    };

    public static SortKey ToSetting(this PanelSortKey key) => key switch
    {
        PanelSortKey.Ext => SortKey.Ext,
        PanelSortKey.Size => SortKey.Size,
        PanelSortKey.Date => SortKey.Date,
        _ => SortKey.Name,
    };
}
