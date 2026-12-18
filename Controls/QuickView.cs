using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>Перегляд зображення чи відео поверх панелі. Фокус не забирає: курсор лишається в сусідньому списку.</summary>
public sealed class QuickView : Border
{
    readonly TextBlock title = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock info = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    readonly TextBlock message = new()
    {
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        Margin = new Thickness(30),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Image image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(8) };
    readonly MediaElement video = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Margin = new Thickness(8) };
    readonly DockPanel controls = new() { Margin = new Thickness(10, 4, 10, 8) };
    readonly Button play = Button("\uE769", "Пауза / відтворення");
    readonly Button mute = Button("\uE767", "Звук");
    readonly Slider position = new() { VerticalAlignment = VerticalAlignment.Center, Focusable = false, IsMoveToPointEnabled = true };
    readonly TextBlock time = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    Action? external, failed;
    bool playing, syncing;
    int request;

    /// <summary>Натиснуто «закрити».</summary>
    public event Action? Closed;

    public QuickView()
    {
        Visibility = Visibility.Collapsed;
        CornerRadius = new CornerRadius(8);
        SetResourceReference(BackgroundProperty, ThemeKeys.PanelBrush);
        info.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
        message.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
        time.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);

        var close = Button("\uE711", "Закрити перегляд (Esc)");
        close.Click += (_, _) => Closed?.Invoke();
        var open = Button("\uE8A7", "Відкрити у програмі (Shift+Enter)");
        open.Click += (_, _) => external?.Invoke();
        var header = new DockPanel { Margin = new Thickness(12, 6, 6, 4) };
        foreach (var (element, side) in new (UIElement, Dock)[] { (close, Dock.Right), (open, Dock.Right), (info, Dock.Right) })
        {
            DockPanel.SetDock(element, side);
            header.Children.Add(element);
        }
        header.Children.Add(title);

        play.Click += (_, _) => TogglePlay();
        mute.Click += (_, _) =>
        {
            video.IsMuted = !video.IsMuted;
            mute.Content = video.IsMuted ? "\uE74F" : "\uE767";
        };
        position.ValueChanged += (_, e) => { if (!syncing) video.Position = TimeSpan.FromSeconds(e.NewValue); };
        foreach (var (element, side) in new (UIElement, Dock)[] { (play, Dock.Left), (mute, Dock.Right), (time, Dock.Right) })
        {
            DockPanel.SetDock(element, side);
            controls.Children.Add(element);
        }
        controls.Children.Add(position);

        video.MouseLeftButtonUp += (_, _) => TogglePlay();
        video.MediaOpened += (_, _) =>
        {
            if (video.NaturalDuration.HasTimeSpan) position.Maximum = video.NaturalDuration.TimeSpan.TotalSeconds;
            if (video.NaturalVideoWidth > 0) info.Text = $"{video.NaturalVideoWidth} × {video.NaturalVideoHeight}";
        };
        video.MediaEnded += (_, _) => { video.Position = TimeSpan.Zero; SetPlaying(false); };
        video.MediaFailed += (_, _) => Fail();
        timer.Tick += (_, _) =>
        {
            syncing = true;
            position.Value = video.Position.TotalSeconds;
            syncing = false;
            var total = video.NaturalDuration.HasTimeSpan ? video.NaturalDuration.TimeSpan : TimeSpan.Zero;
            time.Text = $"{video.Position:hh\\:mm\\:ss} / {total:hh\\:mm\\:ss}";
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var (element, row) in new (UIElement, int)[] { (header, 0), (image, 1), (video, 1), (message, 1), (controls, 2) })
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }
        Child = grid;
    }

    static Button Button(string glyph, string tip)
    {
        var button = new Button { Content = glyph, ToolTip = tip, Focusable = false };
        button.SetResourceReference(StyleProperty, StyleKeys.IconButton);
        return button;
    }

    /// <param name="openExternal">Кнопка «Відкрити у програмі».</param>
    /// <param name="cannotPlay">Windows не вміє це показати.</param>
    public async void Show(string path, string name, Action openExternal, Action? cannotPlay)
    {
        int mine = Begin(name, openExternal);
        failed = cannotPlay;
        if (MediaFiles.IsVideo(name))
        {
            video.Visibility = controls.Visibility = Visibility.Visible;
            video.Source = new Uri(path);
            SetPlaying(true);
            return;
        }
        try
        {
            var (bitmap, width, height) = await Task.Run(() => MediaFiles.LoadImage(path));
            // Поки читали, курсор міг перейти далі.
            if (mine != request) return;
            image.Source = bitmap;
            image.Visibility = Visibility.Visible;
            info.Text = $"{width} × {height}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                      or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (mine == request) Fail();
        }
    }

    public void ShowMessage(string name, string text, Action openExternal)
    {
        Begin(name, openExternal);
        message.Text = text;
        message.Visibility = Visibility.Visible;
    }

    /// <summary>Відпускає файл (інакше відео не дасть його перемістити чи видалити).</summary>
    public void Release()
    {
        request++;
        timer.Stop();
        video.Close();
        video.Source = null;
        image.Source = null;
    }

    public void Hide()
    {
        Release();
        Visibility = Visibility.Collapsed;
    }

    int Begin(string name, Action openExternal)
    {
        Release();
        external = openExternal;
        failed = null;
        title.Text = name;
        info.Text = time.Text = "";
        position.Value = 0;
        image.Visibility = video.Visibility = controls.Visibility = message.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
        return request;
    }

    void Fail()
    {
        var action = failed;
        Release();
        video.Visibility = controls.Visibility = Visibility.Collapsed;
        message.Text = MediaFiles.IsVideo(title.Text) && !MediaFiles.HasVideoPlayer
            ? "У Windows не встановлено Windows Media Player, тому відео тут не відтворюється. Відкрийте файл у програмі (Shift+Enter)."
            : "Windows не вміє показати цей файл. Відкрийте його у програмі (Shift+Enter).";
        message.Visibility = Visibility.Visible;
        action?.Invoke();
    }

    void TogglePlay() => SetPlaying(!playing);

    void SetPlaying(bool value)
    {
        playing = value;
        play.Content = value ? "\uE769" : "\uE768";
        if (value)
        {
            video.Play();
            timer.Start();
        }
        else video.Pause();
    }
}
