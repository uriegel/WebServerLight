using System.Net.Sockets;
using CsTools.Extensions;

namespace WebServerLight.Routing;

class Requests(WebServer configuration)
{
    public static async ValueTask<RouteResult> Send404(IRequest msg)
    {
        await msg.Send404Async();
        return RouteResult.Keepalive;
    }

    public static Func<IRequest, ValueTask<RouteResult>> ServeRequest(Func<IRequest, Task<bool>> request)
    {
        return ServeRequest;
        
        async ValueTask<RouteResult> ServeRequest(IRequest msg)
        {
            try
            {
                return await request(msg)
                    ? RouteResult.Keepalive
                    : RouteResult.Next;
            }
            catch (IOException ioe) when (ioe.InnerException is SocketException se && se.SocketErrorCode == SocketError.ConnectionReset) 
            {
                Console.WriteLine($"ServerRequest: connection reset");
                throw new ConnectionResetException();
            }
            catch (IOException ioe) when (ioe.InnerException is SocketException se) 
            {
                Console.WriteLine($"ServerRequest: connection reset");
                throw new ConnectionClosedException();
            }
        }
    }

    public async ValueTask<RouteResult> ServeResourceWebsite(IRequest msg)
    {
        var url = msg.Url;
        url = url != "/" ? url : "/index.html";
        var res = Resources.Get(url);
        if (res != null)
        {
            await msg.SendAsync(res, (int)res.Length, url?.GetFileExtension()?.ToMimeType() ?? MimeTypes.TextHtml, Server.CreationTime);
            return RouteResult.Keepalive;
        }
        else
            return RouteResult.Next;
    }

    public async ValueTask<RouteResult> ServeOptions(IRequest msg)
    {
        var request = msg.RequestHeaders.GetValue("Access-Control-Request-Headers");
        if (request != null)
            msg.AddResponseHeader("Access-Control-Allow-Headers", request);
        request = msg.RequestHeaders.GetValue("Access-Control-Request-Method");
        if (request != null)
            msg.AddResponseHeader("Access-Control-Allow-Methods", "*");
        if (configuration.AccessControlMaxAgeStr != null)
            msg.AddResponseHeader("Access-Control-Max-Age", configuration.AccessControlMaxAgeStr);
        await msg.SendResponseHeadersAsync();
        return RouteResult.Keepalive;
    }
}