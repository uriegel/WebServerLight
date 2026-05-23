using CsTools.Extensions;

namespace WebServerLight.Routing;

class HostRoute(string[] hosts, List<Route> routes) : Route(routes)
{
    public static HostRoute New(string[] hosts) => new(hosts);
    public static HostRoute New(string host) => new([host]);

    internal HostRoute(string[] host) : this(host, []) { }

    internal override async ValueTask<RouteResult> Probe(IRequest msg, Func<Exception, IRequest, Task>? onException)
        => msg is Message message && IsHost(message.RequestHeaders.GetValue("host"))
                ? await ProbeRoutes(msg, onException)
                : RouteResult.Next;

    bool IsHost(string? host) => hosts.Any(n => n == host);
}
