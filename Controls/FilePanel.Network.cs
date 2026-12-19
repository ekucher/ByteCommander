using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Controls;

// Мережеві шари: список шар сервера («\\nas») і вхід з обліковими даними (ADR-0024).
public partial class FilePanel
{
    /// <summary>Панель показує список шар сервера: він лише для переходу, операцій над шарами немає.</summary>
    public bool IsShareList => UncPath.ServerOf(CurrentPath) is not null;

    /// <summary>Вікно входу Windows; true — увійшли, завантаження варто повторити.</summary>
    /// <exception cref="Win32Exception">Увійти не вдалося.</exception>
    bool IPanelNavigationHost.TryLogon(string path, Exception error)
    {
        if (UncPath.LogonTarget(path, UncPath.Win32ErrorOf(error), LocalPaths.CanList) is not { } target) return false;
        var owner = Owner is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        int rc = NetworkShares.Connect(target, owner);
        if (rc == NetworkShares.ErrorCancelled) return false;
        if (rc != 0) throw new Win32Exception(rc);
        return true;
    }
}
