using System.Windows;
using ByteCommander.Services;

namespace ByteCommander.Dialogs;

/// <summary>Запитання перед збереженням тексту; однакові для редактора й порівняння.</summary>
static class TextSaveDialogs
{
    public static SaveOutcome Run(Window owner, IReadOnlyList<PendingText> items) =>
        TextSave.Run(items,
            changed => Prompts.Ask(owner, "Файл змінено на диску", TextSave.ChangedOnDiskMessage(changed),
                new[] { "Перезаписати", "Скасувати" }, 1, 1) == 0,
            // Символів немає в кодуванні файлу — не перетворювати їх мовчки на «?», а запропонувати UTF-8.
            (path, bad) => Prompts.Ask(owner, "Кодування",
                $"У «{Path.GetFileName(path)}» є символи, яких немає в кодуванні "
                + $"{TextEncodings.NameOf(items.First(i => i.Path == path).Encoding)} (наприклад, «{bad}»): "
                + "збережені так, вони стали б знаками «?».\n\nЗберегти файл у UTF-8?",
                new[] { "Зберегти в UTF-8", "Скасувати" }, 0, 1) == 0,
            damaged => Prompts.Ask(owner, "Пошкоджений текст", TextSave.LossyMessage(damaged),
                new[] { "Зберегти все одно", "Скасувати" }, 1, 1) == 0,
            locked => Prompts.Confirm(owner, "Лише читання", TextSave.ReadOnlyMessage(locked), "Зберегти"));
}
