using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ByteCommander.Core.Operations;

/// <summary>Очікувана сума одного файлу. <see cref="File"/> — шлях відносно файлу сум, з «/».</summary>
public sealed record ChecksumEntry(string File, HashAlgorithmName Algorithm, string Hex);

/// <summary>Розбір файлів контрольних сум (md5sum, sha256sum, sha512sum, BSD-формат, лише сума).</summary>
public static partial class ChecksumFile
{
    static readonly string[] Extensions = [".md5", ".sha1", ".sha256", ".sha384", ".sha512", ".md5sum", ".sha1sum", ".sha256sum", ".sha512sum"];

    public static bool IsChecksumFile(string name) =>
        Extensions.Any(e => name.Length > e.Length && name.EndsWith(e, StringComparison.OrdinalIgnoreCase))
        || SumsList().IsMatch(name);

    /// <param name="name">Ім’я самого файлу сум: з нього береться ім’я, якщо всередині лише сума.</param>
    /// <exception cref="FormatException">Жодної суми не знайдено.</exception>
    public static IReadOnlyList<ChecksumEntry> Parse(string name, string text)
    {
        var entries = new List<ChecksumEntry>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            string hex, file;
            if (Bsd().Match(line) is { Success: true } bsd) (file, hex) = (bsd.Groups[1].Value, bsd.Groups[2].Value);
            else if (Gnu().Match(line) is { Success: true } gnu) (hex, file) = (gnu.Groups[1].Value, gnu.Groups[2].Value);
            else continue;
            HashAlgorithmName? algorithm = hex.Length switch
            {
                32 => HashAlgorithmName.MD5,
                40 => HashAlgorithmName.SHA1,
                64 => HashAlgorithmName.SHA256,
                96 => HashAlgorithmName.SHA384,
                128 => HashAlgorithmName.SHA512,
                _ => null,
            };
            if (algorithm == null) continue;
            if (file.Length == 0) file = WithoutExtension(name);
            entries.Add(new ChecksumEntry(Relative(file), algorithm.Value, hex.ToUpperInvariant()));
        }
        return entries.Count > 0 ? entries : throw new FormatException($"У файлі «{name}» немає контрольних сум.");
    }

    public static string Extension(HashAlgorithmName algorithm) => "." + algorithm.Name!.ToLowerInvariant();

    /// <summary>Рядок файлу сум у форматі md5sum/sha512sum.</summary>
    public static string Format(string hex, string name) => $"{hex.ToLowerInvariant()}  {name}\n";

    static string WithoutExtension(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    // Суми часто рахують на іншій машині з повним шляхом: такий файл шукаємо поруч за самим ім’ям.
    static string Relative(string file)
    {
        var path = file.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        bool absolute = path.StartsWith('/') || (path.Length > 1 && path[1] == ':') || path.Split('/').Contains("..");
        return absolute ? path[(path.LastIndexOf('/') + 1)..] : path;
    }

    [GeneratedRegex(@"^(?:MD5|SHA1|SHA256|SHA384|SHA512)\s*\((.+)\)\s*=\s*([0-9A-Fa-f]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Bsd();

    // «сума  ім’я», «сума *ім’я» або сама сума.
    [GeneratedRegex(@"^([0-9A-Fa-f]{32,128})(?:[ \t]+\*?(.+))?$")]
    private static partial Regex Gnu();

    [GeneratedRegex(@"^(MD5|SHA1|SHA256|SHA384|SHA512)SUMS(\.txt)?$", RegexOptions.IgnoreCase)]
    private static partial Regex SumsList();
}
