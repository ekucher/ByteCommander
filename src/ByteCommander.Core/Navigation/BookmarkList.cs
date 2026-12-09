namespace ByteCommander.Core.Navigation;

/// <summary>Що зробив <see cref="BookmarkList.Toggle"/>.</summary>
public enum BookmarkChange { Added, Removed }

/// <summary>
/// Закладки-каталоги поверх переданого списку (той самий список, що зберігається в налаштуваннях).
/// Шляхи порівнюються без урахування регістру; збереження — справа викликача.
/// </summary>
public sealed class BookmarkList(List<string> items)
{
    public IReadOnlyList<string> Items => items;

    public bool Contains(string path) => items.Contains(path, StringComparer.OrdinalIgnoreCase);

    /// <summary>Прибирає закладку, якщо вона є (видаляється збережений запис), інакше додає шлях як є.</summary>
    public BookmarkChange Toggle(string path)
    {
        var existing = items.FirstOrDefault(b => string.Equals(b, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            items.Remove(existing);
            return BookmarkChange.Removed;
        }
        items.Add(path);
        return BookmarkChange.Added;
    }
}
