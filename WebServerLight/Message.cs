using System.Buffers;
using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CsTools;
using CsTools.Extensions;
using WebServerLight.Sessions;
using WebServerLight.Streams;

using static CsTools.Functional.Memoization;

namespace WebServerLight;

class Message(Server server, Method method, string url, ImmutableDictionary<string, string> requestHeaders, Stream networkStream,
                Memory<byte> payloadBegin, bool isSecured)
    : IRequest, IRoutingRequest
{
    public Method Method { get => method; }
    
    public bool IsSecured { get => isSecured; }

    public string Url
    {
        get
        {
            _Url ??= Uri.UnescapeDataString(url.SubstringUntil('?'));
            return _Url;
        }
    }
    string? _Url;

    public string? SubPath
    {
        get
        {
            if (field == null && requestPath != null)
                field = Url[requestPath.Length..].Trim1('/');
            return field;
        }
    }

    public string? Host { get => field ??= requestHeaders.GetValue("host"); }

    public Stream? Payload { get => field ??= GetPayload(); }

    public ImmutableDictionary<string, string> RequestHeaders { get => requestHeaders; }

    public ImmutableDictionary<string, string> QueryParts { get => GetQueryParts(); }

    public bool UseRange { get; set; }

    public bool HostIncluded(IEnumerable<string> hosts) => hosts.Any(n => n == Host);

    public void AddResponseHeader(string key, string value)
    {
        ResponseHeaders.Remove(key);
        ResponseHeaders.Add(key, value);
    }

    public Server Server { get => server; }

    public Dictionary<string, string> ResponseHeaders { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<Message?> Read(Server server, Stream networkStream, bool isSecured, CancellationToken cancellation)
    {
        var buffer = new byte[8192];
        int bytesRead = 0;
        int totalBytes = 0;
        var headerBuffer = new MemoryStream(4096);
        while ((bytesRead = await networkStream.ReadAsync(buffer, cancellation)) > 0)
        {
            headerBuffer.Write(buffer, 0, bytesRead);
            totalBytes += bytesRead;

            // Convert buffer to string & check for header termination
            string headerText = Encoding.UTF8.GetString(headerBuffer.ToArray());

            int headerEndIndex = headerText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEndIndex < 0)
                headerEndIndex = headerText.IndexOf("\n\n", StringComparison.Ordinal);
            if (headerEndIndex >= 0)
            {
                var headerPart = headerText[..headerEndIndex];
                headerEndIndex += headerText[headerEndIndex] == '\r' ? 4 : 2; // Adjust index for "\r\n\r\n" or "\n\n"
                var parts = headerPart.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                var method = parts[0].SubstringUntil(' ') switch
                {
                    "GET" => Method.Get,
                    "POST" => Method.Post,
                    "PUT" => Method.Put,
                    "DELETE" => Method.Delete,
                    "OPTIONS" => Method.Options,
                    var m => throw new Exception($"HTTP method {m} not supported")
                };
                var url = parts[0].StringBetween(" ", " ");
                var requestHeaders = parts.Skip(1).Select(MakeHeader).ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);

                return new Message(server, method, url, requestHeaders, networkStream, new Memory<byte>(buffer, headerEndIndex, totalBytes - headerEndIndex), isSecured);
            }
        }
        return null;
    }

    public async Task SendAsync(Stream stream, long length, string contentType, DateTime? lastModified = null)
    {
        if (UseRange && stream.CanSeek && RequestHeaders.GetValue("range") != null)
            await SendRange(stream, contentType, length);
        else
        {
            if (lastModified.HasValue && Check304(lastModified.Value))
            {
                await Send304Async();
                return;
            }

            var lastModifiedStr = lastModified.HasValue ? lastModified.Value.ToUniversalTime().ToString("r") : null;
            if (!string.IsNullOrEmpty(lastModifiedStr))
                AddResponseHeader("Last-Modified", lastModifiedStr);
            AddResponseHeader("Content-Length", $"{length}");
            AddResponseHeader("Content-Type", contentType);

            InitResponseHeaders(true);
            await networkStream.WriteAsync(
                Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\n{string.Join("\r\n", ResponseHeaders.Select(n => $"{n.Key}: {n.Value}"))}\r\n\r\n"));
            await stream.CopyToAsync(networkStream);
            await stream.FlushAsync();
        }
    }

    public async Task SendTextAsync(string body)
    {
        AddResponseHeader("Content-Length", $"{body.Length}");
        AddResponseHeader("Content-Type", MimeTypes.TextPlain);
        await Send(body, 200, "OK");
    } 

    public async Task SendFileAsync(string fileName)
    {
        using var file = File.OpenRead(fileName);
        if (file != null)
            await SendFileAsync(file);
        else
            await Send404Async();
    }

    public Task SendFileAsync(FileStream file)
        => SendAsync(file, file.Length, MimeType.Get(file.Name.GetFileExtension() ?? ".txt") ?? MimeTypes.ApplicationOctetStream, new FileInfo(file.Name).LastWriteTime);

    public async Task SendAsync(byte[] payload, string contentType, DateTime? lastModified = null)
    {
        var memStm = new MemoryStream(payload, 0, payload.Length, false, true);
        await SendAsync(memStm, payload.Length, contentType, lastModified);
    }

    public Task SendResourceAsync(string resourceName, string mimeType)
    {
        var res = Resources.Get(resourceName);
        return res != null
            ? SendAsync(res, res.Length, mimeType, Server.CreationTime)
            : Send404Async();
    }

    public Task Send304Async() => SendResponseHeadersAsync(304, "Not Modified");

    public async Task Send404Async()
    {
        var body = "I can't find what you're looking for...";
        AddResponseHeader("Content-Length", $"{body.Length}");
        AddResponseHeader("Content-Type", MimeTypes.TextPlain);
        await Send(body, 404, "Not Found");
    }

    public async Task<T?> DeserializeAsync<T>()
        => Payload != null
            ? await JsonSerializer.DeserializeAsync<T>(Payload, Json.Defaults)
            : default;

    public Task<string?> GetRequestText()
    {
        return Payload != null
            ? GetText(Payload)
            : Task.FromResult((string?)null);

        static async Task<string?> GetText(Stream payload)
        {
            var buffer = new byte[payload.Length];
            await payload.ReadExactlyAsync(buffer);
            return Encoding.UTF8.GetString(buffer);
        }
    }

    public async ValueTask<bool> Send(string body, int statusCode, string status)
    {
        InitResponseHeaders(true);
        await networkStream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {statusCode} {status}\r\n{string.Join("\r\n", ResponseHeaders.Select(n => $"{n.Key}: {n.Value}"))}\r\n\r\n{body}"));
        return true;
    }

    public async Task SendJsonAsync<T>(T t)
    {
        //AddResponseHeader("Set-Cookie", "sessionId=abc123; Expires=Wed, 21 Oct 2025 07:28:00 GMT; Secure; HttpOnly");
        //AddResponseHeader("Set-Cookie", "sessionId=abc123; Expires=Wed, 21 Oct 2025 07:28:00 GMT");
        AddResponseHeader("Content-Type", MimeTypes.ApplicationJson);
        AddResponseHeader("Transfer-Encoding", "chunked");
        InitResponseHeaders(true);
        await networkStream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\n{string.Join("\r\n", ResponseHeaders.Select(n => $"{n.Key}: {n.Value}"))}\r\n\r\n"));

        var pipe = new Pipe(pipeOptions);
        var writing = WriteJsonToPipeAsync(pipe.Writer, t);
        var reading = ReadChunksFromPipeAndSendAsync(pipe.Reader, networkStream);
        await Task.WhenAll(writing, reading);
    }

    public async Task SendJsonAsync(object obj, Type objType)
    {
        AddResponseHeader("Content-Type", MimeTypes.ApplicationJson);
        AddResponseHeader("Transfer-Encoding", "chunked");
        InitResponseHeaders(true);
        await networkStream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\n{string.Join("\r\n", ResponseHeaders.Select(n => $"{n.Key}: {n.Value}"))}\r\n\r\n"));

        var pipe = new Pipe(pipeOptions);
        var writing = WriteJsonToPipeAsync(pipe.Writer, obj, objType);
        var reading = ReadChunksFromPipeAndSendAsync(pipe.Reader, networkStream);
        await Task.WhenAll(writing, reading);
    }

    public void SetRequestPath(string path) => requestPath = path;

    public Task SendResponseHeadersAsync() => SendResponseHeadersAsync(204, "No Content");
    public async Task SendResponseHeadersAsync(int code, string status)
    {
        InitResponseHeaders(false);
        await networkStream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {status}\r\n{string.Join("\r\n", ResponseHeaders.Select(n => $"{n.Key}: {n.Value}"))}\r\n\r\n"));
    }

    public async Task UpgradeWebSocket()
    {
        var secKey = RequestHeaders.GetValue("sec-websocket-key");
        var userAgent = RequestHeaders.GetValue("User-Agent");
        var extensions = RequestHeaders.GetValue("sec-websocket-extensions")?.Split([';']) ?? [];
        var supportedExtensions = new Extensions(
            extensions.Contains("permessage-deflate")
                && userAgent?.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) != true
                && userAgent?.Contains("iPhone", StringComparison.OrdinalIgnoreCase) != true
                && userAgent?.Contains("iPad", StringComparison.OrdinalIgnoreCase) != true, extensions.Contains("watchdog"));
        var extensionsHeader = supportedExtensions.PerMessageDeflate || supportedExtensions.WatchDog
            ? $"\r\nSec-WebSocket-Extensions: {string.Join("; ", GetExtensions(supportedExtensions))}"
            : "";
        secKey += webSocketKeyConcat;
        var hashKey = SHA1.Create().ComputeHash(Encoding.UTF8.GetBytes(secKey));
        var base64Key = Convert.ToBase64String(hashKey);

        AddResponseHeader("Connection", "Upgrade");
        AddResponseHeader("Upgrade", "websocket");
        AddResponseHeader("Sec-WebSocket-Accept", base64Key + extensionsHeader);
        await SendResponseHeadersAsync(101, "Switching Protocols");
        server.Configuration.onWebSocket?.Invoke(new WebSocketSession(Url, networkStream, supportedExtensions));

        static IEnumerable<string> GetExtensions(Extensions extensions)
        {
            if (extensions.PerMessageDeflate)
            {
                yield return "permessage-deflate";
                yield return "client_no_context_takeover";
            }
            if (extensions.WatchDog)
                yield return "watchdog";
        }
    }

    PayloadStream? GetPayload()
    {
        var length = RequestHeaders.GetValue("Content-Length")?.ParseLong();
        return length.HasValue
            ? new PayloadStream(payloadBegin, networkStream, length.Value)
            : null;
    }

    async Task SendRange(Stream stream, string contentType, long length)
    {
        var range = RequestHeaders.GetValue("range")?.SubstringAfter("bytes=");
        var parts = range?.Split('-');
        var start = parts != null
                        ? parts[0].ParseLong() ?? 0
                        : 0;
        var end = parts != null
                        ? parts.Length > 1
                            ? parts[1].ParseLong() ?? length - 1
                            : 0
                        : length - start - 1;
        var requestLength = end - start + 1;

        AddResponseHeader("Accept-Ranges", "bytes");
        AddResponseHeader("Content-Length", $"{requestLength}");
        AddResponseHeader("Content-Type", contentType);
        AddResponseHeader("Content-Range", $"bytes {start}-{end}/{length}");
        InitResponseHeaders(true);
        await networkStream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 206 Partial Content\r\n{string.Join("\r\n", ResponseHeaders.Select(n => $"{n.Key}: {n.Value}"))}\r\n\r\n"));

        var bytes = new byte[40000];
        stream.Seek(start, SeekOrigin.Begin);
        long completeRead = 0;
        while (true)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(0, (int)Math.Min(bytes.Length, requestLength - completeRead)));
            if (read == 0)
                break;
            completeRead += read;
            await networkStream.WriteAsync(bytes.AsMemory(0, read));
            if (completeRead == requestLength)
                break;
        }
    }

    void InitResponseHeaders(bool payload)
    {
        if (!ResponseHeaders.ContainsKey("Transfer-Encoding") && !ResponseHeaders.ContainsKey("Content-Length") && payload)
            AddResponseHeader("Connection", "close");
        AddResponseHeader("Date", DateTime.Now.ToUniversalTime().ToString("R"));
        AddResponseHeader("Server", server.Configuration.ServerName);

        // if (server.Configuration.XFrameOptions != XFrameOptions.NotSet)
        //     headers["X-Frame-Options"] = server.Configuration.XFrameOptions.ToString();
        // if (server.Configuration.HstsDurationInSeconds > 0)
        //     headers["Strict-Transport-Security"] = $"max-age={server.Configuration.HstsDurationInSeconds}";

        if (server.Configuration.AllowedOrigins.Count > 0)
        {
            var origin = requestHeaders.GetValue("origin");
            if (!string.IsNullOrEmpty(origin) && string.Compare(origin, Host, true) != 0)
            {
                var originToAllow = server.Configuration.AllowedOrigins.FirstOrDefault(n => string.Compare(n, origin, true) == 0);
                if (originToAllow != null)
                    AddResponseHeader("Access-Control-Allow-Origin", originToAllow);
            }
        }
    }

    bool Check304(DateTime lastWriteTime)
    {
        var isModifiedSince = RequestHeaders.GetValue("if-modified-since");
        if (isModifiedSince != null)
        {
            var pos = isModifiedSince.IndexOf(';');
            if (pos != -1)
                isModifiedSince = isModifiedSince.Substring(0, pos);
            var ifModifiedSince = Convert.ToDateTime(isModifiedSince);
            var fileTime = lastWriteTime.AddTicks(-(lastWriteTime.Ticks % TimeSpan.FromSeconds(1).Ticks));
            var diff = fileTime - ifModifiedSince;
            return diff <= TimeSpan.FromMilliseconds(0);
        }
        else
            return false;
    }

    async Task WriteJsonToPipeAsync<T>(PipeWriter writer, T t)
    {
        await JsonSerializer.SerializeAsync(writer.AsStream(), t, Json.Defaults);
        await writer.CompleteAsync();
    }

    async Task WriteJsonToPipeAsync(PipeWriter writer, object obj, Type type)
    {
        await JsonSerializer.SerializeAsync(writer.AsStream(), obj, type, Json.Defaults);
        await writer.CompleteAsync();
    }

    static async Task ReadChunksFromPipeAndSendAsync(PipeReader reader, Stream stream)
    {
        while (true)
        {
            ReadResult result = await reader.ReadAsync();
            ReadOnlySequence<byte> buffer = result.Buffer;
            foreach (var segment in buffer)
                await WriteChunkAsync(stream, segment);

            reader.AdvanceTo(buffer.End);

            if (result.IsCompleted)
                break;
        }

        await reader.CompleteAsync();

        // Final chunk
        await stream.WriteAsync(EndChunk);

        static async Task WriteChunkAsync(Stream stream, ReadOnlyMemory<byte> data)
        {
            var sizeLine = Encoding.ASCII.GetBytes($"{data.Length:X}\r\n");
            await stream.WriteAsync(sizeLine);
            await stream.WriteAsync(data);
            await stream.WriteAsync(CrLf);
        }
    }

    Func<ImmutableDictionary<string, string>> GetQueryParts { get; } = Memoize(() => MakeQuery(url.SubstringAfter('?')).ToImmutableDictionary(StringComparer.OrdinalIgnoreCase));

    static KeyValuePair<string, string> MakeHeader(string headerLine)
        => new(
            headerLine.SubstringUntil(':'),
            headerLine.SubstringAfter(':').Trim()
        );

    static IEnumerable<KeyValuePair<string, string>> MakeQuery(string query)
        => query
            .Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(MakeQueryParam);

    static KeyValuePair<string, string> MakeQueryParam(string line)
        => new(
            line.SubstringUntil('='),
            Uri.UnescapeDataString(line.SubstringAfter('=').Trim())
        );

    static readonly PipeOptions pipeOptions = new(
        pauseWriterThreshold: 1024 * 1024,
        resumeWriterThreshold: 512 * 1024,
        minimumSegmentSize: 16 * 1024,
        useSynchronizationContext: false);

    static readonly byte[] EndChunk = "0\r\n\r\n"u8.ToArray();
    static readonly byte[] CrLf = "\r\n"u8.ToArray();

    string? requestPath;

    const string webSocketKeyConcat = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
}

static class StringExtensions
{
    public static string Trim1(this string txt, char trimSymbol)
        => (txt.StartsWith(trimSymbol)
            ? txt[1..]
            : txt)
                .TrimEnd(trimSymbol);
}
