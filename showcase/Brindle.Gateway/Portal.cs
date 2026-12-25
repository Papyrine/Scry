using Microsoft.Extensions.FileProviders;

namespace Brindle.Gateway;

/// <summary>
/// The customer portal: a folder of static files, served under <c>/portal</c> beside the staff app
/// and the API, so that it too is this origin and its sign-in cookie is the same one.
/// </summary>
/// <remarks>
/// <c>Gateway:Portal</c> names the folder, which is what <c>npm run build</c> writes in
/// <c>brindle-portal</c>. Where nothing names one, or it has not been built, the gateway serves no
/// portal and says so once in its log: the rest of Brindle needs no Node to run.
/// </remarks>
public static class Portal
{
    /// <summary>The path the portal is served under, which its build is told as its base.</summary>
    public const string Prefix = "/portal";

    // begin-snippet: brindleGatewayPortal
    public static void UsePortal(this WebApplication app)
    {
        if (Folder(app) is not { } folder)
        {
            return;
        }

        var files = new PhysicalFileProvider(folder);
        app.UseStaticFiles(
            new StaticFileOptions
            {
                FileProvider = files,
                RequestPath = Prefix,
                OnPrepareResponse = context =>
                {
                    // A built file has a hash of its contents in its name, so it never changes.
                    if (context.Context.Request.Path.StartsWithSegments(Prefix + "/assets"))
                    {
                        context.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                    }
                }
            });

        // The page itself, asked for every time since it is what names the files above. Written as
        // middleware and not as an endpoint: routing takes /portal and /portal/ for one address, and
        // the page's own links are relative to the second.
        var index = files.GetFileInfo("index.html");
        app.Use(
            (context, next) =>
            {
                if (!HttpMethods.IsGet(context.Request.Method))
                {
                    return next(context);
                }

                switch (context.Request.Path.Value)
                {
                    case Prefix:
                        context.Response.Redirect(Prefix + "/");
                        return Task.CompletedTask;
                    case Prefix + "/":
                        context.Response.ContentType = "text/html; charset=utf-8";
                        context.Response.Headers.CacheControl = "no-cache";
                        return context.Response.SendFileAsync(index);
                    default:
                        return next(context);
                }
            });
    }
    // end-snippet

    static string? Folder(WebApplication app)
    {
        if (app.Configuration["Gateway:Portal"] is not {Length: > 0} named)
        {
            return null;
        }

        var folder = Path.GetFullPath(named, app.Environment.ContentRootPath);
        if (File.Exists(Path.Combine(folder, "index.html")))
        {
            return folder;
        }

        app.Logger.LogWarning("No customer portal is served: {Folder} has no index.html. Build it with npm run build in brindle-portal", folder);
        return null;
    }
}
