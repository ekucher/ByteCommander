using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Compare;

/// <summary>Рядок дерева порівняння каталогів.</summary>
public sealed class FolderRow : INotifyPropertyChanged
{
    OwnIcon? ownIcon;

    public required FolderEntry Entry { get; init; }
    public int Depth { get; init; }
    public bool Expanded { get; init; }
    /// <summary>Бік — каталог сервера: його шляхи на цьому комп’ютері нічого не означають.</summary>
    public bool LeftOnServer { get; init; }
    public bool RightOnServer { get; init; }

    public EntryStatus Status => Entry.Status;
    public string Name => Entry is { Left.Name: { } l, Right.Name: { } r } && l != r ? $"{l} ↔ {r}" : Entry.Name;
    public Thickness Indent => new(Depth * 18, 0, 0, 0);
    public string Expander => Entry.IsDirectory && Entry.Children.Count > 0 ? (Expanded ? "" : "") : "";

    /// <summary>Загальна іконка типу, а для .exe, .lnk тощо — власна, щойно завантажиться у фоні.</summary>
    public ImageSource? Icon
    {
        get
        {
            var common = ShellIcons.Get(Entry.Name, Entry.IsDirectory);
            if (Entry.IsDirectory || (Entry.Left ?? Entry.Right) is not { } file || !ShellIcons.IsPerFile(Path.GetExtension(file.Name))
                || (LeftPath ?? RightPath) is not { } path) return common;
            ownIcon ??= new OwnIcon(path, () => PropertyChanged?.Invoke(this, new(nameof(Icon))), OwnIconLoader.Shared);
            return ownIcon.Image ?? common;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string LeftSize => Size(Entry.Left);
    public string RightSize => Size(Entry.Right);
    public string LeftDate => Date(Entry.Left);
    public string RightDate => Date(Entry.Right);

    /// <summary>
    /// Точний шлях файлу з кожного боку — для вікон і оболонки, які префікса <c>\\?\</c> самі не додають; null — там його
    /// немає або він на сервері.
    /// </summary>
    public string? LeftPath => !LeftOnServer && Entry.LeftPath is { } path ? ExactPath.Exact(path) : null;
    public string? RightPath => !RightOnServer && Entry.RightPath is { } path ? ExactPath.Exact(path) : null;

    public bool IsLink => Entry.IsLink;

    public string StatusMark => Entry.Status == EntryStatus.Different
        ? (Entry.LeftNewer ? "≠ ◀" : Entry.RightNewer ? "≠ ▶" : "≠")
        : EntryStatusInfo.Of(Entry.Status).Mark;

    public string StatusText
    {
        get
        {
            var info = EntryStatusInfo.Of(Entry.Status);
            string text = Entry.IsLink && Entry.Status == EntryStatus.NotCompared ? EntryStatusInfo.LinkText
                : Entry.IsDirectory ? info.DirectoryText : info.Text;
            if (Entry.Status == EntryStatus.Different && !Entry.IsDirectory)
                text += Entry.LeftNewer ? " — лівий новіший" : Entry.RightNewer ? " — правий новіший" : "";
            if (HasForeignName) text += " · Ім’я неприпустиме у Windows — не копіюється на цей комп’ютер";
            return text + (Entry.Error != null ? $" ({ExactPath.PlainMessage(Entry.Error)})" : "");
        }
    }

    /// <summary>Є лише на сервері, і файл із таким іменем на цьому комп’ютері не створити.</summary>
    bool HasForeignName => Entry switch
    {
        { Left: null, Right: { } only } => RightOnServer && !FileOperation.IsLocalName(only.Name),
        { Right: null, Left: { } only } => LeftOnServer && !FileOperation.IsLocalName(only.Name),
        _ => false,
    };

    static string Size(VfsEntry? f) => f == null ? "" : f.IsDirectory ? "<DIR>" : SizeFormat.FormatSize(f.Size);

    /// <summary>Невідомий час показується початком відліку Windows — так його завжди віддавала файлова система.</summary>
    static string Date(VfsEntry? f) => f == null ? ""
        : (f.ModifiedUtc == default ? DateTime.FromFileTimeUtc(0) : f.ModifiedUtc).ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}
