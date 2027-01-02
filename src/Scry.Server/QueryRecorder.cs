/// <summary>
/// Telemetry for one query: an <see cref="Activity"/> spanning validation through shaping, the
/// duration and row-count metrics, and the <see cref="ScryAuditEntry"/> handed to every registered
/// <see cref="IScryAuditor"/>. All of it is pay-for-play — with no trace listener, no metrics
/// listener, and no auditor registered, a query pays two timestamps and a few null checks.
/// </summary>
sealed class QueryRecorder(
    QueryRequest? request,
    AttachmentRequest? attachment,
    IServiceProvider services,
    string source,
    string? member,
    bool streamed,
    bool subscribed,
    SensitiveSchema? sensitive,
    ScryOptions options)
{
    static string? version = typeof(QueryRecorder).Assembly.GetName().Version?.ToString();

    static ActivitySource activitySource = new(ScryInstrumentation.ActivitySourceName, version);

    static Meter meter = new(ScryInstrumentation.MeterName, version);

    // Buckets follow OTel's http.server.request.duration convention: seconds, weighted toward the
    // sub-second range a database-bound request lives in.
    static Histogram<double> queryDuration = meter.CreateHistogram<double>(
        "scry.server.query.duration",
        unit: "s",
        description: "Duration of handling one query: validation, policies, execution, and shaping — for a stream, the whole read.",
        advice: new()
        {
            HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10]
        });

    static Histogram<long> queryRows = meter.CreateHistogram<long>(
        "scry.server.query.rows",
        unit: "{row}",
        description: "Rows returned per successful query.",
        advice: new()
        {
            HistogramBucketBoundaries = [1, 10, 100, 1_000, 10_000, 100_000]
        });

    static UpDownCounter<long> activeSubscriptions = meter.CreateUpDownCounter<long>(
        "scry.server.subscriptions.active",
        unit: "{subscription}",
        description: "Live queries currently held open.");

    // The one place a failure in the background is visible: neither a probe, a backplane nor the
    // pruning of finished commands has a request to fail. The first two are left to fail quietly
    // because what they feed is covered by a poll, and a prune that failed is tried again later.
    static Counter<long> signalFailures = meter.CreateCounter<long>(
        "scry.server.subscription.signal.failures",
        unit: "{failure}",
        description: "Change probes, backplane operations and command prunes that failed, by signal. A live query waits for its poll instead.");

    // Finer at the low end than a query's: an accept is one append, and the question it answers is
    // what recording added to a response that was otherwise ready to go.
    static Histogram<double> disclosureDuration = meter.CreateHistogram<double>(
        "scry.server.disclosure.duration",
        unit: "s",
        description: "Duration of one disclosure audit accept: how long an answer waited for the sink to hold the record of it.",
        advice: new()
        {
            HistogramBucketBoundaries = [0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5]
        });

    /// <summary>
    /// One batch handed to the disclosure sink: how long the sink took, and whether it accepted. A
    /// refusal is an answer that was not sent.
    /// </summary>
    public static void DisclosureAccepted(TimeSpan elapsed, Exception? failure)
    {
        if (failure is null)
        {
            disclosureDuration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>("scry.outcome", "accepted"));
            return;
        }

        disclosureDuration.Record(
            elapsed.TotalSeconds,
            new TagList
            {
                { "scry.outcome", "refused" },
                { "error.type", failure.GetType().FullName }
            });
    }

    // What a disclosure journal has accepted that the store behind it has not: the backlog. Rising
    // without falling is a store that is not keeping up, or cannot be reached.
    static UpDownCounter<long> journalBytes = meter.CreateUpDownCounter<long>(
        "scry.server.disclosure.journal.bytes",
        unit: "By",
        description: "Bytes a disclosure journal holds that the store behind it has not yet accepted.");

    static Counter<long> journalRefusals = meter.CreateCounter<long>(
        "scry.server.disclosure.journal.refusals",
        unit: "{refusal}",
        description: "Times the store behind a disclosure journal refused a record. The journal keeps it and asks again.");

    public static void JournalBytes(long change)
    {
        if (change != 0)
        {
            journalBytes.Add(change);
        }
    }

    public static void JournalRefused(Exception exception) =>
        journalRefusals.Add(1, new KeyValuePair<string, object?>("error.type", exception.GetType().FullName));

    public static void SubscriptionOpened() =>
        activeSubscriptions.Add(1);

    public static void SubscriptionClosed() =>
        activeSubscriptions.Add(-1);

    public static void SignalFailed(string signal, Exception exception) =>
        signalFailures.Add(
            1,
            new TagList
            {
                { "scry.signal", signal },
                { "error.type", exception.GetType().FullName }
            });

    long started = Stopwatch.GetTimestamp();
    Activity? activity = StartActivity(source, member, request, attachment);
    bool completed;

    /// <summary>
    /// The disclosure audit's event for this answer, set once the sink has accepted any of it and
    /// before the query is completed, so the audit entry can name it. Left null where nothing was
    /// accepted, which is every answer that was never sent.
    /// </summary>
    public Guid? Disclosure { get; set; }

    ScryUnlistedOutcome? unlisted;
    string? unlistedReason;

    /// <summary>
    /// Says that the query is not on the host's list of trusted queries, and why, for the metric, the
    /// trace and the audit entry to say too. Not called for a query that is on it.
    /// </summary>
    public void Unlisted(ScryUnlistedOutcome outcome, string reason) =>
        (unlisted, unlistedReason) = (outcome, reason);

    /// <summary>
    /// Starts the clock and, when something is listening, the activity. The source tag is the root
    /// name only when the schema knows it, so an arbitrary client string never becomes a tag value.
    /// </summary>
    public static QueryRecorder Start(
        Schema schema,
        ScryOptions options,
        QueryRequest request,
        IServiceProvider services,
        bool streamed = false,
        bool subscribed = false) =>
        new(request, attachment: null, services, Source(schema, request.Root), member: null, streamed, subscribed, schema.Sensitive, options);

    /// <summary>
    /// The same, for a fetch of one attachment. Recorded through the same path as a query — the
    /// endpoint reaches the database and answers about a row, so leaving it out of the audit trail
    /// would hide exactly the requests worth watching.
    /// </summary>
    public static QueryRecorder StartAttachment(
        Schema schema,
        ScryOptions options,
        AttachmentRequest request,
        IServiceProvider services) =>
        new(request: null, request, services, Source(schema, request.Root), Member(schema, request), streamed: false, subscribed: false, sensitive: null, options);

    static string Source(Schema schema, string root)
    {
        if (schema.TryGetSource(root, out _))
        {
            return root;
        }

        return "(unknown)";
    }

    // The member is a tag value only when the schema knows it as an attachment of that source, for
    // the reason the source is: a tag is indexed by the backend it reaches, and an arbitrary client
    // string is not something to index.
    static string Member(Schema schema, AttachmentRequest request)
    {
        if (schema.TryGetSource(request.Root, out var source) &&
            schema.TryGetType(source.ClrType, out var meta) &&
            meta.TryGetMember(request.Member, out var member) &&
            member.Kind == MemberKind.Attachment)
        {
            return member.Name;
        }

        return "(unknown)";
    }

    static Activity? StartActivity(string source, string? member, QueryRequest? request, AttachmentRequest? attachment)
    {
        var activity = activitySource.StartActivity(attachment is null ? $"scry.query {source}" : $"scry.attachment {source}");
        activity?.SetTag("scry.source", source);
        if (request is not null)
        {
            activity?.SetTag("scry.operators", request.Pipeline.Count);
        }

        if (member is not null)
        {
            activity?.SetTag("scry.member", member);
        }

        return activity;
    }

    public void Succeeded(QueryResponse response) =>
        Complete(ScryQueryOutcome.Success, response.Kind, RowCount(response), error: null, staleClient: false);

    /// <summary>A streamed result, complete only once every row has been read.</summary>
    public void Succeeded(int rows) =>
        Complete(ScryQueryOutcome.Success, ResultKind.List, rows, error: null, staleClient: false);

    /// <summary>
    /// A buffered result written straight to the transport — kind and count arrive explicitly rather
    /// than being read off a payload, and a scalar reports no count at all, as reading one off a
    /// payload also would not.
    /// </summary>
    public void Succeeded(ResultKind kind, int? rows) =>
        Complete(ScryQueryOutcome.Success, kind, rows, error: null, staleClient: false);

    public void Rejected(ScryValidationException exception) =>
        Complete(ScryQueryOutcome.Rejected, kind: null, rows: null, exception.Message, exception.StaleClient, exception);

    /// <summary>
    /// A query a row policy denied, where that policy fails the request rather than hiding the row.
    /// The message is the fixed one the client saw: it names nothing, and there is nothing more to
    /// record — which policy answered is the deployment's own configuration.
    /// </summary>
    public void Denied(ScryPermissionException exception) =>
        Complete(ScryQueryOutcome.Denied, kind: null, rows: null, exception.Message, staleClient: false, exception);

    public void Failed(Exception exception)
    {
        // A policy the request's services did not supply is constructed reflectively, and a
        // constructor that fails arrives wrapped, in a message that says nothing. The telemetry exists
        // to name the root cause. A policy's own failure arrives as it was thrown.
        while (exception is TargetInvocationException { InnerException: { } inner })
        {
            exception = inner;
        }

        Complete(ScryQueryOutcome.Failed, kind: null, rows: null, exception.Message, staleClient: false, exception);
    }

    /// <summary>
    /// A streamed read that ended after <paramref name="rows"/> rows without reaching the end —
    /// canceled, or abandoned by its consumer. Also called on every stream's disposal as a backstop,
    /// which the first completion having won turns into a no-op.
    /// </summary>
    public void Canceled(int rows) =>
        Complete(ScryQueryOutcome.Canceled, kind: null, rows, "The stream ended before every row was read.", staleClient: false);

    /// <summary>
    /// A buffered read abandoned before it finished, which is a client that disconnected while its
    /// rows were being read. Counted apart from a failure because it is not one — the query was fine
    /// and nobody is left to answer.
    /// </summary>
    public void Canceled() =>
        Complete(ScryQueryOutcome.Canceled, kind: null, rows: null, "The request was abandoned before the response was written.", staleClient: false);

    void Complete(ScryQueryOutcome outcome, ResultKind? kind, int? rows, string? error, bool staleClient, Exception? exception = null)
    {
        if (completed)
        {
            return;
        }

        completed = true;
        var elapsed = Stopwatch.GetElapsedTime(started);
        var kindTag = KindTag(kind);

        var tags = new TagList
        {
            { "scry.source", source },
            { "scry.outcome", OutcomeTag(outcome) }
        };
        if (kindTag is not null)
        {
            tags.Add("scry.result_kind", kindTag);
        }

        if (exception is not null)
        {
            tags.Add("error.type", exception.GetType().FullName);
        }

        // Only where true, so a query asked once is tagged exactly as it always was. A live query's
        // runs are driven by other people's writes rather than by its caller, which is the reason to
        // be able to tell them apart on a dashboard.
        if (subscribed)
        {
            tags.Add("scry.subscription", true);
            activity?.SetTag("scry.subscription", true);
        }

        // Only where a query was not on the list, for the same reason: every other one is tagged as it
        // is on a host that keeps no list.
        if (unlisted is { } listing)
        {
            var listingTag = UnlistedTag(listing);
            tags.Add("scry.unlisted", listingTag);
            activity?.SetTag("scry.unlisted", listingTag);
        }

        queryDuration.Record(elapsed.TotalSeconds, tags);

        if (outcome == ScryQueryOutcome.Success &&
            rows is { } returned &&
            kindTag is not null)
        {
            queryRows.Record(
                returned,
                new TagList
                {
                    { "scry.source", source },
                    { "scry.result_kind", kindTag }
                });
        }

        if (activity is not null)
        {
            if (kindTag is not null)
            {
                activity.SetTag("scry.result_kind", kindTag);
            }

            if (rows is { } count)
            {
                activity.SetTag("scry.rows", count);
            }

            if (staleClient)
            {
                activity.SetTag("scry.stale_client", true);
            }

            if (outcome != ScryQueryOutcome.Success)
            {
                activity.SetStatus(ActivityStatusCode.Error, error);
                if (exception is not null)
                {
                    activity.SetTag("error.type", exception.GetType().FullName);
                }
            }

            activity.Dispose();
        }

        Audit(outcome, kind, rows, error, staleClient, elapsed);
    }

    // Auditors run last, so one that throws cannot lose the measurements — and it is allowed to
    // throw: failing the request beats an audit trail that silently drops entries.
    void Audit(ScryQueryOutcome outcome, ResultKind? kind, int? rows, string? error, bool staleClient, TimeSpan elapsed)
    {
        // Resolved per query rather than at startup so an auditor can be scoped — reading the
        // current user off the request scope the HTTP endpoint passes in.
        if (services.GetService<IEnumerable<IScryAuditor>>() is not { } auditors)
        {
            return;
        }

        ScryAuditEntry? entry = null;
        foreach (var auditor in auditors)
        {
            entry ??= new(request, outcome, elapsed)
            {
                Attachment = attachment,
                Kind = kind,
                Streamed = streamed,
                Subscribed = subscribed,
                Rows = rows,
                Error = error,
                StaleClient = staleClient,
                // Walked here rather than where the transport rule was applied, so the flag is what
                // the request carries whichever path recorded it — and only once an auditor exists
                // to read it.
                Sensitive = request is not null &&
                            sensitive is not null &&
                            SensitiveWalk.Inspect(request, sensitive.IsSensitive).InConstant,
                ApproachedLimits = Approached(outcome, kind, rows),
                Disclosure = Disclosure,
                Unlisted = unlisted,
                UnlistedReason = unlistedReason
            };
            auditor.Record(entry);
        }
    }

    // Walked here for the reason the sensitive flag is: only once an auditor exists to read it. A
    // rejected query is left alone — it broke a limit rather than approached one, and measuring it
    // would mean walking a request the gate has already refused.
    IReadOnlyList<ApproachedLimit>? Approached(ScryQueryOutcome outcome, ResultKind? kind, int? rows)
    {
        if (request is null ||
            outcome == ScryQueryOutcome.Rejected)
        {
            return null;
        }

        // A stream is list-shaped and has a limit of its own.
        var listed = kind == ResultKind.List && !streamed ? rows : null;
        return LimitWatch.Measure(request, listed, options);
    }

    // A stream folds its kind into the one tag value: it is list-shaped, but a row count means
    // something different when the rows were never buffered, so dashboards get to tell them apart.
    string? KindTag(ResultKind? kind)
    {
        // An attachment has no ResultKind — it answers with bytes, not a shaped result — so it names
        // itself, which is what lets a dashboard separate fetches from queries.
        if (attachment is not null)
        {
            return "attachment";
        }

        if (streamed)
        {
            return "stream";
        }

        return kind switch
        {
            ResultKind.List => "list",
            ResultKind.Scalar => "scalar",
            ResultKind.Single => "single",
            ResultKind.Page => "page",
            _ => null
        };
    }

    static string UnlistedTag(ScryUnlistedOutcome outcome) =>
        outcome switch
        {
            ScryUnlistedOutcome.Refused => "refused",
            _ => "reported"
        };

    internal static string OutcomeTag(ScryQueryOutcome outcome) =>
        outcome switch
        {
            ScryQueryOutcome.Success => "success",
            ScryQueryOutcome.Rejected => "rejected",
            ScryQueryOutcome.Failed => "failed",
            ScryQueryOutcome.Denied => "denied",
            _ => "canceled"
        };

    /// <summary>
    /// The span covering a whole batch. Each entry starts its own activity inside it, so a batch reads
    /// as one parent with its queries nested rather than as unrelated siblings. Entries carry the
    /// metrics and audit entries; the batch adds only the grouping and its size.
    /// </summary>
    public static Activity? StartBatch(int size)
    {
        var activity = activitySource.StartActivity("scry.batch");
        activity?.SetTag("scry.batch.size", size);
        return activity;
    }

    /// <summary>
    /// A batch refused at its envelope, before any entry ran: the duration metric under a source of
    /// its own, the batch span marked as an entry's would have been, and one audit entry carrying the
    /// batch. Static because there is no query to record over — and recorded at all because a client
    /// hammering the endpoint with oversized batches is exactly what the trail exists to show.
    /// </summary>
    public static void RejectedBatch(
        QueryBatchRequest batch,
        ScryValidationException exception,
        IServiceProvider services,
        Activity? activity,
        TimeSpan elapsed)
    {
        var type = exception.GetType().FullName;
        queryDuration.Record(
            elapsed.TotalSeconds,
            new TagList
            {
                { "scry.source", "(batch)" },
                { "scry.outcome", OutcomeTag(ScryQueryOutcome.Rejected) },
                { "error.type", type }
            });

        if (activity is not null)
        {
            activity.SetStatus(ActivityStatusCode.Error, exception.Message);
            activity.SetTag("error.type", type);
        }

        if (services.GetService<IEnumerable<IScryAuditor>>() is not { } auditors)
        {
            return;
        }

        ScryAuditEntry? entry = null;
        foreach (var auditor in auditors)
        {
            entry ??= new(Request: null, ScryQueryOutcome.Rejected, elapsed)
            {
                Batch = batch,
                Error = exception.Message
            };
            auditor.Record(entry);
        }
    }

    /// <summary>
    /// A deserialization failure at the transport, before a request object exists to run a recorder
    /// over. Metric only: there is no request to audit and nothing worth a span of its own — but a
    /// client sending unparseable payloads is exactly what the outcome tag exists to make visible.
    /// </summary>
    public static void Malformed(TimeSpan elapsed) =>
        queryDuration.Record(
            elapsed.TotalSeconds,
            new TagList
            {
                { "scry.source", "(malformed)" },
                { "scry.outcome", "malformed" }
            });

    // The payload is already shaped, so the count is read off it rather than threaded through the
    // executor: an array's length for a list, the page envelope's items, presence for a single row.
    static int? RowCount(QueryResponse response) =>
        response.Kind switch
        {
            ResultKind.List => response.Payload.GetArrayLength(),
            ResultKind.Page => response.Payload.GetProperty("items").GetArrayLength(),
            ResultKind.Single => response.Payload.ValueKind == JsonValueKind.Null ? 0 : 1,
            _ => null
        };
}
