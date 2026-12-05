# Disclosure audit

The [audit hook](observability.md#the-audit-hook) records what a caller requested: the request, its outcome and a row count. It does not record what the server sent back. The disclosure audit does. It is an opt-in, durable, deduplicated and queryable record of every piece of data the server hands to a caller.

The threat model is the one in [Security model](security.md): the client is hostile and under the user's control. So "disclosed" means whatever left the server in a response, not what a screen displayed. Anything returned to a client is treated as seen by that caller.

The store answers three questions, each with an index lookup:

1. Which callers received row X of source S, when, and which version of it?
2. What did caller U receive between T1 and T2? The response content can be rebuilt from the store.
3. Did caller U ever receive member M of any row of S?

<img src="../samples/Sample.Tests/DisclosureScreenshotTests.Row.verified.png" border="1" alt="The disclosure explorer answering who received one employee's row: two callers, the members each answer sent with the sensitive one flagged, the version of the row each was sent, and the reviewer who has since opened one of those answers">


## Turning it on

The audit stays off until the host gives it a place to record to, called a sink. The sink is the one seam every store implements:

<!-- snippet: disclosureSink -->
<a id='snippet-disclosureSink'></a>
```cs
public interface IScryDisclosureSink
{
    /// <summary>Accepts a batch, blocking until it is durable. What the blocking processor surface calls.</summary>
    void Append(ScryDisclosureBatch batch);

    /// <summary>Accepts a batch, completing once it is durable. What the endpoints call.</summary>
    ValueTask AppendAsync(ScryDisclosureBatch batch, Cancel cancel);
}
```
<sup><a href='/src/Scry.Server/IScryDisclosureSink.cs#L24-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-disclosureSink' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`UseDisclosureAudit` takes a sink and turns the audit on. Scry ships three sinks:

- `ScryMemoryDisclosureStore`, for tests, and for a host whose record can be lost when the process ends.
- `ScryDisclosureJournal`, which puts a write-ahead file in front of any other sink.
- The SQL Server store, in `Scry.Server.Disclosure.SqlServer`.

The bundled `Sample.DisclosureServer` keeps its record in SQL Server, in the application's own database:

<!-- snippet: sampleDisclosureAudit -->
<a id='snippet-sampleDisclosureAudit'></a>
```cs
services
    .AddScry<SampleContext>(_ =>
    {
        // What the model needs before any server will start: see Sample.WebServer.
        _.AddPocoSource(_ => Holiday.Seed());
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
        // here, as Sample.WebServer does with Delta — and then keeps the record in a database
        // of its own: Delta reads the database's log position, which every answer recorded
        // beside the rows would move, so no recorded answer would ever be found unchanged.
        _.QueryFreshness = (_, _) => new(started);

        // Whose cache an answer belongs in: the caller's, since what is sent depends on who asks.
        _.CacheScope = _ => _.User.Identity?.Name;
    });
```
<sup><a href='/samples/Sample.DisclosureServer/Program.cs#L52-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleDisclosureAudit' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Turning the audit on changes four things about a server. Each one stops the server from doing something the record could not account for:

- **An answer is not sent unless the sink accepts it.** See [the write-ahead guarantee](#fail-closed-the-write-ahead-guarantee).
- **A recorded response is sent with `Cache-Control: no-store`**, unless the caller can check whether it is still current. In that case each check is recorded. See [Caching](#caching).
- **Every answer is recorded under a caller**, and an answer with no caller is refused. See [Who the caller is](#who-the-caller-is).
- **Every source needs a way to identify its rows.** For an entity, the primary key comes from the model. A view, a list supplied from memory, or a table mapped with no key has none. The server refuses to start until the host either gives each of these a key with `Key<T>`, or declares with `Unkeyed<T>` that it has none. See [Key capture](#key-capture).

The audit's settings:

<!-- snippet: disclosureOptions -->
<a id='snippet-disclosureOptions'></a>
```cs
public sealed class ScryDisclosureOptions
{
    /// <summary>
    /// Who is asking, for a call whose transport did not say. The HTTP endpoints, the hub and MCP all
    /// say, with <see cref="ScryOptions.Caller"/>; this answers for a transport of a host's own
    /// calling the processor directly. Null, the default, reads the current request's caller through
    /// <c>IHttpContextAccessor</c> where there is one.
    /// </summary>
    /// <remarks>
    /// Read from the authenticated principal, never from something the caller supplied: this is the
    /// name every answer is recorded under.
    /// </remarks>
    public Func<IServiceProvider, string?>? Caller { get; set; }

    /// <summary>
    /// What is asking on the caller's behalf, where something is: the application a token was issued
    /// to, the agent a person is using over MCP. Recorded beside the caller on every answer, so the
    /// record says both who received it and what asked for it. Null, the default, records nothing:
    /// the caller is taken to be asking for themselves.
    /// </summary>
    /// <remarks>
    /// Read from what authenticated the request, never from something the client supplied: a
    /// token's client claim (<c>azp</c>, <c>client_id</c>) is the usual source. The current request
    /// is reached through <c>IHttpContextAccessor</c>.
    /// </remarks>
    public Func<IServiceProvider, string?>? Agent { get; set; }

    /// <summary>
    /// Whether an answer may be recorded with no caller. Off by default: an answer nobody can be
    /// named as having received is refused rather than sent, since "who received this" is the
    /// question the record exists to answer.
    /// </summary>
    public bool AllowAnonymous { get; set; }

    /// <summary>
    /// A key that makes every address an HMAC-SHA-256 rather than a plain SHA-256. Null, the
    /// default, leaves them plain.
    /// </summary>
    /// <remarks>
    /// An address stays in the record after the content it names has been erased, and a plain hash
    /// of a value with few possibilities — a status, a yes or a no — can be confirmed by guessing.
    /// Under a key it cannot, by anyone who lacks the key. Changing the key starts addresses afresh:
    /// content recorded under the old one is not recognised as the same.
    /// </remarks>
    public byte[]? AddressKey { get; set; }

    /// <summary>
    /// Whether binary values — an attachment's bytes, a <c>byte[]</c> member — are kept, rather than
    /// recorded by digest and length alone. Off by default.
    /// </summary>
    public bool StoreBinaryContent { get; set; }

    /// <summary>
    /// How much of a stream is held back while the record of it is accepted, in bytes. Default 16,384.
    /// A stream is released a chunk at a time, each only once the sink holds it; zero makes every row
    /// a chunk of its own.
    /// </summary>
    public int StreamChunkBytes { get; set; } = 16 * 1024;

    /// <summary>
    /// How many queries asked by URL the server remembers the record of, which is what a <c>304</c>
    /// for one is recorded from. Default 4096. Past it all are forgotten, and a forgotten query is
    /// answered in full the next time it is asked about. Zero remembers none, so no caller is told
    /// that the copy it holds still stands.
    /// </summary>
    public int RememberedQueries { get; set; } = 4096;

    /// <summary>What this node is recorded as. The machine's name by default.</summary>
    public string Node { get; set; } = Environment.MachineName;

    /// <summary>The clock events are timed by. The system's by default.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;
```
<sup><a href='/src/Scry.Server/ScryDisclosureOptions.cs#L8-L81' title='Snippet source file'>snippet source</a> | <a href='#snippet-disclosureOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

When the audit is off, it costs one null check at each point where a capture would be made. No hidden columns are read and nothing is hashed.


## Decisions at a glance

| Topic | Decision |
| --- | --- |
| Capture point | In `ScryProcessor` and below (`ResponseWriter`, `QueryExecutor`), from the typed projected rows. No tee of the HTTP body, no reparsing of JSON, no wire change, no change to the generator or the schema stamp. |
| Unit of content | One projected row (or scalar, receipt, attachment digest) in canonical form, addressed by SHA-256 (HMAC-SHA-256 when a host key is set), stored once. |
| Row identity | Hidden trailing key slots on the projection plan, the same mechanism keyset paging relies on. Read from the database, never serialised. |
| Guarantee | Write-ahead: no byte of recorded content is released to a transport until the sink has accepted the record that describes it. It never under-records. Over-records are bounded and marked. |
| Durable accept | `IScryDisclosureSink`. Shipped: an in-memory store, a local journal file, and a SQL Server store whose accept is one row in an outbox table. |
| Caching | A recorded response is `no-store`, except the answer to a query sent as a URL to a server with `QueryFreshness` set. The caller's own cache may keep that one, but must revalidate it before each reuse. The `304` the server returns is recorded as a confirmation before it is sent. |
| Caller | Required. A disclosure with no caller is refused unless `AllowAnonymous` is set. |
| Erasure | Content is kept in a separate table that rows can be deleted from. The append-only tables hold only addresses. An optional HMAC key stops a leftover address from being confirmed by guessing. Crypto-shredding is designed but deferred. |
| UI | A Blazor WASM app embedded in a server package, over the reader seam, so it works on any store. Erase and export each have their own guard. |
| Reviewers | Looking at the store is a disclosure. Every question a reviewer asks is recorded through the same sink before it is answered. |


## What counts as a disclosure

A disclosure is content the processor hands to a transport for a caller. "Sent" means *released to the transport*. The processor cannot observe a socket, so a response the client never finished reading is still recorded, which errs on the safe side. There is one record per *answer*, not per request: a batch records one event per entry, and a live query one event per answer it sent.


## The disclosure surface

Every path below goes through `ScryProcessor`, so HTTP, the SignalR hub, MCP and any transport a host writes itself are all recorded the same way.

| Surface | What is recorded |
| --- | --- |
| List | The event, one unit per row, the row each unit was read from, the shape |
| Page | The same. The cursor is sealed (AES-GCM) and is not content |
| Single (`First`, `Single`, `Last`) | One unit or none. A null payload is an event with no units |
| Scalar and aggregates | One scalar unit and the request, with the members it read marked `Read` or `Aggregated`. No row identity |
| The public `Execute`, and the envelope returned to a drifted client | The same as for the shape it returns, from the same canonical bytes |
| Streamed rows | A begin record before the first row, the rows a chunk at a time, and a close with the count released. An early end records only the rows released |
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


## What host code sends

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

`AddScry` registers `ScryExternalDisclosures` when the audit is on. A worker with no model, such as one that handles commands for the serving nodes, gets it from `AddScryDisclosureRecord` (or `AddSqlServerDisclosureRecord`). Pass it the same settings, so that it makes addresses with the same key. Nothing checks a source name or a key against a model, since the worker may not have one. So a row matches the same row recorded by a query only if its source has the wire name that a query of it is recorded under (the name at the top of its hierarchy), and its key values have the key members' own types.


## The record

```mermaid
flowchart LR
    row["row written"] --> capture["capture<br/><i>per call: canonicalise, hash,<br/>collect the rows it was read from</i>"]
    capture --> append["IScryDisclosureSink.Append<br/><i>returns only once the batch is durable</i>"]

    subgraph stores["stores"]
        memory["ScryMemoryDisclosureStore<br/><i>tests, small hosts</i>"]
        journal["ScryDisclosureJournal<br/><i>a local write-ahead file,<br/>shipped in the background</i>"]
        outbox["SQL outbox table"]
    end

    append --> memory
    append --> journal
    append --> outbox
    journal --> anySink["any sink"]
    outbox --> mover["mover"] --> segments["segments of tables<br/>+ the chain"]

    capture --> reader["IScryDisclosureReader<br/><i>the three questions</i>"]
    reader --> explorer["Scry.Server.Disclosure.Explorer"] --> ui["Scry.Disclosure.Ui<br/><i>browser</i>"]
```

| Record | Fields |
| --- | --- |
| Event (begin) | `Id` (a version 7 GUID), `At`, `Caller`, `Kind` (List, Page, Single, Scalar, Stream, Attachment, CommandReceipt, Capabilities, Schema, SqlPreview, Denial, External, Refusal), `Subscribed`, `Delivery` (Sent, Confirmed), `Source`, `Request` (an address), `Shape` (an address), `Sensitive`, `Stamp`, `Correlation`, `Node`, `ContentType` |
| Unit | `EventId`, `Ordinal`, `Content` (an address) |
| Entity ref | `EventId`, `Ordinal`, `Slot`, `Source`, `Key` (canonical), `Via` (a navigation path, a join's side, the row a command was sent against, or a row its result was made from) |
| Shape | An addressed descriptor: the members the query read, each with what the query did with it. Which member of the answer each one became is in the request, which is stored alongside it |
| Field | `Shape`, `Source`, `Member` (a path from the row, as `Address.City`), `Use` (Returned, Aggregated, Read, Traversed, Capability), `Sensitive` |
| Content | `Address`, `Kind` (row, scalar, request, receipt, capabilities, schema, sql, bytes, parameters, left out, external, refusal), `Length`, `Bytes` (absent for a unit recorded by digest alone) |
| Close (end) | `EventId`, `Outcome` (Released, Truncated, Canceled, Failed, Retracted), `Units` released, `Response` (an address over the ordered unit addresses) |
| Review | `Id`, `At`, `Reviewer`, `Question` (Row, Caller, Member, Event, Export, Status, Verify, Erase), `Parameters` (an address), `Results` (a count), `Events` (the events whose content was shown or exported), `Node` |
| Erasure | `At`, `By`, `Source`, `Key`, `Units` removed |

A buffered response is recorded as one batch that holds the begin, the units and the close. A stream is several batches under one event id. Events refer to content only by address, and content is stored once. `ScryDisclosureBatch.Serialize` and `Deserialize` give every sink one binary format, as `ScryChange.Serialize` and `TryParse` do for a backplane. The journal file and the outbox column both store batches in that format.

The record is read through one interface, which a store implements alongside its sink:

<!-- snippet: disclosureReader -->
<a id='snippet-disclosureReader'></a>
```cs
public interface IScryDisclosureReader
{
    /// <summary>
    /// Who received a row: every release of a unit read from it, and every reviewer who has since
    /// opened an event that released one. An event that carried the row in several units is listed
    /// once for each, in the order they were sent.
    /// </summary>
    /// <param name="source">
    /// The row's source, by the wire name of the top of its hierarchy: the name
    /// <see cref="ScryDisclosureEntity.Source"/> records it under.
    /// </param>
    /// <param name="key">The row's primary-key values, in the key's own order.</param>
    /// <param name="from">The earliest time to answer for, or null for no bound.</param>
    /// <param name="to">The latest time to answer for, or null for no bound.</param>
    /// <param name="after">Where an earlier listing left off, or null to start at the newest.</param>
    /// <param name="cancel">Stops the listing.</param>
    IAsyncEnumerable<ScryRowDisclosure> ReceiversOf(
        string source,
        IReadOnlyList<object?> key,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        ScryDisclosureCursor? after = null,
        Cancel cancel = default);

    /// <summary>
    /// What a caller received in a range of time: the events and how each ended, without their
    /// content. An event that was withdrawn before anything of it left is not among them.
    /// </summary>
    /// <param name="caller">Who received them. Null asks for the answers recorded against nobody.</param>
    /// <param name="from">The earliest time to answer for.</param>
    /// <param name="to">The latest time to answer for.</param>
    /// <param name="after">Where an earlier listing left off, or null to start at the newest.</param>
    /// <param name="cancel">Stops the listing.</param>
    IAsyncEnumerable<ScryDisclosureEntry> ReceivedBy(
        string? caller,
        DateTimeOffset from,
        DateTimeOffset to,
        ScryDisclosureCursor? after = null,
        Cancel cancel = default);

    /// <summary>
    /// The events in which a caller was returned a member of a source, for at least one row. Empty
    /// means it never was.
    /// </summary>
    IAsyncEnumerable<ScryDisclosureEntry> MemberReceivedBy(
        string? caller,
        string source,
        string member,
        ScryDisclosureCursor? after = null,
        Cancel cancel = default);

    /// <summary>
    /// One event with everything recorded under it, content included, or null where the store holds
    /// no such event.
    /// </summary>
    ValueTask<ScryDisclosedResponse?> Reconstruct(Guid eventId, Cancel cancel = default);

    /// <summary>
    /// One piece of content by its address, or null where the store never held anything under it. What
    /// a binary value named in a row was: a row carries such a value's address and length, and the
    /// bytes are here where the store kept them.
    /// </summary>
    ValueTask<ScryDisclosureContent?> Content(ScryDisclosureAddress address, Cancel cancel = default);

    /// <summary>
    /// What a shape's address names: the members every answer of that shape read, each with what was
    /// done with it, or null where the store holds no shape under it. How a listing says which
    /// members an event returned without rebuilding the event.
    /// </summary>
    ValueTask<ScryDisclosureShape?> Shape(ScryDisclosureAddress address, Cancel cancel = default);

    /// <summary>
    /// The sources and members the store has recorded anything about: what a screen offers to ask
    /// about, without needing the schema.
    /// </summary>
    ValueTask<ScryDisclosureCatalog> Catalog(Cancel cancel = default);

    /// <summary>The questions reviewers have asked, newest first.</summary>
    IAsyncEnumerable<ScryDisclosureReview> Reviews(ScryDisclosureCursor? after = null, Cancel cancel = default);
}
```
<sup><a href='/src/Scry.Server/IScryDisclosureReader.cs#L13-L94' title='Snippet source file'>snippet source</a> | <a href='#snippet-disclosureReader' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

How each question is answered:

- **Who received a row** looks up the entity refs by source and key. They lead to the events (caller, time) and to the unit addresses (the version disclosed, meaning what was sent of the row), cut off at the close record's `Units`. Reviewers who opened or exported one of those events are included too, marked as reviewers. An event that carried the row in several units is listed once per unit, and a review is listed once per event it showed the row in. `ScryDisclosureCursor.After` resumes a listing from any of these entries, because the cursor names the unit and the event as well as the time and id.
- **Which version of a row** was sent is the address of what was sent of it, unless the host names a member that holds the row's version, such as a `rowversion` column or a revision number: `Version<T>(_ => _.RowVersion)`. That member is read alongside the key, never sent, and recorded on every row a unit was read from (`ScryDisclosureEntity.Version`, `ScryRowDisclosure.Version`). Comparing addresses only works for two releases that sent the same members of a row. Comparing versions works for any two, whatever was projected.
- **What a caller received** looks up the events by caller and time. `Reconstruct` then reads the request, the shape and the units in order, with their content.
- **Whether a caller received a member** looks for that caller's events whose shape has the member with the use `Returned`, and that released at least one row of that source (or at least one unit, if the source has no key).

Two smaller seams sit alongside the reader, and a store may implement either: `IScryDisclosureEraser` and `IScryDisclosureStatus`. A store that keeps its own evidence that the record has not changed exposes it through `IScryDisclosureVerifier`. When a store is passed to `UseDisclosureAudit` as the sink, it is also registered as each of the reader, eraser, status and verifier interfaces it implements, so any code that reads the record finds them in the host's services.


## Canonicalisation

1. **A row** is the UTF-8 JSON object the response writer produces for it: members in projection order, camel-cased names, enums by name, numbers and strings as `ScryJson.Options` writes them, and no insignificant whitespace. This is the same object the wire carries, so a row from a plan with no `byte[]` leaf is written once: into a scratch buffer, where it is hashed, and then copied into the response. A row from a plan with a `byte[]` leaf is written twice: first in a canonical form that writes each binary value's digest, then in the form the wire needs. The same applies to a row from a plan with a value [left out of the record](#leaving-a-member-out): its canonical form has a marker in place of that value.
2. **A `byte[]` value**, inline base64 or `[BinaryTransfer]`, is replaced in the canonical row by `{"$bytes":"<address>","length":n}`. So the row does not depend on the transfer encoding, and large values do not enter the store. The bytes are stored as content of their own only if `StoreBinaryContent` is set.
3. **A scalar** is its JSON value. **A request** is its wire JSON. **A receipt, capabilities and a schema** are their wire JSON. **SQL** is its UTF-8 text.
4. **An address** is `SHA-256(kind ‖ bytes)`, or `HMAC-SHA-256(AddressKey, kind ‖ bytes)` if a key is set. The kind byte keeps the domains apart. An address is 32 bytes, stored raw, and written as 43 characters of base64url.
5. **A row key** is the JSON array of the primary-key values, in the key's own property order (`[5]`, `["A",7]`), each written the way a response writes a value of that type. `ScryDisclosureEntity.KeyOf` produces the same text from the key values used to look up a row.
6. **Deliberately not canonicalised:** member order and aliases. Two projections of one row are two units, because two different things were sent. Identical bytes share one content entry whatever row they came from, and the entity refs keep the rows apart.


## Key capture

A projection often leaves out the primary key, but the record must say which row was sent without changing what the client receives. So the projection plan carries extra trailing slots, after the slots the response is written from and after a page's cursor keys. Each row a unit was read from gets a descriptor: its source, how it was reached, and its key members. Both response writers ignore trailing slots, which keyset paging already relies on.

- Keys come from the EF model's primary key, read through its properties, not through the allow-list. So a `[QueryIgnore]`d key is still captured, and still never sent. A key held in an EF shadow property counts as no key, as it does for the denied-row probe and for a policied navigation.
- The EF model decides whether a type has a key: the schema still treats a type mapped with a fluent `HasNoKey` as an entity. So the startup check for an unkeyed source runs against the EF model.
- A key is read only for a path rooted at the row. A key read inside a subquery's element belongs to no row of the result.
- An attachment's key and a command's key are put into the key's own property order before being recorded, so a composite key matches the one a query recorded.
- A reference navigation's key is read through the same rewrite as member reads, so a target hidden by a policy gives null and no entity ref. So does one hidden from the caller by a [masked](masking.md) navigation, whose values were sent as nulls. Rows filtered out by a root policy never reach a writer at all.
- The source recorded is the wire name of the topmost opted-in type in the hierarchy, so a row read as `Vehicle` and looked up as `Asset` is the same row. An owned or complex type is part of its owner's row and gets no ref of its own.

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


## The field-level record

Every member a query reads is recorded with the source it belongs to, its path from the row, what the query did with it, and whether the model marks it `[Sensitive]`. A member of a complex type is recorded against the entity that holds it (`Employee`, `Address.City`). A path that crosses into another source is recorded as a step on the first source and a member of the second. Every type in a hierarchy is recorded under its topmost source. The use depends on where the member appears: `Returned` inside a projection, `Aggregated` inside an aggregate or a subquery, `Read` in a predicate, an ordering, a grouping or a join key, and `Traversed` for a navigation step.

Four kinds of read need special handling:

- **A group key named in a grouped projection or a `HAVING`** is also recorded as `Returned` when the key is projected.
- **A fold** takes its use from where it appears. When it is folded into something returned, the members it read are `Aggregated`, and so is the collection it folded. When it is folded into a filter, they are `Read`, like everything in a filter.
- **Members the server reads for itself**, such as a page's cursor keys and the key slots [described in the previous section](#key-capture), are not recorded as reads by the query. They are read, never returned.
- **A capability** is recorded as itself, with the use `Capability`. Its value is the row condition of the command's or capability's policy, an expression written by the host that may depend on members the caller cannot otherwise read. The members that condition reads are not walked.

The result is the shape, which is addressed and stored once per distinct query shape. `Read` members are kept because a filter on a member is an inference channel even when none of its values are returned.


## Fail closed: the write-ahead guarantee

**The guarantee.** Scry releases recorded content to a transport only after `IScryDisclosureSink.Append` has returned for the batch that describes it. An accepted batch is only as durable as the sink.

- **Under-recording is impossible**, short of the sink losing accepted data.
- **Over-recording is bounded and marked.** A record can exist for content that never arrived: the client disconnected, a later step failed (an auditor threw, for example), or the process died between the accept and the write. If the process survives, the close record says how many units were released, or a `Retracted` close withdraws the event. If it dies, at most one response or one stream chunk is over-recorded, and an event with no close record is read as "may have been sent".
- **An event can carry two close records.** An answer is closed as `Released` once the sink holds all of it, which happens before the last step that can still fail the request. If that step does fail, a second close records what actually left the server: `Retracted` if nothing had, or `Truncated` with the count if part of it had already been drained. The close written last is the one that counts.
- **If the sink refuses a batch or cannot be reached, the response fails**: with a `500` if the response has not started, or with truncation, an error marker or an `error` event if it has.

| Path | The accept happens | Then |
| --- | --- | --- |
| Buffered query (HTTP, hub, MCP, a batch entry) | After the whole envelope is written, and before the query is audited as succeeded | The transport writes the bytes |
| A response past `ResponseSpillThreshold` | Also before each part of it is drained to the transport | The drained bytes are sent |
| Stream | Begin before the first row; each chunk before its rows are yielded; the close when the read finishes or is abandoned | A chunk closes at `StreamChunkBytes` (zero makes every row a chunk) or at the end |
| Live query | Only when the answer has changed, before it is yielded | The frame is passed on to the transport |
| Attachment, receipt, capabilities, schema, SQL preview, denial | Before the result is returned, yielded or rethrown | |

For a stream, the order is:

```mermaid
sequenceDiagram
    participant Processor as ScryProcessor
    participant Sink as IScryDisclosureSink
    participant Transport
    participant Auditor as IScryAuditor

    Processor->>Sink: Append the begin record
    Sink-->>Processor: durable
    loop each chunk of rows
        Processor->>Sink: Append the chunk's units
        Sink-->>Processor: durable
        Processor->>Transport: the chunk's rows
    end
    Processor->>Sink: Append the close, with the count released
    Sink-->>Processor: durable
    Processor->>Auditor: the audit entry, with the event's id
    Note over Processor,Sink: if Append throws, nothing more is sent<br/>and the response fails
```

**Order relative to the auditors:** disclosure first, then `IScryAuditor`. So a failed accept is audited as `Failed`, which matches what the caller saw. `ScryAuditEntry.Disclosure` holds the event's id, or null when nothing was sent. So the audit entry also shows whether a live query's run was sent.

**Streams.** Rows are held back until their chunk is accepted. When the read ends early (`MaxStreamRows`, a budget refusal, a provider fault), the rows already held are accepted and yielded first, and then the failure is rethrown. So the same rows come before the error marker as with the audit off. Rows are delivered in bursts of one chunk, but their order and content are unchanged.

**Three smaller rules.**

- **A drifted client's envelope** is written before the accept, so a `MaxResponseBytes` refusal cannot come after an accept.
- **A sink that throws `OperationCanceledException`** when the request was not cancelled has failed, and is not treated as a cancellation. Otherwise it would be recorded as `Canceled`, and would abandon a batch whose earlier entries had already been accepted.
- **An audit that is configured but has no sink** throws. A processor built by hand never ran the startup checks, so the sink is resolved on first use, and a missing sink is never treated as "off".


## The stores

### In memory

`ScryMemoryDisclosureStore` is the sink, the reader, the eraser and the status over the batches it has been given. Accepting a batch is a copy under a lock, so an accepted batch lasts only as long as this process's memory. The tests run against it, and it is the plainest definition of what a store keeps: the SQL Server store's tests record the same answers to both stores and assert that both return the same results.

### A local journal

`UseJournal` puts a file on the local machine in front of whichever sink the audit records to. An accept then becomes an append to a segment file and an `fsync`. One writer does this for every answer waiting at that moment, so answers that arrive together share one flush, and the request path waits on a local disk rather than on the store.

<!-- snippet: disclosureJournalOptions -->
<a id='snippet-disclosureJournalOptions'></a>
```cs
public sealed class ScryDisclosureJournalOptions
{
    /// <summary>
    /// The most the journal may hold that the sink behind it has not accepted, in bytes. Default
    /// 1,073,741,824 (1 GiB). Past it nothing more is accepted, so answers fail rather than pile up
    /// on a disk that will fill: a store that has been unreachable that long is an outage to be told
    /// about, not one to be absorbed.
    /// </summary>
    public long MaxBytes { get; set; } = 1L << 30;

    /// <summary>
    /// How large a segment file grows before the next is started, in bytes. Default 8,388,608
    /// (8 MiB). A segment is removed once everything in it has been shipped, so this is also about
    /// how much disk a journal that is keeping up occupies.
    /// </summary>
    public int SegmentBytes { get; set; } = 8 << 20;

    /// <summary>
    /// How long the shipper waits before asking again a sink that refused. Default one second,
    /// doubling with each refusal up to <see cref="MaxRetryDelay"/>.
    /// </summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest the shipper waits between attempts. Default thirty seconds.</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long closing the journal waits for the sink behind to accept what is left. Default five
    /// seconds. What is not accepted by then stays on disk for the next process to ship.
    /// </summary>
    public TimeSpan DrainTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The clock groups are timed by, and the shipper waits by. The system's by default.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;
}
```
<sup><a href='/src/Scry.Server/ScryDisclosureJournal.cs#L1220-L1256' title='Snippet source file'>snippet source</a> | <a href='#snippet-disclosureJournalOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each group is written with its length and a checksum, and is durable before the next group is written. A background shipper forwards batches, in order, to the sink behind the journal, and advances a checkpoint. On recovery, a damaged group at the very end of the last segment is treated as a write the crash cut short, and is dropped: nothing in it was acknowledged. A damaged group anywhere else stops the journal from starting. Delivery to the sink behind is at-least-once, and every sink is idempotent on `(EventId, Sequence)`. A byte budget limits the backlog: past it, appends fail and responses fail closed. A failed write or flush breaks the journal until the process restarts, because it is then unknown what reached the disk.

Each process has one directory, held by a lock file. The journal survives a crash and a restart. It does **not** survive losing the disk before its batches are shipped, so a container needs a persistent volume. Until a batch is shipped, its content sits unencrypted in that directory, so the directory needs the same protection as the store.

### SQL Server

`Scry.Server.Disclosure.SqlServer` depends only on `Microsoft.Data.SqlClient`. On the request path, recording an answer is one parameterised command. It supports SQL Server 2017 and later, and Azure SQL: the newest feature its statements use is `STRING_AGG`. Ledger tables, which hold the chain, are the one part that needs more, and the store does without them if the server does not support them.

<!-- snippet: useSqlServerDisclosureAudit -->
<a id='snippet-useSqlServerDisclosureAudit'></a>
```cs
/// <summary>
/// Turns the disclosure audit on and keeps it in SQL Server: every answer is accepted into an
/// outbox table in <paramref name="connectionString"/>'s database before it is sent.
/// </summary>
/// <param name="options">The server's options.</param>
/// <param name="connectionString">
/// The database to keep the record in. The application's own is the usual choice, since an
/// answer then waits on nothing the request did not already depend on.
/// </param>
/// <param name="store">The schema the tables live in, whether to create them, and how long to wait.</param>
/// <param name="configure">The audit's own settings: who the caller is, the address key, a journal.</param>
public static ScryOptions UseSqlServerDisclosureAudit(
    this ScryOptions options,
    string connectionString,
    Action<ScrySqlServerDisclosureOptions>? store = null,
    Action<ScryDisclosureOptions>? configure = null)
{
    var settings = new ScrySqlServerDisclosureOptions
    {
        ConnectionString = connectionString
    };
    store?.Invoke(settings);

    // Made here rather than by the container, so that a processor built by hand — which has no
    // container — records through the same store one built by AddScry does. It holds no
    // connection until it is used.
    var kept = new ScrySqlServerDisclosureStore(settings);
    options.UseDisclosureAudit(
        _ => _.GetService<ScrySqlServerDisclosureStore>() ?? kept,
        services =>
        {
            // The store is the sink, and also what reads the record back, erases from it and
            // says how it stands: whatever asks the container for any of those is handed it.
            services.TryAddSingleton(kept);
            services.TryAddSingleton<IScryDisclosureReader>(kept);
            services.TryAddSingleton<IScryDisclosureEraser>(kept);
            services.TryAddSingleton<IScryDisclosureStatus>(kept);

            services.TryAddSingleton<IScryDisclosureVerifier>(kept);

            services.AddHostedService(_ => new DisclosureDrainHost(kept));
        },
        configure);
    return options;
}
```
<sup><a href='/src/Scry.Server.Disclosure.SqlServer/ScrySqlServerDisclosureExtensions.cs#L6-L52' title='Snippet source file'>snippet source</a> | <a href='#snippet-useSqlServerDisclosureAudit' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An accept is one committed `INSERT` of the serialized batch into an outbox table, which is unique on `(EventId, Sequence)`. In the application's own database, this adds no new dependency to the request path, and it survives the loss of the node. Accepted batches are then moved, a step behind the answers, into the tables the record is read from.

- **Kept in segments, the way a log is kept in files.** Each segment is its own schema (`scry_000001` onwards) that holds every table of the record: `DisclosureBatch` (every batch the record has received, and each one's link in the chain), `DisclosureEvent`, `DisclosureClose`, `DisclosureUnit`, `DisclosureEntity`, `DisclosureRun`, `DisclosureRunUnit`, `DisclosureRunEntity`, `DisclosureManifest`, `DisclosureManifestRun`, `DisclosureAnswer`, `DisclosureReceipt`, `DisclosureShape`, `DisclosureField`, `DisclosureReview`, `DisclosureReviewEvent`, `DisclosureErasure`, `DisclosureContent` and `DisclosureSource`. Only one segment is written to at a time. A new one is started when something is about to be recorded and the current segment has reached the age `RollAfter` or the size `RollAtBytes`, or when `RollAsync` is called. With neither setting, there is one segment forever. Rows are only ever added to these tables, apart from the content an erasure removes. They are plain tables, because a segment must be something that can be dropped.
- **Read as one record.** The store's own schema has a view of each table across every segment, and every question is run against those views. So an answer in the oldest segment is found the same way as one in the newest. A question with no time span costs one seek per kept segment, which [adds up](performance.md#asking-the-record). A question with a time span is run only against the segments that overlap it.
- **An answer stays in one segment.** A later part of an answer is put in the segment the answer began in, so the whole answer is in one segment and is retired with it. If that segment is being retired when a later part arrives, the part goes to the segment currently being written to instead, filed under the time it was accepted. As long as the answer's own segment is kept, the answer is still read whole: its receivers, its listing and its reconstruction find the part and the close where they went.
- **A shape or a piece of content can be in another segment.** Sometimes a segment holds only the address of a shape or a piece of content. Examples are the shape a `304` names, which the answer it confirms carried, and bytes that were erased and have since been sent again, or that were recorded by digest and carried later. Such a shape or piece of content is read from whichever segment holds it, as it is when looked up by its address.
- **The oldest segment is retired when there are more than `Keep` segments, or once it is `KeepFor` old.** A segment's age is counted from its last answer, so an answer is kept for at least `KeepFor`, and at most `KeepFor` plus one segment's span. Setting `RollAfter` to a fraction of `KeepFor` keeps that difference small. The segment being written to is never retired. A segment is marked for retirement first, and nothing more is written to it after that. If `Retire` is set, the segment is passed to it as an archive of every batch it was made from, in chain order, each with its shape and its content. That is the format every sink accepts, so the copy can be loaded into another store and asked the same questions. Then the segment's tables are dropped, along with any content it kept outside the database that was not also sent in another segment. If `Retire` throws, the segment stays, and is passed on again the next time the record is moved on. Once a segment is retired, what it held can no longer be queried. With `Keep` and `KeepFor` both unset, nothing is ever retired.
- **One set of settings, stored in the record.** The first time a node moves the record, it writes `RollAfter`, `RollAtBytes`, `Keep`, `KeepFor` and whether segments are handed on (to `Retire`) into the record, if they differ from what is already there. Every node that moves the record follows the settings stored in it (`RetentionAsync`). So two nodes with different configurations cannot take turns rolling and retiring by their own settings, and each change is a line in the record. A node with no `Retire` never turns handing on off for the other nodes, and never retires a segment that the record says to hand on. A segment is dropped with a copy, or not at all.
- **Kept forever**: `DisclosureChain`, with a hash for every batch, and `DisclosureSegment`, with a line for each event in a segment's life. Those events are: opened; rolled away from, with the chain's position at that point; being retired; and retired, with how many batches and answers it held, its size, and the time span it covered. Rows are only ever added to these two tables. They are append-only ledger tables if the server supports them, and `LedgerTables` can force that either way. Neither table names a caller, a row or an answer. By default they are the only ledger tables, because a row inserted into a ledger table stays until the database is dropped: a dropped ledger table is renamed and kept, and so is the history of an updatable one.
- **Or the whole record in ledger tables.** `LedgerScope` sets what is kept in ledger tables: `Hashes` (the default) or `Record`. With `Record`, every append-only table in the segment is an append-only ledger table too, and the database itself rejects any change to them. With `Hashes`, the chain reveals a change but does not prevent it. The cost is that nothing in a `Record` store is ever retired: `RollAfter`, `RollAtBytes`, `Keep`, `KeepFor` and `Retire` are rejected, and `RollAsync` throws. Content and the summary of sources stay in plain tables, so an erasure still removes what was sent. On a server without ledger tables, the store refuses to create such a record rather than create it from plain tables. The node that creates a record decides how it is kept, and writes that into the segment log. A node configured differently still accepts what it is given into the outbox, so no answer is refused, but it moves none of it on. And no segment kept in ledger tables is ever recorded as retired.
- **Outside the segments**: `DisclosureOutbox`, which a batch is removed from once it has been moved on, and `IScryDisclosureBlobStore`, for content kept outside the database.
- **An answer sent again adds one row, and one that differs by a row adds little more.** A batch's units are kept as a list, and the list is kept as the runs it is made of. A run averages about thirty units, each with its content's address and the rows it was read from. A run has an address over all of that, and is kept once (`DisclosureRun` and its two tables). A list has an address over its runs, and is kept once as one line per run (`DisclosureManifest`, `DisclosureManifestRun`). Each batch names the list it carried and where in the answer the list starts (`DisclosureAnswer`). So the same thousand rows requested every minute are stored as a thousand unit rows once, plus one row a minute. If one of those rows is changed, added or removed, the result is a new list that shares every run except the one containing the difference. It costs that run's units, plus one line for each of the other runs. The boundaries between runs depend on the units in them, not on their position in the list, so one extra row near the start does not make every later run new. A stream's chunks are lists like any other, so reading a stream again adds one row per chunk. Whichever way the units are kept, the close records how much of an answer was handed on. `DisclosureUnit` and `DisclosureEntity` hold a batch's units as they arrived only when the units' ordinals are not consecutive, which never happens for an answer the server records. Everything that reads units reads the views `DisclosureUnits` and `DisclosureEntities`, which put each unit back in its place. Runs and lists are shared within a segment but not across segments, so the first answers after a new segment starts store their units again.
- **A row's receipts are stored in the order lookups read them.** Runs keep a row once, however many answers carried it. On its own, that would force a lookup of who received the row to find every one of those answers before it could tell which is newest. So each row a unit was read from is also stored once in `DisclosureReceipt`: the row's hash, the time of its answer, the answer and the unit, ordered by those columns, newest first. A page of who received a row is then a seek that stops after one page, and the next page starts where it ended. A time span is a range of the same seek. Reviewers' showings of the row are read alongside the receipts, one page of each, and the two are merged in time order up to the earlier of the two pages' ends, so nothing between them is skipped. Within one review, showings of the row at the same unit of several events are told apart by the event. This is the one table that grows with every row of every answer, rather than only with new content, so it is kept narrow: about 110 bytes a row. For answers that repeat a few large lists, that is most of the record. A page is read in two steps: first the page of receipts from this table alone, then what was sent in them from the tables of each segment the page reaches. Those segments are named in the statement, so the lookups do not touch every segment. The receipts are derived from what is recorded, so they are not in the chain's digest. But the chain check looks up each of a batch's rows in the receipts by its full key, so a deleted receipt shows up as a broken link.
- **No value a caller chose is an index key.** A caller's name, a source, a member and a row's key are stored as text of any length. They are looked up by a SHA-256 of them (`CallerHash`; `RowHash` over the source and the key together; `FieldHash` over the source and the member), then compared with the text itself. So no value is too long to record, and none is truncated to fit. Those columns use a binary collation: a name matches only exactly the same characters, whatever the database's own collation says about case and accents.
- **The mover** takes outbox rows in the order they were accepted, writes the rows the record does not yet have in one transaction, and deletes exactly the outbox rows it read. Only one mover runs at a time across all nodes, under an application lock that an erasure also takes. A batch is moved exactly once. A batch that arrives again, as a journal's can after a crash, is recognised by `(EventId, Sequence)` and dropped. Content is copied to the content table only if the table does not already hold its bytes, so a row sent a thousand times is written once. A batch that cannot be read back is set aside in the outbox and reported in the store's status, so it cannot hold up batches accepted after it.
- **Reads are a step behind.** Questions are answered from what has been moved on, which lags behind what was accepted by the time one move takes: milliseconds on the node that accepted a batch, and up to `DrainInterval` for a batch another node accepted. The store's status reports how much is waiting. `CatchUpAsync` waits for everything accepted before it was called. `CatchUpBeforeReading` makes every question do the same, for at most `AcceptTimeout`. An answer can then be found as soon as it was given, at the cost of every question waiting for the mover. A host that only reads waits for the nodes that move the record.
- **The chain reveals changes.** Every batch has `Hash = SHA-256(Previous ‖ digest)`. The chain numbers the batches itself, and continues across every segment. `VerifyChainAsync` recomputes each digest from the rows as they are now. This detects a row changed, added or removed under a batch, and a link removed from the chain. A link whose segment was retired has nothing left to recompute from, and is accepted on its position alone. Its digest is what a batch read from an archive of that segment is checked against. Over plain tables, the chain reveals a change but does not prevent one, as a ledger table would. It cannot detect its own end being cut off: for that, keep `ChainHead` somewhere else and look it up with `FindLinkAsync`. `VerifyChainAsync` checks a bounded stretch, for use in a request. `VerifyWholeChainAsync` checks every link, one stretch at a time, and reports its progress, for a job that runs as long as the chain needs. The chain is never shortened: a link is about a hundred bytes, and one is kept for every batch ever recorded.

A segment's life, as its lines in `DisclosureSegment` record it:

```mermaid
flowchart LR
    opened["opened<br/>and written to"] -- "RollAfter, RollAtBytes<br/>or RollAsync" --> rolled["rolled away from"]
    rolled -- "more than Keep segments,<br/>or KeepFor old" --> retiring["being retired"]
    retiring -- "Retire throws" --> retiring
    retiring -- "handed to Retire, if set" --> retired["retired<br/>its tables dropped"]
```

A store whose `LedgerScope` is `Record` never rolls, so it keeps one segment and writes to it forever.

<!-- snippet: sqlServerDisclosureOptions -->
<a id='snippet-sqlServerDisclosureOptions'></a>
```cs
public sealed class ScrySqlServerDisclosureOptions
{
    /// <summary>
    /// The database the record is kept in. The application's own is the usual choice: an answer is
    /// then accepted by a database the request already depends on, and nothing new can be down.
    /// </summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>The schema the store's tables live in. Default <c>scry</c>.</summary>
    public string Schema { get; set; } = "scry";

    /// <summary>
    /// Whether the store makes its schema and tables where they are missing, the first time it is
    /// used. On by default. Off, they are a deployment's to create, from
    /// <see cref="ScrySqlServerDisclosureStore.Script"/>, and the login the server runs as needs no
    /// right to create anything.
    /// </summary>
    public bool CreateTables { get; set; } = true;

    /// <summary>
    /// How long an answer waits for its record to be accepted before it fails instead. Default
    /// fifteen seconds. Opening the connection is bounded by the connection string's own timeout.
    /// </summary>
    public TimeSpan AcceptTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long any other statement may run: a question asked of the record, the store's status, a
    /// round of moving batches on. Default a minute. Apart from <see cref="AcceptTimeout"/>, which is
    /// what an answer waits on and is kept short for that reason; a read of a large record on a busy
    /// server is not something to fail for taking longer.
    /// </summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Whether the chain is kept in append-only ledger tables, which the database itself then refuses
    /// to update or delete from. Null, the default, makes them so where the server has ledger tables
    /// — SQL Server 2022 and Azure SQL — and plain where it does not. True refuses to create them
    /// plain; false always does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The chain is a hash for every batch the record has had, each covering the one before, and is
    /// what shows a change to anything recorded. It is the one part of the record kept for good. The
    /// rest is in plain tables, so that the oldest of it can be dropped: a row put into a ledger
    /// table is there until the database is dropped.
    /// </para>
    /// <para>
    /// Read when the tables are created, and never after: a table is what it was made as.
    /// </para>
    /// </remarks>
    public bool? LedgerTables { get; set; }

    /// <summary>
    /// What is kept in ledger tables: the chain of hashes alone, the default, or the whole record.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ScryDisclosureLedgerScope.Hashes"/> keeps the record in plain tables, so that the
    /// oldest of it can be dropped, and the chain is what shows a change to it. The database does
    /// not refuse one.
    /// </para>
    /// <para>
    /// <see cref="ScryDisclosureLedgerScope.Record"/> keeps every table the record is only ever added
    /// to in ledger tables, and the database refuses any change to them. Nothing but dropping the
    /// database removes a row of them, so such a record is never rolled or retired, and the
    /// settings for that are refused. Content stays in a plain table, so an erasure still removes it.
    /// Needs ledger tables: SQL Server 2022 on, or Azure SQL.
    /// </para>
    /// <para>
    /// Decided by whichever node makes the record, and held by it: a node that moves the record on
    /// and was told otherwise refuses to.
    /// </para>
    /// </remarks>
    public ScryDisclosureLedgerScope LedgerScope { get; set; }

    /// <summary>
    /// How long a segment of the record is written to before a new one is started. Null, the
    /// default, never starts one for its age.
    /// </summary>
    /// <remarks>
    /// The record is kept in segments, as a log is kept in files: one is written to, and the rest are
    /// as they were left. A new one is started when something is about to be recorded and the one
    /// being written to is this old, or <see cref="RollAtBytes"/> large.
    /// <see cref="ScrySqlServerDisclosureStore.RollAsync"/> starts one when asked. Starting one makes
    /// tables, whatever <see cref="CreateTables"/> says.
    /// </remarks>
    public TimeSpan? RollAfter { get; set; }

    /// <summary>
    /// How large a segment of the record grows, in bytes of the database, before a new one is
    /// started. Null, the default, never starts one for its size.
    /// </summary>
    public long? RollAtBytes { get; set; }

    /// <summary>
    /// How many segments are kept. When there are more, the oldest is retired: handed to
    /// <see cref="Retire"/> where that is set, and then dropped. Null, the default, keeps every one.
    /// </summary>
    /// <remarks>
    /// What a retired segment held is gone from the record: who was sent what in it can no longer be
    /// asked. What stays is its links in the chain, which say that it was there and is what a copy
    /// of it can be checked against, and a line saying when it was retired and how much it held.
    /// </remarks>
    public int? Keep { get; set; }

    /// <summary>
    /// How long a segment is kept once nothing more is being written to it, by when the last answer
    /// in it was given. Past it the segment is retired, as one past <see cref="Keep"/> is. Null, the
    /// default, keeps a segment for its age.
    /// </summary>
    /// <remarks>
    /// Retirement is of whole segments, so an answer is kept for at least this long and at most this
    /// long and one segment's span more: set <see cref="RollAfter"/> to a fraction of it to keep the
    /// difference small. The segment being written to is never retired.
    /// </remarks>
    public TimeSpan? KeepFor { get; set; }

    /// <summary>
    /// What is done with a segment before it is dropped: written somewhere else, usually. Null, the
    /// default, drops it and keeps nothing.
    /// </summary>
    /// <remarks>
    /// Called with the segment still in the record and no longer written to. It is dropped only once
    /// this returns. If it throws, the segment stays, and it is called again the next time the record
    /// is moved on, so it may be called for one segment more than once.
    /// </remarks>
    public Func<ScryDisclosureArchive, Cancel, Task>? Retire { get; set; }

    /// <summary>
    /// How often accepted batches are moved from the outbox into the tables a reader reads, where
    /// nothing has prompted it sooner. Default one second. Null leaves it to the host, which calls
    /// <see cref="ScrySqlServerDisclosureStore.DrainAsync"/> itself.
    /// </summary>
    /// <remarks>
    /// A node that accepts a batch moves it at once, so this is how long a batch another node
    /// accepted may wait, and how soon a failed move is tried again.
    /// </remarks>
    public TimeSpan? DrainInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Whether a question waits, before it is answered, until everything accepted before it was asked
    /// has been moved into the record. Off by default: a question is answered from what has been
    /// moved on, which trails what was accepted by the time one move takes.
    /// </summary>
    /// <remarks>
    /// On, a question asked straight after an answer was given finds it, at the cost of every
    /// question waiting on the mover, for as long as <see cref="AcceptTimeout"/> at most.
    /// <see cref="ScrySqlServerDisclosureStore.CatchUpAsync"/> does the same for one question.
    /// </remarks>
    public bool CatchUpBeforeReading { get; set; }

    /// <summary>How many batches are moved in one transaction. Default 200.</summary>
    public int DrainBatches { get; set; } = 200;

    /// <summary>
    /// Where content is kept instead of in the database: object storage, a file share. Null, the
    /// default, keeps it in a table of its own beside the record.
    /// </summary>
    /// <remarks>
    /// Content is the bulk of the record and the part an erasure removes. Kept elsewhere, the
    /// database holds only who was sent what, by address.
    /// </remarks>
    public IScryDisclosureBlobStore? Content { get; set; }

    /// <summary>The clock erasures and checks are timed by. The system's by default.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;
}
```
<sup><a href='/src/Scry.Server.Disclosure.SqlServer/ScrySqlServerDisclosureOptions.cs#L4-L172' title='Snippet source file'>snippet source</a> | <a href='#snippet-sqlServerDisclosureOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The store creates its schema and tables the first time it is used. A deployment that creates its own database objects turns `CreateTables` off and runs `ScrySqlServerDisclosureStore.Script`, which is safe to run any number of times.

Content makes up most of the record, and is the part an erasure removes. It can be kept outside the database:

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


## Caching

A caller that was sent an answer is already recorded as having received it, and reading its own copy again tells it nothing new. Being told that the copy is still current does tell it something: a fact about the data at a later time. So the audit must record each time the server confirms a copy, and must prevent a copy from being reused without the server being asked.

- **A response that cannot be revalidated is not cached by anyone.** These recorded answers are sent with `Cache-Control: no-store`: an answer to a query sent in a request body, any answer from a server without `ScryOptions.QueryFreshness`, and any answer that returns a `[Sensitive]` member.
- **A response that can be revalidated may be cached, but only by the caller.** The answer to a query sent as a URL, on a server with `QueryFreshness` set, is sent with `private, no-cache` and an `ETag`, as it is without the audit. `no-cache` lets the response be stored but forbids reusing it without revalidating, so every reuse is a request.
- **The response to that request is recorded before it is sent.** A `304` writes an event with the earlier answer's kind, source, request and shape, marked `Confirmed`, with no units. It records that this caller was told at this time that the answer to this request is still current. If the sink does not accept the event, the caller is not told, and gets a `500` instead.

A `304` runs no query, so the server has to remember what to record it from. For each query sent as a URL, the server keeps what that query's answer was recorded as. That depends only on the query and the server's settings, so it is the same for every caller. If the server has nothing remembered for a query, after a restart or on a node that never answered it, it does not return `304`. It returns the full answer instead, which is recorded the ordinary way and remembered from then on. Callers choose which queries they send, so the memory has a limit: `RememberedQueries`, 4096 by default. When the limit is reached, everything is forgotten, and each query gets a full answer the next time it is revalidated. Zero remembers nothing, so no `304` is returned for a recorded answer, or for one left out of the record.

A confirmation is recorded against the caller and the request, not against the rows. It has no units: nothing was sent, and nothing was run that could say which rows the copy holds. So it is listed in what a caller received over a time range, but not in who received a row, or in whether a caller was sent a member. The answer it confirms is listed there: the same caller's earlier event for the same request, which names the rows and holds what was sent. Naming the rows on the confirmation too would mean remembering which answer each caller holds, whereas the server only remembers what each query is recorded as.

A query that reads only [sources left out](#leaving-a-source-out) is remembered as such, and its `304` is sent without recording anything.

**A freshness source must ignore the record.** A source that watches the database the record is kept in also sees the record's own writes. [Delta](caching.md) reads the database's log position, which every recorded answer advances, including the answer being sent. So the `ETag` an answer is sent with is already out of date once the answer has been recorded, and no recorded answer is ever found unchanged. With such a source, keep the record in a separate database, or use a source that watches only the application's tables.

A `304` does not run the row policies, with or without the audit. A caller whose grant was revoked is still told its copy is current, unless whatever the grant depends on is in `CacheScope`. [Caching](caching.md) covers this. It is on the [review checklist](security.md#review-checklist), along with what is left to the host here: a host that widens `Cache-Control` above the endpoint, or puts its own output cache in front of Scry.


## Who the caller is

The audit hook's entry has no caller, and an ordinary query does not need one. The disclosure audit needs a caller on every path.

- The transports Scry ships pass it through `ScryOptions.Caller`, over HTTP, MCP and the hub alike. A live query over the hub is counted against the same caller, so a caller's subscriptions share one count, whichever transport opened them.
- For a host's own transport that calls the processor directly, the caller is resolved through `ScryDisclosureOptions.Caller`, which by default reads the current request through `IHttpContextAccessor`.
- With no caller, the answer is refused, unless `AllowAnonymous` is set.

The name comes from the authenticated principal, never from a value the client supplied, because every answer is recorded under it.

**What sent the request for the caller.** A caller is often a person, and the request comes from something they use: an application a token was issued to, or an agent working over MCP. `ScryDisclosureOptions.Agent` names it, reading from the same principal (a token's `azp` or `client_id` claim is the usual source). The agent is recorded on every event alongside the caller (`ScryDisclosureEvent.Agent`), shown in the explorer, and covered by the chain. If `Agent` is unset, nothing is recorded, which reads as the caller sending the request themselves.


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


## Erasure

An append-only record and an erasure request pull in opposite directions.

- **The append-only tables hold no content**: only addresses, row keys, field names, callers and times.
- **Content is kept in a table of its own.** `IScryDisclosureEraser.EraseAsync` removes every piece of content in which a row appears, and appends an `Erasure` record naming who requested it. An event rebuilt afterwards reports the unit as erased.
- **Erasure takes priority over reconstruction.** Content that another row was also sent as is removed too. Content made only of markers (`LeftOut`) is the exception. It holds nothing of the row, and every other row of its answer was recorded as the same bytes, so it stays and is not counted as erased.
- **Leaving members out makes identical rows more common.** Rows that differ only in what was left out, such as every active employee once names are excluded, are recorded as the same bytes. Erasing one of them removes that content from every answer and every row that held it. This is intended: the content holds a value of the erased row, and content is stored once per address so that identical content costs nothing to keep again.
- **A row sent again after it was erased is a new disclosure**, and is recorded as one. Because content is stored by address, the earlier events that sent the same bytes can be read in full again from then on, in whichever segment of the record they are in.
- **`AddressKey`** makes addresses HMACs. So an address left in the record for a value with few possible values cannot be confirmed by guessing without the key.

Per-entity crypto-shredding is deferred. Each unit would be encrypted under keys derived from the rows it mentions, and erasing would delete the key, which also covers backups. It needs key creation in the mover, key storage with its own backup lifetime, rotation, and a rule for units that name several rows. That is a separate feature, and nothing here blocks it: content is already separate and addresses are already opaque.

By design, row keys and caller names stay in the record until the segment they are in is retired. In the SQL Server store, a piece of content is kept in each segment it was sent in, and an erasure removes it from all of them. Avoiding or pseudonymising a natural key, such as an email address, is up to the host.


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
<sup><a href='/samples/Sample.DisclosureServer/Program.cs#L121-L133' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapDisclosureExplorer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It throws at startup unless the host has both of these:

- The audit, turned on in `AddScry`. A host that only reads the record registers the record instead, with `AddScryDisclosureRecord` or `AddSqlServerDisclosureRecord`.
- Something registered as `IScryDisclosureReader`. The SQL Server store registers itself, and so does an in-memory store passed to `UseDisclosureAudit`.

| View | Asks | Shows |
| --- | --- | --- |
| Row | A source, a key, an optional range of time | Who received that row and when, the members each answer sent, the version (a content address), and the reviewers who have opened one of those answers since. A GUID or a date key is found whatever format it is typed in |
| Caller | A caller, a range of time | Every answer sent to that caller, newest first: its kind, its source, how many units were sent, whether it returned a sensitive member, how it ended |
| Member | A caller, a source, a member | A yes or a no, and the answers that make it a yes |
| Answer | One event, from any list | The payload rebuilt from the store, each unit with the rows it was read from, the members the answer read with their use, and the request. Where the server left values out of the record, a note explains the marker in their place, and each unit that holds a marker says whether it still holds some values or none |
| Record | | What is waiting to be moved on, the chain head with a way to check the chain, the segments the record is kept in and when new ones start and old ones retire, what has been erased, and who has been reading |

Opening an answer is the only view that shows content:

<img src="../samples/Sample.Tests/DisclosureScreenshotTests.Event.verified.png" border="1" alt="One answer opened in the disclosure explorer: a note that opening it was recorded, who it was sent to and how it ended, the payload rebuilt from the store, and each unit with the rows it was read from">

The member question is answered with a yes or a no first, then a list:

<img src="../samples/Sample.Tests/DisclosureScreenshotTests.Member.verified.png" border="1" alt="The disclosure explorer answering whether a caller was ever sent a sensitive member: yes, and the one answer that returned it">

The current view and its question are kept in the fragment of the page's address, which a browser never sends to the server. So a link can be shared while row keys and caller names stay out of every access log. For the same reason, questions are sent as JSON bodies rather than as query strings. Every time on the page is in UTC, and is typed and shown in one format, so two people reading the same record see the same times.

<!-- snippet: disclosureExplorerOptions -->
<a id='snippet-disclosureExplorerOptions'></a>
```cs
/// <summary>Sub-path the explorer is served under. Default <c>/scry-disclosures</c>.</summary>
public string Route { get; set; } = "/scry-disclosures";

/// <summary>
/// Decides, per request, whether the explorer is reachable at all. Development-only by default:
/// it is a window onto everything every caller was ever sent, so it stays shut in production
/// until a host opens it to somebody on purpose.
/// </summary>
public Func<HttpContext, bool> EnableGuard { get; set; } = DevelopmentOnly;

/// <summary>
/// Decides, per request, whether a result may be written out as a file. Development-only by
/// default, and separate from <see cref="EnableGuard"/>: a screen shows one event at a time,
/// and an export is every event of a question leaving at once.
/// </summary>
public Func<HttpContext, bool> EnableExport { get; set; } = DevelopmentOnly;

/// <summary>
/// Decides, per request, whether a row's content may be erased from the explorer. Off by
/// default, everywhere: an erasure cannot be taken back, so who may make one is the host's to say.
/// </summary>
public Func<HttpContext, bool> EnableErase { get; set; } = _ => false;

/// <summary>
/// Who is reading the record: what every question is recorded under. The authenticated name by
/// default. A request that names nobody is refused, unless the audit allows anonymous callers.
/// </summary>
/// <remarks>
/// Read from the authenticated principal, never from something the browser supplied: this is the
/// name the record of who read the record is kept under.
/// </remarks>
public Func<HttpContext, string?> Reviewer { get; set; } = _ => _.User.Identity?.Name;

/// <summary>
/// The most events one export writes. Default 1,000. An export past it holds the newest that
/// many and says that it was cut short.
/// </summary>
public int ExportLimit { get; set; } = 1000;
```
<sup><a href='/src/Scry.Server.Disclosure.Explorer/ScryDisclosureExplorerOptions.cs#L9-L48' title='Snippet source file'>snippet source</a> | <a href='#snippet-disclosureExplorerOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**The guards** each return `404` when they refuse, as the query explorer's do, so a closed explorer looks the same as one that was never mapped. `RequireAuthorization` on the result of `MapScryDisclosureExplorer` applies to every route it mapped.

**Reviewers are recorded.** Each question is appended to the record as a `Review`, through the same sink the answers went through, and the response is written only after that append returns. This is the write-ahead rule, applied to the person reading the audit. A list shows who received what and when, and records only the question. Opening an answer or exporting a result shows content, so it records the events too, and from then on the reviewer is listed among the receivers of those rows. A request with no reviewer is refused, unless the audit allows anonymous callers.

<img src="../samples/Sample.Tests/DisclosureScreenshotTests.Status.verified.png" border="1" alt="The record's own view in the disclosure explorer: how many answers it holds, that nothing is waiting, the chain checked link by link, and each question the reviewer has asked">

**Erase** is an action on the Row view, shown only if `EnableErase` allows it. It asks for the key to be typed again, is recorded as a question before anything is removed, and leaves an `Erasure` record naming the reviewer.

**Export** writes a row's history, a caller's time range, a member's answers or a single answer as CSV or JSON. It includes the content each unit carried, the agent that sent the request for the caller, and the version each row was at, where its source names one. The export is built on the server, so it is not limited to what is on screen. It stops at `ExportLimit` answers, and says so if it does. Every answer it is about to write is named in the record before the first byte of the file is written. A CSV cell that a spreadsheet would read as a formula is written as text, the same rule the query explorer's exporter applies.

**The API** is under `{Route}/api/`: `GET catalog`, `POST rows`, `POST callers`, `POST members`, `GET events/{id}`, `GET status`, `POST verify`, `POST erase`, `POST export`. Every `POST` must be `application/json`, the same rule the query endpoints use against a cross-site form. A request that the browser reports as coming from another site's page is refused, so nothing can be recorded in a reviewer's name that the reviewer did not request. Every response is sent with `Cache-Control: no-store`.

**The content security policy** the page is served under is narrower than the query explorer's, which has an editor to run: `script-src 'self' 'wasm-unsafe-eval'` and the hashes of its own inline scripts, `style-src 'self'`, `connect-src 'self'`, `frame-ancestors 'none'`, `form-action 'none'`. Whatever the page displays cannot be sent anywhere else.

**How it is built.** `Scry.Disclosure.Ui` is a Blazor WASM app that is in no solution and references no project. The package is the only thing that builds it: it publishes the app and embeds the result, the same way the query explorer's package does. It hosts no compiler, so it is trimmed and its JSON serialization is generated at build time. The questions and answers exchanged between the page and the server are one set of types, compiled into both. The four images on this page are Verify baselines of `DisclosureScreenshotTests` in `samples/Sample.Tests`, taken against a server with a pinned clock.

**Where it runs.** Either on a host that serves queries, with the audit configured through `AddScry`, or on a host that only reads the record: an admin application separate from the serving nodes, with no model and no `AddScry`. A read-only host registers the record and nothing else. The explorer records its questions through the store the serving nodes record to, under the audit settings it was registered with. Pass the same settings lambda the serving nodes use, so that the address key is the same. A different key gives a question's parameters a different address, but does not cause anything to be read wrongly.

<!-- snippet: addSqlServerDisclosureRecord -->
<a id='snippet-addSqlServerDisclosureRecord'></a>
```cs
/// <summary>
/// Registers the record SQL Server keeps for a host that reads it and serves no queries: an admin
/// application with the disclosure explorer on it, apart from the servers that answer. Needs no
/// model and no <c>AddScry</c>.
/// </summary>
/// <param name="services">The host's services.</param>
/// <param name="connectionString">The database the serving nodes keep the record in.</param>
/// <param name="store">The schema, the timeout and where content is kept: as the serving nodes have them.</param>
/// <param name="configure">
/// The audit's settings. The same lambda the serving nodes are configured with can be passed, so
/// that the address key is the same.
/// </param>
/// <remarks>
/// <para>
/// This host does not move the record on. What a reviewer asks here is accepted into the outbox
/// before it is answered, as an answer is on a serving node, and is moved into the record by the
/// serving nodes: so a reviewer's own questions show in the record a moment after they are asked.
/// Starting segments and retiring them is theirs too, by their settings, so one host cannot roll
/// the record on a schedule of its own. Those settings are refused here rather than ignored.
/// </para>
/// <para>
/// Erasing is the one thing done here that moves the record on: what is waiting is moved first,
/// so that an answer accepted a moment ago is erased with the rest. It starts no segment and
/// retires none.
/// </para>
/// </remarks>
public static IServiceCollection AddSqlServerDisclosureRecord(
    this IServiceCollection services,
    string connectionString,
    Action<ScrySqlServerDisclosureOptions>? store = null,
    Action<ScryDisclosureOptions>? configure = null)
{
    var settings = new ScrySqlServerDisclosureOptions
    {
        ConnectionString = connectionString
    };
    store?.Invoke(settings);
    if (settings.RollAfter is not null ||
        settings.RollAtBytes is not null ||
        settings.Keep is not null ||
        settings.KeepFor is not null ||
        settings.Retire is not null)
    {
        throw new ArgumentException(
            "A host that only reads the disclosure record does not move it on, " +
            "so it neither starts segments nor retires them: RollAfter, RollAtBytes, " +
            "Keep, KeepFor and Retire belong on the serving nodes, which are what move it.");
    }

    settings.DrainInterval = null;
    var kept = new ScrySqlServerDisclosureStore(settings)
    {
        ReadsOnly = true
    };
    services.TryAddSingleton(kept);
    services.AddScryDisclosureRecord(kept, configure);
    return services;
}
```
<sup><a href='/src/Scry.Server.Disclosure.SqlServer/ScrySqlServerDisclosureExtensions.cs#L54-L113' title='Snippet source file'>snippet source</a> | <a href='#snippet-addSqlServerDisclosureRecord' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A read-only host does not move the record on. A reviewer's question there is accepted into the outbox before it is answered, and the serving nodes move it into the record, so a reviewer's own questions appear a moment after they are asked. Starting and retiring segments is also left to the serving nodes, and the settings for them are rejected on a read-only host. An erasure on a read-only host does move what is waiting first, so that nothing erased comes back, but it starts and retires no segments. For a store other than SQL Server, `AddScryDisclosureRecord` takes the sink the serving nodes record to.


## What it costs

Off: a null check at each point where a capture would be made. On, per row: one SHA-256 over the row's bytes and a copy of them into the batch, with no second serialisation unless the plan has a `byte[]` leaf or a value left out of the record. Per response: one sink accept. The extra key columns cost the same as selecting a primary key, and a policied navigation adds one correlated subquery for its key. The figures are in [Performance](performance.md#the-disclosure-audit).


## Open questions


### A span of time over many segments

Who received a row is read one page at a time from [its receipts in time order](performance.md#a-rows-receipts-in-time-order), so it costs one page's worth of work however many answers carried the row. For a row in ten thousand of a million answers, a page takes a few milliseconds, and reading all of it takes a quarter of a second. With a time span, over twenty-four segments of a small record, it takes a few milliseconds, against about one millisecond over a single segment, because the page of receipts is read through a view of every segment. It is an open question whether a host keeps that many segments, and asks that question often enough for it to matter.


## Later


### Retention by source

A segment is retired whole, by count or by age, so every source's rows are kept for the same length of time. A source whose rows must be kept for less time than the rest has no setting of its own. This is deliberately not built for now. Until it is, a host whose sources need different retention periods either sets `Keep` or `KeepFor` to the shortest of them, which retires every source's rows that soon, or erases a source's rows as their period ends. Nothing in the design stands in the way: every unit names the source of each row it was read from, so a later version can retire one source's rows within a segment, or keep a source's answers in segments of their own. The in-memory store keeps everything, and shares nothing between answers.
