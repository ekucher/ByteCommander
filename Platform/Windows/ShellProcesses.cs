using System.Diagnostics;

namespace ByteCommander.Platform.Windows;

/// <summary>Запуск зовнішніх програм Windows: cmd, термінал, Провідник. Помилки запуску йдуть до виклику.</summary>
internal static class ShellProcesses
{
    /// <summary>Виконати команду в новому вікні cmd, яке лишається відкритим (<c>/k</c>).</summary>
    public static void RunInCmd(string command, string workDir)
        => Process.Start(new ProcessStartInfo("cmd.exe", CmdArguments(command)) { WorkingDirectory = workDir, UseShellExecute = true });

    /// <summary>Windows Terminal у каталозі; якщо його немає — PowerShell. Якщо не вдалося й це — виняток PowerShell.</summary>
    public static void OpenTerminal(string dir)
    {
        try
        {
            Process.Start(new ProcessStartInfo("wt.exe", TerminalArguments(dir)) { UseShellExecute = true });
        }
        catch
        {
            Process.Start(new ProcessStartInfo("powershell.exe") { WorkingDirectory = dir, UseShellExecute = true });
        }
    }

    /// <summary>Провідник: виділений елемент (<paramref name="selectPath"/>) або, якщо null, вміст каталогу <paramref name="dir"/>.</summary>
    public static void OpenExplorer(string dir, string? selectPath)
        => Process.Start(new ProcessStartInfo("explorer.exe", ExplorerArguments(dir, selectPath)) { UseShellExecute = true });

    internal static string CmdArguments(string command) => "/k " + command;

    /// <summary>Корінь диска («C:\») у лапках закінчувався б на «\"», тому до нього додається «.».</summary>
    internal static string TerminalArguments(string dir) => $"-d \"{(dir.EndsWith('\\') ? dir + "." : dir)}\"";

    internal static string ExplorerArguments(string dir, string? selectPath)
        => selectPath == null ? $"\"{dir}\"" : $"/select,\"{selectPath}\"";
}
