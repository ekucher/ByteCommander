using System.Windows;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Dialogs;

/// <summary>Діалог «Конфлікт імен» під час копіювання/переміщення. Викликати з UI-потоку.</summary>
internal static class ConflictPrompt
{
    // Порядок кнопок = порядок індексів у ToChoice.
    static readonly string[] Buttons = { "Замінити", "Замінити всі", "Пропустити", "Пропустити всі", "Перейменувати", "Скасувати" };

    public static ConflictChoice Ask(Window owner, string src, string dst)
    {
        var msg = Message(dst, From(src, FileSummary.Describe(src)), FileSummary.Describe(dst));
        return ToChoice(Prompts.Ask(owner, "Конфлікт імен", msg, Buttons, 0, 5));
    }

    /// <summary>Джерела бувають з різних каталогів (знайдене пошуком), тож видно, яке саме.</summary>
    internal static string From(string src, string info) => ExactPath.Plain(src) + (info.Length > 0 ? "\n                    " + info : "");

    /// <summary>Текст діалогу; рядок «Новий» показується лише коли відомий опис джерела.</summary>
    internal static string Message(string dst, string srcInfo, string dstInfo)
        => $"Файл уже існує:\n{dst}\n\n" +
           (srcInfo.Length > 0 ? $"Новий:        {srcInfo}\n" : "") +
           $"Існуючий:   {dstInfo}";

    /// <summary>Номер натиснутої кнопки → вибір; будь-що поза списком (закриття вікна) = скасувати.</summary>
    internal static ConflictChoice ToChoice(int button) => button switch
    {
        0 => ConflictChoice.Overwrite,
        1 => ConflictChoice.OverwriteAll,
        2 => ConflictChoice.Skip,
        3 => ConflictChoice.SkipAll,
        4 => ConflictChoice.Rename,
        _ => ConflictChoice.Cancel,
    };
}
