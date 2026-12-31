/// <summary>
/// Whether the desk is frozen, as this node last read it. The row is in the database so that every
/// node agrees; this keeps a node from reading it more than once a second, since the question is
/// asked on every command and on every query that reads what a caller may do.
/// </summary>
/// <remarks>
/// A node that starts or ends the freeze knows at once. Another node knows within the second, which
/// is the most a command sent to it can be taken or refused wrongly for. <c>Brindle:FreezeKeptFor</c>
/// says how long that is, for a test that counts what a page costs: the read is made once in that time
/// whoever asks, so within a second it would be counted or not by how busy the machine is.
/// <para>
/// <c>Brindle:FreezeLasts</c> ends a freeze by itself that long after it started. Nothing sets it but
/// a deployment anyone can reach, where the person who froze the desk was a visitor who has since
/// closed the page, and every visitor after them would find a desk that takes nothing. Past its
/// time a freeze answers as no freeze at once, and <see cref="FreezeExpiry"/> takes the row away.
/// </para>
/// </remarks>
// begin-snippet: brindleFreezeLasts
sealed class FreezeState(IConfiguration configuration, DeskClock clock)
{
    public const string LastsSetting = "Brindle:FreezeLasts";

    readonly TimeSpan fresh = configuration.GetValue("Brindle:FreezeKeptFor", TimeSpan.FromSeconds(1));

    readonly Lock sync = new();
    long read;
    bool known;
    string? reason;
    DateTimeOffset? ends;

    /// <summary>How long a freeze lasts where nobody ends it, or null where it lasts until somebody does.</summary>
    public TimeSpan? Lasts { get; } = configuration.GetValue<TimeSpan?>(LastsSetting);

    /// <summary>Whether the freeze this node last read has outlasted its time and is still to be taken away.</summary>
    public bool Overdue
    {
        get
        {
            lock (sync)
            {
                return ends <= clock.GetUtcNow();
            }
        }
    }

    public string? Reason(DbContext data)
    {
        lock (sync)
        {
            if (known &&
                Stopwatch.GetElapsedTime(read) < fresh)
            {
                return Current();
            }
        }

        // Not tracked, and outside the lock: a slow read holds up nobody but its own request.
        var stored = data.Set<Freeze>()
            .AsNoTracking()
            .Select(_ => new {_.Reason, _.StartedAt})
            .FirstOrDefault();
        Set(stored?.Reason, stored?.StartedAt);
        lock (sync)
        {
            return Current();
        }
    }

    public void Set(string? value, DateTimeOffset? started)
    {
        lock (sync)
        {
            reason = value;
            ends = value is null ? null : started + Lasts;
            known = true;
            read = Stopwatch.GetTimestamp();
        }
    }

    // A freeze past its time is no freeze, whether or not its row has been taken away yet.
    string? Current() =>
        ends <= clock.GetUtcNow() ? null : reason;
}
// end-snippet

/// <summary>
/// Takes away a freeze that has outlasted <c>Brindle:FreezeLasts</c>, so that the banner across
/// every page goes and the desk can be frozen again. It does nothing where that is not set.
/// </summary>
/// <remarks>
/// It asks the database nothing while it waits: it acts on what <see cref="FreezeState"/> last read,
/// which every command and every page's capabilities keep current. A node nobody has asked anything
/// has no freeze to end, and a database nobody is asking can go to sleep.
/// </remarks>
sealed class FreezeExpiry(FreezeState state, DeskClock clock, IServiceScopeFactory scopes, ILogger<FreezeExpiry> logger) :
    BackgroundService
{
    protected override async Task ExecuteAsync(Cancel cancel)
    {
        // Where a freeze lasts until somebody ends it there is nothing to watch for.
        if (state.Lasts is not { } lasts)
        {
            return;
        }

        var wait = TimeSpan.FromMilliseconds(Math.Clamp(lasts.TotalMilliseconds / 10, 100, 5000));
        while (!cancel.IsCancellationRequested)
        {
            await Task.Delay(wait, cancel);
            if (!state.Overdue)
            {
                continue;
            }

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var data = scope.ServiceProvider.GetRequiredService<ClaimsContext>();
                var before = clock.GetUtcNow() - lasts;
                await data.Freezes
                    .Where(_ => _.StartedAt <= before)
                    .ExecuteDeleteAsync(cancel);
                state.Set(null, null);

                // Every live query that reads what a caller may do reads it again.
                scope.ServiceProvider.GetRequiredService<ScryProcessor>().Changes.NotifyAll();
                logger.LogInformation("The freeze ended by itself, {Lasts} after it started", lasts);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Tried again at the next turn: the freeze already answers as ended.
                logger.LogWarning(exception, "A freeze past its time could not be taken away");
            }
        }
    }
}

/// <summary>
/// The month-end freeze, as Scry asks about it: before anything else about a command, and once for
/// each query that reads a capability. While it answers a reason, every command not marked
/// <c>WhileReadOnly</c> is refused with it, and every button bound to one is off and says so.
/// </summary>
// begin-snippet: brindleFreezePolicy
sealed class FreezePolicy(FreezeState state) :
    IReadOnlyPolicy,
    ICommandReasons<StartFreeze>,
    ICommandReasons<EndFreeze>
{
    public string? ReadOnly(ScryPolicyContext context) =>
        state.Reason(context.Db) is { } reason
            ? $"The desk is frozen for month end: {reason}"
            : null;

    // Who may start it, and who may end it: finance, both.
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().Is(StaffRole.Finance) ? null : "The month-end freeze is finance's to start and end.";
}
// end-snippet

sealed class StartFreezeHandler(ClaimsContext data, CurrentCaller caller, DeskClock clock, FreezeState state) :
    ICommandHandler<StartFreeze>
{
    public async Task Handle(StartFreeze command, ScryCommandContext context, Cancel cancel)
    {
        var now = clock.GetUtcNow();

        // A freeze past its time is no freeze, and its row may not have been taken away yet.
        if (state.Lasts is { } lasts)
        {
            var before = now - lasts;
            await data.Freezes
                .Where(_ => _.StartedAt <= before)
                .ExecuteDeleteAsync(cancel);
        }

        if (await data.Freezes.AnyAsync(cancel))
        {
            throw new ScryCommandException("The desk is already frozen.");
        }

        data.Freezes.Add(
            new()
            {
                Id = 1,
                Reason = command.Reason,
                StartedBy = caller.Value.Name,
                StartedAt = now
            });

        // Saved here and not by the pipeline, so that this node's answer changes only once the row
        // is there.
        await data.SaveChangesAsync(cancel);
        state.Set(command.Reason, now);

        // Every live query that reads what a caller may do reads it again.
        context.Services.GetRequiredService<ScryProcessor>().Changes.NotifyAll();
    }
}

sealed class EndFreezeHandler(ClaimsContext data, FreezeState state) :
    ICommandHandler<EndFreeze>
{
    public async Task Handle(EndFreeze command, ScryCommandContext context, Cancel cancel)
    {
        await data.Freezes.ExecuteDeleteAsync(cancel);
        state.Set(null, null);
        context.Services.GetRequiredService<ScryProcessor>().Changes.NotifyAll();
    }
}
