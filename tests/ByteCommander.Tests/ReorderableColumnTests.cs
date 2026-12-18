using System.Windows.Controls;
using ByteCommander.Controls;

namespace ByteCommander.Tests;

public sealed class ReorderableColumnTests
{
    static void Sta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    static StackPanel Column()
    {
        var column = new StackPanel();
        foreach (var key in new[] { "a", "-", "b", "c" })
            column.Children.Add(key == "-" ? new Border() : new Button { Tag = key });
        return column;
    }

    [Fact]
    public void Saved_order_is_restored_and_new_buttons_go_last() => Sta(() =>
    {
        var column = Column();

        ReorderableColumn.Apply(column, ["b", "-", "a", "зникла"]);

        Assert.Equal(["b", "-", "a", "c"], ReorderableColumn.Order(column));
    });

    [Fact]
    public void Button_is_moved_before_or_after_the_target() => Sta(() =>
    {
        var column = Column();
        var a = column.Children[0];
        var c = column.Children[3];

        ReorderableColumn.Move(column, a, c, after: true);
        Assert.Equal(["-", "b", "c", "a"], ReorderableColumn.Order(column));

        ReorderableColumn.Move(column, c, column.Children[0], after: false);
        Assert.Equal(["c", "-", "b", "a"], ReorderableColumn.Order(column));
    });
}
