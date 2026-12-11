namespace Scry;

public sealed partial class ScryProcessor
{
    // How many ids one acknowledgement may name. A client acknowledges what it was told, and it is
    // never told more than a mailbox holds.
    const int maxAcknowledged = 1000;

    // Null where the host keeps no mailbox: every path below then does what it did before there was one.
    CommandMailboxRuntime? mailbox;
    int sweeping;

    // Outcomes this node told a sender and could not write to the store, by command.
    Lock owedGate = new();
    Dictionary<Guid, OwedOutcome> owed = [];

    // Finishes the store did not answer for, by command: what each was written as, and when.
    Dictionary<Guid, (Guid By, DateTimeOffset At)> attempts = [];

    // A store that stays down is not remembered against without end: past this, what it would have
    // been given is let go, and the store's own sweep has the last word on it.
    const int maxOwed = 1000;

    bool HasRoomToOwe()
    {
        lock (owedGate)
        {
            return owed.Count < maxOwed;
        }
    }

    // What a finish of this command is written as: as it was last time, where the store never said
    // what became of that.
    Guid Attempt(Guid id)
    {
        lock (owedGate)
        {
            if (attempts.TryGetValue(id, out var made))
            {
                return made.By;
            }
        }

        return Guid.NewGuid();
    }

    void InitializeMailbox()
    {
        if (options.CommandMailbox is not { } settings)
        {
            return;
        }

        mailbox = new(settings)
        {
            Changed = Landed
        };
    }

    // A mailbox keeps commands, so one with commands off keeps nothing and was asked for by mistake.
    // The store is found now rather than by the first command, and the sweep started, so a node that
    // never takes a command still lets go of what the others kept.
    void EnsureMailboxReady(IServiceProvider services)
    {
        if (mailbox is null)
        {
            return;
        }

        if (options.MaxPendingCommands <= 0)
        {
            throw new($"A command mailbox is on and commands are off. Set ScryOptions.{nameof(ScryOptions.MaxPendingCommands)}, or remove {nameof(ScryOptions.UseCommandMailbox)}.");
        }

        mailbox.Attach(services);
        StartSweeping();
    }

    /// <summary>Whether this processor keeps a command mailbox: <see cref="ScryOptions.CommandMailbox"/> is set.</summary>
    public bool HasCommandMailbox => mailbox is not null;

    /// <summary>
    /// Reports that a command finished, on whichever node hears of it. As
    /// <see cref="CompleteCommand(Guid, JsonElement?)"/>, and what a host with a command mailbox calls
    /// instead: the outcome is kept in the mailbox's store before anything is told, so the node that
    /// accepted the command need not be the one that hears how it ended, nor still be running.
    /// </summary>
    /// <param name="id">The command's id, as the envelope carried it.</param>
    /// <param name="result">What the handler answered with, as JSON, or null for a command with no result.</param>
    /// <param name="services">
    /// The services of whatever is reporting — a message handler's — which a kept command's second
    /// audit entry is written from where this node never saw the command. Null leaves it to the host's
    /// services as <see cref="EnsureReady"/> was handed them.
    /// </param>
    /// <param name="cancel">Stops the store being asked. A command already finished there stays finished.</param>
    /// <returns>
    /// False where the command is not one in flight: unknown, already finished, or given up on — which
    /// a redelivered completion is. Throws where the store could not be asked, so a bus delivers the
    /// completion again.
    /// </returns>
    public ValueTask<bool> CompleteCommandAsync(Guid id, JsonElement? result = null, IServiceProvider? services = null, Cancel cancel = default) =>
        CompleteCommandAsync(id, result, [], services, cancel);

    /// <summary>The same, with the rows the handler said its result was made from.</summary>
    public ValueTask<bool> CompleteCommandAsync(Guid id, JsonElement? result, IReadOnlyList<ScryDisclosureRow> rows, IServiceProvider? services = null, Cancel cancel = default) =>
        Settle(
            id,
            CommandReceipt.Create(id, CommandStatus.Completed) with
            {
                Result = result
            },
            failure: null,
            ResultRows(rows),
            services,
            own: false,
            cancel);

    /// <summary>
    /// Reports that a command failed, on whichever node hears of it, with the message its sender is
    /// shown. As <see cref="FailCommand"/>, and what a host with a command mailbox calls instead.
    /// </summary>
    public ValueTask<bool> FailCommandAsync(Guid id, string message, IServiceProvider? services = null, Cancel cancel = default) =>
        Fail(id, message, failure: null, errors: null, services, own: false, cancel);

    // The one way a command finishes. With no mailbox, and for a command the mailbox does not keep,
    // that is this node's tracker and nothing else. A kept command is finished in the store first:
    // whichever call wins there does what follows a finish once — the handling time, the second audit
    // entry — and every node holding the command in flight then only lands it.
    //
    // `own` says the outcome is this node's own: a handler it ran in the request, or a dispatch that
    // failed. Those are told to their sender even where the store cannot be reached, since nothing
    // will deliver them again. A completion a bus brought is thrown back instead, for the bus to retry.
    async ValueTask<bool> Settle(
        Guid id,
        CommandReceipt receipt,
        Exception? failure,
        IReadOnlyList<ScryDisclosureEntity>? rows,
        IServiceProvider? services,
        bool own,
        Cancel cancel)
    {
        var held = tracker.Held(id);
        if (mailbox is not { } box ||
            held is {Kept: false})
        {
            return tracker.Finish(id, receipt, failure, rows) is not null;
        }

        ScryStoredCommand? won;
        var by = Attempt(id);
        var outcome = StoredCommands.Write(new CommandOutcome(receipt, rows ?? [], failure?.Message), by);
        var at = box.Now;
        try
        {
            won = await box.Store(services).Finish(id, outcome, at, cancel);
        }
        catch (Exception exception)
            when (own &&
                  held is not null)
        {
            CommandRecorder.StoreFailed("finish", exception);
            var landed = tracker.Finish(id, receipt, failure, rows) is not null;

            // The store still has it down as in flight, and would in the end fail it as never heard
            // of: the outcome its sender was just told is owed to the store, and offered again.
            if (landed &&
                held.Caller is { } sender &&
                HasRoomToOwe())
            {
                lock (owedGate)
                {
                    owed[id] = new(outcome, at, sender, Refused: null);
                }
            }

            return landed;
        }
        catch
        {
            // The store may have finished it and the answer been lost. Whoever reports this command
            // to this node again writes as the same attempt, so a store that did finish it says so.
            lock (owedGate)
            {
                attempts[id] = (by, at);
            }

            throw;
        }

        lock (owedGate)
        {
            attempts.Remove(id);
        }

        if (won is null)
        {
            // Finished already, here or elsewhere, or not kept at all. Where this node still holds it
            // in flight, the outcome that did win is the one it lands.
            if (held is not null)
            {
                await Land(held, services, cancel);
            }

            return false;
        }

        var detail = Once(won, held, receipt, failure, services);
        if (held is not null)
        {
            tracker.Finish(id, receipt, failure, rows, settled: true);
        }
        else if (receipt.Status == CommandStatus.Completed &&
                 detail?.Target is { } target &&
                 schema.TryGetSource(target, out var source))
        {
            // Nobody here holds the command, so nothing lands: the change it made is reported from
            // what the store kept of it.
            Changes.Notify(source.ClrType);
        }

        box.Signal(id, won.Caller);
        return true;
    }

    // What follows a kept command's finishing, done by the one call that finished it in the store.
    CommandDetail? Once(ScryStoredCommand won, CommandRecord? held, CommandReceipt receipt, Exception? failure, IServiceProvider? services)
    {
        CommandDetail detail;
        try
        {
            detail = StoredCommands.ReadDetail(won.Detail);
        }
        catch (Exception exception)
        {
            // Kept by a server whose format this one does not read. It is finished all the same, and
            // its caller is told; what cannot be said is which command it was.
            CommandRecorder.StoreFailed("detail", exception);
            return null;
        }

        var status = receipt.Status;
        var elapsed = mailbox!.Now - won.Accepted;
        if (held is not null)
        {
            elapsed = Stopwatch.GetElapsedTime(held.AcceptedTimestamp);
        }

        CommandRecorder.Handled(detail.Command, status, elapsed);

        // Its sender was told it was pending, so its end is an entry of its own. The store says so
        // for every node; this node's own record says so where the store could not be told.
        if (!won.Pending &&
            held is not {ToldPending: true})
        {
            return detail;
        }

        if ((held?.AuditScopes ?? mailbox.Scopes(services)) is not { } scopes)
        {
            return detail;
        }

        try
        {
            using var scope = scopes.CreateScope();
            string? error = null;
            if (status == CommandStatus.Failed)
            {
                error = failure?.Message ?? receipt.Error;
            }

            Audit(
                scope.ServiceProvider,
                detail.Request,
                status == CommandStatus.Completed ? ScryQueryOutcome.Success : ScryQueryOutcome.Failed,
                status,
                elapsed,
                error,
                staleClient: false);
        }
        catch (Exception exception)
        {
            CommandRecorder.AuditFailed(detail.Command, exception);
        }

        return detail;
    }

    // Lands, on this node, a kept command that the store says has finished: whoever is waiting on it
    // here is handed the outcome the store holds, which is the only one there is.
    async ValueTask Land(CommandRecord record, IServiceProvider? services, Cancel cancel, bool orGone = false)
    {
        if (mailbox is not { } box ||
            record.Caller is not { } caller)
        {
            return;
        }

        var entry = await box.Store(services).Find(record.Id, caller, cancel);
        if (entry is null &&
            orGone)
        {
            // The store kept it, since this node holds it as kept, and has let go of it: it finished,
            // and its outcome went unread for as long as one is kept. Nothing more will be heard.
            tracker.Finish(
                record.Id,
                CommandReceipt.Create(record.Id, CommandStatus.Failed) with
                {
                    Error = "No completion was received."
                },
                settled: true);
            return;
        }

        if (entry is not {Outcome: { } stored})
        {
            return;
        }

        var outcome = StoredCommands.ReadOutcome(stored);
        Exception? failure = null;
        if (outcome.Failure is { } message)
        {
            failure = new(message);
        }

        tracker.Finish(record.Id, outcome.Receipt, failure, outcome.Rows, settled: true);
    }

    // What the mailbox's loop found changed in the store, on any node.
    ValueTask Landed(ScryCommandChange change)
    {
        if (change.State is ScryStoredCommandState.Finished or ScryStoredCommandState.Acknowledged &&
            tracker.Held(change.Id) is {Kept: true} held)
        {
            return Land(held, services: null, Cancel.None);
        }

        return ValueTask.CompletedTask;
    }

    // Keeps an accepted command in the mailbox before it goes anywhere, or refuses it: a command whose
    // outcome could not be kept is not one to start.
    async ValueTask Keep(CommandRecord record, CommandMeta meta, IReadOnlyList<object> keys, bool carried, IServiceProvider services, Cancel cancel)
    {
        var box = mailbox!;
        // language=json
        string? written = null;
        if (meta.Target is not null)
        {
            written = JsonSerializer.Serialize<object[]>([.. keys], ScryJson.Options);
        }

        bool accepted;
        ScryStoredCommand? offered = null;
        try
        {
            var detail = new CommandDetail(record.Request, meta.Target?.Name, written, record.DisclosureKey, carried);
            offered = new(record.Id, record.Caller!, box.Now, StoredCommands.Write(detail));
            accepted = await box.Store(services).Accept(offered, cancel);
        }
        catch (Exception exception)
        {
            tracker.Abandon(record);

            // The store may have kept it all the same, and the answer been lost: a command nobody is
            // handling, which its caller would in the end be told had failed. Taken back, if it is there.
            if (offered is not null &&
                HasRoomToOwe())
            {
                var refusal = CommandReceipt.Create(record.Id, CommandStatus.Failed) with
                {
                    Error = "The command was not accepted."
                };
                lock (owedGate)
                {
                    owed[record.Id] = new(
                        StoredCommands.Write(new CommandOutcome(refusal, [], Failure: null), Guid.NewGuid()),
                        offered.Accepted,
                        offered.Caller,
                        offered);
                }
            }

            if (exception is not OperationCanceledException)
            {
                CommandRecorder.StoreFailed("accept", exception);
            }

            throw;
        }

        if (!accepted)
        {
            tracker.Abandon(record);
            throw new ScryValidationException($"A command with id '{record.Id:D}' has already been sent. Every command needs an id of its own.");
        }

        // Sent again under its id after a refusal and kept this time: no longer one to take back.
        lock (owedGate)
        {
            owed.Remove(record.Id);
        }

        record.Kept = true;
        record.Watch = box.Hold();
        StartSweeping();
    }

    // A kept command that did not finish inside the sync window. Whether it is answered as pending is
    // the store's to say, since that is what every node reads: marked there, its end is audited as an
    // entry of its own by whichever node finishes it; finished there first, it is answered as finished.
    async ValueTask<CommandReceipt> FirstKept(CommandRecord record, IServiceProvider services, Cancel cancel)
    {
        var box = mailbox!;
        var scopes = services.GetService<IServiceScopeFactory>();
        bool marked;
        try
        {
            marked = await box.Store(services).MarkPending(record.Id, Cancel.None);
        }
        catch (Exception exception)
        {
            // Told as pending on this node's word alone: whoever finishes it here still audits its end.
            CommandRecorder.StoreFailed("pending", exception);
            if (tracker.AnswerPending(record, scopes) is { } local)
            {
                return local;
            }

            return await record.Completion;
        }

        if (!marked)
        {
            await Land(record, services, Cancel.None);
            return await record.Completion.WaitAsync(cancel);
        }

        box.Signal(record.Id, record.Caller!);

        // Pending even where it finished in the instant since: the store has it down as told pending,
        // and so its end as a second entry. The final receipt follows at once.
        return tracker.AnswerPending(record, scopes) ?? PendingReceipt(record.Id);
    }

    CommandReceipt PendingReceipt(Guid id) =>
        CommandReceipt.Create(id, CommandStatus.Pending) with
        {
            Stamp = schema.Stamp
        };

    // A command asked for again by id that this node does not hold: another node's, or one accepted
    // before this node last started. Answered from the store, and waited for through it.
    async IAsyncEnumerable<CommandReceipt> Stored(Guid id, IServiceProvider services, string caller, [EnumeratorCancellation] Cancel cancel)
    {
        var box = mailbox!;
        using var listener = box.Await(id);
        await box.Watching(cancel);
        var store = box.Store(services);
        var entry = await store.Find(id, caller, cancel) ??
                    throw new ScryCommandNotFoundException(ScryCommandNotFoundException.CommandMessage);
        if (entry.Outcome is null)
        {
            var pending = PendingReceipt(id);
            await TellReceipt(Subject(entry, null), pending, caller, services, cancel);
            yield return pending;
            while (entry.Outcome is null)
            {
                await listener.Next(within: null, cancel);
                entry = await store.Find(id, caller, cancel) ??
                        throw new ScryCommandNotFoundException(ScryCommandNotFoundException.CommandMessage);
            }
        }

        var outcome = StoredCommands.ReadOutcome(entry.Outcome.Value);
        var final = outcome.Receipt with
        {
            Stamp = schema.Stamp
        };
        await TellReceipt(Subject(entry, outcome), final, caller, services, cancel);
        yield return final;
    }

    ReceiptSubject Subject(ScryStoredCommand entry, CommandOutcome? outcome) =>
        Subject(StoredCommands.ReadDetail(entry.Detail), outcome);

    ReceiptSubject Subject(CommandDetail detail, CommandOutcome? outcome)
    {
        ScrySource? target = null;
        if (detail.Target is { } name &&
            schema.TryGetSource(name, out var source))
        {
            target = source;
        }

        return new(detail.Request, target, detail.Target, detail.DisclosureKey, outcome?.Rows ?? []);
    }

    /// <summary>
    /// A caller's command mailbox, for as long as it is read: first everything the server is keeping
    /// for them that is due to be told, then each change as it happens. What a client follows to learn
    /// how a command ended wherever it was sent from — another tab, another machine, before a restart.
    /// The programmatic form of the mailbox endpoint, for a transport other than HTTP.
    /// </summary>
    /// <param name="services">The request's services, as <see cref="Receipt"/> takes them.</param>
    /// <param name="caller">
    /// Who is asking, as the transport authenticated them: whose mailbox is read. A mailbox is
    /// addressed by this and nothing else, so it has to name one person and go on naming them.
    /// </param>
    /// <param name="cancel">Stops reading.</param>
    /// <remarks>
    /// <para>
    /// An entry is due where its sender was told it is pending, or where it finished
    /// <see cref="ScryCommandMailboxOptions.Grace"/> ago and nobody has acknowledged it. The first rule
    /// is what shows a command still being handled to every client; the second gives the client that
    /// sent a command, and was answered with its outcome, time to acknowledge it before the caller's
    /// other clients are told.
    /// </para>
    /// <para>
    /// Refuses a caller it cannot name with <see cref="ScryPermissionException"/>, and one client more
    /// than <see cref="ScryCommandMailboxOptions.MaxReadersPerCaller"/> with
    /// <see cref="ScryCommandLimitException"/>, both from the first <c>MoveNextAsync</c>.
    /// </para>
    /// </remarks>
    public async IAsyncEnumerable<CommandMailbox> Mailbox(IServiceProvider services, string? caller, [EnumeratorCancellation] Cancel cancel = default)
    {
        var box = RequireMailbox();
        var reader = RequireCaller(caller);
        using var listener = box.Read(reader);
        await box.Watching(cancel);
        var store = box.Store(services);
        var settings = box.Settings;

        // What this reader has been told of, by id: the version it was told at, and the entry, so one
        // that leaves the mailbox can be named as gone.
        Dictionary<Guid, (long Version, CommandMailboxEntry Entry)> told = [];

        // Finished entries not yet due, by when they will be.
        Dictionary<Guid, DateTimeOffset> later = [];

        List<CommandMailboxEntry> entries = [];
        foreach (var entry in await store.Waiting(reader, settings.MaxPerCaller, cancel))
        {
            if (await Due(entry, told, later, reader, services, cancel) is { } due)
            {
                entries.Add(due);
            }
        }

        CommandRecorder.MailboxDelivered(entries.Count);
        yield return CommandMailbox.Create(entries, whole: true, schema.Stamp);
        while (true)
        {
            TimeSpan? within = null;
            if (later.Count > 0)
            {
                within = later.Values.Min() - box.Now;
                if (within < TimeSpan.Zero)
                {
                    within = TimeSpan.Zero;
                }
            }

            var ids = await listener.Next(within, cancel);
            var now = box.Now;
            foreach (var (id, at) in later)
            {
                if (at <= now)
                {
                    ids.Add(id);
                }
            }

            entries = [];
            foreach (var id in ids)
            {
                later.Remove(id);
                var entry = await store.Find(id, reader, cancel);
                if (entry is null or {Acknowledged: not null})
                {
                    // Acknowledged by a client of this caller, or given up on: gone from the mailbox,
                    // which a reader that was shown it is told.
                    if (told.Remove(id, out var shown))
                    {
                        entries.Add(
                            new(id, shown.Entry.Command, shown.Entry.Accepted)
                            {
                                Acknowledged = true
                            });
                    }

                    continue;
                }

                if (await Due(entry, told, later, reader, services, cancel) is { } due)
                {
                    entries.Add(due);
                }
            }

            if (entries.Count == 0)
            {
                continue;
            }

            CommandRecorder.MailboxDelivered(entries.Count(_ => _.Receipt is not null));
            yield return CommandMailbox.Create(entries, whole: false, schema.Stamp);
        }
    }

    /// <summary>
    /// A caller's command mailbox as it stands, read once: for a transport with no stream to hold open.
    /// Whatever is unacknowledged is answered again by the next read.
    /// </summary>
    public async Task<CommandMailbox> ReadMailbox(IServiceProvider services, string? caller, Cancel cancel = default)
    {
        var box = RequireMailbox();
        var reader = RequireCaller(caller);
        Dictionary<Guid, (long Version, CommandMailboxEntry Entry)> told = [];
        Dictionary<Guid, DateTimeOffset> later = [];
        List<CommandMailboxEntry> entries = [];
        foreach (var entry in await box.Store(services).Waiting(reader, box.Settings.MaxPerCaller, cancel))
        {
            if (await Due(entry, told, later, reader, services, cancel) is { } due)
            {
                entries.Add(due);
            }
        }

        CommandRecorder.MailboxDelivered(entries.Count);
        return CommandMailbox.Create(entries, whole: true, schema.Stamp);
    }

    // One stored command as a reader is to be told of it now, put on record first; or null where it is
    // not due, or the reader was already told of it as it stands.
    async ValueTask<CommandMailboxEntry?> Due(
        ScryStoredCommand entry,
        Dictionary<Guid, (long Version, CommandMailboxEntry Entry)> told,
        Dictionary<Guid, DateTimeOffset> later,
        string caller,
        IServiceProvider services,
        Cancel cancel)
    {
        if (entry.Acknowledged is not null)
        {
            return null;
        }

        if (!entry.Pending)
        {
            // Not answered pending: its sender has, or is about to have, its outcome, and is given
            // the grace to say so before anyone else is told.
            if (entry.Finished is not { } finished)
            {
                return null;
            }

            var due = finished + mailbox!.Settings.Grace;
            if (due > mailbox.Now)
            {
                later[entry.Id] = due;
                return null;
            }
        }

        if (told.TryGetValue(entry.Id, out var shown) &&
            shown.Version >= entry.Version)
        {
            return null;
        }

        CommandDetail detail;
        CommandOutcome? outcome = null;
        try
        {
            detail = StoredCommands.ReadDetail(entry.Detail);
            if (entry.Outcome is { } stored)
            {
                outcome = StoredCommands.ReadOutcome(stored);
            }
        }
        catch (Exception exception)
        {
            // Kept in a format this server does not read: left for a node that does, or to expire.
            CommandRecorder.StoreFailed("read", exception);
            return null;
        }

        var receipt = PendingReceipt(entry.Id);
        if (outcome is not null)
        {
            receipt = outcome.Receipt with
            {
                Stamp = schema.Stamp
            };
        }

        await TellReceipt(Subject(detail, outcome), receipt, caller, services, cancel);
        var written = new CommandMailboxEntry(entry.Id, detail.Command, entry.Accepted)
        {
            Target = detail.Target,
            Keys = StoredCommands.Keys(detail.Keys),
            Payload = detail.Request.Payload,
            Receipt = receipt
        };
        told[entry.Id] = (entry.Version, written);
        return written;
    }

    /// <summary>
    /// Records that the outcomes of these commands reached a client of <paramref name="caller"/>, so
    /// they are not told again. Answers how many it marked: an id that is not this caller's, has not
    /// finished, is not kept, or was acknowledged already changes nothing.
    /// </summary>
    public async Task<int> AcknowledgeCommands(CommandAcknowledgement request, IServiceProvider services, string? caller, Cancel cancel = default)
    {
        var box = RequireMailbox();
        if (request.Version is < 1 or > CommandRequest.CurrentVersion)
        {
            throw new ScryValidationException($"Unsupported acknowledgement version {request.Version}; this server supports up to {CommandRequest.CurrentVersion}.");
        }

        if (request.Ids is null ||
            request.Ids.Count > maxAcknowledged)
        {
            throw new ScryValidationException($"An acknowledgement names at most {maxAcknowledged} commands.");
        }

        var reader = RequireCaller(caller);
        if (request.Ids.Count == 0)
        {
            return 0;
        }

        var marked = await box.Store(services).Acknowledge(reader, request.Ids, box.Now, cancel);
        foreach (var id in request.Ids)
        {
            box.Signal(id, reader);
        }

        CommandRecorder.MailboxAcknowledged(marked);
        return marked;
    }

    CommandMailboxRuntime RequireMailbox() =>
        mailbox ??
        throw new InvalidOperationException($"The command mailbox is off. Turn it on with ScryOptions.{nameof(ScryOptions.UseCommandMailbox)}.");

    static string RequireCaller(string? caller) =>
        caller ??
        throw new ScryPermissionException("A command mailbox belongs to a caller, and this request has none: sign in to read one.");

    /// <summary>
    /// Lets go of what the mailbox has kept long enough, and fails the commands in flight for too long
    /// for anything to still be coming. Run on a timer by every node; any one of them doing it is enough.
    /// </summary>
    internal async Task SweepMailbox(IServiceProvider? services = null, Cancel cancel = default)
    {
        if (mailbox is not { } box)
        {
            return;
        }

        await Repay(box, services, cancel);
        var now = box.Now;

        // A finish nobody reported again: by now the store's sweep has settled the command its own way.
        lock (owedGate)
        {
            foreach (var (id, made) in attempts.ToList())
            {
                if (made.At < now - options.CommandRetention * 12)
                {
                    attempts.Remove(id);
                }
            }
        }

        var expired = await box.Store(services).Expire(
            new(
                now - options.CommandRetention,
                now - box.Settings.Retention,
                now - options.CommandRetention * 12,
                box.Settings.MaxPerCaller),
            cancel);
        if (expired.Abandoned > 0)
        {
            CommandRecorder.MailboxAbandoned(expired.Abandoned);
        }

        foreach (var id in expired.Overdue)
        {
            // Finished here, and only the store has yet to hear: not one to fail.
            lock (owedGate)
            {
                if (owed.ContainsKey(id))
                {
                    continue;
                }
            }

            await Settle(
                id,
                CommandReceipt.Create(id, CommandStatus.Failed) with
                {
                    Error = "No completion was received."
                },
                failure: null,
                rows: null,
                services,
                own: false,
                cancel);
        }

        await Reland(services, cancel);
    }

    // Offers the store, again, each outcome this node told its sender and could not write there.
    async ValueTask Repay(CommandMailboxRuntime box, IServiceProvider? services, Cancel cancel)
    {
        KeyValuePair<Guid, OwedOutcome>[] owing;
        lock (owedGate)
        {
            owing = [.. owed];
        }

        foreach (var (id, outcome) in owing)
        {
            try
            {
                // What follows a finish was done when its sender was told. Null from the store is one
                // that finished it some other way first, which stands.
                var store = box.Store(services);
                if (outcome.Refused is { } refused)
                {
                    await TakeBack(store, refused, outcome, box.Now, cancel);
                }
                else if (await store.Finish(id, outcome.Outcome, outcome.At, cancel) is not null)
                {
                    box.Signal(id, outcome.Caller);
                }
            }
            catch (Exception exception)
                when (exception is not OperationCanceledException)
            {
                CommandRecorder.StoreFailed("finish", exception);
                continue;
            }

            lock (owedGate)
            {
                owed.Remove(id);
            }
        }
    }

    // Takes back a command the store kept while its accept was reported as failed: finished as never
    // accepted, and acknowledged, so that no client is told of it and its sender, asking by id, is
    // told the truth. Only the very entry that was offered: the same id sent again and kept, here or
    // on another node, is somebody's command.
    static async ValueTask TakeBack(IScryCommandStore store, ScryStoredCommand refused, OwedOutcome outcome, DateTimeOffset now, Cancel cancel)
    {
        if (await store.Find(refused.Id, refused.Caller, cancel) is not {Finished: null} kept ||
            kept.Accepted != refused.Accepted ||
            !kept.Detail.Span.SequenceEqual(refused.Detail.Span))
        {
            return;
        }

        await store.Finish(refused.Id, outcome.Outcome, now, cancel);
        await store.Acknowledge(refused.Caller, [refused.Id], now, cancel);
    }

    // Asks the store about every kept command still in flight here. The loop that hears of another
    // node's finish tries once to land it, and a command accepted as the loop started may have
    // finished before its first read: either would leave a sender waiting on this node for ever.
    async ValueTask Reland(IServiceProvider? services, Cancel cancel)
    {
        foreach (var record in tracker.KeptInFlight())
        {
            try
            {
                await Land(record, services, cancel, orGone: true);
            }
            catch (Exception exception)
                when (exception is not OperationCanceledException)
            {
                CommandRecorder.StoreFailed("land", exception);
            }
        }
    }

    // One loop for the life of the processor, started when the host is ready or by the first kept
    // command, whichever comes first.
    void StartSweeping()
    {
        if (mailbox is null ||
            Interlocked.Exchange(ref sweeping, 1) != 0)
        {
            return;
        }

        var interval = options.CommandRetention < TimeSpan.FromMinutes(1) ? options.CommandRetention : TimeSpan.FromMinutes(1);
        _ = SweepLoop(new(this), interval);
    }

    // Holds the processor weakly, as the tracker's loop holds the tracker, and for its reason.
    static async Task SweepLoop(WeakReference<ScryProcessor> held, TimeSpan interval)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync() &&
               await Sweep(held))
        {
        }
    }

    static async Task<bool> Sweep(WeakReference<ScryProcessor> held)
    {
        if (!held.TryGetTarget(out var processor))
        {
            return false;
        }

        try
        {
            await processor.SweepMailbox();
        }
        catch (Exception exception)
        {
            CommandRecorder.StoreFailed("expire", exception);
        }

        return true;
    }
}

/// <summary>
/// An outcome told to its sender that the mailbox's store has yet to be given. <c>Refused</c> is the
/// command as it was offered to the store, where the outcome is that it was never accepted: the store
/// threw as it was asked to keep it, and may have kept it.
/// </summary>
readonly record struct OwedOutcome(ReadOnlyMemory<byte> Outcome, DateTimeOffset At, string Caller, ScryStoredCommand? Refused);

/// <summary>
/// What a receipt is recorded as being about: the command, and the row it was sent against. Made from
/// a command this node holds, or from one the mailbox's store kept.
/// </summary>
readonly record struct ReceiptSubject(
    CommandRequest Request,
    ScrySource? Target,
    string? TargetName,
    [Json] string? DisclosureKey,
    IReadOnlyList<ScryDisclosureEntity> Rows)
{
    public static ReceiptSubject Of(CommandRecord record) =>
        new(record.Request, record.Meta.Target, record.Meta.Target?.Name, record.DisclosureKey, record.ResultRows);
}
