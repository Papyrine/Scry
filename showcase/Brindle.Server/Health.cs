using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Brindle.Server;

/// <summary>
/// The two questions a platform asks of a host. <c>/health/live</c>: is the process up, and so worth
/// keeping. <c>/health/ready</c>: can it reach its database, and so worth sending a request to.
/// </summary>
public static class Health
{
    const string ready = "ready";

    public static IHostApplicationBuilder AddBrindleHealth(this IHostApplicationBuilder builder)
    {
        builder.Services
            .AddHealthChecks()
            .AddCheck<DatabaseCheck>("database", tags: [ready]);
        return builder;
    }

    public static void MapBrindleHealth(this IEndpointRouteBuilder endpoints)
    {
        // Liveness runs no check at all: a database that is down is no reason to restart the process.
        endpoints.MapHealthChecks("/health/live", new() {Predicate = _ => false});
        endpoints.MapHealthChecks("/health/ready", new() {Predicate = _ => _.Tags.Contains(ready)});
    }
}

sealed class DatabaseCheck(ClaimsContext context) :
    IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext check, Cancel cancel = default) =>
        await context.Database.CanConnectAsync(cancel)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The claims database cannot be reached.");
}
