using System.Text.Json;
using System.Text.Json.Serialization;

namespace ByteCommander.Core.ButtonBars;

/// <summary>Що робить кнопка панелі.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ButtonKind>))]
public enum ButtonKind
{
    /// <summary>Запуск програми, файлу, скрипту чи ярлика.</summary>
    Launch,
    /// <summary>Перехід активної панелі в каталог чи на сервер.</summary>
    Folder,
    /// <summary>Заміна набору кнопок іншою панеллю.</summary>
    Bar,
    Separator,
}

public sealed class BarButton
{
    public ButtonKind Kind { get; set; }
    public string Title { get; set; } = "";
    /// <summary>
    /// Launch — команда (шлях, можливо з аргументами й змінними %ІМ’Я%); Folder — каталог або адреса сервера;
    /// Bar — <see cref="ButtonBarDefinition.Id"/>.
    /// </summary>
    public string Target { get; set; } = "";
    /// <summary>Параметри з %P %N %T %S.</summary>
    public string Arguments { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    /// <summary>«файл[,номер]» (exe, dll, icl, ico); порожньо — значок самої цілі.</summary>
    public string Icon { get; set; } = "";
    public bool RunAsAdmin { get; set; }
}

public sealed class ButtonBarDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<BarButton> Buttons { get; set; } = [];
}

/// <summary>Усі панелі кнопок користувача; зберігається окремим файлом.</summary>
public sealed class ButtonBarSet
{
    public const int CurrentVersion = 1;

    public int SchemaVersion { get; set; } = CurrentVersion;
    /// <summary><see cref="ButtonBarDefinition.Id"/> початкової горизонтальної панелі.</summary>
    public string Horizontal { get; set; } = "";
    public string Vertical { get; set; } = "";
    public bool ShowHorizontal { get; set; } = true;
    public bool ShowVertical { get; set; } = true;
    /// <summary>Власні змінні %ІМ’Я%; мають перевагу над змінними середовища.</summary>
    public Dictionary<string, string> Variables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ButtonBarDefinition> Bars { get; set; } = [];

    public ButtonBarDefinition? Find(string id) =>
        Bars.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <exception cref="JsonException">Файл пошкоджений.</exception>
    /// <exception cref="NotSupportedException">Файл створено новішою версією програми.</exception>
    public static ButtonBarSet Parse(string json)
    {
        var set = JsonSerializer.Deserialize<ButtonBarSet>(json, Options) ?? new ButtonBarSet();
        if (set.SchemaVersion > CurrentVersion)
            throw new NotSupportedException("Панелі кнопок збережено новішою версією програми.");
        set.Variables = new Dictionary<string, string>(set.Variables ?? [], StringComparer.OrdinalIgnoreCase);
        set.Bars ??= [];
        // null замість панелі, кнопки чи тексту впав би вже під час показу: такий файл вважаємо пошкодженим.
        if (set.Horizontal == null || set.Vertical == null || set.Variables.Values.Any(v => v == null)
            || set.Bars.Any(b => b == null || b.Id == null || b.Name == null || b.Buttons == null || b.Buttons.Any(Broken)))
            throw new JsonException("У панелях кнопок бракує обов’язкових значень.");
        return set;
    }

    static bool Broken(BarButton b) =>
        b == null || !Enum.IsDefined(b.Kind) || b.Title == null || b.Target == null || b.Arguments == null
        || b.WorkingDirectory == null || b.Icon == null;
}
