using System.Windows;
using System.Windows.Input;
using ByteCommander.Core.Commands;
using ByteCommander.Services;

namespace ByteCommander;

public partial class MainWindow
{
    // =====================================================================
    // Командний рядок
    // =====================================================================

    void FocusCommandLine()
    {
        CommandLine.Focus();
        CommandLine.CaretIndex = CommandLine.Text.Length;
    }

    void PutNameToCommandLine()
    {
        if (active.CurrentItem is not { IsParent: false } it) return;
        CommandLine.Text = CommandLineParser.AppendName(CommandLine.Text, it.Name);
        FocusCommandLine();
    }

    void CommandLine_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when Keyboard.Modifiers == ModifierKeys.None:
                e.Handled = true;
                var c = CommandLine.Text;
                if (active.IsNavigating && UserInput.NeedsCurrentFolder(c))
                {
                    ShowToast(FileCommands.NavigatingMessage);
                    break;
                }
                CommandLine.Text = "";
                RunCommandLine(c);
                break;
            case Key.Escape:
                e.Handled = true;
                // Відмова під час переходу радить Esc і лишає команду в полі: вона ще знадобиться.
                if (active.CancelNavigation()) break;
                if (CommandLine.Text.Length > 0) CommandLine.Text = "";
                else active.FocusList();
                break;
            case Key.Tab:
                e.Handled = true;
                active.FocusList();
                break;
            case Key.Up when history.Count > 0:
                e.Handled = true;
                CommandLine.Text = history.Older();
                CommandLine.CaretIndex = CommandLine.Text.Length;
                break;
            case Key.Down when history.Count > 0:
                e.Handled = true;
                CommandLine.Text = history.Newer();
                CommandLine.CaretIndex = CommandLine.Text.Length;
                break;
        }
    }

    void RunCommandLine(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.Length == 0) return;
        history.Add(cmd);
        var dir = active.CurrentPath;

        switch (CommandLineParser.Parse(cmd))
        {
            case CommandLineIntent.Drive d:
                active.Navigate(d.Root);
                return;
            case CommandLineIntent.ChangeDir cd:
                active.Navigate(LocalPaths.Combine(dir, UserInput.Expand(cd.RawArg)));
                return;
        }

        if (Core.Vfs.VfsPath.IsRemote(cmd)) { active.Navigate(cmd); return; }
        if (Core.Vfs.VfsPath.IsRemote(dir)) { ShowToast("На сервері командний рядок виконує лише cd"); return; }

        var target = UserInput.ResolveCommandTarget(dir, cmd);
        try
        {
            switch (target.Kind)
            {
                case CommandTargetKind.Navigate:
                    active.Navigate(target.Path);
                    return;
                case CommandTargetKind.Open:
                    ShellLauncher.ShellOpen(target.Path, dir);
                    return;
            }
        }
        catch
        {
            // не вдалося перейти чи відкрити — виконуємо як команду (як і раніше)
        }

        try
        {
            ShellProcesses.RunInCmd(cmd, dir);
        }
        catch (Exception ex)
        {
            Prompts.Error(this, ex.Message);
        }
    }
}
