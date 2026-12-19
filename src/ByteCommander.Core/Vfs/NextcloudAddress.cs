using System.Globalization;

namespace ByteCommander.Core.Vfs;

/// <summary>
/// Адреса Nextcloud, як її вводить користувач: <c>host</c>, <c>host:8443/nextcloud</c> чи <c>http://host</c>.
/// Профіль Nextcloud — звичайний WebDAV-профіль, розпізнаний за каталогом <c>/remote.php/dav/files/…</c> (ADR-0026).
/// </summary>
public sealed class NextcloudAddress
{
    const string Files = "/remote.php/dav/files/";

    NextcloudAddress(RemoteProtocol protocol, string host, int port, string prefix)
    {
        Protocol = protocol;
        Host = host;
        Port = port;
        Prefix = prefix;
    }

    public RemoteProtocol Protocol { get; }
    public string Host { get; }
    public int Port { get; }

    /// <summary>Підтека встановлення: порожній рядок чи <c>/nextcloud</c>.</summary>
    public string Prefix { get; }

    /// <summary>Корінь сервера зі слешем у кінці.</summary>
    public Uri BaseUri => new UriBuilder(Protocol == RemoteProtocol.WebDavs ? Uri.UriSchemeHttps : Uri.UriSchemeHttp,
        Host, Port, Prefix + "/").Uri;

    /// <summary>Приймає й адресу, скопійовану з браузера: усе від <c>/index.php</c> чи <c>/apps/</c> відкидається.</summary>
    /// <exception cref="FormatException">Це не адреса сервера.</exception>
    public static NextcloudAddress Parse(string text)
    {
        var value = text.Trim();
        if (!value.Contains("://", StringComparison.Ordinal)) value = Uri.UriSchemeHttps + "://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.UserInfo.Length > 0
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new FormatException("Вкажіть адресу сервера, наприклад cloud.example.com.");
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        foreach (var page in new[] { "/index.php", "/remote.php", "/apps/", "/login" })
        {
            int at = path.IndexOf(page, StringComparison.Ordinal);
            if (at >= 0) path = path[..at];
        }
        return new NextcloudAddress(uri.Scheme == Uri.UriSchemeHttps ? RemoteProtocol.WebDavs : RemoteProtocol.WebDav,
            uri.Host, uri.Port, path.TrimEnd('/'));
    }

    /// <summary>Каталог профілю: файли користувача і, за потреби, тека в них.</summary>
    public string DirectoryFor(string userId, string folder)
    {
        var tail = folder.Replace('\\', '/').Trim('/');
        return Prefix + Files + userId + (tail.Length > 0 ? "/" + tail : "");
    }

    /// <summary>Чи веде профіль у файли Nextcloud; якщо так — з чого його складено.</summary>
    public static bool TryRead(ConnectionProfile profile, out NextcloudAddress? address, out string userId, out string folder)
    {
        address = null;
        userId = folder = "";
        if (profile.Protocol is not (RemoteProtocol.WebDavs or RemoteProtocol.WebDav)
            || !TrySplit(profile.Directory, out var prefix, out userId, out folder)) return false;
        address = new NextcloudAddress(profile.Protocol, profile.Host, profile.Port, prefix);
        return true;
    }

    internal static bool TrySplit(string path, out string prefix, out string userId, out string rest)
    {
        prefix = userId = rest = "";
        int at = path.IndexOf(Files, StringComparison.Ordinal);
        if (at < 0) return false;
        var tail = path[(at + Files.Length)..].Trim('/');
        int slash = tail.IndexOf('/', StringComparison.Ordinal);
        prefix = path[..at];
        userId = slash < 0 ? tail : tail[..slash];
        rest = slash < 0 ? "" : tail[(slash + 1)..];
        return userId.Length > 0;
    }

    public override string ToString()
    {
        var scheme = Protocol == RemoteProtocol.WebDavs ? "" : "http://";
        var port = Port == VfsPath.DefaultPort(Protocol) ? "" : ":" + Port.ToString(CultureInfo.InvariantCulture);
        return scheme + Host + port + Prefix;
    }
}
