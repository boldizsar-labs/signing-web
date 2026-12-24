using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace SignService.Client;

/// <summary>
/// TLS trust for a service with its own (e.g. self-signed) certificate: the given certificate is accepted as the
/// server certificate or as a root of its chain, in addition to what Windows already trusts. The host name is still
/// checked.
/// </summary>
public static class TrustedCertificate
{
    /// <summary>Handler for AddHttpClient(...).ConfigurePrimaryHttpMessageHandler or new HttpClient(handler).</summary>
    public static HttpMessageHandler CreateHandler(string certificateFile) =>
        CreateHandler(X509CertificateLoader.LoadCertificateFromFile(certificateFile));

    public static HttpMessageHandler CreateHandler(X509Certificate2 trusted) => new SocketsHttpHandler
    {
        SslOptions = { RemoteCertificateValidationCallback = (_, cert, chain, errors) => Validate(trusted, cert, chain, errors) },
    };

    internal static bool Validate(X509Certificate2 trusted, X509Certificate? cert, X509Chain? chain,
        SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }
        if (cert is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0)
        {
            return false; // name mismatch or no certificate
        }
        using var server = new X509Certificate2(cert);
        if (server.RawDataMemory.Span.SequenceEqual(trusted.RawDataMemory.Span))
        {
            return true;
        }
        using var custom = new X509Chain();
        custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        custom.ChainPolicy.CustomTrustStore.Add(trusted);
        custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null)
        {
            foreach (var element in chain.ChainElements)
            {
                custom.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }
        return custom.Build(server);
    }
}
