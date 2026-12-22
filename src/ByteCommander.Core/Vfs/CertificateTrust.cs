using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ByteCommander.Core.Vfs;

/// <summary>
/// Довіра до сертифікатів, які не пройшли перевірку системи (самопідписані NAS тощо): спільна для FTPS, WebDAV і Nextcloud.
/// Файл — рядки «сервер:порт SHA256», які користувач підтвердив раніше.
/// </summary>
static class CertificateTrust
{
    /// <summary>null — сертифікат прийнято; інакше запитання користувачеві, на яке він може відповісти згодою.</summary>
    public static RemoteTrustException? Check(string host, int port, X509Certificate certificate, SslPolicyErrors errors, string trustFile)
    {
        if (errors == SslPolicyErrors.None) return null;
        var endpoint = $"{host}:{port}";
        var print = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
        var entry = $"{endpoint} {print}";
        var known = File.Exists(trustFile)
            ? File.ReadLines(trustFile).Where(l => l.StartsWith(endpoint + " ", StringComparison.Ordinal)).ToList()
            : [];
        if (known.Contains(entry)) return null;

        var shown = $"{endpoint}\n{certificate.Subject}\nSHA256 {print}";
        // Інший сертифікат там, де один уже підтверджено, — ознака перехоплення, а не звичайне перше знайомство.
        var question = known.Count > 0
            ? $"СЕРТИФІКАТ СЕРВЕРА ЗМІНИВСЯ — можливе перехоплення з’єднання ({errors}):\n{shown}\n\n"
              + $"Раніше підтверджено: SHA256 {known[^1][(endpoint.Length + 1)..]}\n"
              + "Погоджуйтеся, лише якщо сертифікат справді оновлено: звірте відбиток з адміністратором сервера."
            : $"Сертифікат сервера не пройшов перевірку ({errors}):\n{shown}";
        return new RemoteTrustException(question, () => KnownHosts.AppendLine(trustFile, entry));
    }
}
