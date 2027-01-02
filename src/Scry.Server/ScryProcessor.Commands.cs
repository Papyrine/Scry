namespace Scry;

public sealed partial class ScryProcessor
{
    CommandTracker tracker = null!;
    CommandBinder binder = null!;

    void InitializeCommands()
    {
        tracker = new(options, schema.Stamp, Finished);
        binder = new(schema.Commands);
        MaxCommandBodyBytes = LargestBody();
        InitializeMailbox();
    }

    /// <summary>
    /// The largest body a command and its files could need, or null where no command takes a file: the
    /// command, the files of the one that takes most, and the framing between them.
    /// </summary>
    internal long? MaxCommandBodyBytes { get; private set; }

    // What a body may spend on its boundaries and the headers of its parts. Each part's headers are
    // bounded by the reader at a quarter of this, and are some hundred bytes as the clients write them.
    const int framingBytes = 64 * 1024;

    long? LargestBody()
    {
        var files = schema.Commands
            .Where(_ => _.Files.Count > 0)
            .Select(_ => _.Files.Sum(file => file.MaxBytes))
            .ToList();
        if (files.Count == 0)
        {
            return null;
        }

        return files.Max() + options.MaxCommandBytes + framingBytes;
    }

    /// <summary>How many commands are in flight on this processor: accepted and not yet finished.</summary>
    public int PendingCommands => tracker.Pending;

    /// <summary>Sends a command without a service provider: its policies are constructed, and nothing is resolved.</summary>
    public IAsyncEnumerable<CommandReceipt> SendCommand(CommandRequest request, DbContext data, Cancel cancel = default) =>
        SendCommand(request, data, EmptyServiceProvider.Instance, new HeaderDictionary(), caller: null, cancel);

    /// <summary>
    /// Sends a command, answering with its receipts. A command handled here is handled before the first
    /// receipt, which is its outcome. One a dispatcher carries is answered with the final receipt alone
    /// where it finished within <see cref="ScryOptions.CommandSyncWindow"/>, and otherwise with a pending
    /// one at once and the final one when it lands. The programmatic form of the command endpoint, for
    /// a transport other than HTTP.
    /// </summary>
    /// <param name="request">The command: its name, the id the client gave it, and its payload.</param>
    /// <param name="data">
    /// The context the target is read through. A handler writes through the one
    /// <paramref name="services"/> resolves, which in a request's scope is this one.
    /// </param>
    /// <param name="services">
    /// The services of the request that sent the command: what its policies, its auditors, its handler
    /// and the context the handler writes through are resolved from.
    /// </param>
    /// <param name="requestHeaders">Exposed to the command's policy and the target's row policies.</param>
    /// <param name="caller">
    /// Who is asking — the authenticated identity, never something the caller supplied. Counted against
    /// <see cref="ScryOptions.MaxPendingCommandsPerCaller"/>, handed to the handler, and the only caller a
    /// pending command's outcome is given to again.
    /// </param>
    /// <param name="cancel">
    /// Stops a command being handled here, which then fails: the request that sent it has ended. Stops
    /// only the waiting for one a dispatcher carries, which is its worker's once handed on.
    /// </param>
    /// <remarks>
    /// <para>
    /// Everything a command can be refused for throws from the first <c>MoveNextAsync</c>, before anything
    /// is dispatched — a malformed payload or unknown command as <see cref="ScryValidationException"/>, a
    /// server its <see cref="IReadOnlyPolicy"/> says is read-only as <see cref="ScryReadOnlyException"/>, a
    /// caller the policy refuses outright as <see cref="ScryPermissionException"/>, a target that is not
    /// there for the caller as <see cref="ScryCommandNotFoundException"/>, a target the caller can read
    /// and a policy that says why refuses as <see cref="ScryCommandRefusedException"/>, a payload an
    /// <see cref="ICommandPayloadPolicy{TCommand}"/> refuses as <see cref="ScryPermissionException"/>, one command too many as
    /// <see cref="ScryCommandLimitException"/> — so a transport can answer each with a status.
    /// </para>
    /// <para>
    /// The context is resolved by the caller here, so a <see cref="ICommandTransaction"/> begins after
    /// it. A transport whose transaction has to begin first sends through
    /// <see cref="SendCommand(CommandRequest, IServiceProvider, IHeaderDictionary, string?, Cancel)"/>.
    /// </para>
    /// </remarks>
    public IAsyncEnumerable<CommandReceipt> SendCommand(
        CommandRequest request,
        DbContext data,
        IServiceProvider services,
        IHeaderDictionary requestHeaders,
        string? caller = null,
        Cancel cancel = default) =>
        Send(request, data, services, requestHeaders, caller, files: null, cancel);

    /// <summary>
    /// The same, resolving the context the target is read through from <paramref name="services"/>,
    /// once the host's <see cref="ICommandTransaction"/>, where it has one, has begun. What a transport
    /// over the request's services sends through.
    /// </summary>
    public IAsyncEnumerable<CommandReceipt> SendCommand(
        CommandRequest request,
        IServiceProvider services,
        IHeaderDictionary requestHeaders,
        string? caller = null,
        Cancel cancel = default) =>
        Send(request, data: null, services, requestHeaders, caller, files: null, cancel);

    /// <summary>
    /// The same, with the files that follow the command in the request that sent it. A transport with
    /// no way to carry one sends through the others, and a command describing a file is refused there.
    /// </summary>
    internal IAsyncEnumerable<CommandReceipt> SendCommand(
        CommandRequest request,
        IServiceProvider services,
        IHeaderDictionary requestHeaders,
        string? caller,
        CommandFiles? files,
        Cancel cancel) =>
        Send(request, data: null, services, requestHeaders, caller, files, cancel);

    async IAsyncEnumerable<CommandReceipt> Send(
        CommandRequest request,
        DbContext? data,
        IServiceProvider services,
        IHeaderDictionary requestHeaders,
        string? caller,
        CommandFiles? files,
        [EnumeratorCancellation] Cancel cancel)
    {
        var started = Stopwatch.GetTimestamp();
        var activity = CommandRecorder.Start(request.Command);
        CommandRecord record;
        try
        {
            record = await Accept(request, data, services, requestHeaders, caller, files, cancel);
        }
        catch (Exception exception)
        {
            // A refusal that shows values of its row was put on record before it is told, as an answer
            // is: released once the auditors have had it, and withdrawn where one failed.
            var recorded = (exception as ScryCommandRefusedException)?.Disclosure;
            try
            {
                Refused(request, exception, started, activity, services);
                recorded?.Released();
            }
            finally
            {
                if (recorded is not null)
                {
                    await recorded.DisposeAsync();
                }
            }

            throw;
        }

        var first = await FirstReceipt(record, services, cancel);
        var outcome = first.Status switch
        {
            CommandStatus.Completed => "completed",
            CommandStatus.Failed => "failed",
            _ => "pending"
        };

        // The caller left before it was answered. Nothing is sent, so nothing is disclosed, but the
        // accepted command is audited as it stood and its activity closed before the cancellation
        // is surfaced.
        if (cancel.IsCancellationRequested)
        {
            CommandRecorder.Answered(activity, request.Command, outcome, Stopwatch.GetElapsedTime(started), first.Error);
            Audit(services, request, first.Status == CommandStatus.Failed ? ScryQueryOutcome.Failed : ScryQueryOutcome.Success, first.Status, Stopwatch.GetElapsedTime(started), Error(record, first), staleClient: false);
            cancel.ThrowIfCancellationRequested();
        }

        // On record before it is handed on, like every answer. The command has been accepted, and has
        // finished or runs to its end whatever happens here: what a sink that refuses costs is being
        // told how it stood, and the caller can ask again by id.
        DisclosureCapture? capture;
        try
        {
            capture = await DiscloseReceipt(record, first, caller, services, cancel);
        }
        catch (Exception exception)
        {
            CommandRecorder.Answered(activity, request.Command, "failed", Stopwatch.GetElapsedTime(started), exception.Message);
            Audit(services, request, ScryQueryOutcome.Failed, first.Status, Stopwatch.GetElapsedTime(started), exception.Message, staleClient: false);
            throw;
        }

        // Reported, and only then released, as a query's answer is: an auditor that throws fails the
        // answer, and the capture, disposed unreleased, withdraws the record — which would otherwise
        // say the caller was handed a receipt it never got.
        try
        {
            CommandRecorder.Answered(activity, request.Command, outcome, Stopwatch.GetElapsedTime(started), first.Error);
            Audit(services, request, first.Status == CommandStatus.Failed ? ScryQueryOutcome.Failed : ScryQueryOutcome.Success, first.Status, Stopwatch.GetElapsedTime(started), Error(record, first), staleClient: false);
            capture?.Released();
        }
        finally
        {
            if (capture is not null)
            {
                await capture.DisposeAsync();
            }
        }

        yield return first;
        if (first.Status != CommandStatus.Pending)
        {
            yield break;
        }

        var landed = await record.Completion.WaitAsync(cancel);
        await TellReceipt(record, landed, caller, services, cancel);
        yield return landed;
    }

    /// <summary>
    /// A command already sent, asked for again by its id — after a stream was cut, or ended to bound its
    /// lifetime. Answers as <see cref="SendCommand(CommandRequest, DbContext, IServiceProvider, IHeaderDictionary, string?, Cancel)"/>
    /// does: the final receipt alone, or a pending one and then the final one.
    /// </summary>
    /// <param name="id">The id the command was sent with.</param>
    /// <param name="services">
    /// The request's services: what the disclosure audit resolves who is asking, and on whose behalf,
    /// from, where <paramref name="caller"/> does not say.
    /// </param>
    /// <param name="caller">Who is asking, as the transport authenticated them. Only the caller that sent the command is answered.</param>
    /// <param name="cancel">Stops waiting. Never stops the command.</param>
    /// <remarks>
    /// Only for the caller that sent it: anyone else — and an id this node does not hold, whether it never
    /// was, was pruned, or was sent to another node — is answered alike, with
    /// <see cref="ScryCommandNotFoundException"/>.
    /// </remarks>
    public async IAsyncEnumerable<CommandReceipt> Receipt(Guid id, IServiceProvider services, string? caller = null, [EnumeratorCancellation] Cancel cancel = default)
    {
        var record = tracker.Find(id, caller);
        if (record is null)
        {
            // Not this node's. Where the host keeps a mailbox it may be another node's, or one this
            // node accepted before it last started: the store answers for both.
            if (mailbox is null ||
                caller is null)
            {
                throw new ScryCommandNotFoundException(ScryCommandNotFoundException.CommandMessage);
            }

            await foreach (var stored in Stored(id, services, caller, cancel))
            {
                yield return stored;
            }

            yield break;
        }

        var current = record.Current;

        // Asked for again is told again, and each telling is one more time the caller was sent it,
        // recorded under whoever the transport named — or, where it named nobody, whoever the request's
        // services say is asking, as the first telling was.
        await TellReceipt(record, current, caller, services, cancel);
        yield return current;
        if (current.Status != CommandStatus.Pending)
        {
            yield break;
        }

        var landed = await record.Completion.WaitAsync(cancel);
        await TellReceipt(record, landed, caller, services, cancel);
        yield return landed;
    }

    /// <summary>
    /// The commands this caller may send at all: every command this host serves whose policy allows
    /// them. Advisory — each command is decided again when it is sent.
    /// </summary>
    public CommandCapabilities Capabilities(DbContext data, IServiceProvider services, IHeaderDictionary requestHeaders) =>
        Capabilities(data, services, requestHeaders, caller: null);

    /// <summary>
    /// The same, saying who is asking: what the disclosure audit records the answer under, where it
    /// is on. A transport that knows its caller says so; one that passes null leaves it to
    /// <see cref="ScryDisclosureOptions.Caller"/>.
    /// </summary>
    public CommandCapabilities Capabilities(DbContext data, IServiceProvider services, IHeaderDictionary requestHeaders, string? caller) =>
        Capabilities(data, services, requestHeaders, caller, withCommands: true);

    /// <summary>
    /// The same, leaving the commands out where <paramref name="withCommands"/> is false: for a
    /// transport whose caller may read but not send, which is answered the capabilities alone, and
    /// recorded as answered them alone.
    /// </summary>
    internal CommandCapabilities Capabilities(DbContext data, IServiceProvider services, IHeaderDictionary requestHeaders, string? caller, bool withCommands)
    {
        // Commands off and no capability: nothing to decide.
        var servesCommands = withCommands &&
                             options.MaxPendingCommands > 0;
        if (!servesCommands &&
            !schema.Capabilities.Any())
        {
            return CommandCapabilities.Create([], schema.Stamp);
        }

        var context = new ScryPolicyContext(services, data, requestHeaders, new HeaderDictionary());
        var decided = new List<(string Name, CallerDecision Decision)>();

        // Commands off: none is served, so none is listed, sendable or refused — and there is nothing for
        // the server to be read-only about.
        string? readOnly = null;
        if (servesCommands)
        {
            // Asked once, as a query asks it: one answer for every command it decides.
            if (options.ReadOnlyPolicy is { } gate)
            {
                readOnly = ReadOnlyPolicy.Reason(gate, context);
            }

            foreach (var command in schema.Commands)
            {
                var decision = command switch
                {
                    {Available: false} => new(false, null),
                    {ReadOnly: not null} when readOnly is not null => new(false, readOnly),
                    {Policy: { } policy} => CommandPolicy.Caller(policy, command.ClrType, context),
                    _ => new(true, null)
                };
                decided.Add((command.Name, decision));

                // A client deployed before a rename asks by the name it was built with, and the document
                // carries no word of who is asking: so a renamed command is listed under each name.
                foreach (var previous in command.PreviousNames)
                {
                    decided.Add((previous, decision));
                }
            }
        }

        // A capability is decided whether commands are on or not: it sends nothing.
        foreach (var capability in schema.Capabilities)
        {
            var decision = CapabilityPolicy.Caller(capability.Policy, capability.ClrType, context);
            decided.Add((capability.Name, decision));
            foreach (var previous in capability.PreviousNames)
            {
                decided.Add((previous, decision));
            }
        }

        var allowed = new List<string>();
        var refused = new List<CommandRefusal>();

        // One list in name order: a capability and a command share one set of names.
        foreach (var (name, decision) in decided.OrderBy(_ => _.Name, StringComparer.Ordinal))
        {
            if (decision.Allowed)
            {
                allowed.Add(name);
            }
            else
            {
                refused.Add(new(name, Shown(decision.Reason ?? options.DefaultRefusal)));
            }
        }

        var capabilities = CommandCapabilities.Create(allowed, schema.Stamp, refused, readOnly);

        // Said only to a caller that has one to read: a mailbox is kept under a caller's name.
        if (mailbox is not null &&
            servesCommands &&
            caller is not null)
        {
            capabilities = capabilities with
            {
                Mailbox = true
            };
        }

        if (disclosure is null)
        {
            return capabilities;
        }

        // What a caller may do is something about the caller, decided by policies that read the
        // request: who was told it is recorded as any other answer is.
        using var capture = disclosure.Begin(request: null, source: "", caller, services);
        capture.Begin(ScryDisclosureKind.Capabilities);
        capture.AddUnit(ScryDisclosureContentKind.Capabilities, ScryJson.SerializeToUtf8(capabilities));
        capture.Commit();
        capture.Released();
        return capabilities;
    }

    /// <summary>
    /// Reports that a command finished. What a dispatcher calls when the other end says the handler ran;
    /// the in-process one calls it too. False where the command is not one this processor holds in
    /// flight — unknown, already finished, or pruned — which a redelivered completion is.
    /// </summary>
    /// <param name="id">The command's id, as the envelope carried it.</param>
    /// <param name="result">What the handler answered with, as JSON, or null for a command with no result.</param>
    public bool CompleteCommand(Guid id, JsonElement? result = null) =>
        CompleteCommand(id, result, []);

    /// <summary>
    /// The same, with the rows the handler said its result was made from: what a dispatcher passes on
    /// from the other end, read with <see cref="ScryDisclosureRow.Parse"/>. Where the disclosure audit
    /// is on, the receipt carrying the result is recorded as carrying them.
    /// </summary>
    /// <param name="id">The command's id, as the envelope carried it.</param>
    /// <param name="result">What the handler answered with, as JSON, or null for a command with no result.</param>
    /// <param name="rows">
    /// The rows the result holds anything of, beyond the row the command was sent against. A row of a
    /// source the host left out of the record is dropped.
    /// </param>
    /// <remarks>
    /// Where the host keeps a command mailbox this asks its store, and waits for it: a caller that can
    /// await calls <see cref="CompleteCommandAsync(Guid, JsonElement?, IReadOnlyList{ScryDisclosureRow}, IServiceProvider?, Cancel)"/>.
    /// </remarks>
    public bool CompleteCommand(Guid id, JsonElement? result, IReadOnlyList<ScryDisclosureRow> rows) =>
        Sync(CompleteCommandAsync(id, result, rows, cancel: Cancel.None));

    // With no mailbox a command finishes without waiting on anything, and this returns what it did.
    static bool Sync(ValueTask<bool> settled)
    {
        if (settled.IsCompletedSuccessfully)
        {
            return settled.Result;
        }

        return settled.AsTask().GetAwaiter().GetResult();
    }

    // The rows a result was made from as the record names them: by the top of the source's hierarchy,
    // as a query of the row is recorded, and without those of a source left out of the record. A name
    // the schema does not know is kept as given: the host may be naming a row of something Scry never
    // serves, and the record still answers who received it.
    List<ScryDisclosureEntity>? ResultRows(IReadOnlyList<ScryDisclosureRow> rows)
    {
        if (disclosure is null ||
            rows.Count == 0)
        {
            return null;
        }

        var settings = disclosure.Settings;
        var named = new List<ScryDisclosureEntity>(rows.Count);
        foreach (var row in rows)
        {
            var type = row.ClrType;
            if (type is null &&
                schema.TryGetSource(row.Source, out var known))
            {
                type = known.ClrType;
            }

            var source = row.Source;
            if (type is not null)
            {
                if (settings.Excludes(type))
                {
                    continue;
                }

                source = DisclosurePlanner.SourceName(schema, type);
            }

            named.Add(
                new(Ordinal: 0, Slot: 0, source, ScryDisclosureEntity.KeyOf(row.Key), Via: "result")
                {
                    Version = row.Version
                });
        }

        return named;
    }

    /// <summary>
    /// Reports that a command failed, with the message its sender is shown. Say only what a caller may
    /// read — the real failure belongs in a log — since this is exactly what reaches the client.
    /// </summary>
    public bool FailCommand(Guid id, string message) =>
        Sync(FailCommandAsync(id, message, cancel: Cancel.None));

    ValueTask<bool> Fail(Guid id, string message, Exception? failure, IReadOnlyList<CommandError>? errors, IServiceProvider? services, bool own, Cancel cancel) =>
        Settle(
            id,
            CommandReceipt.Create(id, CommandStatus.Failed) with
            {
                Error = Shown(message),
                Errors = errors
            },
            failure,
            rows: null,
            services,
            own,
            cancel);

    // A failure of this node's own making — a handler it ran, a dispatch that threw — which is told to
    // its sender whatever becomes of the request, or of the mailbox's store.
    ValueTask<bool> FailOwn(Guid id, string message, Exception? failure, IServiceProvider services, IReadOnlyList<CommandError>? errors = null) =>
        Fail(id, message, failure, errors, services, own: true, Cancel.None);

    // A handler's own failure, with its errors where it gave some. One naming a member the sender never
    // set is a mistake in the handler, answered as any other mistake is: with the fixed message, the real
    // reason kept for the audit trail.
    async ValueTask FailWith(CommandMeta meta, Guid id, ScryCommandException exception, IServiceProvider services)
    {
        IReadOnlyList<CommandError>? errors;
        try
        {
            errors = CommandErrors.Checked(meta, exception.Errors, $"The handler of '{meta.Name}'");
        }
        catch (InvalidOperationException mistake)
        {
            await FailOwn(id, "Command execution failed.", new InvalidOperationException(mistake.Message, exception), services);
            return;
        }

        await FailOwn(id, exception.Message, exception, services, errors);
    }

    // A message a client is shown, cut to the length a client is shown.
    static string Shown(string message)
    {
        if (message.Length <= ScryCommandException.MaxMessageLength)
        {
            return message;
        }

        return string.Concat(message.AsSpan(0, ScryCommandException.MaxMessageLength), "…");
    }

    // Everything before a command is in flight, and — where it is handled in its request — the handling
    // too, inside the host's transaction where it has one: begun before the context is first resolved
    // here, and ended before the command is answered, whether it was refused, failed or completed.
    async Task<CommandRecord> Accept(
        CommandRequest request,
        DbContext? data,
        IServiceProvider services,
        IHeaderDictionary requestHeaders,
        string? caller,
        CommandFiles? files,
        Cancel cancel)
    {
        if (options.MaxPendingCommands <= 0)
        {
            throw new InvalidOperationException($"Commands are off: ScryOptions.{nameof(options.MaxPendingCommands)} is zero. Set it to how many commands this server may have in flight at once.");
        }

        await using var transaction = await CommandTransactionScope.Begin(options, services, cancel);
        data ??= (DbContext) services.GetRequiredService(options.ContextType);
        return await Admit(request, data, services, requestHeaders, caller, files, transaction, cancel);
    }

    // Read, bound, authorized, its target found, accepted and handed on. Throws for every refusal, which
    // the caller records.
    async Task<CommandRecord> Admit(
        CommandRequest request,
        DbContext data,
        IServiceProvider services,
        IHeaderDictionary requestHeaders,
        string? caller,
        CommandFiles? files,
        CommandTransactionScope? transaction,
        Cancel cancel)
    {
        var drifted = request.Stamp is { } stamp && stamp != schema.Stamp;
        try
        {
            if (request.Version is < 1 or > CommandRequest.CurrentVersion)
            {
                throw new ScryValidationException($"Unsupported command request version {request.Version}; this server supports up to {CommandRequest.CurrentVersion}.");
            }

            if (!schema.TryGetCommand(request.Command, out var meta))
            {
                throw new ScryValidationException($"Unknown command '{request.Command}'.");
            }

            if (!meta.Available)
            {
                throw new ScryValidationException($"Command '{meta.Name}' is not available on this server.");
            }

            // A server that takes no commands right now says so to every caller alike, before anything
            // about the caller or the command is asked: nothing is told but what everyone is told.
            var context = new ScryPolicyContext(services, data, requestHeaders, new HeaderDictionary());
            if (meta.ReadOnly is { } gate &&
                ReadOnlyPolicy.Reason(gate, context) is { } readOnly)
            {
                throw new ScryReadOnlyException(readOnly);
            }

            tracker.EnsureRoom(caller);

            // The policy is asked before the payload is read, as it says it is: a caller it refuses is
            // told so and nothing else — not what the binder would have made of its payload, which a
            // denied caller has no business learning, and which would cost a bind per attempt.
            if (meta.Policy is { } policy &&
                CommandPolicy.Caller(policy, meta.ClrType, context) is {Allowed: false} refused)
            {
                // A reason is about the caller, written by the host: told as written. A plain policy
                // gives none, so it is told the server's default, as WhyNot{Command} and the
                // capabilities read already said it.
                throw new ScryPermissionException(Shown(refused.Reason ?? options.DefaultRefusal));
            }

            var command = await binder.Bind(meta, request.Payload, cancel);
            CommandFiles.Expect(meta, command, files);
            IReadOnlyList<object> keys = [];
            if (meta.Target is not null)
            {
                var values = meta.TargetKeys.Select(_ => _.Payload.GetValue(command)).ToList();
                RowDecision? rows;
                if (meta.Policy is { } rowsPolicy)
                {
                    rows = CommandPolicy.RowsAndReasons(rowsPolicy, meta.ClrType, context);
                }
                else
                {
                    rows = null;
                }

                var scope = new CallScope(services, requestHeaders, new HeaderDictionary());

                // One query and one answer: a row that is not there, one a policy hides, and one a plain
                // command policy denies are all the same not-found, so a caller probing keys learns
                // nothing about rows it may not see. A policy that says why is told only about a row the
                // caller can read, which its reason tells nothing new about.
                var target = values.Any(_ => _ is null)
                    ? CommandTarget.NotFound
                    : await executor.CommandTargetAsync(meta, values!, rows, data, scope, cancel);
                if (!target.Found)
                {
                    throw new ScryCommandNotFoundException(ScryCommandNotFoundException.TargetMessage);
                }

                if (target.Reason is { } reason)
                {
                    var shown = Shown(reason);
                    throw new ScryCommandRefusedException(shown)
                    {
                        Disclosure = await DiscloseRefusal(request, meta, rows!, values, shown, caller, data, services, cancel)
                    };
                }

                keys = values!;
            }

            // What the command carries is decided last, here at the edge where the caller's identity is:
            // a target that is not there, or one the caller may not act on, was refused above, so a payload
            // rule never sees one, and nothing is accepted until it has answered.
            if (meta.Policy is { } payloadPolicy &&
                await CommandPolicy.Payload(payloadPolicy, meta.ClrType, command, context, cancel) is { } payloadReason)
            {
                throw new ScryPermissionException(Shown(payloadReason));
            }

            // Whether what it carries is valid, asked once the caller may send it at all: so a validator
            // reading the database never tells a refused caller whether a name is taken.
            if (meta.Validators.Count > 0 &&
                await CommandValidation.Run(meta, command, context, cancel) is { } invalid)
            {
                throw new ScryValidationException(CommandErrors.Refusal(meta, invalid))
                {
                    Errors = invalid
                };
            }

            // Which way it goes is settled before it is accepted: whether the mailbox keeps a command
            // turns on whether something carries it, and a dispatcher that is not registered is a
            // refusal, not a command accepted and then failed.
            var carrier = Carrier(meta, services);
            var record = tracker.Accept(request, meta, caller);

            // The row the command was sent against, as the disclosure audit names rows: worked out
            // here, where the model that says what order a key is in is to hand, and kept with the
            // command for every receipt it is ever answered with.
            if (options.Disclosure is { } audit &&
                meta.Target is { } aimed)
            {
                record.DisclosureKey = DisclosurePlanner.OrderedKey(data.Model, audit, aimed.ClrType, [.. meta.TargetKeys.Select(_ => _.Key)], keys);
            }

            // A carried command's outcome arrives after this request, perhaps on another node, so the
            // mailbox keeps it. One handled here is answered here, and kept only where the host asked.
            // A command nobody can be named as the sender of has no mailbox to go in, and one the host
            // left out goes in none.
            if (mailbox is { } box &&
                caller is not null &&
                box.Settings.Keeps(meta.ClrType, carrier is not null))
            {
                await Keep(record, meta, keys, carrier is not null, services, cancel);
            }

            var envelope = new CommandEnvelope(request.Id, meta.Name, meta.ClrType, command, caller, meta.Target?.Name, keys, meta.Result);
            try
            {
                await Dispatch(meta, envelope, carrier, services, files, transaction, cancel);
            }
            catch (Exception exception)
            {
                // Accepted and not delivered: it is answered as the failure it is, with the real reason
                // kept for the audit trail rather than shown.
                await FailOwn(request.Id, "Command dispatch failed.", exception, services);
            }

            return record;
        }
        // A payload that broke the command's own rules is what a person typed, not what the client was
        // generated against: told as the errors it is.
        catch (ScryValidationException exception)
            when (drifted &&
                  exception.Errors is null)
        {
            throw new ScryValidationException($"{exception.Message} The request's schema stamp does not match this server's model, so the client was generated against a different model surface — regenerate the client.")
            {
                StaleClient = true
            };
        }
    }

    // The receipt a command is first answered with: its outcome where it finished inside the sync
    // window, pending where it did not — marked so, under the tracker's lock, so a command finishing in
    // the same instant is answered as finished rather than pending with nobody auditing its end.
    async Task<CommandReceipt> FirstReceipt(CommandRecord record, IServiceProvider services, Cancel cancel)
    {
        var completion = record.Completion;
        if (!completion.IsCompleted &&
            options.CommandSyncWindow > TimeSpan.Zero)
        {
            try
            {
                await completion.WaitAsync(options.CommandSyncWindow, cancel);
            }
            catch (TimeoutException)
            {
                // Still running: answered as pending below.
            }
            catch (OperationCanceledException)
                when (cancel.IsCancellationRequested)
            {
                // The caller left, but the command was accepted and handed on, and its worker runs it
                // regardless: marked pending below, so that its end is still audited.
            }
        }

        if (completion.IsCompleted)
        {
            return await completion;
        }

        if (record.Kept)
        {
            return await FirstKept(record, services, cancel);
        }

        if (tracker.AnswerPending(record, services.GetService<IServiceScopeFactory>()) is { } pending)
        {
            return pending;
        }

        return await completion;
    }

    // The dispatcher that carries a command, or null where it is handled here.
    ICommandDispatcher? Carrier(CommandMeta meta, IServiceProvider services)
    {
        foreach (var type in options.Dispatchers)
        {
            var dispatcher = (ICommandDispatcher) (services.GetService(type) ??
                                                   throw new($"Dispatcher '{type.Name}' was added with ScryOptions.AddDispatcher but is not registered with the service provider."));
            if (dispatcher.CanDispatch(meta.ClrType))
            {
                return dispatcher;
            }
        }

        return null;
    }

    async Task Dispatch(CommandMeta meta, CommandEnvelope envelope, ICommandDispatcher? carrier, IServiceProvider services, CommandFiles? files, CommandTransactionScope? transaction, Cancel cancel)
    {
        var stopping = Stopping(services);
        if (carrier is null)
        {
            await Handle(meta, envelope, services, files, transaction, stopping, cancel);
            return;
        }

        // No command with a file has a carrier: EnsureCommandsDispatchable refuses to start with one.
        await carrier.Dispatch(envelope, stopping);

        // Handed on: what a dispatcher sent through the host's transaction goes once it commits,
        // and nothing is held open while the command is waited for. Not the caller's to stop:
        // the command is its worker's now, whether or not the caller is still there.
        if (transaction is not null)
        {
            await transaction.Commit(Cancel.None);
        }
    }

    // A command no dispatcher carries is handled here, in the request that sent it: on that request's
    // services and its context, and committed — where the host has a transaction — before the command
    // is reported finished. So a command reported completed is one whose changes are kept, and one that
    // failed is rolled back before its caller is told. Nothing runs on after the request: work that
    // outlasts one belongs to a dispatcher, which hands it to something that survives a restart.
    //
    // The request's token alone stops the handler. The application stopping does not: a request in
    // flight is drained like any other, and it is the host ending that request which stops it.
    //
    // Its files are read by the handler and by nothing before it. One that did not arrive whole fails
    // the command whatever the handler made of it: a handler that caught the failure, or a library that
    // threw one of its own for it, is answered with the file's.
    async Task Handle(CommandMeta meta, CommandEnvelope envelope, IServiceProvider services, CommandFiles? files, CommandTransactionScope? transaction, Cancel stopping, Cancel cancel)
    {
        JsonElement? result;
        ScryCommandContext context;
        try
        {
            files?.Attach();
            try
            {
                (result, context) = await RunHandler(meta, envelope, services, files, cancel);
            }
            catch (Exception)
            {
                files?.ThrowIfFailed();
                throw;
            }
            finally
            {
                files?.End();
            }

            // Not the caller's to stop, as the save before it is not: the handler has finished, and a
            // commit cancelled as it lands may have landed, which would leave a command reported failed
            // whose changes were kept.
            if (transaction is not null)
            {
                await transaction.Commit(Cancel.None);
            }
        }
        catch (Exception exception)
        {
            var failure = exception;
            if (transaction is not null)
            {
                try
                {
                    await transaction.DisposeAsync();
                }
                catch (Exception rollback)
                {
                    // Kept for the audit trail with what it undid. The client is shown the fixed message:
                    // a rollback that failed is the server's to answer for, whatever the handler said.
                    failure = new AggregateException("The command failed, and rolling back its transaction failed too.", exception, rollback);
                }
            }

            await HandlerFailed(meta, envelope.Id, failure, services, stopping, cancel);
            return;
        }

        await Settle(
            envelope.Id,
            CommandReceipt.Create(envelope.Id, CommandStatus.Completed) with
            {
                Result = result
            },
            failure: null,
            ResultRows(context.Disclosed),
            services,
            own: true,
            Cancel.None);
    }

    // Runs the command's handler with the context it writes through, sees that its files arrived whole,
    // saves what it left unsaved, and answers its result as JSON with the context it was handed.
    async Task<(JsonElement? Result, ScryCommandContext Context)> RunHandler(CommandMeta meta, CommandEnvelope envelope, IServiceProvider provider, CommandFiles? files, Cancel cancel)
    {
        var db = (DbContext) (provider.GetService(options.ContextType) ??
                              throw new($"Command '{meta.Name}' is handled in-process, which needs a service provider to resolve its handler and its context from, and none was given."));
        var context = new ScryCommandContext(provider, db, envelope.Id, envelope.Name, envelope.Caller, envelope.Keys);
        var invoker = HandlerInvoker.For(meta);
        var handler = provider.GetService(invoker.HandlerType) ??
                      throw new($"No {HandlerName(meta)} is registered for command '{meta.Name}'.");
        var result = await invoker.Invoke(handler, envelope.Command, context, cancel);
        if (files is not null)
        {
            await files.Finish(cancel);
        }

        if (context.SaveChanges &&
            db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(Cancel.None);
        }

        JsonElement? serialized = null;
        if (meta.Result is { } resultType &&
            result is not null)
        {
            serialized = JsonSerializer.SerializeToElement(result, resultType, ScryJson.Options);
        }

        return (serialized, context);
    }

    // How a handler that did not finish is answered: its own failure as it gave it, the server stopping
    // or the caller leaving as what they are, and anything else with the fixed message, the real reason
    // kept for the audit trail.
    async ValueTask HandlerFailed(CommandMeta meta, Guid id, Exception exception, IServiceProvider services, Cancel stopping, Cancel left)
    {
        switch (exception)
        {
            case ScryCommandException failure:
                await FailWith(meta, id, failure, services);
                return;
            case OperationCanceledException when stopping.IsCancellationRequested:
                await FailOwn(id, "The server stopped before the command finished.", exception, services);
                return;
            case OperationCanceledException when left.IsCancellationRequested:
                await FailOwn(id, "The caller left before the command finished.", exception, services);
                return;
            default:
                await FailOwn(id, "Command execution failed.", exception, services);
                return;
        }
    }

    static Cancel Stopping(IServiceProvider services) =>
        services.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? Cancel.None;

    static string HandlerName(CommandMeta meta)
    {
        if (meta.Result is { } result)
        {
            return $"ICommandHandler<{meta.ClrType.Name}, {result.Name}>";
        }

        return $"ICommandHandler<{meta.ClrType.Name}>";
    }

    // Called by the tracker as each command finishes, however it finished: the metric, the change
    // a completed targeted command reports, and — for one answered as pending — its second audit entry.
    //
    // A command the mailbox keeps was finished in its store, and whoever finished it there recorded the
    // handling time and the audit entry, once for every node. Here it only lands: the change is still
    // reported, since each node has live queries of its own to wake.
    void Finished(CommandRecord record)
    {
        record.Watch?.Dispose();
        var status = record.Current.Status;
        if (!record.Settled)
        {
            CommandRecorder.Handled(record.Meta.Name, status, Stopwatch.GetElapsedTime(record.AcceptedTimestamp));
        }

        // The handler's save was reported already where its context carries the interceptor. This
        // covers the rest — an ExecuteDelete, a worker that reports nothing — and costs no second run
        // where both land: a live query's due flag is a flag, not a queue.
        if (status == CommandStatus.Completed &&
            record.Meta.Target is { } target)
        {
            Changes.Notify(target.ClrType);
        }

        if (record is {Settled: false, AuditScopes: { } scopes})
        {
            // The command has finished, and nobody is waiting on this entry: an auditor that throws
            // here can fail nothing, and thrown on, it would surface in whoever reported the outcome —
            // a handler, which would then report a failure over a command that already finished.
            try
            {
                using var scope = scopes.CreateScope();
                Audit(
                    scope.ServiceProvider,
                    record.Request,
                    status == CommandStatus.Completed ? ScryQueryOutcome.Success : ScryQueryOutcome.Failed,
                    status,
                    Stopwatch.GetElapsedTime(record.AcceptedTimestamp),
                    Error(record, record.Current),
                    staleClient: false);
            }
            catch (Exception exception)
            {
                CommandRecorder.AuditFailed(record.Meta.Name, exception);
            }
        }
    }

    // What the trail records as the failure: the real one where the client was shown a fixed message.
    static string? Error(CommandRecord record, CommandReceipt receipt)
    {
        if (receipt.Status != CommandStatus.Failed)
        {
            return null;
        }

        return record.Failure?.Message ?? receipt.Error;
    }

    static void Refused(CommandRequest request, Exception exception, long started, Activity? activity, IServiceProvider services)
    {
        var (outcome, audited) = exception switch
        {
            ScryValidationException => ("rejected", ScryQueryOutcome.Rejected),
            ScryPermissionException => ("denied", ScryQueryOutcome.Denied),
            ScryCommandNotFoundException => ("not_found", ScryQueryOutcome.Rejected),
            ScryCommandRefusedException => ("refused", ScryQueryOutcome.Denied),
            ScryReadOnlyException => ("read_only", ScryQueryOutcome.Denied),
            ScryCommandLimitException => ("limited", ScryQueryOutcome.Rejected),
            OperationCanceledException => ("canceled", ScryQueryOutcome.Canceled),
            _ => ("failed", ScryQueryOutcome.Failed)
        };
        var elapsed = Stopwatch.GetElapsedTime(started);
        CommandRecorder.Answered(activity, request.Command, outcome, elapsed, exception.Message);
        Audit(services, request, audited, status: null, elapsed, exception.Message, staleClient: exception is ScryValidationException {StaleClient: true});
    }

    // Auditors are resolved per command, as they are per query, so a scoped one can read the caller.
    static void Audit(
        IServiceProvider services,
        CommandRequest request,
        ScryQueryOutcome outcome,
        CommandStatus? status,
        TimeSpan elapsed,
        string? error,
        bool staleClient)
    {
        if (services.GetService<IEnumerable<IScryAuditor>>() is not { } auditors)
        {
            return;
        }

        ScryAuditEntry? entry = null;
        foreach (var auditor in auditors)
        {
            entry ??= new(null, outcome, elapsed)
            {
                Command = request,
                CommandStatus = status,
                Error = error,
                StaleClient = staleClient
            };
            auditor.Record(entry);
        }
    }

    /// <summary>
    /// Confirms every command this host serves has somewhere to go — one dispatcher claiming it, or an
    /// in-process handler of the arity its result calls for — throwing a directed error for the first
    /// that does not. Checks nothing where <see cref="ScryOptions.MaxPendingCommands"/> is zero, which
    /// serves no command. Part of <see cref="EnsureReady"/>.
    /// </summary>
    public void EnsureCommandsDispatchable(IServiceProvider services)
    {
        if (options.MaxPendingCommands <= 0)
        {
            return;
        }

        var dispatchers = options.Dispatchers
            .Select(type => (ICommandDispatcher) (services.GetService(type) ??
                                                  throw new($"Dispatcher '{type.Name}' was added with ScryOptions.AddDispatcher but is not registered with the service provider. Register it, or remove it.")))
            .ToList();
        foreach (var command in schema.Commands.Where(_ => _.Available))
        {
            var claiming = dispatchers.Where(_ => _.CanDispatch(command.ClrType)).ToList();
            if (claiming.Count > 1)
            {
                throw new($"Command '{command.Name}' is claimed by {string.Join(" and ", claiming.Select(_ => _.GetType().Name))}. A command goes one way: tell all but one of them to leave it.");
            }

            if (claiming is [var carrier] &&
                command.Files is [var file, ..])
            {
                throw new($"Command '{command.Name}' carries the file '{file.Property.Name}' and is claimed by {carrier.GetType().Name}, which has no way to carry one: a file is read off the request that sends it, which is over by the time a worker runs. Tell the dispatcher to leave the command, and register an {HandlerName(command)} to handle it in the request.");
            }

            if (claiming.Count == 1 ||
                services.GetService(HandlerInvoker.For(command).HandlerType) is not null)
            {
                continue;
            }

            throw new($"Command '{command.Name}' has nowhere to go: no dispatcher claims it and no {HandlerName(command)} is registered. Register one — services.AddScoped<{HandlerName(command)}, ...>() — or a dispatcher that claims it, or leave commands off.");
        }
    }

    /// <summary>
    /// Marks a command unavailable where its target is a source the context does not map — which
    /// <see cref="EnsureSourcesMapped"/> allows only under <see cref="ScryOptions.AllowUnmappedSources"/>.
    /// Such a command is refused when sent, and its capability reads false. Part of <see cref="EnsureReady"/>.
    /// </summary>
    public void EnsureCommandTargetsMapped(DbContext data)
    {
        foreach (var command in schema.Commands)
        {
            if (command.Target is { } target &&
                data.Model.FindEntityType(target.ClrType) is null)
            {
                command.Available = false;
            }
        }
    }

    /// <summary>
    /// Translates every command policy's row condition once, so one EF cannot translate fails the
    /// deployment rather than the first query projecting its capability. Part of <see cref="EnsureReady"/>
    /// where <see cref="ScryOptions.ProbePoliciedNavigations"/> is on.
    /// </summary>
    public void ProbeCommandPolicies(DbContext data, IServiceProvider services)
    {
        var context = new ScryPolicyContext(services, data);

        // What a reason showing a value of its row reads it through, so a member no query may read
        // fails the deployment too. No mask is asked: a masked value is read as hidden, which translates
        // as the shown one does.
        var reasons = new ExpressionBuilder(schema, options);
        foreach (var command in schema.Commands)
        {
            if (command is not {Available: true, Policy: { } policy, PolicyRows: not null} ||
                CommandPolicy.RowsAndReasons(policy, command.ClrType, context) is not { } rows)
            {
                continue;
            }

            Showable(reasons, command.Target!, rows, $"Command policy '{policy.Name}' answers '{command.Name}'");
            try
            {
                QueryExecutor.ProbeCommandRows(command.Target!, rows, data, services, reasons.ReasonValue);
            }
            catch (Exception exception)
            {
                throw new($"Command policy '{policy.Name}' answers '{command.Name}' with rows EF cannot translate: {exception.Message}", exception);
            }
        }

        foreach (var capability in schema.Capabilities)
        {
            if (capability is not {Target: { } target, PolicyRows: not null} ||
                CapabilityPolicy.RowsAndReasons(capability.Policy, capability.ClrType, context) is not { } rows)
            {
                continue;
            }

            Showable(reasons, target, rows, $"Capability policy '{capability.Policy.Name}' answers '{capability.Name}'");
            try
            {
                QueryExecutor.ProbeCommandRows(target, rows, data, services, reasons.ReasonValue);
            }
            catch (Exception exception)
            {
                throw new($"Capability policy '{capability.Policy.Name}' answers '{capability.Name}' with rows EF cannot translate: {exception.Message}", exception);
            }
        }
    }

    // Every member of the row a policy's reasons show is one a query of the row may read: checked
    // before translating, so the deployment is told which member, not that EF failed.
    static void Showable(ExpressionBuilder reasons, ScrySource target, RowDecision rows, string policy)
    {
        foreach (var read in rows.Reads)
        {
            if (reasons.ReasonMember(target.ClrType, read) is null)
            {
                throw new($"{policy} with a refusal that cannot be shown. {reasons.Unshowable(target.ClrType, read)}");
            }
        }
    }
}
