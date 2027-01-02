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
<sup><a href='/samples/Sample.WebServer/Program.cs#L158-L162' title='Snippet source file'>snippet source</a> | <a href='#snippet-openTelemetry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Nothing in Scry depends on OpenTelemetry. The traces come from a plain `ActivitySource` and the metrics from a plain `Meter`, so any collector based on `ActivityListener`/`MeterListener` works the same way.


## Traces

Each query gets one activity, named `scry.query {source}`. It spans validation through shaping, and for a streamed query, the whole read. Its parent is whatever activity is current, so on the HTTP endpoint it nests under ASP.NET Core's request span. An [attachment](attachments.md) fetch gets an activity named `scry.attachment {source}` instead.

| Tag | Value |
| --- | --- |
| `scry.source` | The root source name, or `(unknown)` when the root is not in the schema, so that an arbitrary client string never becomes a tag value. |
| `scry.member` | The attachment member, on an attachment fetch, or `(unknown)` when the source has no attachment of that name, for the same reason. |
| `scry.operators` | The pipeline length. |
| `scry.result_kind` | `list`, `scalar`, `single`, `page`, `stream`, or `attachment`. `stream` and `attachment` are set whatever the outcome; the others only when the query produced a result. |
| `scry.rows` | Rows delivered, when the result is rows. |
| `scry.stale_client` | `true` when a rejection was attributed to a stale client ([schema versioning](schema-versioning.md)). |
| `scry.subscription` | `true` on a run made for a [live query](live-queries.md); absent otherwise. |
| `scry.unlisted` | `refused` or `reported`, on a query that is not on the host's list of [trusted queries](trusted-queries.md); absent otherwise. |
| `error.type` | The exception type, on a rejected, denied or failed query. A canceled one has no exception, so no `error.type`. |

Every outcome but `success` also sets the activity's status to error, with the message the audit entry's `Error` holds.

A [batch](batching.md) adds one `scry.batch` span, tagged `scry.batch.size`, with its entries' activities nested under it. So batched queries appear as one unit of work rather than as unrelated siblings. The entries record the metrics and audit entries; the batch itself records neither.


## Metrics

| Instrument | Type | Unit | Tags |
| --- | --- | --- | --- |
| `scry.server.query.duration` | histogram | `s` | `scry.source`, `scry.outcome`, `scry.result_kind` (as on the activity), `scry.subscription` (live-query runs only), `scry.unlisted` (queries not on a list of [trusted queries](trusted-queries.md) only), `error.type` (rejected, denied and failed) |
| `scry.server.query.rows` | histogram | `{row}` | `scry.source`, `scry.result_kind` |

Every query records a duration, whatever its outcome, so query counts come from the duration histogram's count. That count also includes attachment fetches (`scry.result_kind` `attachment`), batches refused whole and bodies that did not deserialize, each told apart by a tag below. The rows histogram records only successful queries. Its bucket boundaries are 1, 10, 100, 1,000, 10,000 and 100,000 rows, so a query that returned no rows shares the first bucket with one that returned one; [Attachments](attachments.md#observability) shows how withheld fetches are counted all the same. `scry.source` is the root source name as on the activity, `(batch)` for a batch refused whole, and `(malformed)` for a body that did not deserialize. `scry.outcome` is one of:

| Value | Meaning |
| --- | --- |
| `success` | Validated, executed, every row delivered. An attachment fetch that was refused, or found no row, is a success with no rows. |
| `rejected` | Refused by validation. Also a stream truncated by `MaxStreamRows`, a list past `MaxListRows`, or a response that reached `MaxResponseBytes`. |
| `failed` | Validation passed; execution threw. |
| `canceled` | A read that ended before it finished: a stream canceled or abandoned by its consumer, or a query or attachment fetch whose caller went away. |
| `denied` | A [row policy denied a row](policies.md#what-a-denied-row-produces) the query read, and the policy reports denials rather than hiding them; or a [query-filter policy](query-filters.md) refused to lift the filters. |
| `malformed` | The request failed to deserialize, over HTTP, a SignalR hub or MCP; it never reached the processor. |

`denied` is counted separately from `rejected` because nothing about the query was wrong: it requested rows this caller is not allowed to have. It is also the mode that reveals those rows exist, so its rate is worth watching. A caller driving it up is mapping what it cannot see.

The signal worth alerting on is a `rejected` rate that deployments do not explain. A generated client cannot produce an invalid request, so each rejection comes either from a stale client or from a request written by hand. Stale clients are benign: they are marked by `scry.stale_client` and a `staleClient` audit entry, and are expected to spike right after a model change ships. A request written by hand is probing. `malformed` is the same signal one layer earlier. Where the server keeps a list of [trusted queries](trusted-queries.md), `scry.unlisted` is the sharper one: `refused` on a current client is a screen the list lacks, or somebody asking what no client does.

A batch rejected as a whole (more entries than `MaxBatchSize`, or a wire version the server does not support) runs no entries. So it records one `rejected` duration of its own under the source `(batch)`, and its `scry.batch` span is marked the way an entry's would have been.


### Live queries

A [live query](live-queries.md) is recorded once per run, not once per connection. Each run is a query, with its own activity, duration, row count and [audit entry](#the-audit-hook). A run that found nothing new to send is recorded like any other. These runs carry `scry.subscription` = `true` on the duration histogram and the activity, which separates the load that callers requested from the load caused by other callers' writes. A run after the first has no request of its own to nest under, so its activity's parent is the long-lived activity that opened the connection.

Live queries add two instruments of their own:

| Instrument | Type | Unit | Tags |
| --- | --- | --- | --- |
| `scry.server.subscriptions.active` | up-down counter | `{subscription}` | |
| `scry.server.subscription.signal.failures` | counter | `{failure}` | `scry.signal` (`probe`, `backplane` or `command-prune`), `error.type` |

Compare the first with `MaxSubscriptions`. The second is the only place a background failure shows up. Neither a [change probe](live-queries.md#what-tells-a-live-query-to-run-again) nor a [backplane](live-queries.md#more-than-one-server) has a request that could fail, and both fail quietly because the poll covers anything they missed. A `probe` or `backplane` rate above zero means live-query updates are arriving late, by up to `SubscriptionPollInterval`. `command-prune` is the timer that forgets finished [commands](commands.md) after `CommandRetention` and fails those left pending past twelve times it; a failure there means outcomes are kept longer than configured.


### Commands

Each [command](commands.md) gets its own activity, `scry.command {name}`. It is tagged with `scry.command`, the command's name, and with `scry.outcome`, how it was answered. For an accepted command the outcome is `completed`, `failed` or `pending`. For a refused command it is `rejected`, `denied`, `not_found`, `refused`, `read_only`, `limited`, `canceled` or `failed`. Commands add four instruments of their own:

| Instrument | Type | Unit | Tags |
| --- | --- | --- | --- |
| `scry.server.command.duration` | histogram | `s` | `scry.command`, `scry.outcome` — from arrival to the first response, refusals included |
| `scry.server.command.handling.duration` | histogram | `s` | `scry.command`, `scry.outcome` — from acceptance to the outcome, however the command was carried |
| `scry.server.commands.pending` | up-down counter | `{command}` | |
| `scry.server.command.audit.failures` | counter | `{failure}` | `scry.command`, `error.type` — an auditor threw while recording the end of a command that was answered pending |
| `scry.server.command.mailbox.readers` | up-down counter | `{reader}` | — clients reading their caller's [mailbox](command-mailbox.md) on this node |
| `scry.server.command.mailbox.delivered` | counter | `{entry}` | — mailbox entries handed to a client, each time one was |
| `scry.server.command.mailbox.acknowledged` | counter | `{outcome}` | — outcomes a client acknowledged |
| `scry.server.command.mailbox.abandoned` | counter | `{outcome}` | — outcomes forgotten with nobody having acknowledged them |
| `scry.server.command.store.failures` | counter | `{failure}` | `scry.operation`, `error.type` — a call to the mailbox's store that failed |

Compare the pending count with `MaxPendingCommands`. A command answered pending is audited again when it finishes, when nobody is waiting on it. An auditor that throws at that point cannot fail the command, so the failure is counted instead. A gap between the two durations is time a command spent after its first response: queued on a bus, or in a slow handler.


### The disclosure audit

When the [disclosure audit](disclosure-audit.md) is on, every response waits until its record is accepted, and that wait is measured:

| Instrument | Type | Unit | Tags |
| --- | --- | --- | --- |
| `scry.server.disclosure.duration` | histogram | `s` | `scry.outcome` (`accepted` or `refused`), `error.type` (refusals only) |
| `scry.server.disclosure.journal.bytes` | up-down counter | `By` | |
| `scry.server.disclosure.journal.refusals` | counter | `{refusal}` | `error.type` |

The first measures what the audit adds to each response. Its `refused` count is responses that were never sent, which makes it an alert rather than a statistic. The other two belong to a [journal](disclosure-audit.md#a-local-journal): the bytes waiting in it that the store behind it has not yet accepted, and how often that store has refused. A backlog that keeps rising without falling means the store cannot be reached. The backlog stops at the journal's byte budget, and beyond that, responses fail.


### Client usage

Where a server records [what its clients send](client-usage.md), it counts requests by the client version that sent them:

| Instrument | Type | Unit | Tags |
| --- | --- | --- | --- |
| `scry.server.usage.requests` | counter | `{request}` | `scry.client`, `scry.outcome`, `scry.subscription` (live-query runs only, `true`) |
| `scry.server.usage.failures` | counter | `{failure}` | `scry.operation` (`record`, `describe` or `merge`), `error.type` |

`scry.client` is the release the client was built for, or its schema stamp where that release was given no name. It is `(unknown)` for a stamp that no server writing to the store has served: a client older than the record, or a stamp that was made up. So a caller cannot add values to the tag. A refused request is counted, and its outcome says so. A request with no stamp is not, since it is from no client version.

A batch is counted by its entries, and a batch refused as a whole is counted once. A command that was answered pending is counted when it finishes. A request answered `304` is not counted, because it is answered before the query is read.

A failure to record never fails a request, so it shows only in the second instrument. `record` is a request that could not be recorded. `describe` and `merge` are calls to the store: saving the server's description of its model, and writing what was recorded. Each is made again at the next write, so one failure loses nothing.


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

Every registered auditor is called once per query with a `ScryAuditEntry`. A query's entry has `Request` set, an attachment fetch's `Attachment`, a batch refused whole `Batch`, and a command's `Command`; exactly one of the four is set.

| Property | Holds |
| --- | --- |
| `Request` | The query as validated: the full request AST. It is unredacted, so a constant compared against a [`[Sensitive]`](annotations.md#sensitive) member appears as sent, because the trail belongs to the host and its purpose is to show the query. |
| `Outcome` | How the query ended: `Success`, `Rejected`, `Failed`, `Canceled` or `Denied`, as the [outcome tag](#metrics) describes. |
| `Duration` | Validation through completion. For a stream, the whole read. |
| `Attachment` | The attachment fetched: its source, member and the row key asked for. A run of fetches with `Rows` of 0 is what key-guessing looks like. |
| `Batch` | The batch, when it was refused at its envelope (more entries than `MaxBatchSize`, or a wire version the server does not speak) and so ran no entries. |
| `Command` | The command as the client sent it: name, id and payload. |
| `CommandStatus` | Where the command stood when the entry was written: `Pending`, `Completed` or `Failed`. Null for a command refused before it was accepted. |
| `Kind` | The result shape, when the query produced one. |
| `Streamed` | Whether the rows were streamed rather than materialized into a response. |
| `Subscribed` | Whether this was one run of a [live query](#live-queries). Every run is an entry, the first included, whether or not its answer changed. |
| `Rows` | Rows delivered: a list or page's count, 0 or 1 for a single row, the rows read for a stream, including one that ended early. Null for a scalar, or where the query never ran. |
| `Error` | The rejection or failure message; null on success. For a `Failed` outcome it is the real exception message, where the client saw the fixed `500`. |
| `ApproachedLimits` | The limits the query came within `LimitWatchFraction` of; see [Watching the limits](#watching-the-limits). Null unless that option is set, and for a rejected query. |
| `StaleClient` | Whether a rejection was attributed to a stale client rather than an invalid query. A rejection without it is the one worth watching. |
| `Unlisted` | `Refused` or `Reported`, where the query is not on the host's list of [trusted queries](trusted-queries.md). Null for one that is, and where no list is kept. Under `ReportOnly` the query was then looked at as any other, so `Outcome` says how it ended. |
| `UnlistedReason` | What about it was unknown: its shape, or which of its filters, spelled as the list's file spells them and with no value. The caller is never told. |
| `Sensitive` | Whether `Request` compares a constant against a `[Sensitive]` member, for an auditor that forwards entries somewhere such a value must not go to redact or drop on. |
| `Disclosure` | The [disclosure audit](disclosure-audit.md)'s event for this answer. Null where the audit is off or nothing was sent: a refused or failed query, or a live-query run whose answer had not changed. |

Semantics:

- **Resolution is per query, from the calling scope.** On the HTTP endpoint that is the request's scope, so a scoped auditor can read the current user. Any number of auditors can be registered. With none, nothing is recorded.
- **Auditors fail closed.** An auditor that throws fails the request, because an audit trail that silently drops entries is worse than a failed query. An implementation that must not block should hand the entry to a queue and return.
- **The audit trail is where execution failures can be read**, since Scry writes no log of its own. `Error` comes from the provider (SQL Server, for example), so an auditor that forwards entries somewhere that must not see table names should treat it as it treats `Request`. A client can also produce a `Failed` entry at will: a division by a constant of its choosing, or a conversion of text that is not a number, fails at execution rather than validation. So the client can drive the failure count, as it can the rejection count, and an alert on it needs a threshold rather than firing on any single failure.
- **Streams are recorded at completion**, with the rows actually delivered, including a `Canceled` entry when the read stopped partway.
- **A batch is audited per entry, not per request.** The trail records each query that was requested, and a [batch](batching.md) requests more than one, so there is no entry for the batch itself. The one exception is a batch rejected at its envelope, which ran no entries and is recorded once with `Batch` set, since nothing else would show a client sending oversized batches.
- **Malformed bodies are not audited.** A payload that fails deserialization never becomes a request object, so it appears in metrics only.
- **A command answered as pending has two entries**: one when it is answered, and one when it finishes, written from a service scope of its own, since the request that sent it is long gone. Only a command a [dispatcher](commands.md#over-a-message-bus) carries is answered as pending. One with an in-process handler is handled in its request and has one entry, with its outcome. A refusal is one entry with no `CommandStatus`. Where the client was shown a fixed message, `Error` contains the real failure.


## Watching the limits

A [limit](server.md#limits) that only rejects reveals nothing about the traffic it accepts. It leaves no trace of the queries that stayed inside it, so tightening a limit is a guess. Tighten it too far and legitimate clients start failing, and the first sign of that is a complaint.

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

- **Seven of the nine limits on a request's shape**: `MaxPipelineLength`, `MaxExpressionNodes`, `MaxCorrelatedSubqueries`, `MaxPageSize`, `MaxNavigationDepth`, `MaxProjectionMembers` and `MaxInValues`. The other two, `MaxBatchSize` and `MaxExpressionDepth`, are left out for the reasons below.
- **`MaxListRows`**, by the rows a list came back with. A page and a stream are not held to it, so they are not measured against it.
- **Not `MaxBatchSize`.** A batch that stays within it is audited per entry rather than as a batch, so there is no batch entry to report it on.
- **Not `MaxExpressionDepth`.** The validator compares how many times it recursed, not how deeply the request nests, and only some of its transitions recurse. The only way to mirror that number would be to repeat the shape of that walk. A mirror that drifted would report a comfortable depth while the gate was at its limit, which is worse than reporting nothing.
- **Each count taken from a request mirrors a rule the validator applies**, and `LimitWatchTests` pins both to the same number: a request at the limit is reported, and the same request one past it is refused.
- **Nothing is rejected.** Enforcement is unchanged; this only makes the approach visible.
- **A rejected query is never measured.** It broke a limit rather than approaching one, and measuring it would mean walking a request the gate has already refused.
- **It costs one extra walk of the request**, paid only when the option is set and an auditor is registered to read the result. If the option is unset, or no auditor is registered, it costs nothing.


## Hosting without HTTP

All three channels are in `ScryProcessor`, so a [non-HTTP host](server.md#hosting-without-the-http-endpoint) gets them unchanged. The auditors are resolved from whatever `IServiceProvider` the call passes, and the activity's parent is whatever activity the transport has current. The one piece the transports record themselves is the `malformed` outcome, for requests the processor never sees: the HTTP endpoints, the SignalR hub and the MCP query tool each record it. A host's own transport reads its requests itself, so one it fails to read is not metered.
