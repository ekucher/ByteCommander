using System.Net.Security;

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
            if (CertificateTrust.Check(host, port, certificate, errors, trustFile) is not { } question) return true;
            refused(question);
            return false;
        };
        return handler;
    }
}
