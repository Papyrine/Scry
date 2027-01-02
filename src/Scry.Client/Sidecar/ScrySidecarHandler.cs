namespace Scry;

/// <summary>
/// Records every Scry exchange on the client it is attached to into <see cref="ScrySidecarStore"/>,
/// for the <see cref="ScrySidecar"/> panel. Attach it to the named client Scry uses:
/// <c>services.AddHttpClient("scry").AddHttpMessageHandler&lt;ScrySidecarHandler&gt;()</c>.
/// </summary>
/// <remarks>
/// Query and batch bodies are buffered — the client above buffers those itself, so nothing
/// observable changes. Streamed and attachment responses are passed through untouched: a stream is
/// meant to be read a row at a time and an attachment's bytes are handed back unbuffered, so for
/// both only status and headers are recorded. Capture itself never fails a working request: any
/// exception while recording is swallowed and the exchange proceeds as if the sidecar were absent.
/// </remarks>
public sealed class ScrySidecarHandler(ScrySidecarStore store, ScrySidecarOptions options) :
    DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        Cancel cancellationToken)
    {
        if (!options.Enabled)
        {
            return await base.SendAsync(request, cancellationToken);
        }

        var kind = Classify(request);
        var entry = await CaptureRequest(request, kind, cancellationToken);
        var command = await Identify(request, kind, cancellationToken);
        var stopwatch = Stopwatch.StartNew();

        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
        }
        catch (Exception exception)
        {
            entry = entry with {Duration = stopwatch.Elapsed, Error = exception.Message};
            if (command is { } unanswered)
            {
                RecordCommand(unanswered, entry, _ => _.Saw(ScryCommandActivityKind.Refused, exception.Message));
                throw;
            }

            Record(entry);
            throw;
        }

        // A command answered as a stream of receipts is read by the client above, which reports its
        // outcome; the stream itself passes through untouched.
        if (command is { } streamed &&
            response.IsSuccessStatusCode &&
            response.Content.Headers.ContentType?.MediaType == ScryLive.ContentType)
        {
            RecordCommand(streamed, WithResponse(entry, response) with {Duration = stopwatch.Elapsed}, _ => _.Saw(ScryCommandActivityKind.Pending, null));
            return response;
        }

        // A live query's body has no end to read to, so it is watched as it flows rather than
        // buffered: the tee hands every read straight back and frames a copy on the way past. Only
        // a live query that actually started — a refusal, or somebody else's answer on this route,
        // falls through to be buffered and shown like any other failure.
        if (kind == ScrySidecarKind.Subscription &&
            response.IsSuccessStatusCode &&
            response.Content.Headers.ContentType?.MediaType == ScryLive.ContentType)
        {
            return Tee(entry, request, response, stopwatch.Elapsed);
        }

        // A stream is read row by row above this handler and an attachment's bytes flow through
        // unbuffered, so neither body can be captured without breaking the caller.
        if (kind is ScrySidecarKind.Stream or ScrySidecarKind.Attachment or ScrySidecarKind.Mailbox or ScrySidecarKind.Other)
        {
            Record(WithResponse(entry, response) with {Duration = stopwatch.Elapsed});
            return response;
        }

        // language=json
        byte[] body;
        try
        {
            body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            Record(WithResponse(entry, response) with {Duration = stopwatch.Elapsed, Error = exception.Message});
            throw;
        }

        entry = await CaptureBody(WithResponse(entry, response) with {Duration = stopwatch.Elapsed}, response, body, cancellationToken);
        if (command is { } answered)
        {
            RecordCommand(answered, entry, _ => Answered(_, answered, response, body, entry.Error));
        }
        else
        {
            Record(entry);
        }

        // The content has been read to the end, so the response is handed back over the bytes
        // rather than over the stream they came out of.
        var content = new ByteArrayContent(body);
        foreach (var header in response.Content.Headers)
        {
            content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        response.Content.Dispose();
        response.Content = content;
        return response;
    }

    /// <summary>
    /// Hands the live query's body back wrapped in <see cref="SseTee"/>, which watches it without
    /// holding it up, and opens the row its events are recorded into.
    /// </summary>
    /// <remarks>
    /// The connection is folded into the live query it belongs to by the identifier
    /// <see cref="LiveSessionStamp"/> put beside the request, so a reconnect lands on the row it
    /// resumed rather than starting one. A request that carries none was not sent by a
    /// <see cref="ScryClient"/> — a hand-rolled POST on the same client — and gets a row of its own,
    /// which is the most that can honestly be said about it.
    /// </remarks>
    HttpResponseMessage Tee(
        ScrySidecarEntry entry,
        HttpRequestMessage request,
        HttpResponseMessage response,
        TimeSpan toHeaders)
    {
        var original = response.Content;
        try
        {
            var id = LiveSessionStamp.Read(request) ?? ScryClient.NextLiveSession();
            var resumedFrom = request.Headers.TryGetValues(ScryLive.LastEventIdHeader, out var ids)
                ? ids.FirstOrDefault()
                : null;

            var (session, connection) = store.OpenLive(
                id,
                WithResponse(entry, response) with {Duration = toHeaders},
                resumedFrom);

            connection.Status = (int) response.StatusCode;
            connection.ResponseHeaders = Flatten(response.Headers, original.Headers);

            // Synchronous, and no I/O: the network stream is already open and this only takes hold
            // of it, so returning the response is not pushed behind another continuation.
            var tee = new SseTee(original.ReadAsStream(), original, store, session, connection, options);
            var content = new StreamContent(tee);
            foreach (var header in original.Headers)
            {
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            // The original is not disposed here: the tee is reading it, and disposes it in turn.
            response.Content = content;
            return response;
        }
        catch (Exception exception)
        {
            // A log that cannot watch the stream hands it back untouched, and says why.
            Record(WithResponse(entry, response) with {Duration = toHeaders, Error = exception.Message});
            response.Content = original;
            return response;
        }
    }

    void RecordCommand(CommandIdentity command, ScrySidecarEntry entry, Action<ScrySidecarCommand> update)
    {
        try
        {
            store.CommandExchange(command.Id, command.Name, command.Reattach, entry, update);
        }
        catch
        {
            // A debug log that cannot record has nothing useful to do about it.
        }
    }

    // What a command's whole answer says about it: its receipt, or why there was none. A missing
    // target is an outcome of the command; a refusal when asked for again — not found, or not answered
    // for at all — is losing track of it, since the command was accepted before anything was asked.
    static void Answered(ScrySidecarCommand command, CommandIdentity identity, HttpResponseMessage response, [Json] byte[] body, string? error)
    {
        if (response.IsSuccessStatusCode)
        {
            command.Receipt(ScryJson.DeserializeReceipt(body));
            return;
        }

        if (identity.Reattach)
        {
            command.Saw(ScryCommandActivityKind.Unknown, error);
            return;
        }

        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            command.Saw(ScryCommandActivityKind.Refused, error);
            return;
        }

        command.Saw(ScryCommandActivityKind.Failed, error);
    }

    readonly record struct CommandIdentity(Guid Id, string? Name, bool Reattach);

    // Which command an exchange is about: the one a POST carries, or the one a GET asks for again by
    // the id in its path. Nothing for the capabilities read, which is about no one command.
    static async Task<CommandIdentity?> Identify(HttpRequestMessage request, ScrySidecarKind kind, Cancel cancel)
    {
        if (kind != ScrySidecarKind.Command)
        {
            return null;
        }

        try
        {
            if (request.Method == HttpMethod.Post &&
                request.Content is not null)
            {
                var sent = ScryJson.DeserializeCommandRequest(await RequestBody(request.Content, cancel));
                return new CommandIdentity(sent.Id, sent.Command, Reattach: false);
            }

            var path = request.RequestUri?.AbsolutePath ?? "";
            if (Guid.TryParse(path[(path.LastIndexOf('/') + 1)..], out var id))
            {
                return new CommandIdentity(id, Name: null, Reattach: true);
            }
        }
        catch
        {
            // An unreadable command is still listed, as an exchange of its own.
        }

        return null;
    }

    // Recording must never turn a working query into a failure, so every capture path lands here.
    void Record(ScrySidecarEntry entry)
    {
        try
        {
            store.Add(entry);
        }
        catch
        {
            // A debug log that cannot record has nothing useful to do about it.
        }
    }

    static async Task<ScrySidecarEntry> CaptureRequest(HttpRequestMessage request, ScrySidecarKind kind, Cancel cancel)
    {
        var entry = new ScrySidecarEntry
        {
            Id = 0,
            Started = DateTimeOffset.Now,
            Duration = TimeSpan.Zero,
            Method = request.Method.Method,
            Url = request.RequestUri?.ToString() ?? "",
            Kind = kind,
            RequestHeaders = Flatten(request.Headers, request.Content?.Headers)
        };

        try
        {
            if (kind == ScrySidecarKind.Query &&
                request.Method == HttpMethod.Get &&
                Encoded(request.RequestUri) is { } encoded)
            {
                var decoded = QueryUrl.Decode(encoded);
                return entry with
                {
                    Request = decoded,
                    RequestJson = SidecarJson.Prettify(ScryJson.Serialize(decoded))
                };
            }

            if (kind == ScrySidecarKind.Batch &&
                request.Method == HttpMethod.Get &&
                Encoded(request.RequestUri) is { } batch)
            {
                return entry with {RequestJson = SidecarJson.Prettify(ScryJson.SerializeToUtf8(QueryUrl.DecodeBatch(batch)))};
            }

            // Safe to read: ScryClient sends JSON bodies as ByteArrayContent, which re-reads.
            if (request.Content is not null &&
                kind is ScrySidecarKind.Query or ScrySidecarKind.Batch or ScrySidecarKind.Attachment or ScrySidecarKind.Subscription or ScrySidecarKind.Command)
            {
                // language=json
                var body = await RequestBody(request.Content, cancel);
                return entry with
                {
                    // A live query's request is an ordinary query, so it reads as one.
                    Request = kind is ScrySidecarKind.Query or ScrySidecarKind.Subscription ? ScryJson.DeserializeRequest(body) : null,
                    RequestJson = SidecarJson.Prettify(body),
                    AttachmentRequestBody = kind == ScrySidecarKind.Attachment ? body : null
                };
            }
        }
        catch
        {
            // An undecodable request is still worth listing; the panes it cannot fill stay empty.
        }

        return entry;
    }

    // A command carrying files is known by its JSON. The files are left alone: reading them here would hold
    // them in memory whole, and one given as a stream can be read once.
    [return: Json]
    static async Task<byte[]> RequestBody(HttpContent content, Cancel cancel)
    {
        if (content is UploadContent upload)
        {
            return upload.Command;
        }

        return await content.ReadAsByteArrayAsync(cancel);
    }

    static ScrySidecarEntry WithResponse(ScrySidecarEntry entry, HttpResponseMessage response) =>
        entry with
        {
            Status = (int)response.StatusCode,
            ReasonPhrase = response.ReasonPhrase,
            ResponseHeaders = Flatten(response.Headers, response.Content.Headers)
        };

    static async Task<ScrySidecarEntry> CaptureBody(
        ScrySidecarEntry entry,
        HttpResponseMessage response,
        [Json] byte[] body,
        Cancel cancel)
    {
        try
        {
            if (MultipartResponse.TryGetBoundary(response, out var boundary))
            {
                using var reader = new MultipartReader(boundary, new MemoryStream(body));
                var sizes = new List<int>();
                byte[]? envelope = null;
                while (await reader.ReadNextSectionAsync(cancel) is { } section)
                {
                    var part = await MultipartResponse.ReadPartBytes(section, cancel);
                    if (MultipartResponse.IsBinary(section))
                    {
                        sizes.Add(part.Length);
                    }
                    else
                    {
                        envelope = part;
                    }
                }

                return entry with
                {
                    ResponseJson = envelope is null ? null : SidecarJson.Prettify(envelope),
                    BinaryPartSizes = sizes
                };
            }

            entry = entry with {ResponseJson = SidecarJson.Prettify(body)};
            if (!response.IsSuccessStatusCode &&
                ScryJson.TryDeserializeError(body) is { } error)
            {
                entry = entry with {Error = error.Error};
            }

            return entry;
        }
        catch
        {
            return entry;
        }
    }

    static ScrySidecarKind Classify(HttpRequestMessage request)
    {
        var path = request.RequestUri?.AbsolutePath ?? "";
        if (path.EndsWith("/attachment", StringComparison.Ordinal))
        {
            return ScrySidecarKind.Attachment;
        }

        if (path.EndsWith("/batch", StringComparison.Ordinal))
        {
            return ScrySidecarKind.Batch;
        }

        if (path.EndsWith("/stream", StringComparison.Ordinal))
        {
            return ScrySidecarKind.Stream;
        }

        // Ahead of the JSON-body rule below, which it would otherwise match: that rule buffers the
        // response, and this one's never ends.
        if (path.EndsWith($"/{ScryLive.Route}", StringComparison.Ordinal))
        {
            return ScrySidecarKind.Subscription;
        }

        // The mailbox, ahead of the command rule its path would otherwise be mistaken for part of: a
        // stream that never ends, and the acknowledgements posted beside it.
        if (path.EndsWith($"/{ScryCommandProtocol.MailboxRoute}", StringComparison.Ordinal) ||
            path.EndsWith($"/{ScryCommandProtocol.AcknowledgeRoute}", StringComparison.Ordinal))
        {
            return ScrySidecarKind.Mailbox;
        }

        // Ahead of it too, for the same reason: a command's answer may be a stream of receipts.
        if (IsCommand(path) ||
            path.EndsWith($"/{ScryCommandProtocol.CapabilitiesRoute}", StringComparison.Ordinal))
        {
            return ScrySidecarKind.Command;
        }

        if (request.Method == HttpMethod.Get &&
            Encoded(request.RequestUri) is not null)
        {
            return ScrySidecarKind.Query;
        }

        if (request.Method == HttpMethod.Post &&
            request.Content?.Headers.ContentType?.MediaType == "application/json")
        {
            return ScrySidecarKind.Query;
        }

        return ScrySidecarKind.Other;
    }

    // A command sent, or one asked for again by the id its path ends in.
    static bool IsCommand(string path)
    {
        var route = $"/{ScryCommandProtocol.Route}";
        if (path.EndsWith(route, StringComparison.Ordinal))
        {
            return true;
        }

        var slash = path.LastIndexOf('/');
        return slash > 0 &&
               Guid.TryParse(path.AsSpan(slash + 1), out _) &&
               path.AsSpan(0, slash).EndsWith(route, StringComparison.Ordinal);
    }

    /// <summary>The URL's <see cref="QueryUrl.Parameter"/> value, when present.</summary>
    static string? Encoded(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Query.Length == 0)
        {
            return null;
        }

        foreach (var pair in uri.Query.TrimStart('?').Split('&'))
        {
            if (pair.StartsWith(QueryUrl.Parameter + '=', StringComparison.Ordinal))
            {
                return Uri.UnescapeDataString(pair[(QueryUrl.Parameter.Length + 1)..]);
            }
        }

        return null;
    }

    static List<KeyValuePair<string, string>> Flatten(HttpHeaders headers, HttpContentHeaders? content)
    {
        var list = new List<KeyValuePair<string, string>>();
        foreach (var header in headers)
        {
            list.Add(new(header.Key, string.Join(", ", header.Value)));
        }

        if (content is not null)
        {
            foreach (var header in content)
            {
                list.Add(new(header.Key, string.Join(", ", header.Value)));
            }
        }

        return list;
    }
}
