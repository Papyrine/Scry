# Paging

Scry's paging model is **keyset-native**. The recommended way to page through a large result set is an opaque, server-issued **cursor** that resumes a stable ordering. Offset paging (`Skip`/`Take`) is still available for small ad-hoc jumps, but cursors are what the docs recommend and what scales.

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

What each piece does:

| Piece | Role |
| --- | --- |
| `ToPageAsync(n[, cursor])` | The paging terminal. `n` is the **page size** (a parameter, not a trailing `Take`, so it is unambiguous next to any `Skip`). It is capped by `MaxPageSize`, and `DefaultPageSize` applies when it is omitted. `cursor` resumes from a previous page. Returns a `ScryPage<T>` with `Items`, `HasMore` and `Cursor`. |
| `OrderBy` / `ThenBy` | The **sort**. Required for a cursor, since without an order there is no stable resume point. |
| `Skip(n)` | Offset paging, an alternative to the cursor for small ad-hoc jumps. Any `Skip` puts the page in offset mode, and no cursor is issued. |
| `Cursor` | Opaque resume token from the previous page; null on the last page and for a non-[seek-safe](#the-seek-safe-rule) query. |


## What the server guarantees

The client's ordering is not enough on its own. `OrderBy(_ => _.Created)` is not unique, so two rows with the same `Created` have no defined order relative to each other, and a cursor could fall between them. The server closes this gap:

1. **Total order.** The server appends the source's **primary key** (which it knows from EF metadata) to the client's ordering as a final ascending tiebreaker, unless the ordering already ends with it. The projection does not change: the key is used only for ordering and the cursor, and appears in the result only if the client projected it.
2. **`HasMore` without a count.** The server fetches `n + 1` rows, returns `n`, and sets `HasMore` from whether the extra row existed. No `COUNT(*)` is issued.
3. **The cursor.** The server encodes the ordering-key tuple (including the appended primary key) of the last returned row into an opaque, sealed token (see [Cursor format](#cursor-format)).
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
    Note over Server: decrypts the cursor and<br/>compares the ordering stamp
    alt the cursor does not decrypt, or the stamp differs
        Server-->>Client: 400
    else valid
        Server->>Db: the same query, plus the seek predicate
        Db-->>Server: up to 21 rows
        Server-->>Client: the next 20 rows, HasMore, Cursor
    end
```

For an ascending `a`, a descending `b` and the tiebreaker `pk`, the seek predicate is:

```
WHERE  a > a0
   OR (a = a0 AND b < b0)
   OR (a = a0 AND b = b0 AND pk > pk0)
```

This is ordinary SQL that EF Core translates. It adds no new execution concept, only extra comparisons, equivalent to a `WhereOp`, that the server builds.


## The seek-safe rule

A correct keyset seek needs a **total order over non-null, comparable keys**. The server issues (and accepts) a cursor only when the query is **seek-safe**:

1. The source has a **key** to break ties with. For an entity, that is its primary key. For a [`[QueryablePoco]`](annotations.md), it is the key derived the same way as for an attachment: a `[Key]` member, or one named `Id` or `{Type}Id`, which has to be unique among the rows the host supplies. A view has no key.
2. The client supplied **≥ 1 `OrderBy`**, and it is the **trailing** restricting operator: no `Where`, `Skip`, or `Take` comes after it. (A `Skip` or `Take` anywhere means the client intends offset paging.)
3. Every client ordering key is a **single-segment scalar member** that is **non-nullable** and not [masked](masking.md), since a masked member reads as null wherever it is hidden. For an entity, nullability is what EF reports. For a POCO, it is what the CLR declaration says: a value type that is not `Nullable<T>`, or a reference type that the nullable annotations declare not null.

When a query is not seek-safe, the response falls back to offset paging: `Cursor` is null and the caller moves forward with `Skip`. A cursor passed to a query that is not seek-safe is rejected with a `400`. This deliberately avoids the correctness problems of seeking over NULL ordering and navigation paths, where a naive `>`/`<` seek would skip or duplicate rows, while still covering the common case: filter, then sort by stable columns.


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
| `DefaultPageSize` | 100 | The page size used by a `ToPageAsync()` that omits one. |
| `CursorKey` | *(ephemeral)* | The key cursors are sealed with. When unset, a random per-process key is used, so cursors do not survive a restart or work across instances. Set a stable key for a deployment that is scaled out or has to survive restarts. The [ETags](caching.md#what-identifies-a-response) are signed with it too. |

`DefaultPageSize` closes a gap where an unbounded page would otherwise get around `MaxPageSize`. A paged result is always a bounded page, and `HasMore` tells the caller whether there is more. Truncation is never silent. (`ToListAsync` is unchanged. It still returns the full authorized set, bounded only by an explicit `Take` and by row policies, so fetching everything stays an explicit choice.)

> **Note.** `MaxPageSize` bounds the *shape* of one page, not the total cost of walking a large table across many pages. It is not a rate limiter. Cost control is still the job of [row policies](policies.md), ASP.NET Core rate limiting, and a command timeout — see [security.md](security.md#what-scry-does-not-do).


## Wire format

Paging adds one terminal operator and one result kind to the [wire format](wire-format.md):


### Request — a `page` terminal

The `page` terminal carries the requested page `size` (omitted for the server default) and an optional opaque `cursor`. The cursor is the resume token from a previous page's response. A client must treat it as a bytestring, and never parse or construct one.

```json
{
  "version": 1,
  "root": "Employee",
  "pipeline": [
    { "$type": "orderBy", "key": { "$type": "member", "path": "Created" }, "descending": false },
    { "$type": "page", "size": 20, "cursor": "q3T9mB0xZk7RvQ2c..." }
  ]
}
```


### Response — a page envelope (`Page` kind)

A `page` terminal returns the `Page` result kind, whose payload is a `ScryPage` envelope rather than a bare row array. `ToListAsync` returns the `List` kind, whose payload is the bare array. Here is the first page of two employees, ordered by name:

<!-- snippet: ExecutionTests.PagedFirstPageReportsMore.verified.txt -->
<a id='snippet-ExecutionTests.PagedFirstPageReportsMore.verified.txt'></a>
```txt
{
  "version": 2,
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

| Field | Meaning |
| --- | --- |
| `items` | The projected rows for this page. |
| `hasMore` | Whether a further page exists. |
| `cursor` | Opaque resume token for the next page; omitted on the last page and for a non-seek-safe query. |


### Cursor format

The cursor's shape is internal to the server and **not** part of the wire contract, so clients must not depend on it. The encoding (`CursorCodec`) is `base64url(nonce || ciphertext || tag)`: AES-GCM over a JSON document, under a key derived from `CursorKey`. The document contains the tagged ordering-key values of the last row, and a stamp of the ordering they were read in:

```
{ "keys": [ { "value": "Alice", "tag": "String" }, { "value": "42", "tag": "Int32" } ], "order": "k3nQ8yF2pXsA9vLm" }
```

Values use the same invariant-culture string + `ClrTypeTag` form that the wire uses for constants. So decoding a cursor produces exactly the `ConstNode`s that the seek predicate rebinds against each key's real type. An enum key is the one exception. A constant writes an enum value by name, but a cursor writes it as its underlying number, since a column can hold a value the enum does not declare. The seek side accepts either form from a cursor. `order` is a truncated SHA-256 over the source name and every ordering key's path and direction — see [Cursor invalidation](#cursor-invalidation). The authentication tag is checked on decode, and a token that does not decrypt, or is malformed, gets a `400`. Each cursor gets a fresh nonce, so two cursors for the same row never share bytes.


## Security

A cursor introduces **no new attack surface**. When decoded, it becomes `Where`-style comparisons over **allow-listed** ordering members, which go through the same `QueryValidator` and `IReturnablePolicy<T>` as any other predicate. The worst a tampered cursor can do is seek to an arbitrary point *within a set that is already authorized and already filtered by policy*. It cannot widen the set, reach an unlisted member, or bypass a row policy.

The cursor is still **sealed**, with authenticated encryption under `CursorKey` or a per-process ephemeral key. That is not an authorization control. It enforces the "opaque, do not parse" contract, and rejects malformed tokens early with a clear `400` instead of letting them through to a seek over garbage. It is a confidentiality control in one narrow sense. The ordering key's value can belong to a [`[Sensitive]`](annotations.md#sensitive) member, and a cursor is sent in the URL of the next page, so the seal keeps the values inside it out of the clear. The key exists only on the server and never leaves it.


### Is signing necessary? (belt-and-suspenders, by design)

Opaque cursors are universal ([Relay/GraphQL connections](https://relay.dev/graphql/connections.htm), [OData `$skiptoken`](https://learn.microsoft.com/en-us/odata/webapi/skiptoken-for-server-side-paging), [Stripe](https://docs.stripe.com/api/pagination), GitHub, AWS `NextToken`, DynamoDB `LastEvaluatedKey`). **Signing** them is not, and API designs fall into two camps.

- **Unsigned, re-validated** — [Stripe](https://docs.stripe.com/api/pagination) (`starting_after` is an object ID) and most [Relay](https://relay.dev/graphql/connections.htm) implementations (cursors are plain `base64(...)`). Tampering is harmless because the value is re-scoped and re-authorized server-side on every request.
- **Signed or encrypted** — much of [AWS](https://github.com/amazon-archives/realworld-serverless-application/wiki/List-API-Pagination), and JWT-style stateless tokens. This lets the server reject anything it did not issue, and treat the payload as trusted.

Scry belongs to the **first** camp. A decoded cursor is re-validated and policy-filtered like any predicate (see above), so tampering is already safe. The seal is therefore **hardening**, not what authorization rests on: it adds early rejection, the opaque contract, and the confidentiality described above. Without that last point, a plain `base64` payload would be a defensible, Relay-style choice.

Two consequences of sealing it:

- **The seal hides the payload, which signing alone would not.** An HMAC signs without hiding: anyone could base64-decode the cursor and read the ordering-key values (`Name = "Alice"`, `Id = 1`). The client ordered by those columns and has already seen those rows, but an ordering key can be a [`[Sensitive]`](annotations.md#sensitive) member, and a cursor is sent in a URL. So the cursor uses authenticated **encryption** (AES-GCM) rather than a bare HMAC, as [AWS recommends](https://github.com/amazon-archives/realworld-serverless-application/wiki/List-API-Pagination) for its own pagination tokens.
- **A sealed, self-contained token depends on its key.** With the ephemeral default key, a cursor stops working after a restart or on another instance. Set a stable `CursorKey` for a deployment that is scaled out or has to survive restarts (see [Limits](#limits)).


### Handling a rejected cursor

An `Invalid paging cursor.` `400` is not always the client's fault. Besides a genuinely malformed token, a **valid** cursor also gets this response once the key that sealed it is gone: after a restart, or on a different instance, under the ephemeral default key. Treat it as *resume point lost*, and request the first page again instead of showing an error. The rows are all still there.

If the same redeploy also changed the model, the rejection also carries the [stale-client marker](schema-versioning.md#when-the-break-arrives) and reaches the client as `ScryStaleClientException`. An app that already handles that exception shows its reload prompt instead, with no paging-specific work. The plain `400` is the case that needs a path to retry from the first page.

The one rejection that *is* the client's own fault has a different message. `does not match the query's ordering` means the sort changed between pages (see [Cursor invalidation](#cursor-invalidation)). Requesting the first page again still fixes it, but the cause is in the caller rather than the deployment. A cursor with no ordering stamp is reported as `Invalid paging cursor.`, and the same retry handles it.


## Scope

The `page` terminal is for a **non-grouped** query. These are out of scope:

- **Grouped / aggregated results.** Validation **rejects** a `page` over a `GroupBy` → `Select` pipeline (`Paging is not supported over a grouped query`), and also `Skip` and `Take` after a `GroupBy`, because groups have no order to slice. A `Skip` or `Take` written before the `GroupBy` narrows the rows that are grouped.
- **`Single` / `First` terminals.** These already bound their result and take no page.
- **Nullable / nav-path / unordered keys.** These are not seek-safe, so they are paged by offset with no cursor (see [the seek-safe rule](#the-seek-safe-rule)). True keyset paging over nullable columns, aware of NULL ordering, is the remaining hard case and is not currently supported.


## Cursor invalidation

A cursor encodes a specific ordering, so changing the sort between pages makes the seek meaningless. A cursor therefore **carries a stamp of the ordering it was issued for**: the source name, and every ordering key's path and direction, including the primary key appended as the tiebreaker. Resuming with an ordering whose stamp differs gets a `400`.

The stamp exists because the failure it prevents is silent. Comparing key *counts* catches only gross mismatches, and the dangerous cases have the same shape:

| Page 1 | Page 2 | Without the stamp |
| --- | --- | --- |
| `OrderBy(_ => _.Name)` | `OrderByDescending(_ => _.Name)` | Same key count, same types. The seek takes its direction from the new request, so it returns the rows *before* the cursor, labelled as the page after it. |
| `Employee.OrderBy(_ => _.Name)` | `Order.OrderBy(_ => _.Region)` | Both seek `(string, int)` once the key is appended. The cursor's values are applied to a different source's columns. |
| `OrderBy(_ => _.Created)` | `OrderBy(_ => _.Modified)` | Two columns of the same type. The seek compares against values from a different sequence. |

Without the stamp, none of these is an error. Each produces a plausible page with rows arbitrarily skipped or repeated.

**The ordering, not the whole pipeline.** A cursor can produce a wrong page only if the order it resumes has changed. A changed *filter* does not change the order: seeking to "the rows of this set ordered after this key" stays well defined when the set narrows, so a client can filter further between pages and keep paging. Hashing the entire pipeline would have caught the same corruption, but would also have rejected that case. That is why the stamp covers only the source and the ordering.

The stamp is a fingerprint, not a security control. It is stored inside the sealed payload and only ever compared with another stamp from the same server. Its purpose is to catch a client that changes its own sort, not to resist one that forges a cursor; the seal already handles that.
