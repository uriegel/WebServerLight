using CsTools.Extensions;

namespace WebServerLight.Routing;

public class PathRoute(string path, List<Route> routes) : Route(routes)
{
    public static PathRoute New(string path) => new(path);

    internal PathRoute(string path) : this(path, []) { }

    internal override async ValueTask<RouteResult> Probe(IRequest msg, Func<Exception, IRequest, Task>? onException)
        => CheckPath(msg.Url, path)
                ? await ProbeRoutes(msg.SideEffect(n => (n as IRoutingRequest)?.SetRequestPath(path)), onException)
                : RouteResult.Next;

    static bool CheckPath(string urlPath, string routePath)
        => (urlPath + '/').StartsWith(routePath + '/', StringComparison.CurrentCultureIgnoreCase);
}