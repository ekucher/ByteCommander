namespace ByteCommander.Core.Vfs;

/// <summary>Сервер відповів, що до шляху немає доступу.</summary>
sealed class RemoteAccessDeniedException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>Файл на сервері виявився більшим за дозволене; з переліку цього не було видно.</summary>
sealed class RemoteFileTooLargeException(string path) : IOException($"{path}: файл завеликий.");
