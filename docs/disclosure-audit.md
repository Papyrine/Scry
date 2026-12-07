# Disclosure audit

The [audit hook](observability.md#the-audit-hook) records what a caller requested: the request, its outcome and a row count. It does not record what the server sent back. The disclosure audit does. It is an opt-in, durable, deduplicated and queryable record of every piece of data the server hands to a caller.

The threat model is the one in [Security model](security.md): the client is hostile and under the user's control. So "disclosed" means whatever left the server in a response, not what a screen displayed. Anything returned to a client is treated as seen by that caller.

The store answers three questions, each with an index lookup:

1. Which callers received row X of source S, when, and which version of it?
2. What did caller U receive between T1 and T2? The response content can be rebuilt from the store.
3. Did caller U ever receive member M of any row of S?

<img src="../samples/Sample.Tests/DisclosureScreenshotTests.Row.verified.png" border="1" alt="The disclosure explorer answering who received one employee's row: two callers, the members each answer sent with the sensitive one flagged, the version of the row each was sent, and the reviewer who has since opened one of those answers">

This page covers what turning the audit on changes, how to turn it on, and how to run it. How it is built (the decisions behind it, the record's schema, canonical forms, the SQL Server store's tables and the design notes) is in [Disclosure audit internals](disclosure-audit-internals.md).


## Terms

The record holds one *event* for each answer a caller was given: who received it, when, what type of answer it was, and the request it answered. The rest of this page uses these terms:

| Term | Meaning |
| --- | --- |
| Unit | One thing an answer carried, by its position in the answer: a row, a scalar, a command receipt, an attachment's digest. Each unit names the rows it was read from. |
| Address | The SHA-256 of a piece of content and its kind, or an HMAC-SHA-256 when `AddressKey` is set. Events and units refer to content only by address, so content sent many times is stored once. |
| Shape | The members a query read, each with what the query did with it: returned it, aggregated it, used it to decide which rows came back or in what order, stepped through it, or returned a capability. Stored once per distinct query, by address. |
| Close | How an event ended: its outcome (`Released`, `Truncated`, `Canceled`, `Failed` or `Retracted`) and how many units were released to the transport. An event can carry two; the one written last stands. |
| Batch | What a store accepts in one call: part of one event (its header, some of its units, its close) or one reviewer's question. A buffered answer is one batch. A stream is several under one event, a chunk at a time. |
| Mover | The SQL Server store's background step that moves accepted batches out of its outbox table into the tables the record is read from. One runs at a time across all nodes. |


## Before turning it on

Turning the audit on changes four things about a server. Each one stops the server from doing something the record could not account for:

- **An answer is not sent unless the store accepts its record.** See [the write-ahead guarantee](#fail-closed-the-write-ahead-guarantee).
- **A recorded response is sent with `Cache-Control: no-store`**, unless the caller can check whether it is still current. In that case each check is recorded. See [Caching](#caching).
- **Every answer is recorded under a caller**, and an answer with no caller is refused. See [Who the caller is](#who-the-caller-is).
- **Every source needs a way to identify its rows.** For an entity, the primary key comes from the model. A view, a list supplied from memory, or a table mapped with no key has none. The server refuses to start until the host either gives each of these a key with `Key<T>`, or declares with `Unkeyed<T>` that it has none. See [Keys and versions](#keys-and-versions).

Each answer then waits for its record to be accepted: see [What it costs](#what-it-costs).

The record is the most sensitive data the host has: everything every caller was ever sent, in one place. It needs all the protection the tables it describes have, and more.

### Fail closed: the write-ahead guarantee

Every store implements `IScryDisclosureSink`, the *sink*: the one interface the audit records through, which accepts a batch and returns once it is durable.

**The guarantee.** Scry releases recorded content to a transport only after `IScryDisclosureSink.Append` has returned for the batch that describes it. An accepted batch is only as durable as the sink.

- **Under-recording is impossible**, short of the sink losing accepted data.
- **Over-recording is bounded and marked.** A record can exist for content that never arrived: the client disconnected, a later step failed (an auditor threw, for example), or the process died between the accept and the write. If the process survives, the close record says how many units were released, or a `Retracted` close withdraws the event. If it dies, at most one response or one stream chunk is over-recorded, and an event with no close record is read as "may have been sent".
- **An event can carry two close records.** An answer is closed as `Released` once the sink holds all of it, which happens before the last step that can still fail the request. If that step does fail, a second close records what actually left the server: `Retracted` if nothing had, or `Truncated` with the count if part of it had already been drained. The close written last is the one that counts.
- **If the sink refuses a batch or cannot be reached, the response fails**: with a `500` if the response has not started, or with truncation, an error marker or an `error` event if it has.

**Order relative to the auditors:** disclosure first, then `IScryAuditor`. So a failed accept is audited as `Failed`, which matches what the caller saw. `ScryAuditEntry.Disclosure` holds the event's id, or null when nothing was sent. So the audit entry also shows whether a live query's run was sent.

For a buffered answer over HTTP, the accept, the auditors and the transport come in this order, and either of the first two can still fail the request. The diagram shows an answer held whole until it is complete. One past `ResponseSpillThreshold` is accepted in parts, each before it is drained to the transport, and a failure after the first part has gone closes it as `Truncated` rather than `Retracted`.

```mermaid
sequenceDiagram
    participant Client
    participant Endpoint as MapScry endpoint
    participant Processor as ScryProcessor
    participant Sink as IScryDisclosureSink
    participant Auditor as IScryAuditor

    Client->>Endpoint: a query
    Endpoint->>Processor: run it
    Note over Processor: writes the response into a buffer,<br/>capturing each unit and the rows it was read from
    Processor->>Sink: Append one batch (the begin record, the units, a close of Released)
    alt the sink accepts
        Sink-->>Processor: durable
        Processor->>Auditor: Success, with the event's id
        alt the auditor returns
            Processor-->>Endpoint: the response
            Endpoint-->>Client: 200 and the response
        else the auditor throws
            Processor->>Sink: Append a second close, Retracted, with no units
            Processor-->>Endpoint: the failure
            Endpoint-->>Client: 500 Query execution failed.
        end
    else the sink throws or times out
        Sink-->>Processor: the failure
        Processor->>Auditor: Failed, with no event id
        Processor->>Sink: Append a close, Failed, with no units, in case the sink kept the batch
        Processor-->>Endpoint: the failure
        Endpoint-->>Client: 500 Query execution failed.
    end
```

**Streams.** Rows are held back until their chunk is accepted. When the read ends early (`MaxStreamRows`, a budget refusal, a provider fault), the rows already held are accepted and yielded first, and then the failure is rethrown. So the same rows come before the error marker as with the audit off. Rows are delivered in bursts of one chunk, but their order and content are unchanged.

Where an answer of each type accepts its record, and the order of a stream's batches, are in [internals](disclosure-audit-internals.md#the-write-ahead-guarantee-in-detail).


## Turning it on

The audit stays off until the host gives it a [sink](#fail-closed-the-write-ahead-guarantee) to record to. `UseDisclosureAudit` takes a sink and turns the audit on. The SQL Server store's `UseSqlServerDisclosureAudit` does both. The bundled `Sample.DisclosureServer` keeps its record in SQL Server, in the application's own database:

<!-- snippet: sampleDisclosureAudit -->
<a id='snippet-sampleDisclosureAudit'></a>
```cs
services
    .AddScry<SampleContext>(_ =>
    {
        // What the model needs before any server will start: the POCO's rows, and a check
        // for each attachment.
        _.AddPocoSource(Holiday.Seed());
        _.AddAttachmentPolicy<Department, SignedIn<Department>>();
        _.AddAttachmentPolicy<Employee, SignedIn<Employee>>();

        // Every answer is a committed row in this database before it is sent, and an answer
        // the database does not take is not given. The application's own database, so that
        // recording adds nothing that can be down to the path of an answer.
        _.UseSqlServerDisclosureAudit(
            database.ConnectionString,
            store =>
            {
                // The record is kept as a log is: a new segment of it each month, and
                // two years of them. The oldest is then dropped, and what it held can no
                // longer be asked. Set Retire to write it somewhere else first.
                store.RollAfter = TimeSpan.FromDays(30);
                store.Keep = 24;
                store.Clock = clock;
            },
            audit =>
            {
                audit.Node = "sample";
                audit.Clock = clock;

                // A row is recorded by its key, and a source with none has to be given one or
                // owned up to: a view by what its rows are grouped on.
                audit.Key<EmployeeSummary>(_ => _.Department);

                // Left out of the record: a calendar is nobody's to ask after, and neither is
                // the logo or the handbook a department publishes. An answer of nothing but
                // these is sent as it would be with the audit off. One that reads anything
                // else is recorded, with a marker where a holiday, a logo or a handbook was.
                audit.Exclude<Holiday>();
                audit.Exclude<Department>(_ => _.Logo, _ => _.Handbook);
            });

        // A query asked by URL may be kept by the caller's own cache, which has to ask before
        // using its copy again. Being told the copy still stands is a 304, and is recorded
        // before it is said. Nothing writes to this sample's rows once it has started, so an
        // answer stands for as long as the server does. A real host reads a change marker
        // here, such as Delta's, and then keeps the record in a database of its own: Delta
        // reads the database's log position, which every answer recorded beside the rows
        // would move, so no recorded answer would ever be found unchanged.
        _.QueryFreshness = (_, _) => new(started);

        // Whose cache an answer belongs in: the caller's, since what is sent depends on who asks.
        _.CacheScope = _ => _.User.Identity?.Name;
    });
```
<sup><a href='/samples/Sample.DisclosureServer/Program.cs#L52-L105' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleDisclosureAudit' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The store's own settings (the `store` lambda) are listed under [SQL Server](#sql-server). The audit's settings (the `audit` lambda) are on `ScryDisclosureOptions`, the same for every store:

| Setting | Default | What it does |
| --- | --- | --- |
| `Caller` | null | Who is asking, for a transport of the host's own that calls the processor directly. Null reads the current request's caller through `IHttpContextAccessor`. See [Who the caller is](#who-the-caller-is). |
| `Agent` | null | What is asking on the caller's behalf: the application a token was issued to, an agent over MCP. Recorded beside the caller on every event. |
| `AllowAnonymous` | `false` | Whether an answer may be recorded with no caller. Off, such an answer is refused rather than sent. |
| `AddressKey` | null | A key that makes every address an HMAC-SHA-256 rather than a plain SHA-256, so that a leftover address of a value with few possibilities cannot be confirmed by guessing. Changing it starts addresses afresh: content recorded under the old key is not recognised as the same. See [Erasure](#erasure). |
| `StoreBinaryContent` | `false` | Whether binary values (an attachment's bytes, a `byte[]` member) are kept, rather than recorded by digest and length alone. |
| `StreamChunkBytes` | 16,384 | How much of a stream is held back while its record is accepted, in bytes. A stream is released a chunk at a time, each only once the sink holds it. Zero makes every row a chunk of its own. |
| `RememberedQueries` | 4,096 | How many queries asked by URL the server remembers the record of, which is what a `304` is recorded from. See [Caching](#caching). |
| `Node` | the machine's name | What this node is recorded as. |
| `Clock` | the system's | The clock events are timed by. |
| `UseJournal(directory)` | none | Puts a [local journal](#a-local-journal) in front of the sink. |
| `Key<T>(…)`, `Unkeyed<T>()`, `Version<T>(…)` | none | How the rows of a source are identified and versioned. See [Keys and versions](#keys-and-versions). |
| `Exclude<T>()`, `Exclude<T>(members)` | none | Leaves a source, or members of one, out of the record. See [Leaving a source out](#leaving-a-source-out). |

### A host with no model

Two kinds of host use the record without serving queries: an admin application that runs the [disclosure explorer](#the-disclosure-explorer) apart from the serving nodes, and a worker that handles commands for them and [records what its handlers send](#what-host-code-sends). Neither has a model or calls `AddScry`. Each registers the record alone:

```cs
builder.Services.AddSqlServerDisclosureRecord(connectionString);
```

`AddScryDisclosureRecord(sink)` does the same for any other store, given the sink the serving nodes record to. Either one registers the store as whichever of the reader, eraser, status and verifier interfaces it implements, `ScryDisclosureReviews` to record what a reviewer reads, and `ScryExternalDisclosures` to record what host code sends.

Pass the same lambdas the serving nodes are configured with. `AddSqlServerDisclosureRecord` takes the store's settings (its schema, its timeout and where content is kept) and the audit's; `AddScryDisclosureRecord` takes the audit's. The audit's settings carry the address key, which has to be the same. Of the audit's settings only `AllowAnonymous`, `AddressKey`, `Node` and `Clock` are read here. A different key gives a reviewer's question a different address, but does not cause anything to be read wrongly.

Such a host does not move the record. With the SQL Server store, what it records, a reviewer's question or a worker's send, is accepted into the outbox before it is answered or sent, and the serving nodes move it into the record, so it appears a moment later. Starting and retiring [segments](#retention) is also left to the serving nodes: `AddSqlServerDisclosureRecord` rejects `RollAfter`, `RollAtBytes`, `Keep`, `KeepFor` and `Retire` rather than ignoring them. An erasure on such a host does move what is waiting first, so that an answer accepted a moment ago is erased with the rest, but it starts and retires no segments.


## Choosing a store

| Store | An accept is | It survives | For |
| --- | --- | --- | --- |
| [In memory](#in-memory) | A copy into this process's memory | Nothing past the process | Tests, and a host whose record can be lost when the process ends |
| [A local journal](#a-local-journal), in front of another store | An append to a file on this machine's disk, flushed | A crash and a restart, not the loss of the disk | Keeping a slow or briefly unreachable store out of the request path |
| [SQL Server](#sql-server) | One committed `INSERT` into an outbox table | The loss of the node | A record shared by every node and kept for good |

### In memory

`ScryMemoryDisclosureStore` is the sink, the reader, the eraser and the status over the batches it has been given. Accepting a batch is a copy under a lock, so an accepted batch lasts only as long as this process's memory. The tests run against it, and it is the plainest definition of what a store keeps: the SQL Server store's tests record the same answers to both stores and assert that both return the same results.

```cs
_.UseDisclosureAudit(new ScryMemoryDisclosureStore());
```

### A local journal

`UseJournal` puts a file on the local machine in front of whichever sink the audit records to. An accept then becomes an append to a segment file and an `fsync`. One writer does this for every answer waiting at that moment, so answers that arrive together share one flush, and the request path waits on a local disk rather than on the store.

```cs
_.UseSqlServerDisclosureAudit(
    connectionString,
    configure: audit => audit.UseJournal(
        "/var/lib/scry/journal",
        journal => journal.MaxBytes = 4L * 1024 * 1024 * 1024));
```

With any other store, it goes in the lambda `UseDisclosureAudit` takes after the sink.

Each group is written with its length and a checksum, and is durable before the next group is written. A background shipper forwards batches, in order, to the sink behind the journal, and advances a checkpoint. On recovery, a damaged group at the very end of the last segment file is treated as a write the crash cut short, and is dropped: nothing in it was acknowledged. A damaged group anywhere else stops the journal from starting. Delivery to the sink behind is at-least-once, and every sink is idempotent on `(EventId, Sequence)`. A byte budget limits the backlog: past it, appends fail and responses fail closed. A failed write or flush breaks the journal until the process restarts, because it is then unknown what reached the disk.

Each process has one directory, held by a lock file. The journal survives a crash and a restart. It does **not** survive losing the disk before its batches are shipped, so a container needs a persistent volume. Until a batch is shipped, its content sits unencrypted in that directory, so the directory needs the same protection as the store.

`UseJournal` takes a second lambda, for `ScryDisclosureJournalOptions`:

| Setting | Default | What it does |
| --- | --- | --- |
| `MaxBytes` | 1 GiB | The most the journal may hold that the sink behind it has not accepted. Past it nothing more is accepted, so answers fail rather than pile up on a disk that will fill. |
| `SegmentBytes` | 8 MiB | How large a segment file grows before the next is started. A file is removed once everything in it has been shipped, so this is also about how much disk a journal that is keeping up occupies. |
| `RetryDelay` | 1 second | How long the shipper waits before asking a sink that refused again, doubling with each refusal up to `MaxRetryDelay`. |
| `MaxRetryDelay` | 30 seconds | The longest the shipper waits between attempts. |
| `DrainTimeout` | 5 seconds | How long closing the journal waits for the sink behind to accept what is left. What is not accepted by then stays on disk for the next process to ship. |
| `Clock` | the system's | The clock groups are timed by, and the shipper waits by. |

The journal's backlog and refusals are [metrics](observability.md#the-disclosure-audit).

### SQL Server

`Scry.Server.Disclosure.SqlServer` depends only on `Microsoft.Data.SqlClient`. On the request path, recording an answer is one parameterised command. It supports SQL Server 2017 and later, and Azure SQL: the newest feature its statements use is `STRING_AGG`. Ledger tables, which hold the chain, are the one part that needs more (see `LedgerTables` below).

`UseSqlServerDisclosureAudit(connectionString, store, audit)` turns the audit on with this store, as the sample above does, and starts the mover when the host starts.

An accept is one committed `INSERT` of the serialized batch into an outbox table, which is unique on `(EventId, Sequence)`. Accepted batches are then moved, a step behind the answers, into the tables the record is read from.

Those tables are kept in *segments*, the way a log is kept in files. Each segment is a schema of its own holding every table of the record, one is written to at a time, and the oldest can be dropped whole. Every question reads through views over all of them, so an answer in the oldest segment is found the same way as one in the newest. When segments start and how many are kept is under [Retention](#retention).

**The application's database or one of its own.** The application's own database is the usual choice: an answer is then accepted by a database the request already depends on, and nothing new can be down. A database of its own puts a second one in the path of every answer, but is needed where the [freshness source](#caching) watches the database's log position, as Delta does, since every recorded answer moves it. It can also be given logins and backups of its own: the record is the most sensitive data the host has, and an [erasure](#erasure) does not reach a backup.

**Creating the tables.** By default the store creates its schema and tables the first time it is used, so the first answer waits on the DDL, for up to two minutes if another node holds the lock it runs behind. Calling `EnsureCreatedAsync` at startup moves that wait, and a missing right to create, from the first answer to the deployment. The store is in the host's services:

```cs
var app = builder.Build();
await app.Services.GetRequiredService<ScrySqlServerDisclosureStore>().EnsureCreatedAsync();
```

A deployment that creates its own database objects turns `CreateTables` off and runs the store's `Script`, which is safe to run any number of times. The server's login then needs no right to create anything only while segments are neither rolled nor retired, since rolling creates a schema, its tables and views, and retiring drops a schema and remakes the views. Without those rights, answers are still accepted, but every round of moving them on fails and the outbox grows.

**Reads are a step behind.** A question is answered from what the mover has moved on: milliseconds after an accept on the node that accepted it, and up to `DrainInterval` after one another node accepted. The status's `Pending` says how much is waiting. Where a question must find an answer given a moment before, call `CatchUpAsync` before asking it, or set `CatchUpBeforeReading` to make every question wait for the mover. A [host with no model](#a-host-with-no-model) waits for the nodes that move the record.

**Content outside the database.** Content makes up most of the record, and is the part an erasure removes. It can be kept outside the database:

<!-- snippet: disclosureBlobStore -->
<a id='snippet-disclosureBlobStore'></a>
```cs
public interface IScryDisclosureBlobStore
{
    /// <summary>Keeps a piece of content under its address.</summary>
    ValueTask PutAsync(ScryDisclosureAddress address, ReadOnlyMemory<byte> bytes, Cancel cancel);

    /// <summary>The content kept under an address, or null where there is none.</summary>
    ValueTask<ReadOnlyMemory<byte>?> GetAsync(ScryDisclosureAddress address, Cancel cancel);

    /// <summary>Forgets the content kept under an address. Not an error where there is none.</summary>
    ValueTask DeleteAsync(ScryDisclosureAddress address, Cancel cancel);
}
```
<sup><a href='/src/Scry.Server.Disclosure.SqlServer/IScryDisclosureBlobStore.cs#L13-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-disclosureBlobStore' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The store's settings, on `ScrySqlServerDisclosureOptions` (the `store` lambda):

| Setting | Default | What it does |
| --- | --- | --- |
| `ConnectionString` | the first argument | The database the record is kept in. |
| `Schema` | `scry` | The schema the store's own tables live in. Segments are `scry_000001` onwards. |
| `CreateTables` | `true` | Whether the store makes its schema and tables where they are missing, the first time it is used. Rolling and retiring segments create and drop schemas whatever it says. |
| `AcceptTimeout` | 15 seconds | How long an answer waits for its record to be accepted before it fails instead. Opening the connection is bounded by the connection string's own timeout. |
| `CommandTimeout` | 1 minute | How long a reader's statement may run: a question asked of the record, the store's status. The mover's own statements are not bounded by it. |
| `LedgerTables` | null | Whether the chain is kept in append-only ledger tables. Null makes them so where the server has ledger tables (SQL Server 2022 and Azure SQL) and plain where it does not. `true` refuses to create them plain; `false` always does. Read when the tables are created, and never after. |
| `LedgerScope` | `Hashes` | What is kept in ledger tables: the chain alone, or the whole `Record`. See [Retention](#retention). |
| `RollAfter` | null | How long a segment is written to before a new one is started. Null never starts one for its age. |
| `RollAtBytes` | null | How large a segment grows, in bytes of the database, before a new one is started. Null never starts one for its size. |
| `Keep` | null | How many segments are kept. Null keeps every one. |
| `KeepFor` | null | How long a segment is kept once nothing more is written to it, by when its last answer was given. Null keeps a segment whatever its age. |
| `Retire` | null | What is done with a segment before it is dropped: written somewhere else, usually. Null drops it and keeps nothing. |
| `DrainInterval` | 1 second | How often the mover runs where nothing has prompted it sooner. A node that accepts a batch moves it at once, so this is how long a batch another node accepted may wait, and how soon a failed move is tried again. Null leaves it to the host, which calls `DrainAsync` itself. |
| `CatchUpBeforeReading` | `false` | Whether a question waits, before it is answered, until everything accepted before it was asked has been moved into the record. A question still waiting after `AcceptTimeout` throws `TimeoutException` and is not answered. |
| `DrainBatches` | 200 | How many batches are moved in one transaction. |
| `Content` | null | An `IScryDisclosureBlobStore` to keep content in instead of a table beside the record. Kept elsewhere, the database holds only who was sent what, by address. |
| `Clock` | the system's | The clock erasures and checks are timed by. |

What a host can call on the store itself, `ScrySqlServerDisclosureStore`:

| Member | What it does |
| --- | --- |
| `EnsureCreatedAsync()` | Makes whatever of the schema and tables is missing, whatever `CreateTables` says. |
| `Script` | The statements `EnsureCreatedAsync` runs, each guarded, for a deployment that creates its own objects. |
| `Start()` | Starts the mover. `UseSqlServerDisclosureAudit` calls it when the host starts, so that a node moves what the outbox holds before its own first answer. A store made with `new` and handed to `UseDisclosureAudit` starts it on the first answer it accepts unless the host calls this, and stops it when disposed. Does nothing where `DrainInterval` is null. |
| `DrainAsync()` | Moves everything in the outbox into the record, then retires whatever is due. Returns how many batches it moved. What a host calls on its own schedule where `DrainInterval` is null. |
| `CatchUpAsync()` | Waits until everything accepted before the call has been moved, and throws `TimeoutException` past `AcceptTimeout`. |
| `RollAsync()`, `RetireAsync()` | Starts a new segment now; retires every segment past `Keep` or `KeepFor`. See [Retention](#retention). |
| `SegmentsAsync()`, `RetentionAsync()` | Every segment the record has had, and the settings it rolls and retires by. |
| `VerifyChainAsync()`, `VerifyWholeChainAsync()`, `FindLinkAsync()` | Check the chain. See [Monitoring](#monitoring). |

How the store lays the record out (the tables of a segment, how repeated answers share storage, a row's receipts, the mover and the chain) is in [internals](disclosure-audit-internals.md#the-sql-server-store).


## Who the caller is

The audit hook's entry has no caller, and an ordinary query does not need one. The disclosure audit needs a caller on every path.

- The transports Scry ships pass it through `ScryOptions.Caller`, over HTTP, MCP and the hub alike.
- For a host's own transport that calls the processor directly, the caller is resolved through `ScryDisclosureOptions.Caller`, which by default reads the current request through `IHttpContextAccessor`.
- With no caller, the answer is refused, unless `AllowAnonymous` is set. The client gets the fixed `500` of any failed execution, `Query execution failed.` with the code `ExecutionFailed`, so an anonymous request to an endpoint without `RequireAuthorization` looks like a server fault. Scry writes no log of its own: the reason reaches only the [auditor](observability.md#the-audit-hook), as a `Failed` entry whose `Error` says there was no caller, and [traces and metrics](observability.md#metrics), as the `error.type` `Scry.ScryDisclosureException`.

The name comes from the authenticated principal, never from a value the client supplied, because every answer is recorded under it.

**What sent the request for the caller.** A caller is often a person, and the request comes from something they use: an application a token was issued to, or an agent working over MCP. `ScryDisclosureOptions.Agent` names it, reading from the same principal (a token's `azp` or `client_id` claim is the usual source). The agent is recorded on every event alongside the caller (`ScryDisclosureEvent.Agent`), shown in the explorer, and covered by the chain. If `Agent` is unset, nothing is recorded, which reads as the caller sending the request themselves.


## What is recorded

### What counts as a disclosure

A disclosure is content the processor hands to a transport for a caller. "Sent" means *released to the transport*. The processor cannot observe a socket, so a response the client never finished reading is still recorded, which errs on the safe side. There is one record per *answer*, not per request: a batch records one event per entry, and a live query one event per answer it sent.

### The disclosure surface

Every path below goes through `ScryProcessor`, so HTTP, the SignalR hub, MCP and any transport a host writes itself are all recorded the same way.

| Surface | What is recorded |
| --- | --- |
| List | The event, one unit per row, the row each unit was read from, the shape |
| Page | The same. The cursor is sealed (AES-GCM) and is not content |
| Single (`First`, `Single`, `Last`) | One unit or none. A null payload is an event with no units |
| Scalar and aggregates | One scalar unit and the request, with the members it read marked `Read` or `Aggregated`. No row identity |
| The public `Execute`, and the envelope returned to a drifted client | The same as for the shape it returns, from the same canonical bytes |
| Streamed rows | The rows a chunk at a time, the begin record travelling with the first chunk, and a close with the count released. An early end records only the rows released |
| Batch | One event per entry, sharing a correlation id. A refused or failed entry records nothing |
| Live query | One event per answer sent. A run whose answer has not changed sends nothing and records nothing. If the first answer is the one the caller named in `Last-Event-ID`, it is recorded as `Confirmed` |
| Attachment | Source, row key, member, content type, length, digest. The bytes too, but only if `StoreBinaryContent` is set. A `204` (a null value) is recorded. A `404` discloses nothing by design, so it is not recorded |
| Command receipt | One event per receipt yielded, with the receipt (status, result, error) and the row the command targeted. The receipt that carries the result also names the rows its handler said the result was made from |
| Capabilities | The list of commands the caller may send and the [capabilities](capabilities.md) it has |
| `Can{Command}` in rows | Part of the row's unit. The member is recorded with the use `Capability` |
| `WhyNot{Command}` showing a member of the row | Part of the row's unit, as `Can{Command}` is. The member the reason shows is recorded with the use `Returned` too, and a member left out of the record makes the slot a marker |
| A refusal (`409`) whose reason can show a member of the row | A `Refusal` event naming the row the command was sent against, with the reason as a unit. Recorded for every refusal by a policy whose reasons can show a member, including one whose chosen reason is fixed text. A member left out of the record makes the unit a marker. A refusal from a policy whose reasons are all fixed text shows nothing of the row, and is not recorded |
| `DeniedRowMode.Error` | A `Denial` event with the request and no content: the caller was told that rows it is not allowed to see matched the query |
| Introspection | A `Schema` event. The document is stored once, until it changes |
| SQL preview | A `SqlPreview` event with the SQL text, which carries table names, the shape of a policy and bound parameter values |
| MCP tools, hub methods | Nothing of their own: each call is one of the surfaces in this table. They pass the caller through |

Out of scope, with the reason for each:

- **The paging cursor, the `ETag`, an SSE event id, `Scry-Schema-Stamp`** are sealed ciphertext or fingerprints. None is readable content.
- **Error bodies other than a denial or a refusal that shows the row.** A `400` echoes the caller's own text and schema names; a `500` is fixed text. A `403` and a `409` whose reasons are fixed text carry host text. No row value is formatted into any of them.
- **Headers a row or attachment policy writes** (`ScryPolicyContext.ResponseHeaders`) are the host's own channel, written by host code.
- **Change backplanes** carry entity names between servers, never rows, and never to a caller.
- **Explorer assets** are static files. The queries an explorer sends go through `MapScry` and are recorded there.
- **Enum aliases** are schema data sent to a drifted client, covered by the stamp on the event.
- **What host code reads.** A command handler, a job or a policy that reads rows through its own `DbContext` discloses nothing by reading them. If it then sends something elsewhere, the host must record that: see [What host code sends](#what-host-code-sends).

Every member a query reads is recorded in the answer's shape, with the use that says what the query did with it: `Returned` in a projection, `Aggregated` in an aggregate, `Read` in a filter, an ordering, a grouping or a join key, `Traversed` for a navigation step, and `Capability` for a `Can{Command}` member. A member is recorded as `Read` even when none of its values were returned, because filtering on a member reveals something about it. How each use is decided is in [internals](disclosure-audit-internals.md#the-field-level-record).

### What host code sends

Everything in the previous section is content Scry hands to a transport, so Scry can hold it back until the record is accepted. A command handler on a bus, a scheduled export or a webhook sends things Scry never sees. Some of those still count as handing out a row, from the point of view of the row's owner: an emailed payslip, or a file dropped for another system.

The two cases differ in whether Scry sent the content:

- **A command's result** goes back to the caller through `ScryProcessor` as a receipt, wherever its handler ran: in process, or on MassTransit, Rebus, NServiceBus or Wolverine. It is recorded with the row the command targeted. Rows that the handler read and wrote into the result are part of the receipt's content, but they are named as rows only if the handler names them (see below).
- **Everything a handler sends elsewhere** is recorded by the host, through `ScryExternalDisclosures`, into the same record, as an event of kind `External`. The event's caller is the recipient, its agent is whatever sent it, and each unit names the rows it was made from. So a lookup of who received a row returns both kinds of event, and erasing the row removes what was sent of it either way.

<!-- snippet: externalDisclosure -->
<a id='snippet-externalDisclosure'></a>
```cs
var body = $"Dear {employee.Name}, your payslip for March is attached.";
var record = await disclosures.RecordAsync(
    new()
    {
        Recipient = "aaron@example.test",
        Agent = "PayslipHandler",
        ContentType = "text/plain",
        Units =
        [
            new()
            {
                Content = Encoding.UTF8.GetBytes(body),
                Rows = [new("Employee", [employee.Id])]
            }
        ]
    });
try
{
    outbox.Add(body);
}
catch
{
    await disclosures.WithdrawAsync(record);
    throw;
}
```
<sup><a href='/src/Scry.Tests/DisclosureExternalTests.cs#L78-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-externalDisclosure' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Scry cannot hold back a send it does not make, so the host must keep the order itself: await the record, then send, and send nothing if recording throws. If the send fails afterwards, `WithdrawAsync` writes a second close: `Retracted`, or `Truncated` with the number of units that were sent. Without that call, the record says everything was sent, which over-reports and never under-reports.

**The rows a result was made from.** A handler names them when it returns its result. In process, it calls `context.Discloses<T>(key)` or `context.Discloses(new ScryDisclosureRow("Employee", [id]))`. On a bus, it passes them to `SetScryResult(result, rows)`. The rows come back on the completion message as plain text (`ScryDisclosureRow.Serialize`, and a `Rows` property on each adapter's completion type), so the endpoint's serializer never sees a Scry type. A completion from a worker built before that property existed carries no rows. A host that sends completions through its own dispatcher passes the rows to `ScryProcessor.CompleteCommand(id, result, rows)`. The server records them on the receipt that carries the result (`Via = "result"`, after the target). Each row is named by the top of its source's hierarchy, and rows of a source left out of the record are dropped. If a command's target is left out but its result names a recorded row, the command is recorded without its target. The handler is trusted to name the right rows: nothing checks them against what the result holds. The pending receipt and a failed receipt name no rows.

`AddScry` registers `ScryExternalDisclosures` when the audit is on. A worker with no model, such as one that handles commands for the serving nodes, registers the record alone: see [A host with no model](#a-host-with-no-model). Nothing checks a source name or a key against a model, since the worker may not have one. So a row matches the same row recorded by a query only if its source has the wire name that a query of it is recorded under (the name at the top of its hierarchy), and its key values have the key members' own types.

### A client's correlation id

An event's `Correlation` is made by the server. It ties together the events of one request: the entries of a batch, or the answers of a live query. An ordinary query has none. Nothing a client sends is written onto an event, and that includes a correlation id sent as a [header](querying.md#headers):

- **The record would be vouching for it.** A reviewer reads every field of an event as something the server knows. A client could name another caller's request as its own, or split its own across several.
- **It could never be erased.** An erasure removes content, and the fields of an event are not content. With `LedgerScope = Record` the events are kept in a ledger table, which can never be dropped. A client that sent an email address or a token as its correlation id would put it in the record for good.
- **Nothing bounds it.** It would be copied onto every entry of a batch and every answer of a live query.

To find the events that answered a client's request, link the two in the host's own log. Each [audit entry](observability.md#the-audit-hook) names the event its answer was recorded as, in `ScryAuditEntry.Disclosure`, and an auditor is resolved from the request's scope, so it can read the request's headers:

<!-- snippet: correlationAuditor -->
<a id='snippet-correlationAuditor'></a>
```cs
sealed class CorrelationAuditor(IHttpContextAccessor accessor, ILogger<CorrelationAuditor> logger) :
    IScryAuditor
{
    public void Record(ScryAuditEntry entry)
    {
        // Null where nothing was sent: a refused or failed query, or a run of a live query whose
        // answer had not changed.
        if (entry.Disclosure is not { } disclosure)
        {
            return;
        }

        // The client chose this value, so only a short run of plain characters is logged: it
        // cannot start a line of its own, or fill the log.
        var claimed = accessor.HttpContext?.Request.Headers["X-Correlation"].ToString();
        if (claimed is not { Length: > 0 and <= 64 } ||
            !claimed.All(_ => char.IsAsciiLetterOrDigit(_) || _ is '-' or '_' or '.' or ':'))
        {
            return;
        }

        logger.LogInformation("Disclosure {Disclosure} answered client correlation {Correlation}", disclosure, claimed);
    }
}
```
<sup><a href='/IntegrationTests/DisclosureTests.cs#L355-L380' title='Snippet source file'>snippet source</a> | <a href='#snippet-correlationAuditor' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Register it as any auditor is registered, with `services.AddScoped<IScryAuditor, CorrelationAuditor>()`. `AddScry` registers `IHttpContextAccessor` where the audit is on. Each entry of a batch is an audit entry of its own, so a batch logs one line per entry, all under the client's one id. The client chose that id, so the auditor logs it only if it is a short run of plain characters.

The link lives in the host's logs, under their retention and their erasure. Unlike the record, it is not written before the answer is sent and is not tamper-evident. Neither matters for a value nobody vouches for.


## Leaving a source out

The audit covers every source unless the host leaves one out with `Exclude<T>()` on the audit's settings:

<!-- snippet: disclosureExcludeSource -->
<a id='snippet-disclosureExcludeSource'></a>
```cs
_.Exclude<Department>();
```
<sup><a href='/src/Scry.Tests/DisclosureScopeTests.cs#L56-L58' title='Snippet source file'>snippet source</a> | <a href='#snippet-disclosureExcludeSource' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This is for a source whose rows nobody has a reason to trace: a calendar, or a list of countries. An answer that reads only excluded sources is not recorded. It is sent as it would be with the audit off: the response is not marked `no-store` because of the audit, no caller is required, a stream is not held back, and an attachment or a command receipt for such a row leaves no record.

The rule applies to the whole answer, and errs on the side of recording. An answer that reads both an excluded source and a recorded one is recorded, without what it read from the excluded source:

| The answer reads | Recorded |
| --- | --- |
| Excluded sources only | No |
| An excluded root, and a recorded source through a navigation, a join, a subquery or a set operation | Yes, without the excluded source's values |
| A recorded root, and an excluded source reached from it | Yes, without the excluded source's values |
| An excluded source, filtered or ordered by a member of a recorded one | Yes, without the excluded source's values |

An answer filtered or ordered by a recorded source is recorded, because both are reads: narrowing or ordering an excluded source by what a recorded one holds reveals something about the recorded one. So leaving one source out never hides what was sent of another. A query rooted at an excluded source is refused for lack of a caller only once it turns out to read something recorded.

What the answer read from the excluded source is left out the same way as an [excluded member](#leaving-a-member-out). The record holds a marker, `{"$excluded":true}`, wherever a row returned one of its values or anything computed from one, and in place of a value folded from its rows. The excluded source's rows are still named by their keys, like every row the record names, and its members are still listed among what the answer returned. So the record can say that the answer reached those rows, but not what they held. A row of a set operation may come from either side, so a value is marked if either side read it from something left out. A count of rows filtered by an excluded source's values is not a value of that source, and is recorded as it was sent.

Excluding a type also excludes the types derived from it. An excluded source needs neither `Key<T>` nor `Unkeyed<T>` for the server to start. If a recorded answer reads an excluded source that has no key, its rows are marked, but no row is named for them.

### Leaving a member out

Members of a source can be left out the same way, under the same rule. `Exclude<T>` takes one lambda per member:

<!-- snippet: disclosureExcludeMember -->
<a id='snippet-disclosureExcludeMember'></a>
```cs
_.Exclude<Employee>(_ => _.Name);
```
<sup><a href='/src/Scry.Tests/DisclosureScopeTests.cs#L690-L692' title='Snippet source file'>snippet source</a> | <a href='#snippet-disclosureExcludeMember' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This is for a member whose values nobody has a reason to trace, while the rest of the row still matters: for example, a name or a code that a list shows so that a person can pick a row. An answer that reads only excluded members and excluded sources is not recorded, and is sent as it would be with the audit off. An attachment that is an excluded member is fetched without being recorded.

| The answer reads | Recorded |
| --- | --- |
| Excluded members only, in a projection, a filter, an ordering or an aggregate | No |
| An excluded member and another member of the same row, even to filter by | Yes, without the excluded member's values |
| An excluded member reached through a navigation from another row | Yes, without the excluded member's values: the navigation is a member of the row it was reached from |
| The rows but none of their members, as a count does | Yes |

A recorded answer is recorded without the excluded members' values. Where a row returned one, the record holds `{"$excluded":true}` in its place, and the member is still listed among what the answer returned. So the record can say who was sent the member, but not what it held. A value computed from an excluded member is left out with it, since it carries what the member held: its length, a string it was joined into, or a key that rows were grouped by. A value folded from one, such as its maximum or its sum, is left out too. A count is not, since it reads the rows and no member's value. What is sent does not change: a row that returned an excluded member is written twice, once as it is sent and once as it is recorded, in the same way as a row with a binary value.

A member of a row's key cannot be left out, since the record names the row by it. Nor can the member named as a row's version. A server configured to leave either out refuses to start.

Excluding a member of a type also excludes it from the types derived from it. A member that holds a value of several parts is left out with everything in it, and a collection is left out with its elements. The same goes for a navigation: everything read through it is left out with it, both when deciding whether an answer is recorded and in what a recorded answer holds. The row it reaches is still named by its key. Each member to exclude is named by a lambda that reads one property directly off the row.

A row whose values were all left out holds only markers, so it has the same bytes as every other such row of its answer. It is kept as content of its own kind, `ScryDisclosureContentKind.LeftOut`, as is a scalar answer folded from what was left out, so that [erasing](#erasure) one of the rows does not remove it from the others.


## Keys and versions

The record names every row it can by its source and its primary key, so that who received a row can be asked. It reads the key alongside the row without changing what the client receives: [Key capture](disclosure-audit-internals.md#key-capture) describes how.

- **Keys come from the EF model's primary key**, not from the allow-list. So a `[QueryIgnore]`d key is still recorded, and still never sent. A key held in an EF shadow property counts as no key, as it does for the denied-row probe and for a policied navigation.
- **The EF model decides whether a type has a key.** The schema still treats a type mapped with a fluent `HasNoKey` as an entity, so the startup check for an unkeyed source runs against the EF model.
- **A source with no key needs a decision.** A keyless view, a list supplied from memory, or an entity whose key is held in shadow has nothing to name a row by. The server refuses to start until each such source is either given a key with `Key<T>`, as the sample does with `audit.Key<EmployeeSummary>(_ => _.Department)`, or declared with `Unkeyed<T>()`. `Key<T>` names the members that together identify one row, in the order a row is asked about by; given for an entity that has a key, it replaces that key in the record. Of an `Unkeyed<T>` source, who received a given row cannot be asked, but who received any of it, and what, still can. An [excluded](#leaving-a-source-out) source needs neither.
- **The source recorded is the wire name of the topmost opted-in type in the hierarchy**, so a row read as `Vehicle` and looked up as `Asset` is the same row. An owned or complex type is part of its owner's row and gets no ref of its own.
- **A row hidden from the caller is named nowhere.** A reference navigation whose target a policy hides gives no row, and so does one hidden from the caller by a [masked](masking.md) navigation, whose values were sent as nulls. Rows filtered out by a root policy are never recorded at all.
- **An attachment's key and a command's key** are put into the key's own property order before being recorded, so a composite key matches the one a query recorded.

What each query shape records:

| Shape | Row identity |
| --- | --- |
| Rows of one source (`Where`, `OrderBy`, `Skip`, `Take`, `OfType`, `Select` or the default projection; a list, a page, a stream, `First`, `Single`, `Last`) | The root key, plus one ref per reference navigation the projection reads |
| `SelectMany` | The element's key where the element is an entity. None for a complex, JSON or value element: the owner is out of scope after a flatten |
| `Join` (inner, left, right) | The outer and inner keys, nullable on the optional side |
| Group join | The outer key. The inner side contributes aggregates |
| `GroupBy` | None. Key members are `Returned`, aggregated members `Aggregated` |
| `Distinct`, set operations | None. A key column would change which rows the database returns |
| `Count`, `Any`, `All`, `Sum`, `Average`, `Min`, `Max`, a string join | None. `Min`, `Max` and a string join carry real values without identity, which the `Aggregated` use marks |
| A keyless view, a POCO source, an entity whose key is held in shadow | The key the host declared with `Key<T>`, otherwise none. Startup fails for such a source unless the host has either given it a key or declared it with `Unkeyed<T>`: a record with no row identity must be a decision, not a default |

**Versions.** Which version of a row was sent is the address of what was sent of it, unless the host names a member that holds the row's version, such as a `rowversion` column or a revision number: `Version<T>(_ => _.RowVersion)`. That member is read alongside the key, never sent, held back wherever a policy would hold back the row's key, and recorded on every row a unit was read from (`ScryDisclosureEntity.Version`, `ScryRowDisclosure.Version`). Comparing addresses only works for two releases that sent the same members of a row. Comparing versions works for any two, whatever was projected. A version member cannot be [left out](#leaving-a-member-out) of the record.


## Caching

A caller that was sent an answer is already recorded as having received it, and reading its own copy again tells it nothing new. Being told that the copy is still current does tell it something: a fact about the data at a later time. So the audit must record each time the server confirms a copy, and must prevent a copy from being reused without the server being asked.

- **A response that cannot be revalidated is not cached by anyone.** These recorded answers are sent with `Cache-Control: no-store`: an answer to a query sent in a request body, any answer from a server without `ScryOptions.QueryFreshness`, and any answer that returns a `[Sensitive]` member.
- **A response that can be revalidated may be cached, but only by the caller.** The answer to a query sent as a URL, on a server with `QueryFreshness` set, is sent with `private, no-cache` and an `ETag`, as it is without the audit. `no-cache` lets the response be stored but forbids reusing it without revalidating, so every reuse is a request.
- **The response to that request is recorded before it is sent.** A `304` writes an event with the earlier answer's kind, source, request and shape, marked `Confirmed`, with no units. It records that this caller was told at this time that the answer to this request is still current. If the sink does not accept the event, the caller is not told, and gets a `500` instead.

A `304` runs no query, so the server has to remember what to record it from. For each query sent as a URL, the server keeps what that query's answer was recorded as. That depends only on the query and the server's settings, so it is the same for every caller. If the server has nothing remembered for a query, after a restart or on a node that never answered it, it does not return `304`. It returns the full answer instead, which is recorded the ordinary way and remembered from then on. Callers choose which queries they send, so the memory has a limit: `RememberedQueries`, 4096 by default. When the limit is reached, everything is forgotten, and each query gets a full answer the next time it is revalidated. Zero remembers nothing, so no `304` is returned for a recorded answer, or for one left out of the record.

[Caching](caching.md#the-exchange) draws the whole exchange: the first answer recorded and remembered, then the revalidation answered with a recorded `304`, or in full where nothing is remembered.

A confirmation is recorded against the caller and the request, not against the rows. It has no units: nothing was sent, and nothing was run that could say which rows the copy holds. So it is listed in what a caller received over a time range, but not in who received a row, or in whether a caller was sent a member. The answer it confirms is listed there: the same caller's earlier event for the same request, which names the rows and holds what was sent. Naming the rows on the confirmation too would mean remembering which answer each caller holds, whereas the server only remembers what each query is recorded as.

A query that reads only [sources left out](#leaving-a-source-out) is remembered as such, and its `304` is sent without recording anything.

**A freshness source must ignore the record.** A source that watches the database the record is kept in also sees the record's own writes. [Delta](caching.md) reads the database's log position, which every recorded answer advances, including the answer being sent. So the `ETag` an answer is sent with is already out of date once the answer has been recorded, and no recorded answer is ever found unchanged. With such a source, keep the record in a separate database, or use a source that watches only the application's tables.

A `304` does not run the row policies, with or without the audit. A caller whose grant was revoked is still told its copy is current, unless whatever the grant depends on is in `CacheScope`. [Caching](caching.md) covers this. It is on the [review checklist](security.md#review-checklist), along with what is left to the host here: a host that widens `Cache-Control` above the endpoint, or puts its own output cache in front of Scry.


## What it costs

Off: a null check at each point where a capture would be made. No hidden columns are read and nothing is hashed. On, per row: one SHA-256 over the row's bytes and a copy of them into the batch, with no second serialisation unless the plan has a `byte[]` leaf or a value left out of the record. Per response: one sink accept, which the answer waits for. The extra key columns cost the same as selecting a primary key, and a policied navigation adds one correlated subquery for its key.

In the SQL Server store, an answer sent again adds about one row, and one that differs from an earlier answer by a row adds little more, because a batch's units are stored as runs that other answers share ([how](disclosure-audit-internals.md#the-sql-server-store)). A question with no time span costs one seek per kept segment. The figures are in [Performance](performance.md#the-disclosure-audit).


## Retention, erasure and monitoring

### Retention

The in-memory store keeps everything until the process ends, and a journal holds only what its store has not yet accepted. The SQL Server store keeps the record in [segments](#sql-server), and retires the oldest whole:

- **Starting a segment.** Only one segment is written to at a time. A new one is started when something is about to be recorded and the current segment has reached the age `RollAfter` or the size `RollAtBytes`, or when `RollAsync` is called. With neither setting, only `RollAsync` starts one.
- **The oldest segment is retired when there are more than `Keep` segments, or once it is `KeepFor` old.** A segment's age is counted from its last answer, so an answer is kept for at least `KeepFor`, and at most `KeepFor` plus one segment's span. Setting `RollAfter` to a fraction of `KeepFor` keeps that difference small. The segment being written to is never retired. A segment is marked for retirement first, and nothing more is written to it after that. It is handed to `Retire` if that is set (see the example below), and then its tables are dropped, along with any content it kept outside the database that was not also sent in another segment. Once a segment is retired, what it held can no longer be queried. What stays is its links in the chain, and a line saying when it was retired and how much it held. With `Keep` and `KeepFor` both unset, nothing is ever retired.
- **One set of settings, stored in the record.** The first time a node moves the record, it writes `RollAfter`, `RollAtBytes`, `Keep`, `KeepFor` and whether segments are handed on (to `Retire`) into the record, if they differ from what is already there. Every node that moves the record follows the settings stored in it (`RetentionAsync`), so the settings in force are those of the node that most recently started and moved something. So two nodes with different configurations cannot take turns rolling and retiring by their own settings, and each change is a line in the record. A change of settings has to reach every node, since one restarted with the old settings writes them back. A node with no `Retire` never turns handing on off for the other nodes, and never retires a segment that the record says to hand on; it says so in `Problem`. A segment is dropped with a copy, or not at all.
- **Kept forever**: `DisclosureChain`, with a hash for every batch, and `DisclosureSegment`, with a line for each event in a segment's life. Those events are: opened; rolled away from, with the chain's position at that point; being retired; and retired, with how many batches and answers it held, its size, and the time span it covered. Rows are only ever added to these two tables. They are append-only ledger tables where the server has them, unless `LedgerTables` says otherwise. Neither table names a caller, a row or an answer. By default they are the only ledger tables, because a row inserted into a ledger table stays until the database is dropped: a dropped ledger table is renamed and kept, and so is the history of an updatable one.
- **Or the whole record in ledger tables.** `LedgerScope` sets what is kept in ledger tables: `Hashes` (the default) or `Record`. With `Record`, every append-only table in the segment is an append-only ledger table too, and the database itself rejects any change to them. With `Hashes`, the chain reveals a change but does not prevent it. The cost is that a `Record` store keeps one segment and writes to it forever, so nothing in it is ever retired: `RollAfter`, `RollAtBytes`, `Keep`, `KeepFor` and `Retire` are rejected, and `RollAsync` throws. Content and the summary of sources stay in plain tables, so an erasure still removes what was sent. On a server without ledger tables, the store refuses to create such a record rather than create it from plain tables. The node that creates a record decides how it is kept, and writes that into the segment log. A node configured differently still accepts what it is given into the outbox, so no answer is refused, but it moves none of it on. And no segment kept in ledger tables is ever recorded as retired.

A segment's life, as its lines in `DisclosureSegment` record it:

```mermaid
flowchart LR
    opened["opened<br/>and written to"] -- "RollAfter, RollAtBytes<br/>or RollAsync" --> rolled["rolled away from"]
    rolled -- "more than Keep segments,<br/>or KeepFor old" --> retiring["being retired"]
    retiring -- "Retire throws" --> retiring
    retiring -- "handed to Retire, if set" --> retired["retired<br/>its tables dropped"]
```

Retiring runs after every move of the record. A host that moves nothing for long stretches can call `RetireAsync` itself. `Retire` is handed a `ScryDisclosureArchive`: every batch the segment was made from, in chain order, each with its shape and its content, where content that was erased comes back by its address alone. Its `WriteTo` writes them to a stream. The segment is dropped once `Retire` returns, so the copy has to be durable by then, and since one segment can be handed over more than once, writing it again replaces the earlier copy:

```cs
store.Keep = 24;
store.Retire = async (archive, cancel) =>
{
    var path = Path.Combine(archiveDirectory, $"segment-{archive.Segment.Number:D6}.scry");
    await using var file = File.Create(path);
    await archive.WriteTo(file, cancel);
    file.Flush(flushToDisk: true);
};
```

`ScryDisclosureArchive.Read(stream)` reads the batches back, each ready for any sink's `AppendAsync`, so a copy loaded into a `ScryMemoryDisclosureStore` answers the same questions the segment did. `Batches()` hands them over one at a time instead, for a host that keeps them in a form of its own. A `Retire` that throws leaves the segment in place, to be handed on again the next time the record is moved on, and fails the mover's round, so it shows in [`Problem`](#monitoring) until a later attempt succeeds.

### Erasure

An append-only record and an erasure request pull in opposite directions.

- **The append-only tables hold no content**: only addresses, row keys, field names, callers and times.
- **Content is kept in a table of its own.** `IScryDisclosureEraser.EraseAsync` removes every piece of content in which a row appears, and appends an `Erasure` record naming who requested it. An event rebuilt afterwards reports the unit as erased.
- **Erasure takes priority over reconstruction.** Content that another row was also sent as is removed too. Content made only of markers (`LeftOut`) is the exception. It holds nothing of the row, and every other row of its answer was recorded as the same bytes, so it stays and is not counted as erased.
- **Leaving members out makes identical rows more common.** Rows that differ only in what was left out, such as every active employee once names are excluded, are recorded as the same bytes. Erasing one of them removes that content from every answer and every row that held it. This is intended: the content holds a value of the erased row, and content is stored once per address so that identical content costs nothing to keep again.
- **A row sent again after it was erased is a new disclosure**, and is recorded as one. Because content is stored by address, the earlier events that sent the same bytes can be read in full again from then on, in whichever segment of the record they are in.
- **`AddressKey`** makes addresses HMACs. So an address left in the record for a value with few possible values cannot be confirmed by guessing without the key.

By design, row keys and caller names stay in the record until the segment they are in is retired. So does the `Erasure` record itself, which names the row: it is written to the segment being written to at the time, and is retired with it. In the SQL Server store, a piece of content is kept in each segment it was sent in, and an erasure removes it from all of them, and from an `IScryDisclosureBlobStore` where content is kept outside the database. Avoiding or pseudonymising a natural key, such as an email address, is up to the host.

An erasure reaches only what the store holds. The SQL Server store moves what is waiting in its outbox first, but no erasure reaches a node's [journal](#a-local-journal): a batch still there is shipped afterwards, and brings the content back as a row sent again would. Nor does it reach a copy made outside the store: a database backup, an archive already handed to `Retire`, an export, or an earlier version of a blob that the storage behind an `IScryDisclosureBlobStore` keeps by its own versioning. Per-entity crypto-shredding, which would also reach backups, is [designed but not built](disclosure-audit-internals.md#per-entity-crypto-shredding).

### Monitoring

A store that implements `IScryDisclosureStatus` reports how it stands:

| Field | Meaning |
| --- | --- |
| `Pending`, `PendingBytes`, `OldestPending` | Batches accepted and not yet where a reader finds them, how many bytes they are, and when the oldest was accepted |
| `Events` | How many events a reader can find |
| `ChainHead` | The last link of the chain, where the store keeps one |
| `LastVerification` | When the chain was last verified, and whether it held |
| `Problem` | What is in the way of the record being whole: a move that keeps failing, a batch that will not read back. Null where nothing is |
| `Segments`, `Retention` | Every segment the record has had, and the settings it rolls and retires by |

A failing mover does not fail answers: accepts go on succeeding while the outbox grows. So the failure shows only in `Problem` and a rising `Pending`, and both belong on an alert. A batch that cannot be read back is set aside in the outbox and named in `Problem`, so it cannot hold up batches accepted after it. It was accepted, so what it records was sent. The time each answer waits for its record, and a journal's backlog, are [metrics](observability.md#the-disclosure-audit).

In the SQL Server store, `Pending`, `OldestPending` and a batch set aside are read from the database, so every node reports them alike. The rest of `Problem`, such as a failing move or a `Retire` that threw, and `LastVerification` are what the node asked has seen itself: a [host with no model](#a-host-with-no-model) moves nothing, so its `Problem` never names a failing mover, and an alert there goes on `Pending` and `OldestPending`. With a journal, the status in the host's services is the store's, which does not count what the journal holds.

**The chain.** The SQL Server store links every batch into a chain of hashes that continues across every segment. Checking it detects a row changed, added or removed under a batch, and a link removed from the chain. `VerifyChainAsync`, which is also `IScryDisclosureVerifier.Verify`, checks a bounded stretch, for use in a request. `VerifyWholeChainAsync` checks every link, one stretch at a time, and reports its progress, for a job that runs as long as the chain needs. A link whose segment was retired has nothing left to recompute from, and is accepted on its position alone; its digest is what a batch read from an archive of that segment is checked against. The chain cannot detect its own end being cut off, or the whole of it rewritten from some link on by someone able to write every table. For those, keep `ChainHead` somewhere that person cannot write, and look it up with `FindLinkAsync`. The chain is never shortened: a link is about a hundred bytes, and one is kept for every batch ever recorded.

The explorer's Record view shows all of this.


## Reading the record

A store passed to `UseDisclosureAudit`, the SQL Server store, and a store registered on a [host with no model](#a-host-with-no-model) are each registered as every one of these interfaces they implement, so the host's own code finds them in its services:

| Interface | What it does | In memory | SQL Server |
| --- | --- | --- | --- |
| `IScryDisclosureReader` | Answers the three questions, rebuilds an event, and lists reviews | Yes | Yes |
| `IScryDisclosureEraser` | Erases a row's content, and lists the erasures made | Yes | Yes |
| `IScryDisclosureStatus` | Reports how the store stands: see [Monitoring](#monitoring) | Yes | Yes |
| `IScryDisclosureVerifier` | Checks the store's own evidence that the record has not changed: the chain | No | Yes |

Reading through these interfaces is not recorded. Code that shows what they return to a person records each question first: see [Recording what a reviewer reads](#recording-what-a-reviewer-reads).

The reader's methods (the full interface is in [internals](disclosure-audit-internals.md#the-seams)):

| Method | Answers |
| --- | --- |
| `ReceiversOf(source, key, from, to, after)` | Who received a row: every release of a unit read from it, and every reviewer who has since opened an event that released one |
| `ReceivedBy(caller, from, to, after)` | What a caller received in a range of time: the events and how each ended, without their content |
| `MemberReceivedBy(caller, source, member, after)` | The events in which a caller was returned a member of a source, for at least one row. Empty means it never was |
| `Reconstruct(eventId)` | One event with everything recorded under it, content included |
| `Content(address)`, `Shape(address)` | One piece of content, or one shape, by its address |
| `Catalog()` | The sources and members the store has recorded anything about |
| `Reviews(after)` | The questions reviewers have asked, newest first |

- **A row is asked about** by the wire name of the top of its source's hierarchy, and its key values in the key's own order, each of the key member's own type.
- **An event that carried the row in several units is listed once per unit**, and a review is listed once per event it showed the row in. Reviewers are marked as reviewers. `ScryDisclosureCursor.After` resumes a listing from any of these entries, because the cursor names the unit and the event as well as the time and id.
- **An entry with no close** belongs to a process that stopped before it could write one, and may have been sent.
- **In the SQL Server store, names and keys match exactly.** Callers, sources, members and keys are compared by their characters, whatever the database's collation says about case and accents.

### Recording what a reviewer reads

The explorer records every question before it answers it, and a host's own screen over the record needs to do the same. `ScryDisclosureReviews`, registered wherever the audit is on and on a host with no model, does it: `RecordAsync(question, reviewer, parameters, results, events)` records one question through the same sink. With `reader` and `reviews` taken from the host's services:

```cs
var receivers = new List<ScryRowDisclosure>();
await foreach (var row in reader.ReceiversOf("Employee", [employeeId]))
{
    receivers.Add(row);
}

// Recorded before anything is shown. A listing shows no content, so it names no events.
await reviews.RecordAsync(
    ScryDisclosureQuestion.Row,
    reviewer: user.Identity?.Name,
    parameters: JsonSerializer.SerializeToUtf8Bytes(new { source = "Employee", key = employeeId }),
    results: receivers.Count,
    events: []);
```

`RecordAsync` throws `ScryDisclosureException` when nobody is named and the settings do not allow that, or when the sink does not accept the record, and the question is then not to be answered. The events named in `events` are those whose content the answer shows, such as an event opened with `Reconstruct`, and from then on the reviewer is listed among the receivers of their rows.


## The disclosure explorer

`Scry.Server.Disclosure.Explorer` is an opt-in browser UI over the record. It is built the same way as the [query explorer](explorer.md), but for a different reader: whoever has to find out who saw what.

<!-- snippet: mapDisclosureExplorer -->
<a id='snippet-mapDisclosureExplorer'></a>
```cs
// The record, read back. Shut to everybody but the one person whose job it is — a real host
// puts its own authorization here, and RequireAuthorization on what this returns.
app.MapScryDisclosureExplorer(_ =>
{
    _.EnableGuard = DemoSignIn.IsReviewer;
    _.EnableExport = DemoSignIn.IsReviewer;

    // Off unless a host turns it on, and it cannot be taken back: on here so there is
    // something to try it against.
    _.EnableErase = DemoSignIn.IsReviewer;
});
```
<sup><a href='/samples/Sample.DisclosureServer/Program.cs#L122-L134' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapDisclosureExplorer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It throws at startup unless the host has both of these:

- The audit, turned on in `AddScry`, or the record registered alone on a [host with no model](#a-host-with-no-model).
- Something registered as `IScryDisclosureReader`. The SQL Server store registers itself, and so does an in-memory store passed to `UseDisclosureAudit`.

| View | Asks | Shows |
| --- | --- | --- |
| Row | A source, a key, an optional range of time | Who received that row and when, the members each answer sent, the version (the row's own, where its source [names one](#keys-and-versions), otherwise the address of what was sent), and the reviewers who have opened one of those answers since. A GUID or a date key is found whatever format it is typed in |
| Caller | A caller, a range of time | Every answer sent to that caller, newest first: its kind, its source, how many units were sent, whether it returned a sensitive member, how it ended |
| Member | A caller, a source, a member | A yes or a no, and the answers that make it a yes |
| Answer | One event, from any list | The payload rebuilt from the store, each unit with the rows it was read from, the members the answer read with their use, and the request. Where the server left values out of the record, a note explains the marker in their place, and each unit that holds a marker says whether it still holds some values or none |
| Record | | What is waiting to be moved on, the chain head with a way to check the chain, the segments the record is kept in and when new ones start and old ones retire, what has been erased, and who has been reading |

Opening an answer is the only view that shows content:

<img src="../samples/Sample.Tests/DisclosureScreenshotTests.Event.verified.png" border="1" alt="One answer opened in the disclosure explorer: a note that opening it was recorded, who it was sent to and how it ended, the payload rebuilt from the store, and each unit with the rows it was read from">

The member question is answered with a yes or a no first, then a list:

<img src="../samples/Sample.Tests/DisclosureScreenshotTests.Member.verified.png" border="1" alt="The disclosure explorer answering whether a caller was ever sent a sensitive member: yes, and the one answer that returned it">

The current view and its question are kept in the fragment of the page's address, which a browser never sends to the server. So a link can be shared while row keys and caller names stay out of every access log. For the same reason, questions are sent as JSON bodies rather than as query strings. Every time on the page is in UTC, and is typed and shown in one format, so two people reading the same record see the same times.

The explorer's settings, on `ScryDisclosureExplorerOptions`:

| Setting | Default | What it does |
| --- | --- | --- |
| `Route` | `/scry-disclosures` | The sub-path the explorer is served under. `MapScryDisclosureExplorer(route)` sets it alone. |
| `EnableGuard` | Development only | Decides, per request, whether the explorer is reachable at all. It is a window onto everything every caller was ever sent, so it stays shut in production until a host opens it to somebody on purpose. |
| `EnableExport` | Development only | Decides, per request, whether a result may be written out as a file. Separate from `EnableGuard`: a screen shows one event at a time, and an export is every event of a question leaving at once. |
| `EnableErase` | off, everywhere | Decides, per request, whether a row's content may be erased from the explorer. An erasure cannot be taken back, so who may make one is the host's to say. |
| `Reviewer` | the authenticated name | Who is reading the record: what every question is recorded under. Read from the authenticated principal, never from something the browser supplied. A request that names nobody is refused, unless the audit allows anonymous callers. |
| `ExportLimit` | 1,000 | The most events one export writes. An export past it holds the newest that many and says that it was cut short. |

**The guards** each return `404` when they refuse, as the query explorer's do, so a closed explorer looks the same as one that was never mapped. `RequireAuthorization` on the result of `MapScryDisclosureExplorer` applies to every route it mapped.

**Reviewers are recorded.** Each question is appended to the record as a `Review`, through the same sink the answers went through, and the response is written only after that append returns. This is the write-ahead rule, applied to the person reading the audit. A list shows who received what and when, and records only the question. Opening an answer or exporting a result shows content, so it records the events too, and from then on the reviewer is listed among the receivers of those rows. A request with no reviewer is refused, unless the audit allows anonymous callers.

<img src="../samples/Sample.Tests/DisclosureScreenshotTests.Status.verified.png" border="1" alt="The record's own view in the disclosure explorer: how many answers it holds, that nothing is waiting, the chain checked link by link, and each question the reviewer has asked">

**Erase** is an action on the Row view, shown only if `EnableErase` allows it. It asks for the key to be typed again, is recorded as a question before anything is removed, and leaves an `Erasure` record naming the reviewer.

**Export** writes a row's history, a caller's time range, a member's answers or a single answer as CSV or JSON. It includes the content each unit carried, the agent that sent the request for the caller, and the version each row was at, where its source names one. The export is built on the server, so it is not limited to what is on screen. It stops at `ExportLimit` answers, and says so if it does. Every answer it is about to write is named in the record before the first byte of the file is written. A CSV cell that a spreadsheet would read as a formula is written as text, the same rule the query explorer's exporter applies.

**The API** is under `{Route}/api/`: `GET catalog`, `POST rows`, `POST callers`, `POST members`, `GET events/{id}`, `GET status`, `POST verify`, `POST erase`, `POST export`. Every `POST` must be `application/json`, the same rule the query endpoints use against a cross-site form. A request that the browser reports as coming from another site's page is refused, so nothing can be recorded in a reviewer's name that the reviewer did not request. Every response is sent with `Cache-Control: no-store`.

**The content security policy** the page is served under is narrower than the query explorer's, which has an editor to run: `script-src 'self' 'wasm-unsafe-eval'` and the hashes of its own inline scripts, `style-src 'self'`, `connect-src 'self'`, `frame-ancestors 'none'`, `form-action 'none'`. Whatever the page displays cannot be sent anywhere else.

**Where it runs.** On a host that serves queries, with the audit configured through `AddScry`, or on an admin application apart from the serving nodes, with no model: see [A host with no model](#a-host-with-no-model). Either way it records its questions through the store the serving nodes record to. How the page is built is in [internals](disclosure-audit-internals.md#how-the-explorer-is-built).
