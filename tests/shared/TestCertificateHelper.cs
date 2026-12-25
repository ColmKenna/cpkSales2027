using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace IdentityServerProject.Tests.Infrastructure;

internal static class TestCertificateHelper
{
    public static byte[] CreateSelfSignedPkcs12(
        string password,
        string subjectName = "CN=identityserver-tests")
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest(
            subjectName, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return certificate.Export(X509ContentType.Pkcs12, password);
    }
}
