using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace ByteCommander.Models;

public sealed class FileItem : INotifyPropertyChanged, Core.Navigation.IPanelEntry
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsParent { get; init; }
    /// <summary>Запис усередині архіву: справжнього файлу за <see cref="FullPath"/> немає.</summary>
    public bool IsArchiveEntry { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public FileAttributes Attributes { get; init; }
    public ImageSource? Icon { get; init; }

    bool isMarked;
    long? dirSize;
    bool isSizeCalculating;

    public bool IsMarked
    {
        get => isMarked;
        set { if (isMarked != value) { isMarked = value; Raise(); } }
    }

    /// <summary>Порахований розмір каталогу; null — ще не рахували. Встановлення завершує підрахунок.</summary>
    public long? DirSize
    {
        get => dirSize;
        set
        {
            dirSize = value;
            isSizeCalculating = false;
            Raise();
            Raise(nameof(SizeText));
        }
    }

    public bool IsSizeCalculating
    {
        get => isSizeCalculating;
        set
        {
            isSizeCalculating = value;
            Raise();
            Raise(nameof(SizeText));
        }
    }

    public bool IsHidden => !IsParent && (Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    public string Extension => IsDirectory ? "" : Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();

    public string SizeText => IsParent ? "" :
        IsDirectory ? (isSizeCalculating ? "…" : dirSize is long s ? SizeFormat.FormatSize(s) : "<DIR>") :
        SizeFormat.FormatSize(Size);

    public string DateText => IsParent ? "" : Modified.ToString("dd.MM.yyyy HH:mm");

    public string AttrText
    {
        get
        {
            if (IsParent) return "";
            var a = Attributes;
            return string.Concat(
                a.HasFlag(FileAttributes.ReadOnly) ? "r" : "-",
                a.HasFlag(FileAttributes.Archive) ? "a" : "-",
                a.HasFlag(FileAttributes.Hidden) ? "h" : "-",
                a.HasFlag(FileAttributes.System) ? "s" : "-");
        }
    }

    public long EffectiveSize => IsDirectory ? dirSize ?? 0 : Size;

    /// <summary>
    /// Переносить стан зі старого списку в щойно прочитаний (оновлення панелі): позначки — з <paramref name="marksFrom"/>,
    /// розміри каталогів — з <paramref name="sizesFrom"/>; імена порівнюються без урахування регістру.
    /// </summary>
    public static void CarryOver(IEnumerable<FileItem> marksFrom, IEnumerable<FileItem> sizesFrom, IEnumerable<FileItem> to)
    {
        var marked = marksFrom.Where(i => i.IsMarked).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sizes = sizesFrom.Where(i => i.IsDirectory && i.DirSize is not null)
                             .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                             .ToDictionary(g => g.Key, g => g.First().DirSize, StringComparer.OrdinalIgnoreCase);
        foreach (var i in to)
        {
            if (marked.Contains(i.Name)) i.IsMarked = true;
            if (sizes.TryGetValue(i.Name, out var s)) i.DirSize = s;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

public sealed class PanelTab : INotifyPropertyChanged
{
    string location;
    bool isActive;

    /// <summary>Нова вкладка; непорожній каталог одразу стає поточним в історії (без запису «назад»).</summary>
    public PanelTab(string location = "")
    {
        this.location = location;
        if (location.Length > 0) History.Replace(location);
    }

    public string Location
    {
        get => location;
        set { location = value; Raise(); Raise(nameof(Title)); }
    }

    public string Title
    {
        get
        {
            if (location.Length == 0) return "";
            var name = Path.GetFileName(location.TrimEnd('\\'));
            return string.IsNullOrEmpty(name) ? location.TrimEnd('\\') : name;
        }
    }

    public bool IsActive
    {
        get => isActive;
        set { isActive = value; Raise(); }
    }

    /// <summary>
    /// Історія переходів вкладки; <c>Current</c> збігається з <see cref="Location"/>. Лише для синхронного шляху
    /// навігації (прапорець AsyncNavigation вимкнено); з прапорцем історія живе в <c>PanelModel</c> вкладки.
    /// </summary>
    public Core.Navigation.NavigationHistory History { get; } = new();
    public string? SelectedName { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}
