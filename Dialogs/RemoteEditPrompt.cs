using System.Windows;

namespace ByteCommander.Dialogs;

/// <summary>Що робити зі зміненою локальною копією файлу сервера.</summary>
internal enum RemoteEditOutcome
{
    /// <summary>Копія лишається на диску, а користувач бачить її шлях.</summary>
    Keep,
    Upload,
    Discard,
}

/// <summary>Запит після закриття редактора файлу із сервера. Викликати з UI-потоку.</summary>
internal static class RemoteEditPrompt
{
    // Порядок кнопок = порядок індексів у ToOutcome. Типова — та, що не видаляє правки.
    internal static readonly string[] Buttons = { "Завантажити", "Відкинути зміни" };
    internal const int DefaultButton = 0;
    internal const int Cancel = -1;

    public static RemoteEditOutcome Ask(Window owner, string name) =>
        ToOutcome(Prompts.Ask(owner, "Редагування на сервері",
            $"Завантажити зміни «{name}» на сервер?\nEsc — залишити змінену копію на цьому комп’ютері.",
            Buttons, DefaultButton, Cancel));

    /// <summary>Номер натиснутої кнопки → наслідок; Esc чи закриття вікна нічого не видаляють.</summary>
    internal static RemoteEditOutcome ToOutcome(int button) => button switch
    {
        0 => RemoteEditOutcome.Upload,
        1 => RemoteEditOutcome.Discard,
        _ => RemoteEditOutcome.Keep,
    };
}
