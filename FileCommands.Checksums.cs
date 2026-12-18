using System.Security.Cryptography;
using ByteCommander.Core.Common;
using ByteCommander.Core.Operations;
using ByteCommander.Dialogs;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander;

// Перевірка цілісності: відкриття файлу контрольних сум (Enter, подвійний клік) звіряє його файли.
sealed partial class FileCommands
{
    /// <returns>false — це не файл сум, відкривати як звичайно.</returns>
    public bool TryVerify(FileItem item)
    {
        if (item.IsDirectory || item.IsArchiveEntry || !ChecksumFile.IsChecksumFile(item.Name)) return false;
        // Позначено кілька файлів сум — перевіряються всі.
        var marked = active().GetTargets().Where(t => !t.IsDirectory && ChecksumFile.IsChecksumFile(t.Name)).ToList();
        var files = (marked.Any(t => t.FullPath == item.FullPath) ? marked : [item]).Select(t => t.FullPath).ToList();
        _ = Verify(files);
        return true;
    }

    /// <summary>Файли контрольних сум для позначених файлів (або файлу під курсором), поруч із ними.</summary>
    public void CreateChecksums()
    {
        var targets = active().GetTargets().Where(t => !t.IsDirectory).ToList();
        if (targets.Count == 0)
        {
            showToast("Виберіть файли: для каталогів контрольні суми не створюються");
            return;
        }
        if (targets.Any(t => t.IsArchiveEntry))
        {
            showToast("Всередині архіву це недоступно: спершу розпакуйте файли");
            return;
        }
        HashAlgorithmName[] algorithms = [HashAlgorithmName.SHA512, HashAlgorithmName.SHA256, HashAlgorithmName.SHA1, HashAlgorithmName.MD5];
        var what = targets.Count == 1 ? $"«{targets[0].Name}»" : SizeFormat.Count(targets.Count, "файлу", "файлів", "файлів");
        int choice = Prompts.Ask(owner, "Контрольна сума", $"Створити файл контрольної суми для {what}:",
            ["SHA-512", "SHA-256", "SHA-1", "MD5", "Скасувати"], 0, 4);
        if (choice is >= 0 and < 4) _ = Create(targets.Select(t => t.FullPath).ToList(), algorithms[choice]);
    }

    async Task Create(IReadOnlyList<string> files, HashAlgorithmName algorithm)
    {
        var results = new List<ChecksumResult>();
        IReadOnlyList<string> existing = [];
        async Task<bool> Run(IReadOnlyList<string> batch, bool replace) =>
            await RunOperation("Контрольні суми", (op, ct) =>
            {
                var done = op.CreateChecksums(Connections, batch, algorithm, replace, ct);
                results.AddRange(done.Results);
                existing = done.Existing;
            }, toast: false);

        if (!await Run(files, false)) return;
        if (existing.Count > 0 && Prompts.Confirm(owner, "Контрольна сума",
                $"Файли сум уже є для {SizeFormat.Count(existing.Count, "файлу", "файлів", "файлів")}. Замінити?", "Замінити")
            && !await Run(existing, true)) return;

        var failed = results.Where(r => r.Problem != null).Select(r => $"✘ {r.File} — {r.Problem}").ToList();
        if (failed.Count > 0) Prompts.Error(owner, string.Join("\n", failed.Take(15)));
        else if (results.Count > 0) showToast($"Створено: {SizeFormat.Count(results.Count, "файл", "файли", "файлів")} контрольних сум");
        active().FocusList();
    }

    async Task Verify(IReadOnlyList<string> files)
    {
        IReadOnlyList<ChecksumResult> results = [];
        if (!await RunOperation("Перевірка цілісності", (op, ct) => results = op.VerifyChecksums(Connections, files, ct), toast: false, refresh: false))
            return;
        int bad = results.Count(r => r.Problem != null);
        var summary = bad == 0
            ? $"Цілісність підтверджено: {SizeFormat.Count(results.Count, "файл", "файли", "файлів")}."
            : $"Не пройшли перевірку: {bad} з {results.Count}.";
        var lines = results.OrderBy(r => r.Problem == null).Select(r => r.Problem == null ? $"✔ {r.File}" : $"✘ {r.File} — {r.Problem}");
        int onServer = results.Count(r => r.OnServer);
        if (onServer > 0) summary += $"\nПораховано на сервері: {onServer} з {results.Count}.";
        var text = summary + "\n\n" + string.Join("\n", lines);
        if (results.Count > 15) ButtonDialogs.Report(owner, "Перевірка цілісності", text.ReplaceLineEndings());
        else Prompts.Ask(owner, "Перевірка цілісності", text, ["OK"], 0, 0);
        active().FocusList();
    }
}
