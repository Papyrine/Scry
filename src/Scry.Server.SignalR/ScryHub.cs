namespace Scry;

/// <summary>
/// The Scry query surface over a SignalR hub: what <c>MapScry</c> serves over HTTP, served over one
/// connection instead. What it is for is live queries — a page holding a dozen of them holds one
/// socket rather than a dozen requests — and for a host that already routes everything through
/// SignalR. Map it with <c>MapScryHub</c>, and derive from it to carry an <c>[Authorize]</c>.
/// </summary>
/// <remarks>
/// <para>
/// Requests arrive and answers leave as strings of the same JSON the HTTP endpoints speak, read and
/// written by <see cref="ScryJson"/>. A hub would otherwise bind its arguments with its own
/// serializer, whose options know nothing of what makes the wire format fail closed — an unknown
/// member refused, a duplicated property refused, a null array element refused — and would write a
/// result's enums as numbers.
/// </para>
/// <para>
/// Everything a query is subject to applies unchanged, because it is the same processor: validation,
/// the allow-list, row policies, auditing, and for a live query the limits on how many may be open.
/// SignalR itself puts no bound on how many streams one client starts.
/// </para>
/// <para>
/// Row policies are given the headers of the request that opened the connection, since a hub call has
/// none of its own, and what they write to the response goes nowhere. Attachments are fetched over
/// HTTP as they always are: a hub has nothing to offer a download.
/// </para>
/// <para>
/// Commands are served here too, under the same limits, and their caller is decided as the HTTP
/// endpoint decides it — by <see cref="ScryOptions.Caller"/>, over the request that opened the
/// connection — so a command sent one way is the same caller's asked for again the other.
/// </para>
/// </remarks>
public class ScryHub(ScryProcessor processor, ScryOptions options, IServiceProvider services) :
    Hub
{
    /// <summary>Answers one query.</summary>
    public async Task<string> Query([Syntax(Syntax.Json)] string request)
    {
        if (Parse(request, out var parsed) is { } malformed)
        {
            return malformed;
        }

        try
        {
            using var output = new PooledBufferWriter();
            var limited = ResponseBudget.For(options)?.Charging(output) ?? output;
            await processor.TryExecuteBufferedAsync(
                parsed,
                Data,
                services,
                RequestHeaders,
                new HeaderDictionary(),
                limited,
                cancel: Context.ConnectionAborted,
                caller: Recorded);

            return Encoding.UTF8.GetString(output.WrittenMemory.Span);
        }
        catch (Exception exception)
            when (!Context.ConnectionAborted.IsCancellationRequested)
        {
            return Failure(exception, Drifted(parsed));
        }
    }

    /// <summary>Answers several queries at once.</summary>
    public async Task<string> Batch([Syntax(Syntax.Json)] string request)
    {
        QueryBatchRequest parsed;
        try
        {
            parsed = ScryJson.DeserializeBatchRequest(request);
        }
        catch (ScryWireException exception)
        {
            return Failure(exception.Message, ScryErrorCode.WireFormat);
        }

        try
        {
            using var output = new PooledBufferWriter();
            await processor.ExecuteBatchBufferedAsync(
                parsed,
                Data,
                services,
                RequestHeaders,
                new HeaderDictionary(),
                output,
                binary: null,
                budget: ResponseBudget.For(options),
                cancel: Context.ConnectionAborted,
                caller: Recorded);
            return Encoding.UTF8.GetString(output.WrittenMemory.Span);
        }
        catch (Exception exception)
            when (!Context.ConnectionAborted.IsCancellationRequested)
        {
            return Failure(exception, drifted: false);
        }
    }

    /// <summary>
    /// Answers one query a row at a time: the lines the stream endpoint writes, its opening and
    /// closing markers included, so the client reads them with the reader it already has.
    /// </summary>
    public async IAsyncEnumerable<string> Stream([Syntax(Syntax.Json)] string request, [EnumeratorCancellation] Cancel cancel)
    {
        if (Parse(request, out var parsed) is { } malformed)
        {
            yield return malformed;
            yield break;
        }

        var drifted = Drifted(parsed);
        string? failure = null;
        ScryStreamMarker? begin = null;
        IAsyncEnumerable<ReadOnlyMemory<byte>>? rows = null;
        try
        {
            (begin, _, rows) = await processor.StreamBufferedAsync(
                parsed,
                Data,
                services,
                RequestHeaders,
                new HeaderDictionary(),
                cancel,
                budget: ResponseBudget.For(options),
                caller: Recorded);
        }
        catch (Exception exception)
            when (!cancel.IsCancellationRequested)
        {
            failure = Failure(exception, drifted);
        }

        if (failure is not null)
        {
            yield return failure;
            yield break;
        }

        yield return ScryJson.Serialize(begin!);
        await using var enumerator = rows!.GetAsyncEnumerator(cancel);
        while (true)
        {
            try
            {
                if (!await enumerator.MoveNextAsync())
                {
                    break;
                }
            }
            catch (Exception exception)
                when (!cancel.IsCancellationRequested)
            {
                failure = Failure(exception, drifted);
            }

            if (failure is not null)
            {
                yield return failure;
                yield break;
            }

            yield return Encoding.UTF8.GetString(enumerator.Current.Span);
        }

        yield return ScryJson.Serialize(
            new ScryStreamMarker
            {
                Kind = ScryStream.End
            });
    }

    /// <summary>
    /// Answers one query, and again whenever its answer changes, until the client stops the stream, the
    /// connection goes, or the subscription reaches its lifetime. Each item is a complete response; a
    /// failure is a closing marker.
    /// </summary>
    /// <remarks>
    /// <para>
    /// At <see cref="ScryOptions.SubscriptionLifetime"/> the stream ends, and the client asks
    /// again over the same connection: a new invocation, with a new scope, so nothing a policy resolved
    /// for the old one outlives it.
    /// </para>
    /// <para>
    /// Who the caller is was decided once, when the connection was opened, and asking again over the
    /// same connection does not decide it again. So when the ticket that opened the connection expires,
    /// the connection is aborted rather than the stream ended, and the client has to connect afresh,
    /// authenticated as any new connection is.
    /// </para>
    /// </remarks>
    public async IAsyncEnumerable<string> Subscribe([Syntax(Syntax.Json)] string request, [EnumeratorCancellation] Cancel cancel)
    {
        if (Parse(request, out var parsed) is { } malformed)
        {
            yield return malformed;
            yield break;
        }

        var (due, expired) = Deadline();
        if (Passed(due))
        {
            // Nothing is run for a caller whose ticket has already lapsed, nor asked again in a loop
            // where the lifetime is zero: the client's own delay bounds what comes next.
            if (expired)
            {
                Context.Abort();
            }

            yield break;
        }

        // Over HTTP a server with no limit set maps no route. A hub's methods are its type's, so the
        // nearest thing to an absent capability is one that says it is absent — as a rejection rather
        // than as a limit reached, since a limit is worth asking again about and this is not.
        if (options.MaxSubscriptions <= 0)
        {
            yield return Failure(
                $"This server is not serving live queries: ScryOptions.{nameof(options.MaxSubscriptions)} is zero.",
                ScryErrorCode.Validation);
            yield break;
        }

        var drifted = Drifted(parsed);
        string? failure = null;
        var ended = false;
        using var ending = CancelSource.CreateLinkedTokenSource(cancel);
        if (due is { } at)
        {
            var wait = at - DateTimeOffset.UtcNow;
            if (wait < longestTimer)
            {
                ending.CancelAfter(wait < TimeSpan.Zero ? TimeSpan.Zero : wait);
            }
        }

        await using var answers = processor
            .SubscribeBuffered(
                parsed,
                Data,
                services,
                RequestHeaders,
                new HeaderDictionary(),
                // Counted against the caller ScryOptions.Caller names, as a subscription over HTTP is,
                // so that one caller's subscriptions are one count whichever way they were opened.
                // Recorded under the same name.
                Caller,
                ending.Token)
            .GetAsyncEnumerator(ending.Token);
        while (true)
        {
            try
            {
                if (!await answers.MoveNextAsync())
                {
                    break;
                }
            }
            catch (Exception exception)
                when (!ending.IsCancellationRequested)
            {
                failure = Failure(exception, drifted);
            }
            catch (Exception)
                when (!cancel.IsCancellationRequested)
            {
                // The deadline, not the client: whatever the run was doing when it passed is abandoned.
                ended = true;
            }

            if (failure is not null)
            {
                yield return failure;
                yield break;
            }

            if (ended)
            {
                if (expired)
                {
                    Context.Abort();
                }

                yield break;
            }

            yield return Encoding.UTF8.GetString(answers.Current.Json.Span);
        }
    }

    // The longest wait a cancellation timer takes. A lifetime past it, about seven weeks, is one no
    // connection is expected to see out, and is treated as none.
    static TimeSpan longestTimer = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    /// <summary>
    /// When this subscription has to end: the configured lifetime from now, or the expiry of the
    /// ticket that authenticated the connection where that is sooner — as the HTTP endpoint decides it,
    /// from the feature the authentication middleware left on the request that opened the connection.
    /// </summary>
    (DateTimeOffset? At, bool Expired) Deadline()
    {
        var lifetime = options.SubscriptionLifetime is { } span
            ? DateTimeOffset.UtcNow + span
            : (DateTimeOffset?)null;
        var ticket = Context.GetHttpContext()?.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties?.ExpiresUtc;
        if (ticket is { } expires &&
            (lifetime is null || expires < lifetime))
        {
            return (expires, true);
        }

        return (lifetime, false);
    }

    static bool Passed(DateTimeOffset? deadline) =>
        deadline is { } due &&
        DateTimeOffset.UtcNow >= due;

    /// <summary>
    /// Sends one command, answering with its receipts: the final one alone where the command was handled
    /// here or finished within the sync window, and otherwise a pending one and then the final one. A
    /// refusal is the only item, as a coded closing marker, exactly as it would have been a status over
    /// HTTP.
    /// </summary>
    /// <remarks>
    /// The stream is the request. Stopping it stops a command being handled here, which then fails. One
    /// a dispatcher carries has been handed on, so stopping the stream stops only the waiting, and the
    /// command is asked for again with <see cref="Receipt"/>.
    /// </remarks>
    public async IAsyncEnumerable<string> Command([Syntax(Syntax.Json)] string request, [EnumeratorCancellation] Cancel cancel)
    {
        if (CommandsOff() is { } off)
        {
            yield return off;
            yield break;
        }

        // Over HTTP a body past the limit is refused unread. A hub has read it already — up to its own
        // MaximumReceiveMessageSize — so the limit is the same, applied as late as it can be.
        if (Encoding.UTF8.GetByteCount(request) > options.MaxCommandBytes)
        {
            yield return Failure($"A command body may be at most {options.MaxCommandBytes} bytes.", ScryErrorCode.PayloadTooLarge);
            yield break;
        }

        if (ParseCommand(request, out var parsed) is { } malformed)
        {
            yield return malformed;
            yield break;
        }

        var drifted = parsed.Stamp is { } stamp &&
                      stamp != processor.SchemaStamp;
        await foreach (var answer in Receipts(processor.SendCommand(parsed, services, RequestHeaders, Caller, cancel), drifted, cancel))
        {
            yield return answer;
        }
    }

    /// <summary>
    /// A command already sent, asked for again by its id — after the connection it was answered on went,
    /// or the stream was stopped — answered as <see cref="Command"/> is. Only for the caller that sent
    /// it: anyone else, and an id this server does not hold, is told alike that it is not found.
    /// </summary>
    public async IAsyncEnumerable<string> Receipt(string id, [EnumeratorCancellation] Cancel cancel)
    {
        if (CommandsOff() is { } off)
        {
            yield return off;
            yield break;
        }

        if (!Guid.TryParse(id, out var parsed))
        {
            yield return Failure("A command is asked for by the id it was sent with.", ScryErrorCode.WireFormat);
            yield break;
        }

        await foreach (var answer in Receipts(processor.Receipt(parsed, services, Caller, cancel), drifted: false, cancel))
        {
            yield return answer;
        }
    }

    /// <summary>
    /// The commands this caller may send and the capabilities it has, as the capabilities endpoint
    /// answers. With commands off and no capability that is nothing, as an HTTP host's unmapped route
    /// says: a client is told, rather than left with nothing known. A policy that threw is a coded
    /// marker, as every other method answers one, rather than a hub error the client could not tell from
    /// a dropped connection.
    /// </summary>
    public string Capabilities()
    {
        try
        {
            return ScryJson.Serialize(processor.Capabilities(Data, services, RequestHeaders, Caller));
        }
        catch (Exception exception)
        {
            return CommandFailure(exception, drifted: false);
        }
    }

    /// <summary>
    /// The caller's command mailbox, as the mailbox endpoint streams it: everything due first, then
    /// each change, for as long as the stream is read. A refusal — no mailbox, no caller, one reader
    /// too many — is the only item, as a coded closing marker.
    /// </summary>
    public async IAsyncEnumerable<string> Mailbox([EnumeratorCancellation] Cancel cancel)
    {
        if (MailboxOff() is { } off)
        {
            yield return off;
            yield break;
        }

        await foreach (var document in Items(processor.Mailbox(services, Caller, cancel), ScryJson.Serialize, drifted: false, cancel))
        {
            yield return document;
        }
    }

    /// <summary>
    /// A client saying which outcomes reached it, as the acknowledgement endpoint takes it. Answers
    /// null, or a coded marker where it was refused.
    /// </summary>
    public async Task<string?> Acknowledge([Syntax(Syntax.Json)] string request)
    {
        if (MailboxOff() is { } off)
        {
            return off;
        }

        if (Encoding.UTF8.GetByteCount(request) > options.MaxCommandBytes)
        {
            return Failure($"An acknowledgement may be at most {options.MaxCommandBytes} bytes.", ScryErrorCode.PayloadTooLarge);
        }

        try
        {
            await processor.AcknowledgeCommands(ScryJson.DeserializeAcknowledgement(request), services, Caller, Context.ConnectionAborted);
            return null;
        }
        catch (ScryWireException exception)
        {
            return Failure(exception.Message, ScryErrorCode.WireFormat);
        }
        catch (Exception exception)
        {
            return CommandFailure(exception, drifted: false);
        }
    }

    // As an HTTP host with no mailbox maps no route for one.
    [return: Json]
    string? MailboxOff()
    {
        if (CommandsOff() is { } off)
        {
            return off;
        }

        if (processor.HasCommandMailbox)
        {
            return null;
        }

        return Failure(
            $"This server keeps no command mailbox: ScryOptions.{nameof(options.UseCommandMailbox)} was not called.",
            ScryErrorCode.Validation);
    }

    // Receipts as the strings the client reads, and a refusal as the one item there is.
    static IAsyncEnumerable<string> Receipts(IAsyncEnumerable<CommandReceipt> receipts, bool drifted, Cancel cancel) =>
        Items(receipts, ScryJson.Serialize, drifted, cancel);

    static async IAsyncEnumerable<string> Items<T>(IAsyncEnumerable<T> receipts, Func<T, string> write, bool drifted, [EnumeratorCancellation] Cancel cancel)
    {
        string? failure = null;
        await using var enumerator = receipts.GetAsyncEnumerator(cancel);
        while (true)
        {
            try
            {
                if (!await enumerator.MoveNextAsync())
                {
                    break;
                }
            }
            catch (Exception exception)
                when (!cancel.IsCancellationRequested)
            {
                failure = CommandFailure(exception, drifted);
            }

            if (failure is not null)
            {
                yield return failure;
                yield break;
            }

            yield return write(enumerator.Current);
        }
    }

    // Over HTTP a server with no limit set maps no command route; here, as for live queries, the
    // nearest thing is a method that says the capability is absent.
    [return: Json]
    string? CommandsOff()
    {
        if (options.MaxPendingCommands > 0)
        {
            return null;
        }

        return Failure(
            $"This server is not serving commands: ScryOptions.{nameof(options.MaxPendingCommands)} is zero.",
            ScryErrorCode.Validation);
    }

    // Who is sending, as the HTTP endpoint decides it — from the request that opened the connection —
    // so a command sent over one is the same caller's when asked for again over the other.
    string? Caller
    {
        get
        {
            if (Context.GetHttpContext() is { } http)
            {
                return options.Caller(http);
            }

            return Context.UserIdentifier;
        }
    }

    // Who an answer is recorded under, where the disclosure audit is on: the same caller a command
    // is sent as. Not asked where the audit is off, so a host without it names nobody per query.
    string? Recorded
    {
        get
        {
            if (options.Disclosure is null)
            {
                return null;
            }

            return Caller;
        }
    }

    DbContext Data =>
        (DbContext)services.GetRequiredService(options.ContextType);

    // The headers of the request that opened the connection: the only ones a hub call has.
    IHeaderDictionary RequestHeaders =>
        Context.GetHttpContext()?.Request.Headers ?? new HeaderDictionary();

    bool Drifted(QueryRequest request) =>
        request.Stamp is { } stamp &&
        stamp != processor.SchemaStamp;

    // Null when the request was read; otherwise what to answer instead.
    [return: Json]
    static string? Parse([Json] string request, out QueryRequest parsed)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            parsed = ScryJson.DeserializeRequest(request);
            return null;
        }
        catch (ScryWireException exception)
        {
            // Never reaches the processor, so it is metered here, as the HTTP endpoint meters it.
            QueryRecorder.Malformed(Stopwatch.GetElapsedTime(started));
            parsed = null!;
            return Failure(exception.Message, ScryErrorCode.WireFormat);
        }
    }

    [return: Json]
    static string? ParseCommand([Json] string request, out CommandRequest parsed)
    {
        try
        {
            parsed = ScryJson.DeserializeCommandRequest(request);
            return null;
        }
        catch (ScryWireException exception)
        {
            parsed = null!;
            return Failure(exception.Message, ScryErrorCode.WireFormat);
        }
    }

    // The same answers the endpoints give, coded the same way: what the client did is repeated to
    // it, and anything else is the fixed text and nothing more.
    static string Failure(Exception exception, bool drifted) =>
        exception switch
        {
            ScryValidationException validation => Failure(validation.Message, ErrorCodes.Classify(validation)),
            ScryPermissionException permission => Failure(permission.Message, ScryErrorCode.Forbidden),
            ScrySubscriptionLimitException limit => Failure(limit.Message, ScryErrorCode.SubscriptionLimit),
            _ => Failure("Query execution failed.", ErrorCodes.Failed(drifted))
        };

    // As the command endpoint answers each: the caller's own doing in full, anything else as the
    // fixed text.
    static string CommandFailure(Exception exception, bool drifted) =>
        exception switch
        {
            ScryValidationException validation => Failure(validation.Message, ErrorCodes.Classify(validation), validation.Errors),
            ScryPermissionException permission => Failure(permission.Message, ScryErrorCode.Forbidden),
            ScryCommandNotFoundException notFound => Failure(notFound.Message, ScryErrorCode.NotFound),
            ScryCommandRefusedException refused => Failure(refused.Message, ScryErrorCode.Refused),
            ScryReadOnlyException readOnly => Failure(readOnly.Message, ScryErrorCode.ReadOnly),
            ScryCommandLimitException limit => Failure(limit.Message, ScryErrorCode.CommandLimit),
            _ => Failure("Command dispatch failed.", ErrorCodes.Failed(drifted))
        };

    [return: Json]
    static string Failure(string message, ScryErrorCode code, IReadOnlyList<CommandError>? errors = null) =>
        ScryJson.Serialize(
            new ScryStreamMarker
            {
                Kind = ScryStream.Error,
                Error = message,
                Code = code,
                Errors = errors
            });
}
