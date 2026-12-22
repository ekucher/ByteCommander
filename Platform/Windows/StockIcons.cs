using System.Runtime.InteropServices;

namespace ByteCommander.Platform.Windows;

/// <summary>Стандартні іконки оболонки, які не потребують звернення до самого об'єкта.</summary>
public static class StockIcons
{
    /// <summary>Мала іконка диска такого типу (HICON, звільняє викликач); нуль — не вдалося.</summary>
    public static IntPtr Drive(DriveType type)
    {
        SmallIcons.EnsureShellReady();
        const uint Icon = 0x100, SmallIcon = 0x1;
        // SHSTOCKICONID: SIID_DRIVEREMOVE, DRIVENET, DRIVECD, DRIVERAM, DRIVEFIXED.
        uint id = type switch
        {
            DriveType.Removable => 7,
            DriveType.Network => 9,
            DriveType.CDRom => 11,
            DriveType.Ram => 12,
            _ => 8,
        };
        var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
        return SHGetStockIconInfo(id, Icon | SmallIcon, ref info) == 0 ? info.hIcon : IntPtr.Zero;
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
