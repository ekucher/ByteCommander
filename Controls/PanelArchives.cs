using System.Windows;
using ByteCommander.Core.Archives;
using ByteCommander.Models;

namespace ByteCommander.Controls;

/// <summary>Що панелі потрібно для архівів: читання вмісту й відкриття файлу, який лежить в архіві.</summary>
public sealed record PanelArchives(ArchiveSession Session, Action<FileItem> Open);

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
