using Microsoft.AspNetCore.Http.HttpResults;

namespace Brindle.Server;

/// <summary>
/// Several people signed in to one browser, each in tabs of their own. Every sign-in leaves a cookie
/// of its own, and a request says whose tab it came from.
/// </summary>
/// <remarks>
/// The name a request gives only chooses among the sign-ins the browser holds. One that names
/// somebody who has not signed in is nobody's, and is never answered as whoever else has.
/// </remarks>
// begin-snippet: brindleTabSignIn
public static class TabSignIn
{
    /// <summary>The header a tab names its person in.</summary>
    public const string Header = "Brindle-As";

    /// <summary>
    /// The same in an address, for what a browser gives no headers to: a web socket's opening
    /// request, and a page followed from a link.
    /// </summary>
    public const string Parameter = "as";

    internal const string SchemeName = "Tab";

    internal static string? Named(HttpRequest request)
    {
        // Escaped by the tab, since a header holds little more than ASCII.
        if (request.Headers[Header].ToString() is {Length: > 0} header)
        {
            return Uri.UnescapeDataString(header);
        }

        if (request.Query[Parameter].ToString() is {Length: > 0} asked)
        {
            return asked;
        }

        return null;
    }

    /// <summary>Signs someone in to this browser.</summary>
    /// <param name="tab">
    /// For one tab alone, as a link that names someone does. Otherwise they are also who the browser
    /// is from here on, wherever a request names nobody.
    /// </param>
    internal static async Task SignIn(HttpContext http, Caller caller, bool tab)
    {
        var principal = CallerClaims.Write(caller);
        http.Items[typeof(TabCookies)] = caller.Login;
        await http.SignInAsync(SchemeName, principal);
        if (!tab)
        {
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        }
    }

    /// <summary>
    /// For a tab that named nobody and is being told who it is. It names them from here on, so they
    /// are given the cookie they are then found by: theirs may have run out before the browser's did,
    /// or never have been written.
    /// </summary>
    internal static async Task Answered(HttpContext http, Caller caller)
    {
        if (Named(http.Request) is null &&
            !AgentKeys.Carried(http.Request))
        {
            await SignIn(http, caller, tab: true);
        }
    }

    /// <summary>
    /// Signs the caller out of this browser. Anyone else signed in to it stays so in their own tabs,
    /// and an address that names nobody then offers the choice of who to be.
    /// </summary>
    internal static async Task SignOut(HttpContext http, Caller caller)
    {
        http.Items[typeof(TabCookies)] = caller.Login;
        await http.SignOutAsync(SchemeName);
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}

/// <summary>The cookie of whoever a request names, in place of the one cookie every tab shares.</summary>
sealed class TabCookies :
    ICookieManager
{
    readonly ChunkingCookieManager cookies = new();

    public string? GetRequestCookie(HttpContext context, string key) =>
        cookies.GetRequestCookie(context, Name(context, key));

    public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options) =>
        cookies.AppendResponseCookie(context, Name(context, key), value, options);

    public void DeleteCookie(HttpContext context, string key, CookieOptions options) =>
        cookies.DeleteCookie(context, Name(context, key), options);

    // Whoever is signing in or out, where someone is, and otherwise whoever the request names.
    static string Name(HttpContext context, string key)
    {
        var login = context.Items[typeof(TabCookies)] as string ?? TabSignIn.Named(context.Request) ?? "";
        return $"{key}-{Uri.EscapeDataString(login)}";
    }
}
// end-snippet

public static class HandOver
{
    /// <summary>
    /// Lets an address of someone else's page say who opens it. Scry's explorers are served at this
    /// origin and know nothing of tabs: what they ask names nobody, and is answered as whoever the
    /// browser is. So a link to one that names a person makes the browser theirs first.
    /// </summary>
    // begin-snippet: brindleHandOver
    public static void UseHandOver(this WebApplication app, string page) =>
        app.Use(
            async (http, next) =>
            {
                var request = http.Request;
                if (HttpMethods.IsGet(request.Method) &&
                    request.Path.StartsWithSegments(page) &&
                    request.Query[TabSignIn.Parameter].ToString() is {Length: > 0} login)
                {
                    // The same address without the name, which by then has done its work.
                    var rest = QueryString.Create(request.Query.Where(_ => _.Key != TabSignIn.Parameter));
                    var address = $"{request.PathBase}{request.Path}{rest}";

                    // A path that starts with two slashes is under a page at the root, and a browser
                    // would take it for another site's address. It signs nobody in and sends them nowhere.
                    var data = http.RequestServices.GetRequiredService<ClaimsContext>();
                    if (RedirectHttpResult.IsLocalUrl(address) &&
                        await SessionEndpoints.Find(data, login, http.RequestAborted) is { } caller)
                    {
                        await TabSignIn.SignIn(http, caller, tab: false);
                        http.Response.Redirect(address);
                        return;
                    }
                }

                await next(http);
            });
    // end-snippet
}
