using System.ComponentModel;

namespace ByteCommander.Platform.Windows;

/// <summary>
/// Розбір UNC-шляхів (\\сервер\шара\…) і класифікація мережевих помилок. Лише рядки, без звернень до мережі.
/// </summary>
public static class UncPath
{
    static readonly char[] Separators = ['\\', '/'];

    /// <summary>Чи це звичайний UNC-шлях (сервер, шара або глибше), а не <c>\\?\</c> чи <c>\\.\</c>.</summary>
    public static bool IsUnc(string path) => Parts(path) is { Length: > 0 };

    /// <summary>Ім'я сервера, якщо шлях — корінь сервера без шари («\\nas» або «\\nas\»); інакше null.</summary>
    public static string? ServerOf(string path) => Parts(path) is [var server] ? server : null;

    /// <summary>Сервер і шара, якщо шлях — рівно корінь шари («\\nas\video»); інакше null.</summary>
    public static (string Server, string Share)? SplitShareRoot(string path) =>
        Parts(path) is [var server, var share] ? (server, share) : null;

    /// <summary>Корінь шари для будь-якого шляху всередині неї («\\nas\video\2024» → «\\nas\video»).</summary>
    public static string? ShareRootOf(string path) =>
        Parts(path) is { Length: >= 2 } p ? $@"\\{p[0]}\{p[1]}" : null;

    /// <summary>Корінь сервера для кореня шари («\\nas\video» → «\\nas»); інакше null.</summary>
    public static string? ServerRootOf(string path) => SplitShareRoot(path) is { } r ? @"\\" + r.Server : null;

    /// <summary>
    /// Ресурс, до якого треба увійти, щоб відкрити <paramref name="path"/> після помилки <paramref name="win32Error"/>:
    /// шара або IPC$ сервера (для списку шар). null — вхід не допоможе: помилка не про облікові дані, або шара
    /// відкривається (<paramref name="canList"/>), тобто відмова — це права на конкретний каталог усередині.
    /// </summary>
    public static string? LogonTarget(string path, int win32Error, Func<string, bool> canList)
    {
        if (!NeedsCredentials(win32Error)) return null;
        if (ServerOf(path) is { } server) return $@"\\{server}\IPC$";
        if (ShareRootOf(path) is not { } root) return null;
        return SplitShareRoot(path) is null && canList(root) ? null : root;
    }

    /// <summary>Помилки Win32, які може виправити вхід з іншими обліковими даними.</summary>
    public static bool NeedsCredentials(int win32Error) => win32Error is
        5      // ERROR_ACCESS_DENIED
        or 86  // ERROR_INVALID_PASSWORD
        or 1244 // ERROR_NOT_AUTHENTICATED
        or 1326; // ERROR_LOGON_FAILURE

    /// <summary>Код Win32 з винятку .NET (IOException з HRESULT 0x8007xxxx, Win32Exception); 0 — невідомо.</summary>
    public static int Win32ErrorOf(Exception ex) => ex switch
    {
        Win32Exception w => w.NativeErrorCode,
        _ when ((uint)ex.HResult & 0xFFFF0000) == 0x80070000 => ex.HResult & 0xFFFF,
        _ => 0,
    };

    /// <summary>
    /// Шари, які показувати в списку сервера: лише дискові; адміністративні (C$, ADMIN$) і приховані (ім'я на $)
    /// — тільки разом із прихованими файлами.
    /// </summary>
    public static List<string> VisibleShares(IEnumerable<(string Name, uint Type)> shares, bool includeHidden)
    {
        const uint TypeMask = 0xFF, Disk = 0, Special = 0x80000000;
        return shares
            .Where(s => (s.Type & TypeMask) == Disk)
            .Where(s => includeHidden || ((s.Type & Special) == 0 && !s.Name.EndsWith('$')))
            .Select(s => s.Name)
            .ToList();
    }

    static string[]? Parts(string path)
    {
        var p = path.Trim().Trim('"');
        if (p.Length < 3 || !IsSeparator(p[0]) || !IsSeparator(p[1]) || p[2] is '?' or '.' || IsSeparator(p[2])) return null;
        return p[2..].Split(Separators, StringSplitOptions.RemoveEmptyEntries);
    }

    static bool IsSeparator(char c) => c is '\\' or '/';
}
