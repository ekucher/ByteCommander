namespace ByteCommander.Core.Git;

/// <summary>Параметр git, який перекриває конфігурацію репозиторію для одного запуску.</summary>
public sealed record GitSetting(string Key, string Value);

/// <summary>
/// Порт запуску git. Реалізація (процес) живе в Platform.Windows: Core не викликає <c>Process</c>.
/// Реалізація додає <c>--no-optional-locks</c>, не питає облікових даних, не довантажує об’єкти з мережі
/// й обмежує час виконання; за тайм-ауту повертає ненульовий код, за скасування кидає
/// <see cref="OperationCanceledException"/>, якщо git не знайдено — <see cref="GitUnavailableException"/>.
/// </summary>
public interface IGitCommandRunner
{
    Task<GitCommandResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments,
        IReadOnlyList<GitSetting> settings, CancellationToken ct);
}
