using System.Net.Sockets;

namespace ByteCommander.Core.Vfs;

/// <summary>
/// Зв’язку із сервером немає: він не відповів, з’єднання обірвалося або нового не дали. Решта <see cref="IOException"/> —
/// відповідь сервера про один шлях, і його можна пропустити.
/// </summary>
public sealed class ConnectionLostException(string message, Exception? inner = null) : IOException(message, inner)
{
    /// <summary>Чи є серед причин збій самого зв’язку, а не відмова сервера.</summary>
    internal static bool IsCause(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is SocketException or TimeoutException or ObjectDisposedException or HttpRequestException or HttpIOException) return true;
        return false;
    }
}
