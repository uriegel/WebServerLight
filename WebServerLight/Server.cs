using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using CsTools;
using CsTools.Extensions;
using WebServerLight.Routing;
using WebServerLight.Sessions;
using static CsTools.Functional.Memoization;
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

    internal static Func<X509Certificate2> GetCertificate { get; } = Memoize(InitCertificate, Resetter);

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

        List<Route>? secureRoutes = null;
        if (Configuration.LetsEncrypt)
        {
            secureRoutes = [ new MethodRoute(Method.Options, [ new RequestRoute(requests.ServeOptions) ]) ];
            var secureRouteList = new List<Route>();
            foreach (var route in Configuration.LetsEncryRoutes)
                secureRouteList.Add(route);
            if (secureRouteList.Count > 0)
                secureRoutes.AddRange(secureRouteList);
            
        }

        if (Configuration.onWebSocket != null)
            routes.Add(new UpdateRoute());

        foreach (var sites in Configuration.WebsitesFromResource)
        {
            var siteRoutes = new MethodRoute(Method.Get, [new RequestRoute(requests.ServeResourceWebsite)]);
            if (sites.IsSecure && sites.Host != null)
                secureRoutes?.Add(HostRoute.New(sites.Host).Add(new SecureRoute().Add(siteRoutes)));
            else
                routes.Add(sites.Host != null
                    ? new HostRoute([sites.Host], [siteRoutes])
                    : siteRoutes);    
        }

        if (secureRoutes != null)
            LetsEncryptRoutes = new Route([new HttpsRoute(secureRoutes)]);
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
                }               
            })]));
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
            http3Server = new Http3Core.Http.Http3Server()
            {
                Port = Configuration.HttpsPort ?? 443,
                CertificateProvider = GetCertificate,
                RequestHandler = async (request, response, cancellationToken) =>
                {
                    var message = new Http3.Message(this, request, response);
                    var result = await DispatchAsync(message);
                    if (result == RouteResult.Next)
                        await message.Send404Async();
                }
            };
            http3Server.StartAsync().GetAwaiter().GetResult();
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
            http3Server?.StopAsync().GetAwaiter().GetResult();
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

    public void InitResponseHeaders(IRequest request)
    {
        request.AddResponseHeader("Date", DateTime.Now.ToUniversalTime().ToString("R"));
        request.AddResponseHeader("Server", Configuration.ServerName);

        // if (server.Configuration.XFrameOptions != XFrameOptions.NotSet)
        //     headers["X-Frame-Options"] = server.Configuration.XFrameOptions.ToString();
        // if (server.Configuration.HstsDurationInSeconds > 0)
        //     headers["Strict-Transport-Security"] = $"max-age={server.Configuration.HstsDurationInSeconds}";

        if (Configuration.AllowedOrigins.Count > 0)
        {
            var origin = request.RequestHeaders.GetValue("origin");
            if (!string.IsNullOrEmpty(origin) && string.Compare(origin, request.Host, true) != 0)
            {
                var originToAllow = Configuration.AllowedOrigins.FirstOrDefault(n => string.Compare(n, origin, true) == 0);
                if (originToAllow != null)
                    request.AddResponseHeader("Access-Control-Allow-Origin", originToAllow);
            }
        }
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

    static X509Certificate2 InitCertificate()
    {
        var certFile = Http11.LetsEncryptRoute.EncryptDirectory.AppendPath("certificate.pfx");
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(
            certFile,
            GetPfxPassword(),
            X509KeyStorageFlags.EphemeralKeySet,
            Pkcs12LoaderLimits.Defaults);
        StartCertificateTimer();
        return certificate;
    }

    static string InitGetPfxPassword()
        => "/etc"
                .AppendPath("letsencrypt-cert")
                ?.ReadAllTextFromFilePath()
                ?.Trim()
                ?? "".SideEffect(_ => WriteLine("!!!NO PASSWORD!!", LogLevel.Error));

    static void StartCertificateTimer()
        => certificateResetter ??= new(_ => Resetter.Reset(),
                null,
                TimeSpan.FromDays(1),
                TimeSpan.FromDays(1));

    static Resetter Resetter { get; } = new Resetter();
    static Func<string> GetPfxPassword { get; } = Memoize(InitGetPfxPassword, Resetter);
    static Timer? certificateResetter;
    readonly TcpListener? listener = server.HttpPort.HasValue ? DualModeTcpListener.Create(server.HttpPort.Value).Listener : null;
    readonly TcpListener? tlsListener = server.HttpsPort.HasValue ? DualModeTcpListener.Create(server.HttpsPort.Value).Listener : null;
    Http3Core.Http.Http3Server? http3Server;
    readonly Requests requests = new(server);
}
