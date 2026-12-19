using ByteCommander.Platform.Windows;

namespace ByteCommander;

// Список шар сервера («\\nas»): лише для переходу, тож команди, що щось змінюють або потребують каталогу, вимкнено.
sealed partial class FileCommands
{
    static readonly HashSet<string> NotOnShareList =
    [
        "file.edit", "file.new", "file.copy", "file.move", "file.rename", "file.mkdir", "file.delete", "file.delete.permanent",
        "file.checksum.create", "archive.pack", "archive.unpack", "clipboard.copy", "clipboard.cut", "clipboard.paste",
        "search.files", "compare.folders", "file.properties", "panel.folder.properties", "terminal.open",
    ];

    static bool IsShareList(Controls.FilePanel panel) => UncPath.ServerOf(panel.CurrentPath) is not null;

    /// <summary>Обгортає команди: над списком шар замість дії — пояснення.</summary>
    Dictionary<string, Action> GuardShareList(Dictionary<string, Action> actions)
    {
        foreach (var (id, run) in actions.ToList())
        {
            if (!NotOnShareList.Contains(id)) continue;
            actions[id] = () =>
            {
                if (IsShareList(active()) || (id == "compare.folders" && IsShareList(other())))
                    showToast("Список шар сервера лише для переходу: спершу відкрийте шару");
                else run();
            };
        }
        return actions;
    }

    /// <summary>true — призначенням вказано сам сервер, а не каталог на шарі (про це вже повідомлено).</summary>
    bool RefuseShareListDestination(string dest)
    {
        if (UncPath.ServerOf(dest) is null) return false;
        Dialogs.Prompts.Error(owner, "Записати в корінь сервера не можна: вкажіть шару.");
        return true;
    }
}
