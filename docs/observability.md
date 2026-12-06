# Observability

The server reports the requests it received, and what it did with them, through three independent channels: traces, metrics, and an audit hook. All three are emitted from `ScryProcessor`, the single choke point every transport goes through. Each channel is off until something subscribes. With no trace listener, no metrics listener and no registered auditor, a query costs two timestamps and a few null checks. Nothing is emitted on the client.


## Wiring OpenTelemetry

The names are constants on `ScryInstrumentation`. This is how the [sample server](sample.md) registers them:

<!-- snippet: openTelemetry -->
<a id='snippet-openTelemetry'></a>
```cs
services.AddOpenTelemetry()
    .WithTracing(_ => _.AddSource(ScryInstrumentation.ActivitySourceName))
    .WithMetrics(_ => _.AddMeter(ScryInstrumentation.MeterName));
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L129-L133' title='Snippet source file'>snippet source</a> | <a href='#snippet-openTelemetry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Nothing in Scry depends on OpenTelemetry. The traces come from a plain `ActivitySource` and the metrics from a plain `Meter`, so any collector based on `ActivityListener`/`MeterListener` works the same way.


## Traces

Each query gets one activity, named `scry.query {source}`. It spans validation through shaping, and for a streamed query, the whole read. Its parent is whatever activity is current, so on the HTTP endpoint it nests under ASP.NET Core's request span. An [attachment](attachments.md) fetch gets an activity named `scry.attachment {source}` instead.

| Tag | Value |
| --- | --- |
| `scry.source` | The root source name, or `(unknown)` when the root is not in the schema, so that an arbitrary client string never becomes a tag value. |
| `scry.member` | The attachment member, on an attachment fetch. |
| `scry.operators` | The pipeline length. |
| `scry.result_kind` | `list`, `scalar`, `single`, `page`, `stream`, or `attachment`; absent when the query never produced a result. |
| `scry.rows` | Rows delivered, when the result is rows. |
| `scry.stale_client` | `true` when a rejection was attributed to a stale client ([schema versioning](schema-versioning.md)). |
| `scry.subscription` | `true` on a run made for a [live query](live-queries.md); absent otherwise. |
| `error.type` | The exception type, on any non-success. |

A rejection or failure also sets the activity's status to error, with the same message as the outcome.

A [batch](batching.md) adds one `scry.batch` span, tagged `scry.batch.size`, with its entries' activities nested under it. So batched queries appear as one unit of work rather than as unrelated siblings. The entries record the metrics and audit entries; the batch itself records neither.


## Metrics

| Instrument | Type | Unit | Tags |
| --- | --- | --- | --- |
| `scry.server.query.duration` | histogram | `s` | `scry.source`, `scry.outcome`, `scry.result_kind` (success only), `error.type` (failures only) |
| `scry.server.query.rows` | histogram | `{row}` | `scry.source`, `scry.result_kind` |

Every query records a duration, whatever its outcome, so query counts come from the duration histogram's count. The rows histogram records only successful queries. `scry.outcome` is one of:

| Value | Meaning |
| --- | --- |
| `success` | Validated, executed, every row delivered. |
| `rejected` | Refused by validation. Also a stream truncated by `MaxStreamRows`, or a response that reached `MaxResponseBytes`. |
| `failed` | Validation passed; execution threw. |
| `canceled` | A streamed read that ended before the last row: canceled, or its consumer stopped reading. |
| `denied` | A [row policy denied a row](policies.md#what-a-denied-row-produces) the query read, and the policy reports denials rather than hiding them. |
| `malformed` | The HTTP body failed to deserialize; the request never reached the processor. |

`denied` is counted separately from `rejected` because nothing about the query was wrong: it requested rows this caller is not allowed to have. It is also the mode that reveals those rows exist, so its rate is worth watching. A caller driving it up is mapping what it cannot see.

The signal worth alerting on is a `rejected` rate that deployments do not explain. A generated client cannot produce an invalid request, so each rejection comes either from a stale client or from a request written by hand. Stale clients are benign: they are marked by `scry.stale_client` and a `staleClient` audit entry, and are expected to spike right after a model change ships. A request written by hand is probing. `malformed` is the same signal one layer earlier.

A batch rejected as a whole (more entries than `MaxBatchSize`, or a wire version the server does not support) runs no entries. So it records one `rejected` duration of its own under the source `(batch)`, and its `scry.batch` span is marked the way an entry's would have been.


### Live queries

A [live query](live-queries.md) is recorded once per run, not once per connection. Each run is a query, with its own activity, duration, row count and [audit entry](#the-audit-hook). A run that found nothing new to send is recorded like any other. These runs carry `scry.subscription` = `true` on the duration histogram and the activity, which separates the load that callers requested from the load caused by other callers' writes. A run after the first has no request of its own to nest under, so its activity's parent is the long-lived activity that opened the connection.

Live queries add two instruments of their own:

| Instrument | Type | Unit | Tags |
| --- | --- | --- | --- |
| `scry.server.subscriptions.active` | up-down counter | `{subscription}` | |
| `scry.server.subscription.signal.failures` | counter | `{failure}` | `scry.signal` (`probe` or `backplane`), `error.type` |

Compare the first with `MaxSubscriptions`. The second is the only place a background failure shows up. Neither a [change probe](live-queries.md#what-tells-a-live-query-to-run-again) nor a [backplane](live-queries.md#more-than-one-server) has a request that could fail, and both fail quietly because the poll covers anything they missed. A rate above zero means live-query updates are arriving late, by up to `SubscriptionPollInterval`.


### Commands

Each [command](commands.md) gets its own activity, `scry.command {name}`. It is tagged with `scry.command`, the command's name, and with `scry.outcome`, how it was answered. For an accepted command the outcome is `completed`, `failed` or `pending`. For a refused command it is `rejected`, `denied`, `not_found`, `refused`, `read_only`, `limited`, `canceled` or `failed`. Commands add four instruments of their own:

| Instrument | Type | Unit | Tags |
| --- | --- | --- | --- |
| `scry.server.command.duration` | histogram | `s` | `scry.command`, `scry.outcome` — from arrival to the first response, refusals included |
| `scry.server.command.handling.duration` | histogram | `s` | `scry.command`, `scry.outcome` — from acceptance to the outcome, however the command was carried |
| `scry.server.commands.pending` | up-down counter | `{command}` | |
| `scry.server.command.audit.failures` | counter | `{failure}` | `scry.command`, `error.type` — an auditor threw while recording the end of a command that was answered pending |

Compare the pending count with `MaxPendingCommands`. A command answered pending is audited again when it finishes, when nobody is waiting on it. An auditor that throws at that point cannot fail the command, so the failure is counted instead. A gap between the two durations is time a command spent after its first response: queued on a bus, or in a slow handler.


### The disclosure audit

When the [disclosure audit](disclosure-audit.md) is on, every response waits until its record is accepted, and that wait is measured:

| Instrument | Type | Unit | Tags |
| --- | --- | --- | --- |
| `scry.server.disclosure.duration` | histogram | `s` | `scry.outcome` (`accepted` or `refused`), `error.type` (refusals only) |
| `scry.server.disclosure.journal.bytes` | up-down counter | `By` | |
| `scry.server.disclosure.journal.refusals` | counter | `{refusal}` | `error.type` |

The first measures what the audit adds to each response. Its `refused` count is responses that were never sent, which makes it an alert rather than a statistic. The other two belong to a [journal](disclosure-audit.md#a-local-journal): the bytes waiting in it that the store behind it has not yet accepted, and how often that store has refused. A backlog that keeps rising without falling means the store cannot be reached. The backlog stops at the journal's byte budget, and beyond that, responses fail.


## The audit hook

For a per-query record with the full request, a level of detail that metrics deliberately leave out, register an `IScryAuditor`:

<!-- snippet: auditorInterface -->
<a id='snippet-auditorInterface'></a>
```cs
public interface IScryAuditor
{
    /// <summary>Called once per query, after it completes. See <see cref="ScryAuditEntry"/>.</summary>
    void Record(ScryAuditEntry entry);
}
```
<sup><a href='/src/Scry.Server/IScryAuditor.cs#L14-L20' title='Snippet source file'>snippet source</a> | <a href='#snippet-auditorInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Register the app's own implementation, here called `QueryAuditor`, in the container:

```cs
services.AddScoped<IScryAuditor, QueryAuditor>();
```

Every registered auditor is called once per query with a `ScryAuditEntry`:

<!-- snippet: auditEntry -->
<a id='snippet-auditEntry'></a>
```cs
public sealed record ScryAuditEntry(
    QueryRequest? Request,
    ScryQueryOutcome Outcome,
    TimeSpan Duration)
{
    /// <summary>
    /// The attachment fetched, when the entry describes one rather than a query: which member of which
    /// source, and the row key it was asked for. Null for a query.
    /// </summary>
    /// <remarks>
    /// Worth watching on its own. An attachment is reached by row key through an endpoint of its own,
    /// so a run of rejected or not-found fetches is what key-guessing looks like.
    /// </remarks>
    public AttachmentRequest? Attachment { get; init; }

    /// <summary>
    /// The batch refused whole, when the entry describes a rejection at the envelope — more entries
    /// than the server allows, or a wire version it does not speak — rather than a query. Null
    /// otherwise.
    /// </summary>
    /// <remarks>
    /// One entry for the whole batch, where a batch that ran is audited per entry: what was refused
    /// is the envelope, and a client sending oversized batches is what this makes visible.
    /// </remarks>
    public QueryBatchRequest? Batch { get; init; }

    /// <summary>
    /// The command sent, when the entry describes one rather than a query: its name, id and payload as
    /// the client sent them. Null for a query.
    /// </summary>
    /// <remarks>
    /// A command answered pending is recorded twice: once when it is answered, with
    /// <see cref="CommandStatus"/> <see cref="Scry.CommandStatus.Pending"/>, and once when it finishes —
    /// from a service scope of its own, since the request that sent it is long gone.
    /// </remarks>
    public CommandRequest? Command { get; init; }

    /// <summary>
    /// Where the command stood when this entry was written: pending, completed, or failed. Null for a
    /// command refused before it was accepted, and for a query.
    /// </summary>
    public CommandStatus? CommandStatus { get; init; }

    /// <summary>The result shape, when the query succeeded; null when it never produced one.</summary>
    public ResultKind? Kind { get; init; }

    /// <summary>Whether the rows were streamed rather than materialized into a response.</summary>
    public bool Streamed { get; init; }

    /// <summary>
    /// Whether this was one run of a live query rather than a query asked once. A live query is
    /// recorded every time it runs, first run included — each is a query against the database, with
    /// the policies applied again — so one subscription is as many entries as it had runs, whether or
    /// not the answer had changed and was sent.
    /// </summary>
    /// <remarks>
    /// What asked for the first run was the caller. What asked for each one after it was somebody
    /// else's write, a poll, or a probe — which is the difference worth having when reading the trail.
    /// </remarks>
    public bool Subscribed { get; init; }

    /// <summary>
    /// Rows delivered: a list or page's count, 0 or 1 for a single row, the rows read for a stream —
    /// including one that ended early. Null where rows are not the result (a scalar) or the query
    /// never ran.
    /// </summary>
    public int? Rows { get; init; }

    /// <summary>The rejection or failure message; null on success.</summary>
    public string? Error { get; init; }

    /// <summary>
    /// The limits this query came within <see cref="ScryOptions.LimitWatchFraction" /> of without
    /// exceeding. Null unless that option is set, and null for a rejected query, which broke a limit
    /// rather than approached one.
    /// </summary>
    /// <remarks>
    /// What a limit that only rejects cannot report: how close the traffic it accepts runs to it.
    /// Worth watching before tightening one.
    /// </remarks>
    public IReadOnlyList<ApproachedLimit>? ApproachedLimits { get; init; }

    /// <summary>
    /// True when a rejection was attributed to a stale client (a schema stamp differing from the
    /// server's) rather than an invalid query — the benign explanation. A rejection without it is
    /// the one worth watching.
    /// </summary>
    public bool StaleClient { get; init; }

    /// <summary>
    /// Whether <see cref="Request"/> compares a constant against a member the model marks
    /// <c>[Sensitive]</c>. The constant is in the request as sent: the trail is the host's own, and
    /// reading the query is its point, so nothing is redacted here. An auditor that forwards entries
    /// somewhere such a value must not go — a third-party sink, a store kept longer than the rows —
    /// has this to redact or drop on.
    /// </summary>
    public bool Sensitive { get; init; }

    /// <summary>
    /// The disclosure audit's event for this answer: what the record of everything sent is kept
    /// under. Null where the disclosure audit is off, and where nothing was sent — a query that was
    /// refused or failed, or one run of a live query whose answer had not changed.
    /// </summary>
    public Guid? Disclosure { get; init; }
}
```
<sup><a href='/src/Scry.Server/ScryAuditEntry.cs#L19-L125' title='Snippet source file'>snippet source</a> | <a href='#snippet-auditEntry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Semantics:

- **Resolution is per query, from the calling scope.** On the HTTP endpoint that is the request's scope, so a scoped auditor can read the current user. Any number of auditors can be registered. With none, nothing is recorded.
- **Auditors fail closed.** An auditor that throws fails the request, because an audit trail that silently drops entries is worse than a failed query. An implementation that must not block should hand the entry to a queue and return.
- **`Error` is the real message.** For a `Failed` outcome the client saw a generic 500, but the entry contains the underlying exception's message. The audit trail is where execution failures can be read. Two things follow. First, the text comes from the provider (SQL Server, for example), so an auditor that forwards entries somewhere that must not see table names should treat it as it treats `Request`. Second, a client can produce a `Failed` entry at will. A division by a constant of its choosing, or a conversion of text that is not a number, fails at execution rather than validation. So the client can drive the failure count, as it can the rejection count, and an alert on it needs a threshold rather than firing on any single failure.
- **Streams are recorded at completion**, with the rows actually delivered, including a `Canceled` entry when the read stopped partway.
- **A batch is audited per entry, not per request.** The trail records each query that was requested, and a [batch](batching.md) requests more than one, so there is no entry for the batch itself. The one exception is a batch rejected at its envelope, which ran no entries. It is recorded once, as a `Rejected` entry with `Batch` set, since nothing else would show a client sending oversized batches.
- **Malformed bodies are not audited.** A payload that fails deserialization never becomes a request object, so it appears in metrics only.
- **A command is audited with `Command` set** (the `CommandRequest` as sent) and `CommandStatus`, and no `Request`. A command answered at once has one entry. A command answered as pending has a second entry when it finishes, written from a scope of its own, since the request that sent it is long gone. A refusal is one entry with no `CommandStatus`. Where the client was shown a fixed message, `Error` contains the real failure.
- **`Disclosure` ties an entry to the [disclosure audit](disclosure-audit.md)'s record of the same answer.** It is that event's id when the audit is on and something was sent, and null otherwise. For a run of a live query, it also shows whether the run's result was sent: it is null for a run whose answer had not changed.
- **`Request` is unredacted.** A constant compared against a [`[Sensitive]`](annotations.md#sensitive) member appears in it as sent, because the trail belongs to the host and its purpose is to show the query. The entry flags this with `Sensitive`, for an auditor that forwards entries somewhere such a value must not go.


## Watching the limits

A [limit](security.md#6-resource-limits) that only rejects reveals nothing about the traffic it accepts. It leaves no trace of the queries that stayed inside it, so tightening a limit is a guess. Tighten it too far and legitimate clients start failing, and the first sign of that is a complaint.

`LimitWatchFraction` removes the guesswork. Set it to the fraction of a limit that a query must reach to be reported. Every query that reaches it is then reported in `ApproachedLimits`, and still runs as normal:

```cs
builder.Services.AddScry<SampleContext>(_ => _.LimitWatchFraction = 0.8);
```

Each entry then includes the limit's name, how much of it the query used, and the limit it was measured against. A week of entries shows where the limit should be set:

```
MaxExpressionNodes: 3310 of 4096
MaxPipelineLength: 27 of 32
```

What it covers and what it does not:

- **Seven of the nine limits**: `MaxPipelineLength`, `MaxExpressionNodes`, `MaxCorrelatedSubqueries`, `MaxPageSize`, `MaxNavigationDepth`, `MaxProjectionMembers` and `MaxInValues`.
- **Not `MaxBatchSize`.** A batch that stays within it is audited per entry rather than as a batch, so there is no batch entry to report it on.
- **Not `MaxExpressionDepth`.** The validator compares how many times it recursed, not how deeply the request nests, and only some of its transitions recurse. The only way to mirror that number would be to repeat the shape of that walk. A mirror that drifted would report a comfortable depth while the gate was at its limit, which is worse than reporting nothing.
- **Each reported count mirrors a rule the validator applies**, and `LimitWatchTests` pins both to the same number: a request at the limit is reported, and the same request one past it is refused.
- **Nothing is rejected.** Enforcement is unchanged; this only makes the approach visible.
- **A rejected query is never measured.** It broke a limit rather than approaching one, and measuring it would mean walking a request the gate has already refused.
- **It costs one extra walk of the request**, paid only when the option is set and an auditor is registered to read the result. If the option is unset, or no auditor is registered, it costs nothing.


## Hosting without HTTP

All three channels are in `ScryProcessor`, so a [non-HTTP host](server.md#hosting-without-the-http-endpoint) gets them unchanged. The auditors are resolved from whatever `IServiceProvider` the call passes, and the activity's parent is whatever activity the transport has current. The only HTTP-specific piece is the `malformed` outcome, which the endpoint records for bodies the processor never sees.
