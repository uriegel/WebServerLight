using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using CsTools;
using CsTools.Extensions;
using Http3Core.Http;

namespace WebServerLight.Http3;

sealed class Http3Message(Http3Request request, Http3Response response) : IRequest, IRoutingRequest
{
    public bool IsSecured => true;

    public string Url => Uri.UnescapeDataString(request.Path.SubstringUntil('?'));

    public string? Host => request.Authority;

    public ImmutableDictionary<string, string> QueryParts
        => field ??=
            MakeQuery(request.Path.SubstringAfter('?'))
                .ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);

    public Method Method
        => Enum.TryParse<Method>(request.Method, true, out var method)
            ? method
            : throw new NotSupportedException($"HTTP method '{request.Method}' is not supported.");

    public string? SubPath
        => subPath ??= requestPath != null
            ? Url[requestPath.Length..].Trim('/')
            : null;

    public bool UseRange { get; set; }

    public Stream? Payload => request.Body;

    public ImmutableDictionary<string, string> RequestHeaders
        => request.Headers.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);

    public bool HostIncluded(IEnumerable<string> hosts)
        => hosts.Any(n => string.Equals(n, Host, StringComparison.OrdinalIgnoreCase));

    public void AddResponseHeader(string key, string value)
        => response.Headers[key] = value;

    public async Task SendTextAsync(string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        AddResponseHeader("Content-Length", $"{bytes.Length}");
        AddResponseHeader("Content-Type", MimeTypes.TextPlain);
        await response.Body.WriteAsync(bytes);
    }        
    // TODO
    // I've used the UTF-8 byte length rather than string.Length, because HTTP Content-Length describes bytes, not characters.

    public async Task SendAsync(Stream stream, long length, string contentType, DateTime? lastModified = null)
    {
        if (lastModified.HasValue)
            AddResponseHeader("Last-Modified", lastModified.Value.ToUniversalTime().ToString("r"));

        AddResponseHeader("Content-Length", $"{length}");
        AddResponseHeader("Content-Type", contentType);
        // TODO: copies to memeory!
        await stream.CopyToAsync(response.Body);
    }

    public Task SendAsync(byte[] payload, string contentType, DateTime? lastModified = null)
        => SendAsync(new MemoryStream(payload, false), payload.Length, contentType, lastModified);
        
    public Task SendFileAsync(FileStream file)
        => SendAsync(file, file.Length, MimeType.Get(file.Name.GetFileExtension() ?? ".txt") ?? MimeTypes.ApplicationOctetStream, new FileInfo(file.Name).LastWriteTime);

    public async Task SendFileAsync(string fileName)
    {
        using var file = File.OpenRead(fileName);
        await SendFileAsync(file);
    }

    // TODO 
    // One important point for our HTTP/3 implementation: we should eventually stream large files through Http3Response.BodyStream
    // rather than copy the entire file into Http3Response.Body. That will matter for your video handler.    

    public Task SendResourceAsync(string resourceName, string mimeType)
    {
        var resource = Resources.Get(resourceName);
        return resource != null
            ? SendAsync(resource, resource.Length, mimeType, Server.CreationTime)
            : Send404Async();
    }

    public Task<string?> GetRequestText()
        => Task.FromResult(
            request.Body.Length > 0
                ? Encoding.UTF8.GetString(request.Body.ToArray())
                : null);

    public Task<T?> DeserializeAsync<T>()
        => request.Body.Length > 0
            ? Task.FromResult(JsonSerializer.Deserialize<T>(request.Body.ToArray(), Json.Defaults))
            : Task.FromResult(default(T));
    
    public Task SendJsonAsync<T>(T t) => SendJsonAsync(t!, typeof(T));

    public Task SendJsonAsync(object obj, Type objType)
    {
        AddResponseHeader("Content-Type", MimeTypes.ApplicationJson);
        response.BodyStream = SerializeJsonAsync(obj, objType);
        return Task.CompletedTask;
    }

    public async Task Send404Async()
    {
        const string body = "I can't find what you're looking for...";
        var bytes = Encoding.UTF8.GetBytes(body);

        response.StatusCode = 404;
        AddResponseHeader("Content-Length", $"{bytes.Length}");
        AddResponseHeader("Content-Type", MimeTypes.TextPlain);

        await response.Body.WriteAsync(bytes);
    }

    public Task SendResponseHeadersAsync()
    {
        response.HeadersOnly = true;
        return Task.CompletedTask;
    }

    static async IAsyncEnumerable<ReadOnlyMemory<byte>> SerializeJsonAsync(object obj, Type objType)
    {
        var pipe = new Pipe();
        var writing = WriteJsonAsync();

        while (true)
        {
            var result = await pipe.Reader.ReadAsync();
            var buffer = result.Buffer;

            foreach (var segment in buffer)
                yield return segment.ToArray();

            pipe.Reader.AdvanceTo(buffer.End);

            if (result.IsCompleted)
                break;
        }

        await writing;
        await pipe.Reader.CompleteAsync();

        async Task WriteJsonAsync()
        {
            try
            {
                await JsonSerializer.SerializeAsync(pipe.Writer.AsStream(), obj, objType, Json.Defaults);
                await pipe.Writer.CompleteAsync();
            }
            catch (Exception ex)
            {
                await pipe.Writer.CompleteAsync(ex);
                throw;
            }
        }
    }
    
    void IRoutingRequest.SetRequestPath(string path)
    {
        requestPath = path;
        subPath = null;
    }

    static IEnumerable<KeyValuePair<string, string>> MakeQuery(string query)
         => query
             .Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
             .Select(MakeQueryParam);

    static KeyValuePair<string, string> MakeQueryParam(string line)
        => new(line.SubstringUntil('='), Uri.UnescapeDataString(line.SubstringAfter('=').Trim()));

    string? requestPath;
    string? subPath;
}

// TODO
/*
I'd also make the response header dictionary case-insensitive in Http3Response:

public Dictionary<string, string> Headers { get; }
    = new(StringComparer.OrdinalIgnoreCase);

*/