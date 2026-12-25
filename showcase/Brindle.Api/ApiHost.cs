using Brindle.Server;
using Scry;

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

    // begin-snippet: brindleApiHost
    public static void Configure(WebApplicationBuilder builder)
    {
        builder.AddBrindle();

        // Sends the commands the worker handles, and hears how each ended.
        builder.AddBrindleMessaging(MessagingRole.Api);
        builder.AddBrindleHealth();
        builder.Services.AddProblemDetails();

        // The same queries over one socket, for a page that holds several open at once.
        builder.Services.AddBrindleHub();
    }

    public static void Map(WebApplication app)
    {
        app.UseNodeName();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapBrindleHealth();
        app.MapBrindleSession();

        // Nobody reads anything without signing in. The row policies would answer an anonymous caller
        // with no rows anyway; this answers them 401, which a client can act on.
        app.MapScry(QueryRoute).RequireAuthorization();

        // And the same again over a hub, held to the same sign-in. A browser attaches the cookie to
        // the socket's handshake as it does to a request, and the cookie is SameSite=Strict, so a
        // page on another site cannot open one in a visitor's name.
        app.MapScryHub(HubRoute).RequireAuthorization();

        // What a query would run, for the Lens. A demonstration's endpoint, mapped only where
        // the host's configuration asks for it.
        app.MapBrindleLens();
    }
    // end-snippet
}
