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

public sealed class AppSettings
{
    public PanelState Left { get; set; } = new();
    public PanelState Right { get; set; } = new();
    public bool RightPanelActive { get; set; }
    public bool ShowHidden { get; set; }
    public AppTheme Theme { get; set; } = AppTheme.System;
    /// <summary>Швидкі каталоги: шляхи в порядку меню.</summary>
    public List<string> Bookmarks { get; set; } = new();
    /// <summary>Назви й групи швидких каталогів — окремо, щоб старіша версія прочитала шляхи (ADR-0030).</summary>
    public List<Core.Navigation.BookmarkEntry> BookmarkLabels { get; set; } = new();
    public List<string> CommandHistory { get; set; } = new();
    public WindowBounds? Window { get; set; }
    public bool Maximized { get; set; }
    /// <summary>Порядок кнопок між панелями після перетягування; порожній — типовий.</summary>
    public List<string> ToolbarOrder { get; set; } = new();
    /// <summary>Параметри копіювання (ADR-0027).</summary>
    public TransferSettings Transfer { get; set; } = new();
    /// <summary>Збережені підключення FTP/SFTP/WebDAV — без паролів (ADR-0005).</summary>
    [JsonIgnore]
    public List<Core.Vfs.ConnectionProfile> Connections { get; } = new();

    /// <summary>
    /// WebDAV пишеться окремим списком (ADR-0025): старіша версія не знає цих протоколів і, побачивши їх у
    /// «Connections», не прочитала б увесь файл налаштувань.
    /// </summary>
    [JsonPropertyName("Connections")]
    public List<Core.Vfs.ConnectionProfile> StoredConnections
    {
        get => Connections.Where(p => !IsWebDav(p)).ToList();
        set => Connections.AddRange(value ?? []);
    }

    public List<Core.Vfs.ConnectionProfile> WebDavConnections
    {
        get => Connections.Where(IsWebDav).ToList();
        set => Connections.AddRange(value ?? []);
    }

    static bool IsWebDav(Core.Vfs.ConnectionProfile profile) =>
        profile.Protocol is Core.Vfs.RemoteProtocol.WebDavs or Core.Vfs.RemoteProtocol.WebDav;
    /// <summary>Збережені SMB-шари (ADR-0024); паролі — в диспетчері облікових даних Windows.</summary>
    public List<Core.Vfs.ShareProfile> Shares { get; set; } = new();

    static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ByteCommander", "settings.json");

    static readonly Dictionary<string, string?> MergedLists = new()
    {
        [nameof(Connections)] = null,
        [nameof(WebDavConnections)] = null,
        [nameof(Shares)] = null,
        [nameof(Bookmarks)] = null,
        [nameof(BookmarkLabels)] = nameof(Core.Navigation.BookmarkEntry.Path),
    };

    SettingsFile<AppSettings>? file;

    /// <summary>Що сталося під час читання (пошкоджений чи недоступний файл); null — усе гаразд.</summary>
    [JsonIgnore]
    public string? LoadProblem { get; private set; }

    /// <summary>Зберегти не вдалося; аргумент — причина. Та сама причина поспіль удруге не повідомляється.</summary>
    public event Action<string>? SaveFailed;
    string? lastFailure;

    static SettingsFile<AppSettings> Open(string path) => new(path, MergedLists, ReplaceNulls);

    public static AppSettings Load() => Load(DefaultPath);

    internal static AppSettings Load(string path)
    {
        var file = Open(path);
        var settings = file.Read(out var problem);
        settings.file = file;
        settings.LoadProblem = problem;
        return settings;
    }

    public void Save()
    {
        file ??= Open(DefaultPath);
        var failure = file.Write(this);
        if (failure != null && failure != lastFailure) SaveFailed?.Invoke(failure);
        lastFailure = failure;
    }

    /// <summary>«"Bookmarks": null» — це «немає», а не привід упасти під час запуску.</summary>
    static void ReplaceNulls(AppSettings s)
    {
        s.Left = Panel(s.Left);
        s.Right = Panel(s.Right);
        s.Bookmarks ??= [];
        s.BookmarkLabels = (s.BookmarkLabels ?? []).Where(l => l?.Path != null)
            .Select(l => l with { Name = l.Name ?? "", Group = l.Group ?? "" }).ToList();
        s.CommandHistory ??= [];
        s.ToolbarOrder ??= [];
        s.Transfer ??= new();
        s.Shares ??= [];
    }

    static PanelState Panel(PanelState? state)
    {
        state ??= new();
        state.Tabs ??= [];
        return state;
    }
}
