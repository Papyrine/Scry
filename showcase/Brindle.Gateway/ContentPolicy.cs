namespace Brindle.Gateway;

/// <summary>
/// What a browser is told it may load and run on a page the gateway served. The app is written to
/// fit it, and the browser tests fail on anything it refuses.
/// </summary>
public static class ContentPolicy
{
    // begin-snippet: brindleContentPolicy
    public static string Value { get; } = string.Join(
        "; ",
        // Anything not named below comes from this origin or not at all.
        "default-src 'self'",
        // The app's own files, and the WebAssembly they compile. No inline script, and no eval.
        "script-src 'self' 'wasm-unsafe-eval'",
        // One stylesheet. A style attribute or a style element is refused, so the app has neither.
        "style-src 'self'",
        // A picture the app was sent as bytes is drawn from a data address. An image runs nothing.
        "img-src 'self' data:",
        // The API is this origin, and the app talks to nothing else.
        "connect-src 'self'",
        "object-src 'none'",
        "base-uri 'self'",
        "form-action 'self'",
        // Not to be shown inside anybody else's page.
        "frame-ancestors 'none'");
    // end-snippet

    /// <summary>
    /// Sets the policy, and two headers that go with it, on everything the gateway answers itself.
    /// What it passes on, from the API and from the audit host, is that host's own and is left as it
    /// came: the record's explorer is served under a policy of its own, and a second one laid over
    /// it would refuse what the first allows.
    /// </summary>
    public static void UseContentPolicy(this WebApplication app) =>
        app.Use((context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments(Routing.ApiPrefix) &&
                !context.Request.Path.StartsWithSegments(Routing.AuditPrefix))
            {
                var headers = context.Response.Headers;
                headers.ContentSecurityPolicy = Value;

                // A file is what its extension says it is, and never what its bytes look like.
                headers.XContentTypeOptions = "nosniff";

                // A claim's address has its id in it. No other site is told where a link came from.
                headers["Referrer-Policy"] = "same-origin";
            }

            return next(context);
        });
}
