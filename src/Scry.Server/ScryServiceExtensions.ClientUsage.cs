namespace Scry;

public static partial class ScryServiceExtensions
{
    // begin-snippet: mapClientUsage
    /// <summary>
    /// Maps a <c>GET</c> at <paramref name="pattern"/> that answers with everything the usage store
    /// holds, as the file <see cref="ScryClientUsage.Load"/> reads: what client versions have sent a
    /// running server, for a test to check a changed model against. Where
    /// <see cref="ScryOptions.ClientUsage"/> is off it maps nothing.
    /// </summary>
    /// <remarks>
    /// The file describes the model, and nothing here asks who is calling. So authorization goes on what
    /// this returns. What this server has recorded is written to the store first. What another node has
    /// is there from the last time it wrote.
    /// </remarks>
    public static IEndpointConventionBuilder MapScryClientUsage(this IEndpointRouteBuilder endpoints, [Syntax("Route")] string pattern)
        // end-snippet
    {
        if (endpoints.ServiceProvider.GetRequiredService<ScryOptions>().ClientUsage is null)
        {
            return new NoEndpoints();
        }

        return endpoints.MapGet(pattern, HandleClientUsage);
    }

    static async Task HandleClientUsage(HttpContext context)
    {
        var services = context.RequestServices;
        var cancel = context.RequestAborted;

        // Not the reader's to cut short: a write given up halfway is one nobody knows the end of.
        await services.GetRequiredService<UsageRecorder>().Write(Cancel.None);

        var usage = await services.GetRequiredService<IScryUsageStore>().Read(cancel);
        var file = UsageFile.Write(new([.. usage.Clients.Where(_ => _.WasSeen)]));

        var response = context.Response;
        response.ContentType = "application/json";
        response.ContentLength = file.Length;
        response.Headers.CacheControl = "no-store";
        await response.Body.WriteAsync(file, cancel);
    }
}
