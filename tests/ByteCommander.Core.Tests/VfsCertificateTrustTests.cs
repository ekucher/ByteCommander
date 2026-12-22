using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

public sealed class VfsCertificateTrustTests : IDisposable
{
    const SslPolicyErrors SelfSigned = SslPolicyErrors.RemoteCertificateChainErrors;

    readonly string temp = Directory.CreateTempSubdirectory("bc-cert-").FullName;
    readonly X509Certificate2 first = Certificate(), second = Certificate();

    public void Dispose()
    {
        first.Dispose();
        second.Dispose();
        Directory.Delete(temp, true);
    }

    string TrustFile => Path.Combine(temp, "certificates");

    static X509Certificate2 Certificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new CertificateRequest("CN=nas.test", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    RemoteTrustException? Check(X509Certificate certificate, int port = 990, SslPolicyErrors errors = SelfSigned) =>
        CertificateTrust.Check("nas.test", port, certificate, errors, TrustFile);

    [Fact]
    public void Valid_certificate_needs_no_question()
    {
        Assert.Null(Check(first, errors: SslPolicyErrors.None));
        Assert.False(File.Exists(TrustFile));
    }

    [Fact]
    public void Confirmed_certificate_is_not_asked_again_but_only_for_that_endpoint()
    {
        var question = Check(first);
        Assert.NotNull(question);
        Assert.DoesNotContain("ЗМІНИВСЯ", question.Message);
        question.Accept();

        Assert.Null(Check(first));
        var otherPort = Check(first, port: 99);
        Assert.NotNull(otherPort);
        Assert.DoesNotContain("ЗМІНИВСЯ", otherPort.Message);
    }

    [Fact]
    public void Another_certificate_for_known_endpoint_is_reported_as_changed()
    {
        Check(first)!.Accept();

        var question = Check(second);

        Assert.NotNull(question);
        Assert.Contains("ЗМІНИВСЯ", question.Message);
        Assert.Contains(Convert.ToHexString(SHA256.HashData(first.RawData)), question.Message);
        Assert.Contains(Convert.ToHexString(SHA256.HashData(second.RawData)), question.Message);
        question.Accept();
        Assert.Null(Check(second));
    }
}
