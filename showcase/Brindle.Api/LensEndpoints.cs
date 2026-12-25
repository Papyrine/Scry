using System.Text.Json;
using Scry;

namespace Brindle.Api;

/// <summary>
/// What the Lens asks a server that is not a query: the SQL a query would run for whoever is asking.
/// </summary>
/// <remarks>
/// A demonstration's endpoint. SQL names real tables and columns and shows the shape of every row
/// policy and mask that narrowed the query, which is more than any answer says. It is mapped only
/// where <c>Brindle:Lens:Explain</c> is set, or in Development where it is not said either way, and
/// a server without it answers 404 like any address that is not there.
/// </remarks>
public static class LensEndpoints
{
    public const string ExplainRoute = "/api/lens/explain";

    // begin-snippet: brindleExplain
    public static void MapBrindleLens(this WebApplication app)
    {
        if (!app.Configuration.GetValue("Brindle:Lens:Explain", app.Environment.IsDevelopment()))
        {
            return;
        }

        app
            .MapPost(
                ExplainRoute,
                async (HttpContext http, ScryProcessor processor) =>
                {
                    QueryRequest? request;
                    try
                    {
                        request = await JsonSerializer.DeserializeAsync<QueryRequest>(http.Request.Body, ScryJson.Options, http.RequestAborted);
                    }
                    catch (JsonException)
                    {
                        request = null;
                    }

                    if (request is null)
                    {
                        return Results.BadRequest(new Explained(null, "That is not a query."));
                    }

                    try
                    {
                        // Validated, narrowed by this caller's row policies and masked as for an
                        // answer, then read back as SQL in place of being run.
                        return Results.Ok(new Explained(processor.ToQueryString(request, http.RequestServices), null));
                    }
                    catch (ScryValidationException refused)
                    {
                        return Results.Ok(new Explained(null, refused.Message));
                    }
                    catch (ScryPermissionException)
                    {
                        return Results.StatusCode(StatusCodes.Status403Forbidden);
                    }
                })
            .RequireAuthorization();
    }
    // end-snippet

    /// <param name="Sql">What the database would be sent.</param>
    /// <param name="Refused">Why there is none: a query that folds to one value, or one over rows held in memory.</param>
    public sealed record Explained(string? Sql, string? Refused);
}
