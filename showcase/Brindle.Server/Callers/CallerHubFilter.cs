using Microsoft.AspNetCore.SignalR;

namespace Brindle.Server;

/// <summary>
/// Tells a hub call's services who is calling. A call over a hub has no request of its own, so the
/// policies cannot read the caller where they read it for HTTP; the connection knows, and each call
/// has services of its own to be told through.
/// </summary>
// begin-snippet: brindleHubCaller
sealed class CallerHubFilter :
    IHubFilter
{
    public ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocation,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        invocation.ServiceProvider.GetRequiredService<CurrentCaller>().Use(invocation.Context.User);
        return next(invocation);
    }
}
// end-snippet

public static class BrindleHub
{
    /// <summary>SignalR, with every call told its caller before a policy can ask.</summary>
    public static void AddBrindleHub(this IServiceCollection services) =>
        services.AddSignalR(_ => _.AddFilter<CallerHubFilter>());
}
