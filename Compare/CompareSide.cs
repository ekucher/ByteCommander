using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Compare;

/// <summary>Один із двох каталогів порівняння, як його набрано у вікні.</summary>
/// <param name="Server">null — цей комп’ютер.</param>
/// <param name="Path">Повний шлях у записі джерела.</param>
/// <param name="Text">Той самий шлях для показу.</param>
internal sealed record CompareSide(VfsPath? Server, string Path, string Text)
{
    /// <summary>Шлях джерела у вигляді, який приймають файлові операції.</summary>
    public string Full(string path) => Server == null ? ExactPath.Exact(path) : Server.Endpoint + path;

    /// <exception cref="FormatException">Адреса сервера некоректна.</exception>
    public static CompareSide Parse(string typed)
    {
        var text = typed.Trim().Trim('"');
        if (VfsPath.IsRemote(text))
        {
            var server = VfsPath.Parse(text);
            return new(server, server.Path, server.ToString());
        }
        var local = ExactPath.NormalizeDir(typed);
        return new(null, local, local);
    }
}
