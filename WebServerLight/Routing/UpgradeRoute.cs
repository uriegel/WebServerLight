using CsTools.Extensions;
using WebServerLight.Http11;

namespace WebServerLight.Routing;

class UpdateRoute() : Route([])
{
    internal async override ValueTask<RouteResult> Probe(IRequest msg, Func<Exception, IRequest, Task>? onException)
    {
        if (msg is Message message)
        {
            var upgrade = message.RequestHeaders.GetValue("upgrade");
            return upgrade != null && string.Compare(upgrade, "websocket", true) == 0
                ? await RouteResult.Detach.SideEffectAsync(async _ => await message.UpgradeWebSocket())
                : RouteResult.Next;
        }
        else
            return RouteResult.Next;
    }
}
