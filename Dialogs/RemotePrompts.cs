using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Dialogs;

/// <summary>Запитання під час підключення: пароль, парольна фраза, довіра до ключа чи сертифіката.</summary>
public sealed class RemotePrompts : IRemoteInteraction
{
    static T OnUi<T>(Func<Window?, T> show) =>
        Application.Current.Dispatcher.Invoke(() => show(Application.Current.MainWindow));

    public bool Trust(string question) => OnUi(owner =>
        Prompts.Ask(owner, "Перевірка сервера", question + "\n\nПеревірте відбиток перед тим, як довіряти. Довіряти й запам’ятати?",
            ["Довіряти", "Скасувати"], def: 1, cancel: 1) == 0);

    public SecretAnswer? AskSecret(string prompt, bool retry) => OnUi(owner => Ask(owner, prompt, retry));

    static SecretAnswer? Ask(Window? owner, string prompt, bool retry)
    {
        var w = new Window
        {
            Title = "Підключення",
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        UiKit.ApplyWindowTheme(w);
        if (owner is { IsVisible: true })
        {
            w.Owner = owner;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Width = 440 };
        root.Children.Add(new TextBlock
        {
            Text = (retry ? "Не підійшло. Спробуйте ще раз.\n\n" : "") + prompt + ":",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });
        var box = new PasswordBox();
        root.Children.Add(box);
        var save = new CheckBox { Content = "Запам’ятати пароль (диспетчер облікових даних Windows)", Margin = new Thickness(0, 10, 0, 0) };
        // Парольні фрази ключів не зберігаються (ADR-0005).
        if (prompt.StartsWith("Пароль для", StringComparison.Ordinal)) root.Children.Add(save);

        SecretAnswer? result = null;
        var ok = new Button { Content = "OK", MinWidth = 100, IsDefault = true, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        ok.Click += (_, _) =>
        {
            result = new SecretAnswer(box.Password, save.IsChecked == true);
            w.Close();
        };
        var cancel = new Button { Content = "Скасувати", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        row.Children.Add(ok);
        row.Children.Add(cancel);
        root.Children.Add(row);

        w.Content = root;
        w.Loaded += (_, _) => box.Focus();
        w.ShowDialog();
        return result;
    }
}
