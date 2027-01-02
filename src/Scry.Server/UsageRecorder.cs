/// <summary>
/// Records what each client version sends, as the auditor Scry registers itself where
/// <see cref="ScryOptions.ClientUsage"/> is set. An auditor is called once per query, with the whole
/// request, on every transport, and once per entry of a batch.
/// </summary>
/// <remarks>
/// A host's auditor that throws fails the request, and this one is no reason to: what it could not
/// record is counted in a metric, and the request is answered.
/// </remarks>
sealed class UsageRecorder :
    IScryAuditor
{
    static string? version = typeof(UsageRecorder).Assembly.GetName().Version?.ToString();

    static Meter meter = new(ScryInstrumentation.MeterName, version);

    static Counter<long> failures = meter.CreateCounter<long>(
        "scry.server.usage.failures",
        unit: "{failure}",
        description: "Requests whose usage could not be recorded, and calls to the usage store that failed, by what was being done.");

    static Counter<long> requests = meter.CreateCounter<long>(
        "scry.server.usage.requests",
        unit: "{request}",
        description: "Requests by the client version that sent them, answered or not.");

    ScryClientUsageOptions settings;
    Schema schema;
    IScryUsageStore store;
    ScryUsageLimits limits;

    // The store's own where it is this process's memory, so that what it gives is current. For any
    // other, what gathers between one write and the next.
    UsageTable table;
    bool buffered;

    SemaphoreSlim writing = new(1, 1);

    ScryIntrospection description;
    bool described;
    volatile bool sawUnknown;

    // The day the store was last told to forget what is older than, or nothing where it has not been.
    volatile int forgottenTo = -1;

    public UsageRecorder(ScryProcessor processor, Schema schema, ScryClientUsageOptions settings, IScryUsageStore store)
    {
        this.settings = settings;
        this.schema = schema;
        this.store = store;
        limits = settings.Limits;

        // Less what is this server's and not its model's, so that the same model is the same bytes
        // whatever environment it was described in. Without its comments, whatever the option says: one
        // is kept for each stamp, which a comment never moves.
        description = processor.DescribeSurface() with
        {
            SqlPreview = false
        };
        if (store is ScryMemoryUsageStore memory)
        {
            table = memory.Table;
        }
        else
        {
            table = new();
            buffered = true;
        }

        // Known before the store has been asked anything: this server's own clients are the ones it
        // serves the most of.
        table.Know(description.SchemaStamp, description, settings.Release);
    }

    public void Record(ScryAuditEntry entry)
    {
        try
        {
            Add(entry);
        }
        catch (Exception exception)
        {
            Failed("record", exception, Cancel.None);
        }
    }

    void Add(ScryAuditEntry entry)
    {
        // One with no stamp was written by hand, or by an agent, and is no client to keep working. A
        // batch refused whole ran none of its queries, which one client wrote.
        var stamp = entry switch
        {
            {Request: { } request} => request.Stamp,
            {Command: { } command} => command.Stamp,
            {Attachment: { } attachment} => attachment.Stamp,
            {Batch.Queries: [var first, ..]} => first.Stamp,
            _ => null
        };
        if (stamp is null)
        {
            return;
        }

        var client = table.NameOf(stamp);
        Count(entry, client);
        if (client is null)
        {
            sawUnknown = true;
            return;
        }

        if (!Answered(entry) ||
            Form(entry) is not { } form)
        {
            return;
        }

        var today = settings.Today;
        table.Add(stamp, form, new(today, today, Counted(entry) ? 1 : 0), limits, settings.MaxEntryLength);
    }

    // Refused ones with the rest: a client whose every query is refused is out there all the same. A
    // stamp nobody has served is whatever its sender typed, so it is never a tag.
    static void Count(ScryAuditEntry entry, string? client)
    {
        // The same command is heard of again when it has finished.
        if (entry.CommandStatus == CommandStatus.Pending)
        {
            return;
        }

        var tags = new TagList
        {
            { "scry.client", client ?? "(unknown)" },
            { "scry.outcome", QueryRecorder.OutcomeTag(entry.Outcome) }
        };

        // As the query metrics have it: what asked for a live query's runs was the data, and not its
        // client.
        if (entry.Subscribed)
        {
            tags.Add("scry.subscription", true);
        }

        requests.Add(1, tags);
    }

    // A query the server answered: one it refused is a mistake or a probe, and is no use of anything. A
    // stream its reader stopped early is canceled with the rows it had read by then, and was answered.
    static bool Answered(ScryAuditEntry entry) =>
        entry.Outcome == ScryQueryOutcome.Success ||
        entry is {Outcome: ScryQueryOutcome.Canceled, Rows: not null};

    // A live query is audited each time it runs, which is as often as the data changes and says nothing
    // of its client. A command answered pending is audited again when it has finished.
    static bool Counted(ScryAuditEntry entry) =>
        entry is {Subscribed: false, CommandStatus: not CommandStatus.Pending};

    UsageForm? Form(ScryAuditEntry entry)
    {
        if (entry.Request is { } request)
        {
            return UsageForm.Of(request);
        }

        if (entry.Command is { } command)
        {
            return UsageForm.Of(command);
        }

        if (entry.Attachment is { } attachment)
        {
            var (_, meta, _) = schema.ResolveAttachment(attachment.Root, attachment.Member, attachment.Keys.Count);
            return UsageForm.Of(attachment, [.. meta.AttachmentKeys!.Select(_ => _.Name)]);
        }

        return null;
    }

    /// <summary>
    /// Writes what has gathered to the store, and has the store forget what is too old. Never throws:
    /// what could not be written is kept for the next time.
    /// </summary>
    /// <remarks>
    /// One at a time. What a write has taken and not yet stored is nowhere that a reader looks, so one who
    /// has this node write before reading waits for the write it had already begun.
    /// </remarks>
    public async Task Write(Cancel cancel)
    {
        try
        {
            await writing.WaitAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            // Given up on before it took anything.
            return;
        }

        try
        {
            await WriteGathered(cancel);
        }
        finally
        {
            writing.Release();
        }
    }

    async Task WriteGathered(Cancel cancel)
    {
        try
        {
            // Asked again after a stamp that was not known, since a server of another version may have
            // described itself since.
            if (!described || sawUnknown)
            {
                sawUnknown = false;
                table.Know(await store.SaveDescription(description, settings.Release, cancel));
                described = true;
            }
        }
        catch (Exception exception)
        {
            sawUnknown = true;
            Failed("describe", exception, cancel);
            return;
        }

        List<ScryUsageEntries> entries = [];
        if (buffered)
        {
            entries = table.Drain();
        }

        // With nothing to write, what is left to do is the forgetting, and that is by the day. A
        // database that pauses when nothing is asked of it would otherwise be kept from it by a node
        // nobody is asking anything of.
        var kept = settings.LimitsAndRetention;
        var from = kept.KeepFrom!.Value.DayNumber;
        if (entries.Count == 0 && from == forgottenTo)
        {
            return;
        }

        try
        {
            await store.Merge(entries, kept, cancel);
            forgottenTo = from;
        }
        catch (Exception exception)
        {
            table.Merge(entries, limits);
            Failed("merge", exception, cancel);
        }
    }

    static void Failed(string operation, Exception exception, Cancel cancel)
    {
        // The host is stopping and cut the call off, which is made once more as it stops.
        if (cancel.IsCancellationRequested)
        {
            return;
        }

        failures.Add(
            1,
            new TagList
            {
                { "scry.operation", operation },
                { "error.type", exception.GetType().FullName }
            });
    }
}

/// <summary>Writes what <see cref="UsageRecorder"/> gathered to the store: at start, every so often, and as the host stops.</summary>
sealed class UsageWriter(UsageRecorder recorder, ScryClientUsageOptions settings) :
    BackgroundService
{
    protected override async Task ExecuteAsync(Cancel stoppingToken)
    {
        // Off the host's start, which a store that is slow to answer does not hold up.
        await Task.Yield();
        using var timer = new PeriodicTimer(settings.WriteInterval);
        try
        {
            do
            {
                await recorder.Write(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Stopping. What is left is written below.
        }
    }

    public override async Task StopAsync(Cancel cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await recorder.Write(cancellationToken);
    }
}
