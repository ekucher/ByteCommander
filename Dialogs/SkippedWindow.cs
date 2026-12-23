using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace ByteCommander.Dialogs;

/// <summary>Перелік того, чого пошук не переглянув, і чому.</summary>
internal sealed class SkippedWindow : Window
{
    /// <param name="total">Скільки пропущено насправді; у <paramref name="rows"/> може бути менше.</param>
    public SkippedWindow(Window owner, IReadOnlyList<SkippedRow> rows, int total)
    {
        Owner = owner;
        Title = "Пропущено під час пошуку";
        Width = 860;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UiKit.ApplyWindowTheme(this);
        UseLayoutRounding = true;

        var gv = new GridView();
        gv.Columns.Add(new GridViewColumn { Header = "Шлях", Width = 500, DisplayMemberBinding = new Binding(nameof(SkippedRow.Path)) });
        gv.Columns.Add(new GridViewColumn { Header = "Причина", Width = 300, DisplayMemberBinding = new Binding(nameof(SkippedRow.Reason)) });
        var list = new ListView { View = gv, ItemsSource = rows };
        var note = new TextBlock { Text = Note(rows.Count, total), Margin = new Thickness(2, 8, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(note, Dock.Bottom);
        root.Children.Add(note);
        root.Children.Add(list);
        Content = root;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Loaded += (_, _) => list.Focus();
    }

    internal static string Note(int shown, int total) =>
        shown < total ? $"Показано перші {shown:N0} із {total:N0}" : $"Усього: {total:N0}";
}
