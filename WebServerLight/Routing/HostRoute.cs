namespace WebServerLight.Routing;

public class HostRoute(string[] hosts, List<Route> routes) : Route(routes)
{
    public static HostRoute New(string[] hosts) => new(hosts);
    public static HostRoute New(string host) => new([host]);

    internal HostRoute(string[] host) : this(host, []) { }

    internal override async ValueTask<RouteResult> Probe(IRequest msg, Func<Exception, IRequest, Task>? onException)
        => msg is Message message && message.HostIncluded(hosts)
                ? await ProbeRoutes(msg, onException)
                : RouteResult.Next;
}
