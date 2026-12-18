namespace ByteCommander.Core.Navigation;

/// <summary>Вміст каталогу, який повернуло завантаження: нормалізований шлях і елементи.</summary>
public sealed class Listing<T>
{
    public Listing(string path, IReadOnlyList<T> items)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(items);
        Path = path;
        Items = items;
    }

    /// <summary>Нормалізований шлях каталогу; саме він потрапляє в історію й <see cref="PanelModel{T}.CurrentPath"/>.</summary>
    public string Path { get; }

    public IReadOnlyList<T> Items { get; }
}
