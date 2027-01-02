# Paging

Scry's paging model is **keyset-native**. The recommended way to page through a large result set is an opaque, server-issued **cursor** that resumes a stable ordering, forward or [back](#going-back). Offset paging (`Skip`/`Take`) is still available for small ad-hoc jumps, but cursors are what the docs recommend and what scales.

This follows established systems. It is OData's `$orderby` + `$top` + `$skiptoken` and Relay's `first` + cursor + `pageInfo`, combined in Scry's captured-LINQ grammar. The difference is that the server does the parts a hostile client cannot be trusted with: it guarantees a **total order**, and it turns the cursor back into an allow-listed seek predicate.


## Why keyset, not offset

Offset paging (`OrderBy(...).Skip(n).Take(m)`) already works, and it is fine for a five-page admin table. It is the wrong default for a real paging feature for two well-known reasons:

- **It is unstable under concurrent writes.** A row inserted or deleted before the current offset shifts every later row, so page *n+1* silently duplicates or skips rows relative to page *n*.
- **It degrades.** `Skip(100_000)` makes the database walk and discard 100 000 rows on every page.

Keyset paging seeks directly to the resume point (`WHERE key > lastKey ORDER BY key`), which is O(1) in the page offset and stable across writes. Markus Winand's [use-the-index-luke.com/no-offset](https://use-the-index-luke.com/no-offset) is the canonical write-up. [Relay](https://relay.dev/graphql/connections.htm) made cursors idiomatic for exactly this reason, and [OData](https://learn.microsoft.com/en-us/odata/webapi/skiptoken-for-server-side-paging) added `$skiptoken` on top of `$skip` for the same reason. Scry does the same.


## The grammar

Paging uses a single client terminal, `ToPageAsync`. Everything else is what the client already writes: an `OrderBy` for the sort, a page size, and the cursor returned with the previous page.

<!-- snippet: pagingGrammar -->
<a id='snippet-pagingGrammar'></a>
```cs
// Page 1 — an ordered query with a page size.
var page = await query.Employee
    .Where(_ => _.Active)
    .OrderBy(_ => _.Created)
    .ThenBy(_ => _.Id)
    .ToPageAsync(20);

foreach (var row in page.Items)
{
     /* ... */
}

// Page 2 — the same query, resumed with the previous page's cursor (a keyset seek).
if (page.HasMore)
{
    var next = await query.Employee
        .Where(_ => _.Active)
        .OrderBy(_ => _.Created)
        .ThenBy(_ => _.Id)
        .ToPageAsync(20, page.Cursor);
}
```
<sup><a href='/samples/Sample.WebClient/Pages/PagingGrammar.cs#L10-L32' title='Snippet source file'>snippet source</a> | <a href='#snippet-pagingGrammar' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The page before is asked for in the same way, with the page's `Previous` in place of its `Cursor`:

<!-- snippet: pagingBack -->
<a id='snippet-pagingBack'></a>
```cs
// The page before — the same query again, under the same ordering, with this page's Previous.
// Its rows are in the order the query asks for, as every page's are.
if (page.Previous is not null)
{
    var before = await query.Employee
        .Where(_ => _.Active)
        .OrderBy(_ => _.Created)
        .ThenBy(_ => _.Id)
        .ToPageAsync(20, page.Previous);
}
```
<sup><a href='/samples/Sample.WebClient/Pages/PagingGrammar.cs#L37-L48' title='Snippet source file'>snippet source</a> | <a href='#snippet-pagingBack' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

What each piece does:

| Piece | Role |
| --- | --- |
| `ToPageAsync(n[, cursor])` | The paging terminal. `n` is the **page size** (a parameter, not a trailing `Take`, so it is unambiguous next to any `Skip`). A size above `MaxPageSize` is rejected, and `DefaultPageSize` applies when it is omitted. `cursor` resumes from another page: after it where it is that page's `Cursor`, before it where it is that page's `Previous`. Returns a `ScryPage<T>` with `Items`, `HasMore`, `Cursor` and `Previous`. |
| `OrderBy` / `ThenBy` | The **sort**. Required: a page without an ordering is rejected (`Page requires an OrderBy`), since without an order there is no stable resume point. |
| `Skip(n)` | Offset paging, an alternative to the cursor for small ad-hoc jumps. Any `Skip` or `Take` puts the page in offset mode, and no cursor is issued. |
| `Cursor` | Opaque token for the page after this one; null on the last page and for a non-[seek-safe](#the-seek-safe-rule) query. |
| `Previous` | Opaque token for the page before this one; null on the first page and for a non-seek-safe query. See [Going back](#going-back). |


## What the server guarantees

The client's ordering is not enough on its own. `OrderBy(_ => _.Created)` is not unique, so two rows with the same `Created` have no defined order relative to each other, and a cursor could fall between them. The server closes this gap:

1. **Total order.** For a [seek-safe](#the-seek-safe-rule) query, the server appends the source's **key** (an entity's primary key, which it knows from EF metadata) to the client's ordering as a final ascending tiebreaker: each key member that the ordering does not already name. The projection does not change: the key is used only for ordering and the cursor, and appears in the result only if the client projected it.
2. **`HasMore` without a count.** The server fetches `n + 1` rows, returns `n`, and sets `HasMore` from whether the extra row existed. No `COUNT(*)` is issued.
3. **The cursors.** The server encodes the ordering-key tuple (including the appended primary key) of the last returned row into an opaque, sealed token, and that of the first returned row into a second one where there is a page before (see [Cursor format](#cursor-format)).
4. **Resume.** On the next call the server decodes the cursor and adds a **lexicographic seek predicate** over the ordering keys, then re-runs the identical pipeline.

Here are two pages of 20 rows, from the first request to the second:

```mermaid
sequenceDiagram
    participant Client
    participant Server
    participant Db as Database

    Client->>Server: ToPageAsync(20)
    Note over Server: appends the primary key<br/>to the ordering
    Server->>Db: the ordered query, for 21 rows
    Db-->>Server: up to 21 rows
    Note over Server: seals the last row's keys<br/>and a stamp of the ordering
    Server-->>Client: 20 rows, HasMore, Cursor
    Client->>Server: ToPageAsync(20, cursor)
    Note over Server: decrypts the cursor, compares the<br/>ordering stamp, and reads which way to go
    alt the cursor does not decrypt, or the stamp differs
        Server-->>Client: 400
    else valid
        Server->>Db: the same query, plus the seek predicate
        Db-->>Server: up to 21 rows
        Server-->>Client: the next 20 rows, HasMore, Cursor, Previous
    end
```

For an ascending `a`, a descending `b` and the tiebreaker `pk`, the seek predicate is:

```
WHERE  a > a0
   OR (a = a0 AND b < b0)
   OR (a = a0 AND b = b0 AND pk > pk0)
```

This is ordinary SQL that EF Core translates. It adds no new execution concept, only the comparisons a `Where` would make, built by the server. A key that can be null adds a test for null to its comparison, described under [Nullable keys](#nullable-keys).


## Going back

A page reached by a cursor carries a `Previous`, which asks for the page before it. It goes where `Cursor` goes, and a client has nothing else to say: which way a token leads is sealed inside it.

The server answers by reading the other way. It reverses every key of the ordering, seeks past the first row of the page that is being left, takes `n + 1` rows, and turns them around again. So the rows of every page are in the order the query asks for, whichever way the page was reached, and walking back over a list that has not changed, with the same page size, gives the same pages.

What a page says depends on how it was reached:

| The page | `HasMore` | `Cursor` | `Previous` |
| --- | --- | --- | --- |
| The first, asked for with no cursor | From the extra row | Where there is more | Null |
| Reached by a `Cursor` | From the extra row | Where there is more | Set |
| Reached by a `Previous` | True | Set | Where the extra row says there is a page before |
| Reached by a `Cursor`, and empty | False | Null | Null |
| Reached by a `Previous`, and empty | True | Null | Null |

No row of this table takes a second query. The extra row says whether there is more in the direction that was asked for, and the caller has come from the other side, so there was a page there.

Three things follow from rows that come and go between two pages:

- **A page on the side the caller came from can turn out empty**, where its rows have since been deleted. An empty page has no row to make a token from, so it has neither.
- **Where going back arrives at an empty page, the first page is the one after it.** The empty page's null `Cursor` asks for that, as a null cursor always does, and its `HasMore` is true. Code that passes `Cursor` on needs no case for it.
- **The first page can be short when it is reached by going back.** Rows may have been added before the start since, and there are then fewer of them than a page holds. Its `Cursor` carries on from its last row, so nothing is skipped or repeated.

The **last page** is not offered directly. A query with its ordering reversed has it as the first page, and can be walked from there.

A server from a release before `Previous` was added refuses one with the code any [rejected cursor](#handling-a-rejected-cursor) has, and never mistakes it for a `Cursor`. That matters while a deployment is being rolled out, when two releases answer one client. A client from such a release ignores `Previous`, and pages forward as it did.


## The seek-safe rule

A correct keyset seek needs a **total order over comparable keys**. The server issues (and accepts) a cursor only when the query is **seek-safe**:

1. The source has a **key** to break ties with. For an entity, that is its primary key. For a [`[QueryablePoco]`](annotations.md), it is the key derived the same way as for an attachment: a `[Key]` member, or one named `Id` or `{Type}Id`, which has to be unique among the rows the host supplies and declared not null. A view has no key. Each key member has to be one that queries can read (not `[QueryIgnore]`), of a type the seek can compare.
2. The client supplied **≥ 1 `OrderBy`**, and nothing that changes the rows comes after its ordering: no `Where`, `OfType` or `Reverse` after the last `OrderBy` or `ThenBy`. (A `Skip` or `Take` anywhere means the client intends offset paging.) The ordering is the last `OrderBy` and the `ThenBy`s after it: a later `OrderBy` replaces an earlier one, as it does in LINQ, and an ordering written before a `SelectMany` ordered the rows it flattened, not their elements. The cursor seeks over that ordering alone.
3. Every client ordering key is a **single-segment scalar member** that is not [masked](masking.md), and has a type the seek can compare: text, an enum, a number, a date or time, or another type with comparison operators or a `CompareTo`. A masked member reads as null wherever it is hidden, whatever its column holds, so two callers can see two orders.
4. Where a client ordering key **can be null**, the server knows where the database sorts null (see [Nullable keys](#nullable-keys)). For an entity, whether a key can be null is what EF reports. For a POCO, it is what the CLR declaration says: a value type that is not `Nullable<T>`, or a reference type that the nullable annotations declare not null, cannot.

When a query is not seek-safe, the response falls back to offset paging: `Cursor` and `Previous` are null and the caller moves with `Skip`. A cursor passed to a query that is not seek-safe is rejected with a `400` (see [Handling a rejected cursor](#handling-a-rejected-cursor)). This deliberately avoids orders the server cannot seek in correctly, such as one over a navigation path, while still covering the common case: filter, then sort by the row's own columns.

The whole decision, from the terminal to the cursor, in the order the server makes it:

```mermaid
flowchart TD
    Page["ToPageAsync"] --> Shape{"After a GroupBy, a Distinct,<br/>a join or a set operation?"}
    Shape -- Yes --> Refused[400]
    Shape -- No --> Ordered{"An OrderBy before it,<br/>and after any SelectMany?"}
    Ordered -- No --> Refused
    Ordered -- Yes --> Offset{"A Skip or Take anywhere,<br/>or a Where, OfType or Reverse<br/>after the last OrderBy or ThenBy?"}
    Offset -- Yes --> Offsets["Offset paging: no cursor issued,<br/>and a cursor sent with the page is refused (400)"]
    Offset -- No --> Source{"A view, or a source<br/>with no key?"}
    Source -- Yes --> Offsets
    Source -- No --> Keys{"Every ordering key a member of the row itself,<br/>not masked, and of a type<br/>the seek can compare?"}
    Keys -- No --> Offsets
    Keys -- Yes --> Nulls{"Can one of them be null, and is it<br/>not known where the database sorts null?"}
    Nulls -- Yes --> Offsets
    Nulls -- No --> KeyMembers{"Every key member readable by queries,<br/>and of a type the seek can compare?"}
    KeyMembers -- No --> Offsets
    KeyMembers -- Yes --> Safe["Seek-safe: the key members the ordering<br/>does not name are appended to it"]
    Safe --> More{"More rows than the page size?"}
    More -- Yes --> Cursor["A token for the page further on<br/>in the direction asked for"]
    More -- No --> LastPage["No such token: the last page,<br/>or the first where going back"]
```

The chart leaves out the token for the other direction, which a page has whenever it was itself reached by one.


## Nullable keys

An ordering can name members that can be null, and rows with no value are paged through like any others, all of them, in whichever place the database sorts them.

Databases differ on that place:

| Provider | Null in an ascending order | In a descending one |
| --- | --- | --- |
| SQL Server, SQLite, MySQL, EF Core's in-memory provider | First | Last |
| PostgreSQL, Oracle | Last | First |
| A [`[QueryablePoco]`](annotations.md) source, which is ordered in memory | First | Last |

The server leaves the query's `ORDER BY` as it is, so an index over the key still gives the order, and writes the seek to agree with the database. A comparison with null is never true in SQL, so the rows holding one are asked for by name. For an ascending, nullable `a` and the tiebreaker `pk`, on a database that puts null first:

```
-- past a value: every null came before it
WHERE  a > a0
   OR (a = a0 AND pk > pk0)

-- past a null: the rest of the nulls, then every value
WHERE  a IS NOT NULL
   OR (a IS NULL AND pk > pk0)
```

On one that puts null last:

```
-- past a value: the larger values, then the nulls
WHERE  a IS NULL OR a > a0
   OR (a = a0 AND pk > pk0)

-- past a null: only nulls are left
WHERE  a IS NULL AND pk > pk0
```

The database is recognized by the name of its EF Core provider. Under a provider that is not in the table, an ordering over a nullable key is not seek-safe, since a seek written for the wrong order does not fail: it ends the list early. `ScryOptions.NullOrder` says which it is, for such a provider and for a database that differs from what its provider is for. CockroachDB, reached through the PostgreSQL provider, puts null first:

<!-- snippet: serverNullOrder -->
<a id='snippet-serverNullOrder'></a>
```cs
options.NullOrder = ScryNullOrder.First;
```
<sup><a href='/src/Scry.Tests/SeekPredicateTests.cs#L68-L70' title='Snippet source file'>snippet source</a> | <a href='#snippet-serverNullOrder' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It describes the database and changes no statement. Leave it unset for a database that puts null at the same end of both orders, which neither value describes.


## Total count is separate

Neither the page nor the cursor includes a total row count. A count is a second, potentially expensive query, so it stays out of the page, as with OData's opt-in `$count` and Relay's separate `totalCount`. Scry already has a terminal for it; request it explicitly when needed:

```cs
var total = await Query.Employee.Where(_ => _.Active).CountAsync();
```


## Limits

Paging is governed by these `ScryOptions` settings:

| Option | Default | Meaning |
| --- | --- | --- |
| `MaxPageSize` | 1000 | Hard ceiling on the page size. Validation rejects a `Take`, or a `ToPageAsync` size, above it. |
| `DefaultPageSize` | 100 | The page size used by a `ToPageAsync()` that omits one, capped at `MaxPageSize`. |
| `CursorKey` | *(ephemeral)* | The key cursors are sealed with. When unset, a random per-process key is used, so cursors do not survive a restart or work across instances. Set a stable key for a deployment that is scaled out or has to survive restarts. The [ETags](caching.md#what-identifies-a-response) are signed with it too. |
| `NullOrder` | *(by provider)* | Where the database sorts null, for an ordering over a [nullable key](#nullable-keys). |

`DefaultPageSize` closes a gap where an unbounded page would otherwise get around `MaxPageSize`. A paged result is always a bounded page, and `HasMore` tells the caller whether there is more. Truncation is never silent. (`ToListAsync` is unchanged. It still returns the full authorized set, bounded only by an explicit `Take` and by row policies, so fetching everything stays an explicit choice. A server that sets [`MaxListRows`](server.md#rows-in-a-list) refuses a set larger than that, and paging is how a client reads it.)

> **Note.** `MaxPageSize` bounds the *shape* of one page, not the total cost of walking a large table across many pages. It is not a rate limiter. Cost control is still the job of [row policies](policies.md), ASP.NET Core rate limiting, and a command timeout — see [security.md](security.md#what-scry-does-not-do).


## Wire format

On the wire, `ToPageAsync` is the [`page` terminal](wire-format.md#operators), which carries the page `size` (absent for the server's default) and the `cursor`. Its answer is the `Page` [result kind](wire-format.md#response), whose payload is an envelope rather than the bare row array a `List` carries. Here is the first page of two employees, ordered by name:

<!-- snippet: ExecutionTests.PagedFirstPageReportsMore.verified.txt -->
<a id='snippet-ExecutionTests.PagedFirstPageReportsMore.verified.txt'></a>
```txt
{
  "version": 1,
  "kind": "Page",
  "payload": {
    "items": [
      {
        "name": "Aaron"
      },
      {
        "name": "Alice"
      }
    ],
    "hasMore": true,
    "cursor": "{scrubbed cursor}"
  },
  "stamp": "{scrubbed stamp}"
}
```
<sup><a href='/src/Scry.Tests/ExecutionTests.PagedFirstPageReportsMore.verified.txt#L1-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-ExecutionTests.PagedFirstPageReportsMore.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`items` holds the page's projected rows, and `hasMore` says whether a further page exists. `cursor` is the token the next page passes back, absent on the last page and for a query that is not seek-safe. `previous` is the token the page before passes back, in the same `cursor` of the request, and is absent from a first page such as this one (see [Going back](#going-back)). A client treats both as opaque strings, and never parses or builds one.


### Cursor format

The cursor's shape is internal to the server and **not** part of the wire contract, so a client must not depend on it. It is `base64url(nonce || ciphertext || tag)`: AES-GCM over a small JSON document, under a key derived from `CursorKey`. The nonce is [made from the document](#why-a-page-has-one-cursor), so a page asked for twice carries the same cursor. The document holds one row's ordering-key values, the last row's for `cursor` and the first row's for `previous`, and a stamp of the ordering they were read in:

```
{ "keys": [ { "value": "Alice", "tag": "String" }, { "value": "42", "tag": "Int32" } ], "order": "k3nQ8yF2pXsA9vLm" }
```

- **`keys`** are written as the wire writes a [constant](wire-format.md#const): invariant-culture text with a type tag. Decoding a cursor gives the same constants a query would send, and the seek compares each against its key's real type. An enum key is the exception. A constant names an enum value, but a cursor writes its underlying number, since a column can hold a value the enum does not declare, and the seek accepts either form. A key that is null in the row is written with no `value`.
- **`order`** is a truncated SHA-256 over the source name, any `SelectMany` or `OfType` in the query, every ordering key's path and direction, where null sorts for each key that can be null, and whether the cursor goes back (see [Cursor invalidation](#cursor-invalidation)).

A token that does not decrypt, or does not read as this document, gets a `400`.


## Security

A cursor introduces **no new attack surface**. Decoded, it becomes comparisons between the query's own ordering keys, which the server has already checked against the allow-list, and values parsed into each key's type. They narrow the query after the source's [row policies](policies.md), like any other filter. So even a forged cursor could do no more than seek to an arbitrary point *within a set that is already authorized and already filtered by policy*. It cannot widen the set, reach an unlisted member, or bypass a row policy.


### Why the cursor is sealed

Opaque cursors are universal ([Relay/GraphQL connections](https://relay.dev/graphql/connections.htm), [OData `$skiptoken`](https://learn.microsoft.com/en-us/odata/webapi/skiptoken-for-server-side-paging), [Stripe](https://docs.stripe.com/api/pagination), GitHub, AWS `NextToken`, DynamoDB `LastEvaluatedKey`). **Signing** them is not, and API designs fall into two camps:

- **Unsigned, re-validated**: [Stripe](https://docs.stripe.com/api/pagination) (`starting_after` is an object ID) and most [Relay](https://relay.dev/graphql/connections.htm) implementations (cursors are plain `base64(...)`). Tampering is harmless because the value is re-scoped and re-authorized on the server on every request.
- **Signed or encrypted**: much of [AWS](https://github.com/amazon-archives/realworld-serverless-application/wiki/List-API-Pagination), and JWT-style stateless tokens. The server rejects anything it did not issue, and treats the payload as trusted.

Scry belongs to the **first** camp: authorization never rests on the cursor. It seals the cursor anyway, with authenticated encryption (AES-GCM) under `CursorKey`, as hardening:

- **The opaque contract.** A client cannot read or build a cursor, so it cannot come to depend on the format.
- **Early rejection.** A malformed or altered token is refused with a clear `400`, rather than reaching a seek over garbage.
- **Confidentiality.** An ordering key can be a [`[Sensitive]`](annotations.md#sensitive) member, and a cursor is sent in the URL of the next page. An HMAC would sign the values without hiding them: anyone could base64-decode the cursor and read `Name = "Alice"`, `Id = 1`. Encryption keeps them out of the clear, as [AWS recommends](https://github.com/amazon-archives/realworld-serverless-application/wiki/List-API-Pagination) for its own pagination tokens. Without this point, a plain `base64` payload would be a defensible, Relay-style choice.

The key exists only on the server and never leaves it. A sealed token depends on it, so under the ephemeral default key a cursor stops working after a restart or on another instance (see [Limits](#limits) and [Handling a rejected cursor](#handling-a-rejected-cursor)).


### Why a page has one cursor

The next page is asked for by a URL the cursor is part of. A cursor sealed differently each time would make every later page a URL no cache has seen before, so only the first page of a list could ever be answered [`304`](caching.md). The nonce is therefore not random. It is an HMAC of the document, under a second key derived from `CursorKey`. The same row read in the same ordering and going the same way gives the same cursor, on every node that shares the key. So going back and then forward again asks for URLs that have been asked for before.

- **What it gives away.** Someone who can read two URLs, in an access log for example, can tell that both pages ended at the same row. They learn nothing about the row itself.
- **Why AES-GCM allows it.** AES-GCM must never seal two different messages with one nonce. Different documents get different nonces here, and equal ones give the same ciphertext.
- **Except over a `[Sensitive]` member.** Two equal cursors there would say that the member's value has not changed. If any ordering key is [`[Sensitive]`](annotations.md#sensitive), or a member of a type that is, the nonce is random and no two cursors are alike. The later pages of such a list are always answered in full.


### Handling a rejected cursor

Every refusal of a cursor is a `400` whose [`code`](wire-format.md#the-error-body) is `InvalidCursor`, which no other rejection carries. A client branches on it: `ScryRequestException.Code == ScryErrorCode.InvalidCursor` in C#, `error.code === "InvalidCursor"` in TypeScript, and the same code on a batch entry whose page was refused.

It is not always the client's fault. Besides a genuinely malformed token (`Invalid paging cursor.`), a **valid** cursor also gets this response once the key that sealed it is gone: after a restart, or on a different instance, under the ephemeral default key. Treat the code as *resume point lost*, and request the first page again instead of showing an error. The rows are all still there.

If the same redeploy also changed the model, the rejection carries the [stale-client code](schema-versioning.md#when-the-break-arrives) instead and reaches the client as `ScryStaleClientException`. An app that already handles that exception shows its reload prompt, with no paging-specific work. `InvalidCursor` is the case that needs a path to retry from the first page.

Two rejections *are* the client's own fault. They carry the same code, and each has a message of its own:

- `does not match the query's ordering` means the sort changed between pages, or a `SelectMany` or `OfType` was added or removed (see [Cursor invalidation](#cursor-invalidation)). A deployment can cause this one too: a node from a release before [`Previous`](#going-back) was added says it of one.
- `Cursor paging requires a seek-safe query: …` means the query sent with the cursor is not [seek-safe](#the-seek-safe-rule), as when it has gained a `Skip`, or a `Where` after its ordering, since the cursor was issued.

Requesting the first page again fixes either, but the cause is in the caller rather than the deployment. A cursor with no ordering stamp is reported as `Invalid paging cursor.`, and the same retry handles it.


## Scope

The `page` terminal is for a **non-grouped** query. These are out of scope:

- **Grouped / aggregated results.** Validation **rejects** a `page` over a `GroupBy` → `Select` pipeline (`Paging is not supported over a grouped query`), and also `Skip` and `Take` after a `GroupBy`, because groups have no order to slice. A `Skip` or `Take` written before the `GroupBy` narrows the rows that are grouped.
- **Deduplicated, joined and combined results.** Validation also rejects a `page` after a `Distinct` (`Paging is not supported over a Distinct query`), a join or a set operation. Slice a deduplicated query with `Skip` and `Take` instead (see [Deduplicating](querying.md#deduplicating)).
- **`Single` / `First` terminals.** These already bound their result and take no page.
- **Masked / nav-path / computed keys.** These are not seek-safe, so they are paged by offset with no cursor (see [the seek-safe rule](#the-seek-safe-rule)).
- **The last page, directly.** Reverse the ordering and read its first page (see [Going back](#going-back)).


## Cursor invalidation

A cursor encodes a specific ordering, so changing the sort between pages makes the seek meaningless. A cursor therefore **carries a stamp of the ordering it was issued for**: the source name, any `SelectMany` or `OfType` that changed what the rows are, and every ordering key's path and direction, including the primary key appended as the tiebreaker. Resuming with an ordering whose stamp differs gets a `400`.

A key that can be null is stamped with where its nulls sort, so a cursor held while a migration makes its column required, or while a host changes `NullOrder`, is refused too. A cursor that goes back is stamped as one. The server takes the stamp of the query's ordering both ways, and the one that matches says which way to seek.

The stamp exists because the failure it prevents is silent. Comparing key *counts* catches only gross mismatches, and the dangerous cases have the same shape:

| Page 1 | Page 2 | Without the stamp |
| --- | --- | --- |
| `OrderBy(_ => _.Name)` | `OrderByDescending(_ => _.Name)` | Same key count, same types. The seek takes its direction from the new request, so it returns the rows *before* the cursor, labelled as the page after it. |
| `Employee.OrderBy(_ => _.Name)` | `Order.OrderBy(_ => _.Region)` | Both seek `(string, int)` once the key is appended. The cursor's values are applied to a different source's columns. |
| `OrderBy(_ => _.Created)` | `OrderBy(_ => _.Modified)` | Two columns of the same type. The seek compares against values from a different sequence. |
| `Fleet.SelectMany(_ => _.Machines).OrderBy(_ => _.Name)` | `Fleet.OrderBy(_ => _.Name)` | Both types have a `Name` member and an `Id` key, so both seek `(string, int)`. A machine's values are applied to the fleets. |

Without the stamp, none of these is an error. Each produces a plausible page with rows arbitrarily skipped or repeated.

**The ordering, not the whole pipeline.** A cursor can produce a wrong page only if the order it resumes has changed. A changed *filter* does not change the order: seeking to "the rows of this set ordered after this key" stays well defined when the set narrows, so a client can filter further between pages, with a `Where` before the ordering, and keep paging. A `SelectMany` or an `OfType` is not a filter: it changes which rows the keys are read from, as the last row of the table shows. Hashing the entire pipeline would have caught the same corruption, but would also have rejected a changed filter. That is why the stamp covers only the source, those two steps and the ordering.

The stamp is a fingerprint, not a security control. It is stored inside the sealed payload and only ever compared with another stamp from the same server. Its purpose is to catch a client that changes its own sort, not to resist one that forges a cursor; the seal already handles that.
