/// <summary>
/// A stand-in for signing in, so that the /mailbox page has callers with names to keep a command
/// mailbox under. <b>A demonstration, and not a pattern to copy</b>: a visitor is whoever they type,
/// with no password and no proof.
/// </summary>
/// <remarks>
/// A mailbox is addressed to a caller. A real application has callers with names already: they come
/// from its authentication, and <see cref="ScryOptions.Caller"/> reads them off the authenticated
/// principal, which is what it does here too. This puts a principal there by the shortest route
/// available: a cookie the page sets, or the header the console client sends with <c>--as alice</c>.
/// So the sample can show the mailbox without also being a sample of authentication. A visitor who
/// has not signed in is nobody, and every page behaves for them as it does with no mailbox.
/// </remarks>
static class DemoSignIn
{
    const string cookie = "scry-demo-user";

    // Secure, though the sample is served over plain http: a browser takes a secure cookie from this
    // machine's own address all the same. Signing out uses these too, since a browser may keep a
    // secure cookie where one that is not secure is sent to replace it.
    static CookieOptions cookieOptions = new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict
    };

    /// <summary>Whoever the cookie or the header says, as the request's user. Nobody where neither says.</summary>
    public static void UseDemoSignIn(this WebApplication app) =>
        app.Use((context, next) =>
        {
            if (Name(context) is { } name)
            {
                context.User = new(new ClaimsIdentity([new(ClaimTypes.Name, name)], "Demo"));
            }

            return next(context);
        });

    static string? Name(HttpContext context)
    {
        if (context.Request.Cookies.TryGetValue(cookie, out var name) &&
            DemoCaller.Valid(name))
        {
            return name;
        }

        return DemoCaller.Name(context);
    }

    /// <summary>What the /mailbox page reads and sets: who the visitor is.</summary>
    public static void MapDemoSignIn(this WebApplication app)
    {
        app.MapGet("/api/demo-user", (HttpContext context) => new DemoUser(context.User.Identity?.Name));

        // Makes the visitor whoever the body says, or nobody where it names no one. Which is the whole
        // of what is wrong with it.
        app.MapPost(
            "/api/demo-user",
            (HttpContext context, DemoUser user) =>
            {
                if (user.Name is null)
                {
                    context.Response.Cookies.Delete(cookie, cookieOptions);
                    return Results.NoContent();
                }

                if (!DemoCaller.Valid(user.Name))
                {
                    return Results.BadRequest("A demo name is a few letters, digits, dots or dashes.");
                }

                context.Response.Cookies.Append(cookie, user.Name, cookieOptions);
                return Results.NoContent();
            });
    }
}

/// <summary>Who the /mailbox page's visitor is, or null for nobody.</summary>
public record DemoUser(string? Name);
