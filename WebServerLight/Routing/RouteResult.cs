namespace WebServerLight.Routing;

public enum RouteResult
{
    /// <summary>
    /// This route was didn't match, probe next route
    /// </summary>
    Next,
    /// <summary>
    /// This route was successfully processed, keep connection alive
    /// </summary>
    Keepalive,
    /// <summary>
    /// This route was successfully processed, close connection
    /// </summary>
    Close,
    /// <summary>
    /// This route was processed in a web socket initialization, now upgrading to web socket
    /// </summary>
    Detach
}