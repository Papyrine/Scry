namespace Brindle.Server;

/// <summary>Who a client is signed in as, as the client is told it.</summary>
public sealed record Session(string Login, string Name, string Kind, string? Role, string? Region, decimal AuthorityLimit, int Id, int? RegionId);

/// <summary>What a client sends to sign in.</summary>
/// <param name="Tab">For the tab that asks and no other: see <see cref="TabSignIn"/>.</param>
public sealed record SignInRequest(string Login, bool Tab = false);

/// <summary>
/// Signing in by choosing who to be. <b>A demonstration</b>: there is no password, because the point
/// of the app is what each caller is then shown, not how they proved who they are.
/// </summary>
/// <remarks>
/// Everything after the sign-in is as a real application has it: a cookie holding claims, an
/// authenticated principal on every request, and policies that read the caller from it. Moving to an
/// identity provider replaces this file and the cookie's issuer, and nothing that reads
/// <see cref="CurrentCaller"/>. See docs/security.md.
/// </remarks>
public static class SessionEndpoints
{
    /// <summary>On the answer that lists who can sign in, where every visitor shares one set of data.</summary>
    public const string SharedHeader = "Brindle-Shared";

    /// <summary>The same, in seconds: how long a freeze lasts, where it ends by itself.</summary>
    public const string FreezeLastsHeader = "Brindle-Freeze-Lasts";

    public static void MapBrindleSession(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
            "/api/personas",
            (HttpContext http, IConfiguration configuration, IHostEnvironment environment) =>
            {
                // Said beside the list and not in it: a desk anyone can reach tells its sign-in page
                // so, and the page then says that its data is shared and put back each night.
                if (configuration.GetValue(PublicText.Setting, false))
                {
                    http.Response.Headers[SharedHeader] = "true";
                }

                // And where a freeze ends by itself, the page it is started on says how long it lasts.
                if (configuration.GetValue<TimeSpan?>(FreezeState.LastsSetting) is { } lasts)
                {
                    http.Response.Headers[FreezeLastsHeader] = lasts.TotalSeconds.ToString("0", CultureInfo.InvariantCulture);
                }

                // And whether a command may ask to be slow, which the Lens then offers.
                if (DelayedCommands.Offered(configuration, environment))
                {
                    http.Response.Headers[DelayedCommands.Header] = "true";
                }

                return Personas.All;
            });

        endpoints.MapGet(
            "/api/session",
            async (CurrentCaller caller, HttpContext http) =>
            {
                if (caller.Value.Kind == CallerKind.Nobody)
                {
                    return Results.NoContent();
                }

                await TabSignIn.Answered(http, caller.Value);
                return Results.Ok(Describe(caller.Value));
            });

        endpoints.MapPost(
            "/api/session",
            async (SignInRequest request, ClaimsContext data, HttpContext http, Cancel cancel) =>
            {
                var caller = await Find(data, request.Login, cancel);
                if (caller is null)
                {
                    return Results.Problem("Nobody signs in with that name.", statusCode: StatusCodes.Status400BadRequest);
                }

                await TabSignIn.SignIn(http, caller, request.Tab);
                return Results.Ok(Describe(caller));
            });

        endpoints.MapDelete(
            "/api/session",
            async (CurrentCaller caller, HttpContext http) =>
            {
                await TabSignIn.SignOut(http, caller.Value);
                return Results.NoContent();
            });
    }

    static Session Describe(Caller caller) =>
        new(caller.Login, caller.Name, caller.Kind.ToString(), caller.Role?.ToString(), caller.Region, caller.AuthorityLimit, caller.Id, caller.RegionId);

    // A login is unique across the three tables by how the seed names them, and staff are looked for
    // first, so a customer could never sign in as a member of staff by sharing a name with one.
    internal static async Task<Caller?> Find(ClaimsContext data, string login, Cancel cancel)
    {
        var member = await data.Staff
            .Where(_ => _.Login == login && _.Active)
            .Select(_ => new {_.Id, _.Login, _.Name, _.Role, _.RegionId, Region = _.Region!.Name, _.AuthorityLimit})
            .SingleOrDefaultAsync(cancel);
        if (member is not null)
        {
            return new(CallerKind.Staff, member.Id, member.Login, member.Name, member.Role, member.RegionId, member.Region, member.AuthorityLimit);
        }

        var supplier = await data.Suppliers
            .Where(_ => _.Login == login)
            .Select(_ => new {_.Id, _.Login, _.Name, _.RegionId, Region = _.Region!.Name})
            .SingleOrDefaultAsync(cancel);
        if (supplier is not null)
        {
            return new(CallerKind.Supplier, supplier.Id, supplier.Login, supplier.Name, RegionId: supplier.RegionId, Region: supplier.Region);
        }

        var holder = await data.Policyholders
            .Where(_ => _.Login == login)
            .Select(_ => new {_.Id, _.Login, _.Name})
            .SingleOrDefaultAsync(cancel);
        if (holder is not null)
        {
            return new(CallerKind.Policyholder, holder.Id, holder.Login, holder.Name);
        }

        return null;
    }
}
