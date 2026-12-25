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

    // begin-snippet: brindleApiHost
    public static void Configure(WebApplicationBuilder builder)
    {
        builder.AddBrindle();

        // Sends the commands the worker handles, and hears how each ended.
        builder.AddBrindleMessaging(MessagingRole.Api);
        builder.AddBrindleHealth();
        builder.Services.AddProblemDetails();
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

        // What a query would run, for the Lens. A demonstration's endpoint, mapped only where
        // the host's configuration asks for it.
        app.MapBrindleLens();
    }
    // end-snippet
}
