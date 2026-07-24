using CsTools.Extensions;

namespace WebServerLight.Routing;

public class WebSiteRoute(string? currentDirectory) : Route([])
{
    public static WebSiteRoute New(string? currentDirectory = null) => new(currentDirectory);

    internal override async ValueTask<RouteResult> Probe(IRequest msg, Func<Exception, IRequest, Task>? onException)
        => await GetFile(msg)
            ? RouteResult.Keepalive
            : RouteResult.Next;
        
    async Task<bool> GetFile(IRequest request)
    {
        try
        {
            var subPath = request.Url[1..];
            if (subPath == null)
                return false;
            using var stream = File.OpenRead(currentDirectory != null ? currentDirectory.AppendPath(subPath) : subPath);

            await request.SendAsync(stream, stream.Length, subPath?.GetFileExtension()?.ToMimeType() ?? "text/plain", new FileInfo(stream.Name).LastWriteTime);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
            return false;
        }
    }
}
