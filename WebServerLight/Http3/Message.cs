using System.Collections.Immutable;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CsTools;
using CsTools.Extensions;
using Http3Core.Http;

namespace WebServerLight.Http3;

sealed class Message(Server server, Http3Request request, Http3Response response) : IRequest, IRoutingRequest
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
        => response.Headers[key.ToLowerInvariant()] = value;

    public async Task SendTextAsync(string body)
    {
        AddResponseHeader("content-type", MimeTypes.TextPlain);
        var bytes = Encoding.UTF8.GetBytes(body);
        AddResponseHeader("content-length", bytes.Length.ToString(CultureInfo.InvariantCulture));
        server.InitResponseHeaders(this);
        await response.Body.WriteAsync(bytes);
    }        
    // TODO
    // I've used the UTF-8 byte length rather than string.Length, because HTTP Content-Length describes bytes, not characters.

    public async Task SendAsync(Stream stream, long length, string contentType, DateTime? lastModified = null)
    {
        if (UseRange && stream.CanSeek
            && RequestHeaders.TryGetValue("range", out var range)
            && TryParseRange(range, length, out var start, out var end))
        {
            var rangeLength = end - start + 1;

            response.StatusCode = 206;
            AddResponseHeader("accept-ranges", "bytes");
            AddResponseHeader("content-length", $"{rangeLength}");
            AddResponseHeader("content-type", contentType);
            AddResponseHeader("content-range", $"bytes {start}-{end}/{length}");
            server.InitResponseHeaders(this);

            response.BodyStream = ReadStreamAsync(stream, start, rangeLength);
        }
        else
        {
            if (lastModified.HasValue && Check304(lastModified.Value, RequestHeaders.GetValue("if-modified-since")))
            {
                AddResponseHeader("Last-Modified",
                lastModified.Value.ToUniversalTime().ToString("r"));

                await stream.DisposeAsync();
                await Send304Async();
                return;
            }            
            if (lastModified.HasValue)
                AddResponseHeader("Last-Modified", lastModified.Value.ToUniversalTime().ToString("r"));

            AddResponseHeader("content-length", $"{length}");
            AddResponseHeader("content-type", contentType);
            server.InitResponseHeaders(this);
            response.BodyStream = ReadStreamAsync(stream, 0, length);

        }
    }

    public Task SendAsync(byte[] payload, string contentType, DateTime? lastModified = null)
        => SendAsync(new MemoryStream(payload, false), payload.Length, contentType, lastModified);
        
    public Task SendFileAsync(FileStream file)
        => SendAsync(file, file.Length, MimeType.Get(file.Name.GetFileExtension() ?? ".txt") ?? MimeTypes.ApplicationOctetStream, new FileInfo(file.Name).LastWriteTime);

    public Task SendFileAsync(string fileName)
    {
        var file = File.OpenRead(fileName);
        return SendFileAsync(file);
    }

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
        server.InitResponseHeaders(this);
        response.BodyStream = SerializeJsonAsync(obj, objType);
        return Task.CompletedTask;
    }

    public Task SendResponseHeadersAsync() => SendResponseHeadersAsync(204);
    public Task Send304Async() => SendResponseHeadersAsync(304);

    public async Task Send404Async()
    {
        const string body = "I can't find what you're looking for...";
        var bytes = Encoding.UTF8.GetBytes(body);

        response.StatusCode = 404;
        AddResponseHeader("content-length", $"{bytes.Length}");
        AddResponseHeader("content-type", MimeTypes.TextPlain);

        await response.Body.WriteAsync(bytes);
    }

    public Task SendResponseHeadersAsync(int code)
    {
        response.StatusCode = code;
        server.InitResponseHeaders(this);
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

    static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadStreamAsync(Stream stream, long start, long length,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        const int bufferSize = 64 * 1024;
        var buffer = new byte[bufferSize];

        try
        {
            stream.Seek(start, SeekOrigin.Begin);

            long remaining = length;

            while (remaining > 0)
            {
                var read = await stream.ReadAsync(
                    buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)),
                    cancellationToken);

                if (read == 0)
                    break;

                remaining -= read;
                yield return buffer.AsMemory(0, read).ToArray();
            }
        }
        finally
        {
            await stream.DisposeAsync();
        }
    }

    static bool Check304(DateTime lastWriteTime, string? ifModifiedSince)
    {
        if (ifModifiedSince is null)
            return false;

        var pos = ifModifiedSince.IndexOf(';');
        if (pos != -1)
            ifModifiedSince = ifModifiedSince[..pos];

        if (!DateTimeOffset.TryParse(ifModifiedSince, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
            return false;

        var fileTime = lastWriteTime.ToUniversalTime();
        fileTime = fileTime.AddTicks(-(fileTime.Ticks % TimeSpan.TicksPerSecond));

        return fileTime <= date.UtcDateTime;
    }
    
    static bool TryParseRange(string range, long length, out long start, out long end)
    {
        start = 0;
        end = 0;

        if (length <= 0 || !range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return false;

        var parts = range[6..].Split('-');

        if (parts.Length != 2)
            return false;

        if (string.IsNullOrEmpty(parts[0]))
        {
            if (!long.TryParse(parts[1], out var suffixLength) || suffixLength <= 0)
                return false;

            start = Math.Max(0, length - suffixLength);
            end = length - 1;
        }
        else
        {
            if (!long.TryParse(parts[0], out start) || start < 0 || start >= length)
                return false;

            if (string.IsNullOrEmpty(parts[1]))
                end = length - 1;
            else if (!long.TryParse(parts[1], out end) || end < start)
                return false;
            else
                end = Math.Min(end, length - 1);
        }

        return true;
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