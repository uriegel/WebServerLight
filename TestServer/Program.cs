using CsTools;
using CsTools.Extensions;
using WebServerLight;
using WebServerLight.Routing;

using static System.Console;

const int port = 5050;

WriteLine($"Test site:  http://localhost:{port}");

// TODO Svc-Alt in HTTPS 1.1 only?
// TODO Build Home server with HTTP/1.1 only 
// TODO Build Home server with HTTP/3, compare sizes 
// TODO Favicon 404
// TODO Favicon image


var server =
    WebServer
        .New()
        .Logging(LogLevel.Trace)
        .Http(port)
        .Https(4433)
        .WebsiteFromResource()
        .Favicon("favicon")
        .UseLetsEncrypt()
        .SecureRoute("uriegel.de", SecureRoute.New()
            .Add(MethodRoute
            .New(Method.Get)       
                .Request(ServeHttps)))
        .Route(MethodRoute
            .New(Method.Get)
            .Add(PathRoute
                    .New("/video")
                    .Request(GetVideo))
            .Add(PathRoute
                    .New("/image")
                    .Request(GetImage)))
        .Route(MethodRoute
            .New(Method.Post, OnPostError)
            .Add(PathRoute
                    .New("/json/cmd4")
                    .Request(JsonPost4))
            .Add(PathRoute
                    .New("/json/cmdE")
                    .Request(JsonPostE))
            .Add(PathRoute
                    .New("/json")
                    .Request(JsonPost))
            .Add(PathRoute
                    .New("/sendtext")
                    .Request(GetText)))
        .Route(HttpRoute
            .New()
            .Add(PathRoute
                .New("/media")
                .Add(MethodRoute
                    .New(Method.Get)
                    .Request(GetMediaFile)
                    .Request(GetMedia)))
            //.Add(WebSiteRoute.New("/mnt/Home/Projekte/virtual-table-component"))
        )
        .WebSocket(WebSocket)
        .AddAllowedOrigin($"http://localhost:{port}")
        .AccessControlMaxAge(TimeSpan.FromMinutes(1))
        .UseRange()
        .Build();
    
server.Start();
ReadLine();
server.Stop();

async Task<bool> GetMedia(IRequest request)
{
    var path = "/daten/Videos".AppendPath(request.SubPath);
    if (request.SubPath?.Contains('.') == true)
        return false;
    WriteLine($"GetMedia: {path}");
    var info = new DirectoryInfo(path);
    if (!info.Exists)
        return false;
    var json = new DirectoryContent(
        [.. info.GetDirectories().Select(n => n.Name).OrderBy(n => n)],
        [.. info.GetFiles().Select(n => n.Name).OrderBy(n => n)]
    );
    await request.SendJsonAsync(json, json.GetType());
    return true;
}

async Task<bool> GetMediaFile(IRequest request)
{
    var path = "/daten/Videos".AppendPath(request.SubPath);
    if (request.SubPath?.Contains('.') != true || !File.Exists(path))
        return false;
    WriteLine($"GetMediaFile: {path}, {File.Exists(path)}");
    using var video = File.OpenRead(path);
    if (video != null)
    {
        await request.SendAsync(video, video.Length, MimeType.Get(".mp4") ?? MimeTypes.TextPlain);
        return true;
    }
    else
        return false;
}

async Task<bool> GetImage(IRequest request)
{
    await request.SendResourceAsync("image", MimeTypes.ImageJpeg);
    return true;
}

async Task<bool> GetVideo(IRequest request)
{
    var path = "/media/uwe/Daten/Videos/2010.mp4";
    if (File.Exists(path))
    {
        await request.SendFileAsync(path);
        return true;
    }
    else
        return false;
}

async Task<bool> JsonPost4(IRequest request)
{
    var response = new Response([
        new Contact("Charlie Parker", 34),
        new Contact("Miles Davis", 90),
        new Contact("John Coltrane", 99)], 123, "Response without input");
    await request.SendJsonAsync(response);
    return true;
}

async Task OnPostError(Exception e, IRequest request)
{
    await request.SendJsonAsync(new { Error = "An error has occurred, e"});
}

async Task<bool> JsonPostE(IRequest request)
{
    throw new ApplicationException("This is a test exception");
}

async Task<bool> JsonPost(IRequest request)
{
    var data = await request.DeserializeAsync<Data>();
    var response = new Response([
        new Contact("Charlie Parker", 34),
        new Contact("Miles Davis", 90),
        new Contact("John Coltrane", 99)], 123, request.Url);

    await request.SendJsonAsync(response);
    return true;
}

async Task<bool> GetText(IRequest request)
{
    var contentLength = request.RequestHeaders.GetValue("content-length")?.ParseLong();
    var payload = request.Payload;
    if (payload != null)
    {
        var length = payload.Length;
        var text = await request.GetRequestText();
        WriteLine($"GetText called with: {text}");
    }
    
    await request.SendJsonAsync(new {});
    return true;
}


async void WebSocket(IWebSocket webSocket)
{
    var i = 0;
    while (true)
    {
        await Task.Delay(5000);
        await webSocket.SendString($"Web socket text: {++i}");
    }
}

async Task<bool> ServeHttps(IRequest request)
{
    request.AddResponseHeader("Alt-Svc", "h3=\":443\"; ma=86400");
    await request.SendTextAsync("HTTPS Request...");
    return true;
}

record Data(string Text, int Id, IEnumerable<string> LongArray);
record Response(IEnumerable<Contact> Contacts, int ID, string Name);
record Contact(string Name, int Id);
record DirectoryContent(string[] Directories, string[] Files);