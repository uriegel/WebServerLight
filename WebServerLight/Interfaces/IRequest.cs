using System.Collections.Immutable;

namespace WebServerLight;

public interface IRequest
{
    bool IsSecured { get; }
    string Url { get; }
    public string? Host { get; }
    public Method Method { get; }

    string? SubPath { get; }

    bool UseRange { get; set; }

    Stream? Payload { get; }

    ImmutableDictionary<string, string> RequestHeaders { get; }
    ImmutableDictionary<string, string> QueryParts { get; }

    bool HostIncluded(IEnumerable<string> hosts);

    void AddResponseHeader(string key, string value);
    Task SendAsync(Stream payload, long contentLength, string contentType, DateTime? lastModified = null);
    Task SendAsync(byte[] payload, string contentType, DateTime? lastModified = null);
    Task SendTextAsync(string body);
    Task SendFileAsync(string fileName);
    Task SendFileAsync(FileStream file);
    Task SendResourceAsync(string resourceName, string mimeType);
    Task SendResponseHeadersAsync();

    Task<T?> DeserializeAsync<T>();

    Task<string?> GetRequestText();

    Task SendJsonAsync<T>(T t);
    Task SendJsonAsync(object obj, Type objType);

    Task Send404Async();
}