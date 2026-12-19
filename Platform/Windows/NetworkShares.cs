using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ByteCommander.Platform.Windows;

/// <summary>
/// SMB-шари через мережевий клієнт Windows (ADR-0024): список шар сервера, вхід з обліковими даними
/// і стандартні діалоги підключення мережевого диска. Облікові дані зберігає сама Windows (Credential Manager).
/// </summary>
public static class NetworkShares
{
    public const int ErrorCancelled = 1223;

    /// <summary>Шари сервера (ім'я й тип SHARE_INFO_1). Блокує потік, доки сервер не відповість.</summary>
    /// <exception cref="Win32Exception">Сервер недоступний, доступ заборонено тощо.</exception>
    public static List<(string Name, uint Type)> Enumerate(string server)
    {
        int resume = 0;
        int rc = NetShareEnum(@"\\" + server, 1, out var buffer, MaxPreferredLength, out int read, out _, ref resume);
        try
        {
            if (rc is not (NerrSuccess or ErrorMoreData)) throw new Win32Exception(rc);
            var result = new List<(string, uint)>(read);
            int size = Marshal.SizeOf<SHARE_INFO_1>();
            for (int i = 0; i < read; i++)
            {
                var info = Marshal.PtrToStructure<SHARE_INFO_1>(buffer + i * size);
                if (!string.IsNullOrEmpty(info.shi1_netname)) result.Add((info.shi1_netname, info.shi1_type));
            }
            return result;
        }
        finally
        {
            if (buffer != IntPtr.Zero) _ = NetApiBufferFree(buffer);
        }
    }

    /// <summary>
    /// Підключення до <paramref name="remoteName"/> (\\сервер\шара або \\сервер\IPC$) без літери диска.
    /// Windows сама показує вікно входу з галочкою «Запам'ятати». Повертає код Win32: 0 — успіх,
    /// <see cref="ErrorCancelled"/> — користувач скасував.
    /// </summary>
    public static int Connect(string remoteName, IntPtr owner)
    {
        var res = new NETRESOURCE { dwType = ResourceTypeDisk, lpRemoteName = remoteName };
        return WNetAddConnection3(owner, res, null, null, ConnectInteractive | ConnectPrompt);
    }

    /// <summary>UNC-шлях, на який відображено мережевий диск («Z:\» → «\\nas\video»), або null.</summary>
    public static string? GetMappedRemote(string driveRoot)
    {
        var buffer = new char[260];
        int len = buffer.Length;
        return WNetGetConnection(driveRoot.TrimEnd('\\'), buffer, ref len) == 0 ? new string(buffer, 0, Array.IndexOf(buffer, '\0')) : null;
    }

    /// <summary>Стандартний діалог Windows «Підключити мережевий диск».</summary>
    public static int ShowMapDriveDialog(IntPtr owner) => WNetConnectionDialog(owner, ResourceTypeDisk);

    /// <summary>Стандартний діалог Windows «Відключити мережевий диск».</summary>
    public static int ShowDisconnectDialog(IntPtr owner) => WNetDisconnectDialog(owner, ResourceTypeDisk);

    const int NerrSuccess = 0, ErrorMoreData = 234, MaxPreferredLength = -1;
    const int ResourceTypeDisk = 1, ConnectInteractive = 0x8, ConnectPrompt = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHARE_INFO_1
    {
        public string shi1_netname;
        public uint shi1_type;
        public string shi1_remark;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    sealed class NETRESOURCE
    {
        public int dwScope;
        public int dwType;
        public int dwDisplayType;
        public int dwUsage;
        public string? lpLocalName;
        public string? lpRemoteName;
        public string? lpComment;
        public string? lpProvider;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetShareEnum(string serverName, int level, out IntPtr bufPtr, int prefMaxLen,
        out int entriesRead, out int totalEntries, ref int resumeHandle);

    [DllImport("netapi32.dll")]
    static extern int NetApiBufferFree(IntPtr buffer);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetAddConnection3(IntPtr hwndOwner, NETRESOURCE netResource, string? password, string? userName, int flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetGetConnection(string localName, [Out] char[] remoteName, ref int length);

    [DllImport("mpr.dll")]
    static extern int WNetConnectionDialog(IntPtr hwnd, int type);

    [DllImport("mpr.dll")]
    static extern int WNetDisconnectDialog(IntPtr hwnd, int type);
}
