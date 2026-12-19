using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ByteCommander.Platform.Windows;

/// <summary>
/// SMB-шари через мережевий клієнт Windows (ADR-0024): список шар сервера, вхід з обліковими даними
/// і стандартні діалоги підключення мережевого диска. Запам'ятовані облікові дані зберігає Windows (Credential Manager).
/// </summary>
public static class NetworkShares
{
    public const int ErrorCancelled = 1223;
    /// <summary>З цим сервером уже є сесія під іншим користувачем.</summary>
    public const int ErrorSessionConflict = 1219;

    /// <summary>Шари сервера (ім'я й тип SHARE_INFO_1). Блокує потік, доки сервер не відповість.</summary>
    /// <param name="preferredLength">Бажаний розмір порції в байтах; -1 — без обмеження.</param>
    /// <exception cref="Win32Exception">Сервер недоступний, доступ заборонено тощо.</exception>
    public static List<(string Name, uint Type)> Enumerate(string server, int preferredLength = MaxPreferredLength)
    {
        int resume = 0;
        return ReadPages(() => ReadPage(server, preferredLength, ref resume));
    }

    /// <summary>
    /// Збирає порції, доки перелік повертає <c>ERROR_MORE_DATA</c> (продовження — за resume handle).
    /// Порожня порція з «є ще» означає, що перелік не просувається, — це помилка, а не нескінченний цикл.
    /// </summary>
    internal static List<T> ReadPages<T>(Func<(int Code, IReadOnlyList<T> Items)> next)
    {
        var result = new List<T>();
        while (true)
        {
            var (code, items) = next();
            if (code is not (NerrSuccess or ErrorMoreData) || (code == ErrorMoreData && items.Count == 0))
                throw new Win32Exception(code);
            result.AddRange(items);
            if (code == NerrSuccess) return result;
        }
    }

    static (int Code, IReadOnlyList<(string Name, uint Type)> Items) ReadPage(string server, int preferredLength, ref int resume)
    {
        int rc = NetShareEnum(@"\\" + server, 1, out var buffer, preferredLength, out int read, out _, ref resume);
        try
        {
            var page = new List<(string, uint)>();
            if (rc is NerrSuccess or ErrorMoreData)
            {
                int size = Marshal.SizeOf<SHARE_INFO_1>();
                for (int i = 0; i < read; i++)
                {
                    var info = Marshal.PtrToStructure<SHARE_INFO_1>(buffer + i * size);
                    if (!string.IsNullOrEmpty(info.shi1_netname)) page.Add((info.shi1_netname, info.shi1_type));
                }
            }
            return (rc, page);
        }
        finally
        {
            if (buffer != IntPtr.Zero) _ = NetApiBufferFree(buffer);
        }
    }

    /// <summary>
    /// Підключення до <paramref name="remoteName"/> (\\сервер\шара або \\сервер\IPC$) без літери диска з вікном
    /// входу: поля порожні, «Запам'ятати» зберігає дані у Windows. Повертає код Win32: 0 — успіх,
    /// <see cref="ErrorCancelled"/> — користувач скасував.
    /// </summary>
    public static int Connect(string remoteName, IntPtr owner)
    {
        var server = remoteName.TrimStart('\\').Split('\\')[0];
        return CredentialPrompt.LogOn(
            error => CredentialPrompt.Ask(owner, server, error),
            c => Connect(remoteName, c.User, c.Password),
            c =>
            {
                // Вхід уже вдався: якщо сховище не прийняло пароль, Windows просто запитає його наступного разу.
                try { CredentialPrompt.Remember(server, c); }
                catch (Win32Exception ex) { Trace.TraceWarning("Пароль для {0} не збережено: {1}", server, ex.Message); }
            });
    }

    /// <summary>
    /// Вхід із заданими обліковими даними без вікна Windows і без збереження їх системою. Порожній користувач —
    /// поточний обліковий запис із цим паролем.
    /// </summary>
    public static int Connect(string remoteName, string user, string password)
    {
        var res = new NETRESOURCE { dwType = ResourceTypeDisk, lpRemoteName = remoteName };
        return WNetAddConnection3(IntPtr.Zero, res, password, user.Length > 0 ? user : null, 0);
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
    const int ResourceTypeDisk = 1;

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
