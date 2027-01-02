namespace Scry;

/// <summary>
/// The client entry point. Exposes allow-listed sources as <see cref="IQueryable{T}"/> and sends
/// translated queries to the server via a pluggable transport.
/// </summary>
public sealed partial class ScryClient
{
    Func<QueryRequest, ScryCall?, Cancel, Task<QueryResponse>> transport;
    Func<QueryRequest, ScryCall?, Cancel, IAsyncEnumerable<StreamedRow>>? streamTransport;
    Func<QueryBatchRequest, Cancel, Task<QueryBatchResponse>>? batchTransport;
    Func<AttachmentRequest, Cancel, Task<Stream?>>? attachmentTransport;
    Func<QueryRequest, ScryCall?, string?, long, Cancel, IAsyncEnumerable<LiveFrame>>? liveTransport;

    /// <summary>
    /// Creates a client over a custom transport. <paramref name="streamTransport"/>,
    /// <paramref name="batchTransport"/> and <paramref name="subscribeTransport"/> are optional: a
    /// transport that cannot stream simply has no <c>ToAsyncEnumerable</c>, one that cannot batch has
    /// no <see cref="Batch"/>, and one that cannot hold a query open has no <c>Live</c> — each says so
    /// rather than quietly buffering the whole result, sending a "batch" one query at a time, or
    /// polling and calling it live.
    /// </summary>
    /// <param name="transport">Answers one query.</param>
    /// <param name="streamTransport">Answers one query a row at a time.</param>
    /// <param name="batchTransport">Answers several queries at once.</param>
    /// <param name="subscribeTransport">
    /// Answers one query, and then answers it again each time the answer changes, until cancelled. A
    /// sequence that ends is asked for again under <see cref="Reconnect"/>, and one that throws ends
    /// the live query unless the failure is one a later attempt could get past.
    /// </param>
    /// <param name="commandTransport">
    /// Sends a command and yields its receipts: the final one alone, or a pending one and then the
    /// final one. A refusal throws before the first. A sequence that ends before the final receipt was
    /// cut, and the command is asked for again through <paramref name="receiptTransport"/>.
    /// </param>
    /// <param name="receiptTransport">
    /// Asks for a command already sent, by its id, yielding its receipts as
    /// <paramref name="commandTransport"/> does. Without it, a pending command whose connection ends
    /// is <see cref="ScryCommandStatus.Unknown"/>.
    /// </param>
    /// <param name="capabilitiesTransport">
    /// Reads the commands this caller may send. Without it <see cref="Can"/> answers false.
    /// </param>
    /// <param name="mailboxTransport">
    /// Reads the caller's command mailbox: everything due first, then each change. A sequence that ends
    /// is asked for again under <see cref="Reconnect"/>. Without it <see cref="FollowMailboxAsync"/> throws.
    /// </param>
    /// <param name="acknowledgeTransport">
    /// Tells the server which outcomes reached this caller. Without it nothing is acknowledged.
    /// </param>
    /// <remarks>
    /// Per-query headers are HTTP's, so a transport supplied here does not receive them and a query
    /// carrying them is refused rather than sent without them. Use <see cref="ForHttp"/> for those.
    /// </remarks>
    public ScryClient(
        Func<QueryRequest, Cancel, Task<QueryResponse>> transport,
        Func<QueryRequest, Cancel, IAsyncEnumerable<JsonElement>>? streamTransport = null,
        Func<QueryBatchRequest, Cancel, Task<QueryBatchResponse>>? batchTransport = null,
        Func<QueryRequest, Cancel, IAsyncEnumerable<QueryResponse>>? subscribeTransport = null,
        Func<CommandRequest, Cancel, IAsyncEnumerable<CommandReceipt>>? commandTransport = null,
        Func<Guid, Cancel, IAsyncEnumerable<CommandReceipt>>? receiptTransport = null,
        Func<Cancel, Task<CommandCapabilities>>? capabilitiesTransport = null,
        Func<Cancel, IAsyncEnumerable<CommandMailbox>>? mailboxTransport = null,
        Func<CommandAcknowledgement, Cancel, Task>? acknowledgeTransport = null)
    {
        this.batchTransport = batchTransport;
        this.commandTransport = commandTransport;
        this.receiptTransport = receiptTransport;
        this.mailboxTransport = mailboxTransport;
        this.acknowledgeTransport = acknowledgeTransport;
        if (capabilitiesTransport is not null)
        {
            this.capabilitiesTransport = async cancel => await capabilitiesTransport(cancel);
        }

        liveTransport = subscribeTransport is null
            ? null
            : (request, call, _, _, cancel) =>
            {
                RefuseHeaders(call);
                return Adapt(subscribeTransport(request, cancel), cancel);
            };

        this.transport = (request, call, cancel) =>
        {
            RefuseHeaders(call);
            return transport(request, cancel);
        };

        this.streamTransport = streamTransport is null
            ? null
            : (request, call, cancel) =>
            {
                RefuseHeaders(call);
                return Adapt(streamTransport(request, cancel), cancel);
            };
    }

    // A supplied transport yields rows already parsed and consumes no markers of its own, so its rows
    // carry neither aliases nor binary parts — exactly what they carried before rows began holding them.
    static async IAsyncEnumerable<StreamedRow> Adapt(
        IAsyncEnumerable<JsonElement> rows,
        [EnumeratorCancellation] Cancel cancel)
    {
        await foreach (var row in rows.WithCancellation(cancel))
        {
            yield return StreamedRow.FromElement(row);
        }
    }

    // The hub adapter's. Its stream arrives as the lines the stream endpoint writes, markers included,
    // and reading those is the client's business rather than the adapter's: the opening marker carries
    // the server's stamp, which only the client can record, and the enum aliases every row after it is
    // read with. A static adapter that consumed the markers itself dropped both, so a drifted client's
    // rows threw over the hub where they read over HTTP. Internal because StreamedRow is.
    internal ScryClient(
        Func<QueryRequest, Cancel, Task<QueryResponse>> transport,
        Func<QueryRequest, Cancel, IAsyncEnumerable<string>> lineTransport,
        Func<QueryBatchRequest, Cancel, Task<QueryBatchResponse>> batchTransport,
        Func<QueryRequest, Cancel, IAsyncEnumerable<QueryResponse>> subscribeTransport,
        Func<CommandRequest, Cancel, IAsyncEnumerable<CommandReceipt>> commandTransport,
        Func<Guid, Cancel, IAsyncEnumerable<CommandReceipt>> receiptTransport,
        Func<Cancel, Task<CommandCapabilities>> capabilitiesTransport,
        Func<Cancel, IAsyncEnumerable<CommandMailbox>> mailboxTransport,
        Func<CommandAcknowledgement, Cancel, Task> acknowledgeTransport) :
        this(transport, streamTransport: null, batchTransport, subscribeTransport, commandTransport, receiptTransport, capabilitiesTransport, mailboxTransport, acknowledgeTransport) =>
        streamTransport = (request, call, cancel) =>
        {
            RefuseHeaders(call);
            return ReadLines(lineTransport(request, cancel), cancel);
        };

    /// <summary>
    /// Reads the lines the stream endpoint writes when they arrive without a body of their own — over
    /// a hub, a string each. The markers are consumed exactly as the HTTP reader consumes them: the
    /// opening one records the server's stamp and hands its enum aliases to every row, a failure
    /// surfaces as the failure its code names, and the closing one is required.
    /// </summary>
    internal async IAsyncEnumerable<StreamedRow> ReadLines(
        IAsyncEnumerable<string> lines,
        [EnumeratorCancellation] Cancel cancel)
    {
        var ended = false;
        IReadOnlyList<EnumAlias>? aliases = null;
        await foreach (var line in lines.WithCancellation(cancel))
        {
            // language=json
            var utf8 = Encoding.UTF8.GetBytes(line);
            if (!IsMarker(utf8))
            {
                yield return StreamedRow.FromUtf8(utf8) with {Aliases = aliases};
                continue;
            }

            (var closed, aliases) = HandleMarker(utf8, aliases);
            ended |= closed;
        }

        if (!ended)
        {
            throw new ScryWireException(
                "The result stream ended without its closing marker, so the rows received are incomplete.");
        }
    }

    // The HTTP transport is an instance method so each response can record the server's advertised
    // schema stamp; a static one could not reach the client it belongs to.
    ScryClient(HttpClient http, [Uri] string endpoint)
    {
        // Made once rather than in each transport, which would make them again on every call.
        var root = endpoint.TrimEnd('/');
        // language=uri
        var stream = $"{root}/stream";
        // language=uri
        var batch = $"{root}/batch";
        // language=uri
        var attachment = $"{root}/attachment";
        // language=uri
        var live = $"{root}/{ScryLive.Route}";
        // language=uri
        var command = $"{root}/{ScryCommandProtocol.Route}";
        // language=uri
        var capabilities = $"{root}/{ScryCommandProtocol.CapabilitiesRoute}";
        transport = (request, call, cancel) => PostAsync(http, endpoint, request, call, cancel);
        streamTransport = (request, call, cancel) => StreamAsync(http, stream, request, call, cancel);
        batchTransport = (request, cancel) => PostBatchAsync(http, batch, request, cancel);
        attachmentTransport = (request, cancel) => PostAttachmentAsync(http, attachment, request, cancel);
        liveTransport = (request, call, lastEventId, session, cancel) => LiveAsync(http, live, request, call, lastEventId, session, cancel);
        commandTransport = (request, cancel) => PostCommandAsync(http, command, request, cancel);
        uploadTransport = (_, upload, cancel) => UploadCommandAsync(http, command, upload, cancel);
        receiptTransport = (id, cancel) => GetReceiptAsync(http, command, id, cancel);
        capabilitiesTransport = cancel => GetCapabilitiesAsync(http, capabilities, cancel);
        mailboxTransport = _ => GetMailboxAsync(http, $"{root}/{ScryCommandProtocol.MailboxRoute}", _);
        acknowledgeTransport = (acknowledgement, cancel) => PostAcknowledgementAsync(http, $"{root}/{ScryCommandProtocol.AcknowledgeRoute}", acknowledgement, cancel);
    }

    // Sends the serializer's own UTF-8 rather than a string: StringContent would encode the body to UTF-8
    // at send time, so a string in between costs a transcode each way and an allocation discarded straight
    // after. The content type is written out explicitly to stay byte-identical to what StringContent set.
    static ByteArrayContent JsonBody(byte[] utf8)
    {
        var content = new ByteArrayContent(utf8);
        content.Headers.ContentType = new("application/json")
        {
            CharSet = "utf-8"
        };
        return content;
    }

    // base64url carries nothing a query string would have to escape, so the encoded request is appended
    // as it stands. An endpoint that already carries parameters of its own keeps them.
    static string Url([Uri] string endpoint, string encoded)
    {
        if (endpoint.Contains('?'))
        {
            return $"{endpoint}&{QueryUrl.Parameter}={encoded}";
        }

        return $"{endpoint}?{QueryUrl.Parameter}={encoded}";
    }

    /// <summary>
    /// The longest encoded query worth asking as a URL again, when <paramref name="response"/> refused
    /// the URL <paramref name="encoded"/> was sent in; null when it answered the query, or refused it
    /// for a reason a body would not get past.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A 405 is routing saying no GET route is mapped, so no URL is worth asking at all.
    /// </para>
    /// <para>
    /// Otherwise the refusal has to have come from in front of the server, which every Scry response
    /// rules out by carrying <see cref="WireFormat.UrlLimitHeader"/>, its own rejections included. Of
    /// what does not carry it, only the statuses a hop gives a URL too long for it count: 414 and 431,
    /// a 400 from a server that folds the two into it, and a 404, which is how IIS's request filtering
    /// answers a query string or URL past its limit (404.15 and 404.14, the substatus never reaching
    /// the client). A 401 or a 403 from authentication in front of the endpoint carries no header
    /// either, and is left alone: the same query as a body would be refused the same way.
    /// </para>
    /// </remarks>
    static int? UrlCeiling(HttpResponseMessage response, string encoded)
    {
        var status = (int) response.StatusCode;
        if (status == 405)
        {
            return 0;
        }

        if (response.Headers.Contains(WireFormat.UrlLimitHeader))
        {
            return null;
        }

        if (status is 400 or 404 or 414 or 431)
        {
            return encoded.Length - 1;
        }

        return null;
    }

    // A custom transport has nowhere to put a header, so a query that asked for one cannot be honoured.
    // Refusing keeps WithHeader from looking like it worked on a client that never sent it.
    static void RefuseHeaders(ScryCall? call)
    {
        if (call is null)
        {
            return;
        }

        throw new NotSupportedException(
            """
            Per-query headers require the HTTP transport.
            Build the client with ScryClient.ForHttp, or drop WithHeader/WithHeaders/OnResponseHeaders from the query.
            """);
    }

    /// <summary>
    /// Creates a client that sends queries to an HTTP endpoint — as a URL where the query fits in one
    /// and as a body where it does not, which <see cref="QueryUrl"/> explains.
    /// </summary>
    public static ScryClient ForHttp(HttpClient http, [Syntax(Syntax.Uri)] string endpoint) =>
        new(http, endpoint);

    /// <summary>
    /// Whether a request has to travel in a body rather than a URL, because it compares a member the
    /// model marks <c>[Sensitive]</c> against a constant — a value a URL would write into the access
    /// log of every hop on the way.
    /// </summary>
    /// <remarks>
    /// This client applies it to everything it sends; it is public for tooling that sends a request
    /// itself, which has the same choice to make and no other way to make it. Answered from the
    /// generated models the request was written against, so a request naming sources this process has
    /// never opened is answered conservatively rather than optimistically.
    /// </remarks>
    public static bool RequiresBody(QueryRequest request) =>
        SensitiveWalk.Inspect(request, SensitiveModel.IsSensitive).InConstant;

    /// <summary>
    /// Returns an <see cref="IQueryable{T}"/> backed by the named allow-listed source.
    /// <paramref name="defaultProjection"/> is the source's scalar member names, passed by the
    /// generated entry point so a query without a <c>Select</c> still projects explicitly.
    /// </summary>
    public IQueryable<T> Source<T>(string name, IReadOnlyList<string>? defaultProjection = null)
    {
        // Recorded so a finished request can be read back against the model it was written from: by
        // the time the transport chooses, all it holds is source names and member paths.
        SensitiveModel.Register(name, typeof(T));
        return new CaptureQueryable<T>(new(this, name, defaultProjection));
    }

    /// <summary>
    /// Starts a batch: several queries collected on the client and sent as one request. Attach it to a
    /// query with <see cref="ScryBatchExtensions.InBatch{T}"/>, then
    /// <see cref="ScryBatch.SendAsync"/>. A batch is used once.
    /// </summary>
    public ScryBatch Batch()
    {
        if (batchTransport is not null)
        {
            return new(this);
        }

        throw new NotSupportedException(
            """
            This client's transport does not batch.
            Send queries individually, or construct the client with a batch transport (ScryClient.ForHttp does).
            """);
    }

    /// <summary>
    /// The schema stamp of the generated model this client queries with. Assigned by the generated
    /// <c>ScryQuery</c> entry point and attached to each request, so the server can identify a client
    /// generated against a different model. Null (e.g. for hand-built sources) sends no stamp.
    /// </summary>
    public string? SchemaStamp { get; set; }

    /// <summary>
    /// The schema stamp the server advertised on the most recent response, or null before the first
    /// one. Carried in the response body over any transport, and additionally as a header over HTTP
    /// (which also covers error responses). Compare with <see cref="SchemaStamp"/> to detect
    /// a drifted model while queries are still succeeding — a long-lived client (a cached WASM app)
    /// can use a difference to prompt a reload before a breaking change reaches it.
    /// </summary>
    public string? ServerSchemaStamp { get; private set; }

    /// <summary>
    /// The wire format version the server advertised with its most recent HTTP response, in the
    /// <see cref="WireFormat.VersionHeader"/> header. Starts at 1, which is also what a server that sends
    /// no such header is taken to be on. One greater than <see cref="WireFormat.Version"/> is a server
    /// newer than this client, and makes <see cref="SchemaStale"/> true.
    /// </summary>
    /// <remarks>
    /// A transport with no headers leaves this as it is. An answer such a server writes in a newer
    /// format is refused all the same, with a <see cref="ScryWireException"/>, since the body carries
    /// the version too.
    /// </remarks>
    public int ServerWireVersion { get; private set; } = 1;

    /// <summary>
    /// The longest encoded query this client will ask as a URL. Starts at
    /// <see cref="QueryUrl.MaxLength"/> and is replaced by the server's own budget as soon as any
    /// response carries one, so a deployment behind a strict proxy is honoured without the client
    /// being told out of band. Zero asks everything as a body.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Learned rather than configured because the number describes the hops between a client and its
    /// server, which only the server end is in a position to know. It is kept for the life of the
    /// client, which is why <c>AddScryClient</c> registers one per scope rather than per injection.
    /// </para>
    /// <para>
    /// A server that was told wrong is corrected from below. A URL refused before it reached Scry — a
    /// 400, 404, 414 or 431 carrying no <see cref="WireFormat.UrlLimitHeader"/>, such as IIS's 404 for
    /// a query string past its request filtering limit — is re-asked as a body, and this drops under
    /// its length, where the server's budget can no longer raise it. A 405 drops it to zero.
    /// </para>
    /// </remarks>
    public int QueryUrlLimit { get; private set; } = QueryUrl.MaxLength;

    /// <summary>
    /// True once the server has advertised a schema stamp that differs from this client's, meaning the
    /// client was generated against a different model surface, or a wire format version newer than this
    /// client's (<see cref="ServerWireVersion"/>). Queries may still succeed — an additive model change
    /// breaks nothing — so treat this as a signal to regenerate or reload, not an error. A server on an
    /// older wire format is not one: a reload would fetch the same client.
    /// </summary>
    public bool SchemaStale =>
        ServerWireVersion > WireFormat.Version ||
        (SchemaStamp is { } client &&
         ServerSchemaStamp is { } server &&
         client != server);

    /// <summary>
    /// Raised the first time a response reveals that the server's queryable surface differs from the
    /// one this client was generated against, or that the server is on a newer wire format — typically
    /// because the server was redeployed while a cached client (a WASM app left open in a tab) kept
    /// running. Handle it to prompt a reload.
    /// </summary>
    /// <remarks>
    /// Raised at most once per client, on the thread that awaited the query, and after the response
    /// has been recorded — so <see cref="SchemaStale"/> is already true when the handler runs. Drift
    /// is not an error: the query that revealed it has still succeeded (or failed on its own merits),
    /// and an additive model change leaves an older client working indefinitely.
    /// </remarks>
    public event Action<SchemaDrift>? SchemaStaleDetected;

    // Set once, atomically: a scoped client awaiting several queries at once records several stamps
    // on several threads, and the event is promised at most once.
    int staleRaised;

    // The longest encoded query the hops in front of the server have let through, learned from their
    // refusals: zero once a GET was answered 405, and one shorter than a URL that was refused before it
    // reached Scry. Kept apart from the advertised budget, which is held under it: a server that maps
    // no GET route says so through a header on every response, but a gateway in front of one that does
    // says nothing, and the budget it re-advertises would otherwise re-open the URL form for every
    // query to be refused again.
    int ingressLimit = int.MaxValue;

    internal async Task<QueryResponse> SendAsync(QueryRequest request, ScryCall? call, Cancel cancel)
    {
        var response = await transport(request, call, cancel);

        // Every successful response carries the server's stamp, so drift detection works over any
        // transport rather than only HTTP. The HTTP transport has already recorded the same value from
        // the response header — which it keeps, since a header is also present on error responses, where
        // there is no body to read it from. A response without a stamp records nothing rather than
        // clearing what the header found.
        if (response.Stamp is { } stamp)
        {
            RecordServerStamp(stamp);
        }

        return response;
    }

    internal async Task<QueryBatchResponse> SendBatchAsync(QueryBatchRequest request, Cancel cancel)
    {
        var response = await batchTransport!(request, cancel);

        // Carried once for the whole batch rather than per entry: one server answered all of them.
        if (response.Stamp is { } stamp)
        {
            RecordServerStamp(stamp);
        }

        return response;
    }

    /// <summary>
    /// Reads what the server says about itself off any response, success or failure. The stamp matters
    /// most on a rejection — one caused by drift is exactly when a client wants to know — and so does
    /// the wire version, which is read here before a body in a format this client may not know. The URL
    /// budget is worth taking from wherever it first appears, including a response to a query this
    /// client sent as a body.
    /// </summary>
    void RecordServerHeaders(HttpResponseMessage response)
    {
        // One this client cannot read says nothing of how new the server is, so what was known stands.
        if (response.Headers.TryGetValues(WireFormat.VersionHeader, out var versions) &&
            int.TryParse(versions.FirstOrDefault(), CultureInfo.InvariantCulture, out var version) &&
            version > 0)
        {
            ServerWireVersion = version;
        }

        if (response.Headers.TryGetValues(WireFormat.SchemaStampHeader, out var stamps))
        {
            ServerSchemaStamp = stamps.FirstOrDefault();
        }

        // A value this client cannot read is left alone rather than treated as zero: falling back to
        // "ask everything as a body" on a malformed header would quietly disable the URL form, where
        // keeping the budget it already had is both safe and visible.
        if (response.Headers.TryGetValues(WireFormat.UrlLimitHeader, out var limits) &&
            int.TryParse(limits.FirstOrDefault(), CultureInfo.InvariantCulture, out var limit) &&
            limit >= 0)
        {
            // Never past what a refusal proved: the server can only say what it was told about the hops
            // in front of it, and a refusal is those hops saying otherwise
            QueryUrlLimit = Math.Min(limit, ingressLimit);
        }

        ReportDrift();
    }

    void RecordServerStamp(string? server)
    {
        ServerSchemaStamp = server;
        ReportDrift();
    }

    // Raised once, not per response: a chatty app would otherwise re-prompt on every query for as
    // long as the drift lasts.
    void ReportDrift()
    {
        if (!SchemaStale ||
            Interlocked.CompareExchange(ref staleRaised, 1, 0) != 0)
        {
            return;
        }

        SchemaStaleDetected?.Invoke(
            new(SchemaStamp ?? "", ServerSchemaStamp ?? "")
            {
                ServerWireVersion = ServerWireVersion
            });
    }

    internal IAsyncEnumerable<StreamedRow> StreamAsync(QueryRequest request, ScryCall? call, Cancel cancel)
    {
        if (streamTransport is { } stream)
        {
            return stream(request, call, cancel);
        }

        throw new NotSupportedException(
            """
            This client's transport does not stream.
            Use ToListAsync, or construct the client with a stream transport (ScryClient.ForHttp does).
            """);
    }

    /// <summary>
    /// Reads a newline-delimited response, yielding one row per line. The stream's own markers are
    /// consumed here rather than surfaced: the opening one records the server's stamp and its enum
    /// aliases, and the closing one decides whether the rows that arrived are the whole result.
    /// </summary>
    async IAsyncEnumerable<StreamedRow> StreamAsync(
        HttpClient http,
        [Uri] string endpoint,
        QueryRequest request,
        ScryCall? call,
        [EnumeratorCancellation] Cancel cancel)
    {
        using var content = JsonBody(ScryJson.SerializeToUtf8(request));
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = content
        };
        call?.Configure(message.Headers);

        // A browser's fetch otherwise reads the whole body before the first row is handed on.
        message.Options.Set(streamingResponse, true);

        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);

        RecordServerHeaders(response);

        // Read here rather than after the rows: this is the point the response headers are known, and
        // every path below it either throws or hands control to the caller mid-enumeration.
        call?.Read(response.Headers);

        if (!response.IsSuccessStatusCode)
        {
            // language=json
            var body = await response.Content.ReadAsByteArrayAsync(cancel);
            throw ResponseFailure.Read(response.StatusCode, body);
        }

        await using var responseStream = await response.Content.ReadAsStreamAsync(cancel);

        var ended = false;
        IReadOnlyList<EnumAlias>? aliases = null;

        // A multipart stream alternates ndjson-line sections with sections carrying the next row's
        // binary parts; a plain stream is one run of lines. The parts accumulated since the last row
        // line belong to the next one, and to it only — so the reader holds at most one row's parts.
        if (MultipartResponse.TryGetBoundary(response, out var boundary))
        {
            using var multipart = new MultipartReader(boundary, responseStream);
            var pending = new List<byte[]>();
            while (await multipart.ReadNextSectionAsync(cancel) is { } section)
            {
                if (MultipartResponse.IsBinary(section))
                {
                    pending.Add(await MultipartResponse.ReadPartBytes(section, cancel));
                    continue;
                }

                using var lines = new NdjsonReader(section.Body);
                while (await lines.ReadLineAsync(cancel) is { } line)
                {
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    if (lines.Unterminated &&
                        !IsWholeJson(line.Span))
                    {
                        throw Truncated();
                    }

                    if (!IsMarker(line.Span))
                    {
                        byte[][]? parts;
                        if (pending.Count > 0)
                        {
                            parts = pending.ToArray();
                        }
                        else
                        {
                            parts = null;
                        }

                        yield return StreamedRow.FromUtf8(line)
                            with
                            {
                                Aliases = aliases,
                                Parts = parts
                            };
                        pending.Clear();
                        continue;
                    }

                    (var closed, aliases) = HandleMarker(line.Span, aliases);
                    ended |= closed;
                }
            }
        }
        else
        {
            using var reader = new NdjsonReader(responseStream);
            while (await reader.ReadLineAsync(cancel) is { } line)
            {
                if (line.Length == 0)
                {
                    continue;
                }

                // A final line the sender did not terminate is judged on its content: whole, it is
                // whatever it says; cut inside a token, the connection ended in the middle of it,
                // which is the wire's failure to report and not a marker or a row to parse.
                if (reader.Unterminated &&
                    !IsWholeJson(line.Span))
                {
                    throw Truncated();
                }

                if (!IsMarker(line.Span))
                {
                    yield return StreamedRow.FromUtf8(line) with {Aliases = aliases};
                    continue;
                }

                (var closed, aliases) = HandleMarker(line.Span, aliases);
                ended |= closed;
            }
        }

        // Absent closing marker: the connection ended before the server said it was finished, so the
        // rows that arrived are a prefix of the answer rather than the answer.
        if (!ended)
        {
            throw new ScryWireException(
                "The result stream ended without its closing marker, so the rows received are incomplete.");
        }
    }

    static ScryWireException Truncated() =>
        new("The result stream ended in the middle of a line, so the rows received are incomplete.");

    // Whether a line parses to its end as one JSON value. Asked of an unterminated last line only.
    static bool IsWholeJson(ReadOnlySpan<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line);
            while (reader.Read())
            {
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a line is one of the stream's own markers rather than a row. A marker's first property
    /// is its kind — declared first, and written first — so only the first property name is read. A
    /// row is not tokenised here: the caller materializes it into its own type, and reading every
    /// property to learn that none is the marker parsed each row twice.
    /// </summary>
    static bool IsMarker([Json] ReadOnlySpan<byte> line) =>
        ScryJson.IsMarker(line);

    // The stream's own markers are consumed rather than surfaced: the opening one records the server's
    // stamp and its enum aliases, and the closing one decides whether the rows are the whole result.
    // Returns whether the marker closes the stream, and the aliases in force after it.
    (bool Ended, IReadOnlyList<EnumAlias>? Aliases) HandleMarker(
        [Json] ReadOnlySpan<byte> line,
        IReadOnlyList<EnumAlias>? aliases)
    {
        var marker = ScryJson.DeserializeMarker(line);
        switch (marker.Kind)
        {
            case ScryStream.Begin:
                if (marker.Stamp is { } stamp)
                {
                    RecordServerStamp(stamp);
                }

                return (false, marker.EnumAliases);

            case ScryStream.End:
                return (true, aliases);

            // A transport with no status line says which failure this is on the marker, and it then
            // surfaces exactly as the same failure answered with a status would have.
            case ScryStream.Error when marker.Code is { } code:
                throw ResponseFailure.Read(
                    ScryJson.SerializeToUtf8(
                        new ScryError(marker.Error ?? "The server ended the stream early.")
                        {
                            Code = code
                        }));

            case ScryStream.Error:
                throw new ScryWireException(
                    $"The server ended the stream early: {marker.Error ?? "no reason given"}");
        }

        return (false, aliases);
    }

    async Task<QueryResponse> PostAsync(
        HttpClient http,
        [Uri] string endpoint,
        QueryRequest request,
        ScryCall? call,
        Cancel cancel)
    {
        using var response = await AskAsync(http, endpoint, ScryJson.SerializeToUtf8(request), RequiresBody(request), call, cancel);
        return await Read(response, call, cancel);
    }

    /// <summary>
    /// Asks a query or a whole batch of them, as a URL where it can be one and as a body where it
    /// cannot, and re-asks as a body where the URL was refused for being one.
    /// </summary>
    /// <param name="http">The client to send with.</param>
    /// <param name="endpoint">The endpoint that answers it, in either form.</param>
    /// <param name="utf8">The serialized request.</param>
    /// <param name="requiresBody">
    /// Whether it compares a <c>[Sensitive]</c> member against a constant, which a URL would write into
    /// the access log of every hop it passes, so that it travels as a body however short it is. Read off
    /// the finished request rather than the expression tree, which has four ways to build one that
    /// never pass through a single point — see SensitiveWalk.
    /// </param>
    /// <param name="call">What the query was given of its own, or null for a batch, which takes none.</param>
    /// <param name="cancel">Ends the asking.</param>
    async Task<HttpResponseMessage> AskAsync(
        HttpClient http,
        [Uri] string endpoint,
        byte[] utf8,
        bool requiresBody,
        ScryCall? call,
        Cancel cancel)
    {
        // The headers the first attempt was configured with, for a re-send to carry as they are.
        List<KeyValuePair<string, IEnumerable<string>>>? configured = null;

        // Asked as a URL whenever it fits in one. A POST is uncacheable by everything between here and
        // the server, so every repeat of a query costs a full round trip and a full response; the same
        // query as a GET is stored and revalidated by the caller's own HTTP cache, which is machinery
        // that already exists and needs no client code. What does not fit stays a POST — see QueryUrl
        // for the length that bounds this, and for what a URL exposes that a body does not.
        //
        // Decided before anything is encoded: a query bound to a body, a budget of zero, or more bytes
        // than a server would inflate need no encoding, which a large membership set would otherwise
        // spend a browser's time and heap on for nothing.
        var encoded = !requiresBody &&
                      QueryUrl.CouldFit(utf8.Length, QueryUrlLimit)
            ? QueryUrl.Encode(utf8)
            : null;

        var asUrl = encoded is not null && QueryUrl.WithinLimit(encoded, QueryUrlLimit);
        var response = await Send(asUrl);

        // A URL refused by routing or by a hop in front of the server carries neither a budget to learn
        // from nor a body to read — this client would otherwise keep asking the same way and keep being
        // refused the same way. So the query is re-asked as a body, and nothing as long is asked as a
        // URL again for the life of the client: none at all after a 405, which says no URL form is
        // mapped here, and none this long after a refusal that never reached Scry. Only ever this
        // direction, and only ever once per query.
        // Whether the attempt was a URL is what this client decided, not what the response says: a
        // handler need not set RequestMessage on what it returns, and only the client knows what it sent.
        if (asUrl &&
            UrlCeiling(response, encoded!) is { } ceiling)
        {
            ingressLimit = Math.Min(ingressLimit, ceiling);
            QueryUrlLimit = Math.Min(QueryUrlLimit, ingressLimit);
            asUrl = false;
            response.Dispose();
            response = await Send(url: false);
        }

        // The server marks a member sensitive that this client was generated before, so it read the
        // query as one that could travel in a URL and the server disagreed. The disagreement is worth
        // one round trip rather than a failure: the same request in a body is the thing being asked
        // for, and the flag says so in a way a client can act on without matching a message. The
        // constant has already reached the log this refusal is about, which is why the answer is to
        // stop the response being cached under that URL rather than to pretend nothing happened.
        if (asUrl &&
            !response.IsSuccessStatusCode &&
            await IsRequiresBody(response, cancel))
        {
            response.Dispose();
            response = await Send(url: false);
        }

        return response;

        static async Task<bool> IsRequiresBody(HttpResponseMessage response, Cancel cancel)
        {
            try
            {
                return ScryJson.TryDeserializeError(await response.Content.ReadAsByteArrayAsync(cancel)) is {RequiresBody: true};
            }
            catch
            {
                // The one read of a response before the caller owns it: a cancellation or a cut
                // connection here would otherwise leave the response open.
                response.Dispose();
                throw;
            }
        }

        async Task<HttpResponseMessage> Send(bool url)
        {
            // Built explicitly rather than sent through HttpClient.PostAsync/GetAsync: a per-query
            // header needs a request message of its own to be written onto.
            using var message = url
                ? new HttpRequestMessage(HttpMethod.Get, Url(endpoint, encoded!))
                : new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = JsonBody(utf8)
                };

            // The hooks run once per query, on the first attempt. A re-send after a refused URL or a
            // requires-body refusal is the same query asked again, so it carries the same headers:
            // a value a hook mints — a request id, an idempotency key — is then the same on both.
            if (configured is null)
            {
                call?.Configure(message.Headers);
                configured = [.. message.Headers];
            }
            else
            {
                foreach (var (name, values) in configured)
                {
                    message.Headers.TryAddWithoutValidation(name, values);
                }
            }

            // Headers first: the body is read below into the one array the response keeps, straight
            // off the connection. Buffered by HttpClient it would be copied into a stream of its own
            // first, and out of that stream second — see ResponseBody.
            var sent = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);

            // Recorded from failures too: a rejection caused by schema drift is exactly when this
            // matters.
            RecordServerHeaders(sent);
            return sent;
        }
    }

    static async Task<QueryResponse> Read(HttpResponseMessage response, ScryCall? call, Cancel cancel)
    {

        // Read before the body is inspected, so the hook still runs on the paths below that throw.
        call?.Read(response.Headers);

        // A multipart response carries [BinaryTransfer] values as raw parts before its JSON envelope;
        // the parts ride the response object for the payload reader to resolve placeholders against.
        if (response.IsSuccessStatusCode &&
            MultipartResponse.TryGetBoundary(response, out var boundary))
        {
            var (envelope, parts) = await MultipartResponse.ReadAsync(response, boundary, cancel);
            return ScryJson.DeserializeResponse(envelope) with {BinaryParts = parts};
        }

        // Read as the UTF-8 it arrived as: the JSON reader wants those bytes, so decoding to a string
        // first transcodes the whole response to UTF-16 only for the reader to transcode it back. The
        // bytes are also what the response keeps, so the payload is parsed once, straight into the
        // caller's type. Only a failure below needs text, and one is small.
        // language=json
        var body = await ResponseBody.ReadAsync(response.Content, cancel);
        if (response.IsSuccessStatusCode)
        {
            return ScryJson.DeserializeResponse(body);
        }

        // SchemaStaleDetected has already been raised above.
        throw ResponseFailure.Read(response.StatusCode, body);
    }

    // Reached from ScryAttachment.OpenAsync, which a materialized row hands out; the transport is the
    // client's, so a handle cannot outlive knowing where to fetch from.
    internal Task<Stream?> OpenAttachmentAsync(AttachmentRequest request, Cancel cancel)
    {
        if (attachmentTransport is not null)
        {
            return attachmentTransport(request, cancel);
        }

        throw new NotSupportedException(
            """
            This client's transport does not fetch attachments.
            Construct the client with ScryClient.ForHttp, which maps the attachment endpoint alongside the query one.
            """);
    }

    /// <summary>
    /// Fetches one attachment's bytes. The response is read headers-first and handed back unbuffered,
    /// so a large value streams rather than materializing; the returned stream owns the response and
    /// releases it when disposed.
    /// </summary>
    async Task<Stream?> PostAttachmentAsync(
        HttpClient http,
        [Uri] string endpoint,
        AttachmentRequest request,
        Cancel cancel)
    {
        using var content = JsonBody(ScryJson.SerializeToUtf8(request));
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = content
        };

        // As for a stream: in a browser the attachment would otherwise be read whole first.
        message.Options.Set(streamingResponse, true);

        var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
        var disposeResponse = true;
        try
        {
            // Recorded from failures too, exactly as a query response is: a 404 caused by drift is
            // where a stale client most wants to know.
            RecordServerHeaders(response);

            // A null value produces no body — the row was readable, the column simply holds nothing.
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return null;
            }

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStreamAsync(cancel);
                disposeResponse = false;
                return new AttachmentStream(body, response);
            }

            // language=json
            var error = await response.Content.ReadAsByteArrayAsync(cancel);
            throw ResponseFailure.Read(response.StatusCode, error);
        }
        finally
        {
            if (disposeResponse)
            {
                response.Dispose();
            }
        }
    }

    /// <summary>
    /// Sends a batch, as a URL or as a body by the rules one query is. One entry bound to a body binds
    /// the whole batch to one, since they travel together. A non-success status here is a failure of
    /// the batch itself — an unreadable request, or a rejection of the whole envelope; a rejected entry
    /// is returned inside a successful response and is raised on that entry's own task instead.
    /// </summary>
    async Task<QueryBatchResponse> PostBatchAsync(
        HttpClient http,
        [Uri] string endpoint,
        QueryBatchRequest request,
        Cancel cancel)
    {
        using var response = await AskAsync(http, endpoint, ScryJson.SerializeToUtf8(request), request.Queries.Any(RequiresBody), call: null, cancel);

        // A batch's parts are numbered globally across entries, so the one list serves every result.
        if (response.IsSuccessStatusCode &&
            MultipartResponse.TryGetBoundary(response, out var boundary))
        {
            var (envelope, parts) = await MultipartResponse.ReadAsync(response, boundary, cancel);
            return ScryJson.DeserializeBatchResponse(envelope) with {BinaryParts = parts};
        }

        // language=json
        var body = await ResponseBody.ReadAsync(response.Content, cancel);
        if (response.IsSuccessStatusCode)
        {
            return ScryJson.DeserializeBatchResponse(body);
        }

        throw ResponseFailure.Read(response.StatusCode, body);
    }
}
