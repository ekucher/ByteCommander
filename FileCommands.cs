using System.Windows;
using ByteCommander.Controls;
using ByteCommander.Core.Operations;
using ByteCommander.Dialogs;
using ByteCommander.Services;

namespace ByteCommander;

/// <summary>
/// Файлові команди вікна: копіювання/переміщення, видалення, перейменування, створення, пакування, буфер обміну.
/// Не знає про <c>MainWindow</c>: вікно-власник (для діалогів), активна/інша панель і побічні дії
/// (оновити панелі, тост, відкрити редактор) приходять через конструктор. Диска напряму не торкається —
/// лише через <see cref="FileOperation"/> і <see cref="OperationRunner"/>.
/// </summary>
sealed partial class FileCommands(
    Window owner,
    Func<FilePanel> active,
    Func<FilePanel> other,
    Action refreshPanels,
    Action<string> showToast,
    Action<string, ViewerMode> openViewer,
    Core.Archives.ArchiveSession archives)
{
    public void NewFile()
    {
        var name = Prompts.Input(owner, "Новий файл", "Ім’я нового файлу:", "новий.txt", selectStem: true)?.Trim();
        if (string.IsNullOrEmpty(name)) { active().FocusList(); return; }
        try
        {
            var full = FileOperation.CreateEmptyFile(active().CurrentPath, name);
            active().Refresh();
            active().SelectByName(Path.GetFileName(full));
            openViewer(full, ViewerMode.Edit);
        }
        catch (Exception ex)
        {
            Prompts.Error(owner, ex.Message);
        }
    }

    public void MakeDir()
    {
        var suggestion = active().CurrentItem is { IsParent: false } cur && !cur.IsDirectory ? Path.GetFileNameWithoutExtension(cur.Name) : "";
        var name = Prompts.Input(owner, "Новий каталог", "Ім’я нового каталогу (можна вкладені: a\\b\\c):", suggestion)?.Trim();
        if (string.IsNullOrEmpty(name)) { active().FocusList(); return; }
        try
        {
            FileOperation.CreateDirectory(active().CurrentPath, name);
            active().Refresh();
            active().SelectByName(name.Split('\\', '/')[0]);
        }
        catch (Exception ex)
        {
            Prompts.Error(owner, ex.Message);
        }
    }

    public void Rename()
    {
        if (active().CurrentItem is not { IsParent: false } it) return;
        var newName = Prompts.Input(owner, "Перейменування", $"Нове ім’я для «{it.Name}»:", it.Name, selectStem: !it.IsDirectory)?.Trim();
        if (string.IsNullOrEmpty(newName) || newName == it.Name) { active().FocusList(); return; }
        try
        {
            var dst = FileOperation.Rename(it.FullPath, newName);
            active().Refresh();
            active().SelectByName(Path.GetFileName(dst));
        }
        catch (Exception ex)
        {
            Prompts.Error(owner, ex.Message);
        }
    }

    public void CopyMove(bool move)
    {
        var targets = active().GetTargets();
        if (targets.Count == 0) return;
        var verb = move ? "Перемістити" : "Копіювати";
        var input = Prompts.Input(owner, verb, $"{verb} {SizeFormat.Describe(targets.Select(t => t.Name).ToList())} до:", ExactPath.AsDirTarget(other().CurrentPath));
        if (ResolveInputPath(input) is not { } full) { active().FocusList(); return; }
        if (targets[0].IsArchiveEntry) ExtractTargets(targets, full);
        else _ = Transfer(targets.Select(t => t.FullPath).ToArray(), full, move);
    }

    /// <summary>
    /// Шлях, введений у діалозі, відносно активної панелі: розкриває %ЗМІННІ%, знімає лапки,
    /// зберігає кінцевий «\» (ознака каталогу). null — скасовано, порожньо або некоректний шлях.
    /// </summary>
    public string? ResolveInputPath(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var text = UserInput.Expand(input);
        try
        {
            var full = Path.Combine(active().CurrentPath, text);
            full = text.EndsWith('\\') || text.EndsWith('/') ? ExactPath.AsDirTarget(full) : full;
            return RefuseArchiveDestination(full) ? null : full;
        }
        catch (Exception ex)
        {
            Prompts.Error(owner, ex.Message);
            return null;
        }
    }

    public Task<bool> Transfer(string[] sources, string dest, bool move) =>
        RefuseArchiveDestination(dest) ? Task.FromResult(false) : RunOperation(move ? "Переміщення" : "Копіювання", (op, ct) => op.Transfer(sources, dest, move, ct));

    public async void Delete(bool permanent)
    {
        var targets = active().GetTargets();
        if (targets.Count == 0) return;
        var what = SizeFormat.Describe(targets.Select(t => t.Name).ToList());
        var ok = permanent
            ? Prompts.Confirm(owner, "Видалення назавжди", $"Видалити {what} НАЗАВЖДИ?\nЦю дію неможливо скасувати.", "Видалити назавжди")
            : Prompts.Confirm(owner, "Видалення", $"Перемістити {what} до кошика?", "До кошика");
        if (!ok) { active().FocusList(); return; }

        var paths = targets.Select(t => t.FullPath).ToList();
        var panel = active();
        if (permanent)
        {
            await RunOperation("Видалення", (op, ct) => op.DeletePermanent(paths, ct));
        }
        else
        {
            int rc = await Task.Run(() => FileOperation.Recycle(paths));
            if (rc != 0 && rc != FileOperation.RecycleCanceled /* скасовано */) ExactNames.RecycleError(owner, rc);
            refreshPanels();
        }
        panel.FocusList();
    }

    /// <returns>true — операцію завершено повністю: без скасування, без фатальної помилки й без помилок по файлах.</returns>
    async Task<bool> RunOperation(string title, Action<FileOperation, CancellationToken> work, bool toast = true)
    {
        var outcome = await new OperationRunner(new ProgressPresenter(owner)).RunAsync(title, AskConflict, work);
        if (outcome.Canceled) showToast("Операцію скасовано");
        else if (outcome.Completed && toast) showToast($"{title}: готово  ·  {outcome.Summary}");
        refreshPanels();
        active().FocusList();
        return outcome.Completed;
    }

    ConflictChoice AskConflict(string src, string dst) => owner.Dispatcher.Invoke(() => ConflictPrompt.Ask(owner, src, dst));

    public void Pack()
    {
        var targets = active().GetTargets();
        if (targets.Count == 0) return;
        var baseName = ArchiveNaming.SuggestBaseName(targets.Select(t => (t.Name, t.IsDirectory)).ToList(),
            ExactPath.DirectoryName(active().CurrentPath));
        var dest = Prompts.Input(owner, "Пакування", $"Запакувати {SizeFormat.Describe(targets.Select(t => t.Name).ToList())} в архів:",
            Path.Combine(other().CurrentPath, baseName + ".zip"), selectStem: true);
        if (ResolveInputPath(dest) is not { } full) { active().FocusList(); return; }
        full = ArchiveNaming.WithZipExtension(full);
        var paths = targets.Select(t => t.FullPath).ToList();
        _ = RunOperation("Пакування", (op, ct) => op.Pack(paths, full, ct));
    }

    public void Unpack()
    {
        var targets = active().GetTargets();
        bool inArchive = targets.Count > 0 && targets[0].IsArchiveEntry;
        var packed = inArchive ? [] : targets.Where(t => !t.IsDirectory && Core.Archives.ArchivePath.IsArchiveName(t.Name))
                                             .Select(t => t.FullPath).ToList();
        if (!inArchive && packed.Count == 0)
        {
            showToast("Виберіть архів(и) для розпакування");
            return;
        }
        var names = inArchive ? targets.Select(t => t.Name).ToList() : packed.Select(p => Path.GetFileName(p)).ToList();
        var suggested = ExactPath.AsDirTarget(packed.Count == 1
            ? Path.Combine(other().CurrentPath, Path.GetFileNameWithoutExtension(packed[0]))
            : other().CurrentPath);
        var dest = Prompts.Input(owner, "Розпакування", $"Розпакувати {SizeFormat.Describe(names)} до:", suggested);
        if (ResolveInputPath(dest) is not { } full) { active().FocusList(); return; }
        if (inArchive)
        {
            ExtractTargets(targets, ExactPath.AsDirTarget(full));
            return;
        }
        var zips = packed.Where(ArchiveNaming.IsZip).ToList();
        var rest = packed.Except(zips).ToList();
        _ = RunOperation("Розпакування", (op, ct) =>
        {
            if (zips.Count > 0) op.Unpack(zips, full, ct);
            foreach (var archive in rest) op.Extract(archives, archive, [], "", full, ct);
        });
    }

    public void ClipboardCopy(bool cut)
    {
        var targets = active().GetTargets();
        if (targets.Count == 0) return;
        try
        {
            FileClipboard.SetFiles(targets.Select(t => t.FullPath).ToList(), cut);
            showToast($"{(cut ? "Вирізано" : "Скопійовано")} у буфер: {SizeFormat.Describe(targets.Select(t => t.Name).ToList())}");
        }
        catch (Exception ex)
        {
            Prompts.Error(owner, "Буфер обміну зайнятий: " + ex.Message);
        }
    }

    public void ClipboardPaste()
    {
        if (FileClipboard.TryGetFiles() is not var (files, move) || files.Length == 0) return;
        _ = PasteAsync(files, move);
    }

    async Task PasteAsync(string[] files, bool move)
    {
        bool completed = await Transfer(files, ExactPath.AsDirTarget(active().CurrentPath), move);
        // «Вирізати» знімаємо з буфера лише після повного успіху — інакше користувач може повторити вставку.
        if (move && completed)
        {
            FileClipboard.TryClear();
        }
    }

    public void CopyPath()
    {
        var targets = active().GetTargets();
        var text = targets.Count == 0 ? active().CurrentPath : string.Join(Environment.NewLine, targets.Select(t => t.FullPath));
        if (FileClipboard.TrySetText(text))
            showToast(targets.Count > 1 ? $"Скопійовано {targets.Count} шляхів" : "Шлях скопійовано: " + text);
    }
}
