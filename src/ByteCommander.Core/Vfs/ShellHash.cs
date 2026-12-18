using System.Globalization;
using System.Security.Cryptography;

namespace ByteCommander.Core.Vfs;

/// <summary>Команди «md5sum/sha…sum» для сервера й розбір їхньої відповіді.</summary>
static class ShellHash
{
    public static string? Program(HashAlgorithmName algorithm) => algorithm.Name switch
    {
        "MD5" => "md5sum",
        "SHA1" => "sha1sum",
        "SHA256" => "sha256sum",
        "SHA384" => "sha384sum",
        "SHA512" => "sha512sum",
        _ => null,
    };

    /// <summary>Аргумент в одинарних лапках: оболонка нічого в ньому не тлумачить.</summary>
    public static string Quote(string text) => "'" + text.Replace("'", @"'\''") + "'";

    /// <summary>Сума з «сума  ім’я»; null — це не вона.</summary>
    public static string? Parse(string output, HashAlgorithmName algorithm)
    {
        int length = algorithm.Name switch { "MD5" => 32, "SHA1" => 40, "SHA256" => 64, "SHA384" => 96, _ => 128 };
        // Ім’я з «\» чи переведенням рядка sha…sum позначає «\» перед сумою.
        var line = output.TrimStart('\\');
        if (line.Length <= length || !char.IsWhiteSpace(line[length])) return null;
        var hex = line[..length];
        return hex.All(char.IsAsciiHexDigit) ? hex.ToUpperInvariant() : null;
    }

    /// <summary>Розмір із рядка «ls -ln»; null — не вдалося прочитати.</summary>
    public static long? Size(string output)
    {
        var fields = output.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 5 && long.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null;
    }
}
