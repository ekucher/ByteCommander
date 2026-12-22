using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ByteCommander.Core.Vfs;

/// <summary>Що відомо про ключ сервера.</summary>
public enum HostKeyStatus { Trusted, Unknown, Changed, Revoked }

/// <summary>
/// Ключі серверів у форматі OpenSSH known_hosts. Читає власний файл застосунку й файл користувача (~/.ssh);
/// нові ключі дописує лише у власний.
/// </summary>
public sealed class KnownHosts(string ownFile, params string[] otherFiles)
{
    sealed record Line(string Marker, string Hosts, string Type, string Key);

    static readonly Lock Appending = new();

    // OpenSSH зберігає (і хешує) ім’я сервера в нижньому регістрі.
    static string HostName(string host, int port) =>
        port == 22 ? host.ToLowerInvariant() : $"[{host.ToLowerInvariant()}]:{port}";

    /// <summary>Дописує рядок, не приклеюючи його до останнього, якщо той без переносу.</summary>
    internal static void AppendLine(string file, string line)
    {
        lock (Appending)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            using var stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            bool glued = false;
            if (stream.Length > 0)
            {
                stream.Seek(-1, SeekOrigin.End);
                glued = stream.ReadByte() != '\n';
            }
            stream.Seek(0, SeekOrigin.End);
            stream.Write(Encoding.UTF8.GetBytes((glued ? "\n" : "") + line + "\n"));
        }
    }

    /// <summary>Тип ключа з його власних даних: алгоритм підпису RSA називається інакше, ніж тип.</summary>
    public static string KeyType(byte[] key)
    {
        if (key.Length < 4) return "";
        int length = BinaryPrimitives.ReadInt32BigEndian(key);
        return length > 0 && length <= key.Length - 4 ? Encoding.ASCII.GetString(key, 4, length) : "";
    }

    public static string Fingerprint(byte[] key) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=');

    public HostKeyStatus Check(string host, int port, byte[] key)
    {
        var type = KeyType(key);
        var encoded = Convert.ToBase64String(key);
        bool sameTypeDiffers = false, trusted = false;
        foreach (var line in Lines(HostName(host, port)))
        {
            if (line.Marker == "@revoked" && line.Key == encoded) return HostKeyStatus.Revoked;
            if (line.Marker.Length > 0) continue;
            if (line.Key == encoded) trusted = true;
            else if (line.Type == type) sameTypeDiffers = true;
        }
        return trusted ? HostKeyStatus.Trusted : sameTypeDiffers ? HostKeyStatus.Changed : HostKeyStatus.Unknown;
    }

    /// <summary>Типи ключів, уже відомі для сервера: їх слід пропонувати серверу першими.</summary>
    public IReadOnlyList<string> Types(string host, int port) =>
        Lines(HostName(host, port)).Where(l => l.Marker.Length == 0).Select(l => l.Type).Distinct().ToList();

    /// <summary>
    /// Запитання про ще невідомий ключ. Відомі типи пропонуються серверу першими, тож ключ іншого типу означає,
    /// що сервер більше не має жодного з відомих ключів: це не схоже на перше підключення, і про це слід попередити.
    /// </summary>
    internal string NewKeyQuestion(string host, int port, string shown) =>
        Types(host, port) is { Count: > 0 } types
            ? $"УВАГА: сервер показав ключ іншого типу, ніж відомі раніше ({string.Join(", ", types)}). "
              + $"Можливо, його переналаштовано, а можливо, з’єднання перехоплено:\n{shown}\n\nЗвірте відбиток з адміністратором сервера."
            : $"Ключ сервера ще невідомий:\n{shown}";

    public void Add(string host, int port, byte[] key) =>
        AppendLine(ownFile, $"{HostName(host, port)} {KeyType(key)} {Convert.ToBase64String(key)}");

    IEnumerable<Line> Lines(string host)
    {
        foreach (var file in otherFiles.Prepend(ownFile))
        {
            if (!File.Exists(file)) continue;
            foreach (var raw in File.ReadLines(file))
            {
                var parts = raw.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || parts[0][0] == '#') continue;
                int i = parts[0][0] == '@' ? 1 : 0;
                if (parts.Length < i + 3 || !Matches(parts[i], host)) continue;
                yield return new Line(i == 1 ? parts[0] : "", parts[i], parts[i + 1], parts[i + 2]);
            }
        }
    }

    static bool Matches(string patterns, string host)
    {
        if (patterns.StartsWith("|1|", StringComparison.Ordinal))
        {
            var p = patterns.Split('|');
            if (p.Length != 4) return false;
            try
            {
#pragma warning disable CA5350 // формат known_hosts: HMAC-SHA1 лише приховує ім’я сервера
                var hash = HMACSHA1.HashData(Convert.FromBase64String(p[2]), Encoding.UTF8.GetBytes(host));
#pragma warning restore CA5350
                return Convert.ToBase64String(hash) == p[3];
            }
            catch (FormatException)
            {
                return false;
            }
        }
        bool matched = false;
        foreach (var pattern in patterns.Split(','))
        {
            bool negated = pattern.StartsWith('!');
            var regex = "^" + Regex.Escape(negated ? pattern[1..] : pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            if (!Regex.IsMatch(host, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) continue;
            if (negated) return false;
            matched = true;
        }
        return matched;
    }
}
