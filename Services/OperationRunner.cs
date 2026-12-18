using ByteCommander.Core.Common;

namespace ByteCommander.Services;

/// <summary>Чим закінчилась файлова операція.</summary>
public sealed record OperationOutcome(bool Completed, bool Canceled, ProgressState State)
{
    public string Summary =>
        SizeFormat.Count(State.DoneFiles, "файл", "файли", "файлів") + (State.TotalBytes > 0 ? $", {SizeFormat.FormatSize(State.DoneBytes)}" : "");
}

/// <summary>
/// Запуск файлової операції у фоні з вікном прогресу (з’являється, якщо операція довга) і звітом про помилки.
/// Спільне для головного вікна й вікна порівняння каталогів. Показ прогресу й помилок — через <see cref="IOperationPresenter"/>.
/// </summary>
public sealed class OperationRunner(IOperationPresenter presenter)
{
    /// <param name="ask">Що робити при конфлікті імен; викликається з фонового потоку.</param>
    public async Task<OperationOutcome> RunAsync(string title,
        Func<string, string, ConflictChoice> ask, Action<FileOperation, CancellationToken> work)
    {
        var state = new ProgressState();
        using var cts = new CancellationTokenSource();
        var op = new FileOperation(state, ask);
        presenter.Begin(title, state, cts);
        string? fatal = null;
        bool canceled = false;
        try
        {
            await Task.Run(() => work(op, cts.Token));
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            fatal = ex.Message;
        }
        finally
        {
            presenter.Finish();
        }
        canceled |= cts.IsCancellationRequested;

        if (fatal != null) presenter.ShowError(fatal);
        else if (op.Errors.Count > 0)
        {
            var list = string.Join("\n", op.Errors.Take(15));
            if (op.Errors.Count > 15) list += $"\n… і ще {op.Errors.Count - 15}";
            presenter.ShowError($"{title}: завершено з помилками ({op.Errors.Count}):\n\n{list}");
        }
        return new OperationOutcome(fatal == null && op.Errors.Count == 0 && !canceled, canceled, state);
    }
}
