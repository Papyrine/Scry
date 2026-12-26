using System.Net;
using System.Net.Http.Json;
using Scry;

namespace Brindle.Client;

/// <summary>What a server said a query would run, or why it has nothing to say.</summary>
public sealed record Explained(string? Sql, string? Refused);

/// <summary>
/// Asks the server what SQL a query would run for whoever is signed in. A demonstration's call, to
/// an endpoint a production server does not have: the answer names tables and shows every policy.
/// </summary>
public sealed class LensClient(HttpClient http)
{
    public async Task<Explained> Explain(QueryRequest request, Cancel cancel = default)
    {
        using var response = await http.PostAsync(
            Routes.Explain,
            JsonContent.Create(request, options: ScryJson.Options),
            cancel);

        return response.StatusCode switch
        {
            HttpStatusCode.NotFound => new(null, "This server does not say what it runs. A production server has no such endpoint."),
            HttpStatusCode.Forbidden => new(null, "The server refuses this query from this caller, so there is nothing it would run."),
            HttpStatusCode.Unauthorized => new(null, "Nobody is signed in."),
            _ => await response.Content.ReadFromJsonAsync<Explained>(cancel) ?? new(null, "The server sent nothing back.")
        };
    }
}
