using System.Windows.Interop;
using System.Windows.Threading;
using ByteCommander.Controls;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander;

// Команди з архівами: копіювання назовні, перегляд, відкриття й заборона змін усередині.
sealed partial class FileCommands
{
    /// <summary>Дії, які змінюють вміст або потребують справжнього шляху чи оболонки Windows.</summary>
    static readonly HashSet<string> NotInArchive =
    [
        "file.edit", "file.new", "file.move", "file.rename", "file.mkdir", "file.delete", "file.delete.permanent",
        "archive.pack", "clipboard.copy", "clipboard.cut", "clipboard.paste", "search.files", "compare.files",
        "compare.folders", "file.properties", "panel.folder.properties", "panel.context.menu", "terminal.open", "explorer.open",
    ];

    readonly DownloadedArchives downloaded = new(TimeSpan.FromMinutes(10));
    DispatcherTimer? sweeper;

    /// <summary>Раз на хвилину прибирає завантажені архіви, які вже не відкриті в жодній вкладці.</summary>
    void StartSweeping()
    {
        if (sweeper != null) return;
        sweeper = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        sweeper.Tick += (_, _) => _ = downloaded.Sweep(
            new[] { active(), other() }.SelectMany(p => p.Tabs.Select(t => t.Location).Append(p.CurrentPath)).ToList(), DateTime.Now);
        sweeper.Start();
    }

    FolderBrowser? folders;

    /// <summary>Спільний для обох панелей; вікно входу належить головному вікну.</summary>
    FolderBrowser Folders => folders ??= new(new NetworkLogon(() => new WindowInteropHelper(owner).Handle,
        saved: path => catalog.Shares?.CredentialFor(path)));

    public PanelSources PanelSources => new(archives,
        item => _ = item.IsRemote ? OpenFromServer(item, RemoteOpen.Run) : OpenFromArchive(item, view: false), remote, item => TryVerify(item) || TryPreview(item),
        downloaded.OriginOf,
        Folders);

    /// <summary>Обгортає команди: усередині архіву (він лише для читання) замість змін — пояснення.</summary>
    public Dictionary<string, Action> Guard(Dictionary<string, Action> actions)
    {
        foreach (var (id, run) in actions.ToList())
        {
            if (!NotInArchive.Contains(id)) continue;
            actions[id] = () =>
            {
                bool blocked = LocalPaths.InArchive(active().CurrentPath)
                               || (id == "compare.folders" && LocalPaths.InArchive(other().CurrentPath));
                if (blocked) showToast("Усередині архіву ця дія недоступна: спершу скопіюйте файли (F5)");
                else run();
            };
        }
        var view = actions["file.view"];
        actions["file.view"] = () =>
        {
            if (active().CurrentItem is not { IsArchiveEntry: true } item) view();
            else if (!item.IsDirectory) _ = OpenFromArchive(item, view: true);
        };
        return GuardNavigation(GuardShareList(GuardRemote(actions)), () => active().IsNavigating, () => other().IsNavigating, showToast);
    }

    /// <summary>Файл з архіву — у тимчасовий каталог, далі перегляд або програма за типом.</summary>
    async Task OpenFromArchive(FileItem item, bool view)
    {
        if (!LocalPaths.TrySplitArchive(item.FullPath, out var archive, out var inner)) return;
        if (!view && LaunchPolicy.NeedsConfirmation(item.Name)
            && !Prompts.Confirm(owner, "Запуск з архіву", $"Запустити «{item.Name}» з архіву?\nФайли з чужих архівів можуть бути небезпечними.", "Запустити", dangerous: true))
            return;
        try
        {
            var dir = ArchiveTemp.NewDirectory();
            var parent = inner[..Math.Max(0, inner.LastIndexOf('/'))];
            if (!await RunOperation("Розпакування", (op, ct) => op.Extract(archives, archive, [inner], parent, dir, ct), toast: false)) return;
            var file = Path.Combine(dir, item.Name);
            if (!LocalPaths.FileExists(file)) return;
            if (view) openViewer(file, ViewerMode.View);
            else ShellLauncher.ShellOpen(file, dir);
        }
        catch (Exception ex)
        {
            Prompts.Error(owner, ex.Message);
        }
    }

    /// <summary>F5 і «Розпакувати» на записах архіву.</summary>
    void ExtractTargets(List<FileItem> targets, string source, string dest)
    {
        if (!LocalPaths.TrySplitArchive(source, out var archive, out var baseDir)) return;
        if (RefuseServer(dest)) return;
        var selected = targets.Select(t => baseDir.Length == 0 ? t.Name : baseDir + "/" + t.Name).ToList();
        // Один файл і шлях не до каталогу — це нове ім’я, як і при звичайному копіюванні.
        string? newName = null;
        if (targets is [{ IsDirectory: false }] && !dest.EndsWith('\\') && !dest.EndsWith('/') && !LocalPaths.DirectoryExists(dest))
        {
            newName = Path.GetFileName(dest);
            dest = Path.GetDirectoryName(dest)!;
        }
        _ = RunOperation("Розпакування", (op, ct) => op.Extract(archives, archive, selected, baseDir, dest, ct, newName));
    }

    /// <summary>true — призначення лежить усередині архіву, записати туди не можна (про це вже повідомлено).</summary>
    bool RefuseArchiveDestination(string dest)
    {
        if (!LocalPaths.TrySplitArchive(dest, out _, out var inner)) return false;
        // «C:\x.zip» без «\» — сам файл архіву (напр. ім’я для пакування), а не його вміст.
        if (inner.Length == 0 && !dest.EndsWith('\\') && !dest.EndsWith('/')) return false;
        Prompts.Error(owner, "Архіви відкриваються лише для читання: записати в архів не можна.");
        return true;
    }
}
