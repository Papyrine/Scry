# Wire format

`Scry.Wire` defines the serializable query AST that the client and the server share. It is a **restricted, closed node vocabulary**, not general expression-tree serialization. Because the vocabulary is closed, the server can validate every query exhaustively.

Code rarely constructs these types by hand: the client translator emits them and the server consumes them. This page is the reference for anyone writing another client, debugging a request, or reviewing the surface. [Writing queries](querying.md) covers the C# that produces each shape.


## Serialization

All (de)serialization goes through `ScryJson`, whose options are part of the contract:

- Property names are **camelCase**.
- Dictionary keys (result rows) are **camelCase**.
- Enums are written as **names**, never numbers, with no naming policy applied.
- Null-valued **properties** are omitted, so optional AST members such as `predicate`, or a null constant's `value`, do not appear. Result rows are dictionaries, not properties, so an explicit `null` column is still written.
- Polymorphic types use a `$type` discriminator, which must be the **first** property of its object. An object whose `$type` is missing, or comes after another property, is refused, so a client that builds a node by spreading or merging other objects has to write `$type` first.
- Deserialization is **fail-closed**: unknown discriminators and malformed JSON throw `ScryWireException` instead of being skipped. So does a required member that is absent or null, such as a `where` with no `predicate` or a request whose `root` is `null`. It is not read as its default value.

None of these can be configured; [Why the options aren't configurable](#why-the-options-arent-configurable) explains why.


## Endpoints

`MapScry(pattern)` maps these routes, all under one pattern so that one authorization convention covers every one of them (see [Mapping the endpoint](server.md#mapping-the-endpoint)). A route that is off is not mapped at all, so a request to it gets the host's `404`, or `405` for the `GET` forms.

| Method | Route | Mapped | Request | Response |
| --- | --- | --- | --- | --- |
| `POST`, `QUERY` | `{pattern}` | Always | A [query](#request) | A [response](#response) |
| `GET` | `{pattern}?q=…` | When `QueryUrlLimit` is above 0 (the default) | A query, in [the URL form](#the-url-form) | A response, or a `304` |
| `POST`, `QUERY` | `{pattern}/stream` | Always | A query | [Streamed rows](#streamed-results) |
| `POST`, `QUERY` | `{pattern}/batch` | Always | Several queries | [A batch of results](#batched-queries) |
| `GET` | `{pattern}/batch?q=…` | When `QueryUrlLimit` is above 0 (the default) | Several queries, in [the URL form](#the-url-form) | A batch of results, or a `304` |
| `POST`, `QUERY` | `{pattern}/attachment` | Always | [An attachment request](#attachment-retrieval) | The raw bytes |
| `POST`, `QUERY` | `{pattern}/subscribe` | When `MaxSubscriptions` is above 0 | A query | [Events](#live-queries) |
| `POST` | `{pattern}/command` | When `MaxPendingCommands` is above 0 | [A command](#commands) | A receipt, or events |
| `GET` | `{pattern}/command/{id}` | When `MaxPendingCommands` is above 0 | — | The same as the command's own response |
| `GET` | `{pattern}/capabilities` | When `MaxPendingCommands` is above 0, or the model declares a [capability](capabilities.md) | — | [What the caller may do](#commands) |
| `GET` | `{pattern}/command/mailbox` | When commands are on and the host keeps [a command mailbox](command-mailbox.md) | — | [Events](#the-command-mailbox), each a `CommandMailbox` |
| `POST` | `{pattern}/command/mailbox/ack` | The same | A `CommandAcknowledgement` | `204` |

A [`QUERY`](https://www.rfc-editor.org/rfc/rfc10008.html) is read and answered exactly as a `POST` of the same body is. Only its `Cache-Control` differs, since the answer to a `QUERY` may be stored: see [HTTP headers](#http-headers).

A client generated from the model DLL learns the schema from the generator; any other client can read it from the server's [introspection](introspection.md) document.


## Request

```json
{
  "version": 1,
  "root": "Employee",
  "pipeline": [ ... ]
}
```

| Field | Meaning |
| --- | --- |
| `version` | Wire format version. The server rejects anything below 1, or newer than it understands. |
| `root` | The source name — the allow-listed type name, or the attribute's [`Name`](annotations.md#naming-a-source) when set. |
| `pipeline` | Ordered [operators](#operators), applied left to right. |
| `stamp` | Optional. The [schema stamp](#schema-stamp) of the model the client was generated against. Omitted when unknown. |

Because `root` is part of the contract, prefer setting `Name` over relying on the type name if the CLR type is likely to be renamed.

`QueryRequest.Create(root, pipeline)` fills in the current wire version (`WireFormat.Version`), and takes an optional schema stamp.


### One spelling per request

The server reads a request strictly, so that one query is sent as one byte string. The ETag, the URL form, and the audit fingerprint are all computed over the bytes, so two spellings of one request would produce two of each. The rules are:

- Enum names are matched **case-sensitively** (`"op":"Equal"`, never `"equal"`).
- A property named twice in one object is refused, rather than the last one winning.
- A member the vocabulary does not name is refused rather than skipped.
- `version` must be at least 1.
- A projection or join result cannot use one name twice, two names that a row would write the same way once camel-cased, or a name starting with `$`, which the wire reserves for its own markers.

Breaking any of these rules is a `400` that names the rule.

Some differences are still read as the same request. Property names are matched without regard to case (`ScryJson` sets `PropertyNameCaseInsensitive`), so `"Version"` reads the same as `"version"`. An enum can also arrive as its number, which the validator checks against the values the enum declares. Whitespace, string escapes and the order of the properties after `$type` are read as written, not normalised. A client that writes the camelCase names, the enum names and the property order this page shows sends one spelling, and both shipped clients do.


### The URL form

A request can be sent in one of two ways, and the JSON above is identical in both. So is the JSON of a [batch](#batched-queries), which has the same two forms at `{pattern}/batch`. As a body:

```
POST {pattern}
Content-Type: application/json

{"version":1,"root":"Employee","pipeline":[...]}
```

Or, when it is short enough, as a URL, with the serialized request compressed, and then base64url-encoded into a single `q` parameter:

```
GET {pattern}?q=q1YqSy0qzszPU7Iy1FEqys8vUbJScs0tyMmvTE1V0lEq...
```

| | |
| --- | --- |
| Parameter | `q` (`QueryUrl.Parameter`) |
| Encoding | The UTF-8 JSON, compressed with [raw DEFLATE](https://www.rfc-editor.org/rfc/rfc1951) (no zlib or gzip header), then base64url, unpadded (`QueryUrl.Encode`) |
| Limit | `ScryOptions.QueryUrlLimit`, by default `QueryUrl.MaxLength` (4096 encoded characters). Every response carries it in the `Scry-Url-Limit` header. The header is advisory: a longer URL is still answered, since the limit describes the hops in between rather than the server. |
| Over the limit | sent as a body instead |
| Most a URL may hold | 64 KB of JSON once decompressed (`QueryUrl.MaxRequestLength`). Decompression stops there, and the request is refused. |

`MapScry` maps `GET` and `POST` on the same pattern to the same handler, so the two forms get the same validation, the same allow-list and the same policies. The answers differ only where the transport does: a `GET` answer carries `Cache-Control: private, no-cache` and can be a [`304`](caching.md) when the host has set `QueryFreshness`, only a `GET` can be refused with [`requiresBody`](#the-error-body), and only a body must be declared `application/json`. The form is not a property of the query. A client can send either, and the server accepts both. A `QueryUrlLimit` of `0` is the exception: `MapScry` then maps no `GET` route, a `GET` gets the host's `405`, the `Scry-Url-Limit` header says `0`, and the client sends every query as a body. [Which transport a query gets](caching.md#which-transport-a-query-gets) shows how the client chooses between the two forms.

A URL is logged by every hop it passes through, and appears in the `Referer` of the page's next request, constants included. Mark a member [`[Sensitive]`](annotations.md#sensitive), and the client sends any query that compares it with a constant as a body, whatever its length. A server that marks a member the client was generated before refuses the URL with [`requiresBody`](#the-error-body), and the client sends the same request again as a body.

Decoding fails closed, like the rest of the wire: a `q` that is missing, is not base64url, does not decompress, holds more than a URL may, or does not parse as a request is a 400, never a partial query.

Two libraries may compress one request into different bytes, so a request has one JSON spelling but not one URL. Nothing depends on that: the server reads both, and a cache belongs to one client, which compresses the same request the same way each time. Nothing but the length is gained by compressing, and a URL is as readable to whoever holds it as before.

[Why a query can travel in a URL](#why-a-query-can-travel-in-a-url) explains the choice of `GET`, of compression and of base64url.


## Operators

Each pipeline entry is an object whose `$type` names the operator:

| `$type` | Payload | Meaning |
| --- | --- | --- |
| `where` | `predicate: Node` | Filter. After `groupBy` it filters the groups. |
| `orderBy` | `key: Node`, `descending: bool` | Primary ordering. |
| `thenBy` | `key: Node`, `descending: bool` | Secondary ordering. Directly after `orderBy` or another `thenBy`. |
| `skip` | `count: int` | Skips `count` rows. Needs an ordering before it. |
| `take` | `count: int` | Takes at most `count` rows. Needs an ordering before it. A `count` above `MaxPageSize` is rejected. |
| `select` | `projection: Projection` | Projects to the requested shape. At most one. |
| `selectMany` | `path: string` or `string[]` | Replaces the row with the elements of a `[QueryableCollection]`. At most one. |
| `ofType` | `type: string` | Narrows to a derived source, named as `root` names one. |
| `groupBy` | `keys: Node[]` | Groups by one to eight keys. Must be followed by `select`. |
| `distinct` | — | Deduplicates the projected rows. At most one. |
| `reverse` | — | Inverts the ordering. Needs an ordering before it. |
| `join` | `root`, `kind`, `outerKey`, `innerKey`, `result`, optional `innerOps` | Joins a second source. See [`join`](#join). |
| `set` | `kind`, `root`, `projection`, optional `operandOps` | Combines the projected rows with a second source. See [`set`](#set). |
| `count` / `longCount` | optional `predicate: Node` | Terminal, scalar. |
| `any` | optional `predicate: Node` | Terminal, scalar. |
| `all` | `predicate: Node` | Terminal, scalar. |
| `first` / `single` | `orDefault: bool`, optional `predicate: Node` | Terminal, single. |
| `last` | `orDefault: bool`, optional `predicate: Node` | Terminal, single. Needs an ordering before it. |
| `aggregate` | `function`, `selector: Node` | Terminal, scalar. Folds the whole sequence with `Sum`, `Average`, `Min` or `Max`. Comes before any `groupBy` or `select`. |
| `page` | `size: int?`, `cursor: string?` | Terminal, page. A bounded page of rows. Needs an ordering before it. A null `size` uses `DefaultPageSize`, capped at `MaxPageSize`, and a `size` above `MaxPageSize` is rejected. `cursor` resumes from another page (keyset): after it with that page's `cursor`, before it with its `previous`. See [Paging](paging.md). |
| `ignoreQueryFilters` | — | Reads past the model's query filters, for the whole query. First in the pipeline, at most once, and never in a side pipeline. Refused unless the host allows it, and as a 403 for a caller its policy refuses. See [Query filters](query-filters.md). |

A pipeline has at most one terminal, and nothing can follow it. A pipeline that ends without one returns its rows as a `List`.

Where each operator may stand is set out in [Ordering rules](querying.md#ordering-rules). The server applies those rules to every request, however it was written.


### `join`

```json
{
  "$type": "join",
  "root": "Department",
  "kind": "Inner",
  "outerKey": { "$type": "member", "path": "DepartmentId" },
  "innerKey": { "$type": "member", "path": "Id" },
  "result": [
    { "name": "Employee", "side": "Outer", "path": "Name" },
    { "name": "Department", "side": "Inner", "path": "Name" }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `root` | The second source, resolved through the same allow-list as the request's own root. |
| `kind` | Which rows the join keeps (below). |
| `outerKey`, `innerKey` | Scalar expressions, each read against its own side. A composite key is a [`compositeKey`](#compositekey) on both sides, with the same number of parts. The two keys must produce the same type. |
| `result` | The join's projection. Each member has a `name`, the `side` it reads (`Outer` or `Inner`), and a `path` on that side. In a `Group` join, an inner member carries an `aggregate` instead, written without `$type` and with an empty `path`, because the group can only be folded. |
| `innerOps` | Optional. A side pipeline on the inner side: `where` operators, then an `orderBy` with any `thenBy`, bounded by `skip`, `take` or both. Absent when the join reads the whole inner source. |

| `kind` | C# | Keeps |
| --- | --- | --- |
| `Inner` | `Join` | Only rows with a match on both sides. |
| `Left` | `LeftJoin` | Every outer row, with nulls where the inner side has no match. |
| `Right` | `RightJoin` | Every inner row, with nulls where the outer side has no match. The outer side cannot be narrowed: a `where`, `ofType`, `skip` or `take` before the join, or a row policy on the outer source, is refused. |
| `Group` | `GroupJoin` | Every outer row, paired with its matching inner rows as a group. The group is only ever aggregated, because a projected group would make the response nested. |

A join has its own projection, `result`, rather than a following `select`, and a query has at most one join. It cannot follow a `groupBy`, a `select` or a `distinct`. Only `count`, `longCount`, `any`, `first` and `single` can follow a `join`, each without a predicate; with none of them, the joined rows are returned as a list.


### `set`

```json
{
  "$type": "set",
  "kind": "Union",
  "root": "OrderLine",
  "projection": {
    "members": [
      { "name": "Region", "value": { "$type": "node", "node": { "$type": "member", "path": "Sku" } } },
      { "name": "Amount", "value": { "$type": "node", "node": { "$type": "member", "path": "Price" } } }
    ]
  }
}
```

| `kind` | C# | Rows |
| --- | --- | --- |
| `Union` | `Union` | Rows of either side, deduplicated. |
| `Concat` | `Concat` | Rows of either side, keeping duplicates. |
| `Intersect` | `Intersect` | Rows on both sides. |
| `Except` | `Except` | Rows on the first side that are not on the second. |

A `set` follows the query's `select` and combines its rows with the rows of the source `root`. A query has at most one, and it cannot follow a `groupBy`, a `distinct` or a `join`. `projection` is the second side's own projection. It must list the same member names, in the same order, as the first side's, and both must be flat lists of at most eight members. The second side can carry `operandOps`, a side pipeline under the same rules as a join's `innerOps`. Only `count`, `longCount` and `any` can follow a `set`, each without a predicate.


## Expressions

Every expression is an object whose `$type` names the node:

| `$type` | Payload | Meaning |
| --- | --- | --- |
| [`member`](#member) | `path` | A member read from the row. |
| [`element`](#element) | — | The element of a collection of values. |
| [`const`](#const) | `value`, `tag` | A constant. |
| [`binary`](#binary-and-unary) | `op`, `left`, `right` | A binary operator. |
| [`unary`](#binary-and-unary) | `op`, `operand` | `Not` or `Negate`. |
| [`call`](#call) | `function`, `target`, `arguments` | One of the known functions. |
| [`conditional`](#conditional) | `test`, `ifTrue`, `ifFalse` | C#'s `?:`. |
| [`collate`](#collate) | `target`, `match` | A case sensitivity for a text comparison. |
| [`subquery`](#subquery) | `path`, `function`, optional `predicate` and `selector` | A question about a collection on the row. |
| [`inSource`](#insource) | `value`, `root`, `selector`, optional `predicate` | Membership of another source's values. |
| [`aggregate`](#aggregate) | `function`, optional `selector`, `predicate`, `distinct` and `separator` | A fold over a group. |
| [`groupKey`](#groupkey) | `index` | The grouping key, by position. |
| [`compositeKey`](#compositekey) | `parts` | A join key of several parts. |


### `member`

```json
{ "$type": "member", "path": "Name" }
{ "$type": "member", "path": ["Manager", "Name"] }
```

A navigation path of allow-listed property names. Each segment is validated against the allow-list of the type reached so far, and every segment except the last must be a reference navigation.

A path naming a single member is written as a bare string, and a path naming any other number of members as an array. The two spellings are not interchangeable: `["Name"]` is **rejected**. So a path has exactly one encoding, and two requests that mean the same thing cannot differ in bytes. Every `path` on the wire follows this rule, not only this node's: `selectMany`, `subquery`, `nested`, and a join's projected members work the same way.


### `element`

```json
{ "$type": "element" }
```

The element of the collection a `subquery` is reading. It is the counterpart of `member` for a [collection of **values**](querying.md#collection-subqueries) rather than of rows: the elements of such a collection have no member to name. `Tags.Any(_ => _ == "urgent")` is a `binary` of an `element` and a `const`; `Scores.Sum()` is a `subquery` whose `selector` is an `element`.

It has no payload, and is valid **only** where the row being read is a value. The server rejects it anywhere else, because there it would name a whole row, and a query cannot compare, order by, or project a whole row.


### `const`

```json
{ "$type": "const", "value": "FullTime", "tag": "Enum" }
```

`value` is the constant's invariant-culture string form, and is omitted for a null constant. `tag` records the constant's CLR type on the client:

| `tag` | Written for | `value` |
| --- | --- | --- |
| `Null` | `null` | Omitted. |
| `String` | `string`, `char`, `TimeOnly`, `TimeSpan`, `DateTimeOffset`, the [NodaTime](nodatime.md) types, and any type with no tag of its own | The text. The temporal types use the round-trip forms below. |
| `Boolean` | `bool` | `true` or `false`. |
| `Int32` | `int`, `short`, `byte`, and `DayOfWeek` | The number. `DayOfWeek` travels as its number because the server computes a day of the week as one. |
| `Int64` | `long` | The number. |
| `Decimal` | `decimal` | The number. |
| `Double` | `double`, `float` | The number. |
| `DateTime` | `DateTime` | The round-trip form below. |
| `DateOnly` | `DateOnly` | `yyyy-MM-dd`. |
| `Guid` | `Guid` | The GUID. |
| `Bytes` | `byte[]` | Base64. |
| `Enum` | Any other enum | The member name. A combined `[Flags]` value is written as `Enum.ToString` writes it: `"Parking, Gym"`. |

The tag is a hint, not an instruction. The server parses the value into the **member's** type at the comparison site, so `tag` never decides which CLR type is constructed. A `char` compared in C# is often promoted to an `int` first, so it can arrive as a code point instead of as the character; the server accepts either against a `char` member.

#### Temporal spellings

Every temporal value is sent in its **round-trip** form, so the text contains the whole value rather than whatever a default `ToString` would print:

| CLR type | `tag` | wire text |
| --- | --- | --- |
| `DateTime` (`Utc`) | `DateTime` | `2026-09-03T00:00:00.0000000Z` |
| `DateTime` (`Unspecified`) | `DateTime` | `2026-09-03T00:00:00.0000000` |
| `DateTime` (`Local`) | `DateTime` | `2026-09-03T00:00:00.0000000` — see below |
| `DateOnly` | `DateOnly` | `2026-09-03` |
| `TimeOnly` | `String` | `05:06:07.1230000` |
| `TimeSpan` | `String` | `01:02:03.4560000` |
| `DateTimeOffset` | `String` | `2026-03-04T05:06:07.1230000+02:00` |
| NodaTime `Instant` | `String` | `2026-09-03T05:06:07.123Z` |
| NodaTime `LocalDate` | `String` | `2026-09-03` |
| NodaTime `LocalTime` | `String` | `05:06:07.123` |
| NodaTime `LocalDateTime` | `String` | `2026-09-03T05:06:07.123` |
| NodaTime `OffsetDateTime` | `String` | `2026-09-03T05:06:07.123+02:00`, and `Z` for an offset of zero |

A `DateTimeOffset` keeps its own offset: the offset is part of the value, and the server parses it back whole.

A [NodaTime](nodatime.md) value always has its seconds, and a fraction only where it is not zero, without trailing zeros, up to nine digits. A date is the ISO calendar's. An answer writes the same text, so a row's value can be sent back as it came. They take no tag of their own, since the server reads a constant by the member beside it: an older server does not expose the member, and refuses its name as it does any other it does not know.

A `DateTime` does **not** carry an offset. A `Local` value is flattened to the wall-clock time it represents, and the wire does not distinguish `Local` from `Unspecified`. If the text carried an offset, the server would read it back in the *server's* time zone (`DateTime.Parse(…, RoundtripKind)` converts text with an offset into local time), and the provider would bind the resulting wall-clock time. One request would then mean a different moment on two deployments. The same dependency on the environment is why [`DayOfWeek`](querying.md#functions) is composed by hand, and why the wire has no `LocalDateTime` reading of an offset. A constant must not bring it back in. Because the value is flattened, the wall-clock time the client wrote reaches SQL unchanged, wherever the server runs.

A [paging cursor](paging.md) encodes its ordering-key values in the same forms, for the same reason: if a key were encoded differently from a constant of the same value, the seek predicate would compare it against something else. Enum keys are the exception. A cursor writes an enum key as its number, since a column can hold a value the enum does not declare (see [cursor format](paging.md#cursor-format)).


### `binary` and `unary`

```json
{
  "$type": "binary",
  "op": "GreaterThan",
  "left":  { "$type": "member", "path": "Amount" },
  "right": { "$type": "const", "value": "100", "tag": "Decimal" }
}
```

| `op` | C# |
| --- | --- |
| `Equal`, `NotEqual` | `==`, `!=` |
| `LessThan`, `LessThanOrEqual`, `GreaterThan`, `GreaterThanOrEqual` | `<`, `<=`, `>`, `>=` |
| `AndAlso`, `OrElse` | `&&`, `\|\|` |
| `Add`, `Subtract`, `Multiply`, `Divide`, `Modulo` | `+`, `-`, `*`, `/`, `%`. A `+` with a text operand is sent as the `StringConcat` [function](#call), not as `Add`. |
| `Coalesce` | `??`, which needs a nullable left operand |

A `unary` node has an `op` of `Not` (`!`) or `Negate` (unary `-`), and an `operand`.

When one side is a constant, its type is inferred from the other side, and nullable/non-nullable operands are coerced to match.


### `call`

```json
{
  "$type": "call",
  "function": "StringStartsWith",
  "target": { "$type": "member", "path": "Name" },
  "arguments": [ { "$type": "const", "value": "A", "tag": "String" } ]
}
```

`function` names one of the functions below. There is no free-form method name anywhere in the format, so this list is the complete set of behaviour a client can request. `target` is the value the function reads, and `arguments` holds the rest, in order. `arguments` is always written, as `[]` for a function that takes none.

**Arity decides validity.** The server checks the number of arguments against the function before anything is rebound, and refuses any other number: `Function 'StringReplace' does not take 1 argument(s).` A constant index or length below zero (`StringSubstring`, `BytesElementAt`) is refused too. Whether the target's type supports the function, such as a date part of a number, is checked when the server rebinds the call, and is also a `400`. An optional target is unwrapped before the function reads it. [Functions](querying.md#functions) maps each one to the C# that produces it.

**Text.** The target is text, except for `StringConcat`, which converts whichever side is not. A text argument may be a `char` constant, which is sent as text.

| `function` | Arguments | Returns |
| --- | --- | --- |
| `StringContains`, `StringStartsWith`, `StringEndsWith` | 1: text | `bool` |
| `StringIndexOf` | 1: text | `int`, zero-based, or -1 |
| `StringReplace` | 2: the text to find, the text to put in its place | text |
| `StringSubstring` | 1 or 2: the start, then optionally the length (`int`) | text |
| `StringToLower`, `StringToUpper` | 0 | text |
| `StringTrim`, `StringTrimStart`, `StringTrimEnd` | 0 | text, with whitespace trimmed |
| `StringLength` | 0 | `int` |
| `StringIsNullOrEmpty`, `StringIsNullOrWhiteSpace` | 0 | `bool` |
| `StringFirst`, `StringLast` | 0 | The first or last character, or the default for empty text. |
| `StringConcat` | 1: any scalar | The target and the argument joined as text. Whichever side is not text is converted. |
| `StringFrom` | 0 | The target as text (`ToString()`). The target is any scalar except an enum. |

**Date and time parts.** The target is a `DateTime`, `DateOnly`, `DateTimeOffset` or `TimeOnly`, and only the parts its type has are available. Each takes no arguments.

| `function` | Returns |
| --- | --- |
| `DateYear`, `DateMonth`, `DateDay`, `DateDayOfYear` | `int` |
| `DateHour`, `DateMinute`, `DateSecond`, `DateMillisecond` | `int` |
| `DateMicrosecond`, `DateNanosecond` | `int`, 0 to 999, within the millisecond and within the microsecond |
| `DateDayNumber` | `int`, the days since 0001-01-01 (`DateOnly`) |
| `DateDayOfWeek` | `int`, 0 for Sunday, as `System.DayOfWeek` numbers it. The server builds the SQL itself from SQL Server's date functions, and refuses it where the SQL Server provider is not part of the application. |
| `DateDate` | The date, with the time cleared. |
| `DateTimeOfDay` | The time of day, as a `TimeSpan` since midnight. |

**Elapsed time parts.** The target is a `TimeSpan`. Each takes no arguments and returns an `int` within the unit above it, so `TimeSpanHours` is 0 to 23.

| `function` |
| --- |
| `TimeSpanHours`, `TimeSpanMinutes`, `TimeSpanSeconds`, `TimeSpanMilliseconds`, `TimeSpanMicroseconds`, `TimeSpanNanoseconds` |

**Temporal conversions and arithmetic.**

| `function` | Target | Arguments | Returns |
| --- | --- | --- | --- |
| `DateOnlyFromDateTime` | `DateTime` | 0 | `DateOnly` |
| `TimeOnlyFromDateTime` | `DateTime` | 0 | `TimeOnly` |
| `TimeOnlyFromTimeSpan` | `TimeSpan` | 0 | `TimeOnly` |
| `DateTimeFromDateAndTime` | `DateOnly` | 1: `TimeOnly` | `DateTime` |
| `UnixSecondsFromOffset`, `UnixMillisecondsFromOffset` | `DateTimeOffset` | 0 | `long`, counted from 1970-01-01 UTC |
| `DateAddYears`, `DateAddMonths`, `DateAddDays`, `DateAddHours`, `DateAddMinutes`, `DateAddSeconds`, `DateAddMilliseconds` | A temporal type with that `Add…` method | 1: a number, of the type the target's own method takes | The target's type |

**Math.** The target is a number.

| `function` | Arguments | Returns |
| --- | --- | --- |
| `MathAbs`, `MathCeiling`, `MathFloor`, `MathTruncate` | 0 | The target's type. |
| `MathRound` | 0 or 1: the digits (`int`) | The target's type. A midpoint rounds away from zero, as SQL's `ROUND` does. |
| `MathSign` | 0 | `int`: -1, 0 or 1. Built by the server from comparisons. Null stays null. |
| `MathSqrt`, `MathExp`, `MathLog10`, `MathSin`, `MathCos`, `MathTan`, `MathAsin`, `MathAcos`, `MathAtan` | 0 | `double`. The target is widened to `double`. |
| `MathLog` | 0 or 1: the base | `double`. With no argument, the natural logarithm. |
| `MathPow` | 1: the exponent | `double` |
| `MathAtan2` | 1: `x` (the target is `y`) | `double` |
| `MathMax`, `MathMin` | 1: a number | The wider of the two types. Built by the server from a comparison. A null operand makes the result null. |
| `MathDegreesToRadians`, `MathRadiansToDegrees` | 0 | `double` |

**Conversions to a number or a `bool`.** The target is text to parse, or a number that widens to the named type, which is how a cast such as `(double)member` travels. Each takes no arguments. A narrowing is refused, and text that does not parse fails at execution.

| `function` | Returns |
| --- | --- |
| `Int32From`, `Int64From`, `Int16From`, `ByteFrom` | `int`, `long`, `short`, `byte` |
| `DecimalFrom`, `DoubleFrom`, `SingleFrom` | `decimal`, `double`, `float` |
| `BooleanFrom` | `bool` |

**Binary.** The target is a `byte[]` member that is not an `[Attachment]`.

| `function` | Arguments | Returns |
| --- | --- | --- |
| `BytesLength` | 0 | `int` |
| `BytesContains` | 1: a `byte` | `bool` |
| `BytesElementAt` | 1: the index (`int`) | `byte` |

**Comparison, flags and sets.**

| `function` | Target | Arguments | Returns |
| --- | --- | --- | --- |
| `CompareTo` | A number, text or a date | 1: a value of the same type | `int`: -1, 0 or 1, or null when either side is null. Text compares under the server's collation. |
| `EnumHasFlag` | An enum member | 1: a value of the member's enum type | `bool` |
| `In` | Any scalar | 0 or more, up to `MaxInValues`, each a `const` | `bool`. SQL's `IN`; an empty set matches nothing. |


### `conditional`

```json
{
  "$type": "conditional",
  "test": {
    "$type": "binary",
    "op": "Equal",
    "left": { "$type": "member", "path": "Region" },
    "right": { "$type": "const", "value": "North", "tag": "String" }
  },
  "ifTrue": { "$type": "const", "value": "N", "tag": "String" },
  "ifFalse": { "$type": "const", "value": "S", "tag": "String" }
}
```

C#'s `?:`. `test` is a boolean expression. `ifTrue` and `ifFalse` must have the same type, which the server checks when it rebinds the expression.


### `collate`

```json
{ "$type": "collate", "target": { "$type": "member", "path": "Name" }, "match": "CaseInsensitive" }
```

Asks for a case sensitivity on a text value: `match` is `CaseSensitive` or `CaseInsensitive`. The `StringComparison` overloads of `Contains`, `StartsWith`, `EndsWith` and `Equals` produce it, wrapped around the text they compare, such as the `target` of a `StringContains` call. The request names only the sensitivity, never a collation: a collation cannot be a parameter and would reach the SQL as text. The collation that implements each sensitivity is server configuration (`CaseSensitiveCollation` and `CaseInsensitiveCollation`), and a server with no collation for the requested `match` rejects the request.


### `subquery`

```json
{
  "$type": "subquery",
  "path": "Lines",
  "function": "Any",
  "predicate": {
    "$type": "binary",
    "op": "Equal",
    "left": { "$type": "member", "path": "Price" },
    "right": { "$type": "const", "value": "25", "tag": "Decimal" }
  }
}
```

A question about a collection on the row, which the database answers with a correlated subquery. `path` names a `[QueryableCollection]` or a collection of values. Every function folds the collection to one value; none returns its rows.

| `function` | `predicate` | `selector` | Returns |
| --- | --- | --- | --- |
| `Any` | Optional | Not allowed | `bool` |
| `All` | Required | Not allowed | `bool`, true for an empty collection |
| `Count` | Optional | Not allowed | `int` |
| `Sum`, `Average` | Optional | Required | The total or the average |
| `Min`, `Max` | Optional | Required | The smallest or largest value, or null for an empty collection |

`predicate` filters the elements, and `selector` is the value folded. Both read the collection's element, against the element type's own allow-list, or through [`element`](#element) for a collection of values. A `subquery` cannot contain another `subquery` or an `inSource`.


### `inSource`

```json
{
  "$type": "inSource",
  "value": { "$type": "member", "path": "DepartmentId" },
  "root": "Department",
  "selector": { "$type": "member", "path": "Id" },
  "predicate": {
    "$type": "binary",
    "op": "Equal",
    "left": { "$type": "member", "path": "Name" },
    "right": { "$type": "const", "value": "Sales", "tag": "String" }
  }
}
```

Tests whether `value`, read from the row, is among the `selector` values of the source `root`. The database runs it as SQL's `IN (SELECT …)`. The server resolves `root` through the allow-list and applies that source's row policies before the test. The optional `predicate` filters the other source. `selector` and `predicate` read the other source, against its own allow-list, and cannot contain a `subquery`. `value` reads the row, so it can, as any other expression on the row can. No part of an `inSource` can contain another `inSource`.


### `aggregate`

```json
{ "$type": "aggregate", "function": "Sum", "selector": { "$type": "member", "path": "Amount" } }
```

| `function` | Folds |
| --- | --- |
| `Count` | The rows. Valid only in a grouped projection or filter: counting a whole sequence has its own `count` terminal. |
| `Sum`, `Average`, `Min`, `Max` | The selected values. |
| `Join` | The group's text values, joined into one string (SQL `STRING_AGG`) with `separator` between them. The values are ordered by themselves, because SQL leaves the order unspecified. Grouped only: it has no terminal form. |

`selector` is the value folded. A plain `Count` omits it, and every other function requires it. Three optional fields shape the fold:

| Field | Written in C# as | Meaning |
| --- | --- | --- |
| `predicate: Node` | `_.Where(pred).Sum(…)`, or `_.Count(pred)` | Folds only the rows that match. |
| `distinct: bool` | `_.Select(sel).Distinct().Count()` | Folds only the distinct selected values. Needs a `selector`, `Count` included. Omitted when false. |
| `separator: string` | `string.Join(", ", _.Select(sel))` | Required by `Join`, and refused by every other function. `Join` takes no `predicate` or `distinct`. |

An `aggregate` node is valid in the `select` or `where` that follows a `groupBy`, and as the `aggregate` of a `Group` join's inner member. The `aggregate` operator folds a whole sequence instead, and carries only `function` and `selector`.


### `groupKey`

```json
{ "$type": "groupKey", "index": 0 }
```

The key the query grouped by. It can be read in the `select` or `where` that follows the `groupBy`, and is rejected anywhere else. `index` selects the part of a composite key, and is zero for a single key.

A key that is a plain member is referred to by its own `member` node instead, and the server matches that path back to the key's position. `groupKey` is for keys that have no path, such as a key computed from an expression. For those, the only way to refer to the key is by its position among the query's keys.


### `compositeKey`

```json
{
  "$type": "compositeKey",
  "parts": [
    { "$type": "member", "path": "Region" },
    { "$type": "member", "path": "Grade" }
  ]
}
```

A join key of several parts, written in C# as `new {_.Region, _.Grade}`. It is valid only as a [`join`](#join)'s `outerKey` and `innerKey`. Both keys must be composite, with the same number of parts, from two to eight. The parts pair by position, and a part cannot itself be composite.


## Projections

```json
{
  "projection": {
    "members": [
      "Name",
      { "name": "ManagerName", "value": { "$type": "node", "node": { "$type": "member", "path": ["Manager", "Name"] } } }
    ]
  }
}
```

A projection member has two spellings. As with a [member path](#member), each case has exactly one correct spelling.

A member that reads the member of the same name is sent as a **bare string**. Its name and the single-segment path it reads are the same token, and writing that token twice adds nothing. Every member of a [default projection](querying.md#without-a-select) is of this kind, so this form makes up most of what a query without a `Select` sends.

Every other member is sent as an **object** with `name` and `value`: a member whose name differs from what it reads, one that reads through a navigation, and one whose value is not a member read at all. A member that qualifies for the string form but arrives as an object is refused. So two requests that mean the same thing have the same bytes, which the `ETag` and everything else keyed off a request already assume.

`value` is one of three kinds, named by its own `$type`:

| `$type` | Payload | Produces |
| --- | --- | --- |
| `node` | `node: Node` | A scalar leaf, or an aggregate in a grouped select. |
| `nested` | `path: string` or `string[]`, `projection: Projection` | A nested JSON object built from a navigation. |
| `collection` | `path: string` or `string[]`, optional `predicate: Node`, and one of `selector: Node` or `projection: Projection` | A JSON array built from a `[QueryableCollection]`: one value per element under `selector`, or one object per element under `projection`. |

A projection must have at least one member. Outside a grouped select, a `node` value must read at least one member of the row: a constant alone is refused. Nested projections are not allowed in a grouped select.

A `nested` value can hold another, whose `path` starts from where the outer one's ends. `MaxNavigationDepth` caps the navigations from the row down, counted across every `path` on the way.

A `collection` can only be a top-level member. Its `predicate`, `selector` and `projection` read the collection's element, and none of them can contain a `subquery`, an `inSource` or another `collection`. Its `projection` can hold `nested` values, and the collection's own `path` counts towards their depth.

A server from before the `projection` of a `collection` could hold a `nested` value refuses one that does with a `400`. The wire version did not change.


## Response

```json
{
  "version": 1,
  "kind": "List",
  "payload": [ { "name": "Alice", "status": "FullTime" } ],
  "stamp": "9PcWs1g22NAOclcT"
}
```

| Field | Meaning |
| --- | --- |
| `version` | The server's wire format version. |
| `kind` | What `payload` holds (below). |
| `payload` | The result. |
| `stamp` | The server's [schema stamp](#schema-stamp). |
| `enumAliases` | Optional. Renamed enum values (below). |
| `multiple` | Optional. `true` where a `single` matched more than one row (below). |

| `kind` | `payload` |
| --- | --- |
| `List` | An array of projected row objects. |
| `Single` | One projected row object, or `null` where no row matched, and where a `single` matched more than one. |
| `Scalar` | A bare value (`int` for `count`, `bool` for `any`). |
| `Page` | A `ScryPage` envelope: `{ items: [...], hasMore: bool, cursor: string, previous: string }`. `cursor` and `previous` lead to the pages after and before this one. Each is written only for a seek-safe page that has such a page beside it, and omitted otherwise. See [Paging](paging.md). |

The client checks that `kind` matches the terminal it sent and throws `ScryWireException` if it does not.

A `first`, `single` or `last` that found no row is answered, not refused, with a `null` payload, whether or not its `orDefault` is set. A `single` that found more than one row is answered with a `null` payload and `multiple: true`, so nothing of either row is sent. What that means is the client's to say, as LINQ's terminal says it: an empty answer to a terminal without `orDefault` is an error, and so is `multiple` whatever the terminal. The C# client throws `InvalidOperationException` for each, and the TypeScript client an `Error`.

`stamp` is included in **every** successful response. A client compares it with its own stamp to notice that the model has drifted. Over HTTP the same value is also sent as the `Scry-Schema-Stamp` header, which covers *error* responses too, where there is no body to read it from. Every other transport, such as the SignalR hub or a host that calls `ScryProcessor` directly, uses the body, so [drift detection](schema-versioning.md#detecting-a-stale-client) does not depend on HTTP.

`enumAliases` is optional and **additive**. It appears only when the request's schema stamp differs from the server's and the model declares enum value renames with `[PreviousNames]` ([Annotations](annotations.md#renaming)). Each entry maps the name a value is serialized under in the payload to the names the value was previously exposed under:

```json
{
  "version": 1,
  "kind": "List",
  "payload": [ { "name": "Carol", "status": "Contractor" } ],
  "stamp": "9PcWs1g22NAOclcT",
  "enumAliases": [ { "enumName": "Status", "valueName": "Contractor", "previousNames": [ "Freelancer" ] } ]
}
```

The payload itself always uses the **current** name. The aliases are a translation table for a reader generated before the rename, never a second serialization. A reader that does not understand the field ignores it.

A request that does not produce a result gets a [`ScryError`](#the-error-body) instead, with one of the statuses in [Status codes](#status-codes).

**A response declares its length when it can.** The server writes the envelope into a buffer. If the whole envelope fits under the server's [`ResponseSpillThreshold`](server.md#response-size) (64 KB by default), it is sent as one body with a `Content-Length`. A larger result is sent as it is written instead, without a length: the response is chunked, and its status was committed before the last row was read.

Past the threshold, the status is already sent, so a later failure cannot become a `400` or a `500`. The server cuts the response short instead, and a reader can always tell. The envelope's closing `stamp` is written only after the last row, and the host ends a cut response abnormally: HTTP/1.1 closes the connection with no terminating chunk, and HTTP/2 resets the stream. A reader must treat a body that ends early as a failure. [Streamed results](#streamed-results) have the same problem, and solve it with a closing marker. A response with [binary parts](#binary-transfer) is never sent early, whatever the threshold, because its parts have to come before the JSON that references them.


### Streamed results

A request sent to the [`…/stream` endpoint](server.md#mapping-the-endpoint) gets a newline-delimited JSON response (`application/x-ndjson`) instead: one JSON value per line, with a marker line before and after the rows.

```
{"$scry":"begin","version":1,"stamp":"WsQ9hxzDNvqFuufg"}
{"name":"Aaron","status":"FullTime"}
{"name":"Alice","status":"FullTime"}
{"$scry":"end"}
```

The rows between the markers are exactly the objects in a `list` payload, so a reader materializes them the same way. The opening marker carries what the envelope of a single response carries: the version, the schema stamp, and any enum aliases, under the same rule as [above](#response).

The `$scry` property distinguishes a marker from a row. It is always the marker's **first** property, so a reader can decide from the first property name alone, without tokenising a whole row to find out that it is one. The server refuses a projected member name that starts with `$`, so no row can collide with a marker. A C# client could not write such a name anyway, but a client in a language whose identifiers can start with `$`, or an agent writing the wire by hand, could.

**The closing marker is load-bearing.** A stream commits to a success status before it writes its first row, so a failure after that point cannot become a `400` or a `500`. Without an explicit end, a truncated response (from a dropped connection, a faulting provider, or a killed server) would look exactly like a complete one, and a reader would silently return a short answer. So a reader must require the marker, and fail if it is missing. When the server does notice a failure, it closes the stream with an error marker instead:

```
{"$scry":"error","error":"The query returned more than the maximum of 1000 streamed rows.","code":"Validation"}
```

The marker carries either a validation message, for a failure the client caused, or a generic message. This is the same rule a non-streamed `500` follows, so nothing internal leaks either way. The marker also carries the `code` the status would have had if the failure had come before the first row: `Validation` here, `Forbidden` for a policy that refused, `ExecutionFailed` for a provider fault, and `StaleClient` when the request's stamp shows that the client is out of date. A reader reports the marker as the same failure as that status, so code that handles a rejection or a stale client before the first row also handles one after the tenth.


## Batched queries

A request sent to the [`…/batch` endpoint](server.md#mapping-the-endpoint) contains several queries. It adds no query vocabulary: each entry is an ordinary, complete `QueryRequest`, unchanged, so a batch is only an envelope around requests the format already defines.

```json
{
  "version": 1,
  "queries": [
    { "version": 1, "root": "Employee", "pipeline": [ { "$type": "count" } ] },
    { "version": 1, "root": "Department", "pipeline": [ { "$type": "count" } ] }
  ]
}
```

The response has one result per entry, in the same order as the entries, and is likewise an envelope around ordinary `QueryResponse` values. Its properties are written in this order, `stamp` last:

```json
{
  "version": 1,
  "results": [
    { "response": { "version": 1, "kind": "Scalar", "payload": 4, "stamp": "WsQ9hxzDNvqFuufg" } },
    { "error": "Unknown source 'Secret'.", "status": "BadRequest", "code": "Validation" }
  ],
  "stamp": "WsQ9hxzDNvqFuufg"
}
```

| Field | Meaning |
| --- | --- |
| `response` | The entry's result, when it succeeded: exactly what the entry would have returned if sent alone. |
| `error` | Why the entry was rejected or failed: the specific message for a rejection, and the same fixed text as a `500` for anything else. |
| `status` | The status the entry would have returned on its own, written as the name of the .NET `HttpStatusCode` member: `BadRequest` (400) if rejected, `Forbidden` (403) if a policy refused it, `InternalServerError` (500) if it failed. Entries are returned inside a successful envelope, so they have no status of their own to inherit; this field supplies one. |
| `code` | As on a [single error](#the-error-body): the category of this entry's response. There is no `requiresBody` here, because that flag refuses a request for arriving in a URL, and a batch arrives as one: it is refused whole, before any entry runs. |

**Entries are independent.** Each is validated, filtered by policies, and executed separately, so a rejected entry does not stop the others from being answered. The envelope fails only for a fault of its own: an unreadable body, an unsupported version, or more entries than [`MaxBatchSize`](server.md#limits). A batch is not a transaction, and the entries run one after another. Each entry's `response` carries the schema stamp, as it would alone, and the envelope carries it once more, last, which covers a batch whose entries all failed.


## Live queries

A request sent to the [`…/subscribe` endpoint](server.md#mapping-the-endpoint) is an ordinary `QueryRequest`, and adds no query vocabulary: a [live query](live-queries.md) is a query that is answered more than once. The response is `text/event-stream`, and each event is one of five kinds:

```
event: result
id: 3q2-7wEJk1xP…
data: {"version":1,"kind":"List","payload":[…],"stamp":"WsQ9hxzDNvqFuufg"}

event: ping
data:

event: end
data: {"reconnect":true,"reason":"lifetime"}
```

| Event | `id` | `data` |
| --- | --- | --- |
| `result` | A fingerprint of the answer. Opaque: a client sends it back and never reads it. | A [`QueryResponse`](#response), byte for byte the same as the query endpoint would have returned. |
| `unchanged` | | Empty. The first answer matches the `id` the request sent in `Last-Event-ID`, so it is not sent again. |
| `ping` | | Empty. Keeps an idle connection open. |
| `error` | | A [`ScryError`](#the-error-body). Closes the stream after a failure. |
| `end` | | `reconnect`, and an optional `reason` (`lifetime`, `expired` or `shutdown`) that is meant for logging, not for branching on. Closes a stream that did not fail. |

**Every event has a `data:` line**, including the two events with no content. A reader built on a platform's own event-stream parser never sees an event without one, so a heartbeat written as a bare `event:` line would not keep the connection open.

**When the server closes a stream, it sends exactly one of `error` and `end`.** A stream that stops with neither was cut off. A reader must treat it like a [stream without its closing marker](#streamed-results): as a transport failure, and send the request again. The new request's `Last-Event-ID` carries the `id` of the last `result` received. [When the connection ends](live-queries.md#when-the-connection-ends) shows how the client reconnects.

The server runs the query for the first answer before it commits the response, so every reason to refuse a request still produces an ordinary status with an ordinary body (see [Status codes](#status-codes)). One code belongs to this endpoint alone: `SubscriptionLimit`, with a `503` when the server already has as many live queries as it allows, and a `429` when the caller does. A request whose authentication ticket has already expired is not run at all: it gets a `200` and an `end` event (`expired`) at once.

One live query's exchange, from the request to the request that resumes it. What makes the query run again is in [What tells a live query to run again](live-queries.md#what-tells-a-live-query-to-run-again):

```mermaid
sequenceDiagram
    participant Client
    participant Server

    Client->>Server: POST {pattern}/subscribe, a QueryRequest,<br/>with Last-Event-ID when it resumes
    alt not sent as JSON, or does not parse
        Server-->>Client: 415, or 400 with WireFormat
    else the authentication ticket has already expired
        Server-->>Client: 200 text/event-stream, then an end event (expired)
    else
        Note over Server: runs the query for the first answer<br/>before the response is committed
        alt refused, or the first run fails
            Server-->>Client: 400, 403, 429, 503 or 500, with a ScryError body
        else answered
            alt the answer's fingerprint equals Last-Event-ID
                Server-->>Client: 200 text/event-stream, then unchanged
            else
                Server-->>Client: 200 text/event-stream, then result (id, the fingerprint)
            end
            loop until the stream closes
                alt a later run's answer has a new fingerprint
                    Server-->>Client: result (id, the new fingerprint)
                else nothing sent for SubscriptionHeartbeat
                    Server-->>Client: ping
                end
            end
            alt a later run fails or is refused
                Server-->>Client: error, a ScryError with its code
            else SubscriptionLifetime passes, the ticket expires, or the server stops
                Server-->>Client: end (lifetime, expired or shutdown)
            end
        end
    end
    opt the client asks again, after an end event, a cut, or a failure worth retrying
        Client->>Server: the same request, with Last-Event-ID<br/>set to the last result's id
    end
```


### Over a hub

A transport with no status line offers the same four operations, under the names in `ScryHubProtocol`: `Query`, `Batch`, `Stream` and `Subscribe`. The one that ships is [a SignalR hub](live-queries.md#over-signalr-instead-of-http). Each operation takes the same request JSON as the matching endpoint and returns the same response JSON, **as a string**, so that [this format's serializer](#serialization) reads and writes it, never the hub's own.

A failure is returned as the [`error` marker](#streamed-results) that a failed stream closes with. Here the marker carries the `code` a status line would have implied:

```
{"$scry":"error","error":"Property 'Salary' is not allow-listed on 'Employee'.","code":"Validation"}
```

For a `Query` or a `Batch`, the marker is the whole response. For a `Stream` or a `Subscribe`, it is the last item. It is the same marker, `code` included, that the `…/stream` endpoint closes with when a failure happens after the first row, the one case where the status can no longer report the failure. So a reader handles one marker, whichever transport delivered it.


## Commands

A client sends a [command](commands.md) by `POST`ing a `CommandRequest` to `…/command`. The request has its own version, separate from the query wire, which it does not affect:

```json
{"version":1,"command":"RenameEmployee","id":"8c5b3f0e-6a0c-4b8e-9f4e-2d7f1c0b9a31","payload":{"id":3,"name":"Aaron Renamed"},"stamp":"WsQ9hxzDNvqFuufg"}
```

| Field | Meaning |
| --- | --- |
| `version` | The command request version, currently 1. |
| `command` | The command's name. |
| `id` | A GUID the client generates. |
| `payload` | The command's properties, camel-cased. |
| `stamp` | Optional. The client's schema stamp, read to attribute a rejection or a failure to a stale client and never as an authorization input. |

**With files.** A command carrying [files](commands.md#files) is sent as `multipart/mixed`: the `CommandRequest` as the first part, then each file's bytes as a part of its own. In the payload, each file is what the sender says of it, a `name`, a `contentType` and, where it is known, a `length`:

```
POST {pattern}/command HTTP/1.1
Content-Type: multipart/mixed; boundary=scry3f1c0a…

--scry3f1c0a…
Content-Type: application/json

{"version":1,"command":"SetEmployeePhoto","id":"8c5b3f0e-6a0c-4b8e-9f4e-2d7f1c0b9a31","payload":{"id":3,"photo":{"name":"ann.svg","contentType":"image/svg+xml","length":1832}},"stamp":"WsQ9hxzDNvqFuufg"}
--scry3f1c0a…
Content-Type: application/octet-stream
Scry-File: photo

…1832 bytes…
--scry3f1c0a…--
```

- Each file's part is `application/octet-stream`, and its `Scry-File` header is the payload member that describes it. What the file is, is said in the payload alone.
- The parts are in ordinal order of the command class's property names, one for each file the payload describes. A file that was left out has no part.
- A command has one form. One that describes no file is sent as `application/json`, and either form in the other's place is a `400`.
- The server answers as soon as it can, which for a refusal is before it has read the files. A part that is missing, out of its order, cut short, or not the length it was said to be is found after the command was accepted, so it is a `Failed` receipt and not a status.

The command is identified by `id` from then on: its receipts carry it, a client uses it to request the command again, and the audit trail records it. A duplicate `id` is refused. The server binds `payload` into the server's own class.

The response is a `CommandReceipt`:

| Field | Meaning |
| --- | --- |
| `version` | The command request version. |
| `id` | The command's id. |
| `status` | `Pending`, `Completed` or `Failed` (below). |
| `result` | What the handler answered with, for a completed command that has a result. |
| `error` | Why a failed command failed: the message its handler chose to show, or a fixed text. `Command execution failed.` is the fixed text for a handler that threw, and `Command dispatch failed.` for a command that was accepted but could not be handed to its handler. Nothing internal leaves the server this way. |
| `errors` | Optional. What a failed command's handler said was wrong, one `CommandError` at a time (a `message`, and where it applies a `member` and an `index`). |
| `stamp` | The server's schema stamp. |

| `status` | Means |
| --- | --- |
| `Pending` | Accepted and still being handled. The outcome follows. |
| `Completed` | Handled. For a command that has a result, `result` contains what the handler returned. |
| `Failed` | Accepted, then not completed. `error` contains the handler's own message if it provided one, and otherwise a fixed text. `errors`, where the handler gave some, lists what was wrong (see [Saying what was wrong](command-policies.md#saying-what-was-wrong)). |

A command with an in-process handler is handled in its request, and the response is its final receipt, as `application/json`, once the handler has returned. So is the response to a command a dispatcher carries, if it completes or fails within the server's sync window (`CommandSyncWindow`, one second by default). Otherwise the response to a dispatched command is `200 text/event-stream`, framed like a [live query's](#live-queries) events: a `result` event whose data is the `Pending` receipt, sent at once; a `result` whose data is the final receipt, sent when the command finishes; then the end of the stream. `ping` and `end` work as they do for a live query. There is no event `id` and no `Last-Event-ID`: requesting the command again returns the current receipt, which is already idempotent. A stream that closes before the final receipt, with neither `error` nor `end`, was cut off. [A command that takes longer](commands.md#a-command-that-takes-longer) shows the exchange from the client's side.

**Requesting a command again.** For the caller that sent the command, `GET …/command/{id}` returns exactly what the command's own response would have: the final receipt, or the stream while the command is still running. For any other caller, and for an id this node does not hold, it returns a `404`. The two cases have the same body.

The response to a command, and to requesting it again, as the server frames it:

```mermaid
sequenceDiagram
    participant Client
    participant Server

    Client->>Server: POST {pattern}/command, a CommandRequest
    Note over Server: every check runs before<br/>the response is committed
    alt refused, or failed before its first receipt
        Server-->>Client: 400, 403, 404, 409, 413, 415, 429, 503 or 500, with a ScryError body
    else finished within CommandSyncWindow
        Server-->>Client: 200 application/json, the Completed or Failed receipt
    else still running
        Server-->>Client: 200 text/event-stream, then result with the Pending receipt
        loop while it runs
            Server-->>Client: ping, after each SubscriptionHeartbeat with nothing sent
        end
        alt it finishes
            Server-->>Client: result with the Completed or Failed receipt,<br/>then the response ends
        else the server fails before it can send the outcome
            Server-->>Client: error, Command dispatch failed. (ExecutionFailed)
        else SubscriptionLifetime passes, the ticket expires, or the server stops
            Server-->>Client: end (lifetime, expired or shutdown)
        end
    end
    opt the stream ended before the outcome
        Client->>Server: GET {pattern}/command/{id}
        Server-->>Client: the final receipt as JSON, or the same stream while it runs,<br/>or 404 for another caller or an id this node does not hold
    end
```

**Capabilities.** `GET …/capabilities` returns `CommandCapabilities`:

| Field | Meaning |
| --- | --- |
| `version` | The command request version. |
| `commands` | The names of the commands, and of the [capabilities](capabilities.md), that this caller's policies allow. Commands and capabilities are listed together, in name order. |
| `stamp` | The server's schema stamp. |
| `refused` | Each name the caller's policies refuse, as `{ "command": …, "reason": … }`. Omitted when nothing is refused. |
| `readOnly` | Why the server takes no commands right now, as its [read-only policy](command-policies.md#a-server-that-takes-no-commands) says. Omitted while it takes them. |
| `mailbox` | `true` where the server keeps this caller [a command mailbox](#the-command-mailbox). Omitted otherwise. |

The document is advisory, and sent as `no-store`. A host with capabilities maps it even with commands off, and then lists the capabilities alone.

Every reason to refuse a command is checked before the response is committed, so each refusal is an ordinary status with an ordinary body, listed in [Status codes](#status-codes). An `InvalidPayload` refusal's body lists each `CommandError` in `errors`, naming the payload member it is about by the command class's property name, where it names one.

Over a hub, `ScryHubProtocol` adds three operations. `Command` takes the request and returns receipts as strings. `Receipt` takes an id and returns the same. `Capabilities` takes nothing and returns the capabilities document. A refusal comes back as the `error` marker with its code, and an `InvalidPayload` marker carries the same `errors`.

A command's name, payload and result are part of the [schema stamp](#schema-stamp), so a client generated before a command changed is told it is stale.

### The command mailbox

A host that keeps [a command mailbox](command-mailbox.md) maps two more routes. Neither is mapped without one, and nothing else on the wire changes: the mailbox adds `mailbox` to the capabilities document and nothing to a request or a receipt.

`GET …/command/mailbox` answers `200 text/event-stream`, in a live query's framing, with its heartbeat and its lifetime. Each `result` event carries a `CommandMailbox`:

```json
{"version":1,"entries":[{"id":"8c5b3f0e-6a0c-4b8e-9f4e-2d7f1c0b9a31","command":"RepriceOrder","accepted":"2026-03-04T09:00:00+00:00","target":"Order","keys":[1],"payload":{"id":1},"receipt":{"version":1,"id":"8c5b3f0e-6a0c-4b8e-9f4e-2d7f1c0b9a31","status":"Pending","stamp":"WsQ9hxzDNvqFuufg"}}],"whole":true,"stamp":"WsQ9hxzDNvqFuufg"}
```

| Field | Meaning |
| --- | --- |
| `version` | The command request version. |
| `entries` | What the mailbox holds, or what changed in it. |
| `whole` | `true` on the first document of a connection, which lists everything the mailbox holds for this caller: a command the client knows of that is not in it has left the mailbox. Omitted on every document after, each of which lists only what changed. |
| `stamp` | The server's schema stamp. |

Each entry:

| Field | Meaning |
| --- | --- |
| `id` | The command's id, as its sender chose it. |
| `command` | The command's name. |
| `accepted` | When the server accepted it. |
| `target` | The source a targeted command acts on. Omitted for an untargeted one. |
| `keys` | The target row's key values, in key order. Omitted for an untargeted command. |
| `payload` | The payload the caller sent the command with, as the server received it, so that a client that did not send the command can label it. Omitted on an entry that has left the mailbox. |
| `receipt` | The command's `CommandReceipt` as it stands: `Pending`, or its outcome. |
| `acknowledged` | `true` on an entry that has left the mailbox, which then carries no receipt. Omitted otherwise. |

Every connection begins with a whole document, so there is nothing to resume from and no `Last-Event-ID` is read. A caller with no name is answered `403`, and one reader more than `MaxReadersPerCaller` allows is answered `429` with the `CommandLimit` code.

`POST …/command/mailbox/ack` takes a `CommandAcknowledgement` and answers `204`:

```json
{"version":1,"ids":["8c5b3f0e-6a0c-4b8e-9f4e-2d7f1c0b9a31"]}
```

It is a request, so it is read strictly: an unknown member is refused. It names at most 1,000 commands. An id that is not this caller's, has not finished, or was acknowledged before changes nothing, and is not an error.

Over a hub, `ScryHubProtocol` adds `Mailbox`, a stream of the same documents as strings, and `Acknowledge`, which takes the acknowledgement as a string and returns nothing, or the error marker where it is refused.


## Binary transfer

A `byte[]` value is normally sent as a base64 string, which adds 33% to its size and an encode and a decode at each end. A member marked `[BinaryTransfer]` ([Annotations](annotations.md)) opts out of this: over HTTP, its values are taken out of the JSON payload entirely and sent as **raw multipart parts** alongside it. This is a transfer encoding, not a change of shape. The member's generated code, validation surface, introspection, and schema stamp are exactly what they would be without the attribute, and every non-HTTP transport (`ScryProcessor` hosted directly) still uses inline base64.

The server decides for each response. A result that projects at least one non-null value of a `[BinaryTransfer]` member is served as `multipart/mixed; boundary=scry<32 hex>`. Anything else is plain JSON, byte for byte the same as without the attribute. The boundary is random per response, and part content is never scanned for it: the chance of a part containing the delimiter by accident is cryptographically negligible, the same bet the BCL's own multipart writers make.

In place of each diverted value, the JSON contains a **placeholder**:

```json
{ "name": "alpha", "avatar": { "$bin": 0 } }
```

`$bin` cannot collide with a row's member for the same reason as `$type` and `$scry`: the server refuses a projected member name that starts with `$`, at any depth of nesting. A `null` value stays inline as JSON `null` and produces no part, so a placeholder never exists without its part. Only a projection leaf that is a direct member path resolves to a `[BinaryTransfer]` member. A computed value (a conditional, a coalesce) has no owning member, so it stays base64, and a reader must still accept base64.

**Every part comes before the JSON document that references it**, and `n` indexes that document's parts, from 0, in the order they were written. So a reader that resolves placeholders while parsing the JSON already has the parts it needs. For each endpoint:

* **Single**: the sections are the binary parts in the order they were encountered, then one `application/json` section with the ordinary response envelope. Indices span the whole response. A response whose projection plan has a binary slot is held until it is complete, whatever the spill threshold. Whether it is sent as multipart depends on the data: if no value was diverted, the response is plain JSON. A stream, below, decides its framing from the plan alone.
* **Batch**: one flat multipart for the whole batch, with the parts numbered across all entries in the order they were encountered, and the batch envelope last. There is no nested multipart. A batch commits to its framing before its first entry runs, but only entry *n*'s own plan shows whether entry *n* diverts values. So a batch on a model with any `[BinaryTransfer]` member anywhere is held until it is complete. A batch on a model with none can be sent between entries, but never in the middle of one: an entry that fails partway through its rows is still reported as that entry's own result, and that result could not replace rows already sent.
* **Stream**: each row line is the document that references parts, and indices restart after every row. Sections of `application/x-ndjson` lines (markers and rows, exactly the [streamed format](#streamed-results)) alternate with each row's parts, and every part arrives in the run of sections immediately before its row's line. So a reader holds at most one row's parts at a time. The projection plan decides before the first byte whether the stream is wrapped in multipart at all, so a result whose binary values are all null still arrives as multipart.

A stream of two rows, each carrying one binary value, is sent as these sections, in this order:

1. `application/x-ndjson`: the `begin` marker.
2. `application/octet-stream`: the first row's part.
3. `application/x-ndjson`: the first row, whose placeholder is `{"$bin":0}`.
4. `application/octet-stream`: the second row's part.
5. `application/x-ndjson`: the second row, whose placeholder is `{"$bin":0}` again, then the `end` marker.
6. The closing boundary.

A row with no part is written into the `application/x-ndjson` section already open, and so is the closing marker, `end` or `error`.

Binary parts have `Content-Type: application/octet-stream` and an advisory `Content-Length`, which a reader can use to preallocate but must not trust. Parts are identified by position, so there is no `Content-Disposition`. If a reader cannot resolve a placeholder (an index with no part, or a placeholder in a response that had no parts), the read must fail rather than guess.


## Attachment retrieval

A query never returns a `byte[]` marked `[Attachment]` ([Annotations](annotations.md#attachment)), either inline or as a part. The client fetches it afterwards, by row key, from a separate endpoint: `POST {pattern}/attachment`. `MapScry` maps it alongside the query, stream, and batch endpoints, so one authorization convention covers every endpoint `MapScry` maps.

This adds nothing to the query vocabulary. No operator, node, or function changed, and the wire version stayed the same: an attachment member is absent from every response, and a request that names one is rejected. The request below is a separate shape with its own version.

```json
{
  "version": 1,
  "root": "Employee",
  "member": "Photo",
  "keys": [ { "value": "7", "tag": "Int32" } ],
  "stamp": "9PcWs1g22NAOclcT"
}
```

| Field | Meaning |
| --- | --- |
| `version` | Attachment request version, currently 1, checked the same way as a query's. It is versioned separately because this shape is not part of the query wire. |
| `root` | The source name, resolved through the same allow-list as a query's root. |
| `member` | The attachment member. Honours [`[PreviousNames]`](annotations.md#renaming) exactly as a query member does. |
| `keys` | The row's primary key, ordered **by member name** (see below). Each is a `value` (omitted for null) and a `tag`. |
| `stamp` | Optional. Read to attribute a rejection or a failure to a stale client, never as an authorization input. |

Each key value mirrors a `const` node: the invariant-culture string, plus the CLR type the client had. The tag is only a hint. The server parses the value into the **key member's** own type, taken from the schema, and binds it as a parameter exactly as it does a query constant.

**Keys are ordered ordinally by member name**, on both sides. The values are positional and carry no names, so both ends must work out the same order independently. A composite key's declared order is not visible in the metadata a client is generated from, so it cannot be used. The server checks its derived key against the real EF key at startup (see [How the key is derived](attachments.md#how-the-key-is-derived)).

The response is not a `QueryResponse`. A `200` is the raw bytes, with an advisory `Content-Length`. Its media type is what the member declared, or `application/octet-stream` where it declared nothing (see [Content type](attachments.md#content-type)). It also carries `X-Content-Type-Options: nosniff`, because the declared type describes the column while the bytes stored in it are whatever was written there, and `Content-Disposition: attachment` with `Content-Security-Policy: sandbox`, so a browser that is sent the response directly downloads it rather than running it as a page. A readable row whose value is null is an empty `204`. A refused request, an absent row and a row a policy hides are one empty `404`, deliberately indistinguishable. Every other answer is in [Status codes](#status-codes).

Every one of these responses has the `Scry-Schema-Stamp` header, including the `404`: a client whose fetch stopped working is exactly the client that needs to know its model has drifted.


## Status codes

Every endpoint `MapScry` maps answers a request it cannot fulfil with a status and, in most cases, a `ScryError` body.


### The error body

```json
{ "error": "Property 'Salary' is not allow-listed on 'Employee'.", "code": "Validation" }
```

| Field | Meaning |
| --- | --- |
| `error` | What was rejected, or a fixed message for a `500`. Written for a person to read. A rejection's message is capped at 1024 characters, since it often quotes the client's own text back to it. |
| `code` | Which of the endpoint's answers this is (the table below). A client branches on this field. The endpoint always writes it, so a body without one came from somewhere else, such as a proxy, and a client reads it as `Unknown`. |
| `requiresBody` | Optional. `true` only when the query was refused because it arrived as a URL and compares a `[Sensitive]` member with a constant. It is separate from `code`: it tells the client what to do next (resend the same request in a body), and can come with any rejection code. Omitted when false. |
| `errors` | Optional. With `InvalidPayload`, each `CommandError` the command's payload broke: a `message`, and where it applies a `member` and an `index`. |

The codes are deliberately coarse. A code names the category of the response, never which member or which rule was involved. So a code reveals nothing that the status and the fixed message do not already reveal, which is why the fixed `500` body can include one. The status alone is not enough to branch on: a malformed query and an oversized body are both refusals, and only one of them is worth retrying.

The same `code` travels where there is no status of its own: in a batch entry's result, a stream's error marker, a live query's `error` event and a hub's error marker. There is no error body for a failure found *after* a response has started, because the status is committed by then; a [stream](#streamed-results) or a [live query](#live-queries) reports it in its closing marker or event instead.


### Every status

| Status | `code` | Endpoints | Cause |
| --- | --- | --- | --- |
| `200` | — | All | Success. A stream, a live query and a pending command commit to it before they finish, and report a later failure in the body. |
| `204` | — | `…/attachment` | The row is readable and the attachment is null. Empty body. |
| `304` | — | `GET {pattern}`, `GET {pattern}/batch` | The caller's copy is still current, where the host has set `QueryFreshness` (see [Caching](caching.md)). No body. |
| `400` | `WireFormat` | Every endpoint that reads a request | The request cannot be read: malformed JSON, a `q` that does not decode, an unknown `$type`, a `$type` that is not first, an enum name the enum does not declare, a member the vocabulary does not name, a property named twice, or a required member that is missing. Never attributed to a stale client. |
| `400` | `Validation` | Query, stream, batch, live query, attachment, command | The request was read and refused: a member or source outside the allow-list, a limit, an unsupported version, a rule on this page, an unknown or unavailable command, a duplicate command `id`, or a command payload that does not bind. Can carry `requiresBody`. |
| `400` | `InvalidCursor` | Query, batch | A [paging cursor](paging.md#handling-a-rejected-cursor) the server will not resume from: altered, sealed with a key this node does not hold, issued for another ordering, or sent with a query that cannot be resumed by cursor. The remedy is the first page again, which is why it is not `Validation`. |
| `400` | `UnlistedQuery` | Query, stream, batch, live query | The server answers only the queries its clients were built with, and this is not one of them ([Trusted queries](trusted-queries.md)). The message is the same whatever was unknown about the query. |
| `400` | `InvalidPayload` | `…/command` | The payload describes a file the command does not take, or breaks the command's DataAnnotations or a registered validator. `errors` lists each one. |
| `403` | `Forbidden` | Query, stream, batch, live query, command | A policy refused: a [row policy](policies.md) set to `Error` denied rows, a [query-filter policy](query-filters.md) refused to lift the filters, or a command's caller-wide or payload policy refused the command. |
| `404` | `NotFound` | `…/command`, `…/command/{id}` | The command's target is absent, hidden, or refused by its row policy, all answered alike; or the id is not one this node holds for this caller. |
| `404` | — | `…/attachment` | Refused, absent, or hidden by a policy, all answered alike. Empty body. |
| `409` | `Refused` | `…/command` | A target the caller can read, refused by a policy that says why. `error` is the reason. |
| `409` | `ReadOnly` | `…/command` | The host's read-only policy says the server takes no commands right now. `error` is the reason, the same for every caller. |
| `413` | `PayloadTooLarge` | `…/command` | The body is larger than `MaxCommandBytes` (64 KiB by default): `A command body may be at most N bytes.` The server stops reading at the limit, so nothing of the body is bound. With files, `MaxCommandBytes` holds for the first part, and a `Content-Length` past what any command of the model could need is answered the same way. |
| `415` | `UnsupportedMedia` | Every `POST` and `QUERY` | The body is not declared `application/json`: `A request body must be sent as application/json.` Where a command of the model carries files, `…/command` takes `multipart/mixed` too. |
| `429` | `SubscriptionLimit` | `…/subscribe` | This caller already holds as many live queries as it may. `Retry-After: 5`. |
| `429` | `CommandLimit` | `…/command` | This caller already has as many commands in flight as it may. `Retry-After: 1`. Nothing ran. |
| `500` | `ExecutionFailed` | Query, stream, batch, live query | `Query execution failed.` The query passed validation and failed while executing, or the host's freshness source failed while checking a `304`. |
| `500` | `ExecutionFailed` | `…/attachment` | `Attachment fetch failed.` |
| `500` | `ExecutionFailed` | `…/command`, `…/command/{id}` | `Command dispatch failed.` |
| `503` | `SubscriptionLimit` | `…/subscribe` | The server already holds as many live queries as it allows. `Retry-After: 5`. |
| `503` | `CommandLimit` | `…/command` | The server already has as many commands in flight as it allows. `Retry-After: 1`. Nothing ran. |

When the request's [schema stamp](#schema-stamp) differs from the server's, a `400` or `500` that would have carried `Validation`, `InvalidCursor`, `UnlistedQuery` or `ExecutionFailed` carries `StaleClient` **instead**: the failure is attributed to a client generated against another model surface, and the client's remedy (regenerate, or reload) is the same either way. Two `500`s are exceptions and always say `ExecutionFailed`: a batch envelope's own, and a `GET`'s when checking for a `304` fails, since both fail before the request's stamp is read. A `WireFormat` failure is never attributed this way, because a request that cannot be read carries no usable stamp, and a payload that broke a command's own rules stays `InvalidPayload`, because its remedy is what the errors say.

A code is a name, and a server may come to send one a deployed client was built before. A client reads a code it does not know as `Unknown`, in an error body and in a batch entry alike, and goes by the status, so a new code never costs a client the rest of an answer.

The `500` messages are fixed. Stack traces, SQL and EF Core messages never reach the client, and the only variable part is the `code`.

Some statuses come from the host rather than from Scry, and carry no `ScryError` and so no `code`: an authorization failure (`401`, or a `403` from the host's own authorization), a `404` for a route `MapScry` did not map (`…/subscribe` with live queries off, `…/command` with commands off), a `405` for a `GET` where `QueryUrlLimit` is `0`, and a `500` from `…/capabilities`, which catches nothing, so a failure there is answered by the host's own error handling.


## HTTP headers

| Header | Direction | Where | Meaning |
| --- | --- | --- | --- |
| `Content-Type: application/json` | Request | Every `POST` and `QUERY` | Required. Anything else is a `415`, but for a command carrying files, which is `multipart/mixed; boundary=…`. |
| `Scry-File` | Request, on a part | Each file's part of a [command carrying files](#commands) | The payload member that describes the file. |
| `Content-Type` | Response | Every response with a body | `application/json` for an answer, a receipt, the capabilities document or an error; `application/x-ndjson` for a [stream](#streamed-results); `text/event-stream` for a live query or a pending command; `multipart/mixed; boundary=…` for an answer or a stream with [binary parts](#binary-transfer); the attachment's own media type for an attachment. |
| `Content-Length` | Response | A query or batch answer that fits under `ResponseSpillThreshold`, and an attachment's `200` | Left out where the answer is sent as it is written ([Response](#response)). |
| `Scry-Schema-Stamp` | Response | Every response from these endpoints, refusals included | The server's [schema stamp](#schema-stamp). |
| `Scry-Wire-Version` | Response | Every response from these endpoints, refusals included | The wire format version the server writes, `WireFormat.Version` ([Versioning](#versioning)). |
| `Scry-Url-Limit` | Response | Every response from these endpoints | `QueryUrlLimit`: the longest `q` the client should put in [a URL](#the-url-form). Advisory. |
| `Cache-Control: private, no-cache` | Response | An answer to a `GET` or a `QUERY`, unless it is `no-store` | Only the caller's own cache may keep it, and must revalidate it. An answer to a `QUERY` carries no `ETag`, so revalidating it means asking again. |
| `ETag`, `If-None-Match` | Both | A `GET`, of a query or a batch, where the host has set `QueryFreshness` | Revalidation, answered with a `304` (see [Caching](caching.md)). |
| `Cache-Control: no-cache` | Request | A `GET`, of a query or a batch, where the host has set `QueryFreshness` | Skips the `304` comparison, so the request is answered in full. |
| `Cache-Control: no-store` | Response | Every `ScryError`; every event stream; receipts and capabilities; an answer that projects a [`[Sensitive]`](annotations.md#sensitive) member; a batch sent in a URL with an entry that was refused or failed, or one too large to hold whole; an answer the [disclosure audit](disclosure-audit.md) records, unless it can be asked about again (a `GET` on a server with `QueryFreshness`) | Nothing may keep it. |
| `X-Accel-Buffering: no`, `Content-Encoding: identity` | Response | Every event stream (a live query, a pending command) | Asks a reverse proxy and compression middleware not to hold events back. |
| `Last-Event-ID` | Request | `…/subscribe` | The `id` of the last `result` received, so an unchanged first answer is sent as `unchanged`. |
| `Retry-After` | Response | A `429` or `503` | Seconds to wait: `5` for a live query, `1` for a command. |
| `X-Content-Type-Options: nosniff`, `Content-Disposition: attachment; filename=…`, `Content-Security-Policy: sandbox` | Response | An attachment's `200` | The `filename` is the member's name with an extension for its media type, `.bin` where none is known. See [Attachment retrieval](#attachment-retrieval). |

A header a query attaches with [`WithHeader`](querying.md#headers) travels beside these. It never enters the request body, so the validator never sees it.


## Versioning

The current wire format version is 1 (`WireFormat.Version`).

`QueryRequest.Create` and `QueryResponse.Create` stamp the current version. The server rejects a request whose `version` is **greater** than its own, so a newer client talking to an older server fails closed instead of being partly understood.

The `ScryJson` options, the `$type` discriminator strings, and the enum member names are all part of the contract. Changing any of them is a wire break.

What a change to the vocabulary does to the version depends on whether an older server could misread it:

- **A new operator, node type, function or member** does not bump the version. A request that uses only the older vocabulary stays byte-identical, so it keeps working against an older server, and bumping the version would break those requests for no reason. A request that does use the new name reaches an older server as an unknown `$type`, enum name or member, and deserialization fails closed instead of partly understanding it, because the server refuses a member it does not name rather than skipping it. That is the same guarantee the version check gives, reached from the other direction.
- **Changing what an existing name means, removing it or renaming it** is a break, and bumps the version.

The version is in the body of every query, batch and stream, in both directions. Over HTTP every response also carries the server's version, currently `1`, in the `Scry-Wire-Version` header. A client that reads a higher number than its own knows that a newer client exists, and reports itself stale as it does for a changed model ([Detecting a stale client](schema-versioning.md#detecting-a-stale-client)). A change to the format alone leaves the [schema stamp](#schema-stamp) as it was, so the stamp could not say so. The header is there on a refusal, whose body carries no version, and it is read before the body, which a client behind by a version may not be able to read. A server that sends no such header is taken to be on version 1.

The version stays in the body for everything with no header to read: the SignalR hub, a host that calls `ScryProcessor` directly, and each event of a live query. Both clients refuse an answer whose body is in a newer version than their own.

A request carries its version in the body alone, and not in a header, because a cache goes by the URL. A query or a batch sent as [a URL](#the-url-form) has its version inside that URL, so a client on one version is never given an answer cached for another. In a request header the version would be outside the cache key, and every response would need a `Vary` on it.

[Commands](#commands), [attachments](#attachment-retrieval) and [introspection](introspection.md) have versions of their own, in their bodies. The `Scry-Wire-Version` on a response to a command or an attachment is still the query format's.


## Schema stamp

`version` covers the *format*. The **schema stamp** covers the *model* — the allow-listed surface a client was generated against.

The stamp is a SHA-256 hash of a canonical description of the queryable surface, truncated to 96 bits and base64url-encoded into a 16-character string. The description lists sources with their kinds, query-model types with their members and type displays, re-emitted enums with their values, commands with their payloads, keys and results, and capabilities with their targets, with each list sorted ordinally. The generator computes the stamp from the model DLL's metadata and bakes it into the generated `ScryQuery` as `SchemaStamp`. The server computes it from the real model by reflection. Both sides write the description the same way and hash it with the same code (`SchemaStamp`, compiled into each), so equal surfaces produce equal stamps.

Truncation is safe because the stamp is a **fingerprint, not a security boundary**. Nothing trusts it: every request is validated again against the real schema, whatever stamp it carries, so a forged stamp gains an attacker nothing except suppressing their own reload prompt. Stamps are also only ever compared in pairs, one client's against one server's, so the birthday bound does not apply. The chance that two genuinely different surfaces collide is 2⁻⁹⁶, and the cost if they did would be a missed reload prompt.

The stamp is carried in three places:

| Direction | Carrier |
| --- | --- |
| Client → server | `stamp` on the request. The generated `ScryQuery` assigns it to the `ScryClient`, which attaches it to every request. |
| Server → client | The `Scry-Schema-Stamp` response header, set on **every** response including rejections. `ScryClient` records it as `ServerSchemaStamp`, and `SchemaStale` is true once it differs from the client's own. |
| Server → tooling | `schemaStamp` on [introspection](introspection.md). |

The response header lets a client detect drift *early*. A long-lived client, such as a cached WASM app or an installed desktop app that has not been updated in months, sees the mismatch while its queries are still succeeding. It can then prompt a reload before a breaking change reaches it, instead of discovering the problem through a failed query. See [Detecting a stale client](schema-versioning.md#detecting-a-stale-client) for the client-side API.

A mismatch alone is **not** a reason to reject a request. An additive model change leaves older clients working, and the client supplies the stamp on a request, so the stamp is never a security input. Where the request's stamp differs from the server's, the server uses it in three places, none of which changes what the query may read:

- **A rejection's message.** The `400` adds that the client was generated against a different model surface and should be regenerated. Without that, the client would get a bare "not allow-listed", which looks exactly like the response to a hostile request.
- **The error's `code`.** A rejection or a `500` says `StaleClient`, with the exceptions [Every status](#every-status) lists.
- **A successful answer.** It carries [`enumAliases`](#response) where the model has renamed enum values.

A request with no stamp (a hand-built request, or one from another client implementation) is treated exactly as it was before stamps existed.


## Worked example

This LINQ:

<!-- snippet: translateWithoutExecuting -->
<a id='snippet-translateWithoutExecuting'></a>
```cs
var request = client.Source<Employee>("Employee")
    .Where(_ => _.Active &&
                _.Status == wanted &&
                _.Name.StartsWith(prefix))
    .OrderBy(_ => _.Name)
    .Take(take)
    .Select(_ =>
        new EmployeeRow(
            _.Name,
            _.Status,
            _.Manager!.Name))
    .ToScryRequest();
```
<sup><a href='/src/Scry.Tests/ClientRoundTripTests.cs#L31-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-translateWithoutExecuting' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

is sent as this JSON, indented here for reading; on the wire it carries no whitespace:

<!-- snippet: ClientRoundTripTests.ToScryRequestTranslatesWithoutExecuting.verified.json -->
<a id='snippet-ClientRoundTripTests.ToScryRequestTranslatesWithoutExecuting.verified.json'></a>
```json
{
  "version": 1,
  "root": "Employee",
  "pipeline": [
    {
      "$type": "where",
      "predicate": {
        "$type": "binary",
        "op": "AndAlso",
        "left": {
          "$type": "binary",
          "op": "AndAlso",
          "left": {
            "$type": "member",
            "path": "Active"
          },
          "right": {
            "$type": "binary",
            "op": "Equal",
            "left": {
              "$type": "member",
              "path": "Status"
            },
            "right": {
              "$type": "const",
              "value": "FullTime",
              "tag": "Enum"
            }
          }
        },
        "right": {
          "$type": "call",
          "function": "StringStartsWith",
          "target": {
            "$type": "member",
            "path": "Name"
          },
          "arguments": [
            {
              "$type": "const",
              "value": "A",
              "tag": "String"
            }
          ]
        }
      }
    },
    {
      "$type": "orderBy",
      "key": {
        "$type": "member",
        "path": "Name"
      },
      "descending": false
    },
    {
      "$type": "take",
      "count": 5
    },
    {
      "$type": "select",
      "projection": {
        "members": [
          "Name",
          "Status",
          {
            "name": "ManagerName",
            "value": {
              "$type": "node",
              "node": {
                "$type": "member",
                "path": [
                  "Manager",
                  "Name"
                ]
              }
            }
          }
        ]
      }
    }
  ]
}
```
<sup><a href='/src/Scry.Tests/ClientRoundTripTests.ToScryRequestTranslatesWithoutExecuting.verified.json#L1-L83' title='Snippet source file'>snippet source</a> | <a href='#snippet-ClientRoundTripTests.ToScryRequestTranslatesWithoutExecuting.verified.json' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`wanted`, `prefix`, and `take` are locals captured by the closure. The client evaluates them and emits their values as constants.

Over HTTP, request and response look like this:

<!-- snippet: WireFormatTests.EmployeeQueryWireFormat.verified.txt -->
<a id='snippet-WireFormatTests.EmployeeQueryWireFormat.verified.txt'></a>
```txt
[
  {
    RequestUri: {
      Path: http://localhost/api/query,
      Query: {
        q: {"version":1,"root":"Employee","pipeline":[{"$type":"where","predicate":{"$type":"member","path":"Active"}},{"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},{"$type":"select","projection":{"members":["Name","Status",{"name":"Manager","value":{"$type":"node","node":{"$type":"member","path":["Manager","Name"]}}},{"name":"Department","value":{"$type":"node","node":{"$type":"member","path":["Department","Name"]}}}]}}],"stamp":"{scrubbed stamp}"}
      }
    },
    RequestMethod: GET,
    ResponseStatus: OK 200,
    ResponseHeaders: {
      Cache-Control: no-cache, private,
      Scry-Schema-Stamp: {Scrubbed},
      Scry-Url-Limit: 4096,
      Scry-Wire-Version: 1
    },
    ResponseContent: {"version":1,"kind":"List","payload":[{"name":"Aaron","status":"FullTime","manager":"Alice","department":"Engineering"},{"name":"Alice","status":"FullTime","manager":null,"department":"Engineering"},{"name":"Carol","status":"Contractor","manager":null,"department":"Sales"}],"stamp":"{scrubbed stamp}"}
  }
]
```
<sup><a href='/samples/Sample.Tests/WireFormatTests.EmployeeQueryWireFormat.verified.txt#L1-L19' title='Snippet source file'>snippet source</a> | <a href='#snippet-WireFormatTests.EmployeeQueryWireFormat.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Design notes

Why the format is the way it is. Nothing here is needed to write a client.


### The vocabulary is source-generated

Because the vocabulary is closed, its serialization metadata can all be generated at compile time. `WireJsonContext` is a `System.Text.Json` `JsonSerializerContext` over the wire roots. The generator follows properties and `[JsonDerivedType]` from there, so it covers every operator, node, and envelope without any of them being listed twice. No wire type is read through reflection at run time. This matters most in a trimmed or ahead-of-time-compiled client, especially a Blazor WASM app, which would otherwise pay to build that metadata on its first query. It is also what lets `Scry.Wire` be marked trimmable ([Trimming](clients.md#trimming)).

The one thing that cannot be generated here is the **payload**. Its type belongs to the consumer (a generated query model, an anonymous projection, or the consumer's own DTO), and this assembly has never seen it. So a reflection resolver sits *behind* the generated set in the resolver chain, and only handles types the wire does not name. No part of the AST goes through reflection.

None of this is visible on the wire. Reflection reads the same attributes and produces the same bytes, so a wire type that dropped out of the generated set would keep working, with no sign of the problem. `WireMetadataTests` catches that drift.


### Why the options aren't configurable

There is no API for supplying custom `JsonSerializerOptions`, and that is deliberate.

**There is no single place to configure them.** Unlike a normal ASP.NET application, there is no single deployment that holds both ends. The client is built separately, against a model DLL by path, and shipped somewhere else: a browser, a desktop app on someone's machine, another service, or a third party's codebase. Any option would have to be set identically on both sides, out of band, with nothing to check that it was. `version` catches a mismatched wire *format*, but it cannot catch a client whose naming policy differs from the server's. That mismatch fails as an unexplained parse error.

**Several of the options are part of the security model, not a preference.** Fail-closed deserialization keeps the node vocabulary *closed*, and a closed vocabulary is what lets the server validate every request exhaustively (see the [security model](security.md)). Options supplied from outside could carry `UnmappedMemberHandling.Skip`, a custom `TypeInfoResolver`, a `ReferenceHandler`, or a converter that brings back a type the AST does not name. Each of those reopens the vocabulary. And if a setting can disable an invariant, sooner or later someone debugging a `400` will disable it.

**There is nothing for a converter to attach to.** The usual reason to want a converter is a model type that `System.Text.Json` cannot write. But the exposed [scalar set](annotations.md#scalars) is closed, and a type outside it is not exposed at all. A strongly-typed ID or value object is invisible to clients unless it is `[QueryableComplex]`, and the members of a `[QueryableComplex]` type come from the same closed set.

**A fixed format makes other clients possible.** This page can only be written because there is one encoding, not one per deployment. The same applies inside this repository: the [explorer](explorer.md) reuses `ToScryRequest` and `ScryJson` so that the request it shows is the one production sends.

What people usually want from custom options already exists, in narrower places:

| Want | Reach for |
| --- | --- |
| Limit what a query can request | [`ScryOptions` limits](server.md#limits) — pipeline length, expression and navigation depth, page size, `IN` values, streamed rows |
| Change a name on the wire | [`Name`](annotations.md#naming-a-source) and [`[PreviousNames]`](annotations.md#renaming) — a versioned rename with a migration window, rather than a global reshaping |
| Compression, body size limits, headers | Ordinary ASP.NET Core middleware — these sit outside the wire |
| Readable JSON while debugging | Re-serialize locally with `WriteIndented`; the payload is already a `JsonElement` |


### Why a query can travel in a URL

The URL form exists because a cache decides what it can store from the method and the URL, before it looks at anything else. No cache between the client and the server stores a `POST`, and a request body is never part of a cache key. A `GET` with the query in its URL is an ordinary cacheable request, so [conditional requests](caching.md) work without either end implementing them by hand.

A `GET` carries the request in its URL rather than in a body, for two reasons. First, a browser does not send a body on a `GET`: the Fetch standard forbids it, which rules a body out for a WASM client and for the explorer. Second, any intermediary may drop the body of a `GET`. The server then receives a well-formed request (same method, same URL) with nothing to execute and returns 400, which the client cannot tell apart from a rejection it caused itself. The second reason applies to desktop and console clients too, so every client uses the URL form. A URL survives every hop.

The JSON is compressed because length is the binding constraint. A request repeats itself (`$type`, `member`, `path`), and a batch repeats itself more, so DEFLATE halves a typical query and takes a page's batch of ten to about a seventh. That is what lets a whole page's batch be a URL. DEFLATE was chosen over Brotli, which is a little smaller, because every browser can do it with no library (`CompressionStream`), and without the zlib header because the header says nothing the server does not know.

The result is base64url-encoded, which costs 1.33× and has no reserved characters, so the server reads exactly what the client wrote.
