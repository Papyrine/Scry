# Disclosure audit internals

How the [disclosure audit](disclosure-audit.md) is built: the decisions behind it, the record's schema, the canonical form of each piece of content, how rows and members are captured, the exact point at which an answer of each type is accepted, how the SQL Server store keeps the record, and the questions still open. Turning the audit on and running it are on the [guide](disclosure-audit.md). The [terms](disclosure-audit.md#terms) it defines (unit, address, shape, close, batch, mover) are used here without being defined again.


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


## The record

An answer is captured as it is written and handed to the sink, and its bytes go to the transport only once `Append` has returned. With `UseJournal`, the sink is a local file that ships each batch on to the store; without one, the sink is the store. The reader asks the store, and the explorer records each question through the same sink before answering it:

```mermaid
flowchart LR
    subgraph store["the store"]
        memory["ScryMemoryDisclosureStore<br/><i>a copy in this process's memory</i>"]
        outbox["SQL Server outbox<br/><i>one committed INSERT</i>"] --> mover["mover"] --> segments["segments of tables<br/>+ the chain"]
    end

    answer["answer written<br/><i>rows, a scalar, a receipt, …</i>"] --> capture["capture<br/><i>per call: canonicalise, hash,<br/>collect the rows each unit was read from</i>"]
    capture --> append["IScryDisclosureSink.Append<br/><i>returns only once the batch is durable</i>"]
    append -- "returned" --> transport["transport<br/><i>only now are the bytes released</i>"]
    append -- "with UseJournal:<br/>durable once flushed to a local file" --> journal["ScryDisclosureJournal<br/><i>ships each batch on in the background,<br/>in order, at least once</i>"]
    append -- "without a journal:<br/>durable once the store holds it" --> store
    journal --> store

    memory --> reader["IScryDisclosureReader<br/><i>the three questions</i>"]
    segments --> reader
    reader --> explorer["Scry.Server.Disclosure.Explorer"] --> ui["Scry.Disclosure.Ui<br/><i>browser</i>"]
    explorer -. "each question,<br/>before it is answered" .-> append
```

| Record | Type | Fields | In the SQL Server store |
| --- | --- | --- | --- |
| Batch | `ScryDisclosureBatch` | `EventId` (the event's, or a review's own id), `Sequence` (counted from zero; with `EventId`, what a second delivery is recognised by), then what it carries: `Begin` and `Shape` on an event's first batch, `Units`, `Entities`, `Contents` (only content no earlier batch of the event carried), `Close` on its last, or a `Review` in place of all of them | `DisclosureOutbox` until it is moved, then `DisclosureBatch` and a link in `DisclosureChain` |
| Event (begin) | `ScryDisclosureEvent` | `Id` (a version 7 GUID), `At`, `Caller`, `Agent`, `Kind` (`List`, `Page`, `Single`, `Scalar`, `Stream`, `Attachment`, `CommandReceipt`, `Capabilities`, `Schema`, `SqlPreview`, `Denial`, `External`, `Refusal`), `Subscribed`, `Delivery` (`Sent`, `Confirmed`), `Source`, `Request` (an address), `Shape` (an address), `Sensitive`, `Stamp`, `Correlation`, `Node`, `ContentType` | `DisclosureEvent` |
| Unit | `ScryDisclosureUnit` | `EventId`, `Ordinal`, `Content` (an address) | Runs (`DisclosureRun`, `DisclosureRunUnit`) in a list (`DisclosureManifest`, `DisclosureManifestRun`) that `DisclosureAnswer` names, or `DisclosureUnit`; read through the view `DisclosureUnits` |
| Entity ref | `ScryDisclosureEntity` | `EventId`, `Ordinal`, `Slot`, `Source`, `Key` (canonical), `Via` (a navigation path, a join's side, the row a command was sent against, or a row its result was made from), `Version` (where the source names a version member) | `DisclosureRunEntity` or `DisclosureEntity`, read through the view `DisclosureEntities`; and one `DisclosureReceipt` row each |
| Shape | `ScryDisclosureShape` | `Address`, `Fields`: the members the query read, each with what the query did with it. Which member of the answer each one became is in the request, which is stored alongside it | `DisclosureShape` |
| Field | `ScryDisclosureField` | `Shape`, `Source`, `Member` (a path from the row, as `Address.City`), `Use` (`Returned`, `Aggregated`, `Read`, `Traversed`, `Capability`), `Sensitive` | `DisclosureField` |
| Content | `ScryDisclosureContent` | `Address`, `Kind` (`Row`, `Scalar`, `Request`, `Shape`, `Receipt`, `Capabilities`, `Schema`, `Sql`, `Bytes`, `Parameters`, `LeftOut`, `External`, `Refusal`), `Length`, `Bytes` (absent for content recorded by digest alone, and removed by an erasure) | `DisclosureContent`, or an `IScryDisclosureBlobStore` |
| Close (end) | `ScryDisclosureClose` | `EventId`, `Outcome` (`Released`, `Truncated`, `Canceled`, `Failed`, `Retracted`), `Units` released, `At`, `Response` (an address over the ordered unit addresses) | `DisclosureClose` |
| Review | `ScryDisclosureReview` | `Id`, `At`, `Reviewer`, `Question` (`Row`, `Caller`, `Member`, `Event`, `Export`, `Status`, `Verify`, `Erase`), `Parameters` (an address), `Results` (a count), `Events` (the events whose content was shown or exported), `Node` | `DisclosureReview`, `DisclosureReviewEvent` |
| Erasure | `ScryDisclosureErasure` | `At`, `By`, `Source`, `Key`, `Units` removed. Written by the eraser, not carried in a batch | `DisclosureErasure`, in the segment being written to |

A buffered response is recorded as one batch that holds the begin, the units and the close. A stream is several batches under one event id. Events refer to content only by address, and content is stored once. `ScryDisclosureBatch.Serialize` and `Deserialize` give every sink one binary format, as `ScryChange.Serialize` and `TryParse` do for a backplane. The journal file and the outbox column both store batches in that format.

### The seams

Every store implements the sink, the one seam the audit records through:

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

A store may also implement `IScryDisclosureEraser`, `IScryDisclosureStatus` and `IScryDisclosureVerifier`. How the host finds each is on the guide, under [Reading the record](disclosure-audit.md#reading-the-record).

### How each question is answered

- **Who received a row** looks up the entity refs by source and key. They lead to the events (caller, time) and to the unit addresses (the version disclosed, meaning what was sent of the row), cut off at the close record's `Units`. Reviewers who opened or exported one of those events are found through the events too.
- **What a caller received** looks up the events by caller and time. `Reconstruct` then reads the request, the shape and the units in order, with their content.
- **Whether a caller received a member** looks for that caller's events whose shape has the member with the use `Returned`, and that released at least one row of that source (or at least one unit, if the source has no key).


## Canonicalisation

1. **A row** is the UTF-8 JSON object the response writer produces for it: members in projection order, camel-cased names, enums by name, numbers and strings as `ScryJson.Options` writes them, and no insignificant whitespace. This is the same object the wire carries, so a row from a plan with no `byte[]` leaf is written once: into a scratch buffer, where it is hashed, and then copied into the response. A row from a plan with a `byte[]` leaf is written twice: first in a canonical form that writes each binary value's digest, then in the form the wire needs. The same applies to a row from a plan with a value [left out of the record](disclosure-audit.md#leaving-a-member-out): its canonical form has a marker in place of that value.
2. **A `byte[]` value**, inline base64 or `[BinaryTransfer]`, is replaced in the canonical row by `{"$bytes":"<address>","length":n}`. That includes one inside a projected list, whether the list holds the values themselves or objects that have one. So the row does not depend on the transfer encoding, and large values do not enter the store. The bytes are stored as content of their own only if `StoreBinaryContent` is set.
3. **A scalar** is its JSON value. **A request** is its wire JSON. **A receipt, capabilities and a schema** are their wire JSON. **SQL** is its UTF-8 text.
4. **An address** is `SHA-256(kind ‖ bytes)`, or `HMAC-SHA-256(AddressKey, kind ‖ bytes)` if a key is set. The kind byte keeps the domains apart. An address is 32 bytes, stored raw, and written as 43 characters of base64url.
5. **A row key** is the JSON array of the primary-key values, in the key's own property order (`[5]`, `["A",7]`), each written the way a response writes a value of that type. `ScryDisclosureEntity.KeyOf` produces the same text from the key values used to look up a row.
6. **Deliberately not canonicalised:** member order and aliases. Two projections of one row are two units, because two different things were sent. Identical bytes share one content entry whatever row they came from, and the entity refs keep the rows apart.


## Key capture

A projection often leaves out the primary key, but the record must say which row was sent without changing what the client receives. So the projection plan carries extra trailing slots, after the slots the response is written from and after a page's cursor keys. Each row a unit was read from gets a descriptor: its source, how it was reached, and its key members. Both response writers ignore trailing slots, which keyset paging already relies on.

- Keys are read through the EF model's key properties, not through the allow-list, which is why a `[QueryIgnore]`d key is still captured.
- A key is read only for a path rooted at the row. A key read inside a subquery's element belongs to no row of the result.
- A reference navigation's key is read through the same rewrite as member reads. So a target hidden by a policy, or by a [masked](masking.md) navigation, gives null and no entity ref. Rows filtered out by a root policy never reach a writer at all.

What this captures for each query shape, and the rules a host sees, are on the guide under [Keys and versions](disclosure-audit.md#keys-and-versions).


## The field-level record

Every member a query reads is recorded with the source it belongs to, its path from the row, what the query did with it, and whether the model marks it `[Sensitive]`. A member of a complex type is recorded against the entity that holds it (`Employee`, `Address.City`). A path that crosses into another source is recorded as a step on the first source and a member of the second. Every type in a hierarchy is recorded under its topmost source. The use depends on where the member appears: `Returned` inside a projection, `Aggregated` inside an aggregate or a subquery, `Read` in a predicate, an ordering, a grouping or a join key, and `Traversed` for a navigation step.

Four kinds of read need special handling:

- **A group key named in a grouped projection or a `HAVING`** is also recorded as `Returned` when the key is projected.
- **A fold** takes its use from where it appears. When it is folded into something returned, the members it read are `Aggregated`, and so is the collection it folded. When it is folded into a filter, they are `Read`, like everything in a filter.
- **Members the server reads for itself**, such as a page's cursor keys and the key slots [described above](#key-capture), are not recorded as reads by the query. They are read, never returned.
- **A capability** is recorded as itself, with the use `Capability`. Its value is the row condition of the command's or capability's policy, an expression written by the host that may depend on members the caller cannot otherwise read. The members that condition reads are not walked.

The result is the shape, which is addressed and stored once per distinct query shape. `Read` members are kept because a filter on a member is an inference channel even when none of its values are returned.


## The write-ahead guarantee in detail

The guarantee itself, and what it means for a caller, is on the guide under [Fail closed](disclosure-audit.md#fail-closed-the-write-ahead-guarantee). This is where each path accepts its record:

| Path | The accept happens | Then |
| --- | --- | --- |
| Buffered query (HTTP, hub, MCP, a batch entry) | After the whole envelope is written, and before the query is audited as succeeded | The transport writes the bytes |
| A response past `ResponseSpillThreshold` | Also before each part of it is drained to the transport | The drained bytes are sent |
| Stream | Each chunk before its rows are yielded, the first carrying the begin record; the close when the read finishes or is abandoned | A chunk closes at `StreamChunkBytes` (zero makes every row a chunk) or at the end |
| Live query | Only when the answer has changed, before it is yielded | The frame is passed on to the transport |
| Attachment, receipt, capabilities, schema, SQL preview, denial | Before the result is returned, yielded or rethrown | |

For a stream, the order is as follows. The begin record is not a batch of its own: it travels in the first chunk's batch, and in a stream with no rows, in the close's.

```mermaid
sequenceDiagram
    participant Processor as ScryProcessor
    participant Sink as IScryDisclosureSink
    participant Transport
    participant Auditor as IScryAuditor

    Note over Transport: writes the begin marker first,<br/>which carries no content
    loop each chunk of rows, closed at StreamChunkBytes
        Processor->>Sink: Append the chunk's units and the rows they were read from<br/>(the first chunk's batch also carries the begin record and the shape)
        Sink-->>Processor: durable
        Processor->>Transport: the chunk's rows
    end
    Processor->>Sink: Append the close, with the count handed on<br/>(Released, or Truncated, Canceled or Failed where the read ended early)
    Sink-->>Processor: durable
    Processor->>Auditor: the audit entry, with the event's id
    Processor-->>Transport: the end of the rows, or what ended the read early
    Note over Transport: writes the end marker, or the error marker
    Note over Processor,Transport: where an Append throws, the rows it describes are not sent,<br/>the audit entry says Failed, and the stream ends with the error marker
```

**Three smaller rules.**

- **A drifted client's envelope** is written before the accept, so a `MaxResponseBytes` refusal cannot come after an accept.
- **A sink that throws `OperationCanceledException`** when the request was not cancelled has failed, and is not treated as a cancellation. Otherwise it would be recorded as `Canceled`, and would abandon a batch whose earlier entries had already been accepted.
- **An audit that is configured but has no sink** throws. A processor built by hand never ran the startup checks, so the sink is resolved on first use, and a missing sink is never treated as "off".


## The SQL Server store

This is a batch's path through the store, from the one `INSERT` an answer waits on to the segment it is moved into and the drop of that segment. Writes go to one segment's tables. Readers go through the views over all of them, and a read found to be about one segment, such as rebuilding an answer, then names that segment's tables by number, which is what keeps SQL Server out of the others. How a segment moves from being written to being retired, as its lines in `DisclosureSegment` record it, is drawn on the guide under [Retention](disclosure-audit.md#retention).

```mermaid
flowchart TD
    accept["an answer's batch:<br/>one INSERT into DisclosureOutbox,<br/>unique on (EventId, Sequence)"] -- "committed" --> sent["the answer may be sent"]
    accept -- "prompts this node's mover,<br/>which also runs every DrainInterval" --> lock{"application lock<br/>free?"}
    lock -- "no: another node<br/>is moving" --> retire
    lock -- "yes" --> take["take up to DrainBatches rows,<br/>in the order accepted"]
    take --> due{"the segment written to<br/>is past RollAfter or RollAtBytes?"}
    due -- "yes" --> roll["roll: a new segment's schema<br/>and tables, the views remade"]
    due -- "no" --> write
    roll --> write["write each batch the record does not have<br/>into its segment, and a link of DisclosureChain for each"]
    write --> segment["a segment's tables<br/>scry_000001 onwards"]
    write --> remove["delete exactly the outbox rows read, by position<br/>(one that will not read back is set aside), and commit"]
    remove -- "DrainBatches taken:<br/>another round" --> lock
    remove -- "fewer" --> retire{"more than Keep segments,<br/>or the oldest KeepFor old?"}
    retire -- "yes" --> handon["mark it retiring,<br/>hand it to Retire if set"]
    handon --> drop["take it out of the views,<br/>drop its schema"]
    readers["readers"] --> views["a view of each table<br/>over every kept segment"] --> segment
    readers -. "a read about one segment" .-> segment
```

How the store that the guide describes under [SQL Server](disclosure-audit.md#sql-server) keeps the record:

- **The tables of a segment.** Each segment is its own schema (`scry_000001` onwards) that holds every table of the record: `DisclosureBatch` (every batch the record has received, and each one's link in the chain), `DisclosureEvent`, `DisclosureClose`, `DisclosureUnit`, `DisclosureEntity`, `DisclosureRun`, `DisclosureRunUnit`, `DisclosureRunEntity`, `DisclosureManifest`, `DisclosureManifestRun`, `DisclosureAnswer`, `DisclosureReceipt`, `DisclosureShape`, `DisclosureField`, `DisclosureReview`, `DisclosureReviewEvent`, `DisclosureErasure`, `DisclosureContent` and `DisclosureSource`. Rows are only ever added to these tables, apart from two: `DisclosureContent`, whose bytes an erasure removes and a later batch carrying the same content puts back, and `DisclosureSource`, the summary `Catalog` reads, whose flag for whether a source has had a row named by key is set the first time one is. They are plain tables, because a segment must be something that can be dropped.
- **Read as one record.** The store's own schema has a view of each table across every segment, and every question is run against those views, or, once it is known to be about one segment, against that segment's tables. So an answer in the oldest segment is found the same way as one in the newest. A question with no time span costs one seek per kept segment, which [adds up](performance.md#asking-the-record). A question with a time span is run only against the segments that overlap it.
- **An answer stays in one segment.** A later part of an answer is put in the segment the answer began in, so the whole answer is in one segment and is retired with it. If that segment is being retired when a later part arrives, the part goes to the segment currently being written to instead, filed under the time it was accepted. As long as the answer's own segment is kept, the answer is still read whole: its receivers, its listing and its reconstruction find the part and the close where they went.
- **A shape or a piece of content can be in another segment.** Sometimes a segment holds only the address of a shape or a piece of content. Examples are the shape a `304` names, which the answer it confirms carried, and bytes that were erased and have since been sent again, or that were recorded by digest and carried later. Such a shape or piece of content is read from whichever segment holds it, as it is when looked up by its address.
- **Outside the segments**: `DisclosureOutbox`, which a batch is removed from once it has been moved on, and `IScryDisclosureBlobStore`, for content kept outside the database. The store's own schema also holds `DisclosureChain` and `DisclosureSegment`, the two tables kept for good.
- **An answer sent again adds one row, and one that differs by a row adds little more.** A batch's units are kept as a list, and the list is kept as the runs it is made of. A run averages about thirty units, each with its content's address and the rows it was read from. A run has an address over all of that, and is kept once (`DisclosureRun` and its two tables). A list has an address over its runs, and is kept once as one line per run (`DisclosureManifest`, `DisclosureManifestRun`). Each batch names the list it carried and where in the answer the list starts (`DisclosureAnswer`). So the same thousand rows requested every minute are stored as a thousand unit rows once, plus one row a minute. If one of those rows is changed, added or removed, the result is a new list that shares every run except the one containing the difference. It costs that run's units, plus one line for each of the other runs. The boundaries between runs depend on the units in them, not on their position in the list, so one extra row near the start does not make every later run new. A stream's chunks are lists like any other, so reading a stream again adds one row per chunk. Whichever way the units are kept, the close records how much of an answer was handed on. `DisclosureUnit` and `DisclosureEntity` hold a batch's units as they arrived only when the units' ordinals are not consecutive, which never happens for an answer the server records. Everything that reads units reads the views `DisclosureUnits` and `DisclosureEntities`, which put each unit back in its place. Runs and lists are shared within a segment but not across segments, so the first answers after a new segment starts store their units again.
- **A row's receipts are stored in the order lookups read them.** Runs keep a row once, however many answers carried it. On its own, that would force a lookup of who received the row to find every one of those answers before it could tell which is newest. So each row a unit was read from is also stored once in `DisclosureReceipt`: the row's hash, the time of its answer, the answer and the unit, ordered by those columns, newest first. A page of who received a row is then a seek that stops after one page, and the next page starts where it ended. A time span is a range of the same seek. A span, or a page after the first, which ends where the last page did, reads the receipts of only the segments it can reach, named in the statement; only a first page with no span reads them through the view over every segment. Reviewers' showings of the row are read alongside the receipts, one page of each, and the two are merged in time order up to the earlier of the two pages' ends, so nothing between them is skipped. Within one review, showings of the row at the same unit of several events are told apart by the event. This is the one table that grows with every row of every answer, rather than only with new content, so it is kept narrow: about 110 bytes a row. For answers that repeat a few large lists, that is most of the record. A page is read in two steps: first the page of receipts from this table alone, then what was sent in them from the tables of each segment the page reaches. Those segments are named in the statement, so the lookups do not touch every segment. The receipts are derived from what is recorded, so they are not in the chain's digest. But the chain check looks up each of a batch's rows in the receipts by its full key, so a deleted receipt shows up as a broken link.
- **No value a caller chose is an index key.** A caller's name, a source, a member and a row's key are stored as text of any length. They are looked up by a SHA-256 of them (`CallerHash`; `RowHash` over the source and the key together; `FieldHash` over the source and the member), then compared with the text itself. So no value is too long to record, and none is truncated to fit. Those columns use a binary collation: a name matches only exactly the same characters, whatever the database's own collation says about case and accents.
- **The mover** takes outbox rows in the order they were accepted, writes the rows the record does not yet have in one transaction, and deletes exactly the outbox rows it read. Only one mover runs at a time across all nodes, under an application lock that an erasure, a roll and a retirement also take. A batch is moved exactly once. A batch that arrives again, as a journal's can after a crash, is recognised by `(EventId, Sequence)` and dropped. Content is copied to the segment's content table only if the table does not already hold its bytes, so a row sent a thousand times is written once in each segment it was sent in. A batch that cannot be read back is set aside in the outbox and reported in the store's status, so it cannot hold up batches accepted after it.
- **The chain.** Every batch has `Hash = SHA-256(Previous ‖ digest)`. The chain numbers the batches itself, and continues across every segment. Verifying it recomputes each digest from the rows as they are now. This detects a row changed, added or removed under a batch, and a link removed from the chain. Content is not part of the digest, since it is kept apart so that it can be erased, but a unit's address is, and an address is a hash of the content it names. Over plain tables, the chain reveals a change but does not prevent one, as a ledger table would.


## How the explorer is built

`Scry.Disclosure.Ui` is a Blazor WASM app that is in no solution and references no project. The package is the only thing that builds it: it publishes the app and embeds the result, the same way the query explorer's package does. It hosts no compiler, so it is trimmed and its JSON serialization is generated at build time. The questions and answers exchanged between the page and the server are one set of types, compiled into both. The four images on the guide are Verify baselines of `DisclosureScreenshotTests` in `samples/Sample.Tests`, taken against a server with a pinned clock.


## Design notes

### Open questions

#### A span of time over many segments

Who received a row is read one page at a time from its receipts in time order, so it costs one page's worth of work however many answers carried the row. With a time span, the page of receipts is read only from the segments the span reaches. Even so, over twenty-four segments of a small record the question takes a few milliseconds, against about one over a single segment ([the figures](performance.md#asking-the-record)). It is an open question whether a host keeps that many segments, and asks that question often enough for it to matter.

### Later

#### Retention by source

A segment is retired whole, by count or by age, so every source's rows are kept for the same length of time. A source whose rows must be kept for less time than the rest has no setting of its own. This is deliberately not built for now. Until it is, a host whose sources need different retention periods either sets `Keep` or `KeepFor` to the shortest of them, which retires every source's rows that soon, or erases a source's rows as their period ends. Nothing in the design stands in the way: every unit names the source of each row it was read from, so a later version can retire one source's rows within a segment, or keep a source's answers in segments of their own. The in-memory store keeps everything, and shares nothing between answers.

#### Per-entity crypto-shredding

Per-entity crypto-shredding is deferred. Each unit would be encrypted under keys derived from the rows it mentions, and erasing would delete the key, which also covers backups. It needs key creation in the mover, key storage with its own backup lifetime, rotation, and a rule for units that name several rows. That is a separate feature, and nothing here blocks it: content is already separate and addresses are already opaque.
