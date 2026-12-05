using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>
/// Меню вибору диска. Відкривається одразу: мітки й вільне місце підвантажуються у фоні, тож офлайн-диск
/// (зокрема відключений NAS) не блокує меню. Унизу — підключення й відключення мережевого диска.
/// </summary>
public static class DriveMenu
{
    public static void Show(FrameworkElement target, Action<string> open)
    {
        var menu = new ContextMenu();
        foreach (var d in DriveList.Enumerate())
        {
            var mi = new MenuItem
            {
                Header = Header(d, d.TypeName),
                Icon = new Image
                {
                    Source = d.IsNetwork ? ShellIcons.GetNetworkDrive() : ShellIcons.GetDrive(d.Root),
                    Width = 16,
                    Height = 16,
                },
            };
            mi.Click += (_, _) => open(d.Root);
            menu.Items.Add(mi);
            _ = FillAsync(mi, d);
        }

        menu.Items.Add(new Separator());
        foreach (var (glyph, title, path) in DriveList.Places())
            menu.Items.Add(Util.MakeMenuItem(glyph, title, null, () => open(path)));

        menu.Items.Add(new Separator());
        menu.Items.Add(Util.MakeMenuItem("", "Підключити мережевий диск…", null,
            () => NetworkShares.ShowMapDriveDialog(Hwnd(target))));
        menu.Items.Add(Util.MakeMenuItem("", "Відключити мережевий диск…", null,
            () => NetworkShares.ShowDisconnectDialog(Hwnd(target))));

        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    static string Header(DriveEntry d, string label) => $"_{d.Root[0]}:   {Util.EscapeAccess(label)}";

    static async Task FillAsync(MenuItem mi, DriveEntry d)
    {
        var info = await Task.Run(() => DriveList.Describe(d));
        mi.Header = Header(d, info.Label);
        mi.InputGestureText = info.Extra;
    }

    static IntPtr Hwnd(DependencyObject target) =>
        Window.GetWindow(target) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
}
