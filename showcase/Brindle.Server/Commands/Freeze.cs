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
/// </remarks>
sealed class FreezeState(IConfiguration configuration)
{
    readonly TimeSpan fresh = configuration.GetValue("Brindle:FreezeKeptFor", TimeSpan.FromSeconds(1));

    readonly Lock sync = new();
    long read;
    bool known;
    string? reason;

    public string? Reason(DbContext data)
    {
        lock (sync)
        {
            if (known &&
                Stopwatch.GetElapsedTime(read) < fresh)
            {
                return reason;
            }
        }

        // Not tracked, and outside the lock: a slow read holds up nobody but its own request.
        var stored = data.Set<Freeze>()
            .AsNoTracking()
            .Select(_ => _.Reason)
            .FirstOrDefault();
        Set(stored);
        return stored;
    }

    public void Set(string? value)
    {
        lock (sync)
        {
            reason = value;
            known = true;
            read = Stopwatch.GetTimestamp();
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
                StartedAt = clock.GetUtcNow()
            });

        // Saved here and not by the pipeline, so that this node's answer changes only once the row
        // is there.
        await data.SaveChangesAsync(cancel);
        state.Set(command.Reason);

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
        state.Set(null);
        context.Services.GetRequiredService<ScryProcessor>().Changes.NotifyAll();
    }
}
