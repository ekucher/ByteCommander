using ByteCommander.Core.Common;
using ByteCommander.Core.Compare;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Compare;

/// <summary>Підсумок порівняння каталогів для рядка стану.</summary>
internal static class CompareSummary
{
    public static string Of(FolderEntry root, bool byContent)
    {
        if (root.Error != null) return "Не вдалося прочитати: " + ExactPath.PlainMessage(root.Error);
        var counts = FolderComparer.CountBy(root);
        int Count(CountBucket bucket) => counts.GetValueOrDefault(bucket);
        if (root.Status == EntryStatus.Same) return $"Каталоги однакові  ·  {SizeFormat.Count(Count(CountBucket.Same), "файл", "файли", "файлів")}";

        string Extra(CountBucket bucket, string text) => Count(bucket) > 0 ? $"  ·  {text} {Count(bucket)}" : "";
        return $"однакових {Count(CountBucket.Same)}  ·  різних {Count(CountBucket.Different)}  ·  лише зліва {Count(CountBucket.LeftOnly)}"
            + $"  ·  лише справа {Count(CountBucket.RightOnly)}"
            + Extra(CountBucket.NotCompared, "не порівнювано (посилань)")
            + Extra(CountBucket.Uncertain, "не визначено (час на сервері ненадійний)")
            + Extra(CountBucket.NameConflict, "імен, різних лише регістром:")
            + (byContent ? "  ·  порівняно за вмістом" : "  ·  порівняно за розміром і датою");
    }
}
