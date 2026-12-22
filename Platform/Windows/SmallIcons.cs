using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ByteCommander.Platform.Windows;

/// <summary>Малі іконки оболонки як заморожені зображення (придатні для будь-якого потоку).</summary>
public static class SmallIcons
{
    // Для цих типів іконка залежить від конкретного файлу, а не від розширення.
    static readonly HashSet<string> PerFile = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".lnk", ".ico", ".url", ".cur", ".ani", ".scr", ".msc", ".appref-ms" };

    /// <summary>Чи залежить іконка цього типу від конкретного файлу (тоді його доводиться читати).</summary>
    public static bool IsPerFile(string extension) => PerFile.Contains(extension);

    /// <summary>Загальна іконка каталогу; диска не читає.</summary>
    public static ImageSource? OfFolder() => Load("folder", FILE_ATTRIBUTE_DIRECTORY, SHGFI_USEFILEATTRIBUTES);

    /// <summary>Загальна іконка типу за розширенням (з крапкою або порожнім); диска не читає.</summary>
    public static ImageSource? OfExtension(string extension) =>
        Load("x" + extension, FILE_ATTRIBUTE_NORMAL, SHGFI_USEFILEATTRIBUTES);

    /// <summary>Іконка наявного файлу чи диска. Читає його, тож може чекати носій; null — прочитати не вдалося.</summary>
    public static ImageSource? OfPath(string path) => Load(path, 0, 0);

    /// <summary>Перетворює HICON на заморожене зображення і звільняє іконку.</summary>
    public static ImageSource? ToImage(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    static ImageSource? Load(string path, uint attributes, uint flags)
    {
        var info = new SHFILEINFO();
        var res = SHGetFileInfo(path, attributes, ref info, (uint)Marshal.SizeOf(info), SHGFI_ICON | SHGFI_SMALLICON | flags);
        return res == IntPtr.Zero ? null : ToImage(info.hIcon);
    }

    const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10;
    const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);
}
