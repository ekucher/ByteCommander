using System.Windows.Media.Imaging;

namespace ByteCommander.Services;

/// <summary>Зображення для переглядача: завантаження й перехід до сусіднього файлу в теці.</summary>
public static class ImageFiles
{
    public sealed record Loaded(BitmapImage Bitmap, long Length);

    /// <returns>null — файл не вдалося відкрити як зображення.</returns>
    public static Loaded? Load(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            using (var fs = File.OpenRead(path))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = fs;
                bmp.EndInit();
            }
            bmp.Freeze();
            return new Loaded(bmp, new FileInfo(path).Length);
        }
        catch
        {
            // Не зображення або файл недоступний: переглядач покаже файл іншим способом.
            return null;
        }
    }

    /// <summary>Наступне (<paramref name="dir"/> = 1) чи попереднє (-1) зображення теки за природним порядком імен, по колу.</summary>
    /// <returns>null — теку не прочитано або зображень у ній немає.</returns>
    public static string? Neighbor(string path, int dir)
    {
        var folder = Path.GetDirectoryName(path);
        if (folder == null) return null;
        List<string> list;
        try
        {
            list = Directory.EnumerateFiles(folder).Where(ViewerDocument.IsImage).ToList();
        }
        catch
        {
            // Теку не прочитано (зникла, немає доступу): лишаємось на поточному зображенні.
            return null;
        }
        list.Sort(NativeMethods.StrCmpLogicalW);
        if (list.Count == 0) return null;
        int i = list.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        i = ((i < 0 ? 0 : i + dir) % list.Count + list.Count) % list.Count;
        return list[i];
    }
}
