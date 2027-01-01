using Microsoft.AspNetCore.StaticAssets;

namespace Brindle.Gateway;

/// <summary>
/// The staff app's page: what every address that is nothing else's is answered with, and with it the
/// scripts the app is about to import.
/// </summary>
public static class StaffApp
{
    // begin-snippet: brindlePreloads
    /// <summary>
    /// Answers every address left over with the app, which then shows the page the address is for.
    /// </summary>
    public static void MapStaffApp(this WebApplication app)
    {
        // Made at the first request, by when every endpoint has been mapped, and then kept: the files
        // are this build's for as long as the gateway runs.
        var preloads = new Lazy<string>(() => Preloads(app));

        app.MapFallbackToFile(
            "index.html",
            new StaticFileOptions
            {
                OnPrepareResponse = _ =>
                {
                    var headers = _.Context.Response.Headers;
                    headers.Link = preloads.Value;

                    // Asked about every time, since the header names this build's files: a page kept
                    // from the last one would fetch files the app no longer imports.
                    headers.CacheControl = "no-cache";
                }
            });
    }

    /// <summary>
    /// The scripts of the runtime that every start imports, as a <c>Link</c> header. Each is otherwise
    /// asked for only once the one before it has arrived and run.
    /// </summary>
    static string Preloads(IEndpointRouteBuilder app)
    {
        // The build says which they are, in what it wrote about each file: the SDK marks the first,
        // and BlazorBoot the rest.
        var links = app.DataSources
            .SelectMany(_ => _.Endpoints)
            .Select(_ => _.Metadata.GetMetadata<StaticAssetDescriptor>())
            .OfType<StaticAssetDescriptor>()
            // A file has an endpoint for each form it is compressed in.
            .DistinctBy(_ => _.Route)
            .Select(_ => (_.Route, Properties: _.Properties.ToDictionary(property => property.Name, property => property.Value)))
            .Where(_ => _.Properties.GetValueOrDefault("PreloadGroup") == "webassembly")
            .OrderBy(_ => int.Parse(_.Properties["PreloadOrder"]))
            // As modules, which every one of them is imported as. The build writes them down as plain
            // scripts, and Firefox keeps the two apart: it fetches one of those, does not give it to
            // the import, and asks for the file again.
            .Select(_ => $"</{_.Route}>; rel=modulepreload");
        return string.Join(", ", links);
    }
    // end-snippet
}
