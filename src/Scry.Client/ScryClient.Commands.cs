namespace Scry;

public sealed partial class ScryClient :
    IAsyncDisposable,
    IDisposable
{
    Func<CommandRequest, Cancel, IAsyncEnumerable<CommandReceipt>>? commandTransport;
    Func<CommandRequest, UploadContent, Cancel, IAsyncEnumerable<CommandReceipt>>? uploadTransport;
    Func<Guid, Cancel, IAsyncEnumerable<CommandReceipt>>? receiptTransport;
    Func<Cancel, Task<CommandCapabilities?>>? capabilitiesTransport;

    CancelSource disposing = new();
    ConcurrentDictionary<Guid, Task> following = new();
    Lock capabilitiesSync = new();
    TaskCompletionSource? firstCapabilities;
    KnownCapabilities? capabilities;
    TimeSpan commandWait = TimeSpan.FromSeconds(3);

    const string unanswered = "The command's connection ended before the server answered it, so whether it was accepted is unknown.";

    /// <summary>
    /// How long <see cref="SendCommandAsync{TCommand}"/> waits for a command's outcome before answering
    /// it as <see cref="ScryCommandStatus.Pending"/> and listing it in <see cref="PendingWork"/>. Three
    /// seconds unless set; <see cref="Timeout.InfiniteTimeSpan"/> waits for the outcome however long it
    /// takes.
    /// </summary>
    /// <remarks>
    /// Counted from the send, or, for a command carrying files, from when the last of them has been
    /// sent. Counted the same whichever way the server handles the command: one it handles in the
    /// request is not answered until its handler returns, and one a dispatcher carries is answered
    /// pending once the server's own sync window passes. Long enough that a command which is merely
    /// slow still reads as synchronous, short enough that a screen is not held up by one that is
    /// queued. A refusal that takes longer than this to arrive is no longer thrown: the command is
    /// pending by then, and ends <see cref="ScryCommandStatus.Failed"/> with the server's reason.
    /// </remarks>
    public TimeSpan CommandWait
    {
        get => commandWait;
        set
        {
            if (value < TimeSpan.Zero &&
                value != Timeout.InfiniteTimeSpan)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "CommandWait must not be negative, other than Timeout.InfiniteTimeSpan.");
            }

            commandWait = value;
        }
    }

    /// <summary>The commands this client stopped waiting for while the server was still handling them.</summary>
    public ScryPendingWorkStore PendingWork { get; } = new();

    /// <summary>
    /// What each kind of command is called in <see cref="PendingWork"/>. None unless added here, or
    /// registered in the container with <c>AddScryCommandLabels</c>, which <c>AddScryClient</c> hands to
    /// the client.
    /// </summary>
    public ScryCommandLabels CommandLabels { get; set; } = new();

    /// <summary>
    /// Raised as this client's commands are sent, refused, answered as pending, asked for again and
    /// finished. For watching rather than driving: the debug sidecar lists commands from it, and an app
    /// could log it. A handler that throws is swallowed.
    /// </summary>
    public event Action<ScryCommandActivity>? CommandActivity;

    /// <summary>
    /// Raised when what the server says this caller may send changes — including the first time it
    /// says anything. Raised on the <see cref="SynchronizationContext"/> the read was started on, where
    /// there was one, so a component can re-render from the handler.
    /// </summary>
    public event Action? CapabilitiesChanged;

    /// <summary>
    /// Whether this caller may send <paramref name="command"/> at all, as the server last said. Advisory:
    /// the server decides again on every command, and a targeted command's rows are decided apart from
    /// this, by the <c>Can{Command}</c> member its target's query model carries.
    /// </summary>
    /// <remarks>
    /// False until the server has answered — the first call starts that read — and false where the
    /// server serves no commands or could not be asked. Never throws. <see cref="CapabilitiesChanged"/>
    /// says when the answer moves, and <see cref="Ready"/> when the first one is in.
    /// </remarks>
    public bool Can(string command)
    {
        if (capabilities is { } known)
        {
            return known.Allowed.Contains(command);
        }

        _ = Ready;
        return false;
    }

    /// <summary>
    /// Why this caller may not send <paramref name="command"/> at all, as the server last said: the
    /// reason its policy gave, or the server's default where it gave none. Null where the caller may, and
    /// until the server has answered. Advisory, as <see cref="Can"/> is, and a targeted command's rows
    /// say why not apart from this, by the <c>WhyNot{Command}</c> member its target's query model carries.
    /// </summary>
    /// <remarks>
    /// Null too where the server serves no commands, or could not be asked: there is nothing it said to
    /// show. <see cref="Can"/> is false then all the same. Reading it starts the first read, as
    /// <see cref="Can"/> does.
    /// </remarks>
    public string? WhyNot(string command)
    {
        if (capabilities is { } known)
        {
            return known.Refused.GetValueOrDefault(command);
        }

        _ = Ready;
        return null;
    }

    /// <summary>
    /// Why the server takes no commands right now, as it last said — the reason its host's read-only
    /// policy gave — or null where it takes them, and until it has answered. Every command it refuses
    /// for it reads that reason from <see cref="WhyNot"/> too, and a row's <c>WhyNot{Command}</c> the
    /// same; this is the one place to read it for the server as a whole, as a banner would.
    /// </summary>
    /// <remarks>
    /// Advisory, as <see cref="Can"/> is. Reading it starts the first read, and
    /// <see cref="CapabilitiesChanged"/> says when it moves. A command refused for it is a failed
    /// outcome, after which the client reads this again.
    /// </remarks>
    public string? ReadOnly
    {
        get
        {
            if (capabilities is { } known)
            {
                return known.ReadOnly;
            }

            _ = Ready;
            return null;
        }
    }

    /// <summary>
    /// Completes once the server has first said which commands this caller may send, or could not be
    /// asked. Never faults. Reading it starts that read, as calling <see cref="Can"/> does.
    /// </summary>
    public Task Ready
    {
        get
        {
            TaskCompletionSource started;
            lock (capabilitiesSync)
            {
                if (firstCapabilities is { } existing)
                {
                    return existing.Task;
                }

                firstCapabilities = started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            // Outside the lock: a transport that answers synchronously raises CapabilitiesChanged from
            // here, and a handler reading Ready again must find it set rather than wait on itself.
            _ = FirstCapabilities(started, SynchronizationContext.Current);
            return started.Task;
        }
    }

    async Task FirstCapabilities(TaskCompletionSource done, SynchronizationContext? context)
    {
        try
        {
            await ReadCapabilities(context, disposing.Token);
        }
        catch
        {
            // Disposed before the server answered. Can goes on answering false.
        }
        finally
        {
            done.TrySetResult();
        }
    }

    /// <summary>
    /// Asks the server again which commands this caller may send, raising <see cref="CapabilitiesChanged"/>
    /// where the answer moved. Done for you after a command is denied. A server that cannot be asked
    /// leaves what was known in place.
    /// </summary>
    public Task RefreshCapabilitiesAsync(Cancel cancel = default) =>
        ReadCapabilities(SynchronizationContext.Current, cancel);

    async Task ReadCapabilities(SynchronizationContext? context, Cancel cancel)
    {
        if (capabilitiesTransport is not { } transport)
        {
            SetCapabilities([], context);
            return;
        }

        CommandCapabilities? read;
        try
        {
            read = await transport(cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Advisory: failing to read it leaves what was known — or nothing — as it was.
            return;
        }

        if (read?.Stamp is { } stamp)
        {
            RecordServerStamp(stamp);
        }

        // No route at all is a server with commands off, which allows nothing.
        SetCapabilities(read?.Commands ?? [], context, read?.Refused, read?.ReadOnly);

        // Said by a server that keeps a mailbox for this caller, and left unsaid by one that does not.
        serverMailbox = read?.Mailbox == true ? mailboxKept : mailboxAbsent;
    }

    void SetCapabilities(IReadOnlyCollection<string> commands, SynchronizationContext? context, IReadOnlyList<CommandRefusal>? refused = null, string? readOnly = null)
    {
        var next = new KnownCapabilities(
            commands.ToFrozenSet(StringComparer.Ordinal),
            (refused ?? [])
            .DistinctBy(_ => _.Command, StringComparer.Ordinal)
            .ToFrozenDictionary(_ => _.Command, _ => _.Reason, StringComparer.Ordinal),
            readOnly);
        var previous = Interlocked.Exchange(ref capabilities, next);
        if (previous is not null &&
            previous.Same(next))
        {
            return;
        }

        if (context is null)
        {
            RaiseCapabilitiesChanged();
            return;
        }

        context.Post(_ => RaiseCapabilitiesChanged(), null);
    }

    void RaiseCapabilitiesChanged()
    {
        try
        {
            CapabilitiesChanged?.Invoke();
        }
        catch
        {
            // A component that throws while redrawing must not stop the next read being taken.
        }
    }

    // begin-snippet: sendCommandApi
    /// <summary>
    /// Sends a command, answering with its outcome where the server decides it within
    /// <see cref="CommandWait"/> and otherwise as <see cref="ScryCommandStatus.Pending"/>, listed in
    /// <see cref="PendingWork"/> until its outcome arrives on <see cref="ScryCommandOutcome.Completion"/>.
    /// </summary>
    /// <param name="command">A generated command class, which names the command it is.</param>
    /// <param name="cancel">
    /// Stops waiting, and never the command: its request goes on, and the server finishes what it
    /// accepted. A command whose outcome had not arrived goes on being followed in
    /// <see cref="PendingWork"/>, including one the server had not yet answered at all, which ends
    /// there <see cref="ScryCommandStatus.Failed"/> if the server turns out to have refused it. Already
    /// cancelled, nothing is sent. A command carrying files is different until the last has been sent:
    /// cancelling stops the sending, and a command whose files did not all arrive fails.
    /// </param>
    /// <remarks>
    /// <para>
    /// Throws for a command the server would not accept because of the request or the caller —
    /// malformed, denied outright, one too many, or sent by a stale client — as a query the server
    /// refuses does: it never ran, so sending it again is safe where the refusal was about the moment
    /// rather than the request.
    /// </para>
    /// <para>
    /// A refusal a person can act on is a <see cref="ScryCommandStatus.Failed"/> outcome instead: a
    /// target that is gone or a row the policy refuses, a read-only server, or an invalid payload, whose
    /// problems are on <see cref="ScryCommandOutcome.Errors"/>. A connection that ends before the server
    /// answers throws <see cref="ScryWireException"/>, and that command may or may not have been accepted.
    /// </para>
    /// </remarks>
    public Task<ScryCommandOutcome> SendCommandAsync<TCommand>(TCommand command, Cancel cancel = default)
        where TCommand : class =>
        SendCommand(command, cancel);

    /// <summary>
    /// Sends a command that answers with a result, as <see cref="SendCommandAsync{TCommand}"/> does, with
    /// the result typed on <see cref="ScryCommandOutcome{TResult}.Value"/>.
    /// </summary>
    public async Task<ScryCommandOutcome<TResult>> SendCommandAsync<TCommand, TResult>(TCommand command, Cancel cancel = default)
        where TCommand : class =>
        ScryCommandOutcome<TResult>.From(await SendCommand(command, cancel));
    // end-snippet

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Trimmed.Model)]
    async Task<ScryCommandOutcome> SendCommand(object command, Cancel cancel)
    {
        ArgumentNullException.ThrowIfNull(command);
        ObjectDisposedException.ThrowIf(disposing.IsCancellationRequested, this);
        var type = command.GetType();
        var model = ScryCommandModels.Of(type);
        if (commandTransport is not { } transport)
        {
            throw new NotSupportedException(
                """
                This client's transport does not send commands.
                Construct the client with a command transport (ScryClient.ForHttp does).
                """);
        }

        var uploads = CommandUploads.Of(command);
        if (uploads.Count > 0 &&
            uploadTransport is null)
        {
            throw new NotSupportedException(
                $"""
                 '{model.Name}' carries a file, which this client's transport does not send.
                 Files are sent over HTTP: send the command with a client made by ScryClient.ForHttp.
                 """);
        }

        cancel.ThrowIfCancellationRequested();
        var request = CommandRequest.Create(
            model.Name,
            Guid.NewGuid(),
            JsonSerializer.SerializeToElement(command, type, ScryJson.Options),
            SchemaStamp);
        if (CommandUploads.Refused(uploads) is { } invalid)
        {
            return NotTaken(request, invalid);
        }

        UploadContent? upload = null;
        if (uploads.Count > 0)
        {
            upload = new(ScryJson.SerializeToUtf8(request), uploads);
        }

        var started = Stopwatch.GetTimestamp();
        var sent = DateTimeOffset.Now;
        var context = SynchronizationContext.Current;
        var reading = CancelSource.CreateLinkedTokenSource(disposing.Token);
        Sending(request.Id);
        ReportCommand(request, ScryCommandActivityKind.Sent, attempt: 1);

        IAsyncEnumerator<CommandReceipt>? receipts = null;
        Task<CommandReceipt>? answering = null;
        CommandReceipt first;
        try
        {
            receipts = (upload is null
                    ? transport(request, reading.Token)
                    : uploadTransport!(request, upload, reading.Token))
                .GetAsyncEnumerator(reading.Token);
            answering = First(receipts);
            if (upload is not null)
            {
                // Waited for apart from the answer, and for as long as it takes: until the files have gone
                // they are being read from streams the caller holds, and a slow upload is not a slow server.
                await Task.WhenAny(answering, upload.Sent).WaitAsync(cancel);
                started = Stopwatch.GetTimestamp();
            }

            if (!await Heard(answering, cancel))
            {
                // The wait ran out before the server answered at all, as it does where the command is
                // handled in its request and the handler is still running: pending here, and the answer
                // read when it comes.
                var unheard = Unheard(request, receipts, answering, reading);
                if (unheard.IsCompleted)
                {
                    return await unheard;
                }

                var listed = List(request, model, command, sent, unheard, context);
                return ScryCommandOutcome.InFlight(request.Command, request.Id, listed, unheard);
            }

            first = await answering;
        }
        catch (OperationCanceledException exception)
            when (answering is {IsCompleted: false} &&
                  upload is {Sent.IsCompleted: false} &&
                  cancel.IsCancellationRequested)
        {
            // The caller stopped while its files were still being sent. Unlike a command that has gone,
            // this one is stopped: a caller handed back control disposes what was being read, and the
            // server fails a command whose files were cut short.
            await reading.CancelAsync();
            await ((Task) answering).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            await receipts!.DisposeAsync();
            reading.Dispose();
            NotSent(request.Id);
            ReportCommand(request, ScryCommandActivityKind.Failed, attempt: 1, failure: exception);
            throw;
        }
        catch (OperationCanceledException)
            when (answering is not null &&
                  cancel.IsCancellationRequested)
        {
            // The caller stopped waiting before the server answered, and the request goes on, so nothing
            // at the server stops. The answer is still read, and the command followed where anyone can
            // see, as one stopped after it is.
            List(request, model, command, sent, Unheard(request, receipts!, answering, reading), context);
            throw;
        }
        catch (Exception exception)
        {
            if (receipts is not null)
            {
                await receipts.DisposeAsync();
            }

            reading.Dispose();
            if (TargetGone(request, exception) is { } gone)
            {
                return gone;
            }

            // Cut before the server answered, where it keeps a mailbox: the command may have been
            // accepted, and is asked for once by its id before that is given up on.
            if (await Reattached(request, exception) is { } reattached)
            {
                if (reattached.IsCompleted)
                {
                    return await reattached;
                }

                var relisted = List(request, model, command, sent, reattached, context);
                return ScryCommandOutcome.InFlight(request.Command, request.Id, relisted, reattached);
            }

            Refuse(request, exception, cancel);
            throw;
        }

        RecordReceipt(first);
        if (first.Status != CommandStatus.Pending)
        {
            await receipts.DisposeAsync();
            reading.Dispose();
            return Finished(request, first, attempt: 1);
        }

        ReportCommand(request, ScryCommandActivityKind.Pending, attempt: 1, receipt: first);
        var follower = Follow(request, receipts, reading);
        following[request.Id] = follower;

        // One that settled synchronously has already been through its own cleanup, so is not left behind.
        if (follower.IsCompleted)
        {
            following.TryRemove(request.Id, out var _);
        }

        try
        {
            if (commandWait == Timeout.InfiniteTimeSpan)
            {
                return await follower.WaitAsync(cancel);
            }

            var remaining = commandWait - Stopwatch.GetElapsedTime(started);
            if (remaining > TimeSpan.Zero)
            {
                return await follower.WaitAsync(remaining, cancel);
            }
        }
        catch (TimeoutException)
        {
            // Still being handled: answered as pending below.
        }
        catch (OperationCanceledException)
            when (cancel.IsCancellationRequested)
        {
            // The caller stopped waiting and the command did not: it is followed where anyone can see.
            List(request, model, command, sent, follower, context);
            throw;
        }

        // Finished in the instant between the wait running out and here: an outcome in hand beats a
        // pending entry that completes as it is drawn.
        if (follower.IsCompleted)
        {
            return await follower;
        }

        var pending = List(request, model, command, sent, follower, context);
        return ScryCommandOutcome.InFlight(request.Command, request.Id, pending, follower);
    }

    // The server's first answer: a refusal, the outcome where the command was handled in its request or
    // finished within the server's window, or pending. Never stopped by the caller's token: abandoning
    // the request would stop a command being handled in it, and only the hearing of one handed on.
    static async Task<CommandReceipt> First(IAsyncEnumerator<CommandReceipt> receipts)
    {
        if (!await receipts.MoveNextAsync())
        {
            throw new ScryWireException(unanswered);
        }

        return receipts.Current;
    }

    // Whether the server's first answer came within CommandWait, which is counted from the send. Throws
    // for the caller's token alone: what the answer is, or that it failed, is the caller's to read.
    async Task<bool> Heard(Task answering, Cancel cancel)
    {
        if (answering.IsCompleted)
        {
            return true;
        }

        using var waiting = CancelSource.CreateLinkedTokenSource(cancel);
        var first = await Task.WhenAny(answering, Task.Delay(commandWait, waiting.Token));
        await waiting.CancelAsync();
        if (first == answering ||
            answering.IsCompleted)
        {
            return true;
        }

        cancel.ThrowIfCancellationRequested();
        return false;
    }

    // Follows a command its sender is no longer waiting for the first answer to: one whose wait ran
    // out, or whose sender stopped.
    Task<ScryCommandOutcome> Unheard(CommandRequest request, IAsyncEnumerator<CommandReceipt> receipts, Task<CommandReceipt> answering, CancelSource reading)
    {
        var answered = Answered(request, receipts, answering, reading);
        following[request.Id] = answered;

        // One that settled synchronously has already been through its own cleanup, so is not left behind.
        if (answered.IsCompleted)
        {
            following.TryRemove(request.Id, out var _);
        }

        return answered;
    }

    /// <summary>
    /// What became of a command whose sender stopped waiting before the server answered, because its
    /// wait ran out or it was cancelled: the first answer, and then whatever follows it, as a pending
    /// command's. Never faults, as <see cref="Follow"/> does not.
    /// </summary>
    async Task<ScryCommandOutcome> Answered(CommandRequest request, IAsyncEnumerator<CommandReceipt> receipts, Task<CommandReceipt> answering, CancelSource reading)
    {
        CommandReceipt first;
        try
        {
            first = await answering.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await receipts.DisposeAsync().ConfigureAwait(false);
            var disposed = reading.IsCancellationRequested;
            reading.Dispose();
            following.TryRemove(request.Id, out var _);
            if (!disposed &&
                await Reattached(request, exception).ConfigureAwait(false) is { } reattached)
            {
                return await reattached.ConfigureAwait(false);
            }

            return Unanswered(request, exception, disposed);
        }

        RecordReceipt(first);
        if (first.Status != CommandStatus.Pending)
        {
            await receipts.DisposeAsync().ConfigureAwait(false);
            reading.Dispose();
            following.TryRemove(request.Id, out var _);
            return Finished(request, first, attempt: 1);
        }

        ReportCommand(request, ScryCommandActivityKind.Pending, attempt: 1, receipt: first);
        return await Follow(request, receipts, reading).ConfigureAwait(false);
    }

    // A first answer that did not come for a sender who had stopped waiting for it. A refusal means the
    // command was never accepted, and is an outcome to show, since nobody was there to be thrown it.
    // Anything else leaves it unknown whether the server accepted the command.
    ScryCommandOutcome Unanswered(CommandRequest request, Exception exception, bool disposed)
    {
        if (disposed)
        {
            return Lost(request, attempt: 1, failure: null, "The client was disposed before the command's outcome arrived.");
        }

        if (TargetGone(request, exception) is { } gone)
        {
            return gone;
        }

        if (!WasRefused(exception))
        {
            return Lost(request, attempt: 1, exception, unanswered);
        }

        Refuse(request, exception, Cancel.None);
        return ScryCommandOutcome.Final(request.Command, request.Id, ScryCommandStatus.Failed, result: null, Shown(exception));
    }

    // Whether a first answer that is not a receipt is the server refusing the command, which it does
    // only before accepting it. A coded refusal, a denial, a stale client, or a server that serves no
    // commands; a failure the server could not name, or one from something in the way, says nothing.
    static bool WasRefused(Exception exception) =>
        exception is
            ScryPermissionException or
            ScryStaleClientException or
            NotSupportedException or
            ScryRequestException
            {
                Code: not (ScryErrorCode.ExecutionFailed or ScryErrorCode.Unknown)
            };

    ScryPendingCommand List(
        CommandRequest request,
        ScryCommandAttribute model,
        object command,
        DateTimeOffset sent,
        Task<ScryCommandOutcome> follower,
        SynchronizationContext? context)
    {
        var keys = ScryCommandModels.Keys(command, model);
        var pending = new ScryPendingCommand(request.Command, request.Id, model.Target, keys, CommandLabels.For(command, model, keys), sent, follower);
        PendingWork.Add(pending, context);
        _ = Unlist(pending, follower);
        return pending;
    }

    async Task Unlist(ScryPendingCommand pending, Task<ScryCommandOutcome> follower) =>
        PendingWork.Finish(pending, await follower.ConfigureAwait(false));

    // A target that was not there when the command arrived is a race lost to whoever removed it, and one
    // the server refused with a reason is a race lost to whoever changed it — the screen enabled the
    // command when the row last allowed it. So is a server that went read-only after the screen was
    // drawn. A payload breaking the command's own rules is what a person typed, with errors saying which
    // field. Each is an outcome to show, where every other first-answer failure is a refusal of the
    // request itself, which only a developer can do anything about.
    ScryCommandOutcome? TargetGone(CommandRequest request, Exception exception)
    {
        if (exception is not ScryRequestException {Code: ScryErrorCode.NotFound or ScryErrorCode.Refused or ScryErrorCode.InvalidPayload or ScryErrorCode.ReadOnly} gone)
        {
            return null;
        }

        // What every command reads as has moved since it was last read: the screen enabled this one.
        if (gone.Code == ScryErrorCode.ReadOnly)
        {
            _ = QuietlyRefreshCapabilities();
        }

        NotSent(request.Id);
        ReportCommand(request, ScryCommandActivityKind.Failed, attempt: 1, failure: exception);
        var body = ScryJson.TryDeserializeError(gone.Body);
        return ScryCommandOutcome.Final(request.Command, request.Id, ScryCommandStatus.Failed, result: null, body?.Error ?? gone.Message, body?.Errors);
    }

    // Files the server would refuse, refused before anything is sent and as it would have answered: what
    // was wrong is what a person chose, so it is an outcome, with an error on each property.
    ScryCommandOutcome NotTaken(CommandRequest request, IReadOnlyList<CommandError> errors)
    {
        var message = $"The payload of command '{request.Command}' is not valid: {string.Join(' ', errors.Select(_ => _.Message))}";
        ReportCommand(request, ScryCommandActivityKind.Failed, attempt: 1, failure: new ArgumentException(message));
        return ScryCommandOutcome.Final(request.Command, request.Id, ScryCommandStatus.Failed, result: null, message, errors);
    }

    // A refusal is thrown as a query's is; this says so first, and says it with the caller's own token
    // where it was the caller that stopped.
    void Refuse(CommandRequest request, Exception exception, Cancel cancel)
    {
        NotSent(request.Id);
        ReportCommand(request, ScryCommandActivityKind.Refused, attempt: 1, failure: exception);

        // What this caller may do has moved since it was last read, or the button would not have been
        // there to press.
        if (exception is ScryPermissionException)
        {
            _ = QuietlyRefreshCapabilities();
        }

        if (exception is OperationCanceledException)
        {
            cancel.ThrowIfCancellationRequested();
        }
    }

    async Task QuietlyRefreshCapabilities()
    {
        try
        {
            await ReadCapabilities(context: null, disposing.Token);
        }
        catch
        {
            // Disposed meanwhile.
        }
    }

    /// <summary>
    /// Reads a pending command's receipts to its outcome, asking for it again by id — under
    /// <see cref="Reconnect"/> — each time the connection it is being answered on ends first. Never
    /// faults: a command lost track of is an <see cref="ScryCommandStatus.Unknown"/> outcome.
    /// </summary>
    async Task<ScryCommandOutcome> Follow(CommandRequest request, IAsyncEnumerator<CommandReceipt>? receipts, CancelSource reading)
    {
        var token = reading.Token;
        var attempt = 1;
        var failures = 0;
        var quietSince = Stopwatch.GetTimestamp();
        try
        {
            while (true)
            {
                Exception? failure = null;
                try
                {
                    receipts ??= receiptTransport!(request.Id, token).GetAsyncEnumerator(token);
                    while (await receipts.MoveNextAsync().ConfigureAwait(false))
                    {
                        var receipt = receipts.Current;
                        RecordReceipt(receipt);
                        failures = 0;
                        quietSince = Stopwatch.GetTimestamp();
                        if (receipt.Status != CommandStatus.Pending)
                        {
                            return Finished(request, receipt, attempt);
                        }
                    }
                }
                catch (Exception exception)
                    when (!token.IsCancellationRequested)
                {
                    switch (Classify(exception, reattached: attempt > 1))
                    {
                        case CommandEnding.Lost:
                            return Lost(request, attempt, exception, "The server no longer holds this command's outcome. It may have run.");
                        case CommandEnding.Refused:
                            return Lost(request, attempt, exception, $"The server would not say what became of this command ({Refusal(exception)}). It may have run.");
                    }

                    failure = exception;
                }
                finally
                {
                    if (receipts is not null)
                    {
                        await receipts.DisposeAsync().ConfigureAwait(false);
                    }

                    receipts = null;
                }

                // Ended before the outcome — cut, or ended by the server to bound its lifetime — so it
                // is asked for by id, which answers the same stream while it runs and the outcome after.
                if (receiptTransport is null)
                {
                    return Lost(request, attempt, failure, "The command's connection ended before its outcome, and this client's transport cannot ask for it again.");
                }

                var delay = Reconnect.NextDelay(new(failures, Stopwatch.GetElapsedTime(quietSince), failure));
                if (delay is not { } wait)
                {
                    return Lost(request, attempt, failure, "The command's connection ended before its outcome, and the retry policy declined to ask for it again.");
                }

                failures++;
                attempt++;
                ReportCommand(request, ScryCommandActivityKind.Reattaching, attempt, failure: failure);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
            when (token.IsCancellationRequested)
        {
            return Lost(request, attempt, failure: null, "The client was disposed before the command's outcome arrived.");
        }
        catch (Exception exception)
        {
            // A custom transport that throws where it should have answered: still an outcome, never a
            // fault on a task a panel is awaiting.
            return Lost(request, attempt, exception, Shown(exception));
        }
        finally
        {
            reading.Dispose();
#pragma warning disable CS8601 // Possible null reference assignment.
            following.TryRemove(request.Id, out var _);
#pragma warning restore CS8601 // Possible null reference assignment.
        }
    }

    enum CommandEnding
    {
        AskAgain,
        Lost,
        Refused
    }

    // What ended a connection a pending command was being answered on. The command was accepted before
    // any of these, so none of them can say it was not done — a receipt alone says that — and what is
    // not worth asking again past leaves the outcome unknown.
    static CommandEnding Classify(Exception exception, bool reattached) =>
        exception switch
        {
            // Asked for by id and not found: pruned, never held on this node, or asked of a server that
            // no longer serves commands at all.
            ScryRequestException {StatusCode: HttpStatusCode.NotFound} or NotSupportedException when reattached => CommandEnding.Lost,

            // About the moment rather than the command.
            ScryRequestException {Code: ScryErrorCode.ExecutionFailed} => CommandEnding.AskAgain,
            ScryRequestException
                {
                    Code: ScryErrorCode.Unknown
                } unknown
                when (int) unknown.StatusCode >= 500 ||
                     unknown.StatusCode is
                         HttpStatusCode.RequestTimeout or
                         HttpStatusCode.TooManyRequests => CommandEnding.AskAgain,
            HttpRequestException or IOException or TimeoutException or OperationCanceledException => CommandEnding.AskAgain,

            // A rejection asking again would meet again — an expired token's 401, a denial — which is
            // about the asking and says nothing about the handler. Once read as a failed command, with
            // whatever body the refusal came in as its reason, though the handler may well have run.
            _ => CommandEnding.Refused
        };

    ScryCommandOutcome Finished(CommandRequest request, CommandReceipt receipt, int attempt)
    {
        Settled(request.Id);
        if (receipt.Status == CommandStatus.Completed)
        {
            ReportCommand(request, ScryCommandActivityKind.Completed, attempt, receipt);
            return ScryCommandOutcome.Final(request.Command, request.Id, ScryCommandStatus.Completed, receipt.Result, error: null);
        }

        ReportCommand(request, ScryCommandActivityKind.Failed, attempt, receipt);
        return ScryCommandOutcome.Final(request.Command, request.Id, ScryCommandStatus.Failed, result: null, receipt.Error, receipt.Errors);
    }

    ScryCommandOutcome Lost(CommandRequest request, int attempt, Exception? failure, string why)
    {
        // The mailbox said how it ended while this was still asking: that is its outcome.
        if (Overheard(request.Id) is { } receipt)
        {
            return Finished(request, receipt, attempt);
        }

        // Not remembered as settled: should the mailbox come to know how it ended, that is shown.
        NotSent(request.Id);
        ReportCommand(request, ScryCommandActivityKind.Unknown, attempt, failure: failure);
        return ScryCommandOutcome.Final(request.Command, request.Id, ScryCommandStatus.Unknown, result: null, why);
    }

    // What a person reads: the server's message, not the envelope it came in.
    static string Shown(Exception exception) =>
        exception switch
        {
            ScryRequestException request => ScryJson.TryDeserializeError(request.Body)?.Error ?? request.Message,
            _ => exception.Message
        };

    // Why a server would not answer for a command, as a person reads it: the endpoint's own message
    // where there is one, and otherwise the status alone — a gateway's HTML page is not a reason.
    static string Refusal(Exception exception)
    {
        if (exception is not ScryRequestException request)
        {
            return exception.Message;
        }

        if (ScryJson.TryDeserializeError(request.Body) is {Error.Length: > 0} error)
        {
            return error.Error;
        }

        return $"{(int) request.StatusCode} {request.StatusCode}";
    }

    void RecordReceipt(CommandReceipt receipt)
    {
        if (receipt.Stamp is { } stamp)
        {
            RecordServerStamp(stamp);
        }
    }

    void ReportCommand(
        CommandRequest request,
        ScryCommandActivityKind kind,
        int attempt,
        CommandReceipt? receipt = null,
        Exception? failure = null)
    {
        if (CommandActivity is not { } handler)
        {
            return;
        }

        try
        {
            handler(
                new()
                {
                    Id = request.Id,
                    Command = request.Command,
                    Kind = kind,
                    Request = request,
                    Receipt = receipt,
                    Failure = failure,
                    Attempt = attempt
                });
        }
        catch
        {
            // A diagnostic that cannot be delivered is no reason to lose a command's outcome.
        }
    }

    /// <summary>
    /// Stops following every pending command, each of which ends <see cref="ScryCommandStatus.Unknown"/>,
    /// and ends its connection. A command a bus carries is not stopped: its worker finishes it whether
    /// anyone is still asking. One the server was handling in its request is, since its connection ended.
    /// </summary>
    public void Dispose() =>
        disposing.Cancel();

    /// <summary>As <see cref="Dispose"/>, and waits for every pending command's outcome to be settled.</summary>
    public async ValueTask DisposeAsync()
    {
        await disposing.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(following.Values).ConfigureAwait(false);
        Task? reading;
        lock (mailboxSync)
        {
            reading = mailboxReading;
        }

        if (reading is not null)
        {
            await reading.ConfigureAwait(false);
        }
    }

    IAsyncEnumerable<CommandReceipt> PostCommandAsync(HttpClient http, [Uri] string endpoint, CommandRequest request, Cancel cancel) =>
        ReceiptsAsync(http, HttpMethod.Post, endpoint, JsonBody(ScryJson.SerializeToUtf8(request)), bareRefusalIsNotServing: true, cancel);

    IAsyncEnumerable<CommandReceipt> UploadCommandAsync(HttpClient http, [Uri] string endpoint, UploadContent upload, Cancel cancel) =>
        ReceiptsAsync(http, HttpMethod.Post, endpoint, upload, bareRefusalIsNotServing: true, cancel);

    IAsyncEnumerable<CommandReceipt> GetReceiptAsync(HttpClient http, [Uri] string endpoint, Guid id, Cancel cancel) =>
        ReceiptsAsync(http, HttpMethod.Get, $"{endpoint}/{id:D}", body: null, bareRefusalIsNotServing: false, cancel);

    /// <summary>
    /// Reads a command's answer: one receipt where the server decided it within its sync window, and
    /// otherwise its receipts as server-sent events, framed as a live query's answers are — ended by
    /// the outcome, or by an <c>end</c> the server sent to bound the stream's life, or cut.
    /// </summary>
    async IAsyncEnumerable<CommandReceipt> ReceiptsAsync(
        HttpClient http,
        HttpMethod method,
        [Uri] string endpoint,
        HttpContent? body,
        bool bareRefusalIsNotServing,
        [EnumeratorCancellation] Cancel cancel)
    {
        using var message = new HttpRequestMessage(method, endpoint)
        {
            Content = body
        };
        message.Headers.Accept.Add(new("application/json"));
        message.Headers.Accept.Add(new(ScryLive.ContentType));
        message.Options.Set(streamingResponse, true);

        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
        RecordServerHeaders(response);

        if (!response.IsSuccessStatusCode)
        {
            // language=json
            var error = await response.Content.ReadAsByteArrayAsync(cancel);

            // No such route, and no word from the endpoint: the server has not said how many commands
            // it will hold, so it maps none. A 404 with the endpoint's own body is the target, not the route.
            if (bareRefusalIsNotServing &&
                response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed &&
                ScryJson.TryDeserializeError(error) is not {Error.Length: > 0})
            {
                throw CommandsNotEnabled();
            }

            throw ResponseFailure.Read(response.StatusCode, error);
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType == "application/json")
        {
            yield return ScryJson.DeserializeReceipt(await ResponseBody.ReadAsync(response.Content, cancel));
            yield break;
        }

        // A success that is neither is somebody else's answer — a single-page app's fallback route
        // serving its index page for a path the server does not map, usually.
        if (mediaType != ScryLive.ContentType)
        {
            throw CommandsNotEnabled();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        var events = SseParser.Create(stream, (_, data) => data.ToArray());
        await foreach (var item in events.EnumerateAsync(cancel))
        {
            switch (item.EventType)
            {
                case ScryLive.Result:
                    yield return ScryJson.DeserializeReceipt(item.Data);
                    break;

                case ScryLive.Error:
                    throw ResponseFailure.Read(item.Data);

                case ScryLive.End:
                    yield break;
            }

            // A heartbeat, or an event from a server newer than this client.
        }
    }

    async Task<CommandCapabilities?> GetCapabilitiesAsync(HttpClient http, [Uri] string endpoint, Cancel cancel)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, endpoint);
        message.Headers.Accept.Add(new("application/json"));
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
        RecordServerHeaders(response);

        // No route: commands are off, and there is nothing this caller may send.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            return null;
        }

        // language=json
        var body = await ResponseBody.ReadAsync(response.Content, cancel);
        if (!response.IsSuccessStatusCode)
        {
            throw ResponseFailure.Read(response.StatusCode, body);
        }

        if (response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return null;
        }

        return ScryJson.DeserializeCapabilities(body);
    }

    static NotSupportedException CommandsNotEnabled() =>
        new(
            """
            This server is not serving commands.
            Set ScryOptions.MaxPendingCommands to how many it may have in flight at once, which is what maps the routes.
            """);
}
