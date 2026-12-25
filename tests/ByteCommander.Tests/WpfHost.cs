using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace ByteCommander.Tests;

/// <summary>
/// Справжні вікна WPF у тестах: один STA-потік з <see cref="Application"/> і ресурсами застосунку
/// (Application у процесі може бути лише один). Вікна відкриваються за межами екрана.
/// </summary>
public sealed class WpfHost
{
    readonly Dispatcher dispatcher;

    public WpfHost()
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? created = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                foreach (var name in new[] { "Colors.Dark", "Controls" })
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"/ByteCommander;component/Themes/{name}.xaml", UriKind.Relative),
                    });
                created = Dispatcher.CurrentDispatcher;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            ready.Set();
            if (created != null) Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        dispatcher = created!;
    }

    /// <summary>Позначка вікон, які відкрив тест; решта — модальні вікна застосунку.</summary>
    static readonly object TestWindow = new();

    /// <summary>Вікно, на яке за цей час ніхто не відповів, закривається, а тест падає з його назвою.</summary>
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    public void Run(Action test) => dispatcher.Invoke(() =>
    {
        var seen = new Dictionary<Window, DateTime>();
        var unexpected = new List<string>();
        var watchdog = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) =>
        {
            foreach (var window in Dialogs().ToList())
            {
                if (!seen.TryGetValue(window, out var since)) seen[window] = DateTime.UtcNow;
                else if (DateTime.UtcNow - since > Patience)
                {
                    unexpected.Add(window.Title);
                    window.Close();
                }
            }
        }, dispatcher);
        try
        {
            test();
        }
        finally
        {
            watchdog.Stop();
            // Важливіше за помилку самого тесту: вона здебільшого є наслідком зайвого вікна.
            Assert.True(unexpected.Count == 0, "Неочікуване модальне вікно: " + string.Join(", ", unexpected));
        }
    });

    public static IEnumerable<Window> Dialogs() =>
        Application.Current.Windows.Cast<Window>().Where(w => w.IsVisible && w.Tag != TestWindow);

    /// <summary>Крутить чергу UI-потоку, доки умова не справдиться.</summary>
    public static void Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Не дочекалися стану вікна");
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background,
                (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    public static T Show<T>(T window, Window? owner = null) where T : Window
    {
        if (owner != null) window.Owner = owner;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.Left, window.Top) = (-20000, -20000);
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Tag = TestWindow;
        window.Show();
        Until(() => window.IsLoaded);
        return window;
    }

    public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    public static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
}

/// <summary>Відповідає на модальні запитання по черзі й запам’ятовує, скільки їх було.</summary>
public sealed class Answers : IDisposable
{
    static readonly string[] Titles = ["Незбережені зміни", "Лише читання", "Помилка"];

    readonly Queue<string> queue;
    readonly DispatcherTimer timer;

    public List<string> Asked { get; } = new();

    /// <summary>Виконується один раз, поки перше запитання ще відкрите.</summary>
    public Action? WhileAsking { get; set; }

    public Answers(params string[] buttons)
    {
        queue = new(buttons);
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background, (_, _) => Answer(), Dispatcher.CurrentDispatcher);
    }

    void Answer()
    {
        // Незнане чи зайве запитання лишається відкритим: його закриє сторож у WpfHost і тест упаде.
        var dialog = WpfHost.Dialogs().LastOrDefault(w => Titles.Contains(w.Title));
        if (dialog == null || queue.Count == 0) return;
        var wanted = queue.Dequeue();
        var button = WpfHost.Descendants<Button>(dialog).Single(b => (string)b.Content == wanted);
        Asked.Add(dialog.Title);
        var action = WhileAsking;
        WhileAsking = null;
        action?.Invoke();
        WpfHost.Click(button);
    }

    public void Dispose() => timer.Stop();
}
