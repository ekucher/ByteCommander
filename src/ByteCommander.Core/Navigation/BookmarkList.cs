namespace ByteCommander.Core.Navigation;

/// <summary>Що зробив <see cref="BookmarkList.Toggle"/>.</summary>
public enum BookmarkChange { Added, Removed }

/// <summary>Швидкий каталог: шлях, назва в меню (порожня — показується шлях) і група-підменю (порожня — без групи).</summary>
public sealed record BookmarkEntry(string Path, string Name = "", string Group = "");

/// <summary>
/// Швидкі каталоги (закладки) поверх переданих списків — тих самих, що зберігаються в налаштуваннях: порядок задають
/// шляхи, а назви й групи лежать окремо, тож старіша версія програми бачить звичний список шляхів.
/// Шляхи порівнюються без урахування регістру; збереження — справа викликача.
/// </summary>
/// <param name="labels">Лише записи з назвою чи групою; запис для шляху, якого немає в <paramref name="items"/>, не показується.</param>
public sealed class BookmarkList(List<string> items, List<BookmarkEntry> labels)
{
    public BookmarkList(List<string> items) : this(items, [])
    {
    }

    public IReadOnlyList<string> Items => items;

    public IReadOnlyList<BookmarkEntry> Entries =>
        items.Select(path => labels.Find(l => Same(l.Path, path)) is { } label ? label with { Path = path } : new BookmarkEntry(path)).ToList();

    public bool Contains(string path) => items.Contains(path, StringComparer.OrdinalIgnoreCase);

    /// <summary>Прибирає закладку, якщо вона є (видаляється збережений запис), інакше додає шлях як є.</summary>
    public BookmarkChange Toggle(string path)
    {
        // Назва давно прибраного каталогу (його могла прибрати старіша версія) не повинна повернутися разом зі шляхом.
        labels.RemoveAll(l => Same(l.Path, path));
        var existing = items.FirstOrDefault(b => Same(b, path));
        if (existing != null)
        {
            items.Remove(existing);
            return BookmarkChange.Removed;
        }
        items.Add(path);
        return BookmarkChange.Added;
    }

    /// <summary>Замінює весь перелік; повторений шлях лишається один раз — перший.</summary>
    public void Replace(IEnumerable<BookmarkEntry> entries)
    {
        var kept = entries.DistinctBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
        items.Clear();
        items.AddRange(kept.Select(e => e.Path));
        labels.Clear();
        labels.AddRange(kept.Where(e => e.Name.Length > 0 || e.Group.Length > 0));
    }

    /// <summary>Чому запис не можна додати до решти; null — можна.</summary>
    public static string? Check(BookmarkEntry entry, IEnumerable<BookmarkEntry> others) =>
        entry.Path.Length == 0 ? "Вкажіть каталог."
        : others.Any(o => Same(o.Path, entry.Path)) ? "Цей каталог уже є в переліку."
        : null;

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
