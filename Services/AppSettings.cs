using System.Text.Json;
using System.Text.Json.Serialization;

namespace ByteCommander.Services;

/// <summary>Колонка, за якою сортується панель. У JSON зберігається рядком ("Name", "Size", …).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SortKey>))]
public enum SortKey { Name, Ext, Size, Date }

public sealed class PanelState
{
    public List<string> Tabs { get; set; } = new();
    public int ActiveTab { get; set; }
    public SortKey SortBy { get; set; } = SortKey.Name;
    public bool SortDesc { get; set; }
}

public sealed class WindowBounds
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}

/// <summary>
/// Прапорці можливостей, що вмикаються поступово (ADR-0016, ADR-0011 «Features»). Читаються один раз при старті.
/// Відсутній у старому settings.json об'єкт або поле — типове значення (усе вимкнено).
/// </summary>
public sealed class FeatureFlags
{
    /// <summary>Навігація панелей через <c>PanelModel</c> (G4-5…G4-6). Типово вимкнено: працює попередній синхронний код.</summary>
    public bool AsyncNavigation { get; set; }
}

public sealed class AppSettings
{
    public PanelState Left { get; set; } = new();
    public PanelState Right { get; set; } = new();
    public bool RightPanelActive { get; set; }
    public bool ShowHidden { get; set; }
    public AppTheme Theme { get; set; } = AppTheme.System;
    public List<string> Bookmarks { get; set; } = new();
    public List<string> CommandHistory { get; set; } = new();
    public WindowBounds? Window { get; set; }
    public bool Maximized { get; set; }
    /// <summary>Порядок кнопок між панелями після перетягування; порожній — типовий.</summary>
    public List<string> ToolbarOrder { get; set; } = new();
    public FeatureFlags Features { get; set; } = new();
    /// <summary>Збережені підключення FTP/SFTP — без паролів (ADR-0005).</summary>
    public List<Core.Vfs.ConnectionProfile> Connections { get; set; } = new();
    /// <summary>Збережені SMB-шари (ADR-0024); паролі — в диспетчері облікових даних Windows.</summary>
    public List<Core.Vfs.ShareProfile> Shares { get; set; } = new();

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ByteCommander", "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch
        {
            // пошкоджений файл налаштувань — стартуємо з типових
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch
        {
            // не критично
        }
    }
}
