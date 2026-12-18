using System.Text.Json;
using CsTools.Extensions;
using CsTools.Functional;
using WebServerLight.Routing;
using static WebServerLight.Logging;

namespace WebServerLight.Http11;

class LetsEncryptRoute() : Route([])
{
    internal override async ValueTask<RouteResult> Probe(IRequest msg, Func<Exception, IRequest, Task>? onException)
        => msg is Message message && message.Url.StartsWith("/.well-known/acme-challenge")
            ? await Request(message)
            : RouteResult.Keepalive;

    internal static string[] SecureDomains
    {
        get
        {
            try
            {
                return field ??= [.. ReadRequest(GetCertificateOptionsFile())
                !.Domains
                .SideEffectForAll(n => WriteLine($"Using secure domain: {n}", LogLevel.Info))];
            }
            catch 
            {
                Console.WriteLine("LetsEncrypt is not configured!");
                return field = [];
            }
        }
    }

    internal static string EncryptDirectory
    {
        get => field ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "letsencrypt-cert");
    }

    static async Task<RouteResult> Request(Message msg)
    {
        try
        {
            var text = msg.Url.EndsWith("check")
                ? "checked"
                : EncryptDirectory
                    .AppendPath(msg.Url[28..])
                    .ReadAllTextFromFilePath()
                    .GetOrDefault("");

            await msg.SendTextAsync(text);
            return RouteResult.Keepalive;
        }
        catch (Exception e)
        {
            WriteLine($"An error has occurred in letsEncrypt route: {e}");
            await msg.Send404Async();
            return RouteResult.Close;
        }
    }

    static CertRequest? ReadRequest(string requestFile)
    {
        using var file = File.OpenRead(requestFile);
        return JsonSerializer.Deserialize<CertRequest>(file, Json.Defaults);
    }

    static string GetCertificateOptionsFile()
        => Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "letsencrypt-cert"), "cert.json");

    record CertRequest(string[] Domains);
}

