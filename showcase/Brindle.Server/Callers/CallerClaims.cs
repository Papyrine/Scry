using System.Security.Claims;
using SignInClaim = System.Security.Claims.Claim;

/// <summary>A caller written into a sign-in's claims, and read back out of them.</summary>
static class CallerClaims
{
    const string kind = "brindle:kind";
    const string id = "brindle:id";
    const string name = "brindle:name";
    const string role = "brindle:role";
    const string regionId = "brindle:region-id";
    const string region = "brindle:region";
    const string limit = "brindle:limit";

    public static ClaimsPrincipal Write(Caller caller, string scheme = CookieAuthenticationDefaults.AuthenticationScheme, string? agent = null)
    {
        // The identity's name is the login, which is what ScryOptions.Caller reads by default: the
        // mailbox, the per-caller limits and the audit are all kept under it without being told to.
        List<SignInClaim> claims =
        [
            new(ClaimTypes.Name, caller.Login),
            new(kind, caller.Kind.ToString()),
            new(id, caller.Id.ToString(CultureInfo.InvariantCulture)),
            new(name, caller.Name),
            new(limit, caller.AuthorityLimit.ToString(CultureInfo.InvariantCulture))
        ];

        if (caller.Role is { } staffRole)
        {
            claims.Add(new(role, staffRole.ToString()));
        }

        if (caller.RegionId is { } key)
        {
            claims.Add(new(regionId, key.ToString(CultureInfo.InvariantCulture)));
        }

        if (caller.Region is { } regionName)
        {
            claims.Add(new(region, regionName));
        }

        // What is asking in their name, where something is. The record keeps it beside the caller.
        if (agent is not null)
        {
            claims.Add(new(BrindleRecord.AgentClaim, agent));
        }

        return new(new ClaimsIdentity(claims, scheme));
    }

    public static Caller Read(ClaimsPrincipal? user)
    {
        if (user?.Identity is not {IsAuthenticated: true, Name: { } login} ||
            !Enum.TryParse<CallerKind>(user.FindFirstValue(kind), out var callerKind) ||
            !int.TryParse(user.FindFirstValue(id), CultureInfo.InvariantCulture, out var key))
        {
            return Caller.Nobody;
        }

        return new(
            callerKind,
            key,
            login,
            user.FindFirstValue(name) ?? login,
            Enum.TryParse<StaffRole>(user.FindFirstValue(role), out var staffRole) ? staffRole : null,
            int.TryParse(user.FindFirstValue(regionId), CultureInfo.InvariantCulture, out var regionKey) ? regionKey : null,
            user.FindFirstValue(region),
            decimal.TryParse(user.FindFirstValue(limit), CultureInfo.InvariantCulture, out var amount) ? amount : 0);
    }
}
