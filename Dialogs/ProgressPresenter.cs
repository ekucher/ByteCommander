using System.Windows;
using ByteCommander.Services;

namespace ByteCommander.Dialogs;

/// <summary>
/// Показ файлової операції у WPF: <see cref="ProgressWindow"/> на час виконання і <see cref="Prompts.Error"/> для помилок.
/// Створюється на кожну операцію (вікно прогресу — стан цього екземпляра).
/// </summary>
/// <param name="preferences">Параметри копіювання для цієї операції; null — типові.</param>
public sealed class ProgressPresenter(Window owner, TransferPreferences? preferences = null) : IOperationPresenter
{
    ProgressWindow? window;

    public void Begin(string title, ProgressState state, CancellationTokenSource cancel)
    {
        preferences?.Values.ApplyTo(state.Control);
        window = new ProgressWindow(owner, title, state, cancel, preferences);
        window.Start();
    }

    public void Finish() => window?.Finish();

    public void ShowError(string message) => Prompts.Error(owner, message);
}
