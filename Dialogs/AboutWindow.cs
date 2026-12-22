using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using ByteCommander.Services;

namespace ByteCommander.Dialogs;

/// <summary>«Про програму»: автор, сторінка проєкту, версія та що нового в ній і в попередніх.</summary>
public sealed class AboutWindow : Window
{
    const string AuthorUrl = "https://github.com/ekucher";
    const string ProjectUrl = AuthorUrl + "/ByteCommander";
    const string ReleasesUrl = ProjectUrl + "/releases";

    /// <summary>Версія програми, як у назві випуску: 0.5.1.</summary>
    public static string AppVersion => typeof(AboutWindow).Assembly.GetName().Version!.ToString(3);

    public AboutWindow(Window owner)
    {
        Owner = owner;
        Title = "Про програму";
        Width = 720;
        Height = 620;
        MinWidth = 420;
        MinHeight = 320;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UiKit.ApplyWindowTheme(this);

        var root = new DockPanel { Margin = new Thickness(22, 18, 22, 18) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        header.Children.Add(new TextBlock { Text = "Byte Commander " + AppVersion, FontSize = 22, FontWeight = FontWeights.SemiBold });
        header.Children.Add(Dim("Двопанельний файловий менеджер для Windows. Ліцензія MIT, © 2026 ekucher.", new Thickness(0, 4, 0, 0)));
        header.Children.Add(LinkLine("Автор: ", "ekucher", AuthorUrl));
        header.Children.Add(LinkLine("GitHub: ", "github.com/ekucher/ByteCommander", ProjectUrl));
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var site = new Button { Content = "Усі версії на GitHub", MinWidth = 100, ToolTip = ReleasesUrl };
        site.Click += (_, _) => Open(ReleasesUrl);
        var close = new Button
        {
            Content = "Закрити",
            MinWidth = 100,
            Margin = new Thickness(8, 0, 0, 0),
            IsDefault = true,
            IsCancel = true,
            Style = UiKit.Resource<Style>(StyleKeys.AccentButton),
        };
        close.Click += (_, _) => Close();
        buttons.Children.Add(site);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var notes = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        foreach (var release in Changelog.Load()) Add(notes, release);
        var scroll = new ScrollViewer
        {
            Content = notes,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            FocusVisualStyle = null,
        };
        root.Children.Add(scroll);
        Content = root;
        // Фокус у списку: стрілки й PgUp/PgDn гортають його одразу, а Enter і Esc закривають вікно.
        Loaded += (_, _) => Keyboard.Focus(scroll);
    }

    static void Add(StackPanel notes, ReleaseNotes release)
    {
        bool current = release.Version == AppVersion;
        var title = (current ? "Що нового у " : "Версія ") + release.Version;
        notes.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, notes.Children.Count > 0 ? 24 : 0, 0, 0),
        });
        if (release.Date.Length > 0) notes.Children.Add(Dim(release.Date, new Thickness(0, 2, 0, 4)));
        foreach (var line in release.Lines) notes.Children.Add(ViewOf(line));
    }

    static FrameworkElement ViewOf(ChangeLine line)
    {
        var text = new TextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap };
        switch (line.Kind)
        {
            case ChangeKind.Heading:
                text.FontWeight = FontWeights.SemiBold;
                text.Margin = new Thickness(0, 12, 0, 2);
                return text;
            case ChangeKind.Item:
                var bullet = new TextBlock { Text = "•", Margin = new Thickness(4, 0, 9, 0) };
                DockPanel.SetDock(bullet, Dock.Left);
                return new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { bullet, text } };
            default:
                text.Margin = new Thickness(0, 4, 0, 0);
                return text;
        }
    }

    static TextBlock Dim(string text, Thickness margin)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
        block.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
        return block;
    }

    /// <summary>Підпис і посилання, доступне також із клавіатури (Tab, Enter).</summary>
    TextBlock LinkLine(string label, string text, string url)
    {
        var link = new Hyperlink(new Run(text)) { ToolTip = url };
        link.SetResourceReference(TextElement.ForegroundProperty, ThemeKeys.AccentBrush);
        link.Click += (_, _) => Open(url);
        return new TextBlock { Margin = new Thickness(0, 4, 0, 0), Inlines = { new Run(label), link } };
    }

    void Open(string url)
    {
        try
        {
            ShellLauncher.ShellOpen(url, workDir: "");
        }
        catch (Exception ex)
        {
            Prompts.Error(this, $"Не вдалося відкрити браузер: {ex.Message}\n\n{url}");
        }
    }
}
