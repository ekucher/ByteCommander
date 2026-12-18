using System.Windows;

namespace ByteCommander.Services;

/// <summary>Відновлення й збереження позиції, розміру та стану головного вікна між запусками.</summary>
public static class WindowPlacement
{
    /// <summary>Застосовує збережені межі до вікна (до показу): без збережених — по центру екрана.</summary>
    public static void Restore(Window window, AppSettings settings)
    {
        if (settings.Window is { } b)
        {
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (IsUsable(new Rect(b.X, b.Y, b.Width, b.Height), vs))
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = b.X;
                window.Top = b.Y;
                window.Width = b.Width;
                window.Height = b.Height;
            }
        }
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (settings.Maximized) window.WindowState = WindowState.Maximized;
    }

    /// <summary>Записує в налаштування стан вікна; для згорнутого/максимізованого — межі звичайного стану.</summary>
    public static void Capture(Window window, AppSettings settings)
    {
        settings.Maximized = window.WindowState == WindowState.Maximized;
        var r = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height)
            : window.RestoreBounds;
        settings.Window = new WindowBounds { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height };
    }

    /// <summary>Збережені межі придатні: перетинають віртуальний екран і більші за 400×300.</summary>
    internal static bool IsUsable(Rect bounds, Rect virtualScreen) =>
        virtualScreen.IntersectsWith(bounds) && bounds.Width > 400 && bounds.Height > 300;
}
