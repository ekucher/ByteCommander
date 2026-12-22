using System.Windows;
using ByteCommander.Core.Archives;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>
/// Джерела панелі: архіви, сервери й каталоги Windows (<see cref="Folders"/>, спільний для обох панелей). <see cref="Open"/> відкриває файл, якого немає на локальному диску.
/// </summary>
public sealed record PanelSources(ArchiveSession Session, Action<FileItem> Open, RemoteBrowser? Remote = null,
    Func<FileItem, bool>? Verify = null,
    Func<string, string?>? OriginOf = null,
    FolderBrowser? Folders = null);

/// <summary>Яку дію показати під час перетягування над панеллю (правила — у <see cref="DropPolicy"/>).</summary>
static class DropEffects
{
    public static DragDropEffects Choose(DragEventArgs e, string[] files, string target) =>
        DropPolicy.Choose(files, target,
            shift: (e.KeyStates & DragDropKeyStates.ShiftKey) != 0,
            ctrl: (e.KeyStates & DragDropKeyStates.ControlKey) != 0,
            allowCopy: (e.AllowedEffects & DragDropEffects.Copy) != 0,
            allowMove: (e.AllowedEffects & DragDropEffects.Move) != 0) switch
        {
            DropAction.Move => DragDropEffects.Move,
            DropAction.Copy => DragDropEffects.Copy,
            _ => DragDropEffects.None,
        };
}
