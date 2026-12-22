using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using ByteCommander.Core.Git;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Models;

public sealed class FileItem : INotifyPropertyChanged, Core.Navigation.IPanelEntry
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsParent { get; init; }
    /// <summary>Запис усередині архіву: справжнього файлу за <see cref="FullPath"/> немає.</summary>
    public bool IsArchiveEntry { get; init; }
    public bool IsRemote => Core.Vfs.VfsPath.IsRemote(FullPath);
    /// <summary>Справжнього локального файлу за <see cref="FullPath"/> немає (архів або сервер).</summary>
    public bool IsVirtual => IsArchiveEntry || IsRemote;
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public FileAttributes Attributes { get; init; }

    readonly ImageSource? icon;
    OwnIcon? ownIcon;

    /// <summary>
    /// Іконка рядка: спершу задана загальна, а для .exe, .lnk тощо — власна, щойно завантажиться. Її замовляє перше
    /// звернення, тобто показ рядка на екрані.
    /// </summary>
    public ImageSource? Icon
    {
        get
        {
            if (IsDirectory || IsVirtual || !SmallIcons.IsPerFile(Path.GetExtension(Name))) return icon;
            ownIcon ??= new OwnIcon(FullPath, () => Raise(nameof(Icon)), IconLoader);
            return ownIcon.Image ?? icon;
        }
        init => icon = value;
    }

    internal OwnIconLoader IconLoader { get; init; } = OwnIconLoader.Shared;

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

    GitFileState gitState;

    /// <summary>Стан файла в git; <see cref="GitFileState.None"/> — без змін або поза репозиторієм.</summary>
    public GitFileState GitState
    {
        get => gitState;
        set
        {
            if (gitState == value) return;
            gitState = value;
            Raise();
            Raise(nameof(GitText));
            Raise(nameof(GitToolTip));
        }
    }

    public string GitText => gitState switch
    {
        GitFileState.Modified => "M",
        GitFileState.Added => "A",
        GitFileState.Deleted => "D",
        GitFileState.Renamed => "R",
        GitFileState.Untracked => "?",
        GitFileState.Conflict => "!",
        GitFileState.ContainsChanges => "●",
        _ => "",
    };

    public string? GitToolTip => gitState switch
    {
        GitFileState.Modified => "Змінено",
        GitFileState.Added => "Додано до індексу",
        GitFileState.Deleted => "Видалено",
        GitFileState.Renamed => "Перейменовано",
        GitFileState.Untracked => "Не відстежується git",
        GitFileState.Conflict => "Конфлікт злиття",
        GitFileState.ContainsChanges => "Усередині є зміни",
        _ => null,
    };

    public bool IsHidden => !IsParent && (Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    public string Extension => IsDirectory ? "" : Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();

    public string SizeText => IsParent ? "" :
        IsDirectory ? (isSizeCalculating ? "…" : dirSize is long s ? SizeFormat.FormatSize(s) : "<DIR>") :
        SizeFormat.FormatSize(Size);

    /// <summary>Порожньо, коли дати немає (напр. шара в списку сервера).</summary>
    public string DateText => IsParent || Modified == default ? "" : Modified.ToString("dd.MM.yyyy HH:mm");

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
        var target = to.ToList();
        // На сервері імена, що різняться лише регістром, — різні файли.
        var names = target.Any(i => i.IsRemote) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var marked = marksFrom.Where(i => i.IsMarked).Select(i => i.Name).ToHashSet(names);
        var sizes = sizesFrom.Where(i => i.IsDirectory && i.DirSize is not null)
                             .GroupBy(i => i.Name, names)
                             .ToDictionary(g => g.Key, g => g.First().DirSize, names);
        foreach (var i in target)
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
            if (Core.Vfs.VfsPath.IsRemote(location))
            {
                var remote = Core.Vfs.VfsPath.Parse(location);
                return remote.IsRoot ? remote.Host : remote.Name;
            }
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
