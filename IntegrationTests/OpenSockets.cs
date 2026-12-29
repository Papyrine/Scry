/// <summary>
/// The sockets a test's hub has open, so that a test can cut them as a failed network or a server that
/// died does: with nothing said by either end.
/// </summary>
sealed class OpenSockets
{
    ConcurrentDictionary<string, HttpContext> open = new();

    // Every request for as long as it lasts, which for a hub reached with no negotiation is its socket.
    public async Task Hold(HttpContext context, RequestDelegate next)
    {
        open[context.TraceIdentifier] = context;
        try
        {
            await next(context);
        }
        finally
        {
            open.TryRemove(context.TraceIdentifier, out var _);
        }
    }

    public void Cut()
    {
        foreach (var context in open.Values)
        {
            context.Abort();
        }
    }

    /// <summary>A connection to a hub over a socket and nothing else, which connects again by itself.</summary>
    public static HubConnection Connect(WebApplication app) =>
        new HubConnectionBuilder()
            .WithUrl(
                $"{app.Urls.Single()}/hub",
                options =>
                {
                    options.Transports = HttpTransportType.WebSockets;
                    options.SkipNegotiation = true;
                })
            .WithAutomaticReconnect()
            .Build();
}
