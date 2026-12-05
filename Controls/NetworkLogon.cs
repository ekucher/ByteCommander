using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>
/// Вхід на мережеву шару: якщо відкрити UNC-шлях не вдалося через облікові дані, Windows показує своє вікно
/// входу (з «Запам'ятати»), і завантаження повторюється один раз.
/// </summary>
public static class NetworkLogon
{
    public static T Run<T>(Window? owner, string path, Func<string, T> load)
    {
        try
        {
            return load(path);
        }
        catch (Exception ex) when (UncPath.NeedsCredentials(UncPath.Win32ErrorOf(ex)) && UncPath.LogonTarget(path) is not null)
        {
            var hwnd = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
            int rc = NetworkShares.Connect(UncPath.LogonTarget(path)!, hwnd);
            if (rc == NetworkShares.ErrorCancelled) throw;
            if (rc != 0) throw new Win32Exception(rc);
            return load(path);
        }
    }
}
