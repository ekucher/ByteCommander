using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.Operations;
using ByteCommander.Services;

namespace ByteCommander.Dialogs;

/// <summary>
/// Параметри копіювання: кількість потоків, обмеження швидкості, чи лишати недопередане. Той самий рядок стоїть у
/// діалозі F5/F6 і у вікні прогресу; зміна одразу зберігається як типова для наступних операцій.
/// </summary>
sealed class TransferOptionsBar : StackPanel
{
    static readonly int[] ThreadChoices = [1, 2, 3, 4, 6, 8, 12, TransferControl.MaxThreads];
    static readonly long[] SpeedChoices = [0, 256, 512, 1024, 2048, 5120, 10240, 20480, 51200, 102400];
    const string Custom = "Інша…";

    readonly TransferPreferences preferences;
    readonly ComboBox speed = new() { MinWidth = 140 };
    bool filling;

    /// <summary>Параметри змінено (і вже збережено).</summary>
    public event Action? Changed;

    public TransferOptionsBar(TransferPreferences preferences)
    {
        this.preferences = preferences;
        var values = preferences.Values;

        int current = Math.Clamp(values.Threads, 1, TransferControl.MaxThreads);
        var choices = ThreadChoices.Append(current).Distinct().Order().ToList();
        var threads = new ComboBox
        {
            MinWidth = 60,
            ItemsSource = choices,
            SelectedItem = current,
            ToolTip = "Скільки файлів передавати одночасно. Кілька потоків прискорюють багато дрібних файлів і передавання мережею; для одного жорсткого диска краще 1.",
        };
        threads.SelectionChanged += (_, _) =>
        {
            values.Threads = (int)threads.SelectedItem;
            Apply();
        };

        speed.ToolTip = "Спільне для всіх потоків";
        FillSpeed();
        speed.SelectionChanged += (_, _) => PickSpeed();

        var keep = new CheckBox
        {
            Content = "Зберігати недопередане для продовження",
            IsChecked = values.KeepPartial,
            Margin = new Thickness(0, 10, 0, 0),
            ToolTip = "Після скасування чи збою поруч із призначенням лишиться файл .bcpart; повторне копіювання продовжить його з того самого місця",
        };
        keep.Click += (_, _) =>
        {
            values.KeepPartial = keep.IsChecked == true;
            Apply();
        };

        var row = new WrapPanel();
        row.Children.Add(Label("Потоки:"));
        row.Children.Add(threads);
        row.Children.Add(Label("Швидкість:", 18));
        row.Children.Add(speed);
        Children.Add(row);
        Children.Add(keep);
    }

    static TextBlock Label(string text, double left = 0) =>
        new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(left, 0, 8, 0) };

    void Apply()
    {
        preferences.Save();
        Changed?.Invoke();
    }

    void FillSpeed()
    {
        filling = true;
        long current = Math.Max(0, preferences.Values.SpeedLimitKb);
        var items = SpeedChoices.Append(current).Distinct().Order().Select(kb => new ComboBoxItem { Content = Describe(kb), Tag = kb }).ToList();
        items.Add(new ComboBoxItem { Content = Custom });
        speed.ItemsSource = items;
        speed.SelectedItem = items.First(i => i.Tag is long kb && kb == current);
        filling = false;
    }

    void PickSpeed()
    {
        if (filling || speed.SelectedItem is not ComboBoxItem item) return;
        if (item.Tag is long kb)
        {
            preferences.Values.SpeedLimitKb = kb;
            Apply();
            return;
        }
        // Діалог — уже після того, як список закриється.
        Dispatcher.BeginInvoke(() =>
        {
            var text = Prompts.Input(Window.GetWindow(this), "Обмеження швидкості", "Не швидше, МБ/с (0 — без обмеження):",
                (preferences.Values.SpeedLimitKb / 1024.0).ToString("0.###", CultureInfo.CurrentCulture));
            if (ParseMegabytes(text) is { } limit)
            {
                preferences.Values.SpeedLimitKb = limit;
                Apply();
            }
            FillSpeed();
        });
    }

    static string Describe(long kb) => kb == 0 ? "без обмеження" : SizeFormat.FormatSize(kb * 1024) + "/с";

    /// <returns>КБ/с; null — не число. Кома й крапка рівноцінні.</returns>
    internal static long? ParseMegabytes(string? text) =>
        double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mb) && mb <= 1_000_000
            ? (mb > 0 ? Math.Max(1, (long)(mb * 1024)) : 0)
            : null;
}
