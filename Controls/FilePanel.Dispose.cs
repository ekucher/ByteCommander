namespace ByteCommander.Controls;

// Звільнення ресурсів панелі при закритті вікна.
public partial class FilePanel
{
    /// <summary>Зупиняє спостереження за каталогом і незавершений перехід.</summary>
    public void Dispose()
    {
        watcher.Dispose();
        nav.Dispose();
        git.Dispose();
        GC.SuppressFinalize(this);
    }
}
