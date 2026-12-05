using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ByteCommander.Services;

public static class NativeMethods
{
    // ---------- Природне сортування як у Провіднику ----------
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    public static extern int StrCmpLogicalW(string a, string b);

    // ---------- Іконки ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    public const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10;
    public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
    }

    public const uint SIID_DRIVENET = 9, SHGSI_ICON = 0x100, SHGSI_SMALLICON = 0x1;

    [DllImport("shell32.dll")]
    public static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);

    // ---------- Кошик ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    const uint FO_DELETE = 3;
    const ushort FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>Код <see cref="Recycle"/>: кошик не вміє працювати з таким ім’ям; нічого не видалено.</summary>
    public const int RecycleUnsupportedName = -1;

    /// <summary>Переміщує файли/каталоги до кошика. Повертає 0 у разі успіху.</summary>
    public static int Recycle(IReadOnlyList<string> paths)
    {
        // SHFileOperation відкинув би крапку чи пробіл у кінці й видалив сусідній об’єкт.
        if (paths.Any(Util.NeedsExact)) return RecycleUnsupportedName;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = string.Join("\0", paths) + "\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING,
        };
        return SHFileOperation(ref op);
    }

    // ---------- Властивості файлу ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string? lpVerb;
        public string? lpFile;
        public string? lpParameters;
        public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    public static void ShowProperties(string path, IntPtr hwnd)
    {
        if (Util.NeedsExact(path)) return;   // показала б властивості іншого об’єкта
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = 0x0000000C, // SEE_MASK_INVOKEIDLIST
            hwnd = hwnd,
            lpVerb = "properties",
            lpFile = path,
            nShow = 5,
        };
        ShellExecuteEx(ref info);
    }

    // ---------- Жорсткі посилання ----------
    [StructLayout(LayoutKind.Sequential)]
    struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

    /// <summary>Скільки імен (жорстких посилань) має файл; 1 — звичайний файл.</summary>
    public static int HardLinkCount(string path)
    {
        using var fs = Util.OpenShared(path);
        return GetFileInformationByHandle(fs.SafeFileHandle, out var info) ? (int)info.NumberOfLinks : 1;
    }

    /// <summary>
    /// Чи файл, відкритий дескриптором, — той самий, що зараз лежить за <paramref name="path"/>
    /// (збігаються серійний номер тому та ідентифікатор файлу). Після ротації логу перейменуванням
    /// дескриптор лишається на старому файлі, а за шляхом з’являється новий — тоді false.
    /// null — порівняти не вдалося (файл за шляхом недоступний).
    /// </summary>
    public static bool? IsSameFile(Microsoft.Win32.SafeHandles.SafeFileHandle handle, string path)
    {
        try
        {
            using var other = Util.OpenShared(path);
            if (!GetFileInformationByHandle(handle, out var a) || !GetFileInformationByHandle(other.SafeFileHandle, out var b)) return null;
            return a.VolumeSerialNumber == b.VolumeSerialNumber && a.FileIndexHigh == b.FileIndexHigh && a.FileIndexLow == b.FileIndexLow;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---------- Тотожність об’єктів файлової системи ----------
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, FileShare share,
        IntPtr security, FileMode disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file,
        [Out] char[] path, uint length, uint flags);

    const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000; // без нього не відкрити каталог

    /// <summary>Повний шлях, придатний для прямих викликів WinAPI навіть понад 260 символів.</summary>
    static string Extended(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length < 248 || full.StartsWith(@"\\?\")) return full;
        return full.StartsWith(@"\\") ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    /// <summary>Дескриптор лише для запиту відомостей: годиться для каталогу й для зайнятого файлу. Іде за посиланнями.</summary>
    static Microsoft.Win32.SafeHandles.SafeFileHandle OpenForQuery(string path)
    {
        return CreateFile(Extended(path), 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open,
            FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr FindFirstFileNameW(string name, uint flags, ref uint length, [Out] char[] linkName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool FindNextFileNameW(IntPtr find, ref uint length, [Out] char[] linkName);

    /// <summary>
    /// Ще одне ім’я (жорстке посилання) того самого файлу, крім <paramref name="path"/>. null — інших імен немає
    /// або файлова система не дає їх перелічити.
    /// </summary>
    public static string? OtherHardLink(string path)
    {
        var own = FinalPath(path);
        if (own == null || Path.GetPathRoot(own) is not { } root) return null;
        var buf = new char[32768];
        uint length = (uint)buf.Length;
        var find = FindFirstFileNameW(Extended(path), 0, ref length, buf);
        if (find == new IntPtr(-1)) return null;
        try
        {
            do
            {
                // Імена повертаються відносно кореня тому: «\каталог\файл».
                var name = root.TrimEnd('\\') + new string(buf, 0, Array.IndexOf(buf, '\0'));
                if (!string.Equals(name, own, StringComparison.OrdinalIgnoreCase)) return Util.Exact(name);
                length = (uint)buf.Length;
            }
            while (FindNextFileNameW(find, ref length, buf));
            return null;
        }
        finally
        {
            FindClose(find);
        }
    }

    static (uint Volume, uint High, uint Low)? ObjectId(string path)
    {
        using var h = OpenForQuery(path);
        if (h.IsInvalid || !GetFileInformationByHandle(h, out var i)) return null;
        // Нульовий ідентифікатор віддають файлові системи, які його не підтримують.
        if (i.FileIndexHigh == 0 && i.FileIndexLow == 0) return null;
        return (i.VolumeSerialNumber, i.FileIndexHigh, i.FileIndexLow);
    }

    /// <summary>
    /// Чи два шляхи ведуть до того самого файлу або каталогу — через <c>subst</c>, точку з’єднання, посилання,
    /// мережевий шлях чи жорстке посилання. Порівнювати самі рядки шляхів для цього недостатньо.
    /// null — з’ясувати не вдалося.
    /// </summary>
    public static bool? IsSameObject(string a, string b) =>
        ObjectId(a) is { } x && ObjectId(b) is { } y ? x == y : null;

    /// <summary>Справжній шлях наявного об’єкта: з розкритими <c>subst</c>, точками з’єднання й посиланнями. null — невідомо.</summary>
    public static string? FinalPath(string path)
    {
        using var h = OpenForQuery(path);
        if (h.IsInvalid) return null;
        var buf = new char[32768];
        uint n = GetFinalPathNameByHandle(h, buf, (uint)buf.Length, 0);
        if (n == 0 || n >= buf.Length) return null;
        var s = new string(buf, 0, (int)n);
        if (s.StartsWith(@"\\?\UNC\")) return @"\\" + s[8..];
        return s.StartsWith(@"\\?\") ? s[4..] : s;
    }

    // ---------- Іменовані потоки NTFS ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WIN32_FIND_STREAM_DATA
    {
        public long StreamSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string cStreamName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr FindFirstStreamW(string name, int level, out WIN32_FIND_STREAM_DATA data, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool FindNextStreamW(IntPtr find, out WIN32_FIND_STREAM_DATA data);

    [DllImport("kernel32.dll")]
    static extern bool FindClose(IntPtr find);

    const int ERROR_INVALID_FUNCTION = 1, ERROR_HANDLE_EOF = 38, ERROR_NOT_SUPPORTED = 50, ERROR_INVALID_PARAMETER = 87;

    /// <summary>
    /// Іменовані потоки файлу у вигляді «:назва:$DATA» (без основного). Порожньо, якщо їх немає або файлова система
    /// їх не підтримує. Інший збій — виняток: інакше переміщення мовчки втратило б потоки.
    /// </summary>
    public static List<string> AlternateStreams(string path)
    {
        var result = new List<string>();
        var find = FindFirstStreamW(Extended(path), 0, out var data, 0);
        if (find == new IntPtr(-1))
        {
            int error = Marshal.GetLastWin32Error();
            if (error is ERROR_HANDLE_EOF or ERROR_INVALID_FUNCTION or ERROR_NOT_SUPPORTED or ERROR_INVALID_PARAMETER) return result;
            throw new IOException(new System.ComponentModel.Win32Exception(error).Message);
        }
        try
        {
            do
            {
                if (data.cStreamName != "::$DATA") result.Add(data.cStreamName);
            }
            while (FindNextStreamW(find, out data));
            int error = Marshal.GetLastWin32Error();
            if (error != ERROR_HANDLE_EOF) throw new IOException(new System.ComponentModel.Win32Exception(error).Message);
        }
        finally
        {
            FindClose(find);
        }
        return result;
    }

    // ---------- Темний заголовок вікна ----------
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>
    /// Оформлення заголовка вікна через DWM: темний/світлий режим, колір заголовка (Windows 11) і заокруглені кути.
    /// Що саме ставити, вирішує <see cref="ThemeManager"/>; тут лише виклики WinAPI.
    /// </summary>
    public static void SetWindowChrome(IntPtr hwnd, bool dark, System.Windows.Media.Color? caption)
    {
        if (hwnd == IntPtr.Zero) return;
        int darkMode = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref darkMode, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
        if (caption is { } c)
        {
            int colorRef = c.R | c.G << 8 | c.B << 16;                  // COLORREF (0x00BBGGRR)
            DwmSetWindowAttribute(hwnd, 35, ref colorRef, sizeof(int)); // DWMWA_CAPTION_COLOR (Windows 11)
        }
        int round = 2;
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));        // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
    }
}
