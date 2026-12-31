namespace Scry;

public sealed partial class ScryClient
{
    // How many of this client's own finished commands it remembers, to know one the mailbox lists as
    // its own rather than as another client's.
    const int rememberedOutcomes = 1024;

    // Whether the server keeps a mailbox for this caller: unknown, which is zero, until it says, through its
    // capabilities or by answering for one.
    const int mailboxKept = 1;
    const int mailboxAbsent = 2;

    Func<Cancel, IAsyncEnumerable<CommandMailbox>>? mailboxTransport;
    Func<CommandAcknowledgement, Cancel, Task>? acknowledgeTransport;
    Lock mailboxSync = new();
    Task? mailboxReading;
    TaskCompletionSource mailboxRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Dictionary<Guid, (ScryPendingCommand Listed, TaskCompletionSource<ScryCommandOutcome> Outcome)> adopted = [];
    HashSet<Guid> sending = [];

    // How the mailbox said a command this client is still following ended. Its follower is left to
    // say so, and is handed this where it loses track of the command instead.
    Dictionary<Guid, CommandReceipt> overheard = [];
    HashSet<Guid> settled = [];
    Queue<Guid> settledOrder = new();
    volatile int serverMailbox;

    /// <summary>
    /// Whether this client tells the server, by itself, that an outcome reached it: each one it
    /// surfaced, whether it was the first answer to a command this client sent, came at the end of
    /// following one, or was told by the mailbox. On unless
    /// set. Off, nothing is acknowledged until the application calls <see cref="AcknowledgeAsync"/> —
    /// for one that counts an outcome as delivered only once a person has seen it.
    /// </summary>
    /// <remarks>
    /// An outcome nobody acknowledges is told again to every client of the caller that follows the
    /// mailbox, each time one connects, until the server gives up keeping it.
    /// </remarks>
    public bool AcknowledgeOutcomes { get; set; } = true;

    /// <summary>
    /// Follows the caller's command mailbox, where the server keeps one: the commands still being
    /// handled and the outcomes not yet acknowledged, whichever of the caller's clients sent them —
    /// another tab, another machine, this page before it was reloaded. Each is listed in
    /// <see cref="PendingWork"/> as <see cref="ScryPendingCommand.SentElsewhere"/>, completes there
    /// when its outcome arrives, and raises <see cref="CommandActivity"/>.
    /// </summary>
    /// <param name="cancel">Stops waiting for the first read. Never stops the following.</param>
    /// <returns>
    /// Completes once the mailbox has been read for the first time. Faults where the server keeps no
    /// mailbox, the caller has no name to keep one under, or the transport cannot read one; the
    /// mailbox is then not followed, and this can be called again.
    /// </returns>
    /// <remarks>
    /// One connection, kept open and asked for again under <see cref="Reconnect"/> until the client is
    /// disposed. Calling it again while it is followed starts nothing.
    /// </remarks>
    public Task FollowMailboxAsync(Cancel cancel = default)
    {
        ObjectDisposedException.ThrowIf(disposing.IsCancellationRequested, this);
        if (mailboxTransport is null)
        {
            throw new NotSupportedException(
                """
                This client's transport does not read a command mailbox.
                Construct the client with a mailbox transport (ScryClient.ForHttp does).
                """);
        }

        Task first;
        lock (mailboxSync)
        {
            if (mailboxReading is null)
            {
                mailboxRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
                mailboxReading = ReadMailbox(mailboxRead, SynchronizationContext.Current);
            }

            first = mailboxRead.Task;
        }

        return first.WaitAsync(cancel);
    }

    /// <summary>
    /// Tells the server that the outcomes of these commands reached this caller, so it does not tell
    /// them again. What an application calls where <see cref="AcknowledgeOutcomes"/> is off. An id
    /// that is not the caller's, or has not finished, changes nothing.
    /// </summary>
    public Task AcknowledgeAsync(IEnumerable<Guid> ids, Cancel cancel = default)
    {
        ObjectDisposedException.ThrowIf(disposing.IsCancellationRequested, this);
        if (acknowledgeTransport is not { } transport)
        {
            throw new NotSupportedException(
                """
                This client's transport does not acknowledge command outcomes.
                Construct the client with an acknowledge transport (ScryClient.ForHttp does).
                """);
        }

        List<Guid> named = [.. ids.Distinct()];
        if (named.Count == 0)
        {
            return Task.CompletedTask;
        }

        return transport(CommandAcknowledgement.Create(named), cancel);
    }

    bool MailboxKept =>
        serverMailbox == mailboxKept;

    async Task ReadMailbox(TaskCompletionSource read, SynchronizationContext? context)
    {
        var token = disposing.Token;
        var failures = 0;
        var quietSince = Stopwatch.GetTimestamp();
        try
        {
            while (true)
            {
                Exception? failure = null;
                try
                {
                    await foreach (var document in mailboxTransport!(token).ConfigureAwait(false))
                    {
                        failures = 0;
                        quietSince = Stopwatch.GetTimestamp();
                        serverMailbox = mailboxKept;
                        if (document.Stamp is { } stamp)
                        {
                            RecordServerStamp(stamp);
                        }

                        await Deliver(document, context).ConfigureAwait(false);
                        read.TrySetResult();
                    }
                }
                catch (Exception exception)
                    when (!token.IsCancellationRequested)
                {
                    // A refusal asking again would meet again: no mailbox, no caller, not allowed. One
                    // reader too many is not that: the place a cut connection held is given back.
                    if (WasRefused(exception) &&
                        exception is not ScryRequestException {Code: ScryErrorCode.CommandLimit})
                    {
                        Unfollow(read, exception);
                        return;
                    }

                    failure = exception;
                }

                // Ended, or cut: read again, from the whole mailbox, which is what a connection opens with.
                if (Reconnect.NextDelay(new(failures, Stopwatch.GetElapsedTime(quietSince), failure)) is not { } wait)
                {
                    Unfollow(read, failure ?? new IOException("The mailbox's connection ended, and the retry policy declined to open it again."));
                    return;
                }

                failures++;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
            when (token.IsCancellationRequested)
        {
            read.TrySetCanceled(token);

            // Nothing more will be heard of what was listed from the mailbox: each ends unknown here.
            Guid[] listed;
            lock (mailboxSync)
            {
                listed = [.. adopted.Keys];
            }

            foreach (var id in listed)
            {
                Withdraw(id);
            }
        }
        catch (Exception exception)
        {
            // A custom transport that threw where it should have answered.
            Unfollow(read, exception);
        }
    }

    void Unfollow(TaskCompletionSource read, Exception exception)
    {
        lock (mailboxSync)
        {
            mailboxReading = null;
        }

        read.TrySetException(exception);
    }

    // One document: what changed, or — where it is whole — everything there is.
    Task Deliver(CommandMailbox document, SynchronizationContext? context)
    {
        List<Guid> reached = [];
        HashSet<Guid> listed = [];
        foreach (var entry in document.Entries)
        {
            listed.Add(entry.Id);
            if (entry.Acknowledged == true)
            {
                Withdraw(entry.Id);
                continue;
            }

            if (entry.Receipt is not { } receipt)
            {
                continue;
            }

            switch (Whose(entry.Id, receipt))
            {
                case Sender.ThisClientSending:
                    // Its own follower has it, and acknowledges it when it lands.
                    continue;
                case Sender.ThisClientSettled:
                    // Already shown here, by the answer the command itself was given.
                    if (receipt.Status != CommandStatus.Pending)
                    {
                        reached.Add(entry.Id);
                    }

                    continue;
            }

            if (Adopt(entry, receipt, context))
            {
                reached.Add(entry.Id);
            }
        }

        // A whole mailbox that no longer lists a command this client adopted: acknowledged elsewhere,
        // or given up on, while this client was not connected to hear it.
        if (document.Whole == true)
        {
            List<Guid> gone;
            lock (mailboxSync)
            {
                gone = [.. adopted.Keys.Where(_ => !listed.Contains(_))];
            }

            foreach (var id in gone)
            {
                Withdraw(id);
            }
        }

        if (AcknowledgeOutcomes)
        {
            return QuietlyAcknowledge(reached);
        }

        return Task.CompletedTask;
    }

    enum Sender
    {
        Another,
        ThisClientSending,
        ThisClientSettled
    }

    Sender Whose(Guid id, CommandReceipt receipt)
    {
        lock (mailboxSync)
        {
            if (sending.Contains(id))
            {
                // Kept under the same lock the follower gives the command up under, so an outcome
                // told here is either handed to it or, where it has already gone, adopted.
                if (receipt.Status != CommandStatus.Pending)
                {
                    overheard[id] = receipt;
                }

                return Sender.ThisClientSending;
            }

            if (settled.Contains(id))
            {
                return Sender.ThisClientSettled;
            }

            return Sender.Another;
        }
    }

    // Lists a command another client sent, and completes it where its outcome is in hand. True where
    // an outcome was surfaced, which is what there is to acknowledge.
    bool Adopt(CommandMailboxEntry entry, CommandReceipt receipt, SynchronizationContext? context)
    {
        (ScryPendingCommand Listed, TaskCompletionSource<ScryCommandOutcome> Outcome) held;
        var request = CommandRequest.Create(entry.Command, entry.Id, noPayload, SchemaStamp);
        var added = false;
        // Made outside the lock, since a label is the application's code.
        IReadOnlyList<string?> keys = [.. (entry.Keys ?? []).Select(Key)];
        var label = CommandLabels.For(entry.Command, entry.Target, keys, entry.Payload);
        lock (mailboxSync)
        {
            if (!adopted.TryGetValue(entry.Id, out held))
            {
                var outcome = new TaskCompletionSource<ScryCommandOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                var listed = new ScryPendingCommand(
                    entry.Command,
                    entry.Id,
                    entry.Target,
                    keys,
                    label,
                    entry.Accepted.ToLocalTime(),
                    outcome.Task)
                {
                    SentElsewhere = true
                };
                held = (listed, outcome);
                adopted[entry.Id] = held;
                added = true;
            }
        }

        if (added)
        {
            PendingWork.Add(held.Listed, context);
            _ = Unlist(held.Listed, held.Outcome.Task);
            ReportCommand(request, ScryCommandActivityKind.Pending, attempt: 1, receipt: receipt);
        }

        if (receipt.Status == CommandStatus.Pending)
        {
            return false;
        }

        lock (mailboxSync)
        {
            adopted.Remove(entry.Id);
            Remember(entry.Id);
        }

        if (receipt.Status == CommandStatus.Completed)
        {
            ReportCommand(request, ScryCommandActivityKind.Completed, attempt: 1, receipt);
            held.Outcome.TrySetResult(ScryCommandOutcome.Final(entry.Command, entry.Id, ScryCommandStatus.Completed, receipt.Result, error: null));
            return true;
        }

        ReportCommand(request, ScryCommandActivityKind.Failed, attempt: 1, receipt);
        held.Outcome.TrySetResult(ScryCommandOutcome.Final(entry.Command, entry.Id, ScryCommandStatus.Failed, result: null, receipt.Error, receipt.Errors));
        return true;
    }

    // A key value as a pending command carries its keys: in its wire spelling.
    // What an adopted command is listed with: its payload was another client's to send.
    static JsonElement noPayload = JsonDocument.Parse("{}").RootElement.Clone();

    static string? Key(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => value.GetString(),
            _ => value.GetRawText()
        };

    // An adopted command that has left the mailbox before this client was told how it ended: another
    // client was, so there is nothing here left to show.
    void Withdraw(Guid id)
    {
        (ScryPendingCommand Listed, TaskCompletionSource<ScryCommandOutcome> Outcome) held;
        lock (mailboxSync)
        {
            if (!adopted.Remove(id, out held))
            {
                return;
            }
        }

        PendingWork.Remove(held.Listed);
        held.Outcome.TrySetResult(
            ScryCommandOutcome.Final(
                held.Listed.Command,
                id,
                ScryCommandStatus.Unknown,
                result: null,
                "Its outcome was read by another of this caller's clients."));
    }

    // Called with every command this client sends, before it is sent: the mailbox may list it before
    // the server has answered for it.
    void Sending(Guid id)
    {
        lock (mailboxSync)
        {
            sending.Add(id);
        }
    }

    // A command this client sent that the server never accepted: there is nothing of it anywhere.
    void NotSent(Guid id)
    {
        lock (mailboxSync)
        {
            sending.Remove(id);
            overheard.Remove(id);
        }
    }

    // A command this client lost track of: how the mailbox said it ended, where it had.
    CommandReceipt? Overheard(Guid id)
    {
        lock (mailboxSync)
        {
            if (overheard.Remove(id, out var receipt))
            {
                return receipt;
            }

            sending.Remove(id);
            return null;
        }
    }

    // A command this client sent, whose end it has surfaced. Acknowledged where the server is known to
    // keep a mailbox, however the outcome arrived: a command answered with its outcome at once may be
    // kept too (handled in its request under Keep, or carried and finished within the server's sync
    // window), and is left out of the caller's other clients only for as long as the server's grace,
    // waiting on this. An id the server did not keep changes nothing there. A server not yet heard
    // from is not asked, so one that keeps none is never sent an acknowledgement it has no route for;
    // the outcome is told again, and acknowledged then.
    void Settled(Guid id)
    {
        lock (mailboxSync)
        {
            sending.Remove(id);
            overheard.Remove(id);
            Remember(id);
        }

        if (AcknowledgeOutcomes &&
            MailboxKept)
        {
            _ = QuietlyAcknowledge([id]);
        }
    }

    // Called under mailboxSync.
    void Remember(Guid id)
    {
        if (!settled.Add(id))
        {
            return;
        }

        settledOrder.Enqueue(id);
        while (settledOrder.Count > rememberedOutcomes)
        {
            settled.Remove(settledOrder.Dequeue());
        }
    }

    // An acknowledgement that fails costs a repeat and nothing else: the outcome is told again, and
    // acknowledged then.
    async Task QuietlyAcknowledge(IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0 ||
            acknowledgeTransport is not { } transport)
        {
            return;
        }

        try
        {
            await transport(CommandAcknowledgement.Create([.. ids]), disposing.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // A server with no mailbox says so once, and is not asked again.
            if (exception is NotSupportedException or ScryRequestException {StatusCode: HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed})
            {
                serverMailbox = mailboxAbsent;
            }
        }
    }

    // A command whose first answer never came, asked for once by its id where the server keeps a
    // mailbox: a command accepted before the connection was cut is there, on whichever node answers.
    // Null where it is not, or nothing can be asked, which leaves the failure as it was.
    async Task<Task<ScryCommandOutcome>?> Reattached(CommandRequest request, Exception exception)
    {
        if (receiptTransport is not { } transport ||
            !MailboxKept ||
            disposing.IsCancellationRequested ||
            exception is OperationCanceledException ||
            WasRefused(exception))
        {
            return null;
        }

        var reading = CancelSource.CreateLinkedTokenSource(disposing.Token);
        IAsyncEnumerator<CommandReceipt>? receipts = null;
        CommandReceipt first;
        try
        {
            receipts = transport(request.Id, reading.Token).GetAsyncEnumerator(reading.Token);
            first = await First(receipts).ConfigureAwait(false);
        }
        catch
        {
            if (receipts is not null)
            {
                await receipts.DisposeAsync().ConfigureAwait(false);
            }

            reading.Dispose();
            return null;
        }

        RecordReceipt(first);
        ReportCommand(request, ScryCommandActivityKind.Reattaching, attempt: 2, failure: exception);
        if (first.Status != CommandStatus.Pending)
        {
            await receipts.DisposeAsync().ConfigureAwait(false);
            reading.Dispose();
            return Task.FromResult(Finished(request, first, attempt: 2));
        }

        ReportCommand(request, ScryCommandActivityKind.Pending, attempt: 2, receipt: first);
        var follower = Follow(request, receipts, reading);
        following[request.Id] = follower;
        if (follower.IsCompleted)
        {
            following.TryRemove(request.Id, out var _);
        }

        return follower;
    }

    async IAsyncEnumerable<CommandMailbox> GetMailboxAsync(HttpClient http, [Uri] string endpoint, [EnumeratorCancellation] Cancel cancel)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, endpoint);
        message.Headers.Accept.Add(new(ScryLive.ContentType));
        message.Options.Set(streamingResponse, true);
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
        RecordServerHeaders(response);
        if (!response.IsSuccessStatusCode)
        {
            // language=json
            var error = await response.Content.ReadAsByteArrayAsync(cancel);

            // No such route, and no word from the endpoint: the server keeps no mailbox.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed &&
                ScryJson.TryDeserializeError(error) is not {Error.Length: > 0})
            {
                throw MailboxNotKept();
            }

            throw ResponseFailure.Read(response.StatusCode, error);
        }

        // A success that is not a stream is somebody else's answer, as a command's is.
        if (response.Content.Headers.ContentType?.MediaType != ScryLive.ContentType)
        {
            throw MailboxNotKept();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        var events = SseParser.Create(stream, (_, data) => data.ToArray());
        await foreach (var item in events.EnumerateAsync(cancel))
        {
            switch (item.EventType)
            {
                case ScryLive.Result:
                    yield return ScryJson.DeserializeMailbox(item.Data);
                    break;

                case ScryLive.Error:
                    throw ResponseFailure.Read(item.Data);

                case ScryLive.End:
                    yield break;
            }

            // A heartbeat, or an event from a server newer than this client.
        }
    }

    async Task PostAcknowledgementAsync(HttpClient http, [Uri] string endpoint, CommandAcknowledgement acknowledgement, Cancel cancel)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
        message.Content = JsonBody(ScryJson.SerializeToUtf8(acknowledgement));
        message.Headers.Accept.Add(new("application/json"));
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
        RecordServerHeaders(response);
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        // language=json
        var error = await response.Content.ReadAsByteArrayAsync(cancel);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed &&
            ScryJson.TryDeserializeError(error) is not {Error.Length: > 0})
        {
            throw MailboxNotKept();
        }

        throw ResponseFailure.Read(response.StatusCode, error);
    }

    static NotSupportedException MailboxNotKept() =>
        new(
            """
            This server keeps no command mailbox.
            Turn one on with ScryOptions.UseCommandMailbox, which is what maps the routes.
            """);
}
