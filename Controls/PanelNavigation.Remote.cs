using ByteCommander.Core.Vfs;
using ByteCommander.Models;

namespace ByteCommander.Controls;

// Сервери: перелік спершу завантажується асинхронно, а далі показується тим самим шляхом, що й локальний каталог.
sealed partial class PanelNavigation
{
    /// <summary>Незавершене завантаження; новий перехід його скасовує.</summary>
    CancellationTokenSource? pending;
    /// <summary>Завантаження — це перехід, а не оновлення: оновлення панелі не має його перебивати.</summary>
    bool pendingNavigation;

    bool IsRemote(string path) => sources?.Remote != null && VfsPath.IsRemote(path);

    List<FileItem> Load(string path) => DirectoryListing.Load(path, options.ShowHidden, sources?.Session, sources?.Remote);

    void CancelPending()
    {
        if (pending == null) return;
        pending.Cancel();
        pending = null;
        panel.ShowStatus("", clear: false);
    }

    bool NavigateRemote(string path, string? selectName, bool addHistory)
    {
        string full;
        try
        {
            full = ExactPath.NormalizeDir(path);
        }
        catch (FormatException ex)
        {
            ShowError(path, ex.Message);
            return false;
        }
        var tab = panel.ActiveTab;
        Fetch(full, navigation: true,
            () => { if (tab == panel.ActiveTab) NavigateNow(full, selectName, addHistory); },
            ex => ShowError(full, ex.Message));
        return true;
    }

    void OpenRemoteTab(PanelTab tab)
    {
        // Вміст попередньої вкладки не повинен лишатися під шляхом сервера.
        displayedPath = "";
        panel.ShowStatus($"Підключення до {tab.Location}…", clear: true);
        Fetch(tab.Location, navigation: true,
            () => { if (tab == panel.ActiveTab) OpenLoadedTab(tab); },
            ex =>
            {
                panel.ShowStatus("Немає з’єднання. Ctrl+R — спробувати знову.", clear: false);
                ShowError(tab.Location, ex.Message);
            });
    }

    /// <returns>true — оновлення панелі сервера вже виконується (або зараз неможливе).</returns>
    bool RefreshRemote()
    {
        if (pending != null && pendingNavigation) return true;
        if (displayedPath.Length == 0)
        {
            if (!IsRemote(panel.ActiveTab.Location)) return false;
            OpenRemoteTab(panel.ActiveTab);
            return true;
        }
        if (!IsRemote(displayedPath)) return false;
        var shown = displayedPath;
        Fetch(shown, navigation: false,
            () =>
            {
                if (shown != displayedPath) return;
                if (useModel) RefreshModel(panel.ActiveTab);
                else RefreshCore();
            },
            // Це не дія користувача, тож без діалогу.
            ex => panel.ShowStatus("Не вдалося оновити: " + ex.Message, clear: false));
        return true;
    }

    /// <summary>Назад / вперед: каталог сервера показується з пам’яті й одразу перечитується.</summary>
    void Step(Func<Func<string, bool>, string?> step)
    {
        HistoryStep(step);
        if (IsRemote(displayedPath)) RefreshRemote();
    }

    async void Fetch(string path, bool navigation, Action done, Action<Exception> failed)
    {
        pending?.Cancel();
        var request = pending = new CancellationTokenSource();
        pendingNavigation = navigation;
        if (displayedPath.Length > 0) panel.ShowStatus($"Завантаження {path}…", clear: false);
        Exception? error = null;
        try
        {
            await sources!.Remote!.FetchAsync(path, request.Token);
        }
        catch (Exception ex)
        {
            error = ex;
        }
        // Відповідь на запит, який уже замінили новим, не показуємо.
        if (pending != request) return;
        pending = null;
        panel.ShowStatus("", clear: false);
        if (error == null) done();
        else if (error is not OperationCanceledException) failed(error);
        else if (displayedPath.Length == 0) panel.ShowStatus("Підключення скасовано. Ctrl+R — спробувати знову.", clear: false);
    }
}
