using ByteCommander.Core.Common;

namespace ByteCommander.Core.Navigation;

/// <summary>Елемент списку панелі, потрібний логіці перегляду.</summary>
public interface IPanelEntry
{
    string Name { get; }
    bool IsDirectory { get; }
    bool IsParent { get; }
    long EffectiveSize { get; }
    DateTime Modified { get; }
    string Extension { get; }
    bool IsMarked { get; set; }
}

public enum PanelSortKey { Name, Ext, Size, Date }

/// <summary>
/// Відображення вмісту панелі: фільтр, сортування, позначення, цілі операцій, рядок статусу, швидкий пошук.
/// Не знає ні про WPF, ні про диск; натуральне порівняння імен приходить портом.
/// </summary>
public sealed class PanelView<T> where T : IPanelEntry
{
    readonly IComparer<string> nameComparer;
    List<T> all = new();
    List<T> visible = new();

    public PanelView(IComparer<string> nameComparer) => this.nameComparer = nameComparer;

    public PanelSortKey SortBy { get; private set; } = PanelSortKey.Name;
    public bool SortDescending { get; private set; }
    public string Filter { get; private set; } = "";

    /// <summary>Елементи після фільтра й сортування: «..» першим, далі каталоги, далі файли.</summary>
    public IReadOnlyList<T> Items => visible;

    public void SetItems(IEnumerable<T> items)
    {
        all = items.ToList();
        Rebuild();
    }

    public void SetFilter(string? filter)
    {
        Filter = filter ?? "";
        Rebuild();
    }

    public void SetSort(PanelSortKey key, bool descending)
    {
        SortBy = key;
        SortDescending = descending;
        Rebuild();
    }

    /// <summary>Клік по колонці: той самий ключ обертає порядок, новий — Size/Date спадно, решта зростаюче.</summary>
    public void ToggleSort(PanelSortKey key)
    {
        if (SortBy == key) SortDescending = !SortDescending;
        else
        {
            SortBy = key;
            SortDescending = key is PanelSortKey.Size or PanelSortKey.Date;
        }
        Rebuild();
    }

    void Rebuild()
    {
        var parent = all.FirstOrDefault(i => i.IsParent);
        var sorted = all.Where(i => !i.IsParent &&
                                    (Filter.Length == 0 || i.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
        sorted.Sort(Compare);
        if (parent != null) sorted.Insert(0, parent);
        visible = sorted;
    }

    int Compare(T a, T b)
    {
        if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
        int r = SortBy switch
        {
            PanelSortKey.Ext => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase),
            PanelSortKey.Size => a.EffectiveSize.CompareTo(b.EffectiveSize),
            PanelSortKey.Date => a.Modified.CompareTo(b.Modified),
            _ => 0,
        };
        if (r == 0) r = nameComparer.Compare(a.Name, b.Name);
        return SortDescending ? -r : r;
    }

    /// <summary>Позначені елементи, а якщо їх немає — елемент під курсором (крім «..»).</summary>
    public IReadOnlyList<T> Targets(T? cursor)
    {
        var marked = visible.Where(i => i.IsMarked).ToList();
        if (marked.Count > 0) return marked;
        return cursor == null || cursor.IsParent ? new List<T>() : new List<T> { cursor };
    }

    public void MarkAll(bool mark)
    {
        foreach (var i in visible) if (!i.IsParent) i.IsMarked = mark;
    }

    /// <summary>Інвертує позначення лише файлів: каталоги й «..» не чіпає.</summary>
    public void Invert()
    {
        foreach (var i in visible) if (!i.IsParent && !i.IsDirectory) i.IsMarked = !i.IsMarked;
    }

    /// <summary>Позначає (або знімає позначку) за масками; під час позначення каталоги пропускаються.</summary>
    public void MarkByMask(string masks, bool select)
    {
        var parsed = NameMask.SplitMasks(masks);
        foreach (var i in visible)
        {
            if (i.IsParent || (select && i.IsDirectory)) continue;
            if (NameMask.MatchAny(parsed, i.Name)) i.IsMarked = select;
        }
    }

    /// <summary>Ліва частина рядка статусу (кількість, розмір, позначені).</summary>
    public string Status()
    {
        int files = 0, dirs = 0, marked = 0;
        long total = 0, markedSize = 0;
        foreach (var i in visible)
        {
            if (i.IsParent) continue;
            if (i.IsDirectory) dirs++;
            else
            {
                files++;
                total += i.EffectiveSize;
            }
            if (i.IsMarked)
            {
                marked++;
                markedSize += i.EffectiveSize;
            }
        }
        return marked > 0
            ? $"Виділено {marked} з {files + dirs}  ·  {SizeFormat.FormatSize(markedSize)}"
            : $"{SizeFormat.Count(dirs, "каталог", "каталоги", "каталогів")}, {SizeFormat.Count(files, "файл", "файли", "файлів")}  ·  {SizeFormat.FormatSize(total)}";
    }

    /// <summary>Права частина рядка статусу: активний фільтр.</summary>
    public string FilterStatus() => Filter.Length > 0 ? $"фільтр: «{Filter}»" : "";

    /// <summary>
    /// Індекс у <see cref="Items"/>: спершу перший елемент, що починається з префікса, потім — що містить його.
    /// Пошук іде від startIndex до кінця списку без циклічного переходу (у панелі він завжди від початку, startIndex = 0).
    /// </summary>
    public int? QuickFind(string prefix, int startIndex = 0)
    {
        int from = Math.Max(startIndex, 0);
        for (int i = from; i < visible.Count; i++)
            if (visible[i].Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return i;
        for (int i = from; i < visible.Count; i++)
            if (visible[i].Name.Contains(prefix, StringComparison.OrdinalIgnoreCase)) return i;
        return null;
    }
}
