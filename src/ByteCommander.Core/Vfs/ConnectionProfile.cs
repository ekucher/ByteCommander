namespace ByteCommander.Core.Vfs;

/// <summary>Спосіб входу на SFTP; для FTP і FTPS — завжди пароль.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<RemoteAuth>))]
public enum RemoteAuth { Agent, Password, KeyFile }

/// <summary>Збережене підключення. Секретів тут немає (ADR-0005): він потрапляє в settings.json.</summary>
public sealed class ConnectionProfile
{
    public string Name { get; set; } = "";
    public RemoteProtocol Protocol { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    public RemoteAuth Auth { get; set; }
    public string KeyPath { get; set; } = "";
    /// <summary>Початковий каталог на сервері.</summary>
    public string Directory { get; set; } = "/";

    /// <exception cref="FormatException">Адреса, порт чи користувач некоректні.</exception>
    public VfsPath ToPath() => VfsPath.Create(Protocol, User, Host, Port, Directory);
}

/// <summary>Сховище секретів (порт; реалізація — Windows Credential Manager).</summary>
public interface IRemoteSecretStore
{
    string? Read(string key);
    void Write(string key, string secret);
    void Delete(string key);
}

/// <summary>Відповідь на запит пароля чи парольної фрази.</summary>
public sealed record SecretAnswer(string Secret, bool Save);

/// <summary>Запитання до користувача під час підключення; викликається не з UI-потоку.</summary>
public interface IRemoteInteraction
{
    /// <returns>null — користувач скасував.</returns>
    SecretAnswer? AskSecret(string prompt, bool retry);

    /// <summary>Невідомий ключ сервера чи недовірений сертифікат: довіряти й запам’ятати?</summary>
    bool Trust(string question);
}

/// <summary>Пароль або ключ не прийнято.</summary>
public sealed class RemoteAuthException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>
/// Сервер ще не відомий: запитати користувача, викликати <see cref="Accept"/> і підключитися знову.
/// Запитання виноситься з обробки рукостискання, щоб не спрацював його тайм-аут.
/// </summary>
public sealed class RemoteTrustException(string message, Action accept) : IOException(message)
{
    public Action Accept { get; } = accept;
}
