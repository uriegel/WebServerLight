using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using static WebServerLight.Logging;

namespace WebServerLight.Sessions;

static class SecureSocketSession
{
    public static async Task<Stream?> GetTlsNetworkStreamAsync(this TcpClient tcpClient, int id, WebServer configuration)
    {
        var stream = tcpClient.GetStream();
        var sslStream = new SslStream(stream);
        if (configuration.AllowRenegotiation)
            await sslStream.AuthenticateAsServerAsync(configuration.Certificate ?? Server.GetCertificate(), false, SslProtocols.Tls12 | SslProtocols.Tls13, true);
        else
            await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions()
            {
                AllowRenegotiation = false,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ServerCertificate = configuration.Certificate ?? Server.GetCertificate(),
                CertificateRevocationCheckMode = X509RevocationMode.Offline
            });

        var negotiatedCipherSuite = sslStream.NegotiatedCipherSuite;
        WriteLine($"{id}- Secure protocol: {sslStream.SslProtocol}, Cipher suite: {negotiatedCipherSuite}");

        return sslStream;
    }
}