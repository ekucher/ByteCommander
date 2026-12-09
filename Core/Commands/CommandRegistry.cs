namespace ByteCommander.Core.Commands;

/// <summary>
/// Команда застосунку: єдине джерело правди для обробника клавіш, панелі F-клавіш, меню й палітри.
/// Тип клавіші узагальнений, бо Core не знає про WPF; текст жесту й прив'язка до WPF-клавіш лишаються в UI.
/// </summary>
/// <param name="Id">Стабільний ідентифікатор, напр. <c>file.copy</c>, <c>panel.tab.new</c>.</param>
/// <param name="PanelKeys">Клавіші, які обробляє сама панель (Space, Backspace…) — лише для підпису.</param>
/// <param name="Keys">Комбінації головного вікна; для панелі F-клавіш береться Keys[0].</param>
public sealed record Command<TKey>(
    string Id, string Title, string Glyph, Action Run, string? PanelKeys, IReadOnlyList<TKey> Keys)
    where TKey : struct;

/// <summary>Реєстр команд зі збереженим порядком реєстрації та унікальністю Id і клавіш.</summary>
public sealed class CommandRegistry<TKey> where TKey : struct
{
    readonly List<Command<TKey>> commands = new();
    readonly Dictionary<string, Command<TKey>> byId = new(StringComparer.Ordinal);
    readonly Dictionary<TKey, Command<TKey>> byKey = new();

    /// <summary>Усі команди в порядку реєстрації.</summary>
    public IReadOnlyList<Command<TKey>> All => commands;

    /// <exception cref="InvalidOperationException">Id або клавішу вже призначено; реєстр при цьому не змінюється.</exception>
    public Command<TKey> Add(string id, string title, string glyph, Action run, string? panelKeys, params TKey[] keys)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (byId.TryGetValue(id, out var sameId))
            throw new InvalidOperationException($"Ідентифікатор «{id}» призначено двічі: «{sameId.Title}» і «{title}».");

        var seen = new HashSet<TKey>();
        foreach (var k in keys)
        {
            if (byKey.TryGetValue(k, out var owner))
                throw new InvalidOperationException($"Комбінацію {k} призначено двічі: «{owner.Title}» і «{title}».");
            if (!seen.Add(k))
                throw new InvalidOperationException($"Комбінацію {k} вказано двічі в команді «{title}».");
        }

        var command = new Command<TKey>(id, title, glyph, run, panelKeys, keys.ToArray());
        commands.Add(command);
        byId.Add(id, command);
        foreach (var k in keys) byKey.Add(k, command);
        return command;
    }

    public bool TryGetByKey(TKey key, out Command<TKey> command) => byKey.TryGetValue(key, out command!);

    /// <exception cref="KeyNotFoundException">Команди з таким Id немає.</exception>
    public Command<TKey> Get(string id) =>
        byId.TryGetValue(id, out var command)
            ? command
            : throw new KeyNotFoundException($"Команду «{id}» не зареєстровано.");
}
