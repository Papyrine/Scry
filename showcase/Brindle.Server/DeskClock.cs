using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Brindle.Server;

/// <summary>
/// The time the desk writes on what it does: when a note was added, when a payment was approved.
/// The host's own clock, unless <c>Brindle:Clock</c> names a moment for it to stay at.
/// </summary>
/// <remarks>
/// A type of its own, and not the host's <see cref="TimeProvider"/> replaced: the web server and the
/// gateway time their connections by that one, and one that stands still stops them noticing a
/// caller who has gone.
/// </remarks>
// begin-snippet: brindleDeskClock
public sealed class DeskClock(TimeProvider host, DateTimeOffset? pinned = null) :
    TimeProvider
{
    public override DateTimeOffset GetUtcNow() =>
        pinned ?? host.GetUtcNow();
}
// end-snippet

static class DeskClocks
{
    public static void AddDeskClock(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(
            // For the tests that take pictures of the app: a page that shows when something was
            // written has to show the same moment on every run.
            _ =>
            {
                return From(_.GetRequiredService<IConfiguration>(), _.GetRequiredService<TimeProvider>());
            });
    }

    public static DeskClock From(IConfiguration configuration, TimeProvider host)
    {
        var moment = configuration["Brindle:Clock"];
        return new(host, moment is null ? null : DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture));
    }
}
