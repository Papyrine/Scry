# Security model

Scry lets a client compose queries. The design assumption is that **the client is hostile**: the generated code, the LINQ, and the serialized request are all attacker-controlled. Every guarantee is enforced on the server, at runtime, against the real model assembly.


## Threat model

Assumed:

- An attacker can craft arbitrary JSON and send it to the query endpoint, either in a `POST` body or [encoded into a `GET` URL](wire-format.md#the-url-form). Both forms reach the same handler and are validated the same way, and neither is trusted more than the other. A URL that does not decode into a request the server can parse is rejected before anything is bound.
- An attacker can read the generated client code, and can see any schema the [explorer](explorer.md) exposes.
- An attacker will try to name types and properties that were never generated for them.

Sensitivity is separate from access. [`[Sensitive]`](annotations.md#sensitive) does not decide *whether* a member may be read; the allow-list and [row policies](policies.md) decide that. It decides how the value may be sent and whether the response may be kept. A caller allowed to read a member can read it whether or not the member is marked. The marking changes two things: the value never reaches an access log, and the response is never stored.

Not assumed:

- That the client-side type system constrains anything. It is a developer-experience feature, not a control.


## Layers

A request meets the layers below in this order. The allow-list is built once, at startup, and the validator checks every request against it:

```mermaid
flowchart TD
    R["A request as JSON,<br/>in a body or a URL"] --> J{"Reads as the closed AST?<br/>layer 2"}
    J -- No --> W["400 WireFormat"]
    J -- Yes --> V{"Passes the allow-list<br/>and the limits?<br/>layers 1, 3 and 6"}
    V -- No --> F["400 Validation"]
    V -- Yes --> P["Applies the row policies<br/>before any client operator<br/>layer 5"]
    P --> B["Rebinds the client's operators<br/>onto the schema's types,<br/>with constants as parameters<br/>layer 4"]
    B -- "A constant that does not parse" --> F
    B -- "A denied row, where the policy says Error" --> D["403 Forbidden"]
    B --> X{Runs the query}
    X -- "A provider error" --> E["500 with the fixed message<br/>layer 7"]
    X -- Rows --> OK["200 with the projected rows"]
```


### 1. Default-deny allow-list

A type is invisible unless it carries `[Queryable]`, `[QueryableView]`, `[QueryablePoco]`, or `[QueryableComplex]`. A property is invisible if it carries `[QueryIgnore]`, has no public instance getter, or is not a scalar, a navigation to another opted-in type, or an opted-in collection.

Adding an entity to the `DbContext` does not expose it. Adding a property to an exposed entity does expose it. This is the one case where the default is open, which is why the exposed surface should be reviewed whenever the model changes.

**Collection navigations are the exception**: they stay invisible, even on an exposed type, until the *member itself* carries `[QueryableCollection]`. Adding one to a model therefore never widens the surface by accident. An exposed collection is **aggregable, and projectable one level deep**. A client can apply `Any`, `All`, `Count`, `Sum`, `Average`, `Min`, or `Max` to it, which runs as a correlated subquery and returns a scalar. Or it can return the collection's elements as a list in a top-level projection member, where each element is one value or one flat object of the values the element's allow-list exposes. A list cannot contain a list, a subquery or a membership test, so each projected collection costs one correlated subquery and the cost never compounds. The page size does not limit how large such a row can be. Only [`MaxResponseBytes`](server.md#response-size) does, and it is unset by default. A host accepts that trade-off when it opts the collection in. Inside the subquery, the element type's own allow-list applies, a `[QueryIgnore]`d member stays hidden, and a subquery cannot appear inside another subquery or inside a membership test against another source.

A collection whose element type carries a [row policy](policies.md) is **read through that policy**, in the same way that a reference navigation into a policied type is [rewritten](policies.md#reached-through-a-navigation) to read through it. The policy's own queryable filters the correlated subquery, so an aggregate never counts a row the policy hides, and a projected collection never returns one. A hidden row reached through a navigation reads as null. If the policy sets `CollectionNavigation = DeniedCollectionMode.Refuse`, exposing such a collection fails at startup instead. A `[QueryableComplex]` type that carries a policy is refused at startup too: it has no source of its own for a policy to filter, so the policy could never run.

A collection of **values** (an EF primitive collection, typically a JSON column) uses the same opt-in and supports the same aggregates. It differs in two ways, both because an element is a value rather than a row. Its element is read with the wire's `element` node, which the validator accepts **only** where the row being read is a scalar, so the node can never be used to name a whole entity. And it cannot be flattened, because the rows a flatten would produce have no members for the later operators to name.

**An opt-in is not inherited either.** An opt-in attribute applies only to the type it is written on, so a subclass of an exposed type stays invisible until it opts in itself. Adding a subclass to a model exposes neither its rows nor the members it declares, and no query can narrow to it. [`OfType`](querying.md#narrowing-to-a-derived-type) names the target type as a wire string. The server resolves that string through the allow-list and then checks that the type actually derives from the type being queried, so `OfType` can only narrow. It can never widen back to a base or cross to an unrelated source. A [row policy](policies.md) is the deliberate exception: it *is* inherited, so a subclass cannot drop the policy its base carries, and where both carry one, both apply. That inheritance runs [downwards only](policies.md#inheritance-runs-downwards-only). A policy on a derived type does not filter the base source, which returns and counts those rows as instances of the base (exposing the base's members, never the derived type's). To restrict a hierarchy however it is reached, attach the policy to the base.

**Complex types and JSON columns** follow the same default-deny rule. A complex or value type, including one mapped to a JSON column, stays invisible until it carries `[QueryableComplex]`, and even then only its allow-listed scalar leaves can be reached (`[QueryIgnore]` still hides members). A JSON *array* (a collection of such a type, or a collection of values) also needs `[QueryableCollection]` on the member itself, and is aggregable like any other collection. Exposing a complex type does not expose anything else: a nested type it references can be reached only if it is opted in too. So a JSON column cannot smuggle in an entity or an unlisted field, and a `[QueryIgnore]`d member stays unreadable inside an array even though EF still writes it there. Each step into a complex member counts against `MaxNavigationDepth`, as a navigation does, which limits how deep a client can go into nested JSON. How EF stores the type (as JSON or as columns) never changes what can be reached, because the allow-list is built from the CLR types and their annotations, not from the storage mapping.


### 2. A closed AST

The wire format has no node for an arbitrary method call, no node for raw SQL, and no node for a type name. The full vocabulary is:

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

Unknown discriminators fail deserialization rather than being ignored, so a request that names anything outside these sets is rejected at the JSON layer.


### 3. Server-side revalidation

The server rebuilds the allow-list at startup from the real model assembly, independently of whatever the client was generated against. `QueryValidator` then walks every incoming AST and rejects:

- An unknown root source.
- A property that is not allow-listed on the type reached so far.
- Traversal through a non-navigation member (`Name.Length`).
- A wire version newer than the server understands.
- An ill-formed pipeline, such as `ThenBy` without `OrderBy`, an operator after a terminal, more than one `GroupBy` or `Select`, a `Where` after `Select`, an `OrderBy`, `Skip` or `Take` after `GroupBy`, `GroupBy` without a following `Select`, or a terminal predicate after a `Select`. A `Where` after `GroupBy` is allowed: it filters the groups, and reads only the key and aggregates. [Ordering rules](querying.md#ordering-rules) shows every legal ordering.
- An aggregate outside a grouped `Select`, or a grouped projection referencing a non-key member.
- An empty projection, or a projection leaf that is not a scalar.
- Any resource limit overrun.

Validation runs to completion **before** any expression is rebound or executed. A rejected query never reaches EF Core.

The optional [schema stamp](wire-format.md#schema-stamp) on a request is **not** a security input. It is attacker-controlled like the rest of the wire. The server never consults it when deciding whether a query is allowed, and it cannot widen the allow-list or unlock a source. It is read only *after* a query has been rejected, to add a "the client looks stale" note to the error message. Forging or omitting it changes nothing about what a client may query.

<!-- snippet: rejectIgnoredProperty -->
<a id='snippet-rejectIgnoredProperty'></a>
```cs
[Test]
public Task RejectsIgnoredProperty() =>
    AssertRejected(QueryRequest.Create(
        "Employee",
        [
            new WhereOp(new BinaryNode(
                BinaryOp.GreaterThan,
                new MemberNode(["Salary"]),
                new ConstNode("100", ClrTypeTag.Decimal)))
        ]));
```
<sup><a href='/src/Scry.Tests/SecurityTests.cs#L3-L14' title='Snippet source file'>snippet source</a> | <a href='#snippet-rejectIgnoredProperty' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### 4. Typed rebinding

CLR types come only from the schema, never from the wire. Member access is built by looking the name up in the allow-list and using the `PropertyInfo` found there, so there is no path from a wire string to a reflected member that was not already allow-listed.

**Collations are the exception that proves the rule.** A collation cannot be a query parameter, because the provider writes it into the SQL text, so a request never carries one. A client only requests a [case sensitivity](querying.md#operators-1). Which collation implements it is server configuration, and a server that has configured none rejects the request. This keeps the invariant below intact: no attacker-supplied string reaches SQL except as a parameter.

Constants are the only attacker-supplied values that reach the query. Each is sent as a string plus a type tag, and is parsed into the **member's** type where it is compared, not into whatever type the tag claims.

The parsed value is then emitted the same way a captured variable reaches a query: as a member read from a holder object. EF Core's funcletizer turns that shape into a **query parameter**, so the value is bound and never written into the statement text.

This shape is deliberate and should be kept. A bare `Expression.Constant` is *not* parameterized: EF inlines it into the SQL, escaped by the provider's type mapping. Escaping protects against injection, but the statement text then differs for each value, so every distinct value a client sends compiles and caches its own plan. That gives a hostile client a cheap way to flood the plan cache. Binding gives one plan for all values. Null is the exception and stays a literal: there is only one null, so binding gains nothing, and a literal null keeps EF's `IS NULL` rewriting straightforward.


### 5. Row policies

An `IReturnablePolicy<T>` is applied to the source before any client operator, so client filters can<!-- include: policy-ordering. path: /docs/includes/policy-ordering.include.md -->
only narrow an already-authorized set.<!-- endInclude -->

A [join](querying.md#joins) and a [membership test against another source](querying.md#membership-of-another-source) both resolve their second source the same way: that source's policy is applied **before** the two sides are combined. So a join can only narrow, and can never be used to see rows through a source whose policy hides them.

A [reference navigation](policies.md#reached-through-a-navigation) into a policied type is a third route to the same rows, and it is closed the same way. The traversal is rebound to read through the target's policy, so a hidden row reads as null wherever the path appears: in a projection leaf, an ordering, a key, and above all a predicate. A predicate runs in SQL, and would otherwise reveal facts about rows a direct query could never return. Every rooted member path is rebound in one place, so this holds for all of them, not operator by operator. At startup the server translates each such traversal once, and refuses to start if a policy does not compose there.

A [collection navigation](annotations.md#collections) of a policied type is the fourth route, and it is closed the same way. An aggregate over the owner's collection has no source of its own for a policy to filter, so the collection is rewritten into the same policy-filtered subquery that a reference navigation uses (`DeniedCollectionMode.Hide`, the default). An aggregate over it then counts exactly what a direct query of the element source would have reached, a flatten reaches exactly those rows, and a projected collection returns exactly those rows. If the policy is set to `DeniedCollectionMode.Refuse`, exposing the collection fails at startup instead.

A flatten replaces the rows with the collection's elements. It also replaces the query's policy chain with the element's own: the element's whole chain if the element is policied and read through it, and no chain otherwise. So a narrowing after a flatten applies the derived type's policies exactly as a query rooted at the derived source would, instead of skipping as many of them as the root happened to carry.

See [Row policies](policies.md).

#### Reporting a denial discloses that there was one

By default a denied row is hidden, at every one of those positions, and hiding is the only response that discloses nothing. A policy can instead be configured to [fail the request](policies.md#what-a-denied-row-produces), separately for each position. The failure is a 403 with a fixed message that names no source, member, row, or policy.

That is a **deliberate existence oracle**. A caller that receives the 403 learns that rows it may not see matched its query, which is exactly what hiding is meant to withhold. By varying the query, the caller can narrow down what those rows are. Enable it only where telling a caller that it lacks permission is not sensitive in itself, such as an internal tool or an auditable tenant, and never on a source where the existence of a row is the secret. A row that another policy already hid is never reported, so raising one policy's mode cannot expose what a different policy is hiding. The outcome is audited as `Denied`, so these disclosures can be counted.

#### Cached decisions are server-held state

A [cached row policy](policies.md#when-the-decision-is-too-expensive-for-sql) makes its decision outside the query and caches it, keyed by policy, scope, and row key. Three things follow. First, the scope key must come from the authenticated principal through `context.Services`, never from a request header. It selects which set of cached decisions applies, so a caller that could choose it would be choosing its own permissions. Second, a row that is new or has changed is decided when it is first read, so no row is ever served on the basis of a decision that was never made. Third, a permission change reaches queries only when the host reports it, so the decisions can be stale by design. The delay is bounded by how promptly the host calls `InvalidateRows`/`InvalidateScope`, which makes those calls part of the authorization path rather than a cache optimization.

Decisions are made over the raw source, not through the source's other policies, so one caller's view is never baked into a decision that other callers read. The other policies still apply to the query itself.

An [`IAttachmentPolicy<T>`](attachments.md#security) applies the same idea to a value that no query returns. The server refuses to start if a source exposes an `[Attachment]` without one. The fetch endpoint is reached by row key rather than through a composed query, so the allow-list, which guards everything else, does not cover it. The row is still resolved through its source's row policies, so both kinds of policy apply, and a refusal looks exactly like a row that never existed.

#### Masked members

`[QueryIgnore]` decides a column for everyone. A [masked member](masking.md) is decided per caller and per row, by an `IMaskPolicy<T>` whose condition is read in the database. Where it does not hold, the member reads as null: a navigation as no row, a collection as no elements. The rewrite is made where every rooted member path is rebound, so it holds in a predicate, an ordering, a group or join key, a membership test and an aggregate, as well as in a projection leaf. A filter cannot be run once per guess to read a masked value a bit at a time, because the filter reads the masked value too. A condition the database cannot call true hides the member, so the mask fails closed, and a context that cannot ask the policy shows it nowhere. Only the model can mark a member as masked. A host can change the policy of a marked member, but it cannot mask an unmarked one, because the client is generated to expect a null only where the model marks the member. A key, an attachment and a complex member cannot be masked, and a marked member with no policy refuses to start.

#### Query filters

An EF query filter is applied to every query EF composes, so it holds wherever a query reads its type: a navigation, a collection, a join's other side. A client can ask to [read past the filters](query-filters.md) with the `ignoreQueryFilters` operator, and the server lifts nothing until its host calls `AllowIgnoringQueryFilters`, refusing the operator otherwise. The host names which filters may be lifted, or lifts every one by naming none. A name that no filter in the model declares stops the server from starting, because EF would accept that name and lift nothing. An `IQueryFilterPolicy` decides which callers may lift them, asked on every query that does. A caller it refuses has the query refused as a 403 rather than answered without the hidden rows. Lifting reaches only the model's filters: row policies, masks and command policies apply as before, so a filter is for rows an admin may ask to see, and a policy is for rows no client may. A command marked `IgnoreQueryFilters` finds its row past the same filters, through the target's row policies and its own policy.


### 6. Resource limits

<!-- snippet: scryOptionsLimits -->
<a id='snippet-scryOptionsLimits'></a>
```cs
/// <summary>Maximum number of rows a single query may request via <c>Take</c>. Default 1000.</summary>
public int MaxPageSize { get; set; } = 1000;

/// <summary>
/// Page size applied to a paged query (<c>ToPageAsync</c>) that does not request one. Bounds an
/// otherwise-unbounded page; the effective size is always capped by <see cref="MaxPageSize"/>. Default 100.
/// </summary>
public int DefaultPageSize { get; set; } = 100;

/// <summary>Maximum navigation-path length allowed in a member expression. Default 4.</summary>
public int MaxNavigationDepth { get; set; } = 4;

/// <summary>
/// Maximum number of operators in a query pipeline. The pipeline a join's inner side or a set
/// operand carries is bounded by the same number. Default 32.
/// </summary>
public int MaxPipelineLength { get; set; } = 32;

/// <summary>Maximum expression nesting depth in a predicate. Default 32.</summary>
public int MaxExpressionDepth { get; set; } = 32;

/// <summary>
/// Maximum number of expression nodes one request may carry, counted across every predicate,
/// key, selector, and projection in it — the pipeline's own, a join's or set operand's, and
/// what a subquery or aggregate reads. Default 4096.
/// </summary>
/// <remarks>
/// Depth bounds how deeply an expression nests and width how many members a projection names;
/// neither bounds a flat chain of thousands of comparisons in one predicate, which is one
/// statement the provider has to compile. The count is shape exactly as the pipeline length is.
/// </remarks>
public int MaxExpressionNodes { get; set; } = 4096;

/// <summary>
/// Maximum number of correlated subqueries one request may carry: every question about a
/// collection and every membership test against another source, wherever it appears. Default 64.
/// </summary>
/// <remarks>
/// Each is a query the database runs per row. Nesting one inside another is refused outright;
/// this bounds how many may sit side by side.
/// </remarks>
public int MaxCorrelatedSubqueries { get; set; } = 64;

/// <summary>
/// Maximum number of members a projection may name, nested members included, and the same for
/// the members a join projects. Default 256.
/// </summary>
/// <remarks>
/// Every member is an expression the provider compiles and a column the query returns, so the
/// width of a projection is work a request asks for, exactly as the length of its pipeline is. A
/// query writing no <c>Select</c> is unaffected: its projection is the model's own members.
/// </remarks>
public int MaxProjectionMembers { get; set; } = 256;

/// <summary>
/// Maximum number of values a client may supply to a set-membership test (<c>Contains</c>, which
/// becomes a SQL <c>IN</c>). Default 1000.
/// </summary>
public int MaxInValues { get; set; } = 1000;

/// <summary>
/// Maximum number of queries one batch request may carry. Default 20.
/// </summary>
/// <remarks>
/// A batch is a single request that costs more than one query, so this is the bound that keeps it
/// from being an amplifier: every other limit here is per query and would otherwise apply to an
/// arbitrary number of them. A batch over the limit is rejected whole, before any entry runs. The
/// other such request is a live query, which has bounds of its own —
/// <see cref="MaxSubscriptions"/> and the options beside it.
/// </remarks>
public int MaxBatchSize { get; set; } = 20;

/// <summary>
/// Maximum number of rows a streamed query may return, or null — the default — for no limit.
/// </summary>
/// <remarks>
/// Null matches <c>ToListAsync</c>, which has never been bounded either: <see cref="MaxPageSize"/>
/// caps <c>Take</c> and a page, not an unbounded enumeration. Nor is streaming the safer of the two
/// server-side any longer — a list that outgrows <see cref="ResponseSpillThreshold"/> is written out
/// as it is read, so neither holds its rows. What both hold is a connection and a response open for
/// as long as the client reads, which is the reason to offer a bound at all. A stream that
/// reaches the limit ends with an error marker rather than a short result, so a client cannot
/// mistake truncation for the end of the data.
/// </remarks>
public int? MaxStreamRows { get; set; }

/// <summary>
/// The longest encoded query this deployment wants asked as a URL. Default 4096; zero maps no GET
/// route at all, so every query travels as a body.
/// </summary>
/// <remarks>
/// <para>
/// Unlike the limits above this one rejects nothing — it is advertised rather than enforced,
/// because the ceiling it describes is not this server's. What actually truncates or refuses a long
/// URL is whichever hop is strictest: 8 KB on a whole request line is the common default for a
/// server or a proxy, and the number here is the budget a client is asked to stay inside of so it
/// never finds out where the real edge is. A request that arrives is answered whatever its length.
/// </para>
/// <para>
/// It is a deployment setting rather than something the model declares, since the ingress in front
/// of a server is a property of where it runs — one model can be hosted behind two of them.
/// Clients learn it from <see cref="WireFormat.UrlLimitHeader"/>, carried on every response.
/// </para>
/// <para>
/// Zero is the exception, and is enforced: it says a query may never appear in a URL here, which is
/// a statement about this deployment rather than a guess about a length. <c>MapScry</c> honours it
/// by not mapping the GET route, so routing answers such a request with a 405 naming POST and Scry
/// never sees it. Setting it means giving up conditional requests — see /docs/caching.md.
/// </para>
/// </remarks>
public int QueryUrlLimit { get; set; } = QueryUrl.MaxLength;

/// <summary>
/// Reports a query that used at least this fraction of a limit — <c>0.8</c> for eight tenths —
/// to every registered <see cref="IScryAuditor"/>, as
/// <see cref="ScryAuditEntry.ApproachedLimits"/>. Rejects nothing. Null, the default, reports
/// nothing.
/// </summary>
/// <remarks>
/// <para>
/// A limit can only be tightened once it is known how close real traffic runs to it, and a limit
/// that does nothing but reject never says: the queries that stayed inside it are exactly the
/// ones it leaves no trace of. Set this, watch for a while, then tighten on what came back.
/// </para>
/// <para>
/// It covers <see cref="MaxPipelineLength" />, <see cref="MaxExpressionNodes" />,
/// <see cref="MaxCorrelatedSubqueries" />, <see cref="MaxPageSize" />,
/// <see cref="MaxNavigationDepth" />, <see cref="MaxProjectionMembers" /> and
/// <see cref="MaxInValues" />. Two are left out. <see cref="MaxBatchSize" />, because a batch that
/// stays inside it is audited per entry rather than as a batch, so there is no entry of its own to
/// report it on. And <see cref="MaxExpressionDepth" />, because what the validator compares is how
/// many times it recursed rather than how deeply the request nests — a number this could only
/// mirror by repeating the shape of that walk, and would then misreport the day the two drifted.
/// </para>
/// <para>
/// It costs one extra walk of the request, paid only where it is set, only once an auditor is
/// registered to read the result, and only for a query that was not rejected — a refused request
/// is never measured, so this cannot be used to make refusing cost more than it does.
/// </para>
/// </remarks>
public double? LimitWatchFraction { get; set; }
```
<sup><a href='/src/Scry.Server/ScryOptions.cs#L9-L151' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsLimits' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

These limit the work a single request can ask for: how many rows, how deep a join chain, how long a pipeline, how deeply an expression nests, and how wide a projection is. A join's inner side and a set operand each carry a pipeline of their own, held to the same length.

All but one of these are **per query**, which is why `MaxBatchSize` matters: a [batch](batching.md) is the only request that carries more than one query, so without that limit every other limit would apply to any number of queries at once. Apart from that, each entry is validated, policy-filtered, and audited exactly as if it were sent alone. Batching is a transport concern and affects nothing else on this page.

Three limits come from the host rather than from Scry, and a deployment should know that it relies on them. The **size of a request body** is limited by Kestrel's `MaxRequestBodySize`, 30 MB by default, and the endpoints do not tighten it themselves. Put a `RequestSizeLimit` on the builder that `MapScry` returns, and every endpoint it mapped is held to it: the host answers an oversized request with a `413` before a handler reads a byte. A query is small (a few kilobytes is a long one), so a limit far below the default costs nothing. It also limits how much a body can carry before `MaxInValues` rejects it, which matters because an `In` list is deserialized whole before it is counted. **JSON nesting** is limited by the reader to 64 levels, its default, before `MaxExpressionDepth` could be reached; a deeper document is a malformed body and gets a `400`. And the **URL** is limited by `QueryUrlLimit` above, which the client also respects. `HostLimitTests` and `HttpRoundTripTests.ADeeplyNestedBodyIsRejected` test the first two.

[`ResponseSpillThreshold`](server.md#response-size) is deliberately not one of these limits. It decides when a response stops being held in memory, not how large a response can be. Crossing it rejects nothing, and a request that would produce a gigabyte still produces a gigabyte; the threshold only changes where those bytes are kept while they are produced. [`MaxResponseBytes`](server.md#response-size) limits how large a response can be. It is unset by default, and it is the only limit that sees the size of a value rather than the number of rows and members a query asked for.

Tightening one of these limits is guesswork until it is known how close accepted traffic comes to it, because a limit that only rejects leaves no trace of the queries that stayed inside it. [`LimitWatchFraction`](observability.md#watching-the-limits) answers that question. It reports to the audit trail any query that came within a given fraction of a limit, rejects nothing, and covers seven of the nine limits ([which seven](observability.md#watching-the-limits)).


### 7. Contained errors

Validation and wire failures return `400` with a specific message. The message names the rejected property or rule, which discloses nothing beyond what the allow-list already implies. A type is named the way the wire names it: a source by its wire name, which is the whole point of `[Queryable(Name = ...)]`, and a complex type by the generated model's name, which introspection already publishes. A message never uses a CLR name that the allow-list chose to hide. A constant that fails to parse into its member's type is also a validation failure. Parsing happens while the expression is rebound, after validation has passed, but the request is still rejected with a message naming the value instead of being reported as a server fault. Everything else returns `500`.

The `500` message is fixed — `Query execution failed.` — and stack traces, SQL, and EF Core<!-- include: error-500-body. path: /docs/includes/error-500-body.include.md -->
messages are never returned to the client. The only variable part is the `code`.<!-- endInclude -->

A `500` is not always the server's fault, and a client can cause one at will: a division by a constant it chose, a conversion of text that is not a number, or a read past the end of a byte array. Each is a provider error during execution, which comes after validation; validation checks shape, not arithmetic. The client gets the fixed message, and the outcome is recorded as `Failed`, with the provider's text as its `Error`. The failure is contained, but this is worth knowing where the [failure metric](observability.md) feeds an alert: a caller can push that metric up at will, as it can the rejection count.


## End to end

The generated client model has no `Salary` member, so a hostile client must forge the request by hand. The server rejects it:

<!-- snippet: rawRequestRejected -->
<a id='snippet-rawRequestRejected'></a>
```cs
[Test]
public async Task DisallowedPropertyRejectedWith400()
{
    const string json = """
        {
          "version": 1,
          "root": "Employee",
          "pipeline": [
            {
              "$type": "where",
              "predicate": {
                "$type": "binary",
                "op": "GreaterThan",
                "left": { "$type": "member", "path": "Salary" },
                "right": { "$type": "const", "value": "100", "tag": "Decimal" }
              }
            }
          ]
        }
        """;

    using var content = new StringContent(json, Encoding.UTF8, "application/json");
    using var response = await http.PostAsync("/api/query", content);

    await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
}
```
<sup><a href='/IntegrationTests/HttpRoundTripTests.cs#L397-L424' title='Snippet source file'>snippet source</a> | <a href='#snippet-rawRequestRejected' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Live queries

A [live query](live-queries.md) is the same request, answered more than once. None of the protections above is relaxed for it, because none of them is skipped: each answer comes from running the query again through validation, the allow-list and the row policies, and the auditors record each one. An answer is never a cached result, and a run is never shared between two subscriptions. Sharing a run across callers would be exactly the leak that row policies exist to prevent.

What is new is that the server decides when to answer, so it has to be shown that this decision discloses nothing:

- **An answer is compared before it is sent.** A write the caller may not see does not change the rows the caller is allowed to see, so nothing is sent. The timing of an answer therefore reveals no more than sending the query again would have.
- **Heartbeats are sent on a fixed schedule**, from a separate task. A run that found nothing to send cannot delay one, so a late heartbeat does not signal that something the caller cannot see was written.
- **Change signals name entities, never rows.** Anyone who can write to a [backplane](live-queries.md#more-than-one-server) can make live queries run again. That costs only what the throttle allows, and does nothing else.
- **A failure after the first answer carries the message an ordinary error response would**: the full message if the client caused it, and otherwise the fixed `"Query execution failed."`.

A live query relies on three things for longer than a one-off query does, and each is bounded:

- **The authorization decision.** ASP.NET Core authorizes a request once, and a live query is one request. The server ends every stream when `SubscriptionLifetime` is reached, or when the authentication ticket that opened it expires if that is sooner. The client then reconnects with a new request, which is authorized like any other.
- **Scoped services.** A row policy resolved from the request's services lives as long as the subscription, and so does anything it has cached. A policy that loads a caller's grants once per scope sees a revoked grant at the next connection rather than the next run, unless the host signals the change: invalidating a [cached policy](policies.md) runs the live queries that read that entity again.
- **A policy input the query does not read.** A live query runs again when something it read is written. A policy that decides by a claim, the clock, or a list it loaded in C# reads nothing the server can watch, so a change to those reaches a live query only at its next poll: within `SubscriptionPollInterval`, thirty seconds by default, or never if that is set to null.

The limits are listed in [What it costs, and what bounds it](live-queries.md#what-it-costs-and-what-bounds-it). The processor enforces them, not the endpoint, so a [hub](live-queries.md#over-signalr-instead-of-http) or any other transport gets them too. Requests are sent over a hub as strings and read by `ScryJson`, for the reason given in [Hosting without the HTTP endpoint](server.md#hosting-without-the-http-endpoint): the wire format's strictness comes from its serializer options, and a hub's own serializer has none of it.


## Commands

A [command](commands.md) is a write. It is held to the same rules as a query, plus the ones a write needs:

- **Bound into the server's class.** The payload arrives as JSON and is bound into the server's own command class, through only the properties the server allows. Unknown members are rejected, `[CommandIgnore]` properties are never read, enums are bound by name only, nesting depth is bounded, nulls are rejected where the server's class disallows them, and DataAnnotations are checked. The command's name is looked up among the server's commands, and nothing the client claims about its own class is trusted.
- **One response for any target the caller may not act on.** A targeted command's row is checked with one query that combines the source's row policies with the command's own. A row that does not exist, a row the source hides, and a row the command's policy refuses all get the same `404` with the same body, so a caller probing keys learns nothing about rows it may not see.
- **A reason says nothing a query would not.** A policy that says why (`ICommandReasons`) answers a refused row it lets the caller read with `409` and its reason, which the row's `WhyNot*` member already shows. Rows the source hides still get the `404`. Every reason a row expression can give is made of string literals and values captured before the expression was written. The one exception is a string member of the row itself, as a piece of a joined reason. Such a member is read as a query of it would be: allow-listed, under its mask, and recorded by the disclosure audit. It is never read through a navigation, and never as a reason of its own, so a mask cannot decide whether a row is refused. This is checked whenever the policy is asked, so no reason can carry text from a row the caller may not read.
- **The payload is decided where the caller connected, after the target.** An `ICommandPayloadPolicy` is asked at the server the caller reached, where the caller's identity is, and only after the target has been found and allowed. So it never sees a row the caller may not act on, and a command carried over a bus has already been decided when its handler receives it. Its refusal is a `403`, and nothing is accepted until it has answered.
- **A refusal is decided before anything runs.** Every reason a command can be refused (malformed, unknown, denied, a missing target, one too many) is decided before the command is dispatched and before the response is committed. So each refusal is an ordinary status code, and nothing has run.
- **An outcome is returned again only to its caller.** A command that is in flight, or that finished within `CommandRetention`, can be requested again by its id. The answer goes only to the caller that sent the command, as identified by `ScryOptions.Caller`. Any other caller, and any id this node does not hold, gets the same not-found response.
- **Capabilities are advisory.** The facade's `Can*` and each row's `Can*` member decide what a screen enables. The server decides again on every command, whatever the screen showed. A [capability](capabilities.md) that is not a command enforces nothing at all: whatever it allows is checked where it happens. Its reasons are held to a command's rules, and its row members are computed after the target's row policies.
- **Off by default.** With `MaxPendingCommands` at zero, no command route is mapped and every command's `Can*` member reads `false`. A capability that is not a command is still decided, and `…/capabilities` stays mapped for it. A server with commands on refuses to start while any command the model declares is not routed anywhere.
- **A handler's failure is contained.** The caller sees only what a handler throws as `ScryCommandException`. Any other exception is reported as the fixed `"Command execution failed."`, and the real exception goes to the audit trail, as it does for a query.
- **The read-only switch tells every caller the same.** A [read-only server](commands.md#a-server-that-takes-no-commands) refuses a command before its policy or its payload is looked at, so the refusal says nothing about the caller or the command. It closes commands only: what a query may read is decided as at any other time.
- **An error names only what the sender set.** A [command's errors](commands.md#saying-what-was-wrong) name a payload member or none, checked as they are answered: one naming a server-filled property, or anything else outside the payload, is reported as the fixed failure. A validator runs only after the caller and the payload policy have allowed the command, so a validator that reads the database cannot tell a refused caller whether a name is taken.

A write over a [SignalR hub](live-queries.md#over-signalr-instead-of-http) lacks a protection that a write over HTTP has. Over HTTP, a cross-site form cannot declare the JSON content type the endpoint requires; a hub has no such content type, and a WebSocket handshake is not subject to CORS. A hub that authenticates by cookie should keep that cookie at `SameSite=Lax` or `Strict`, or check the handshake's `Origin`. A hub that authenticates by bearer token is not exposed, because a browser never attaches one on another site's behalf. A hub call also has no request of its own, so a policy that reads the caller has to read it from a scoped service that a hub filter fills, not from `IHttpContextAccessor`.


## AI agents over MCP

An agent connected through [MCP](mcp.md) is one more hostile client, and it is held to exactly the same rules as any other. Acting for a user does not earn a model any extra trust, because anything it has read can steer what it sends. Every tool is a thin transport over the same `ScryProcessor`:

- **Off by default.** With `ScryOptions.Mcp` at `Off`, no route is mapped. `Read` serves the schema and queries; nothing that writes is registered, or described in the schema the agent receives. `ReadWrite` adds commands, and the server refuses to start with it while commands are off.
- **The wire format, read strictly.** A query arrives as the JSON AST and is read by `ScryJson`, exactly as a generated client's is. Unknown operators, nodes and members are rejected, and the result then goes through the validator and the allow-list.
- **No code is run.** The explorer compiles C# in the browser; the MCP transport accepts no C# at all. Compiling an agent's snippet on the server would run attacker-chosen code in-process, before any of the checks the processor makes.
- **The caller is the request's user.** The MCP server is stateless, so each tool call is a separate HTTP request, handled in its own scope. Authentication, `RequireAuthorization` on `MapScryMcp`, row and command policies, and `ScryOptions.Caller` all see the same user they would see over `MapScry`.
- **Rejections are explained to the agent.** When a query is rejected for its shape, the message names what was wrong, so the agent can correct itself. Any other failure gets the fixed text, as over HTTP.

Put authorization on the endpoint, and prefer a bearer token to a cookie, as MCP's own authorization does. An agent's requests are its user's requests, so a row policy that scopes by the authenticated principal scopes the agent too.


## The disclosure audit

The [disclosure audit](disclosure-audit.md) records what was sent, whereas the audit hook records what was requested. It is off until a host gives it somewhere to record. When it is on, the layers above still decide what a caller may be sent, and the audit records afterwards what each caller was sent.

**The record is the most sensitive data the host stores.** It contains every row ever sent to every caller, organized by caller, in one place. It is a copy of whatever the allow-list exposes, kept after the rows it copies are gone, and indexed by exactly the questions an attacker would want answered. Everything that follows is about not making that worse.

- **Nothing is sent that is not recorded.** An answer is released to a transport only after the sink has accepted its record, and if the sink refuses the record, the answer is not sent. A record can exist for an answer that never arrived, and it is marked as such if the server survived long enough to mark it. An answer cannot exist without its record.
- **Recorded from what was sent, not from what was requested.** The capture sits below the row policies and the allow-list, at the point where rows are written out. A row a policy hid was never written, so it is never recorded, and a member the allow-list hides appears in no unit. The one thing recorded that the client was not sent is each row's key, which is what makes it possible to answer "who received this row". The key is read from the model whether or not the client may name it, and it is never sent.
- **Under a caller.** An answer is refused if no caller can be named as its receiver. The name comes from `ScryOptions.Caller`, read from the authenticated principal: a caller allowed to name itself could be recorded as anyone it liked.
- **Never reused without checking.** A recorded response is sent with `Cache-Control: no-store`, unless the caller can check whether it is still current. In that case it is `private, no-cache`: the caller's own cache keeps it, and reuses it only after checking with the server. A reply that a copy is still current is recorded before it is sent, as a confirmation with no content.
- **Reading the record is recorded.** Every question put to the [disclosure explorer](disclosure-audit.md#the-disclosure-explorer) is written to the record before it is answered, and a reviewer who opens an answer is from then on counted among those who received its rows.
- **The explorer is closed until opened.** By default it is mapped only in Development, and it returns a `404` where its guard refuses. Exporting has a guard of its own, and erasing is off everywhere until a host turns it on. Its page can call only the origin it was served from, cannot be framed by any page, and sends its questions in request bodies, so row keys and caller names never reach an access log.

What the audit leaves to the host:

- **Protecting the store.** The tables, the content table or blob store, and a journal's directory (where content sits unencrypted until it is shipped) need at least as much protection as the data they describe. Where another process moves the batches on, the login that serves queries needs permission to insert into the outbox and nothing more.
- **Who may read it.** The explorer has guards but no notion of roles. The host must supply `RequireAuthorization` on what `MapScryDisclosureExplorer` returns, and a reviewer read from the authenticated principal.
- **What is left out.** `Exclude<T>` leaves a source, or named members of one, out of the record. An answer that reads nothing but excluded sources and members is sent unrecorded and may be cached. An answer that reads anything else is recorded, with a marker in place of every value read from an excluded source or member, so excluding something cannot hide what was sent of anything that was not excluded. The values that were left out are not in the record, but who was sent them still is. A member of a row's key, and the member named as a row's version, cannot be left out.
- **Retention and erasure.** The in-memory store keeps the record until it is erased. The SQL Server store keeps it in segments and, with `Keep` set, drops the oldest segment. What that segment held is then gone; whether it is copied somewhere else first is for the host to decide, and to protect. Erasing a row removes the content that was sent of it, but keeps the fact that it was sent, to whom, and when: row keys and caller names remain. With an `AddressKey` set, an address left behind in the record cannot be confirmed by guessing.
- **Evidence that the record is unchanged.** The store keeps a chain of hashes, one per batch, in an append-only ledger table where the database server supports them. By default the record itself is in plain tables, so that old segments can be dropped. The chain then reveals a row that was changed behind the record's back, but does not prevent the change. `LedgerScope = Record` keeps the whole record in ledger tables instead, where the database refuses any change, at the cost of never retiring any of it. Neither setting reveals that the end of the chain was cut off, unless the chain's head is kept somewhere else.
- **Anything that caches above Scry.** A host that widens `Cache-Control`, or puts an output cache in front of the endpoint, serves answers that nothing recorded.


## What Scry does not do

**Authentication and authorization.** Scry has no notion of a user. Put it on the endpoint:

<!-- snippet: requireAuthorization -->
<a id='snippet-requireAuthorization'></a>
```cs
app.MapScry("/api/query").RequireAuthorization("Reader");
```
<sup><a href='/IntegrationTests/SubscriptionHttpTests.cs#L801-L803' title='Snippet source file'>snippet source</a> | <a href='#snippet-requireAuthorization' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**Rate limiting and cost control.** The limits bound the *shape* of a query, not its cost. An allow-listed query over a large unindexed table is still expensive, and `MaxPageSize` caps an explicit `Take` rather than implicitly paging an unbounded query. Apply ASP.NET Core rate limiting, a command timeout, and the usual database-side controls. Rate limiting counts a [live query](live-queries.md) as the one request it is, however many runs follow. The most load it can put on the database is bounded by `MaxSubscriptions` and `SubscriptionThrottle`, not by a rate limiter, and is driven by other callers' writes.

**Bound how long a slow reader can hold a connection.** A response larger than [`ResponseSpillThreshold`](server.md#response-size) is written out as it is read, so it keeps a connection *and* its database read open for as long as the client takes to read it. `…/stream` has the same exposure, and `MapScry` maps every endpoint together so that they all share it, instead of one endpoint being protected while its neighbours are not. It applies to `ToListAsync` too, which `MaxStreamRows` does not bound. Set the threshold to zero to hold every response whole, at the cost of holding an unbounded result in memory. Set [`MaxResponseBytes`](server.md#response-size) to bound how much any one response can carry, which the threshold never does. A result written out as it is read is not held in memory *twice*, as rows and as serialized bytes.

**Retry, order, or deduplicate commands.** Resending a refused command is up to the caller. A command whose outcome is `Unknown` may have run. Nothing orders two commands carried over a bus. A client that must not apply a command twice should say so in the command, with an idempotency key its handler checks, rather than relying on the transport.

**Trusting a request header.** A row policy can read the call's headers from `ScryPolicyContext.RequestHeaders`, and the client can attach headers [per query](querying.md#headers). The client chooses every one of them, so they are all attacker-controlled. A policy that scopes rows by `X-Tenant` scopes nothing, because an attacker can send a different `X-Tenant`. Headers are hints only: correlation ids, trace ids, a client build. Identity and tenancy come from the authenticated principal, resolved through `context.Services`.

**Auditing, by default.** Nothing is recorded until something subscribes, and what was sent is not recorded at all until a host turns on the [disclosure audit](#the-disclosure-audit). The hooks exist: every query is reported, with its full request AST and outcome, to any registered [`IScryAuditor`](observability.md#the-audit-hook), alongside [traces and metrics](observability.md). But turning them on, and alerting on rejections, is deployment work.

**CORS, CSRF, TLS.** These are ordinary ASP.NET Core concerns, mostly unchanged by Scry. The one thing the endpoints do themselves is reject a body that is not `application/json`, with a `415`. An HTML form can make a browser `POST` a `text/plain` field shaped as JSON to an endpoint, but it cannot set that content type. So requiring it stops a cross-site page from running a query, or fetching an [attachment](attachments.md#security) as a document, with whatever credentials the browser sends. An anti-forgery token, where the host wants one, can be added on top.

**Cache or range-serve an [attachment](attachments.md).** Every fetch is authorized from scratch, and there is no `ETag`, `Cache-Control`, or `Range` support, because the policy never sees a fetch that a cache serves. Add caching in middleware only where that trade-off is acceptable.

**Widen anything for [binary transfer](wire-format.md#binary-transfer).** `[BinaryTransfer]` changes how an already allow-listed `byte[]` value is *encoded in the response* (as a raw multipart part instead of base64), and changes nothing about what a request may ask for. It adds no request-side input at all, and leaves validation, policies, and limits untouched. The response goes from server to client, outside the hostile-client model. The client still bounds what it reads (the multipart reader, from the HttpMultipart package, keeps its limits on header count and length), so a compromised or misbehaving server cannot make it buffer unbounded headers.


## Review checklist

- [ ] Every `[Queryable]` type is intended to be client-readable, and its exposed properties have been reviewed.
- [ ] Sensitive columns carry `[QueryIgnore]`, including newly added ones.
- [ ] Multi-tenant sources have a row policy.
- [ ] A column only some callers may read is `[Masked]` with a policy that decides by the authenticated principal, not merely one that returns true, and not left to the client to blank out.
- [ ] Where queries may lift the model's query filters, every filter that decides who may read a row (a tenant, a visibility rule) is left out of the names `AllowIgnoringQueryFilters` is given, or is a row policy instead. Naming none lifts every filter.
- [ ] A policy meant to cover a hierarchy is attached to the base, not only to a subclass, because a policy does not filter upwards.
- [ ] Every `[Attachment]` has a policy that authorizes the caller, not merely one that returns true.
- [ ] No row policy scopes rows by a request header, since the client chooses those. Nor does a cached policy's `ScopeKey`, which selects a whole set of decisions.
- [ ] Every position set to `DeniedRowMode.Error` is one where revealing that hidden rows exist is acceptable. Hiding is the default because it discloses nothing.
- [ ] Every `[QueryableCollection]` of a policied type, left at the default `DeniedCollectionMode.Hide`, is one whose aggregates are meant to be answerable at all.
- [ ] Every grant change that a cached row policy would decide differently calls `InvalidateRows` or `InvalidateScope`, because nothing else can detect it.
- [ ] Where conditional requests are on, everything a cached policy's decisions depend on is in `CacheScope`. Invalidating the policy does not change an `ETag`, so a caller holding one gets a `304` for rows it no longer has access to.
- [ ] The query endpoint requires authentication/authorization.
- [ ] `MaxPageSize` matches what the UI actually needs.
- [ ] The [explorer](explorer.md) is either unmapped or behind a real guard in production.
- [ ] If the explorer is exposed to anyone in production, its [SQL preview](explorer.md#sql-preview) is left off, because the SQL discloses real table and column names and the shape of every row policy.
- [ ] Rate limiting and a database command timeout are configured.
- [ ] Where live queries or commands are on, `Caller` reads the authenticated principal, never a header. A caller that names itself is bound by nothing, and could request another caller's command outcome by its id.
- [ ] Commands are on (`MaxPendingCommands`) only on the servers meant to accept writes.
- [ ] Every targeted command has a policy that decides its rows for the caller, not merely one that returns true.
- [ ] A SignalR hub that carries commands and authenticates by cookie keeps that cookie at `SameSite=Lax` or `Strict`, or checks the handshake's `Origin`.
- [ ] Where a row policy decides by something the query does not read (a claim, the clock, a list loaded in C#), `SubscriptionPollInterval` is no longer than a revoked permission may be allowed to last.
- [ ] Where the [disclosure audit](disclosure-audit.md) is on, its store (the tables, the content, and any journal directory) is protected at least as well as the data it records, and is backed up and kept for a period someone decided on, not by default.
- [ ] The [disclosure explorer](disclosure-audit.md#the-disclosure-explorer) is either unmapped or behind `RequireAuthorization` and a real guard, its reviewer is read from the authenticated principal, and exporting and erasing are open only to those allowed to do each.
- [ ] Nothing above the endpoint caches a recorded response or widens its `Cache-Control`, because the record never learns of an answer served from a cache.
- [ ] Every source with no key was given one with `Key<T>` on purpose, or marked with `Unkeyed<T>` in the knowledge that the record then cannot say who received a given row of it.
- [ ] A row key or a caller name that is itself personal data, such as an email address, is avoided or pseudonymised before it reaches the record, because the record keeps both after an erasure.
