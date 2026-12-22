using System.Windows.Controls;
using System.Windows.Input;
using ByteCommander.Controls;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander;

// Перегляд зображень і відео в сусідній панелі: Enter відкриває, перегляд іде за курсором, Esc закриває.
sealed partial class FileCommands
{
    /// <summary>Завантажені з сервера чи розпаковані файли: повторно не тягнуться.</summary>
    readonly Dictionary<string, string> previews = new(StringComparer.Ordinal);
    FilePanel? previewSource, previewTarget;
    string previewed = "";

    /// <returns>false — це не зображення й не відео.</returns>
    public bool TryPreview(FileItem item)
    {
        if (item.IsDirectory || !MediaFiles.IsMedia(item.Name)) return false;
        var source = active();
        var target = other();
        if (previewSource != source || previewTarget != target)
        {
            ClosePreview();
            (previewSource, previewTarget) = (source, target);
            source.List.SelectionChanged += FollowCursor;
            source.PreviewKeyDown += PreviewKeys;
            source.PathChanged += SourceLeft;
            target.Activated += TargetActivated;
            target.Preview.Closed += ClosePreview;
        }
        _ = Preview(item, asked: true);
        return true;
    }

    public void ClosePreview()
    {
        if (previewSource is not { } source || previewTarget is not { } target) return;
        (previewSource, previewTarget) = (null, null);
        source.List.SelectionChanged -= FollowCursor;
        source.PreviewKeyDown -= PreviewKeys;
        source.PathChanged -= SourceLeft;
        target.Activated -= TargetActivated;
        target.Preview.Closed -= ClosePreview;
        target.Preview.Hide();
        previewed = "";
    }

    /// <param name="asked">Користувач натиснув Enter; false — лише перейшов курсором.</param>
    async Task Preview(FileItem item, bool asked)
    {
        if (previewTarget is not { } target) return;
        previewed = item.FullPath;
        void External() => _ = OpenExternally(item);
        // Відео, яке Windows не показує, після Enter відкривається у плеєрі, як раніше.
        Action? cannotPlay = asked && MediaFiles.IsVideo(item.Name) ? External : null;
        if (!item.IsVirtual)
        {
            target.Preview.Show(item.FullPath, item.Name, External, cannotPlay);
            return;
        }
        if (!previews.TryGetValue(item.FullPath, out var copy) || !LocalPaths.FileExists(copy))
        {
            target.Preview.ShowMessage(item.Name, "Натисніть Enter, щоб завантажити й показати.", External);
            if (!asked || await Fetch(item) is not { } fetched) return;
            previews[item.FullPath] = copy = fetched;
        }
        // Поки завантажувалося, перегляд могли закрити чи перейти на інший файл.
        if (previewTarget == target && previewSource?.CurrentItem?.FullPath == item.FullPath)
            target.Preview.Show(copy, item.Name, External, cannotPlay);
    }

    /// <summary>Копія файлу з сервера чи архіву в тимчасовому каталозі.</summary>
    async Task<string?> Fetch(FileItem item)
    {
        var dir = ArchiveTemp.NewDirectory();
        var file = Path.Combine(dir, RemoteEdit.LocalName(item.Name));
        Action<FileOperation, CancellationToken> work;
        if (item.IsRemote) work = (op, ct) => op.TransferRemote(Connections, [item.FullPath], file, false, ct);
        else
        {
            if (!LocalPaths.TrySplitArchive(item.FullPath, out var archive, out var inner)) return null;
            var parent = inner[..Math.Max(0, inner.LastIndexOf('/'))];
            file = Path.Combine(dir, item.Name);
            work = (op, ct) => op.Extract(archives, archive, [inner], parent, dir, ct);
        }
        return await RunOperation("Завантаження", work, toast: false, refresh: false) && LocalPaths.FileExists(file) ? file : null;
    }

    async Task OpenExternally(FileItem item)
    {
        // З архіву чи сервера файл поза білим списком безпечних типів (LaunchPolicy) запускається лише після підтвердження, як в OpenFromArchive/OpenFromServer.
        if (item.IsVirtual && LaunchPolicy.NeedsConfirmation(item.Name)
            && !Dialogs.Prompts.Confirm(owner, "Запуск із архіву чи сервера", $"Завантажити й запустити «{item.Name}»?\nФайли з чужих джерел можуть бути небезпечними.", "Запустити", dangerous: true))
            return;
        var path = item.IsVirtual ? previews.GetValueOrDefault(item.FullPath) ?? await Fetch(item) : item.FullPath;
        if (path == null) return;
        try
        {
            ShellLauncher.ShellOpen(path, Path.GetDirectoryName(path)!);
        }
        catch (Exception ex)
        {
            Dialogs.Prompts.Error(owner, ex.Message);
        }
    }

    void FollowCursor(object sender, SelectionChangedEventArgs e)
    {
        if (previewSource?.CurrentItem is not { } item || previewTarget is not { } target) return;
        // Оновлення списку знову виділяє той самий файл — відео не повинне починатися спочатку.
        if (item.FullPath == previewed) return;
        previewed = item.FullPath;
        if (!item.IsDirectory && MediaFiles.IsMedia(item.Name)) _ = Preview(item, asked: false);
        else target.Preview.ShowMessage(item.Name, "Це не зображення й не відео.", () => previewSource?.OpenCurrent());
    }

    void PreviewKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            ClosePreview();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Shift
                 && previewSource?.CurrentItem is { IsDirectory: false } item)
        {
            e.Handled = true;
            previewTarget?.Preview.Release();
            _ = OpenExternally(item);
        }
    }

    void SourceLeft(object? sender, EventArgs e) => ClosePreview();

    void TargetActivated(object? sender, EventArgs e) => ClosePreview();
}
