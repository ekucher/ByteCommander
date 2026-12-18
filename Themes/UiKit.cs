using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ByteCommander.Core.Commands;

namespace ByteCommander.Themes;

/// <summary>Спільні WPF-помічники оформлення: тема й шрифт вікон, ресурси, піктограми, пункти меню.</summary>
public static class UiKit
{
    /// <summary>Екранування підкреслень, щоб WPF не робив із них клавіші доступу.</summary>
    public static string EscapeAccess(string s) => s.Replace("_", "__");

    /// <summary>Найближчий предок (або сам елемент) типу <typeparamref name="T"/> у візуальному чи логічному дереві; null, якщо немає.</summary>
    public static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    /// <summary>Тло й текст вікна через посилання на ресурси — вікно перефарбовується при зміні теми.</summary>
    public static void ApplyWindowTheme(Window w)
    {
        w.SetResourceReference(Control.BackgroundProperty, ThemeKeys.BgBrush);
        w.SetResourceReference(Control.ForegroundProperty, ThemeKeys.TextBrush);
        ApplyUiFont(w);
    }

    /// <summary>Шрифт інтерфейсу застосунку (як у головному вікні).</summary>
    public static void ApplyUiFont(Control c)
    {
        c.FontFamily = Resource<FontFamily>(StyleKeys.UiFont);
        c.FontSize = 13;
    }

    /// <summary>Ресурс застосунку за ключем (див. <see cref="ThemeKeys"/>, <see cref="StyleKeys"/>).</summary>
    public static T Resource<T>(string key) => (T)Application.Current.FindResource(key);

    public static FontFamily IconFont => Resource<FontFamily>(StyleKeys.IconFont);

    public static TextBlock Glyph(string glyph, double size = 14) => new()
    {
        Text = glyph,
        FontFamily = IconFont,
        FontSize = size,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static MenuItem MakeMenuItem(string glyph, string header, string? gesture, Action action, bool enabled = true)
    {
        var mi = new MenuItem
        {
            Header = header,
            InputGestureText = gesture ?? "",
            IsEnabled = enabled,
            Icon = Glyph(glyph),
        };
        mi.Click += (_, _) => action();
        return mi;
    }

    /// <summary>Кнопка нижньої F-панелі: «клавіша  підпис»; клік виконує команду, підказка — її заголовок.</summary>
    public static Button MakeFKeyButton(Command<Hotkey> cmd, string label)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var keyText = new TextBlock { Text = cmd.Keys[0].ToString(), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 6, 0) };
        keyText.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.AccentBrush);
        sp.Children.Add(keyText);
        var labelText = new TextBlock { Text = label };
        labelText.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
        sp.Children.Add(labelText);
        var b = new Button { Content = sp, Style = Resource<Style>(StyleKeys.FKeyButton), ToolTip = cmd.Title };
        b.Click += (_, _) => cmd.Run();
        return b;
    }
}
