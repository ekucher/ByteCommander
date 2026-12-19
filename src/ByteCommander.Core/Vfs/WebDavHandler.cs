using System.Net.Security;
using System.Security.Cryptography;

namespace ByteCommander.Core.Vfs;

/// <summary>HTTP-обробник для WebDAV і Nextcloud: без переспрямувань і з перевіркою сертифіката, як у FTPS.</summary>
static class WebDavHandler
{
    /// <param name="refused">Отримує запитання про довіру, якщо сертифікат не прийнято.</param>
    public static SocketsHttpHandler Create(string host, int port, string trustFile, Action<RemoteTrustException> refused)
    {
        var handler = new SocketsHttpHandler
        {
            // Переспрямування могло б винести пароль на інший сервер.
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PreAuthenticate = true,
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (errors == SslPolicyErrors.None) return true;
            if (certificate == null) return false;
            var endpoint = $"{host}:{port}";
            var print = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
            var entry = $"{endpoint} {print}";
            if (File.Exists(trustFile) && File.ReadLines(trustFile).Contains(entry)) return true;
            refused(new RemoteTrustException(
                $"Сертифікат сервера не пройшов перевірку ({errors}):\n{endpoint}\n{certificate.Subject}\nSHA256 {print}",
                () => KnownHosts.AppendLine(trustFile, entry)));
            return false;
        };
        return handler;
    }
}
