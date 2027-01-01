# Batching

Most pages run several queries when they load. A dashboard, for example, opens with a list, a count, and a lookup. Each query is a separate request. For a remote client on a real network, those round-trips take longer than running the queries. A batch sends all of them in one request.

Batching is a **transport concern, not a query operator**. It leaves no trace in the wire request, and the server handles each entry exactly as if it had arrived alone: same validation, same [row policies](policies.md), same [audit trail](observability.md). The only difference is how many requests carry the queries. A batch short enough for a URL is sent as a `GET`, as a single query is, so its answer [can be cached](#caching) too.

```mermaid
sequenceDiagram
    participant App
    participant Client as ScryClient
    participant Server
    participant Db as Database

    App->>Client: a list, a count and a lookup, each InBatch
    Client-->>App: a task per query, not yet complete
    App->>Client: SendAsync
    Client->>Server: {pattern}/batch with the three requests
    loop each entry, in order, on one DbContext
        Note over Server: validation and row policies,<br/>as if the entry had arrived alone
        alt accepted
            Server->>Db: the entry's query
            Db-->>Server: rows
        else rejected
            Note over Server: the entry's slot holds the error
        end
    end
    Server-->>Client: one result per entry
    Client-->>App: each task completes with its result,<br/>or faults with its own exception
```


## Writing one

Start a batch, attach it to each query with `InBatch`, then send:

<!-- snippet: clientBatch -->
<a id='snippet-clientBatch'></a>
```cs
var batch = client.Batch();

// Each terminal returns a task that completes when the batch is sent — so collect them first,
// then send, then await. Awaiting one before SendAsync would wait forever.
var employees = client.Source<Employee>("Employee")
    .Where(_ => _.Active)
    .OrderBy(_ => _.Name)
    .Select(_ => new EmployeeRow(_.Name, _.Status))
    .InBatch(batch)
    .ToListAsync();

var orders = client.Source<Order>("Order")
    .InBatch(batch)
    .CountAsync();

await batch.SendAsync();

var rows = await employees;
var count = await orders;
```
<sup><a href='/src/Scry.Tests/BatchTests.cs#L199-L219' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientBatch' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The client API has three parts:

| Member | Does |
| --- | --- |
| `client.Batch()` | Starts a batch. |
| `query.InBatch(batch)` | Attaches a query to the batch. Its terminal then collects the query instead of sending it. |
| `batch.SendAsync([cancel])` | Sends every collected query in one request, and completes each query's task. |

Every one-shot terminal works unchanged after `InBatch` (`ToListAsync`, `CountAsync`, `FirstOrDefaultAsync`, `ToPageAsync`, the aggregates, and the rest), because `InBatch` changes which request carries the query, not what the query requests. Only a stream and a live query are refused (see [below](#what-a-batch-is-not)). `InBatch` can go anywhere in the chain. Translation ignores it, as it ignores the [header operators](querying.md#headers), so the wire request is byte for byte the one the query would have sent without a batch.

> **The task completes when the batch is sent.** Awaiting a query's task *before* `SendAsync` waits forever: the request has not been sent, so nothing can complete the task. Collect the tasks, send, then await. This is the only rule batching adds.

A batch is a client-side collector. It is used once, from the thread that builds it:

- `Count` is the number of queries collected so far, and `Sent` is true once `SendAsync` has been called.
- `SendAsync` on an empty batch sends nothing, and still marks the batch sent.
- Calling `SendAsync` twice throws, and so does attaching a query to a batch that has already been sent.
- A terminal's `CancellationToken` stops only the wait for its own task. The query stays in the batch, which is one request, and is still sent with it.


## Entries are independent

Each entry is validated, filtered by policies, and executed on its own, so if one is rejected, the others are still answered:

<!-- snippet: batchRejectedEntry -->
<a id='snippet-batchRejectedEntry'></a>
```cs
var batch = client.Batch();

var accepted = client.Source<Employee>("Employee")
    .InBatch(batch)
    .CountAsync();

// "Missing" is not an allow-listed source, so the server rejects this entry.
var rejected = client.Source<Employee>("Missing")
    .InBatch(batch)
    .CountAsync();

await batch.SendAsync();

// Answered.
var count = await accepted;

try
{
    await rejected;
}
catch (ScryRequestException exception)
{
    // The same exception the query would have thrown if it had been sent alone.
    refusal = exception;
}
```
<sup><a href='/src/Scry.Tests/BatchTests.cs#L233-L259' title='Snippet source file'>snippet source</a> | <a href='#snippet-batchRejectedEntry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A rejected entry faults its own task with the same exception the query would have thrown if sent alone: `ScryRequestException`, `ScryStaleClientException` when the rejection is attributed to [schema drift](schema-versioning.md), or `ScryPermissionException` when a [row policy denied it](policies.md#what-a-denied-row-produces). Code that already handles a failed query needs no separate handling for a batched one. A denial of one entry's rows has no effect on another entry, so the rest are answered as usual.

`SendAsync` itself throws only when the **batch** fails: a transport error, an unreadable response, or a rejection of the whole envelope. Such a failure also faults every entry's task, so a caller awaiting them is never left waiting for a response that will not arrive.


## What a batch is not

- **Not a transaction.** Entries run one after another against one `DbContext`, in order, with no shared transaction. If an entry fails, the entries before it keep their answers.
- **Not parallelism.** A batch saves round-trips, not database time. `DbContext` is not thread-safe, and a batch has no reason to work around that: the saving it aims for is on the network, not on the server.
- **Not a way around a limit.** Every [per-query limit](server.md#limits) applies to every entry, and `MaxBatchSize` limits the number of entries. [`MaxResponseBytes`](server.md#response-size) counts the entries' sizes together, and refuses the entry that would cross it as that entry's own result.
- **Not for streaming.** [`ToAsyncEnumerable`](querying.md#streaming-rows) reads a response row by row, but a batch gets a single response. A streamed query in a batch is refused rather than quietly sent on its own. So is a [live](live-queries.md) query, which keeps receiving answers for as long as it stays open.
- **Not for [per-query headers](querying.md#headers).** The whole batch goes in one request, so its queries have no request of their own to put a header on. `InBatch` throws a `NotSupportedException` for a query that already carries a header. A header added after `InBatch` is refused when the terminal runs: its task faults with the same exception, and the query is left out of the batch. Set the header on the `HttpClient` instead.


## Caching

A batch is sent as a URL where it fits the server's budget, which most pages' batches do: a request is compressed, and the queries of one page have much in common. So on a server with [caching](caching.md) on, a batch sent again while nothing has been written is answered `304`, with no rows and without running any of its queries.

A batch is one response, so it is kept or confirmed whole. That has two consequences for what goes in it:

- **One query can keep the whole batch out of the cache.** If an entry compares a [`[Sensitive]`](annotations.md#sensitive) member with a constant, the batch is sent as a body. If an entry returns a sensitive member, or is refused, the response is `no-store`. Send a query that returns a sensitive member on its own, so that the rest can be kept.
- **The batch is the unit that is reused.** Two pages that each batch the same lookup have two URLs, and so two copies of it. Data that many pages share is better asked for on its own.

[The sharp edges](caching.md#the-sharp-edges) covers both in detail.


## Limits

| Option | Default | Meaning |
| --- | --- | --- |
| `MaxBatchSize` | 20 | Maximum entries in one batch. A batch with more is rejected as a whole, before any entry runs. |

A batch is a single request that costs more than one query, so it needs a limit of its own: every other limit is per query, and without this one they would apply to any number of queries at once. A [live query](live-queries.md#what-it-costs-and-what-bounds-it) is the only other single request that can cost more than one query, and it has its own limits. Like the other limits, this one bounds the *shape* of a request rather than its cost; see [what Scry does not do](security.md#what-scry-does-not-do).


## Observability

No extra setup is needed. Where the [disclosure audit](disclosure-audit.md) is on, each answered entry is a separate event in it, and the entries of one batch share a correlation id. Each entry produces its own [span, metrics, and audit entry](observability.md), so a batch is not a blind spot in the trail: every query the batch contained is recorded. The entries' spans nest under one `scry.batch` span, tagged with `scry.batch.size`. A batch refused as a whole (more entries than `MaxBatchSize`, or an unsupported wire version) ran no entries, so the refusal is recorded once, on its own: a `rejected` metric under the source `(batch)`, the `scry.batch` span marked as failed, and one audit entry for the batch.


## Transports

Batching is available on any client built by `ScryClient.ForHttp`, which sends to the [`…/batch` endpoint](server.md#mapping-the-endpoint) that `MapScry` maps alongside the others. A client built by `ScrySignalRClient.Create` sends the batch over the [hub](clients.md#over-a-signalr-hub) instead.

A [custom transport](server.md#hosting-without-the-http-endpoint) supplies its own batch transport, or has none. With none, `Batch()` throws, rather than sending the queries one at a time and calling that a batch:

<!-- snippet: customBatchTransport -->
<a id='snippet-customBatchTransport'></a>
```cs
var client = new ScryClient(
    (request, _) => Task.FromResult(processor.Execute(request, context)),
    batchTransport: (request, _) => Task.FromResult(processor.ExecuteBatch(request, context)));
```
<sup><a href='/src/Scry.Tests/BatchTests.cs#L360-L364' title='Snippet source file'>snippet source</a> | <a href='#snippet-customBatchTransport' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`ScryProcessor.ExecuteBatch` is the server-side entry point. It runs each entry through the same path as `Execute`, so a host without HTTP gets batching with the same validation, policies, and telemetry.
