namespace WebServerLight.Routing;

class RequestRoute(Func<IRequest, ValueTask<RouteResult>> request) : Route([])
{
    internal override async ValueTask<RouteResult> Probe(IRequest msg, Func<Exception, IRequest, Task>? onException)
    {
        try
        {
            return await request(msg);
        }
        catch (Exception e)
        {
            if (onException != null)
            {
                await onException(e, msg);
                return RouteResult.Keepalive;
            }
            else
                throw;
        }
    }
}

