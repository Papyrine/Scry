# Wire format

`Scry.Wire` defines the serializable query AST that the client and the server share. It is a **restricted, closed node vocabulary**, not general expression-tree serialization. Because the vocabulary is closed, the server can validate every query exhaustively.

Code rarely constructs these types by hand: the client translator emits them and the server consumes them. This page is the reference for anyone writing another client, debugging a request, or reviewing the surface.


## Serialization

All (de)serialization goes through `ScryJson`, whose options are part of the contract:

- Property names are **camelCase**.
- Dictionary keys (result rows) are **camelCase**.
- Enums are written as **names**, never numbers, with no naming policy applied.
- Null-valued **properties** are omitted, so optional AST members such as `predicate`, or a null constant's `value`, do not appear. Result rows are dictionaries, not properties, so an explicit `null` column is still written.
- Polymorphic types use a `$type` discriminator.
- Deserialization is **fail-closed**: unknown discriminators and malformed JSON throw `ScryWireException` instead of being skipped. So does a required member that is absent or null, such as a `where` with no `predicate` or a request whose `root` is `null`. It is not read as its default value.


### The vocabulary is source-generated

Because the vocabulary is closed, its serialization metadata can all be generated at compile time. `WireJsonContext` is a `System.Text.Json` `JsonSerializerContext` over the wire roots. The generator follows properties and `[JsonDerivedType]` from there, so it covers every operator, node, and envelope without any of them being listed twice. No wire type is read through reflection at run time. This matters most in a trimmed or ahead-of-time-compiled client, especially a Blazor WASM app, which would otherwise pay to build that metadata on its first query.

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
| Limit what a query can request | [`ScryOptions` limits](server.md#options) — pipeline length, expression and navigation depth, page size, `IN` values, streamed rows |
| Change a name on the wire | [`Name`](annotations.md#naming-a-source) and [`[PreviousNames]`](annotations.md#renaming) — a versioned rename with a migration window, rather than a global reshaping |
| Compression, body size limits, headers | Ordinary ASP.NET Core middleware — these sit outside the wire |
| Readable JSON while debugging | Re-serialize locally with `WriteIndented`; the payload is already a `JsonElement` |


## Request

<!-- snippet: wireRequest -->
<a id='snippet-wireRequest'></a>
```cs
public sealed record QueryRequest(int Version, string Root, IReadOnlyList<QueryOp> Pipeline)
{
    /// <summary>
    /// Creates a request stamped with the lowest <see cref="WireFormat"/> version that can carry its
    /// pipeline whole — see <see cref="WireFormat.RequiredVersion"/>.
    /// </summary>
    public static QueryRequest Create(string root, IReadOnlyList<QueryOp> pipeline, string? stamp = null) =>
        new(WireFormat.RequiredVersion(pipeline), root, pipeline)
        {
            Stamp = stamp
        };

    /// <summary>
    /// The schema stamp of the generated client model the query was written against, when known.
    /// Lets the server distinguish a stale client (generated against a different model) from an
    /// invalid query. Omitted on the wire when null. A request carries only what the vocabulary
    /// names — a member the server does not read is refused, not skipped — so a server that predates
    /// this member refuses a request carrying it, which is the fail-closed direction.
    /// </summary>
    public string? Stamp { get; init; }
}
```
<sup><a href='/src/Scry.Wire/QueryRequest.cs#L7-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireRequest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

```json
{
  "version": 1,
  "root": "Employee",
  "pipeline": [ ... ]
}
```

| Field | Meaning |
| --- | --- |
| `version` | Wire format version. The server rejects anything newer than it understands. |
| `root` | The source name — the allow-listed type name, or the attribute's [`Name`](annotations.md#naming-a-source) when set. |
| `pipeline` | Ordered operators, applied left to right. |
| `stamp` | Optional. The [schema stamp](#schema-stamp) of the model the client was generated against. Omitted when unknown. |

Because `root` is part of the contract, prefer setting `Name` over relying on the type name if the CLR type is likely to be renamed.

`QueryRequest.Create(root, pipeline)` fills in the lowest wire version that can carry the pipeline (`WireFormat.RequiredVersion`), and takes an optional schema stamp.


### One spelling per request

The server reads a request strictly, so that each query has exactly one byte string. The ETag, the URL form, and the audit fingerprint are all computed over the bytes, so two spellings of one request would produce two of each. The rules are:

- Enum names are matched **case-sensitively** (`"op":"Equal"`, never `"equal"`).
- A property named twice in one object is refused, rather than the last one winning.
- A member the vocabulary does not name is refused rather than skipped.
- `version` must be at least 1.
- A projection or join result cannot use one name twice, or a name starting with `$`, which the wire reserves for its own markers.

Breaking any of these rules is a `400` that names the rule.

Property names are the one exception. The server matches them without regard to case (`ScryJson` sets `PropertyNameCaseInsensitive`), so `"Version"` reads the same as `"version"`. A client that writes the camelCase names this page shows sends one spelling, and both shipped clients do.

### The URL form

A request can be sent in one of two ways, and the JSON above is identical in both. As a body:

```
POST {pattern}
Content-Type: application/json

{"version":1,"root":"Employee","pipeline":[...]}
```

Or, when it is short enough, as a URL, with the serialized request base64url-encoded into a single `q` parameter:

```
GET {pattern}?q=eyJ2ZXJzaW9uIjoxLCJyb290IjoiRW1wbG95ZWUi...
```

| | |
| --- | --- |
| Parameter | `q` (`QueryUrl.Parameter`) |
| Encoding | base64url of the UTF-8 JSON, unpadded (`QueryUrl.Encode`) |
| Limit | `ScryOptions.QueryUrlLimit`, by default `QueryUrl.MaxLength` (4096 encoded characters). Every response carries it in the `Scry-Url-Limit` header. |
| Over the limit | sent as a body instead |

`MapScry` maps `GET` and `POST` on the same pattern to the same handler, so the two forms differ only in transport: same validation, same allow-list, same policies, same response. The form is not a property of the query. A client can send either, and the server accepts both. A `QueryUrlLimit` of `0` is the exception: `MapScry` then maps no `GET` route, and the client sends every query as a body. [Which transport a query gets](caching.md#which-transport-a-query-gets) shows how the client chooses between the two forms.

The URL form exists because a cache decides what it can store from the method and the URL, before it looks at anything else. No cache between the client and the server stores a `POST`, and a request body is never part of a cache key. A `GET` with the query in its URL is an ordinary cacheable request, so [conditional requests](caching.md) work without either end implementing them by hand.

A `GET` carries the request in its URL rather than in a body, for two reasons. First, a browser does not send a body on a `GET`: the Fetch standard forbids it, which rules a body out for a WASM client and for the explorer. Second, any intermediary may drop the body of a `GET`. The server then receives a well-formed request (same method, same URL) with nothing to execute and returns 400, which the client cannot tell apart from a rejection it caused itself. The second reason applies to desktop and console clients too, so every client uses the URL form. A URL survives every hop.

The JSON is base64url-encoded rather than percent-encoded because length is the binding constraint: percent-encoding inflates JSON by about 1.84×, while base64url costs 1.33×. base64url also has no reserved characters, so the server reads exactly what the client wrote.

A URL, however, is logged by every hop it passes through, and appears in the `Referer` of the page's next request, constants included. Mark a member [`[Sensitive]`](annotations.md#sensitive), and the client sends any query that compares it with a constant as a body, whatever its length. A server that marks a member the client was generated before refuses the URL with [`requiresBody`](#error-responses), and the client sends the same request again as a body.

Decoding fails closed, like the rest of the wire: a `q` that is missing, is not base64url, or does not parse as a request is a 400, never a partial query.


## Operators

<!-- snippet: wireOperators -->
<a id='snippet-wireOperators'></a>
```cs
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(WhereOp), "where")]
[JsonDerivedType(typeof(OrderByOp), "orderBy")]
[JsonDerivedType(typeof(ThenByOp), "thenBy")]
[JsonDerivedType(typeof(SkipOp), "skip")]
[JsonDerivedType(typeof(TakeOp), "take")]
[JsonDerivedType(typeof(SelectOp), "select")]
[JsonDerivedType(typeof(SelectManyOp), "selectMany")]
[JsonDerivedType(typeof(OfTypeOp), "ofType")]
[JsonDerivedType(typeof(GroupByOp), "groupBy")]
[JsonDerivedType(typeof(DistinctOp), "distinct")]
[JsonDerivedType(typeof(ReverseOp), "reverse")]
[JsonDerivedType(typeof(JoinOp), "join")]
[JsonDerivedType(typeof(SetOp), "set")]
[JsonDerivedType(typeof(CountOp), "count")]
[JsonDerivedType(typeof(LongCountOp), "longCount")]
[JsonDerivedType(typeof(AnyOp), "any")]
[JsonDerivedType(typeof(AllOp), "all")]
[JsonDerivedType(typeof(FirstOp), "first")]
[JsonDerivedType(typeof(SingleOp), "single")]
[JsonDerivedType(typeof(LastOp), "last")]
[JsonDerivedType(typeof(AggregateOp), "aggregate")]
[JsonDerivedType(typeof(PageOp), "page")]
[JsonDerivedType(typeof(IgnoreQueryFiltersOp), "ignoreQueryFilters")]
public closed record QueryOp;
```
<sup><a href='/src/Scry.Wire/Operators/QueryOp.cs#L8-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireOperators' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

| `$type` | Payload | Meaning |
| --- | --- | --- |
| `where` | `predicate: Node` | Filter. After `groupBy` it filters the groups. |
| `orderBy` | `key: Node`, `descending: bool` | Primary ordering. |
| `thenBy` | `key: Node`, `descending: bool` | Secondary ordering. Must follow `orderBy`. |
| `skip` | `count: int` | Skips `count` rows. Needs an ordering before it. |
| `take` | `count: int` | Takes at most `count` rows. Needs an ordering before it. A `count` above `MaxPageSize` is rejected. |
| `select` | `projection: Projection` | Projects to the requested shape. At most one. |
| `selectMany` | `path: string` or `string[]` | Replaces the row with the elements of a `[QueryableCollection]`. At most one. |
| `ofType` | `type: string` | Narrows to a derived source, named as `root` names one. |
| `groupBy` | `keys: Node[]` | Groups by one to eight keys. Must be followed by `select`. |
| `distinct` | — | Deduplicates the projected rows. |
| `reverse` | — | Inverts the ordering. Must follow `orderBy`. |
| `join` | `root`, `kind`, `outerKey`, `innerKey`, `result`, optional `innerPredicate` or `innerOps` | Joins a second source. See [`join`](#join). |
| `set` | `kind`, `root`, `projection`, optional `predicate` or `operandOps` | Combines the projected rows with a second source. See [`set`](#set). |
| `count` / `longCount` | optional `predicate: Node` | Terminal, scalar. |
| `any` | optional `predicate: Node` | Terminal, scalar. |
| `all` | `predicate: Node` | Terminal, scalar. |
| `first` / `single` | `orDefault: bool`, optional `predicate: Node` | Terminal, single. |
| `last` | `orDefault: bool`, optional `predicate: Node` | Terminal, single. Needs an ordering before it. |
| `aggregate` | `function`, `selector: Node` | Terminal, scalar. Folds the whole sequence with `Sum`, `Average`, `Min` or `Max`. Comes before any `groupBy` or `select`. |
| `page` | `size: int?`, `cursor: string?` | Terminal, page. A bounded page of rows. Needs an ordering before it. A null `size` uses `DefaultPageSize`, capped at `MaxPageSize`, and a `size` above `MaxPageSize` is rejected. `cursor` resumes after a previous page (keyset). See [Paging](paging.md). |
| `ignoreQueryFilters` | — | Reads past the model's query filters, for the whole query. First in the pipeline, at most once, and never in a side pipeline. Refused unless the host allows it, and as a 403 for a caller its policy refuses. See [Query filters](query-filters.md). |

A pipeline has at most one terminal, and nothing can follow it.

The legal operator orderings form a small state machine. Any transition not drawn is illegal:<!-- include: pipeline-order. path: /docs/includes/pipeline-order.include.md -->

```mermaid
stateDiagram-v2
    direction TB
    [*] --> Source
    Source --> Restricting: Where / OrderBy / ThenBy / Skip / Take
    Restricting --> Restricting: (any order, any number)
    Source --> Restricting: OfType
    Restricting --> Restricting: OfType
    Source --> Restricting: SelectMany
    Restricting --> Restricting: SelectMany
    Source --> Grouped: GroupBy
    Restricting --> Grouped: GroupBy
    Grouped --> Grouped: Where (HAVING)
    Restricting --> Restricting: Reverse
    Source --> Projected: Select
    Restricting --> Projected: Select
    Grouped --> Projected: Select (mandatory)
    Source --> Deduplicated: Distinct
    Restricting --> Deduplicated: Distinct
    Projected --> Deduplicated: Distinct
    Deduplicated --> Projected: Select
    Deduplicated --> Deduplicated: OrderBy / Skip / Take
    Source --> [*]: terminal
    Restricting --> [*]: terminal
    Projected --> Combined: Union / Concat / Intersect / Except
    Combined --> [*]: terminal
    Projected --> [*]: terminal
    Deduplicated --> [*]: terminal
```

No ordering, `Skip` or `Take` can follow `GroupBy`, a `GroupBy` needs a `Select` before any
terminal, and a query can have only one `GroupBy` and one `Select`. A `Where` after `GroupBy` is the
one exception: it filters the groups rather than the rows, and reads only the key and aggregates.
`ThenBy` and `Reverse` without a preceding `OrderBy` are rejected, and nothing can follow a terminal.

A set operation combines the projected rows with a second source, so, as with a join, only a terminal
can follow it. The combined rows come from two sources, so there is no single root left to read.

`OfType` narrows to a derived type. The query stays in the restricting state, but now reads that
type, so the members the derived type declares can be named, and the base's members still can.

`SelectMany` flattens a collection into its elements. The query stays in the restricting state, but
against a different row: everything after it is written against the element. A query can have only
one `SelectMany`, and an ordering written before it does not carry across.

`Distinct` deduplicates the projected rows, so the only operators that can follow it are the `Select`
whose rows it deduplicates (if not already written), a terminal (but not `All`, an aggregate or a
page), and, over a flat projection of up to eight members, an `OrderBy` naming one of them, with `Skip`
and `Take` over the resulting order. A filter after it would describe the rows that went into it, and
paging without an ordering would slice an order the deduplication never defined.<!-- endInclude -->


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

<!-- snippet: wireJoinKinds -->
<a id='snippet-wireJoinKinds'></a>
```cs
/// <summary>Which rows a join keeps.</summary>
public enum JoinKind
{
    /// <summary>Only rows with a match on both sides.</summary>
    Inner,

    /// <summary>Every outer row, with nulls where the inner side has no match.</summary>
    Left,

    /// <summary>Every inner row, with nulls where the outer side has no match.</summary>
    Right,

    /// <summary>
    /// Every outer row, paired with the matching inner rows as a group. The group is only ever
    /// aggregated — a projected group would make the response nested.
    /// </summary>
    Group
}
```
<sup><a href='/src/Scry.Wire/JoinKind.cs#L3-L22' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireJoinKinds' title='Start of snippet'>anchor</a></sup>
<a id='snippet-wireJoinKinds-1'></a>
```cs
/// <summary>Which side of a join a projected member reads from.</summary>
public enum JoinSide
{
    Outer,
    Inner
}
```
<sup><a href='/src/Scry.Wire/JoinSide.cs#L3-L10' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireJoinKinds-1' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`root` names the second source, which the server resolves through the same allow-list as the request's own root. `kind` is `Inner`, `Left`, `Right` or `Group`, for LINQ's `Join`, `LeftJoin`, `RightJoin` and `GroupJoin`. `outerKey` and `innerKey` are scalar expressions, each read against its own side. A composite key is a [`compositeKey`](#compositekey) on both sides, with the same number of parts.

A join has its own projection, `result`, rather than a following `select`. Each member names the `side` it reads and a `path` on that side. In a `Group` join, an inner member carries an `aggregate` instead, written without `$type` and with an empty `path`, because the group can only be folded. Only `count`, `longCount`, `any`, `first` and `single` can follow a `join`.

The inner side can be filtered in one of two ways, never both. `innerPredicate` is a single filter. `innerOps` is a side pipeline: `where` operators, then an `orderBy` with any `thenBy`, bounded by `skip`, `take` or both. A request with `innerOps` needs wire version 2.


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

<!-- snippet: wireSetKinds -->
<a id='snippet-wireSetKinds'></a>
```cs
/// <summary>How two sequences are combined.</summary>
public enum SetKind
{
    /// <summary>Rows of either side, deduplicated.</summary>
    Union,

    /// <summary>Rows of either side, keeping duplicates.</summary>
    Concat,

    /// <summary>Rows on both sides.</summary>
    Intersect,

    /// <summary>Rows on the first side that are not on the second.</summary>
    Except
}
```
<sup><a href='/src/Scry.Wire/Operators/SetKind.cs#L3-L19' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireSetKinds' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A `set` follows the query's `select` and combines its rows with the rows of the source `root`. `projection` is the second side's own projection. It must list the same member names, in the same order, as the first side's, and both must be flat lists of at most eight members. The second side can be filtered with `predicate`, or with `operandOps`, a side pipeline under the same rules as a join's `innerOps`, which also needs wire version 2. Only `count`, `longCount` and `any` can follow a `set`.


## Expressions

<!-- snippet: wireExpressions -->
<a id='snippet-wireExpressions'></a>
```cs
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(MemberNode), "member")]
[JsonDerivedType(typeof(ElementNode), "element")]
[JsonDerivedType(typeof(ConstNode), "const")]
[JsonDerivedType(typeof(BinaryNode), "binary")]
[JsonDerivedType(typeof(UnaryNode), "unary")]
[JsonDerivedType(typeof(CallNode), "call")]
[JsonDerivedType(typeof(ConditionalNode), "conditional")]
[JsonDerivedType(typeof(SubqueryNode), "subquery")]
[JsonDerivedType(typeof(CollateNode), "collate")]
[JsonDerivedType(typeof(InSourceNode), "inSource")]
[JsonDerivedType(typeof(AggregateNode), "aggregate")]
[JsonDerivedType(typeof(GroupKeyNode), "groupKey")]
[JsonDerivedType(typeof(CompositeKeyNode), "compositeKey")]
public closed record Node;
```
<sup><a href='/src/Scry.Wire/Expressions/Node.cs#L7-L23' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireExpressions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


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

<!-- snippet: wireTypeTags -->
<a id='snippet-wireTypeTags'></a>
```cs
/// <summary>The CLR shape of a constant literal on the wire. The server reconciles it against the
/// member type at the comparison site.</summary>
public enum ClrTypeTag
{
    Null,
    String,
    Boolean,
    Int32,
    Int64,
    Decimal,
    Double,
    DateTime,
    DateOnly,
    Guid,
    Bytes,
    Enum
}
```
<sup><a href='/src/Scry.Wire/ClrTypeTag.cs#L3-L21' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireTypeTags' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The tag is a hint, not an instruction. The server parses the value into the **member's** type at the comparison site, so `tag` never decides which CLR type is constructed. Types with no tag of their own (`TimeOnly`, `TimeSpan`, `DateTimeOffset`, `char`) are sent as `String` and reconciled the same way. A `Bytes` value is a `byte[]` written as a base64 string.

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

A `DateTimeOffset` keeps its own offset: the offset is part of the value, and the server parses it back whole.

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

<!-- snippet: wireBinaryOps -->
<a id='snippet-wireBinaryOps'></a>
```cs
/// <summary>Binary operators allowed in a predicate or projection expression.</summary>
public enum BinaryOp
{
    Equal,
    NotEqual,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,
    AndAlso,
    OrElse,
    Add,
    Subtract,
    Multiply,
    Divide,
    Modulo,
    Coalesce
}

/// <summary>Unary operators allowed in an expression.</summary>
public enum UnaryOp
{
    Not,
    Negate
}
```
<sup><a href='/src/Scry.Wire/BinaryOp.cs#L3-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireBinaryOps' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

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

<!-- snippet: wireFunctions -->
<a id='snippet-wireFunctions'></a>
```cs
/// <summary>The closed set of functions a client may call on a value. No free-form method names.</summary>
public enum KnownFunction
{
    StringContains,
    StringStartsWith,
    StringEndsWith,
    StringToLower,
    StringToUpper,
    StringIsNullOrEmpty,
    StringIsNullOrWhiteSpace,
    StringLength,
    StringTrim,
    StringTrimStart,
    StringTrimEnd,
    StringSubstring,
    StringIndexOf,
    StringReplace,

    /// <summary>
    /// The first and last character of a string, as <c>FirstOrDefault</c> and <c>LastOrDefault</c>
    /// spell them — a substring of one, taken at either end. The indexer that looks like it means the
    /// same is not carried: no provider translates it, and one that reads past the end of the text
    /// would fault where these answer with the default.
    /// </summary>
    StringFirst,
    StringLast,
    DateYear,
    DateMonth,
    DateDay,
    DateHour,
    DateMinute,
    DateSecond,
    DateMillisecond,
    DateDayOfYear,

    /// <summary>
    /// The sub-millisecond parts, each within the one above it: 0-999 microseconds of the
    /// millisecond, 0-999 nanoseconds of the microsecond. SQL Server's DATEPART counts them from the
    /// whole second, so the server takes the remainder, exactly as EF does.
    /// </summary>
    DateMicrosecond,
    DateNanosecond,

    /// <summary>The count of days since 0001-01-01 (<c>DateOnly.DayNumber</c>).</summary>
    DateDayNumber,

    /// <summary>
    /// The day of the week, numbered as <see cref="System.DayOfWeek"/> does — 0 for Sunday. The server
    /// owns how that is expressed in SQL, since the obvious formulation is not deterministic.
    /// </summary>
    DateDayOfWeek,
    DateDate,

    /// <summary>
    /// The time of day a date carries, as the <see cref="System.TimeSpan"/> since midnight. The
    /// counterpart of <see cref="DateDate"/>, which drops the same part instead of keeping it.
    /// </summary>
    DateTimeOfDay,

    /// <summary>
    /// The parts of an elapsed time, each within the unit above it — the hours of the day, the
    /// minutes of the hour, and so on down. Whole totals (<c>TotalHours</c> and its siblings) are a
    /// division rather than a part and no provider translates them, so they are not carried.
    /// </summary>
    TimeSpanHours,
    TimeSpanMinutes,
    TimeSpanSeconds,
    TimeSpanMilliseconds,
    TimeSpanMicroseconds,
    TimeSpanNanoseconds,

    /// <summary>
    /// Reading one temporal type as another: the date or the time half of a timestamp, a time read as
    /// an elapsed time, and a date and a time composed back into one. Each is a conversion the
    /// database performs, so the answer does not depend on the client's calendar or its clock.
    /// </summary>
    DateOnlyFromDateTime,
    TimeOnlyFromDateTime,
    TimeOnlyFromTimeSpan,
    DateTimeFromDateAndTime,

    /// <summary>
    /// Unix time, counted from 1970-01-01 UTC (<c>DateTimeOffset.ToUnixTimeSeconds</c>). The
    /// <c>DateTime</c> / <c>UtcDateTime</c> / <c>LocalDateTime</c> readings of an offset are not
    /// carried alongside them: the provider has a translation only for a column whose store type is
    /// <c>datetimeoffset</c> and refuses the expression otherwise, and the local reading would go
    /// through <c>CURRENT_TIMEZONE_ID()</c> — the server's own zone — even where it does translate.
    /// </summary>
    UnixSecondsFromOffset,
    UnixMillisecondsFromOffset,

    DateAddYears,
    DateAddMonths,
    DateAddDays,
    DateAddHours,
    DateAddMinutes,
    DateAddSeconds,
    DateAddMilliseconds,
    /// <summary>
    /// Joins the target and the argument into one string, converting either if it is not one already.
    /// C# writes this as <c>+</c>, but the operator alone does not say it: an Add of a string and a
    /// number is a concatenation, while an Add of two numbers is arithmetic, and only the client can
    /// tell which was written.
    /// </summary>
    StringConcat,

    /// <summary>
    /// The target's value as text — <c>ToString()</c> with no arguments. The formatted overload is not
    /// part of the set: no provider translates it, and the SQL function that would express it reads
    /// the server's language, so the same row would format differently per connection.
    /// </summary>
    StringFrom,

    MathAbs,
    MathCeiling,
    MathFloor,
    MathRound,
    MathTruncate,
    /// <summary>
    /// The sign of the target: -1, 0, or 1. The server composes it from comparisons rather than from
    /// SQL's own function, whose result takes the argument's type and so cannot be read back as the
    /// <see cref="int"/> this returns.
    /// </summary>
    MathSign,

    MathSqrt,
    MathPow,
    MathExp,

    /// <summary>Natural logarithm, or — with one argument — the logarithm to that base.</summary>
    MathLog,
    MathLog10,
    MathSin,
    MathCos,
    MathTan,
    MathAsin,
    MathAcos,
    MathAtan,

    /// <summary>The angle whose tangent is the target over the argument (<c>Math.Atan2(y, x)</c>).</summary>
    MathAtan2,

    /// <summary>
    /// The greater / lesser of the target and the argument (<c>Math.Max</c> / <c>Math.Min</c>). The
    /// server composes each from a comparison rather than using SQL's GREATEST and LEAST, which exist
    /// only from SQL Server 2022; a null operand keeps the answer null.
    /// </summary>
    MathMax,
    MathMin,

    /// <summary>
    /// Degrees to radians and back (<c>double.DegreesToRadians</c> / <c>RadiansToDegrees</c> —
    /// statics on the floating types rather than on <c>Math</c>). Defined over double alone, so the
    /// target is widened to reach them.
    /// </summary>
    MathDegreesToRadians,
    MathRadiansToDegrees,

    /// <summary>
    /// Membership of a client-supplied set (SQL <c>IN</c>). The target is the value being tested and
    /// every argument is a <see cref="ConstNode"/>; the server caps the number of values.
    /// </summary>
    In,

    /// <summary>
    /// Whether the target — a [Flags] enum member — carries the argument's bits
    /// (<c>Enum.HasFlag</c>). A combined flag travels by name exactly as <c>Enum.ToString</c> spells
    /// it: <c>"Parking, Gym"</c>.
    /// </summary>
    EnumHasFlag,

    /// <summary>
    /// Reads text as a value — <c>int.Parse</c> / <c>Convert.ToInt32</c> and their siblings; the
    /// inverse of <see cref="StringFrom"/> — or, over a number, widens it to the named type, which
    /// is how a cast such as <c>(double)member</c> travels. Only a widening conversion is carried: SQL's
    /// numeric-to-numeric conversions truncate where the CLR's round, so a narrowing one would answer
    /// differently per source. Text that does not parse faults at execution, exactly as it would in
    /// memory.
    /// </summary>
    Int32From,
    Int64From,
    DecimalFrom,
    DoubleFrom,
    BooleanFrom,
    ByteFrom,
    Int16From,
    SingleFrom,

    /// <summary>
    /// Three-way comparison (<c>a.CompareTo(b)</c>, <c>string.Compare(a, b)</c>): -1, 0, or 1, or
    /// null when either operand is — a comparison against a value that is not there has no direction.
    /// Numbers, text and dates compare; text compares under the server's collation, exactly as its
    /// ordering does.
    /// </summary>
    CompareTo,

    /// <summary>
    /// Questions about a binary member's bytes, without reading them: how many there are
    /// (<c>DATALENGTH</c>), whether a byte is among them (<c>CHARINDEX</c>), and the byte at one
    /// position. An <c>[Attachment]</c> answers none of them — its value is the one thing no query
    /// reads — so these reach a plain or <c>[BinaryTransfer]</c> member only. <c>Any()</c> is absent
    /// because the provider refuses it; ask whether <see cref="BytesLength"/> is above zero, which is
    /// the same question and does translate.
    /// </summary>
    BytesLength,
    BytesContains,
    BytesElementAt
}
```
<sup><a href='/src/Scry.Wire/KnownFunction.cs#L3-L212' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireFunctions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

There is no free-form method name anywhere in the format. This enum is the complete set of behaviour a client can request.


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

<!-- snippet: wireStringMatch -->
<a id='snippet-wireStringMatch'></a>
```cs
/// <summary>
/// How a string comparison should treat case. The client names the intent, never a
/// collation: a collation cannot be parameterized and would reach the SQL as text,
/// so which one implements each intent is the server's to configure.
/// </summary>
public enum StringMatch
{
    CaseSensitive,
    CaseInsensitive
}
```
<sup><a href='/src/Scry.Wire/StringMatch.cs#L3-L14' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireStringMatch' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Asks for a case sensitivity on a text value. The `StringComparison` overloads of `Contains`, `StartsWith`, `EndsWith` and `Equals` produce it, wrapped around the text they compare, such as the `target` of a `StringContains` call. The request names only the sensitivity. The collation that implements it is server configuration (`CaseSensitiveCollation` and `CaseInsensitiveCollation`), and a server with no collation for the requested `match` rejects the request.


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

<!-- snippet: wireSubqueryFunctions -->
<a id='snippet-wireSubqueryFunctions'></a>
```cs
/// <summary>
/// The questions a client may ask about an exposed collection navigation. Every one folds the
/// collection to a single value — there is no function here that returns its rows.
/// </summary>
public enum SubqueryFn
{
    Any,
    All,
    Count,
    Sum,
    Average,
    Min,
    Max
}
```
<sup><a href='/src/Scry.Wire/SubqueryFn.cs#L3-L18' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireSubqueryFunctions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A question about a collection on the row, which the database answers with a correlated subquery. `path` names a `[QueryableCollection]` or a collection of values. The optional `predicate` filters the elements, and `selector` is the value that `Sum`, `Average`, `Min` and `Max` fold. Both read the collection's element, against the element type's own allow-list, or through [`element`](#element) for a collection of values. The result is always a scalar. A `subquery` cannot contain another `subquery` or an `inSource`.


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

Tests whether `value`, read from the row, is among the `selector` values of the source `root`. The database runs it as SQL's `IN (SELECT …)`. The server resolves `root` through the allow-list and applies that source's row policies before the test. The optional `predicate` filters the other source. `selector` and `predicate` read the other source, against its own allow-list. An `inSource` cannot contain a `subquery` or another `inSource`.


### `aggregate`

```json
{ "$type": "aggregate", "function": "Sum", "selector": { "$type": "member", "path": "Amount" } }
```

<!-- snippet: wireAggregates -->
<a id='snippet-wireAggregates'></a>
```cs
/// <summary>
/// Aggregate functions, used either in a projection over a grouped query or as a terminal folding
/// the whole sequence to one scalar. <see cref="Count"/> is grouped-projection only — counting a
/// sequence has its own terminal — and so is <see cref="Join"/>, which has no terminal form.
/// </summary>
public enum AggregateFn
{
    Count,
    Sum,
    Average,
    Min,
    Max,

    /// <summary>
    /// Joins the group's text values into one string (SQL <c>STRING_AGG</c>), separated by
    /// <see cref="AggregateNode.Separator"/>. The values are ordered by themselves: SQL leaves the
    /// concatenation order unspecified, so the server imposes one, and the same answer reads from
    /// any source.
    /// </summary>
    Join
}
```
<sup><a href='/src/Scry.Wire/AggregateFn.cs#L3-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireAggregates' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`selector` is the value folded. A plain `Count` omits it, and every other function requires it. Three optional fields shape the fold:

| Field | Written in C# as | Meaning |
| --- | --- | --- |
| `predicate: Node` | `_.Where(pred).Sum(…)`, or `_.Count(pred)` | Folds only the rows that match. |
| `distinct: bool` | `_.Select(sel).Distinct().Count()` | Folds only the distinct selected values. Needs a `selector`, `Count` included. Omitted when false. |
| `separator: string` | `string.Join(", ", _.Select(sel))` | Required by `Join`, and refused by every other function. `Join` takes no `predicate` or `distinct`. |

A request that uses `predicate` or `distinct` needs wire version 2. An `aggregate` node is valid in the `select` or `where` that follows a `groupBy`, and as the `aggregate` of a `Group` join's inner member. The `aggregate` operator folds a whole sequence instead, and carries only `function` and `selector`.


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

<!-- snippet: wireProjectionValues -->
<a id='snippet-wireProjectionValues'></a>
```cs
/// <summary>
/// The value of a projection member. The set is closed, so a projection member is an expression, a
/// nested projection or a projected collection, and can be nothing else.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(NodeValue), "node")]
[JsonDerivedType(typeof(NestedValue), "nested")]
[JsonDerivedType(typeof(CollectionValue), "collection")]
public closed record ProjectionValue;

/// <summary>A projection member backed by an expression (a member path or an aggregate).</summary>
public sealed record NodeValue(Node Node) :
    ProjectionValue;

/// <summary>A projection member backed by a nested projection into a navigation property.</summary>
public sealed record NestedValue(
    [property: JsonConverter(typeof(PathConverter))] IReadOnlyList<string> Path,
    Projection Projection) :
    ProjectionValue;
```
<sup><a href='/src/Scry.Wire/Projections/ProjectionValue.cs#L3-L23' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireProjectionValues' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

| `$type` | Payload | Produces |
| --- | --- | --- |
| `node` | `node: Node` | A scalar leaf, or an aggregate in a grouped select. |
| `nested` | `path: string` or `string[]`, `projection: Projection` | A nested JSON object built from a navigation. |
| `collection` | `path: string` or `string[]`, optional `predicate: Node`, and one of `selector: Node` or `projection: Projection` | A JSON array built from a `[QueryableCollection]`: one value per element under `selector`, or one flat object per element under `projection`. |

A projection must have at least one member. Nested projections are not allowed in a grouped select, and nesting depth is capped by `MaxNavigationDepth`. A `collection` can only be a top-level member. Its `predicate`, `selector` and `projection` read the collection's element, and none of them can contain a `subquery`, an `inSource`, a `nested` or another `collection`.


## Response

<!-- snippet: wireResponse -->
<a id='snippet-wireResponse'></a>
```cs
public sealed partial record QueryResponse(
    [property: JsonPropertyOrder(0)] int Version,
    [property: JsonPropertyOrder(1)] ResultKind Kind,
    JsonElement Payload)
{
    /// <summary>Creates a response stamped with the current <see cref="WireFormat.Version"/>.</summary>
    public static QueryResponse Create(ResultKind kind, JsonElement payload) =>
        new(WireFormat.Version, kind, payload);

    /// <summary>
    /// The server's schema stamp, carried on every successful response so a client can compare it
    /// against its own and detect a drifted model. The HTTP transport also advertises it as a header
    /// (<see cref="WireFormat.SchemaStampHeader"/>), which additionally covers error responses; this is
    /// the channel every other transport uses.
    /// </summary>
    [JsonPropertyOrder(3)]
    public string? Stamp { get; init; }

    /// <summary>
    /// Renamed enum values ([PreviousNames] on the server model), sent only when the request's schema
    /// stamp differs from the server's. Lets a client generated before a rename resolve a value name
    /// it does not know to one it does. Null otherwise, and omitted from the JSON.
    /// </summary>
    [JsonPropertyOrder(4)]
    public IReadOnlyList<EnumAlias>? EnumAliases { get; init; }

    /// <summary>
    /// The raw binary parts a <see cref="ScryBinary.ContentType"/> response arrived with, in wire
    /// order, set by the transport for <c>ScryJson.DeserializePayload</c> to resolve placeholders
    /// against. Never serialized — the parts travel beside the JSON, not inside it.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<byte[]>? BinaryParts { get; init; }
}
```
<sup><a href='/src/Scry.Wire/QueryResponse.cs#L15-L50' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireResponse' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

```json
{
  "version": 2,
  "kind": "List",
  "payload": [ { "name": "Alice", "status": "FullTime" } ],
  "stamp": "9PcWs1g22NAOclcT"
}
```

| `kind` | `payload` |
| --- | --- |
| `List` | An array of projected row objects. |
| `Single` | One projected row object, or `null`. |
| `Scalar` | A bare value (`int` for `count`, `bool` for `any`). |
| `Page` | A `ScryPage` envelope: `{ items: [...], hasMore: bool, cursor: string? }` — `cursor` set for a seek-safe page, else null. See [Paging](paging.md). |

The client checks that `kind` matches the terminal it sent and throws `ScryWireException` if it does not.

`stamp` is the server's [schema stamp](#schema-stamp), included in **every** successful response. A client compares it with its own stamp to notice that the model has drifted. Over HTTP the same value is also sent as the `Scry-Schema-Stamp` header, which covers *error* responses too, where there is no body to read it from. Every other transport, such as the SignalR hub or a host that calls `ScryProcessor` directly, uses the body, so [drift detection](schema-versioning.md#detecting-a-stale-client) does not depend on HTTP.

`enumAliases` is optional and **additive**. It appears only when the request's schema stamp differs from the server's and the model declares enum value renames with `[PreviousNames]` ([Annotations](annotations.md#renaming)). Each entry maps the name a value is serialized under in the payload to the names the value was previously exposed under:

```json
{
  "version": 2,
  "kind": "List",
  "payload": [ { "name": "Carol", "status": "Contractor" } ],
  "enumAliases": [ { "enumName": "Status", "valueName": "Contractor", "previousNames": [ "Freelancer" ] } ]
}
```

The payload itself always uses the **current** name. The aliases are a translation table for a reader generated before the rename, never a second serialization. A reader that does not understand the field ignores it.

**A response declares its length when it can.** The server writes the envelope into a buffer. If the whole envelope fits under the server's [`ResponseSpillThreshold`](server.md#response-size) (64 KB by default), it is sent as one body with a `Content-Length`. A larger result is sent as it is written instead, without a length: the response is chunked, and its status was committed before the last row was read.

Past the threshold, the status is already sent, so a later failure cannot become a `400` or a `500`. The server cuts the response short instead, and a reader can always tell. The envelope's closing `stamp` is written only after the last row, and the host ends a cut response abnormally: HTTP/1.1 closes the connection with no terminating chunk, and HTTP/2 resets the stream. A reader must treat a body that ends early as a failure. [Streamed results](#streamed-results) have the same problem, and solve it with a closing marker. A response with [binary parts](#binary-transfer) is never sent early, whatever the threshold, because its parts have to come before the JSON that references them.


### Error responses

A request that does not produce a result gets a `ScryError` instead, with the status [the endpoint chose](server.md#error-handling):

```json
{ "error": "Property 'Salary' is not allow-listed on 'Employee'.", "code": "Validation" }
```

| Field | Meaning |
| --- | --- |
| `error` | What was rejected, or the fixed execution-failure message for a `500`. Written for a person to read. Capped at 1024 characters, since a rejection often quotes the client's own text back to it. |
| `code` | The category of the endpoint's response: one of `WireFormat`, `Validation`, `StaleClient`, `Forbidden`, `UnsupportedMedia`, `ExecutionFailed`, `SubscriptionLimit`, and for [commands](#commands) `NotFound`, `PayloadTooLarge`, `CommandLimit`, `Refused`, `InvalidPayload` and `ReadOnly`. A client branches on this field. The endpoint always writes it, so a body without one came from somewhere else, such as a proxy. |
| `requiresBody` | Optional. `true` only when the query was refused because it arrived as a URL and compares a `[Sensitive]` member with a constant. It is separate from `code`: it tells the client what to do next (resend the same request in a body), and can come with any rejection code. Omitted when false. |
| `errors` | Optional. With `InvalidPayload`, each `CommandError` the command's payload broke: a `message`, and where it applies a `member` and an `index`. See [Commands](#commands). |

The codes are deliberately coarse. A code names the category of the response, never which member or which rule was involved. So a code reveals nothing that the status and the fixed message do not already reveal, which is why the fixed `500` body can include one.

There is no error envelope for a failure found *after* the response has started: the status is committed by then, and a [stream](#streamed-results) reports it in its closing marker instead.


### Streamed results

A request sent to the [`…/stream` endpoint](server.md#mapping-the-endpoint) gets a newline-delimited JSON response (`application/x-ndjson`) instead: one JSON value per line, with a marker line before and after the rows.

```
{"$scry":"begin","version":2,"stamp":"WsQ9hxzDNvqFuufg"}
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

The marker carries either a validation message, for a failure the client caused, or a generic message. This is the same rule a non-streamed `500` follows, so nothing internal leaks either way. The marker also carries the `code` the status would have had if the failure had come before the first row: `Validation` here, `ExecutionFailed` for a provider fault, and `StaleClient` when the request's stamp shows that the client is out of date. A reader reports the marker as the same failure as that status, so code that handles a rejection or a stale client before the first row also handles one after the tenth.


## Live queries

A request sent to the [`…/subscribe` endpoint](server.md#mapping-the-endpoint) is an ordinary `QueryRequest`, and adds no query vocabulary: a [live query](live-queries.md) is a query that is answered more than once. The response is `text/event-stream`, and each event is one of five kinds:

```
event: result
id: 3q2-7wEJk1xP…
data: {"version":2,"kind":"List","payload":[…],"stamp":"WsQ9hxzDNvqFuufg"}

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
| `error` | | A [`ScryError`](#error-responses). Closes the stream after a failure. |
| `end` | | `reconnect`, and an optional `reason` (`lifetime`, `expired` or `shutdown`) that is meant for logging, not for branching on. Closes a stream that did not fail. |

**Every event has a `data:` line**, including the two events with no content. A reader built on a platform's own event-stream parser never sees an event without one, so a heartbeat written as a bare `event:` line would not keep the connection open.

**When the server closes a stream, it sends exactly one of `error` and `end`.** A stream that stops with neither was cut off. A reader must treat it like a [stream without its closing marker](#streamed-results): as a transport failure, and send the request again. The new request's `Last-Event-ID` carries the `id` of the last `result` received. [When the connection ends](live-queries.md#when-the-connection-ends) shows how the client reconnects.

The server runs the query for the first answer before it commits the response, so every reason to refuse a request still produces [an ordinary status with an ordinary body](#error-responses). One code belongs to this endpoint alone: `SubscriptionLimit`, with a `503` when the server already has as many live queries as it allows, and a `429` when the caller does.


### Over a hub

A transport with no status line offers the same four operations, under the names in `ScryHubProtocol`: `Query`, `Batch`, `Stream` and `Subscribe`. The one that ships is [a SignalR hub](live-queries.md#over-signalr-instead-of-http). Each operation takes the same request JSON as the matching endpoint and returns the same response JSON, **as a string**, so that [this format's serializer](#serialization) reads and writes it, never the hub's own.

A failure is returned as the [`error` marker](#streamed-results) that a failed stream closes with. Here the marker carries the `code` a status line would have implied:

```
{"$scry":"error","error":"Property 'Salary' is not allow-listed on 'Employee'.","code":"Validation"}
```

For a `Query` or a `Batch`, the marker is the whole response. For a `Stream` or a `Subscribe`, it is the last item. It is the same marker, `code` included, that the `…/stream` endpoint closes with when a failure happens after the first row, the one case where the status can no longer report the failure. So a reader handles one marker, whichever transport delivered it.


## Commands

A client sends a [command](commands.md) by `POST`ing a `CommandRequest` to `…/command`. The request has its own version, separate from the query wire, which it does not affect:

<!-- snippet: wireCommandRequest -->
<a id='snippet-wireCommandRequest'></a>
```cs
public sealed record CommandRequest(int Version, string Command, Guid Id, JsonElement Payload)
{
    /// <summary>The current command request version. Versioned apart from the query wire, which this does not touch.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Creates a request stamped with <see cref="CurrentVersion"/>.</summary>
    public static CommandRequest Create(string command, Guid id, JsonElement payload, string? stamp = null) =>
        new(CurrentVersion, command, id, payload)
        {
            Stamp = stamp
        };

    /// <summary>
    /// The schema stamp of the generated client model the command came from, when known. Read for the
    /// same reason <see cref="QueryRequest.Stamp"/> is — to attribute a rejection to a stale client —
    /// and never as an authorization input.
    /// </summary>
    public string? Stamp { get; init; }
}
```
<sup><a href='/src/Scry.Wire/CommandRequest.cs#L12-L32' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireCommandRequest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

```json
{"version":1,"command":"RenameEmployee","id":"8c5b3f0e-6a0c-4b8e-9f4e-2d7f1c0b9a31","payload":{"id":3,"name":"Aaron Renamed"},"stamp":"WsQ9hxzDNvqFuufg"}
```

The client generates `id`, and the command is identified by it from then on: its receipts carry it, a client uses it to request the command again, and the audit trail records it. `payload` contains the command's properties, camel-cased, and the server binds it into the server's own class. A duplicate `id` is refused.

The response is a `CommandReceipt`:

<!-- snippet: wireCommandReceipt -->
<a id='snippet-wireCommandReceipt'></a>
```cs
public sealed record CommandReceipt(int Version, Guid Id, CommandStatus Status)
{
    /// <summary>Creates a receipt stamped with <see cref="CommandRequest.CurrentVersion"/>.</summary>
    public static CommandReceipt Create(Guid id, CommandStatus status) =>
        new(CommandRequest.CurrentVersion, id, status);

    /// <summary>What the handler answered with, for a completed command that has a result.</summary>
    public JsonElement? Result { get; init; }

    /// <summary>
    /// Why a failed command failed: the message a handler chose to show, or a fixed one. Nothing
    /// internal leaves the server this way.
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// What a failed command's handler said was wrong, one error at a time, each naming the payload
    /// member it is about where it is about one. Null where it said nothing more than
    /// <see cref="Error"/>, which still says all of it.
    /// </summary>
    public IReadOnlyList<CommandError>? Errors { get; init; }

    /// <summary>The server's schema stamp, as every response carries it.</summary>
    public string? Stamp { get; init; }
}
```
<sup><a href='/src/Scry.Wire/CommandReceipt.cs#L12-L38' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireCommandReceipt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

| `status` | Means |
| --- | --- |
| `Pending` | Accepted and still being handled. The outcome follows. |
| `Completed` | Handled. For a command that has a result, `result` contains what the handler returned. |
| `Failed` | Accepted, then not completed. `error` contains the handler's own message if it provided one, and otherwise a fixed text. `errors`, where the handler gave some, lists what was wrong one `CommandError` at a time (see [Saying what was wrong](commands.md#saying-what-was-wrong)). |

If a command completes or fails within the server's sync window, the response is its final receipt, as `application/json`. Otherwise the response is `200 text/event-stream`, framed like a [live query's](#live-queries) events: a `result` event whose data is the `Pending` receipt, sent at once; a `result` whose data is the final receipt, sent when the command finishes; then the end of the stream. `ping` and `end` work as they do for a live query. There is no event `id` and no `Last-Event-ID`: requesting the command again returns the current receipt, which is already idempotent. A stream that closes before the final receipt, with neither `error` nor `end`, was cut off. [A command that takes longer](commands.md#a-command-that-takes-longer) shows the exchange from the client's side.

**Requesting a command again.** For the caller that sent the command, `GET …/command/{id}` returns exactly what the command's own response would have: the final receipt, or the stream while the command is still running. For any other caller, and for an id this node does not hold, it returns a `404`. The two cases have the same body.

**Capabilities.** `GET …/capabilities` returns `CommandCapabilities`:

| Field | Meaning |
| --- | --- |
| `version` | The command request version. |
| `commands` | The names of the commands, and of the [capabilities](capabilities.md), that this caller's policies allow. Commands and capabilities are listed together, in name order. |
| `stamp` | The server's schema stamp. |
| `refused` | Each name the caller's policies refuse, with its reason. Omitted when nothing is refused. |
| `readOnly` | Why the server takes no commands right now, as its [read-only policy](commands.md#a-server-that-takes-no-commands) says. Omitted while it takes them. |

The document is advisory, and sent as `no-store`. A host with capabilities maps it even with commands off, and then lists the capabilities alone.

Every reason to refuse a command is checked before the response is committed, so each refusal is an [ordinary status](#error-responses):

| Status | `code` | For |
| --- | --- | --- |
| `400` | `WireFormat`, `Validation`, `StaleClient` | A body that cannot be read, an unknown command, a payload that does not bind |
| `400` | `InvalidPayload` | A payload that breaks the command's DataAnnotations or a validator's rules. The body's `errors` lists each `CommandError`, naming the payload member it is about by the command class's property name, where it names one. Over a hub the `error` marker carries the same `errors` |
| `403` | `Forbidden` | A caller the command's policy refuses outright |
| `404` | `NotFound` | A target that is absent, hidden, or refused by the command's row policy — one answer for all three |
| `409` | `Refused` | A target the caller can read, refused by a policy that says why. The `error` is the reason |
| `409` | `ReadOnly` | A server its read-only policy says takes no commands right now. The `error` is the reason, and the same for every caller |
| `413` | `PayloadTooLarge` | A body past `MaxCommandBytes` |
| `415` | `UnsupportedMedia` | A body that is not `application/json` |
| `503` / `429` | `CommandLimit` | The server, or the caller, already has as many commands in flight as allowed. Both carry `Retry-After` |

Over a hub, `ScryHubProtocol` adds three operations. `Command` takes the request and returns receipts as strings. `Receipt` takes an id and returns the same. `Capabilities` takes nothing and returns the capabilities document. A refusal comes back as the `error` marker with its code.

A command's name, payload and result are part of the [schema stamp](#schema-stamp), so a client generated before a command changed is told it is stale.


## Batched queries

A request sent to the [`…/batch` endpoint](server.md#mapping-the-endpoint) contains several queries. It adds no query vocabulary: each entry is an ordinary, complete `QueryRequest`, unchanged, so a batch is only an envelope around requests the format already defines.

```json
{
  "version": 2,
  "queries": [
    { "version": 1, "root": "Employee", "pipeline": [ { "$type": "count" } ] },
    { "version": 1, "root": "Department", "pipeline": [ { "$type": "count" } ] }
  ]
}
```

The response has one result per entry, in the same order as the entries, and is likewise an envelope around ordinary `QueryResponse` values:

```json
{
  "version": 2,
  "stamp": "WsQ9hxzDNvqFuufg",
  "results": [
    { "response": { "version": 2, "kind": "Scalar", "payload": 4 } },
    { "error": "Unknown source 'Secret'.", "status": 400, "code": "Validation" }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `response` | The entry's result, when it succeeded: exactly what the entry would have returned if sent alone. |
| `error` | Why the entry was rejected or failed: the specific message for a validation failure, and the same fixed text as a `500` for anything else. |
| `status` | The status the entry would have returned on its own: `400` if rejected, `500` if it failed. Entries are returned inside a successful envelope, so they have no status of their own to inherit; this field supplies one. |
| `code` | As on a [single error](#error-responses): the category of this entry's response. There is no `requiresBody` here, because that flag refuses a query for arriving in a URL, and a batch entry always arrives in a body. |

**Entries are independent.** Each is validated, filtered by policies, and executed separately, so a rejected entry does not stop the others from being answered. The envelope fails only for a fault of its own: an unreadable body, an unsupported version, or more entries than [`MaxBatchSize`](server.md#options). A batch is not a transaction, and the entries run one after another. The schema stamp appears once, on the envelope, since one server answered all the entries.


## Binary transfer

A `byte[]` value is normally sent as a base64 string, which adds 33% to its size and an encode and a decode at each end. A member marked `[BinaryTransfer]` ([Annotations](annotations.md)) opts out of this: over HTTP, its values are taken out of the JSON payload entirely and sent as **raw multipart parts** alongside it. This is a transfer encoding, not a change of shape. The member's generated code, validation surface, introspection, and schema stamp are exactly what they would be without the attribute, and every non-HTTP transport (`ScryProcessor` hosted directly) still uses inline base64.

<!-- snippet: wireBinary -->
<a id='snippet-wireBinary'></a>
```cs
public static class ScryBinary
{
    /// <summary>The media type a binary-carrying response is served as.</summary>
    public const string ContentType = "multipart/mixed";

    /// <summary>The media type of each raw binary part.</summary>
    public const string PartContentType = "application/octet-stream";

    /// <summary>
    /// The property a diverted binary value is replaced with in JSON. The server refuses a projected
    /// member name that starts with <c>$</c>, so no row can collide with it.
    /// </summary>
    public const string PartProperty = "$bin";

    /// <summary>
    /// The prefix of the multipart boundary. The rest is random per
    /// response, so part content is never scanned for collisions.
    /// </summary>
    public const string BoundaryPrefix = "scry";
}
```
<sup><a href='/src/Scry.Wire/ScryBinary.cs#L17-L38' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireBinary' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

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

Binary parts have `Content-Type: application/octet-stream` and an advisory `Content-Length`, which a reader can use to preallocate but must not trust. Parts are identified by position, so there is no `Content-Disposition`. If a reader cannot resolve a placeholder (an index with no part, or a placeholder in a response that had no parts), the read must fail rather than guess.


## Attachment retrieval

A query never returns a `byte[]` marked `[Attachment]` ([Annotations](annotations.md#attachment)), either inline or as a part. The client fetches it afterwards, by row key, from a separate endpoint: `POST {pattern}/attachment`. `MapScry` maps it alongside the query, stream, and batch endpoints, so one authorization convention covers every endpoint `MapScry` maps.

This adds nothing to the query vocabulary. No operator, node, or function changed, and the wire version stayed the same: an attachment member is absent from every response, and a request that names one is rejected. The request below is a separate shape with its own version.

<!-- snippet: wireAttachmentRequest -->
<a id='snippet-wireAttachmentRequest'></a>
```cs
public sealed record AttachmentKey(string? Value, ClrTypeTag Tag)
{
    // The wire's constructor: only the members a request has to carry. The value may be absent, and
    // reaches the reader through its init accessor instead, since an optional parameter would have to
    // trail and the declared order is the one callers write.
    [JsonConstructor]
    public AttachmentKey(ClrTypeTag tag) :
        this(null, tag)
    {
    }
}
```
<sup><a href='/src/Scry.Wire/AttachmentKey.cs#L12-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireAttachmentRequest' title='Start of snippet'>anchor</a></sup>
<a id='snippet-wireAttachmentRequest-1'></a>
```cs
public sealed record AttachmentRequest(int Version, string Root, string Member, IReadOnlyList<AttachmentKey> Keys)
{
    /// <summary>The current attachment request version. Versioned apart from the query wire, which this does not touch.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Creates a request stamped with <see cref="CurrentVersion"/>.</summary>
    public static AttachmentRequest Create(string root, string member, IReadOnlyList<AttachmentKey> keys, string? stamp = null) =>
        new(CurrentVersion, root, member, keys)
        {
            Stamp = stamp
        };

    /// <summary>
    /// The schema stamp of the generated client model the handle came from, when known. Read for the
    /// same reason <see cref="QueryRequest.Stamp"/> is — to attribute a rejection to a stale client —
    /// and never as an authorization input.
    /// </summary>
    public string? Stamp { get; init; }
}
```
<sup><a href='/src/Scry.Wire/AttachmentRequest.cs#L8-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireAttachmentRequest-1' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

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
| `version` | Attachment request version, checked the same way as a query's. It is versioned separately because this shape is not part of the query wire. |
| `root` | The source name, resolved through the same allow-list as a query's root. |
| `member` | The attachment member. Honours [`[PreviousNames]`](annotations.md#renaming) exactly as a query member does. |
| `keys` | The row's primary key, ordered **by member name** (see below). |
| `stamp` | Optional. Read for the same reason as a query's stamp: to attribute a rejection to a stale client, never as an authorization input. |

Each key value mirrors a `const` node: the invariant-culture string, plus the CLR type the client had. The tag is only a hint. The server parses the value into the **key member's** own type, taken from the schema, and binds it as a parameter exactly as it does a query constant.

**Keys are ordered ordinally by member name**, on both sides. The values are positional and carry no names, so both ends must work out the same order independently. A composite key's declared order is not visible in the metadata a client is generated from, so it cannot be used. The server checks its derived key against the real EF key at startup (see [How the key is derived](attachments.md#how-the-key-is-derived)).

The response is not a `QueryResponse`:

| Status | Body |
| --- | --- |
| `200` | The raw bytes, with an advisory `Content-Length`. The media type is what the member declared, or `application/octet-stream` where it declared nothing — see [Content type](attachments.md#content-type). |
| `204` | Empty — the row was readable and the value is null. |
| `404` | Empty. The request was refused, the row is absent, or a row policy hides it; the three are deliberately indistinguishable. |
| `400` | A `ScryError`, as elsewhere: a malformed request, an unknown source or member, a wrong key count, or a value that does not parse. |
| `500` | A `ScryError` carrying the fixed `Attachment fetch failed.` |

Every one of these responses has the `Scry-Schema-Stamp` header, including the `404`: a client whose fetch stopped working is exactly the client that needs to know its model has drifted. A `200` also has `X-Content-Type-Options: nosniff`, because the declared type describes the column, but the bytes stored in it are whatever was written there.


## Versioning

<!-- snippet: wireVersion -->
<a id='snippet-wireVersion'></a>
```cs
/// <summary>Wire format version constants.</summary>
public static class WireFormat
{
    /// <summary>The current wire format version.</summary>
    public const int Version = 2;

    /// <summary>
    /// The HTTP response header carrying the server's schema stamp. A successful response also carries
    /// it in the body (<see cref="QueryResponse.Stamp"/>, the channel every non-HTTP transport uses);
    /// the header additionally covers error responses, where there is no body to read it from. Part of
    /// the wire contract.
    /// </summary>
    public const string SchemaStampHeader = "Scry-Schema-Stamp";

    /// <summary>
    /// The HTTP response header carrying the longest encoded query this server wants asked as a URL,
    /// as a decimal integer. Written on every response, so a client learns it from whatever it asked
    /// first and never has to be told out of band. Advisory: a request over the limit is still answered,
    /// because the ceiling being described belongs to the hops in between rather than to this server.
    /// Zero says this deployment maps no GET route at all. Part of the wire contract.
    /// </summary>
    public const string UrlLimitHeader = "Scry-Url-Limit";
```
<sup><a href='/src/Scry.Wire/WireFormat.cs#L3-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireVersion' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`QueryResponse.Create` stamps the current version. `QueryRequest.Create` stamps the lowest version that can carry the request's pipeline, so a query that uses nothing newer keeps working against an older server. The server rejects a request whose `version` is **greater** than its own, so a newer client talking to an older server fails closed instead of being partly understood. Older requests are still accepted.

The `ScryJson` options, the `$type` discriminator strings, and the enum member names are all part of the contract. Changing any of them is a wire break.

**Adding** to the vocabulary (a new operator, node type, or function) does not bump the version. A request that uses only the older vocabulary stays byte-identical, so it keeps working against an older server; bumping the version would break those requests for no reason. A request that does use a new operator reaches an older server as an unknown `$type`, and deserialization fails closed instead of partly understanding it. That is the same guarantee the version check gives, reached from the other direction. Removing or renaming any of them is still a break, and would bump the version. A new member on an existing operator or node is different. This server refuses a member it does not name, but an older server could skip the member and answer a different query, so a request that uses one is stamped with the version that introduced it. That is what version 2 is: a side pipeline on a join or set operation, and an aggregate's filter or `Distinct`.


## Schema stamp

`version` covers the *format*. The **schema stamp** covers the *model* — the allow-listed surface a client was generated against.

The stamp is a SHA-256 hash of a canonical description of the queryable surface, truncated to 96 bits and base64url-encoded into a 16-character string. The description lists sources with their kinds, query-model types with their members and type displays, re-emitted enums with their values, commands with their payloads, keys and results, and capabilities with their targets, with each list sorted ordinally. The generator computes the stamp from the model DLL's metadata and bakes it into the generated `ScryQuery` as `SchemaStamp`. The server computes it from the real model by reflection. Both sides compile the same source code, so equal surfaces produce equal stamps.

Truncation is safe because the stamp is a **fingerprint, not a security boundary**. Nothing trusts it: every request is validated again against the real schema, whatever stamp it carries, so a forged stamp gains an attacker nothing except suppressing their own reload prompt. Stamps are also only ever compared in pairs, one client's against one server's, so the birthday bound does not apply. The chance that two genuinely different surfaces collide is 2⁻⁹⁶, and the cost if they did would be a missed reload prompt.

The stamp is carried in three places:

| Direction | Carrier |
| --- | --- |
| Client → server | `stamp` on the request. The generated `ScryQuery` assigns it to the `ScryClient`, which attaches it to every request. |
| Server → client | The `Scry-Schema-Stamp` response header, set on **every** response including rejections. `ScryClient` records it as `ServerSchemaStamp`, and `SchemaStale` is true once it differs from the client's own. |
| Server → tooling | `schemaStamp` on [introspection](explorer.md). |

The response header lets a client detect drift *early*. A long-lived client, such as a cached WASM app or an installed desktop app that has not been updated in months, sees the mismatch while its queries are still succeeding. It can then prompt a reload before a breaking change reaches it, instead of discovering the problem through a failed query. See [Detecting a stale client](schema-versioning.md#detecting-a-stale-client) for the client-side API.

A mismatch alone is **not** a reason to reject a request. An additive model change leaves older clients working, and the client supplies the stamp on a request, so the stamp is never a security input. The server uses it only to explain a rejection: when validation fails *and* the request's stamp differs from the server's, the 400 adds that the client was generated against a different model surface and should be regenerated. Without that, the client would get a bare "not allow-listed", which looks exactly like the response to a hostile request.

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

translates to:

<!-- snippet: ClientRoundTripTests.ToScryRequestTranslatesWithoutExecuting.verified.txt -->
<a id='snippet-ClientRoundTripTests.ToScryRequestTranslatesWithoutExecuting.verified.txt'></a>
```txt
{
  Version: 1,
  Root: Employee,
  Pipeline: [
    {
      Predicate: {
        Op: AndAlso,
        Left: {
          Op: AndAlso,
          Left: {
            Path: [
              Active
            ]
          },
          Right: {
            Left: {
              Path: [
                Status
              ]
            },
            Right: {
              Value: FullTime,
              Tag: Enum
            }
          }
        },
        Right: {
          Function: StringStartsWith,
          Target: {
            Path: [
              Name
            ]
          },
          Arguments: [
            {
              Value: A,
              Tag: String
            }
          ]
        }
      }
    },
    {
      Key: {
        Path: [
          Name
        ]
      },
      Descending: false
    },
    {
      Count: 5
    },
    {
      Projection: {
        Members: [
          {
            Name: Name,
            Value: {
              Node: {
                Path: [
                  Name
                ]
              }
            }
          },
          {
            Name: Status,
            Value: {
              Node: {
                Path: [
                  Status
                ]
              }
            }
          },
          {
            Name: ManagerName,
            Value: {
              Node: {
                Path: [
                  Manager,
                  Name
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
<sup><a href='/src/Scry.Tests/ClientRoundTripTests.ToScryRequestTranslatesWithoutExecuting.verified.txt#L1-L92' title='Snippet source file'>snippet source</a> | <a href='#snippet-ClientRoundTripTests.ToScryRequestTranslatesWithoutExecuting.verified.txt' title='Start of snippet'>anchor</a></sup>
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
      Scry-Url-Limit: 4096
    },
    ResponseContent: {"version":2,"kind":"List","payload":[{"name":"Aaron","status":"FullTime","manager":"Alice","department":"Engineering"},{"name":"Alice","status":"FullTime","manager":null,"department":"Engineering"},{"name":"Carol","status":"Contractor","manager":null,"department":"Sales"}],"stamp":"{scrubbed stamp}"}
  }
]
```
<sup><a href='/samples/Sample.Tests/WireFormatTests.EmployeeQueryWireFormat.verified.txt#L1-L18' title='Snippet source file'>snippet source</a> | <a href='#snippet-WireFormatTests.EmployeeQueryWireFormat.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->
