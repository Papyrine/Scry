using System.Security.Claims;

namespace Brindle.Server;

/// <summary>
/// The caller of the request in hand, for anything resolved from its services: a row policy, a mask,
/// a command handler.
/// </summary>
/// <remarks>
/// Scry composes every policy once at startup, with no request, to prove it translates. So this
/// answers <see cref="Caller.Nobody"/> where there is no request or nobody signed in, and a policy
/// reading it then filters to no rows: the safe answer for a question nobody asked.
/// </remarks>
public sealed class CurrentCaller(IHttpContextAccessor accessor)
{
    /// <summary>Read once per request: the sign-in does not change under it.</summary>
    public Caller Value
    {
        get => field ??= CallerClaims.Read(accessor.HttpContext?.User);
        private set;
    }

    /// <summary>
    /// Says who is calling where there is no request to read it from: a call over the hub, whose
    /// connection was authenticated once, when it opened.
    /// </summary>
    public void Use(ClaimsPrincipal? user) =>
        Value = CallerClaims.Read(user);
}
