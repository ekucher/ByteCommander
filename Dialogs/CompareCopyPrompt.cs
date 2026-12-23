using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.Compare;

namespace ByteCommander.Dialogs;

/// <summary>Підтвердження копіювання з порівняння каталогів: що нове, що буде замінено, що пропущено.</summary>
internal static class CompareCopyPrompt
{
    /// <param name="plan">План без новіших на цілі.</param>
    /// <param name="withServer">Один із боків — сервер: причин для пропуску більше.</param>
    /// <param name="unknownAge">Скільки замінюваних файлів, можливо, новіші на цілі.</param>
    /// <returns>null — скасовано; інакше чи замінювати й новіші з того боку.</returns>
    public static bool? Ask(Window owner, bool toRight, string from, string to, FileCopyPlan plan, bool withServer = false, int unknownAge = 0)
    {
        var newer = plan.NewerOnTarget.Count == 0 ? null
            : new CheckBox { Content = $"Замінювати й новіші з того боку: {plan.NewerOnTarget.Count}", Margin = new Thickness(0, 14, 0, 0) };
        bool replaces = plan.Replaced.Count > 0 || newer != null;
        int answer = Prompts.Ask(owner, toRight ? "Копіювати праворуч" : "Копіювати ліворуч", Message(from, to, plan, withServer, unknownAge),
            new[] { "Копіювати", "Скасувати" }, replaces ? 1 : 0, 1, newer);
        return answer == 0 ? newer?.IsChecked == true : null;
    }

    internal static string Message(string from, string to, FileCopyPlan plan, bool withServer = false, int unknownAge = 0)
    {
        var lines = new List<string> { $"Звідки:  {from}", $"Куди:     {to}", "", $"Нових файлів: {plan.NewFiles}" };
        if (plan.NewFolders > 0) lines.Add($"Нових каталогів: {plan.NewFolders}");
        lines.Add($"Буде замінено: {plan.Replaced.Count}");
        if (unknownAge > 0) lines.Add($"З них із ненадійним часом: {unknownAge} — можливо, новіші з того боку");
        if (plan.NewerOnTarget.Count > 0) lines.Add($"Новіші з того боку: {plan.NewerOnTarget.Count} — не замінюються");
        if (plan.Skipped.Count > 0) lines.Add($"Пропущено: {plan.Skipped.Count} ({(withServer ? "імена, недопередане, " : "")}помилки читання, посилання)");
        return string.Join("\n", lines);
    }
}
