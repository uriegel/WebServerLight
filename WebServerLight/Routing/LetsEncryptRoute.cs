using CsTools.Extensions;
using CsTools.Functional;

using static WebServerLight.Logging;

namespace WebServerLight.Routing;

class LetsEncryptRoute() : Route([])
{
    // TODO probe this route only for http routes and only for the configured HTTPS domains


    internal override async ValueTask<RouteResult> Probe(IRequest msg, Func<Exception, IRequest, Task>? onException)
        => msg is Message message && message.Url.StartsWith("/.well-known/acme-challenge")
            ? await Request(message)
            : RouteResult.Keepalive;

    static async Task<RouteResult> Request(Message msg)
    {
        try
        {
            var text = msg.Url.EndsWith("check")
                ? "checked"
                : "LETS_ENCRYPT_DIR"
                    .GetEnvironmentVariable()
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
}

