using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using CsTools.Extensions;
using WebServerLight.Routing;
using static CsTools.Functional.Memoization;
using static WebServerLight.Logging;

namespace WebServerLight.Sessions;

static class SecureSocketSession
{
    static Resetter Resetter { get; } = new Resetter();

    public static async Task<Stream?> GetTlsNetworkStreamAsync(this TcpClient tcpClient, int id, WebServer configuration)
    {
        var stream = tcpClient.GetStream();
        var sslStream = new SslStream(stream);
        if (configuration.AllowRenegotiation)
            await sslStream.AuthenticateAsServerAsync(configuration.Certificate ?? GetCertificate(), false, SslProtocols.Tls12 | SslProtocols.Tls13, true);
        else
            await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions()
            {
                AllowRenegotiation = false,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ServerCertificate = configuration.Certificate ?? GetCertificate(),
                CertificateRevocationCheckMode = X509RevocationMode.Offline
            });

        var negotiatedCipherSuite = sslStream.NegotiatedCipherSuite;
        WriteLine($"{id}- Secure protocol: {sslStream.SslProtocol}, Cipher suite: {negotiatedCipherSuite}");

        return sslStream;
    }

    static Func<X509Certificate2> GetCertificate { get; } = Memoize(InitCertificate, Resetter);

    static Func<string> GetPfxPassword { get; } = Memoize(InitGetPfxPassword, Resetter);

    static X509Certificate2 InitCertificate()
    {
        var certFile = Http11.LetsEncryptRoute.EncryptDirectory.AppendPath("certificate.pfx");
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(
            certFile,
            GetPfxPassword(),
            X509KeyStorageFlags.EphemeralKeySet,
            Pkcs12LoaderLimits.Defaults);
        StartCertificateTimer();
        return certificate;
    }

    static string InitGetPfxPassword()
        => "/etc"
                .AppendPath("letsencrypt-cert")
                ?.ReadAllTextFromFilePath()
                ?.Trim()
                ?? "".SideEffect(_ => WriteLine("!!!NO PASSWORD!!", LogLevel.Error));

    static void StartCertificateTimer()
        => certificateResetter ??= new(_ => Resetter.Reset(),
                null,
                TimeSpan.FromDays(1),
                TimeSpan.FromDays(1));
        
    static Timer? certificateResetter;
}