namespace ByteCommander.Services;

/// <summary>Що робити з текстом, введеним у командному рядку, якщо це не <c>cd</c> і не диск.</summary>
internal enum CommandTargetKind { Navigate, Open, Run }

/// <param name="Path">Повний шлях для <see cref="CommandTargetKind.Navigate"/> і <see cref="CommandTargetKind.Open"/>; для <see cref="CommandTargetKind.Run"/> — порожній.</param>
internal readonly record struct CommandTarget(CommandTargetKind Kind, string Path);

/// <summary>Розбір тексту, введеного користувачем (шляхи, команди), що потребує диска або середовища.</summary>
internal static class UserInput
{
    /// <summary>Обрізає пробіли й лапки по краях і розкриває %ЗМІННІ% середовища.</summary>
    public static string Expand(string text) => Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));

    /// <summary>
    /// Існуючий каталог → <see cref="CommandTargetKind.Navigate"/>, існуючий файл → <see cref="CommandTargetKind.Open"/>,
    /// решта (і будь-яка помилка перевірки шляху) → <see cref="CommandTargetKind.Run"/>.
    /// </summary>
    public static CommandTarget ResolveCommandTarget(string dir, string text)
    {
        try
        {
            var candidate = Path.Combine(dir, text.Trim('"'));
            if (Directory.Exists(candidate)) return new CommandTarget(CommandTargetKind.Navigate, candidate);
            if (File.Exists(candidate)) return new CommandTarget(CommandTargetKind.Open, candidate);
        }
        catch
        {
            // не шлях — виконуємо як команду
        }
        return new CommandTarget(CommandTargetKind.Run, "");
    }
}
