using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ByteCommander.Controls;

/// <summary>
/// Кнопки стовпчика міняються місцями перетягуванням. Порядок — список ключів (<c>Tag</c> кнопки,
/// «-» — роздільник); кнопки, яких у збереженому порядку немає (нові), стають у кінець.
/// </summary>
public static class ReorderableColumn
{
    const string Format = "ByteCommander.ToolbarButton", Separator = "-";

    // Кнопка без команди (тема) розпізнається за іменем.
    static string Key(UIElement element) => element is Button b ? b.Tag as string ?? b.Name : Separator;

    public static List<string> Order(Panel column) => column.Children.Cast<UIElement>().Select(Key).ToList();

    public static void Apply(Panel column, IReadOnlyList<string> order)
    {
        if (order.Count == 0) return;
        var rest = column.Children.Cast<UIElement>().ToList();
        var sorted = new List<UIElement>();
        foreach (var key in order)
        {
            if (rest.FirstOrDefault(e => Key(e) == key) is not { } element) continue;
            sorted.Add(element);
            rest.Remove(element);
        }
        column.Children.Clear();
        foreach (var element in sorted.Concat(rest.Where(e => Key(e) != Separator))) column.Children.Add(element);
    }

    /// <summary>Переносить елемент на місце перед чи після <paramref name="target"/>.</summary>
    public static void Move(Panel column, UIElement moved, UIElement target, bool after)
    {
        if (moved == target) return;
        int from = column.Children.IndexOf(moved);
        int to = column.Children.IndexOf(target) + (after ? 1 : 0);
        if (from < 0 || to < 0) return;
        if (from < to) to--;
        if (from == to) return;
        column.Children.RemoveAt(from);
        column.Children.Insert(to, moved);
    }

    public static void Attach(Panel column, IReadOnlyList<string> order, Action<List<string>> changed)
    {
        Apply(column, order);
        Button? pressed = null;
        Point start = default;
        column.AllowDrop = true;
        column.Background ??= System.Windows.Media.Brushes.Transparent;

        column.PreviewMouseLeftButtonDown += (_, e) =>
        {
            pressed = column.Children.OfType<Button>().FirstOrDefault(b => b.IsMouseOver);
            start = e.GetPosition(column);
        };
        column.PreviewMouseMove += (_, e) =>
        {
            if (pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(column) - start;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var button = pressed;
            pressed = null;
            var before = Order(column);
            // Захоплення відпускається, щоб відпускання миші не спрацювало як клік.
            button.ReleaseMouseCapture();
            button.Opacity = 0.45;
            DragDrop.DoDragDrop(button, new DataObject(Format, button), DragDropEffects.Move);
            button.Opacity = 1;
            var after = Order(column);
            if (!after.SequenceEqual(before)) changed(after);
        };
        column.DragOver += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(Format) is not Button button || !column.Children.Contains(button))
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            e.Effects = DragDropEffects.Move;
            // Кнопка переставляється одразу під курсором — видно, де вона стане.
            foreach (var target in column.Children.OfType<FrameworkElement>())
            {
                double y = e.GetPosition(target).Y;
                if (y < 0 || y >= target.ActualHeight) continue;
                Move(column, button, target, y > target.ActualHeight / 2);
                break;
            }
        };
        column.Drop += (_, e) => e.Handled = true;
    }
}
