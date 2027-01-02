# Paging backward, and over nullable keys

Two additions to the cursor paging that [docs/paging.md](../docs/paging.md) describes:

- **Going back a page.** Today a cursor only moves forward.
- **Nullable ordering keys.** Today an ordering over one gets no cursor and is paged by offset.

Neither changes the request, `WireFormat.Version` or the schema stamp. A page answer gains one optional member, and a cursor issued today still resumes.

| Question | Decision |
| --- | --- |
| How a client asks to go back | The answer carries a second cursor, `previous`. The client passes it where it passes `cursor` today. |
| Where the direction is kept | In the cursor's sealed ordering stamp, so a server older than this one refuses it. |
| `previous` on the first page | Null. |
| `hasMore` after going back | True: the row the caller came from follows. |
| A second query to find out | Never. |
| The last page directly | Left out. |
| Where nulls sort | Where the database puts them by default. `ORDER BY` is not rewritten, and the seek predicate is written to agree. |
| A provider whose null order is not known | No cursor over a nullable key, as now, unless the host says with `ScryOptions.NullOrder`. |


## 1. How a client asks to go back

`ScryPage<T>` gains `Previous`, written as `previous` and left out when null:

```json
{ "items": [...], "hasMore": true, "cursor": "…", "previous": "…" }
```

A client passes either token in the `cursor` of the same `page` operator. The server reads which way to go from the token.

**Why not a direction in the request.** `PageOp(Size, Cursor)` could gain a `Before`. A request is read strictly, so a server released today would refuse the new member, and both clients would need a second way to ask. With the direction in the token, a request for the page before has the shape of any other page request, and every transport, cache, audit and limit already handles it.

**Released clients ignore the new member.** The C# client reads a page through `ScryJson.Options`, which refuses an unknown member on a request and skips one on a response. The TypeScript client copies the members its plan for a page names, and reads nothing else. Neither needs to know that `previous` exists.

**In C#, `Previous` is a property and not a fourth constructor parameter.** A fourth parameter would change the constructor's and `Deconstruct`'s signatures for code already compiled against `ScryPage<T>`.


### The direction is part of the ordering stamp

A cursor's payload holds the key values and a stamp of the ordering they were read in. The stamp of a cursor that goes back is taken over the same text with one more line, `back`. On resume the server compares the cursor's stamp with the forward stamp, then with the backward one, and refuses a cursor that matches neither.

The obvious alternative is a `back: true` member beside the keys. It is wrong during a rolling deployment. The payload is read leniently, so a node still running the released version would skip the member, seek forward from a cursor meant to go back, and answer a wrong page. With the direction in the stamp, that node finds that the stamp is not its ordering's and answers `InvalidCursor`.

The direction can no more be altered than the keys can: the payload is sealed with AES-GCM, and a changed byte does not decrypt.

The nonce is made from the payload as it is now, so the page before is one URL however often it is asked for, and a cache can confirm it with a `304`. An ordering over a `[Sensitive]` member keeps its random nonce in both directions.


## 2. What each page says

Going back reverses every ordering key, seeks the other way, and takes one row more than the page holds. The rows are turned around before they are written, so they are always in the order the query asked for.

| Page | `hasMore` | `cursor` | `previous` |
| --- | --- | --- | --- |
| The first, asked for with no cursor | From the extra row | After the last row, if there is more | Null |
| Reached by `cursor` | From the extra row | After the last row, if there is more | Before the first row |
| Reached by `previous`, with more rows before it | True | After the last row | Before the first row |
| Reached by `previous`, with none before it | True | After the last row | Null |
| Reached by `cursor`, and empty | False | Null | Null |
| Reached by `previous`, and empty | True | Null | Null |
| Paged by offset, or not seek-safe | From the extra row | Null | Null |

**No second query.** The extra row says whether there is anything further in the direction asked. The other direction is known from how the caller got here: it holds a cursor made from a row on that side. That row may have been deleted since, and then the page on that side comes back empty. Asking the database would not make it certain, since the row could as well be deleted a moment after the answer.

**An empty page has no cursors,** because there is no row to make one from. Empty after going back means that no row is left before the one the caller came from, so the page that follows is the first page, and the first page is what a null cursor asks for. `hasMore: true` with no `cursor` is therefore right: a client that passes the null on gets the rows that follow. Empty after going forward means that the rest of the set has gone, and the client asks for the first page.

**A page reached by going back can be short.** Where rows were added at the start since, going back arrives at a first page with fewer rows than the page size. Filling it up would take a second query. Its `cursor` carries on from its last row, so nothing is skipped or repeated.

**Going back and then forward gives the same cursors.** The `cursor` of a page reached by going back is made from its last row, as it was when the page was first read, and equal payloads seal to equal bytes. The page after it is a URL the client may already hold an answer to.


## 3. The last page directly

Left out. A query with its ordering reversed has the last page as its first, and that needs nothing new. A cursor that says "from the end" is cheap for the server to answer, but every answer would have to carry it, the first page's included, or the request would have to change to ask for it.


## 4. Where nulls sort

Databases do not agree. SQL Server, SQLite and MySQL order null as the smallest value: first in an ascending order and last in a descending one. PostgreSQL and Oracle order it as the largest. An in-memory source is ordered by .NET's comparers, where null is the smallest.

A comparison with null is not true in SQL, so a seek that compares and nothing else loses rows. With nulls as the smallest value, `rank < 5` leaves out the nulls that come before 5, and `rank > NULL` matches nothing at all.

**The `ORDER BY` is not touched.** The seek predicate is written for the order the database uses. For a key `k`, a cursor value `c`, and the direction the seek moves in once the key's own direction and the page's are both counted:

| Moving towards | `c` is a value | `c` is null |
| --- | --- | --- |
| Null (smaller values where null is the smallest, larger ones where it is the largest) | `k IS NULL OR k < c` (or `k > c`) | Nothing: the term is left out |
| Away from null | `k > c` (or `k < c`) | `k IS NOT NULL` |
| Equal, for the keys after it | `k = c` | `k IS NULL` |

For a key compared by a method, which is text, a `Guid` and a `bool`, the second row also says `k IS NOT NULL`. The database does not need it. The same predicate filters a POCO source in .NET, where the method has an answer for null, or throws.

Every source that pages by cursor has a key that is never null, and the key is always in the ordering, so at least one term is left.

**The alternative is to force the order,** with `ORDER BY CASE WHEN k IS NULL THEN 0 ELSE 1 END, k`. It is right on every database without knowing anything about it. It is also an expression no ordinary index is sorted by: every page, the first one included, would read and sort every row that matched. A query over a nullable key that reads the first 20 rows off an index today would stop doing so. Left alone, the `ORDER BY` costs an index nothing.

**How the order is known.** The provider's name, `Database.ProviderName`, which EF Core itself has, so `Scry.Server` still needs no reference to `Relational`:

| Provider | Null is |
| --- | --- |
| `Microsoft.EntityFrameworkCore.SqlServer`, `.Sqlite`, `.InMemory`, `Pomelo.EntityFrameworkCore.MySql`, `MySql.EntityFrameworkCore` | The smallest |
| `Npgsql.EntityFrameworkCore.PostgreSQL`, `Oracle.EntityFrameworkCore` | The largest |
| A POCO source, whatever the provider | The smallest |
| Any other | Not known |

An order that is not known is not guessed. A wrong guess does not fail; it ends the list early, with no error. Such a query keeps what it has now: offset paging with no cursor.

**`ScryOptions.NullOrder`** is for a host that knows better: a provider that is not in the table, or a database that differs from what its provider is for, such as CockroachDB behind Npgsql, which puts nulls first. It is null by default, which means "by provider". It describes the database and changes no statement.

**Non-nullable keys are unchanged.** A key that the model says is never null takes the same path and gives the same expression as before. `PageSqlTests.ForwardOverKeysThatAreNeverNull` was recorded from the server as it was before this change, and holds the statements to it.


## 5. Queries that had no cursor before

An ordering over a nullable key now answers with a `cursor` where there was none. An existing client sees:

- **Paging with `Skip`: no difference.** A `Skip` or `Take` still means offset paging, with no cursor.
- **Code that passes `cursor` back when there is one:** it starts to seek. That is how it already behaves for every other ordering.
- **Code that ignores `cursor`:** a longer answer, and nothing else.
- **The first page's statement gains the key as a tiebreaker,** as it has for any seek-safe query. Rows that tie on the nullable key used to come back in whatever order the database chose, and now come back in the order of the key. On SQL Server an index on the nullable column already holds the clustered key after it, so the index still gives the order.


## 6. What stays refused

- **Masked members.** One reads as null wherever it is hidden from the caller, whatever its column holds. Two callers, or one caller before and after a grant, see different orders. Being able to seek past a null does not change that.
- **Navigation paths and computed keys.** Out of scope, as before.
- **A source with no key, a view, an unmapped member, and a key of a type the seek cannot compare** (a `byte[]`).
- **Anything after the ordering that changes the rows,** and any `Skip` or `Take`.

A nullable key does not weaken the tiebreaker: a primary key is never null, and a POCO's key must still be declared not null.


## 7. Cursors already issued

| Cursor | Here |
| --- | --- |
| Issued by the released server | Resumes. The text a forward stamp over non-nullable keys is taken from has not moved, and neither has the payload, so the new server mints the same bytes for the same row. A test holds a cursor recorded from the old code to both. |
| Issued by this server, going back, sent to a node still on the released version | Refused with `InvalidCursor`: the stamp is not that ordering's. |
| Issued by this server over a nullable key, sent to such a node | Refused with `InvalidCursor`: that node says the query is not seek-safe. |
| Issued while a key was nullable, sent after a migration made it required, or the other way round | Refused with `InvalidCursor`. |
| Issued where null was the smallest, sent where it is the largest | Refused with `InvalidCursor`. |

The last two hold because the stamp of an ordering names, for each nullable key, where its nulls sort. Nothing that carries those words has been issued before, so adding them costs no cursor already held. Without them, a null held for a text key that is now required would be compared as `k > NULL` and answer an empty page.


## What this touches

- **Server:** `QueryExecutor.Page` and `PlanSeek`, `ExpressionBuilder.BuildSeekPredicate`, `CursorCodec.OrderStamp`, `ResponseWriter.WritePageAsync`, `ScryOptions.NullOrder`. The validator does not change.
- **Clients:** `ScryPage<T>.Previous`, and `previous` on the TypeScript `Page<R>`. No new call in either.
- **Disclosure audit:** nothing. The rows are turned around, and the extra one dropped, before the capture sees them, so the record holds the rows that were sent, in the order they were sent.
- **Masks, row policies, limits:** nothing. The seek is a `Where` after the policies, the page size is checked by the validator before the cursor is opened, and the extra row is fetched in both directions.

**Snapshots.** `previous` is written only where there is one, and every page answer recorded so far is a first page or an offset page, so none of them gains it. `TypeScriptFixtureTests`' `wire.verified.mts` does: it lists the members of `ScryPage`.
