using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ByteCommander.Core.ButtonBars;

namespace ByteCommander.Controls;

/// <summary>
/// Ряд (чи стовпчик) значків однієї панелі кнопок. Лише показує й повідомляє про дії; дані змінює власник.
/// </summary>
public sealed class ButtonStrip : UserControl
{
    const string ButtonFormat = "ByteCommander.BarButton";
    const double Cell = 34, IconSize = 24;

    readonly WrapPanel items = new();
    readonly ScrollViewer scroll = new() { Focusable = false };
    bool vertical;
    Point pressed;
    BarButton? pressedButton;

    public ButtonStrip()
    {
        Focusable = false;
        AllowDrop = true;
        scroll.Content = items;
        Content = new Border { Child = scroll, Background = Brushes.Transparent };
        Vertical = false;
        DragOver += (_, e) => { e.Effects = Effects(e); e.Handled = true; };
        Drop += (_, e) => Dropped(null, e);
        MouseRightButtonUp += (_, e) => { e.Handled = true; MenuRequested?.Invoke(null); };
    }

    // Події несуть саму кнопку, а не номер: доки тривало перетягування чи меню, набір міг змінитися.
    public event Action<BarButton>? Clicked;
    /// <summary>Правий клік по кнопці або (null) по порожньому місцю.</summary>
    public event Action<BarButton?>? MenuRequested;
    /// <summary>Файли перетягнуто на кнопку чи (null) на порожнє місце.</summary>
    public event Action<BarButton?, string[]>? FilesDropped;
    public event Action<BarButton, BarButton>? Moved;

    public bool Vertical
    {
        get => vertical;
        set
        {
            vertical = value;
            items.Orientation = value ? Orientation.Vertical : Orientation.Horizontal;
            // Горизонтальна панель переносить значки до трьох рядів, далі прокручується.
            scroll.MaxHeight = value ? double.PositiveInfinity : 3 * Cell;
            scroll.VerticalScrollBarVisibility = value ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            // У стовпчику значки йдуть один під одним, без перенесення в другий стовпчик.
            if (value) items.Width = Cell;
        }
    }

    /// <param name="icon">Завантажує значок кнопки; поки його нема, видно літеру.</param>
    /// <param name="back">Показати кнопку «назад» першою.</param>
    public void Show(IReadOnlyList<BarButton> buttons, Func<BarButton, Task<ImageSource?>> icon, Action? back)
    {
        items.Children.Clear();
        if (back != null) items.Children.Add(Make(Glyph("\uE72B"), "Назад", back));
        foreach (var button in buttons)
        {
            FrameworkElement element = button.Kind == ButtonKind.Separator
                ? Separator()
                : Make(Letter(button), button.Title.Replace('|', '\n'), () => Clicked?.Invoke(button));
            element.AllowDrop = true;
            element.DragOver += (_, e) => { e.Effects = Effects(e); e.Handled = true; };
            element.Drop += (_, e) => Dropped(button, e);
            element.MouseRightButtonUp += (_, e) => { e.Handled = true; MenuRequested?.Invoke(button); };
            element.PreviewMouseLeftButtonDown += (_, e) => { pressed = e.GetPosition(this); pressedButton = button; };
            element.PreviewMouseMove += (s, e) => StartMove((DependencyObject)s, button, e);
            items.Children.Add(element);
            if (element is Button b) _ = SetIcon(b, button, icon);
        }
        if (buttons.Count == 0)
        {
            var hint = new TextBlock
            {
                Text = vertical ? "+" : "Перетягніть сюди програму або натисніть праву кнопку миші",
                Margin = new Thickness(8),
                VerticalAlignment = VerticalAlignment.Center,
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
            items.Children.Add(hint);
        }
    }

    static async Task SetIcon(Button target, BarButton button, Func<BarButton, Task<ImageSource?>> icon)
    {
        if (await icon(button) is { } source)
            // Обведення тінню: білі значки (набори для темних панелей) інакше зникають на світлій темі.
            target.Content = new Image
            {
                Source = source,
                Width = IconSize,
                Height = IconSize,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 3, Opacity = 0.55 },
            };
    }

    static Button Make(object content, string tip, Action click)
    {
        var b = new Button
        {
            Width = Cell,
            Height = Cell,
            Padding = new Thickness(0),
            Content = content,
            Style = UiKit.Resource<Style>(StyleKeys.IconButton),
            ToolTip = tip.Length > 0 ? tip : null,
        };
        b.Click += (_, _) => click();
        return b;
    }

    static TextBlock Glyph(string glyph)
    {
        var text = new TextBlock { Text = glyph, FontSize = 16 };
        text.SetResourceReference(TextBlock.FontFamilyProperty, StyleKeys.IconFont);
        return text;
    }

    static object Letter(BarButton button) => button.Kind switch
    {
        ButtonKind.Bar => Glyph("\uE8B7"),
        ButtonKind.Folder => Glyph(Core.Vfs.VfsPath.IsRemote(button.Target) ? "\uE968" : "\uE8B7"),
        _ => Text(button.Title.Length > 0 ? button.Title[..1].ToUpperInvariant() : "•"),
    };

    // Стиль IconButton задає шрифт значків, у якому літер немає.
    static TextBlock Text(string letter)
    {
        var text = new TextBlock { Text = letter, FontSize = 14, FontWeight = FontWeights.SemiBold };
        text.SetResourceReference(TextBlock.FontFamilyProperty, StyleKeys.UiFont);
        return text;
    }

    FrameworkElement Separator()
    {
        var line = new Border { Width = vertical ? 22 : 1, Height = vertical ? 1 : 22 };
        line.SetResourceReference(Border.BackgroundProperty, ThemeKeys.LineBrush);
        return new Border
        {
            Width = vertical ? Cell : 11,
            Height = vertical ? 11 : Cell,
            Background = Brushes.Transparent,
            Child = line,
        };
    }

    sealed record Move(ButtonStrip Strip, BarButton Button);

    void StartMove(DependencyObject source, BarButton button, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || pressedButton != button) return;
        var delta = e.GetPosition(this) - pressed;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        pressedButton = null;
        DragDrop.DoDragDrop(source, new DataObject(ButtonFormat, new Move(this, button)), DragDropEffects.Move);
    }

    DragDropEffects Effects(DragEventArgs e)
    {
        if (e.Data.GetData(ButtonFormat) is Move move)
            return move.Strip == this ? DragDropEffects.Move : DragDropEffects.None;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return DragDropEffects.None;
        // Ніколи не Move: джерело не повинно видаляти файли після перетягування на кнопку.
        return (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy;
    }

    void Dropped(BarButton? target, DragEventArgs e)
    {
        e.Handled = true;
        var effect = Effects(e);
        if (effect == DragDropEffects.None) return;
        e.Effects = effect;
        if (e.Data.GetData(ButtonFormat) is Move move)
        {
            if (target != null && target != move.Button) Moved?.Invoke(move.Button, target);
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            // Запуск чи діалог не повинні тримати джерело перетягування (Провідник).
            Dispatcher.BeginInvoke(() => FilesDropped?.Invoke(target, files));
        }
    }
}
