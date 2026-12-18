using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ByteCommander.Services;

/// <summary>Які файли показує перегляд у панелі та читання зображень для нього.</summary>
public static class MediaFiles
{
    const int MaxWidth = 2560;

    static readonly string[] Images = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp"];
    static readonly string[] Videos = [".mp4", ".m4v", ".mov", ".avi", ".wmv", ".mkv", ".webm", ".mpg", ".mpeg"];

    /// <summary>
    /// Відео в панелі відтворює <c>MediaElement</c>, якому потрібен компонент Windows Media Player;
    /// у деяких Windows його немає.
    /// </summary>
    public static bool HasVideoPlayer { get; } =
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wmp.dll"));

    public static bool IsImage(string name) => Images.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    public static bool IsVideo(string name) => Videos.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    public static bool IsMedia(string name) => IsImage(name) || IsVideo(name);

    /// <summary>
    /// Зображення, повернуте за позначкою EXIF і зменшене до розумної ширини. Файл після читання не тримається.
    /// Читати не з UI-потоку.
    /// </summary>
    public static (BitmapSource Image, int Width, int Height) LoadImage(string path)
    {
        using var file = SharedFile.OpenShared(path, FileOptions.SequentialScan);
        var frame = BitmapFrame.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        int width = frame.PixelWidth, height = frame.PixelHeight;
        double angle = Angle(frame.Metadata as BitmapMetadata);

        file.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = file;
        if (width > MaxWidth) image.DecodePixelWidth = MaxWidth;
        image.EndInit();

        BitmapSource result = angle == 0 ? image : new TransformedBitmap(image, new RotateTransform(angle));
        result.Freeze();
        return angle is 90 or 270 ? (result, height, width) : (result, width, height);
    }

    static double Angle(BitmapMetadata? metadata)
    {
        try
        {
            return metadata?.GetQuery("/app1/ifd/{ushort=274}") switch
            {
                (ushort)3 => 180,
                (ushort)6 => 90,
                (ushort)8 => 270,
                _ => 0,
            };
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return 0;
        }
    }
}
