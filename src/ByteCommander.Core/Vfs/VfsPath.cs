using System.Globalization;

namespace ByteCommander.Core.Vfs;

/// <summary>Протокол віддаленого джерела.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<RemoteProtocol>))]
public enum RemoteProtocol
{
    Sftp,
    Ftps,
    Ftp,
    /// <summary>WebDAV поверх HTTPS.</summary>
    WebDavs,
    /// <summary>WebDAV поверх HTTP, без шифрування.</summary>
    WebDav,
}

/// <summary>
/// Віддалений шлях «sftp://користувач@сервер:порт/каталог». Власний розбір замість <see cref="Uri"/>:
/// імена файлів лишаються як є («#», «?», «%» — звичайні символи). Пароля в шляху не буває:
/// шлях потрапляє в історію, вкладки й закладки.
/// </summary>
public sealed record VfsPath
{
    VfsPath(RemoteProtocol protocol, string user, string host, int port, string path)
    {
        Protocol = protocol;
        User = user;
        Host = host;
        Port = port;
        Path = path;
    }

    public RemoteProtocol Protocol { get; private init; }
    public string User { get; private init; }
    public string Host { get; private init; }
    public int Port { get; private init; }
    /// <summary>Абсолютний шлях на сервері з «/»; корінь — «/».</summary>
    public string Path { get; private init; }

    public static int DefaultPort(RemoteProtocol protocol) => protocol switch
    {
        RemoteProtocol.Sftp => 22,
        RemoteProtocol.WebDavs => 443,
        RemoteProtocol.WebDav => 80,
        _ => 21,
    };

    /// <summary>Назва протоколу для інтерфейсу.</summary>
    public static string Label(RemoteProtocol protocol) => protocol switch
    {
        RemoteProtocol.Sftp => "SFTP",
        RemoteProtocol.Ftps => "FTPS",
        RemoteProtocol.Ftp => "FTP",
        RemoteProtocol.WebDavs => "WebDAV",
        _ => "WebDAV (HTTP)",
    };

    static string Scheme(RemoteProtocol protocol) => protocol switch
    {
        RemoteProtocol.Sftp => "sftp",
        RemoteProtocol.Ftps => "ftps",
        RemoteProtocol.WebDavs => "davs",
        RemoteProtocol.WebDav => "dav",
        _ => "ftp",
    };

    /// <summary>Чи схожий рядок на віддалений шлях (лише за схемою).</summary>
    public static bool IsRemote(string? path) =>
        path != null && (path.StartsWith("sftp://", StringComparison.OrdinalIgnoreCase)
                         || path.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase)
                         || path.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase)
                         || path.StartsWith("davs://", StringComparison.OrdinalIgnoreCase)
                         || path.StartsWith("dav://", StringComparison.OrdinalIgnoreCase));

    /// <exception cref="FormatException">Шлях некоректний.</exception>
    public static VfsPath Parse(string text)
    {
        if (!IsRemote(text)) throw new FormatException("Очікується шлях sftp://, ftp://, ftps://, davs:// або dav://.");
        int sep = text.IndexOf("://", StringComparison.Ordinal);
        var scheme = text[..sep].ToLowerInvariant();
        var protocol = Enum.GetValues<RemoteProtocol>().First(p => Scheme(p) == scheme);
        var rest = text[(sep + 3)..];
        int slash = rest.IndexOf('/');
        var authority = slash < 0 ? rest : rest[..slash];
        var path = slash < 0 ? "/" : rest[slash..];

        int at = authority.LastIndexOf('@');
        var user = at < 0 ? "" : authority[..at];
        var host = authority[(at + 1)..];
        int port = DefaultPort(protocol);

        int colon = host.LastIndexOf(':');
        if (colon >= 0 && colon > host.LastIndexOf(']'))
        {
            if (!int.TryParse(host.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port))
                throw new FormatException("Некоректний порт.");
            host = host[..colon];
        }
        return Create(protocol, user, host.Trim('[', ']'), port, path);
    }

    /// <exception cref="FormatException">Одна з частин некоректна.</exception>
    public static VfsPath Create(RemoteProtocol protocol, string user, string host, int port, string path = "/")
    {
        if (host.Length == 0 || host.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '@'))
            throw new FormatException("Некоректна адреса сервера.");
        if (user.Contains(':')) throw new FormatException("Пароль у шляху не підтримується: застосунок запитає його окремо.");
        if (port is < 1 or > 65535) throw new FormatException("Некоректний порт.");
        if (user.Contains('/')) throw new FormatException("Некоректне ім’я користувача.");
        CheckControl(user);
        CheckControl(host);
        return new VfsPath(protocol, user, host.ToLowerInvariant(), port, Normalize(path));
    }

    /// <summary>Переведення рядка в FTP-команді дало б другу команду, тому керівні символи заборонено.</summary>
    static void CheckControl(string text)
    {
        if (text.Any(c => c is '\r' or '\n' or '\0')) throw new FormatException("Шлях містить керівні символи.");
    }

    static string Normalize(string path)
    {
        CheckControl(path);
        var parts = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return "/" + string.Join('/', parts);
    }

    public bool IsRoot => Path == "/";

    /// <summary>Ім’я останнього компонента; для кореня — порожнє.</summary>
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    public VfsPath Root => this with { Path = "/" };

    public VfsPath? Parent => IsRoot ? null : this with { Path = Path.LastIndexOf('/') is var i && i > 0 ? Path[..i] : "/" };

    /// <summary>Шлях відносно цього каталогу; той, що починається з «/», — від кореня сервера.</summary>
    public VfsPath Combine(string relative) =>
        this with { Path = Normalize(relative.StartsWith('/') ? relative : Path + "/" + relative) };

    /// <summary>Ключ з’єднання: усе, крім шляху.</summary>
    public string Endpoint => Scheme(Protocol) + "://" + (User.Length > 0 ? User + "@" : "")
                              + (Host.Contains(':') ? "[" + Host + "]" : Host)
                              + (Port == DefaultPort(Protocol) ? "" : ":" + Port.ToString(CultureInfo.InvariantCulture));

    public override string ToString() => Endpoint + Path;
}
