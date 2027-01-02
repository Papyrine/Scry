namespace Brindle.Api;

/// <summary>
/// The API's startup, apart from <c>Program.cs</c> so that the tests host the same application in
/// their own process, over a test server, with nothing about it restated.
/// </summary>
public static class ApiHost
{
    /// <summary>Where Scry's endpoints are mapped. Every client is pointed at this.</summary>
    public const string QueryRoute = "/api/query";

    /// <summary>Where the hub is. Under /api, so the gateway forwards it with everything else.</summary>
    public const string HubRoute = "/api/query-hub";

    /// <summary>Where an agent connects, over MCP.</summary>
    public const string McpRoute = "/api/mcp";

    /// <summary>Where what each release's clients have sent can be fetched.</summary>
    public const string UsageRoute = "/api/client-usage";

    /// <summary>Where the query explorer is, on a host that serves it.</summary>
    public const string ExplorerRoute = "/api/explorer";

    // begin-snippet: brindleApiHost
    public static void Configure(WebApplicationBuilder builder)
    {
        builder.AddBrindle();

        // Sends the commands the worker handles, and hears how each ended.
        builder.AddBrindleMessaging(MessagingRole.Api);
        builder.AddBrindleHealth();
        builder.AddBrindleTelemetry("brindle-api");
        builder.Services.AddProblemDetails();

        // Answers are sent compressed to a client that says it can read them so.
        builder.AddBrindleCompression();

        // The same queries over one socket, for a page that holds several open at once.
        builder.Services.AddBrindleHub();

        // And once more for an agent, as tools.
        builder.Services.AddScryMcp();
    }

    public static void Map(WebApplication app)
    {
        app.UseNodeName();
        app.UseResponseCompression();
        app.UseHandOver(ExplorerRoute);
        app.UseAuthentication();
        app.UseAuthorization();

        // Holds a command for as long as its sender asked, where this host does that: see the Lens.
        app.UseDelayedCommands(QueryRoute);

        app.MapBrindleHealth();
        app.MapBrindleSession();

        // Nobody reads anything without signing in. The row policies would answer an anonymous caller
        // with no rows anyway; this answers them 401, which a client can act on.
        app.MapScry(QueryRoute).RequireAuthorization();

        // And the same again over a hub, held to the same sign-in. A browser attaches the cookie to
        // the socket's handshake as it does to a request, and the cookie is SameSite=Strict, so a
        // page on another site cannot open one in a visitor's name.
        app.MapScryHub(HubRoute).RequireAuthorization();

        // begin-snippet: brindleMapAgents
        // An agent's door: the same sign-in, by the key it was issued, and the same policies, masks
        // and record as the person it asks for.
        app.MapScryMcp(McpRoute).RequireAuthorization();

        // Somewhere to write a query and see what it is sent as and what comes back. For staff, on
        // a developer's machine or where the host is told to serve it. What it asks goes through
        // the endpoint above as anybody's does.
        app.MapScryExplorer(
            _ =>
            {
                _.Route = ExplorerRoute;
                _.QueryEndpoint = QueryRoute;
                _.EnableGuard = ExplorerOffered;
                _.EnableSqlPreview = ExplorerOffered;
            });
        // end-snippet

        // begin-snippet: brindleUsageRoute
        // What each release's clients have sent, as a file to check a changed model against. It
        // describes the whole contract, so it is for whoever runs the desk.
        app.MapScryClientUsage(UsageRoute).RequireAuthorization(_ => _.RequireAssertion(OpsAdmin));
        // end-snippet

        // What a query would run, for the Lens. A demonstration's endpoint, mapped only where
        // the host's configuration asks for it.
        app.MapBrindleLens();
    }
    // end-snippet

    static bool OpsAdmin(AuthorizationHandlerContext context) =>
        context.Resource is HttpContext request &&
        request.RequestServices.GetRequiredService<CurrentCaller>().Value.Is(StaffRole.OpsAdmin);

    static bool ExplorerOffered(HttpContext context)
    {
        var services = context.RequestServices;
        return services.GetRequiredService<CurrentCaller>().Value.IsStaff &&
               (services.GetRequiredService<IHostEnvironment>().IsDevelopment() ||
                services.GetRequiredService<IConfiguration>().GetValue<bool>("Brindle:Explorer"));
    }
}
