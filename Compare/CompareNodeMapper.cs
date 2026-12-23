using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;
using ByteCommander.Services;

namespace ByteCommander.Compare;

/// <summary>Перетворює результат порівняння каталогів (FolderEntry) на вузли планувальника копіювання.</summary>
public static class CompareNodeMapper
{
    /// <param name="withServer">Один із боків — сервер.</param>
    /// <param name="fromServer">Копіюється із сервера на цей комп’ютер.</param>
    /// <param name="picked">Вибрані рядки: файл, про який невідомо, чи він відрізняється, копіюється, лише коли вибрано його самого.</param>
    /// <param name="inside">Вузол усередині вибраного каталогу.</param>
    public static CompareNode ToNode(FolderEntry e, bool toRight, bool withServer = false, bool fromServer = false,
        IReadOnlySet<FolderEntry>? picked = null, bool inside = false)
    {
        var source = toRight ? e.Left : e.Right;
        return new(
            e.RelativePath,
            e.IsDirectory,
            OnSource: source != null,
            Differs: e.Status is not (EntryStatus.Same or EntryStatus.NotCompared or EntryStatus.Uncertain)
                || (!e.IsDirectory && e.Status == EntryStatus.Uncertain && picked?.Contains(e) == true),
            TargetNewer: toRight ? e.RightNewer : e.LeftNewer,
            Children: e.Children.Select(c => ToNode(c, toRight, withServer, fromServer, picked, inside: true)).ToList(),
            Incomplete: e.Error != null || e.Status == EntryStatus.NameConflict || (source != null && !CanCopy(source, withServer, fromServer, inside)))
        {
            OnTarget = (toRight ? e.Right : e.Left) != null,
            IsLink = e.IsLink || e.Left?.IsLink == true || e.Right?.IsLink == true,
        };
    }

    static bool CanCopy(VfsEntry source, bool withServer, bool fromServer, bool inside) =>
        !(withServer && !source.IsDirectory && source.IsLink && inside)   // посилання всередині дерева рушій не копіює
        && !(fromServer && !FileOperation.IsLocalName(source.Name))
        && !(withServer && source.Name.EndsWith(PartialKey.Extension, StringComparison.OrdinalIgnoreCase));   // недопередане
}
