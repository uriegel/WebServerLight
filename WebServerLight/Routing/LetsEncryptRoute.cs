using CsTools.Extensions;
using CsTools.Functional;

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
        // TODO when exception: connnection close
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
}

