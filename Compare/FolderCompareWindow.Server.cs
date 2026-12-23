using System.Windows;
using ByteCommander.Core.Common;
using ByteCommander.Dialogs;
using ByteCommander.Services;

namespace ByteCommander.Compare;

// Вміст файлів сервера: запит на читання й порівняння пари файлів (див. FolderCompareWindow.xaml.cs).
public partial class FolderCompareWindow
{
    /// <summary>Порівняння чекає на відповідь у своєму потоці.</summary>
    bool ConfirmRead(int count, long bytes) => Prompts.Ask(this, "Порівняння за вмістом",
        $"Щоб порівняти за вмістом, треба прочитати із сервера {SizeFormat.FormatSize(bytes)} ({SizeFormat.Count(count, "файл", "файли", "файлів")}). Продовжити?",
        ["Читати", "Скасувати"], 0, 1) == 0;

    async Task OpenFilesAsync(FolderRow row)
    {
        if (row is { LeftPath: { } l, RightPath: { } r })
        {
            new TextCompareWindow(l, r) { Owner = this }.Show();
            return;
        }
        if (row.Entry is not { Left: { } left, Right: { } right, LeftPath: { } leftPath, RightPath: { } rightPath })
        {
            StatusText.Text = "Файл є лише з одного боку — порівнювати нема з чим.";
            return;
        }
        if (copying) return;   // завантаження для попереднього Enter ще триває
        var (address, name) = row.LeftOnServer ? (comparedLeft!.Full(leftPath), left.Name) : (comparedRight!.Full(rightPath), right.Name);
        var folder = ArchiveTemp.NewDirectory();
        var copy = Path.Combine(folder, RemoteEdit.LocalName(name));
        copying = true;
        bool shown = false;
        try
        {
            var outcome = await new OperationRunner(new ProgressPresenter(this, transfer)).RunAsync("Завантаження", (_, _) => ConflictChoice.Cancel,
                (op, ct) => op.TransferRemote(files.Connections, [address], copy, move: false, ct));
            if (!outcome.Completed || closed) return;   // вікно могли закрити, поки файл завантажувався
            var window = new TextCompareWindow(row.LeftPath ?? copy, row.RightPath ?? copy,
                row.LeftOnServer ? address : null, row.RightOnServer ? address : null);
            window.Owner = this;
            window.Closed += (_, _) => ArchiveTemp.Delete(folder);
            window.Show();
            shown = true;
        }
        finally
        {
            copying = false;
            if (!shown) ArchiveTemp.Delete(folder);
        }
    }
}
