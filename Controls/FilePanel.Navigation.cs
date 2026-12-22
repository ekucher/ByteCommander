using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander.Controls;

// Поки триває повільний перехід, у панелі ще старий список, але користувач уже має на увазі новий каталог.
public partial class FilePanel
{
    /// <summary>Каталог, у який переходить панель, ще не прочитано.</summary>
    public bool IsNavigating => nav is { IsNavigating: true };

    /// <summary>
    /// Елемент, над яким можна діяти: під курсором. Під час переходу — немає, як і цілей (<see cref="GetTargets"/>) та
    /// елемента під мишею, тож жодна дія не зачепить файл зі старого списку.
    /// </summary>
    public FileItem? CurrentItem => IsNavigating ? null : Selected;

    /// <summary>Елемент під курсором незалежно від переходу: для самого показу списку.</summary>
    FileItem? Selected => List.SelectedItem as FileItem;

    /// <summary>Збережені вкладки без тих, яких уже немає; диск, що не встиг відповісти, вкладку не забирає.</summary>
    static List<string> OpenableTabs(IEnumerable<string> tabs) =>
        BriefWait.Existing(tabs.Where(p => !string.IsNullOrWhiteSpace(p)),
            static p => Core.Vfs.VfsPath.IsRemote(p) || Drives.IsNetwork(p) || LocalPaths.DirectoryExists(p) || LocalPaths.InArchive(p));
}
