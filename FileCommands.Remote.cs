using System.Windows;
using ByteCommander.Core.Archives;
using ByteCommander.Core.Vfs;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander;

// Команди із серверами: підключення, перегляд і редагування віддалених файлів, заборона локальних дій.
sealed partial class FileCommands
{
    /// <summary>Дії, яким потрібен локальний файл або оболонка Windows.</summary>
    static readonly HashSet<string> NotOnServer =
    [
        "archive.pack", "archive.unpack", "clipboard.copy", "clipboard.cut", "compare.files",
        "compare.folders", "file.properties", "panel.folder.properties", "panel.context.menu", "terminal.open", "explorer.open",
    ];

    /// <summary>Редагування, зміни з яких ще не на сервері.</summary>
    int openEdits;

    static bool IsRemote(string path) => VfsPath.IsRemote(path);

    ConnectionManager Connections => remote.Connections;

    /// <summary>Обгортає команди: у панелі сервера замість локальних дій — пояснення.</summary>
    Dictionary<string, Action> GuardRemote(Dictionary<string, Action> actions)
    {
        foreach (var (id, run) in actions.ToList())
        {
            if (!NotOnServer.Contains(id)) continue;
            actions[id] = () =>
            {
                bool blocked = IsRemote(active().CurrentPath) || (id == "compare.folders" && IsRemote(other().CurrentPath));
                if (blocked) showToast("На сервері ця дія недоступна: спершу скопіюйте файли (F5)");
                else run();
            };
        }
        var view = actions["file.view"];
        actions["file.view"] = () =>
        {
            if (active().CurrentItem is not { IsRemote: true } item) view();
            else if (!item.IsDirectory) _ = OpenFromServer(item, RemoteOpen.View);
        };
        var edit = actions["file.edit"];
        actions["file.edit"] = () =>
        {
            if (active().CurrentItem is not { IsRemote: true } item) edit();
            else if (!item.IsDirectory) _ = OpenFromServer(item, RemoteOpen.Edit);
        };
        return actions;
    }

    /// <summary>Менеджер підключень; вибраний сервер відкривається в новій вкладці активної панелі.</summary>
    public void Connect(Func<Controls.FilePanel> panel)
    {
        if (ConnectionsDialog.Show(owner, catalog) is not { } request) return;
        // Без введеного пароля профіль і збережений секрет знайдуться за шляхом, а вже введений у сесії не забудеться.
        if (request.Profile is { } profile && request.Password != null) Connections.Use(profile, request.Password, request.SavePassword);
        panel().NewTab(request.Share?.Path ?? request.Profile!.ToPath().ToString());
        panel().FocusList();
    }

    public void Disconnect()
    {
        var panel = active();
        if (!IsRemote(panel.CurrentPath))
        {
            showToast("Активна панель не на сервері");
            return;
        }
        Connections.Disconnect(VfsPath.Parse(panel.CurrentPath));
        panel.Navigate(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        panel.FocusList();
    }

    /// <returns>true — закривати застосунок не можна: є незбережені на сервер зміни (про це вже повідомлено).</returns>
    public bool RefuseExit()
    {
        if (openEdits == 0) return false;
        Prompts.Error(owner, "Спершу закрийте редактори файлів із сервера, щоб зміни встигли завантажитися.");
        return true;
    }

    enum RemoteOpen { View, Edit, Run }

    /// <summary>Переглянути чи редагувати файл сервера, якого в панелі немає (результат пошуку).</summary>
    public void OpenFromServer(string path, ViewerMode mode) =>
        _ = OpenFromServer(new FileItem { Name = VfsPath.Parse(path).Name, FullPath = path }, mode == ViewerMode.Edit ? RemoteOpen.Edit : RemoteOpen.View);

    async Task OpenFromServer(FileItem item, RemoteOpen mode)
    {
        var panel = active();
        // Архів відкривається в панелі, а не запускається, тож підтвердження для нього зайве.
        bool browse = mode == RemoteOpen.Run && ArchivePath.IsArchiveName(item.Name);
        if (mode == RemoteOpen.Run && !browse && LaunchPolicy.NeedsConfirmation(item.Name)
            && !Prompts.Confirm(owner, "Запуск із сервера", $"Завантажити й запустити «{item.Name}»?\nФайли з чужих серверів можуть бути небезпечними.", "Запустити", dangerous: true))
            return;
        if (browse && downloaded.Find(item.FullPath, item.Size, item.Modified, DateTime.Now) is { } copy)
        {
            panel.Navigate(copy);
            return;
        }
        try
        {
            var dir = mode == RemoteOpen.Edit ? RemoteEdit.NewDirectory() : ArchiveTemp.NewDirectory();
            var edit = new RemoteEdit { RemotePath = item.FullPath, LocalPath = Path.Combine(dir, RemoteEdit.LocalName(item.Name)) };
            // Стан на сервері — ДО завантаження: чужу зміну під час нього помітить перевірка перед збереженням.
            if (mode == RemoteOpen.Edit) await edit.SnapshotAsync(Connections, CancellationToken.None);
            if (!await RunOperation("Завантаження", (op, ct) => op.TransferRemote(Connections, [edit.RemotePath], edit.LocalPath, false, ct), toast: false)
                || !LocalPaths.FileExists(edit.LocalPath))
                return;
            switch (mode)
            {
                case RemoteOpen.View:
                    openViewer(edit.LocalPath, ViewerMode.View);
                    break;
                case RemoteOpen.Run when browse:
                    // Архів відкривається в панелі, а не сторонньою програмою.
                    downloaded.Add(dir, item.FullPath, edit.LocalPath, item.Size, item.Modified, DateTime.Now);
                    StartSweeping();
                    panel.Navigate(edit.LocalPath);
                    break;
                case RemoteOpen.Run:
                    ShellLauncher.ShellOpen(edit.LocalPath, dir);
                    break;
                default:
                    edit.Downloaded();
                    openEdits++;
                    openViewer(edit.LocalPath, ViewerMode.Edit).Closed += async (_, _) => await FinishEdit(edit);
                    break;
            }
        }
        catch (Exception ex)
        {
            Prompts.Error(owner, ex.Message);
        }
    }

    async Task FinishEdit(RemoteEdit edit)
    {
        // Локальну копію змін видаляємо лише після успішної перевірки, що змін немає, або після рішення користувача.
        bool keep = true;
        try
        {
            if (!edit.LocalChanged)
            {
                keep = false;
                return;
            }
            var name = VfsPath.Parse(edit.RemotePath).Name;
            if (!Prompts.Confirm(owner, "Редагування на сервері", $"Зберегти зміни «{name}» на сервер?", "Зберегти"))
            {
                keep = false;
                return;
            }
            if (await edit.ServerChangedAsync(Connections, CancellationToken.None)
                && !Prompts.Confirm(owner, "Файл на сервері змінився", $"«{name}» на сервері змінився, поки ви його редагували. Замінити його своєю версією?", "Замінити", dangerous: true))
                return;
            keep = !await RunOperation("Збереження на сервер", (op, ct) => op.UploadReplace(Connections, edit.LocalPath, edit.RemotePath, ct));
        }
        catch (Exception ex)
        {
            Prompts.Error(owner, ex.Message);
        }
        finally
        {
            openEdits--;
            if (keep) Prompts.Error(owner, "Зміни НЕ завантажено на сервер. Ваша версія збережена тут:\n" + edit.LocalPath);
            else edit.Discard();
        }
    }
}
