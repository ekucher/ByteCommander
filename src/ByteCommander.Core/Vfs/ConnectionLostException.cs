namespace ByteCommander.Core.Vfs;

/// <summary>
/// З’єднання із сервером немає, і відновити його не вдалося: читати далі нема з чого. Решта <see cref="IOException"/>
/// стосується лише одного шляху — його можна пропустити.
/// </summary>
public sealed class ConnectionLostException(string message, Exception? inner = null) : IOException(message, inner);
