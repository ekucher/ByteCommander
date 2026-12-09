using System.Windows;
using ByteCommander.Services;

namespace ByteCommander.Dialogs;

/// <summary>
/// Показ файлової операції у WPF: <see cref="ProgressWindow"/> на час виконання і <see cref="Prompts.Error"/> для помилок.
/// Створюється на кожну операцію (вікно прогресу — стан цього екземпляра).
/// </summary>
public sealed class ProgressPresenter(Window owner) : IOperationPresenter
{
    ProgressWindow? window;

    public void Begin(string title, ProgressState state, CancellationTokenSource cancel)
    {
        window = new ProgressWindow(owner, title, state, cancel);
        window.Start();
    }

    public void Finish() => window?.Finish();

    public void ShowError(string message) => Prompts.Error(owner, message);
}
