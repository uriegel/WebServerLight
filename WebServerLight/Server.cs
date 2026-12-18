using System.Net.Sockets;
using System.Reflection;
using CsTools;
using CsTools.Extensions;
using WebServerLight.Routing;
using WebServerLight.Sessions;

using static WebServerLight.Logging;

namespace WebServerLight;

class Server(WebServer server) : IServer
{
    /// <summary>
    /// Time when the app which is using this server was created
    /// </summary>
    public static DateTime? CreationTime { get => field ??= GetCreationTime(); }

    /// <summary>
    /// Is this Web Server started
    /// </summary>
    public bool IsStarted { get; private set; }

    /// <summary>
    /// Web Server's configuration
    /// </summary>
    public WebServer Configuration { get => server; }

    public int SocketLifetime { get => server.SocketLifetime; }

    public Route Routes { get; private set; } = new Route([]);

    internal Route? LetsEncryptRoutes { get; private set; }
    /// <summary>
    /// Starts the Web Server
    /// </summary>
    public void Start()
    {
        WriteLine("Starting...", LogLevel.Info);
        var routes = new List<Route>
        {
            new MethodRoute(Method.Options, [ new RequestRoute(requests.ServeOptions) ])
        };

        if (Configuration.LetsEncrypt)
        {
            var secureRoutes = new List<Route>
            {
                new MethodRoute(Method.Options, [ new RequestRoute(requests.ServeOptions) ])
            };
            var secureRouteList = new List<Route>();
            foreach (var route in Configuration.LetsEncryRoutes)
                secureRouteList.Add(route);
            if (secureRouteList.Count > 0)
                secureRoutes.AddRange(secureRouteList);
            LetsEncryptRoutes = new Route([new HttpsRoute(secureRoutes)]);
        }

        if (Configuration.onWebSocket != null)
            routes.Add(new UpdateRoute());

        var getRoute = new List<Route>();
        foreach (var route in Configuration.Routes)
            getRoute.Add(route);
        if (Configuration.IsWebsiteFromResource)
            getRoute.Add(new RequestRoute(requests.ServeResourceWebsite));
        if (getRoute.Count > 0)
            routes.Add(new MethodRoute(Method.Get, getRoute));

        var routeList = new List<Route>();
        foreach (var route in Configuration.Routes)
            routeList.Add(route);
        if (routeList.Count > 0)
            routes.AddRange(routeList);

        if (Configuration.FaviconFromResource != null)
            routes.Add(new MethodRoute(Method.Get, [ new PathRoute("/favicon.ico").Request(async r => {
                {
                    await r.SendResourceAsync(Configuration.FaviconFromResource, MimeTypes.ImagePng);
                    return true;
}               })]));    
        routes.Add(new RequestRoute(Requests.Send404));
        Routes = new Route(routes);

        if (Configuration.LetsEncrypt)
            LetsEncryptRoutes!.Add(
                HttpRoute
                    .New()
                    .Add(
                        HostRoute
                            .New(Http11.LetsEncryptRoute.SecureDomains)
                            .Add(new Http11.LetsEncryptRoute())));

        if (listener != null)
        {
            WriteLine("Starting HTTP listener...", LogLevel.Info);
            listener.Start();
            WriteLine("HTTP listener started", LogLevel.Info);
        }
        if (tlsListener != null)
        {
            WriteLine("Starting HTTPS listener...", LogLevel.Info);
            tlsListener.Start();
            WriteLine("HTTPS listener started", LogLevel.Info);
        }
        IsStarted = true;
        if (listener != null)
            StartConnecting(listener, false);
        if (tlsListener != null)
            StartConnecting(tlsListener, true);

        WriteLine("Started", LogLevel.Info);
    }

    /// <summary>
    /// Stops the Web Server
    /// </summary>
    public void Stop()
    {
        WriteLine("Stopping...", LogLevel.Info);
        if (listener != null)
        {
            WriteLine("Stopping HTTP listener...", LogLevel.Info);
            listener.Stop();
            WriteLine("HTTP listener stopped", LogLevel.Info);
        }

        if (tlsListener != null)
        {
            WriteLine("Stopping HTTPS listener...", LogLevel.Info);
            tlsListener.Stop();
            WriteLine("HTTPS listener stopped", LogLevel.Info);
        }
        WriteLine("Stopped", LogLevel.Info);
    }

    public async ValueTask<RouteResult> DispatchAsync(IRequest request)
    {
        request.UseRange = Configuration.UseRangeValue;
        var routes = LetsEncryptRoutes != null && request.HostIncluded(Http11.LetsEncryptRoute.SecureDomains)
            ? LetsEncryptRoutes
            : Routes;
        return await routes.Probe(request, null);
    }

    void StartConnecting(TcpListener listener, bool isSecured)
    {
        if (!IsStarted)
            return;

        new Thread(() =>
        {
            try
            {
                while (IsStarted)
                {
                    var client = listener.AcceptTcpClient();
                    OnConnected(client, isSecured);
                }
            }
            catch (SocketException se) when (se.SocketErrorCode == SocketError.Interrupted && !IsStarted)
            {
            }
            catch (Exception e)
            {
                WriteLine($"Error occurred in connecting thread: {e}", LogLevel.Error);
            }
        })
        {
            IsBackground = true
        }.Start();
    }

    void OnConnected(TcpClient tcpClient, bool isSecured)
    {
        try
        {
            if (!IsStarted)
                return;
            SocketSession.StartReceiving(this, tcpClient, isSecured);
        }
        catch (SocketException se) when (se.NativeErrorCode == 10054)
        {
        }
        catch (ObjectDisposedException)
        {
            // Stop() aufgerufen
            return;
        }
        catch (Exception e)
        {
            if (!IsStarted)
                return;
            WriteLine($"Error in OnConnected occurred: {e}", LogLevel.Error);
        }
    }

    static DateTime GetCreationTime()
    {
        var app = Assembly.GetEntryAssembly();
        return File.GetLastWriteTime(app?.Location.WhiteSpaceToNull() ?? Environment.ProcessPath ?? "");
    }

    readonly TcpListener? listener = server.HttpPort.HasValue ? DualModeTcpListener.Create(server.HttpPort.Value).Listener : null;
    readonly TcpListener? tlsListener = server.HttpsPort.HasValue ? DualModeTcpListener.Create(server.HttpsPort.Value).Listener : null;
    readonly Requests requests = new(server);
}
 