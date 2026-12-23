using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using ByteCommander.Services;

namespace ByteCommander.Dialogs;

/// <summary>Немодальне вікно прогресу; з’являється лише якщо операція триває довше ~0,4 с.</summary>
public sealed class ProgressWindow : Window
{
    readonly ProgressState st;
    readonly Window owner;
    readonly DispatcherTimer timer;
    readonly Stopwatch sw = Stopwatch.StartNew();
    readonly TextBlock phase = new() { FontSize = 15, FontWeight = FontWeights.SemiBold };
    readonly TextBlock file = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock stats = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly ProgressBar bar = new() { Minimum = 0, Maximum = 1000, Margin = new Thickness(0, 14, 0, 0) };
    readonly SpeedMeter speed = new();
    readonly ShowDelay delay = new();
    readonly TransferOptionsBar? options;
    readonly Button pause = new() { Content = PauseText, MinWidth = 110 };
    bool finished, closed;

    const string PauseText = "Пауза", ResumeText = "Продовжити";

    /// <param name="preferences">Параметри копіювання, які можна змінювати на ходу; null — не показувати.</param>
    public ProgressWindow(Window owner, string title, ProgressState state, CancellationTokenSource cts, TransferPreferences? preferences = null)
    {
        this.owner = owner;
        st = state;
        Title = title;
        Width = 580;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UiKit.ApplyWindowTheme(this);

        file.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
        stats.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);
        var cancel = new Button { Content = "Скасувати", MinWidth = 110, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) =>
        {
            cts.Cancel();
            cancel.IsEnabled = pause.IsEnabled = false;
            phase.Text = "Скасування…";
        };
        pause.Click += (_, _) =>
        {
            st.Control.Paused = !st.Control.Paused;
            pause.Content = st.Control.Paused ? ResumeText : PauseText;
            speed.Reset();
            Update();
        };

        bar.SetResourceReference(StyleProperty, StyleKeys.BusyProgress);

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(phase);
        root.Children.Add(file);
        root.Children.Add(bar);
        root.Children.Add(stats);
        if (preferences != null)
        {
            options = new TransferOptionsBar(preferences) { Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };
            options.Changed += () => preferences.Values.ApplyTo(st.Control);
            root.Children.Add(options);
        }
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(pause);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;

        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => Tick();
        Closing += (_, _) => { if (!finished) cts.Cancel(); };
        Closed += (_, _) => closed = true;
    }

    public void Start() => timer.Start();

    void Tick()
    {
        if (finished || closed) return;
        if (!IsVisible && delay.IsOver(sw.Elapsed, ComponentDispatcher.IsThreadModal))
        {
            try { Show(); } catch { return; }
        }
        Update();
    }

    void Update()
    {
        double frac = st.TotalBytes > 0 ? (double)st.DoneBytes / st.TotalBytes
            : st.TotalFiles > 0 ? (double)st.DoneFiles / st.TotalFiles : 0;
        frac = Math.Clamp(frac, 0, 1);
        bar.Value = frac * 1000;
        // Ще нічого не пораховано (підготовка, рахує сервер) — відсотків немає.
        bar.IsIndeterminate = frac == 0 || st.Phase == FileOperation.ServerHashPhase;
        bool paused = st.Control.Paused;
        if (options != null) options.Visibility = st.IsTransfer ? Visibility.Visible : Visibility.Collapsed;
        var what = paused ? "Пауза" : st.Phase;
        phase.Text = bar.IsIndeterminate ? what : $"{what}  {frac * 100:0}%";
        file.Text = st.Current;

        if (!paused) speed.Sample(Interlocked.Read(ref st.MovedBytes), sw.Elapsed);
        double rate = speed.BytesPerSecond;
        var parts = new List<string>();
        if (st.TotalBytes > 0) parts.Add($"{SizeFormat.FormatSize(st.DoneBytes)} з {SizeFormat.FormatSize(st.TotalBytes)}");
        parts.Add($"файлів {st.DoneFiles} з {st.TotalFiles}");
        if (rate > 0) parts.Add($"{SizeFormat.FormatSize((long)rate)}/с");
        if (rate > 0 && st.TotalBytes > st.DoneBytes)
            parts.Add("залишилось " + Remaining((st.TotalBytes - st.DoneBytes) / rate));
        stats.Text = string.Join("  ·  ", parts);

        if (owner.TaskbarItemInfo is { } tb)
        {
            tb.ProgressState = paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
            tb.ProgressValue = frac;
        }
    }

    /// <summary>З малим обмеженням швидкості копіювання може тривати й кілька діб.</summary>
    static string Remaining(double seconds)
    {
        var left = TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.FromDays(999).TotalSeconds));
        return left.ToString(left.Days > 0 ? @"d\ \д\ hh\:mm" : @"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    public void Finish()
    {
        finished = true;
        timer.Stop();
        if (owner.TaskbarItemInfo is { } tb) tb.ProgressState = TaskbarItemProgressState.None;
        if (IsVisible) Close();
    }
}
