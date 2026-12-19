using System.Runtime.InteropServices;

namespace ByteCommander.Platform.Windows;

/// <summary>Стандартні іконки оболонки, які не потребують звернення до самого об'єкта.</summary>
public static class StockIcons
{
    /// <summary>Мала іконка мережевого диска (HICON, звільняє викликач); нуль — не вдалося.</summary>
    public static IntPtr NetworkDrive()
    {
        const uint DriveNet = 9, Icon = 0x100, SmallIcon = 0x1;
        var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
        return SHGetStockIconInfo(DriveNet, Icon | SmallIcon, ref info) == 0 ? info.hIcon : IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
    }

    [DllImport("shell32.dll")]
    static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);
}
