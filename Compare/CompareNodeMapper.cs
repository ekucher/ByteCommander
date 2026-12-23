using ByteCommander.Core.Compare;

namespace ByteCommander.Compare;

/// <summary>Перетворює результат порівняння каталогів (FolderEntry) на вузли планувальника копіювання.</summary>
public static class CompareNodeMapper
{
    public static CompareNode ToNode(FolderEntry e, bool toRight) => new(
        e.RelativePath,
        e.IsDirectory,
        OnSource: (toRight ? e.Left : e.Right) != null,
        Differs: e.Status is not (EntryStatus.Same or EntryStatus.NotCompared or EntryStatus.Uncertain),
        TargetNewer: toRight ? e.RightNewer : e.LeftNewer,
        Children: e.Children.Select(c => ToNode(c, toRight)).ToList(),
        // Імена, що різняться лише регістром, на цьому комп’ютері злилися б в один файл.
        Incomplete: e.Error != null || e.Status == EntryStatus.NameConflict)
    {
        OnTarget = (toRight ? e.Right : e.Left) != null,
        IsLink = e.IsLink || e.Left?.IsLink == true || e.Right?.IsLink == true,
    };
}
