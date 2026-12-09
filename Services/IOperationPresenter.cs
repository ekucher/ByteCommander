namespace ByteCommander.Services;

/// <summary>
/// UI-частина файлової операції, яку запускає <see cref="OperationRunner"/>: показ прогресу й повідомлення про помилки.
/// Усі методи викликаються з потоку, що викликав <see cref="OperationRunner.RunAsync"/> (у застосунку — UI-потік).
/// Один екземпляр обслуговує одну операцію.
/// </summary>
public interface IOperationPresenter
{
    /// <summary>Операція починається: показати прогрес за <paramref name="state"/>; скасування — через <paramref name="cancel"/>.</summary>
    void Begin(string title, ProgressState state, CancellationTokenSource cancel);

    /// <summary>Операція завершилась (успішно, з помилкою чи скасована): прибрати прогрес.</summary>
    void Finish();

    /// <summary>Показати користувачу повідомлення про помилку. Викликається лише після <see cref="Finish"/>.</summary>
    void ShowError(string message);
}
