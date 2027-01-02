namespace Scry;

/// <summary>Registration and endpoint wiring for the Scry server.</summary>
public static partial class ScryServiceExtensions
{
    /// <summary>Registers the query executor and builds the allow-list schema from the model.</summary>
    public static IServiceCollection AddScry<TContext>(this IServiceCollection services, Action<ScryOptions> configure)
        where TContext : DbContext
    {
        var options = new ScryOptions(typeof(TContext));
        configure(options);

        var schema = Schema.Build(options);
        var processor = new ScryProcessor(schema, options);
        services.AddSingleton(options);
        services.AddSingleton(processor);
        services.AddSingleton(processor.PolicyCache);

        // Through a factory rather than as the instance, so that whoever resolves it — the interceptor
        // first, usually — has also handed it the services its backplane comes from.
        services.AddSingleton(_ => processor.Changes.Attach(_));
        services.TryAddSingleton<ScryChangeInterceptor>();
        if (options.Backplane is { } backplane)
        {
            services.AddSingleton(backplane);
        }

        options.BackplaneServices?.Invoke(services);
        foreach (var register in options.DispatcherServices)
        {
            register(services);
        }

        if (options.Disclosure is { } disclosure)
        {
            AddDisclosure(services, disclosure);
        }

        // In the container so that one instance serves the processor and anything of the host's that
        // reads it, and so that the container disposes a store it built.
        if (options.CommandMailbox is { } mailbox)
        {
            mailbox.Services?.Invoke(services);
            if (mailbox.Store is { } store)
            {
                services.TryAddSingleton(store);
            }
            else
            {
                services.TryAddSingleton(mailbox.Build);
            }
        }

        if (options.ClientUsage is { } usage)
        {
            AddClientUsage(services, usage, processor, schema);
        }

        return services;
    }

    // An auditor like one of the host's own, so it hears what they hear on every transport, and a host
    // without it has one fewer to call. The store is in the container for whatever reads it back.
    static void AddClientUsage(IServiceCollection services, ScryClientUsageOptions usage, ScryProcessor processor, Schema schema)
    {
        if (usage.Store is { } store)
        {
            services.TryAddSingleton(store);
        }
        else
        {
            services.TryAddSingleton(usage.Build);
        }

        services.AddSingleton(_ => new UsageRecorder(processor, schema, usage, _.GetRequiredService<IScryUsageStore>()));
        services.AddSingleton<IScryAuditor>(_ => _.GetRequiredService<UsageRecorder>());
        services.AddHostedService(_ => new UsageWriter(_.GetRequiredService<UsageRecorder>(), usage));
    }

    // The sink goes into the container so that one instance serves everything that records — the
    // processor, and a reviewer's screen recording what it showed — and so that the container is what
    // disposes one it built. A sink the host handed over as an instance stays the host's to dispose.
    static void AddDisclosure(IServiceCollection services, ScryDisclosureOptions disclosure)
    {
        disclosure.Services?.Invoke(services);

        // A journal is built here even over a sink the host handed over: it holds files and a thread,
        // and the container closing it is what ships what is left when the host stops.
        if (disclosure is {Sink: { } sink, JournalDirectory: null})
        {
            services.TryAddSingleton(sink);
        }
        else
        {
            services.TryAddSingleton(disclosure.Build);
        }

        // A store is usually more than a sink: what reads the record back, erases from it, says how
        // it stands. One handed over as the sink is handed out as whichever of those it also is, so
        // that a screen over the record finds them without the host registering each.
        if (disclosure.Sink is IScryDisclosureReader reader)
        {
            services.TryAddSingleton(reader);
        }

        if (disclosure.Sink is IScryDisclosureEraser eraser)
        {
            services.TryAddSingleton(eraser);
        }

        if (disclosure.Sink is IScryDisclosureStatus status)
        {
            services.TryAddSingleton(status);
        }

        if (disclosure.Sink is IScryDisclosureVerifier verifier)
        {
            services.TryAddSingleton(verifier);
        }

        // What records a reviewer's questions, over the same sink and under the same settings as
        // the answers: so a screen over the record finds it whether or not the host serves queries.
        services.TryAddSingleton(_ => new ScryDisclosureReviews(_.GetRequiredService<IScryDisclosureSink>(), disclosure));

        // What records what host code sends outside Scry — a handler's email, a job's export — into
        // the same record, so a worker with no model records where the servers do.
        services.TryAddSingleton(_ => new ScryExternalDisclosures(_.GetRequiredService<IScryDisclosureSink>(), disclosure));

        // Where a call's transport did not say who is asking, the current request is what does.
        services.AddHttpContextAccessor();
    }

    /// <param name="services">The host's services.</param>
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers the disclosure record for a host that reads it and serves no queries: an admin
        /// application with the disclosure explorer on it, apart from the servers that answer. Needs no
        /// model and no <c>AddScry</c>: what it registers is the store, as whichever of reader, eraser,
        /// status and verifier it is, <see cref="ScryDisclosureReviews"/> to record what is read, and
        /// <see cref="ScryExternalDisclosures"/> to record what host code sends outside Scry: a worker
        /// handling commands for the serving nodes registers this to record what its handlers send.
        /// </summary>
        /// <param name="sink">
        /// The store the serving nodes record to, or a sink in front of it. What a reviewer asks is
        /// recorded with it, before it is answered.
        /// </param>
        /// <param name="configure">
        /// The audit's settings. Of them only <see cref="ScryDisclosureOptions.AllowAnonymous"/>,
        /// <see cref="ScryDisclosureOptions.AddressKey"/>, <see cref="ScryDisclosureOptions.Node"/> and
        /// <see cref="ScryDisclosureOptions.Clock"/> are read here; the same lambda the serving nodes
        /// are configured with can be passed, so that the key is the same.
        /// </param>
        public IServiceCollection AddScryDisclosureRecord(IScryDisclosureSink sink, Action<ScryDisclosureOptions>? configure = null)
        {
            var disclosure = new ScryDisclosureOptions();
            configure?.Invoke(disclosure);
            disclosure.Sink = sink;
            AddDisclosure(services, disclosure);
            return services;
        }

        /// <summary>
        /// Registers change reporting on its own, for a process that writes the data a Scry server reads
        /// but serves no queries itself — a worker handling messages, an importer. With
        /// <see cref="ScryChangeInterceptor"/> on its contexts and an <see cref="IScryChangeBackplane"/>
        /// registered, what it saves reaches the live queries held by the nodes that do serve them.
        /// </summary>
        /// <remarks>
        /// <c>AddScry</c> registers the same two services, so a host calling that needs nothing from this.
        /// </remarks>
        public IServiceCollection AddScryChanges()
        {
            services.TryAddSingleton(_ => new ScryChanges().Attach(_));
            services.TryAddSingleton<ScryChangeInterceptor>();
            return services;
        }
    }

    /// <summary>Maps the query-execution endpoint at <paramref name="pattern"/>.</summary>
    public static IEndpointConventionBuilder MapScry(this IEndpointRouteBuilder endpoints, [Syntax("Route")] string pattern)
    {
        ScryOptions options;
        bool hasCapabilities;

        // Validate the annotations against the live EF model once, at startup, where a model exists.
        // A misapplied [Queryable]/[QueryableComplex] fails loudly here rather than obscurely per-query.
        using (var scope = endpoints.ServiceProvider.CreateScope())
        {
            options = scope.ServiceProvider.GetRequiredService<ScryOptions>();
            var processor = scope.ServiceProvider.GetRequiredService<ScryProcessor>();
            processor.EnsureReady(endpoints.ServiceProvider);
            RefuseUnscopedCaching(options, processor);
            hasCapabilities = processor.HasCapabilities;
        }

        // One call, every transport of the same query surface: streaming reads it a row at a time and
        // batching carries several queries at once, but neither widens what can be asked. Mapping them
        // separately would only invite deployments where one is protected and the others are not.
        // Conventions applied to the returned builder reach all of them.
        //
        // The attachment endpoint belongs here for that reason above all: it answers about a row of the
        // same model, so a deployment that authorizes queries and leaves it open would be handing out
        // by key exactly what the guard on the others exists to protect.
        List<IEndpointConventionBuilder> builders =
        [
            MapRead(endpoints, pattern, Handle),
            MapRead(endpoints, $"{pattern.TrimEnd('/')}/stream", HandleStream),
            MapRead(endpoints, $"{pattern.TrimEnd('/')}/batch", HandleBatch),
            MapRead(endpoints, $"{pattern.TrimEnd('/')}/attachment", HandleAttachment)
        ];

        // The same query, or the same batch of them, asked as a URL. One handler serves both forms: a
        // GET carries the request in its query string instead of its body, and nothing downstream of
        // that difference changes — same validation, same allow-list, same policies. It exists because
        // a POST is uncacheable by everything between the client and here, where a GET is answered by
        // the caller's own cache and revalidated with an ETag. See QueryUrl for why the request travels
        // in the URL rather than in content on the GET.
        //
        // A limit of zero says this deployment will not have queries in URLs at all, and the route is
        // simply not mapped: routing then answers a GET with a 405 naming the others, which is both the
        // accurate status and a capability that is absent rather than guarded — there is no handler for
        // a stale client to reach, and no URL for this server to read or log.
        if (options.QueryUrlLimit > 0)
        {
            builders.Add(endpoints.MapGet(pattern, Handle));
            builders.Add(endpoints.MapGet($"{pattern.TrimEnd('/')}/batch", HandleBatch));
        }

        // A live query: the same query surface again, answered more than once. Mapped only where the
        // deployment has said how many it will hold, for the reason a zero URL limit maps no GET — a
        // capability that is absent has no handler for anyone to reach. In the same list as the rest,
        // so whatever guards a query guards the stream of its answers.
        if (options.MaxSubscriptions > 0)
        {
            builders.Add(MapRead(endpoints, $"{pattern.TrimEnd('/')}/{ScryLive.Route}", HandleSubscribe));
        }

        // Commands: the one write surface, mapped only where the deployment said how many it will have in
        // flight — a server serves writes because it asked to. In the same list as the rest, so whatever
        // guards a query guards a write, and whatever guards a command guards asking for it again.
        var root = pattern.TrimEnd('/');
        if (options.MaxPendingCommands > 0)
        {
            builders.Add(endpoints.MapPost($"{root}/{ScryCommandProtocol.Route}", HandleCommand));
            builders.Add(endpoints.MapGet($"{root}/{ScryCommandProtocol.Route}/{{id:guid}}", HandleReceipt));

            // The mailbox, only where the host keeps one: absent rather than guarded, as the rest are.
            if (options.CommandMailbox is not null)
            {
                builders.Add(endpoints.MapGet($"{root}/{ScryCommandProtocol.MailboxRoute}", HandleMailbox));
                builders.Add(endpoints.MapPost($"{root}/{ScryCommandProtocol.AcknowledgeRoute}", HandleAcknowledge));
            }
        }

        // What the caller may do: the commands where they are served, and the capabilities — which send
        // nothing, so are read where commands are off too.
        if (options.MaxPendingCommands > 0 ||
            hasCapabilities)
        {
            builders.Add(endpoints.MapGet($"{root}/{ScryCommandProtocol.CapabilitiesRoute}", HandleCapabilities));
        }

        return new Endpoints(builders);
    }

    // What reads and changes nothing, asked with a body: by POST, or by QUERY (RFC 10008), which is a
    // POST's body with a GET's promise that asking twice is harmless. One handler for both, so neither
    // is validated or guarded differently. A command is never mapped this way: it writes, and a hop
    // may repeat a QUERY of its own accord.
    static IEndpointConventionBuilder MapRead(IEndpointRouteBuilder endpoints, [Syntax("Route")] string pattern, RequestDelegate handler) =>
        endpoints.MapMethods(pattern, readMethods, handler);

    static string[] readMethods = [HttpMethods.Post, HttpMethods.Query];

    /// <summary>
    /// Refuses at startup to answer conditionally from a source whose rows depend on who asked, unless
    /// the host has said what a cached response belongs to.
    /// </summary>
    /// <remarks>
    /// A row policy reads the request, so the same query answers differently for two callers while its
    /// URL — and therefore its ETag — says nothing about which one. A browser profile outlives a
    /// sign-out, so the next identity revalidates, matches, and is handed the previous one's rows.
    /// Loud here rather than silent there: caching is opt-in, so a host that asked for it is told
    /// exactly what else to set.
    /// </remarks>
    internal static void RefuseUnscopedCaching(ScryOptions options, ScryProcessor processor)
    {
        if (options.QueryFreshness is null ||
            options.CacheScope is not null)
        {
            return;
        }

        const string remedy = "Set ScryOptions.CacheScope to what such a response belongs to (a tenant, a principal), or leave ScryOptions.QueryFreshness unset to answer nothing conditionally.";
        if (processor.CallerDependentSources.FirstOrDefault() is { Source: { } source } dependence)
        {
            var hint = dependence.Hint is null ? "" : $" {dependence.Hint}";
            throw new($"'{source}' {dependence.Why} — and a cached response identified by a URL does not say who that was. {remedy}{hint}");
        }

        // A caller the policy refuses is answered 403 when it asks the server, but a response cached
        // for one it allowed is handed to the next identity by a cache that never asks.
        if (options.QueryFilters is {Policy: { } policy})
        {
            throw new($"Query filter policy '{policy.Name}' decides per caller whether a query may lift the query filters — and a cached response identified by a URL does not say who asked. {remedy}");
        }
    }

    sealed class Endpoints(IReadOnlyList<IEndpointConventionBuilder> builders) :
        IEndpointConventionBuilder
    {
        public void Add(Action<EndpointBuilder> convention)
        {
            foreach (var builder in builders)
            {
                builder.Add(convention);
            }
        }

        public void Finally(Action<EndpointBuilder> convention)
        {
            foreach (var builder in builders)
            {
                builder.Finally(convention);
            }
        }
    }

    /// <summary>
    /// Streams a list result as newline-delimited JSON. Validation has already run to completion by the
    /// time the first row is pulled, so a rejection is still a 400 with a body; past that point the
    /// status is committed and a failure is reported through the stream's closing marker instead.
    /// </summary>
    static async Task HandleStream(HttpContext context)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<ScryOptions>();
        var processor = services.GetRequiredService<ScryProcessor>();

        Advertise(context, processor, options);
        if (!await RequireJson(context))
        {
            return;
        }

        var started = Stopwatch.GetTimestamp();
        // language=json
        var body = await ReadBody(context);

        QueryRequest request;
        try
        {
            request = ScryJson.DeserializeRequest(body);
        }
        catch (ScryWireException exception)
        {
            // Never reaches the processor, so it is metered here — an unparseable payload is a signal
            // the outcome tag exists for.
            QueryRecorder.Malformed(Stopwatch.GetElapsedTime(started));
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ScryErrorCode.WireFormat);
            return;
        }

        var drifted = request.Stamp is { } stamp && stamp != processor.SchemaStamp;

        ScryStreamMarker begin;
        bool diverting;
        IAsyncEnumerable<ReadOnlyMemory<byte>> rows;
        var budget = ResponseBudget.For(options);
        var collector = new BinaryPartCollector(budget);
        try
        {
            var db = (DbContext)services.GetRequiredService(options.ContextType);

            // The live response dictionary, so a policy's writes are already on the response rather
            // than needing a copy step that could run after the stream has started and headers are
            // fixed. Validation and policies both complete before Stream returns, so anything written
            // is in place before the begin marker below. Rows arrive as finished JSON bytes, written
            // by the projection's shape writer rather than through per-row dictionaries.
            (begin, diverting, rows) = await processor.StreamBufferedAsync(
                request,
                db,
                services,
                context.Request.Headers,
                context.Response.Headers,
                context.RequestAborted,
                collector,
                budget,
                options.DisclosureCaller(context));
        }
        catch (ScryValidationException exception)
        {
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ErrorCodes.Classify(exception));
            return;
        }
        catch (ScryPermissionException exception)
        {
            // The stream is built before its first byte is written, so a denial found while building
            // it still answers as a status — the response has not started.
            await WriteError(context, StatusCodes.Status403Forbidden, exception.Message, ScryErrorCode.Forbidden);
            return;
        }
        catch (Exception)
        {
            await WriteError(context, StatusCodes.Status500InternalServerError, "Query execution failed.", ErrorCodes.Failed(drifted));
            return;
        }

        // A plan with a [BinaryTransfer] slot commits to multipart before the first byte — the
        // decision is the plan's, not the data's, so an all-null result still wraps. Sections of
        // ndjson lines alternate with each row's binary parts, and every part precedes the line that
        // references it; a reader therefore holds at most one row's parts. Markers are ordinary lines.
        var multipart = diverting ? ScryMultipart.Create(context.Response.Body) : null;
        context.Response.ContentType = multipart?.ContentType ?? ScryStream.ContentType;
        if (multipart is not null)
        {
            await multipart.OpenPart(ScryStream.ContentType, context.RequestAborted);
        }

        await WriteLine(context, begin);

        try
        {
            await foreach (var row in rows)
            {
                // The row's bytes are written (and its binary values collected) before it is yielded,
                // so the parts drained here are exactly this row's. Draining is what resets the
                // placeholder indices per line.
                if (multipart is not null &&
                    collector.Count > 0)
                {
                    foreach (var part in collector.Drain())
                    {
                        await multipart.WriteBinary(part, context.RequestAborted);
                    }

                    await multipart.OpenPart(ScryStream.ContentType, context.RequestAborted);
                }

                await WriteLine(context, row);
            }
        }
        catch (Exception exception)
            when (!context.RequestAborted.IsCancellationRequested)
        {
            // The status is long since sent, so this is the only channel left to say the rows are not
            // the whole answer. A validation message is the client's own doing and is safe to repeat;
            // anything else would leak internals, exactly as it would on a non-streamed response. The
            // code is the one that response would have carried, as the hub puts it on its marker, so a
            // reader surfaces the failure as the same exception whether it came before the first row
            // or after the tenth — and a drifted client's fault as the stale client it most likely is.
            var (error, code) = exception switch
            {
                ScryValidationException validation => (validation.Message, ErrorCodes.Classify(validation)),
                ScryPermissionException permission => (permission.Message, ScryErrorCode.Forbidden),
                _ => ("Query execution failed.", ErrorCodes.Failed(drifted))
            };
            await WriteLine(
                context,
                new ScryStreamMarker
                {
                    Kind = ScryStream.Error,
                    Error = error,
                    Code = code
                });
            if (multipart is not null)
            {
                await multipart.Terminate(context.RequestAborted);
            }

            return;
        }

        await WriteLine(context, new ScryStreamMarker {Kind = ScryStream.End});
        if (multipart is not null)
        {
            await multipart.Terminate(context.RequestAborted);
        }
    }

    /// <summary>
    /// Executes a batch of queries as one request, asked as a URL or as a body as one query is. Only an
    /// envelope failure — an unreadable request, an unsupported wire version, more entries than
    /// <c>MaxBatchSize</c>, or a URL carrying what must stay out of one — is a non-success status;
    /// a rejected or failed entry is reported in its own result alongside the entries that succeeded.
    /// </summary>
    static async Task HandleBatch(HttpContext context)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<ScryOptions>();
        var processor = services.GetRequiredService<ScryProcessor>();

        Advertise(context, processor, options);

        var started = Stopwatch.GetTimestamp();
        var url = HttpMethods.IsGet(context.Request.Method);
        if (url)
        {
            if (await Settled(context, processor, options))
            {
                return;
            }
        }
        else if (!await RequireJson(context))
        {
            return;
        }

        QueryBatchRequest request;
        try
        {
            request = url
                ? QueryUrl.DecodeBatch(context.Request.Query[QueryUrl.Parameter])
                : ScryJson.DeserializeBatchRequest(await ReadBody(context));
        }
        catch (ScryWireException exception)
        {
            QueryRecorder.Malformed(Stopwatch.GetElapsedTime(started));
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ScryErrorCode.WireFormat);
            return;
        }

        try
        {
            var db = (DbContext)services.GetRequiredService(options.ContextType);

            // Each entry that is a list or page is written straight from its projected rows into the
            // batch envelope — no dictionaries, no JsonElement round trip, and no second pass over
            // every entry to serialize the envelope around them. An entry the writer cannot reproduce
            // is serialized into the same envelope; the bytes are what ExecuteBatch would have produced.
            using var spill = new ResponseSpill(context, options.ResponseSpillThreshold);
            var budget = ResponseBudget.For(options);
            var collector = new BinaryPartCollector(budget);
            await processor.ExecuteBatchBufferedAsync(
                request,
                db,
                services,
                context.Request.Headers,
                context.Response.Headers,
                spill.Output,
                collector,
                spill,
                budget,
                context.RequestAborted,
                options.DisclosureCaller(context),
                url,
                Revalidates(context, options, url));

            // Something is already on the wire, which nothing on a model carrying a binary member is
            // ever allowed to put there — so the collector is empty by construction.
            if (spill.Committed)
            {
                await spill.CompleteAsync(context.RequestAborted);
                return;
            }

            // One flat multipart for the whole batch: the collector threads through every entry, so
            // the parts are numbered globally and the batch envelope arrives last, referencing them.
            if (collector.Count > 0)
            {
                var multipart = ScryMultipart.Create(context.Response.Body);
                context.Response.ContentType = multipart.ContentType;
                foreach (var part in collector.Parts)
                {
                    await multipart.WriteBinary(part, context.RequestAborted);
                }

                await multipart.OpenPart("application/json", context.RequestAborted);
                await context.Response.Body.WriteAsync(spill.Pending, context.RequestAborted);
                await multipart.Terminate(context.RequestAborted);
                return;
            }

            await spill.CompleteAsync(context.RequestAborted);
        }
        catch (ScryValidationException exception)
            when (!context.Response.HasStarted)
        {
            // Envelope-level only: a per-entry rejection never reaches here.
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ErrorCodes.Classify(exception), exception.RequiresBody);
        }
        catch (ScryPermissionException exception)
            when (!context.Response.HasStarted)
        {
            // Envelope-level only in the same way: an entry's denial is answered in that entry's result.
            await WriteError(context, StatusCodes.Status403Forbidden, exception.Message, ScryErrorCode.Forbidden);
        }
        catch (Exception)
            when (!context.Response.HasStarted &&
                  !context.RequestAborted.IsCancellationRequested)
        {
            await WriteError(context, StatusCodes.Status500InternalServerError, "Query execution failed.", ScryErrorCode.ExecutionFailed);
        }
    }

    /// <summary>
    /// Reads the request body as the UTF-8 it arrived as. The wire readers take those bytes directly, so
    /// decoding to a string first would transcode to UTF-16 only for the JSON reader to transcode back —
    /// and the bytes are what a caller fingerprinting the request would hash.
    /// </summary>
    /// <remarks>
    /// A declared length only sizes the buffer, and only up to <see cref="PresizeCeiling"/>; it is never
    /// trusted as the amount to read. A body shorter than its Content-Length stays what it is today — a
    /// short buffer, so a parse failure and a 400 — rather than an exhausted read surfacing as a 500.
    /// </remarks>
    [return: Json]
    internal static async Task<byte[]> ReadBody(HttpContext context)
    {
        if (context.Request.ContentLength is > 0 and <= PresizeCeiling)
        {
            var declared = (int) context.Request.ContentLength;
            var exact = new byte[declared];
            var read = await context.Request.Body.ReadAtLeastAsync(
                exact,
                declared,
                throwOnEndOfStream: false,
                context.RequestAborted);

            // The server never receives more than Content-Length — the host stops the body there — so a
            // full read is the whole body in one right-sized array. A short read means a truncated body,
            // which stays exactly what it was before: unparseable, and answered as a malformed request.
            if (read == declared)
            {
                return exact;
            }

            return exact[..read];
        }

        // No usable length: none was declared (a chunked body), or the one declared is more than is
        // taken on trust. The buffer grows with what actually arrives and is copied out once.
        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
        return buffer.ToArray();
    }

    /// <summary>
    /// The most a declared Content-Length is allowed to pre-size the body buffer. A length is a claim
    /// the client makes before sending a byte, and the host checks it against its own limit only on
    /// the first read — after this method has already sized to it. Sizing to the claim would let a
    /// request that declares gigabytes and then sends nothing hold that much memory for as long as
    /// the host keeps the connection open. Above the ceiling the buffer grows with the bytes that
    /// arrive, so a body costs memory in proportion to what was actually sent.
    /// </summary>
    internal const int PresizeCeiling = 64 * 1024;

    static Task WriteLine(HttpContext context, ScryStreamMarker marker) =>
        WriteLine(context, ScryJson.Serialize(marker));

    static async Task WriteLine(HttpContext context, ReadOnlyMemory<byte> json)
    {
        await context.Response.Body.WriteAsync(json, context.RequestAborted);
        await context.Response.WriteAsync("\n", context.RequestAborted);

        // Flushed per line: a stream a client reads incrementally is the point, and a buffered response
        // would deliver it as one block anyway.
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    static async Task WriteLine(HttpContext context, string json)
    {
        await context.Response.WriteAsync(json, context.RequestAborted);
        await context.Response.WriteAsync("\n", context.RequestAborted);

        // Flushed per line: a stream a client reads incrementally is the point, and a buffered response
        // would deliver it as one block anyway.
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    // What a query asked by URL is remembered under, where the disclosure audit will have a 304
    // for it to record. Null everywhere else, so nothing is hashed for nobody to read.
    [ReturnSyntax(Syntax.Uri)]
    static string? Revalidates(HttpContext context, ScryOptions options, bool url)
    {
        if (!url ||
            options.Disclosure is null ||
            options.QueryFreshness is null)
        {
            return null;
        }

        return QueryEtag.Query(context.Request);
    }

    /// <summary>
    /// What a request asked as a URL gets before it is decoded: the directives its answer may be kept
    /// under, and a <c>304</c> where the caller already holds that answer. Returns whether the request
    /// has been answered, and there is nothing left to do.
    /// </summary>
    static async Task<bool> Settled(HttpContext context, ScryProcessor processor, ScryOptions options)
    {
        // A URL identifies a response, so a cache may keep this one — but only the cache belonging
        // to the caller. Rows are shaped by policies that read the request, so the same URL answers
        // differently for two principals and a shared cache would hand one of them the other's
        // rows. `no-cache` keeps a stored copy revalidating rather than expiring on a guess: with
        // no validator on the response, a browser is free to invent a freshness lifetime and serve
        // stale rows without asking. An app that knows better can widen this above the endpoint.
        context.Response.Headers.CacheControl = "private, no-cache";

        // Answered from what the caller already holds, where the host has said how to tell that
        // nothing has changed. Before the request is decoded, since proving a repeat is the whole
        // point of not doing the work — and after Cache-Control above, so a 304 carries both
        // directives: a client merges a 304's headers into the response it kept, and `no-cache`
        // alone would strip `private` from its stored copy.
        try
        {
            return await QueryEtag.NotModified(context, processor, options);
        }
        // What can fail here is the server's: the host's freshness source, or the disclosure audit
        // not taking the record of telling the caller its copy is still current. Either is
        // answered as any other failure is, without saying what it was.
        catch (Exception)
            when (!context.Response.HasStarted &&
                  !context.RequestAborted.IsCancellationRequested)
        {
            await WriteError(context, StatusCodes.Status500InternalServerError, "Query execution failed.", ScryErrorCode.ExecutionFailed);
            return true;
        }
    }

    static async Task Handle(HttpContext context)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<ScryOptions>();
        var processor = services.GetRequiredService<ScryProcessor>();

        Advertise(context, processor, options);

        var started = Stopwatch.GetTimestamp();
        var url = HttpMethods.IsGet(context.Request.Method);
        if (url)
        {
            if (await Settled(context, processor, options))
            {
                return;
            }
        }
        else if (!await RequireJson(context))
        {
            return;
        }

        QueryRequest request;
        try
        {
            request = url
                ? QueryUrl.Decode(context.Request.Query[QueryUrl.Parameter])
                : ScryJson.DeserializeRequest(await ReadBody(context));
        }
        catch (ScryWireException exception)
        {
            // A malformed request carries no usable stamp, so it is never attributed to staleness.
            // It also never reaches the processor, so it is metered here.
            QueryRecorder.Malformed(Stopwatch.GetElapsedTime(started));
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ScryErrorCode.WireFormat);
            return;
        }

        // A stamp that disagrees marks the client as generated against a different model surface.
        // Validation failures carry their own attribution (ScryValidationException.StaleClient); for
        // an execution failure this is the only attribution available — a drifted client faulting the
        // server is far more likely stale than the server broken, and marking it lets the client
        // prompt a reload instead of presenting an unexplained server error.
        var drifted = request.Stamp is { } stamp && stamp != processor.SchemaStamp;

        try
        {
            var db = (DbContext)services.GetRequiredService(options.ContextType);

            // The result is written straight from the projected values — no dictionaries, no
            // JsonElement round trip — whatever its kind, a drifted client's alias-carrying envelope
            // included.
            using var spill = new ResponseSpill(context, options.ResponseSpillThreshold);

            // One budget for the JSON and the parts, since the limit is on what the response carries
            // and either can be most of it.
            var budget = ResponseBudget.For(options);
            var output = budget?.Charging(spill.Output) ?? spill.Output;
            var collector = new BinaryPartCollector(budget);
            await processor.TryExecuteBufferedAsync(
                request,
                db,
                services,
                context.Request.Headers,
                context.Response.Headers,
                output,
                spill,
                collector,
                context.RequestAborted,
                url,
                caller: options.DisclosureCaller(context),
                revalidates: Revalidates(context, options, url));

            // Something is already on the wire, which only a plan carrying no binary slot is ever
            // allowed to put there — so the collector is empty by construction and there is nothing
            // left to decide, only the tail to send.
            if (spill.Committed)
            {
                await spill.CompleteAsync(context.RequestAborted);
                return;
            }

            // A result that diverted [BinaryTransfer] values travels as multipart: the raw parts
            // first, then the JSON envelope that references them. Such a result is never allowed to
            // spill, so the envelope is whole here and parts-first is free. Anything else is today's
            // plain JSON, byte for byte.
            if (collector.Count > 0)
            {
                var multipart = ScryMultipart.Create(context.Response.Body);
                context.Response.ContentType = multipart.ContentType;
                foreach (var part in collector.Parts)
                {
                    await multipart.WriteBinary(part, context.RequestAborted);
                }

                await multipart.OpenPart("application/json", context.RequestAborted);
                await context.Response.Body.WriteAsync(spill.Pending, context.RequestAborted);
                await multipart.Terminate(context.RequestAborted);
                return;
            }

            await spill.CompleteAsync(context.RequestAborted);
        }
        catch (ScryValidationException exception)
            when (!context.Response.HasStarted)
        {
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ErrorCodes.Classify(exception), exception.RequiresBody);
        }
        catch (ScryPermissionException exception)
            when (!context.Response.HasStarted)
        {
            await WriteError(context, StatusCodes.Status403Forbidden, exception.Message, ScryErrorCode.Forbidden);
        }
        catch (Exception)
            when (!context.Response.HasStarted &&
                  !context.RequestAborted.IsCancellationRequested)
        {
            // Never leak internals (stack traces, SQL) to the client.
            await WriteError(context, StatusCodes.Status500InternalServerError, "Query execution failed.", ErrorCodes.Failed(drifted));
        }
    }

    static async Task HandleAttachment(HttpContext context)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<ScryOptions>();
        var processor = services.GetRequiredService<ScryProcessor>();

        // Advertised here for the same reason as on a query, and on a 404 too: a client whose fetch
        // stopped working wants to know whether its model drifted.
        Advertise(context, processor, options);
        if (!await RequireJson(context))
        {
            return;
        }

        var started = Stopwatch.GetTimestamp();
        // language=json
        var body = await ReadBody(context);

        AttachmentRequest request;
        try
        {
            request = ScryJson.DeserializeAttachmentRequest(body);
        }
        catch (ScryWireException exception)
        {
            QueryRecorder.Malformed(Stopwatch.GetElapsedTime(started));
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ScryErrorCode.WireFormat);
            return;
        }

        var drifted = request.Stamp is { } stamp && stamp != processor.SchemaStamp;

        try
        {
            var db = (DbContext) services.GetRequiredService(options.ContextType);
            var result = await processor.FetchAttachmentAsync(
                request,
                db,
                services,
                context.Request.Headers,
                context.Response.Headers,
                context.RequestAborted,
                options.DisclosureCaller(context));

            // Refused, absent, and policy-filtered arrive here as one answer and leave as one status.
            // A body would only give a caller holding a guessed key something to tell them apart by.
            if (!result.Found)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // The row was readable and its column holds nothing. Distinct from the 404 above: this
            // says the value is absent, not that the caller may not have it.
            if (result.Value is not { } value)
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            // What the model said the bytes are, or what the policy said this row's are. Sent nosniff
            // because a declared type is a statement about a column, and the bytes under it are
            // whatever was stored: a browser re-deciding from the content is the one way a wrong
            // label becomes a wrong behaviour.
            var contentType = result.ContentType ?? AttachmentMedia.Default;
            context.Response.ContentType = contentType;
            context.Response.Headers.XContentTypeOptions = "nosniff";

            // A download, never a document. The endpoint answers POST, and an HTML form navigates a
            // browser with POST — so without this a type that scripts as a top-level document
            // (text/html, image/svg+xml) would run on this origin as whoever the browser sent. The
            // sandbox policy is the same answer for a browser that renders inline anyway. Neither
            // touches a client that fetches the bytes programmatically, which is every Scry client.
            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName($"{request.Member}{AttachmentMedia.Extension(contentType)}");
            context.Response.Headers.ContentDisposition = disposition.ToString();
            context.Response.Headers.ContentSecurityPolicy = "sandbox";
            context.Response.ContentLength = value.Length;
            await context.Response.Body.WriteAsync(value, context.RequestAborted);
        }
        catch (ScryValidationException exception)
            when (!context.Response.HasStarted)
        {
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ErrorCodes.Classify(exception));
        }
        // Not once the bytes have begun to go out: a status cannot be set on a started response, and
        // a caller that went away mid-download is what makes the write throw, which is nothing to
        // answer or to report.
        catch (Exception)
            when (!context.Response.HasStarted &&
                  !context.RequestAborted.IsCancellationRequested)
        {
            await WriteError(context, StatusCodes.Status500InternalServerError, "Attachment fetch failed.", ErrorCodes.Failed(drifted));
        }
    }

    // Made once: it is the same for every response this build of the server writes
    static readonly string wireVersion = WireFormat.Version.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// What every response says about this server regardless of what it was asked, written before any
    /// body since headers are fixed once a response has started.
    /// </summary>
    /// <remarks>
    /// The stamp lets a client notice a drifted model while its queries are still succeeding, rather
    /// than only once one breaks — which is why it is on rejections too. The wire version is here for
    /// that reason and one more: a change to the format alone moves no stamp, and a client that cannot
    /// read the body still reads this. The URL limit rides the same path: a client that has heard from
    /// this server once never has to be told its budget out of band, and one that has not yet heard
    /// uses QueryUrl.MaxLength until it does.
    /// </remarks>
    static void Advertise(HttpContext context, ScryProcessor processor, ScryOptions options)
    {
        var headers = context.Response.Headers;
        headers[WireFormat.SchemaStampHeader] = processor.SchemaStamp;
        headers[WireFormat.VersionHeader] = wireVersion;
        headers[WireFormat.UrlLimitHeader] = options.QueryUrlLimit.ToString(CultureInfo.InvariantCulture);

        // The answer to a QUERY may be stored where a POST's may not, so it has to say whose it is, for
        // the reason a GET's does: rows are shaped by who asked. Written here, ahead of anything that
        // decides the answer may not be kept at all and replaces it with no-store.
        if (HttpMethods.IsQuery(context.Request.Method))
        {
            headers.CacheControl = "private, no-cache";
        }
    }

    /// <summary>
    /// Refuses a body that is not declared JSON, before it is read. A JSON API's one cheap defence
    /// against a cross-site form: a form can send <c>text/plain</c> shaped like JSON, but it cannot
    /// send <c>application/json</c>, so requiring it keeps every body here to callers that can set a
    /// header — which is every Scry client, and no browser navigation.
    /// </summary>
    internal static async Task<bool> RequireJson(HttpContext context)
    {
        if (IsJson(context.Request.ContentType))
        {
            return true;
        }

        await RefuseMedia(context, jsonBodyOnly);
        return false;
    }

    const string jsonBodyOnly = "A request body must be sent as application/json.";

    static bool IsJson(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var media) &&
        media.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);

    static Task RefuseMedia(HttpContext context, string message) =>
        WriteError(
            context,
            StatusCodes.Status415UnsupportedMediaType,
            message,
            ScryErrorCode.UnsupportedMedia);

    static Task WriteError(
        HttpContext context,
        int status,
        string message,
        ScryErrorCode code,
        bool requiresBody = false,
        IReadOnlyList<CommandError>? errors = null)
    {
        var response = context.Response;
        response.StatusCode = status;
        response.ContentType = "application/json";

        // A refusal is never the thing to keep: this one exists to be retried in a body, and the
        // header set for the query it refused would otherwise let a cache answer for it.
        response.Headers.CacheControl = "no-store";
        return response.WriteAsJsonAsync(
            new ScryError(message)
            {
                Code = code,
                RequiresBody = requiresBody,
                Errors = errors
            },
            ScryJson.Options,
            context.RequestAborted);
    }
}
