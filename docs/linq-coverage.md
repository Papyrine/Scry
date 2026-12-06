# LINQ coverage

This page compares what Scry supports with the LINQ that EF Core can translate on the server, and explains why each missing piece is missing. Nothing on it is blocked by Scry's own design: everything unsupported is waiting on the framework, left out on purpose, or not yet requested.

Scry's wire vocabulary is a **deliberately closed set**. Every operator, function and expression node must be individually representable, validatable and rebindable (see the [security model](security.md)). So the goal is not parity with EF Core. The goal is to cover the operations remote clients actually need, one auditable addition at a time. Two checks enforce the set. The client's translator rejects anything outside the vocabulary by throwing `NotSupportedException` before a request is sent. The server rejects a query that breaks the composition rules (one `Select`, one join, `Reverse` only over an ordering) with a 400. Before either, an [analyzer](#reported-at-compile-time) reports both kinds of mistake at the call site.

For usage detail on the supported surface (position rules, limits, examples), see [Writing queries](querying.md).


## Reported at compile time

`Scry.Client` ships a Roslyn analyzer in the same assembly as the [source generator](source-generator.md), so it needs no extra package reference and nothing to turn on. It reads LINQ written against a generated query model, or against a hand-built source opened through the client. It reports anything the closed set cannot represent at the place where it was written, and each diagnostic links to the reasoning on this page. This includes a Razor component's `@code` block. A component compiles to a syntax tree marked as generated, so an analyzer that skipped generated code would report nothing there, and a Blazor page is where many of these queries are written. The analyzer reaches code-behind in a WPF or Windows Forms app the same way.

| Rule | Reports |
| --- | --- |
| `SCRY100` | An operator outside the set, or an unsupported overload of an operator in the set, such as `SkipWhile`, `Chunk` or `Select` with an index |
| `SCRY101` | [`Cast<T>`](#deliberately-left-out), and suggests `OfType<T>` as the operator that narrows |
| `SCRY102` | [`SelectMany` with a result selector](#deliberately-left-out) |
| `SCRY103` | An `IComparer` or `IEqualityComparer` overload |
| `SCRY104` | A second `Select`, `Distinct`, `GroupBy`, `SelectMany` or join |
| `SCRY105` | An [ordering key that constructs an object](#anonymous-types) |
| `SCRY106` | A projection that does not construct an object |
| `SCRY107` | A function outside [the closed set](querying.md#functions) |
| `SCRY108` | [`ToString(format)`](#waiting-on-the-framework-or-the-provider), and an interpolation hole with a format, which means the same thing |
| `SCRY109` | A synchronous terminal such as `ToList`, `First` or `Count`, naming the async terminal to use instead, or a synchronous `foreach` over the query itself (an `await foreach` over [`ToAsyncEnumerable`](querying.md#streaming-rows) is the supported form and is not reported) |
| `SCRY110` | `Reverse` with no preceding `OrderBy` |
| `SCRY111` | A `GroupJoin` that projects its group rather than folding it |
| `SCRY112` | Client-side code that reads the row, such as a helper, a `Parse`, an extension method or a delegate, which has no wire representation at all |

All of them are warnings. The same analyzer also reports three [attachment rules](attachments.md#projections-must-carry-the-key), `SCRY113` to `SCRY115`, and those are errors. A query the analyzer cannot read is still rejected by the translator or the server. So the rules are allowed to be incomplete, and they never break a build on their own. To make them errors:

```ini
# .editorconfig
[*.cs]
dotnet_analyzer_diagnostic.category-Scry.severity = error
```

### What it deliberately does not check

The analyzer reads the chain as written, and puts precision before recall. Reporting working code is the worse failure, since anything it misses is caught twice further on.

- **Chains it cannot follow.** The analyzer follows a query composed across statements through the locals that hold it. It does not follow one assembled through a helper method, a conditional or a reassigned local. What comes after the terminal makes no difference. The analyzer reads a chain whether its task is awaited directly, awaited through `ConfigureAwait` or `WaitAsync`, or blocked on, and whether the query is assigned or passed straight to a method as an argument.
- **Sequences in a query lambda.** Inside a query lambda, `Select`, `Count` and `Contains` all mean something else: a membership test against another source, a correlated subquery over a collection navigation, or an aggregate over a group. So the analyzer leaves anything called on a sequence to the translator. It checks only calls that read the row itself. It checks members of a string, a date or `Math` against the callable set, and reports everything else as client-side code. A value from closure state is evaluated into a constant before it reaches the wire, so the analyzer leaves it alone. A query lambda is one passed to a Scry operator, or one carried as an expression tree. A lambda passed to plain LINQ over a plain collection runs on the client, and the analyzer reads a chain written inside it like any other.
- **Values known only when the query runs.** Whether `Take` exceeds `MaxPageSize`, the size of a `Contains` set, and whether the other side of a join is a Scry source at all.
- **Whether the provider can translate it.** Reaching the wire is necessary but not sufficient; see [computed projection members](#computed-projection-members).

The analyzer is not a security boundary and cannot become one. The client is assumed hostile, the analyzer runs in the client's own build, and the server re-validates every request against its own allow-list regardless (see the [security model](security.md)). All the analyzer does is turn a stack trace into a squiggle in the editor.


## Supported

### Query operators

| LINQ | Notes |
| --- | --- |
| `Where(predicate)` | |
| `OrderBy(key)` / `OrderByDescending(key)` | Scalar member key. |
| `ThenBy(key)` / `ThenByDescending(key)` | |
| `Skip(n)` / `Take(n)` | `Take` capped by `MaxPageSize`. |
| `Select(projection)` | At most one; must construct an object. |
| `OfType<T>()` | Narrows to a derived type that is allow-listed in its own right. Later operators read the derived type. |
| `SelectMany(collection)` | Flattens a `[QueryableCollection]` of rows. One per query, and later operators read the element. A collection of values cannot be flattened. |
| `GroupBy(key)` | One key, or up to eight members at once, each a member or an expression computed from the row. Must be followed by a `Select`. A result selector, as in `GroupBy(key, (key, group) => …)`, unfolds into that `GroupBy` + `Select` and counts as the query's one `Select`. |
| `Distinct()` | Removes duplicate projected rows. Over a flat projection of up to eight members, the result can also be ordered, sliced with `Skip` and `Take`, and counted. `ToPageAsync` is rejected. |
| `Reverse()` | Reverses the ordering. Requires a preceding `OrderBy`, as in EF. |
| `Where(predicate)` after `GroupBy` | SQL `HAVING`. Reads the group key and aggregates. |
| `Join(…)` / `LeftJoin(…)` / `RightJoin(…)` | Row policies filter each side independently first. The join carries its own projection. Keys can be composite: `new {_.A, _.B}` on both sides, compared part by part. The inner side can filter, and can order when bounded by `Skip`/`Take`. A right join cannot narrow its outer side. |
| `GroupJoin(…)` | Aggregating form only: the group is folded to a scalar and never projected, so the response stays flat. |
| `Union` / `Concat` / `Intersect` / `Except` | Row policies filter each side first, and both sides project the same shape. Before its `Select`, an operand can filter, and can order when bounded by `Skip`/`Take`. |

### Membership of another source

`Contains` over a query against a second source becomes a SQL `IN (SELECT …)`. The server resolves that source and applies its row policies before the test, the same way it resolves the second side of a join. So the test only ever matches rows the caller could have queried directly. See [membership of another source](querying.md#membership-of-another-source).

### Collection subqueries

A collection opted in with [`[QueryableCollection]`](annotations.md#collections) is **aggregable**. `Any`, `All`, `Count`, `Sum`, `Average`, `Min` and `Max` over it run as a correlated subquery, anywhere a value can appear. See [collection subqueries](querying.md#collection-subqueries). It is also **projectable one level deep**, but only as a top-level projection member. `Lines = _.Lines.Where(…).Select(l => l.Sku).ToList()` returns a list of values, and a `Select` that constructs an object returns a list of flat objects of values. Nothing inside the list can be an object, a subquery or another collection. See [projected collections](querying.md#projected-collections).

A JSON array of `[QueryableComplex]` value objects supports the same set, and its elements' members are read as a row's are. A collection of **values** (an EF primitive collection) supports it too, but its elements have no members, so the predicate and selector read the element itself, and `Contains` is available as shorthand for `Any(_ => _ == value)`. See [collections of values](querying.md#collections-of-values).

### Terminals

| LINQ | Notes |
| --- | --- |
| `ToListAsync` / `ToArrayAsync` / `ToHashSetAsync` / `ToDictionaryAsync` / `ToLookupAsync` | List results. |
| `FirstAsync` / `FirstOrDefaultAsync` | Optional predicate. |
| `SingleAsync` / `SingleOrDefaultAsync` | Optional predicate. |
| `LastAsync` / `LastOrDefaultAsync` | Optional predicate. Requires an ordered query, as in EF. |
| `ElementAtAsync` / `ElementAtOrDefaultAsync` | `Skip` + `First`, with no wire operator of its own. |
| `MaxByAsync` / `MinByAsync` (+ `OrDefault` forms) | `OrderBy` + `First`, with no wire operator of its own. The key is a single value read from the row, before any projection. |
| `CountAsync` / `LongCountAsync` | Optional predicate. |
| `AnyAsync` | Optional predicate. |
| `AllAsync(predicate)` | |
| `SumAsync` / `AverageAsync` / `MinAsync` / `MaxAsync` | Over the whole sequence, no `GroupBy` needed. |
| `ToAsyncEnumerable` | [Streams](querying.md#streaming-rows) the rows, so neither side holds the whole result at once. |
| `ToPageAsync` | Returns a Scry-specific bounded [page envelope](paging.md). |

### Aggregates

`Count`, `Sum`, `Average`, `Min` and `Max` are supported in two positions. `string.Join` over the group's values is supported only in the grouped position. It becomes SQL's `STRING_AGG`, and `string.Concat` is the same thing with an empty separator. SQL leaves the order of the concatenation unspecified, so the server sorts the joined values by value, and the answer is the same from any source.

The first position is as a projection value in the `Select` that follows a `GroupBy`, aggregating over the rows of each group (see [grouping](querying.md#grouping-and-aggregates)):

<!-- snippet: clientGroupBy -->
<a id='snippet-clientGroupBy'></a>
```cs
regions = await Query
    .Order
    .GroupBy(_ => _.Region)
    .Select(_ => new RegionSummary(_.Key, _.Sum(_ => _.Amount), _.Count()))
    .ToListAsync();
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L91-L97' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientGroupBy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The second is as a **terminal that folds the whole sequence** into one scalar, which needs no `GroupBy`:

<!-- snippet: clientAggregateTerminal -->
<a id='snippet-clientAggregateTerminal'></a>
```cs
var sum = await client.Source<Order>("Order")
    .Where(_ => _.Region == "North")
    .SumAsync(_ => _.Amount);
```
<sup><a href='/src/Scry.Tests/ExpandedOperatorTests.cs#L201-L205' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientAggregateTerminal' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

EF Core allows aggregates in two more positions, and Scry supports both:

- Over an **opted-in collection navigation**, in a projection or anywhere else a value can appear, as in `.Select(_ => new { _.Name, Lines = _.Lines.Count() })`. This runs as a correlated subquery; see [collection subqueries](#collection-subqueries).
- In a **predicate**: `.Where(_ => _.Count() > 5)` after a `GroupBy`, which is SQL `HAVING`, and aggregate subqueries inside an ordinary `Where`.

### Expression operators

`==` `!=` `<` `<=` `>` `>=` `&&` `||` `!` `+` `-` `*` `/` `%` `??` `?:` and unary `-`. If either operand is a string, `+` is concatenation, and the database converts the other operand. `string.Concat` and an interpolated string with plain holes (no alignment or format) mean the same thing. `Equals` is the `==` comparison written as a method. It works over any scalar and in either spelling, and is sent as the same comparison. The same goes for an optional member's `Value` and `HasValue`, which mean the member itself and `!= null`.

### Functions

See [the full table](querying.md#functions). In summary:

- **String:** `Contains`, `StartsWith`, `EndsWith`, `ToLower`, `ToUpper`, `Length`, `Trim`/`TrimStart`/`TrimEnd`, `Substring`, `IndexOf`, `Replace`, `IsNullOrEmpty`, `IsNullOrWhiteSpace`, `FirstOrDefault`/`LastOrDefault` for the first and last characters, and `ToString()` for reading any other scalar as text.
- **Date:** `Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, `Millisecond`, `Microsecond`, `Nanosecond`, `DayOfYear`, `DayOfWeek`, `DayNumber`, `Date`, `TimeOfDay`, and the `Add*` methods. Also the parts of an elapsed time (`Hours`, `Minutes`, … in the plural), the conversions between the temporal types, and Unix time.
- **Binary:** `Length`, `Contains`, `First`/`ElementAt`.
- **Math:** `Abs`, `Ceiling`, `Floor`, `Round`, `Truncate`, `Sqrt`, `Pow`, `Sign`, `Exp`, `Log`, `Log10`, and the trigonometric functions (`Sin`, `Cos`, `Tan`, `Asin`, `Acos`, `Atan`, `Atan2`).
- **Other:** `Contains` over a client-supplied set, which becomes a SQL `IN`, and `HasFlag` over a `[Flags]` enum member.

Functions work at the expression level. They can read a row in a predicate, an ordering or group key, a terminal's predicate, an aggregate selector, or a projection member.

The `StringComparison` overloads are supported through a **collation**, since EF cannot translate the overloads themselves. The request names a case sensitivity, and the server maps it to a collation it has configured. See [case sensitivity](querying.md#operators-1).

### Anonymous types

When a query constructs an object, it can use an **anonymous type**, a record or an object initializer. All three produce the same wire projection, and every position where LINQ constructs an object accepts any of them:

- A **`Select`**: `Select(_ => new { _.Name, Manager = _.Manager!.Name })`. The member names come from the anonymous type. A record or constructor call takes them from the constructor's parameter names, capitalized. See [projections](querying.md#projections).
- **Nested inside a projection**: `Select(_ => new { _.Name, Department = new { _.Department!.Name } })`, which nests the result under that member rather than flattening it. Only one level deep, and every member reads through the same navigation. See [nested result objects](querying.md#nested-result-objects).
- A **composite `GroupBy` key**: `GroupBy(_ => new { _.Region, _.Grade })`. Each part keeps the name the key type gave it, so `_.Key.Region` in the next `Select` resolves to the member it grouped by. See [grouping](querying.md#grouping-and-aggregates).
- A **join result selector**: `(outer, inner) => new { … }`, where each leaf is a member path naming the side it reads. See [joins](querying.md#joins).

On the client, the result is read back into the anonymous type. A response is keyed by member name, so an anonymous type materializes exactly as a record or a named class does.

No other position accepts one. An anonymous type has no ordering of its own, and the wire carries no constructed value outside a projection, so `OrderBy(_ => new { … })` is rejected at translation time. Order by one key and add the rest with `ThenBy` ([ordering rules](querying.md#ordering-rules)).

### Computed projection members

A projection leaf can be any expression built from the above, not only a member path: `Select(_ => new { Shouted = _.Name.ToUpper(), Net = _.Amount - _.Discount })`. See [projections](querying.md#computed-projection-members). This also works inside a nested object, whose navigation is inferred from the paths the expression reads, and in a grouped `Select`, where the key and aggregates can be combined, as in `_.Sum(…) / _.Count()`.

A leaf must read at least one row member. A leaf made only of constants is rejected, since EF rejects one in a client projection. A grouped leaf can still read only the key and aggregates, whether directly or inside an expression.

Reaching the wire is necessary but not sufficient: the **EF provider** must also be able to translate the function. Scry validates and rebinds it, and then EF decides. If a provider has no translation, the query fails at execution rather than at validation. So a function with no SQL Server translation is left out of the closed set rather than shipped as a trap.


## Not supported

Nothing here is blocked on Scry's design. Each item is left out for a stated reason.

### Waiting on the framework or the provider

There is nothing for Scry to design here: the layers underneath do not support these.

- `FullJoin`: `Queryable.FullJoin` is new in .NET 11. On net10 the client cannot express it and EF cannot execute it, so there is nothing to send. The wire deliberately does not reserve a join kind for it, because an operator the server could only reject is not worth adding to the contract.
- **A string read by position**, with the `s[i]` indexer. EF translates `FirstOrDefault()` and `LastOrDefault()` on a string, which [are supported](querying.md#functions), but has no translation for the indexer that reads the characters in between. Also, an index past the end would fail, where those two return the default.
- **`byte[].Any()`.** The SQL Server provider has a translation for it (`DATALENGTH(…) > 0`), but rejects the expression before reaching that translation. Write the comparison out instead: `_.Signature.Length > 0`.
- **The `DateTime` readings of a `DateTimeOffset`**: `DateTime`, `UtcDateTime` and `LocalDateTime`. The provider's translation depends on the column's store type and does not apply to an ordinary mapped member, so each would produce a query that passes validation and then fails at execution. `LocalDateTime` is ruled out for a second reason. It reads `CURRENT_TIMEZONE_ID()`, the server's own time zone, so the same row would give different answers on two machines. The same objection rules out the obvious formulation of [`DayOfWeek`](#carried-here-refused-there). The parts of an offset (`Year`, `Hour`, …) and its [Unix-time readings](querying.md#functions) are unaffected and supported.
- `ToString(format)`, and the interpolated `$"{value:N2}"`. No provider translates it, since EF's converter handles only the form with no arguments. The SQL function that could express it, `FORMAT`, depends on the server's language, so the same row would format differently on different connections. For [`DayOfWeek`](querying.md#functions) and [`Math.Sign`](querying.md#functions) there was a deterministic composition to build instead, but here there is none. It seems to work in a projection only because EF evaluates it on the client after the rows are read. The same expression in a `Where`, `OrderBy` or `GroupBy` fails. See [reading a value as text](querying.md#reading-a-value-as-text).

### Deliberately left out

These were considered and rejected, for reasons that still hold.

- `Cast<T>` is not [`OfType<T>`](querying.md#narrowing-to-a-derived-type) under another name. `OfType` **filters**: a row that is not a `T` is left out. `Cast` **asserts**: every row must already be a `T`, and one that is not is an error rather than an omission.

  EF does implement that assertion, but in the *materializer*, as a check that runs while a row is turned into an entity. A Scry query never gets that far. It always ends in a projection to a shaped row, so no entity is ever constructed and the check never runs.

  What is left is worse than either operator. Under table-per-hierarchy, reading the derived type's members from rows of another type reads columns that are null for those rows. So the query neither filters nor fails, and returns exactly the rows the assertion was meant to rule out. Casting the sample's assets to `Vehicle` returns all four, including the building and the artwork, each with a null where the vehicle's own member should be. `OfType` narrows by filtering, needs nothing on the way back, and is rejected up front when the type is not allow-listed.

  Casting the other way, up to a base type, is well defined and needs nothing on the wire. The wire names a *source*, never a CLR type, and a response is projected by member name, so an upcast changes only the client's static view of rows it was already receiving.

- `DefaultIfEmpty` is translatable, and left out anyway. In LINQ it exists for the outer-join idiom: `GroupJoin`, then `SelectMany` over the group with `DefaultIfEmpty` applied to it. That is how a left outer join was written before there was an operator for one. [`LeftJoin`, `RightJoin` and `GroupJoin`](querying.md#joins) now express it directly, and Scry could not express the idiom anyway: it needs `SelectMany` with a result selector over a group, which the entry below excludes.

  On its own, `DefaultIfEmpty` means something else: return one row when the result would otherwise be empty. EF does translate that, so the objection is not that it cannot be sent. The objection is what comes back. The row is `null` (an absent row, not a row of default values), and a Scry response is a list of projected objects, so the row arrives as a null element in the client's list. Every row would then need a null check before use, only to learn the one thing the feature tells the client: that the result was empty. An empty list already tells it that, in a shape the client handles anyway.

  The overload that takes a default value has nowhere to put it. The wire carries scalar constants, never a constructed row, so a request has no way to say what the default should be.
- `GroupJoin` **projecting** its group, and `SelectMany` with a **result selector**. The first would put a group's whole rows in a response, whereas a [projected collection](querying.md#projected-collections) returns only the values a `Select` names. The second would produce a row with two roots, without a join's projection to name the sides. Both have a supported alternative: aggregate the group, or flatten first and then `Select`.

### Not gaps

These operators are listed in EF's `QueryableMethods` and defined on `Queryable`, not only on `Enumerable`, so they reach EF instead of quietly running on the client. But EF's relational translation rejects them. Each throws *could not be translated* against a real database, so Scry loses nothing by not supporting them:

`Aggregate`, `Zip`, `SequenceEqual`, `SkipWhile` / `TakeWhile`, and every overload taking an `IEqualityComparer` / `IComparer`.

`MaxBy` / `MinBy` are not on this list. EF 11 rewrites them into `OrderBy` + `First`, and Scry supports them as the [`MaxByAsync` / `MinByAsync` terminals](#terminals) with the same rewrite (see [normalizable into the existing vocabulary](#normalizable-into-the-existing-vocabulary)).

### Out of scope

These parts of EF are server-side, and intentionally have no client-facing equivalent:

- **Write operations** (`ExecuteUpdate`, `ExecuteDelete`, `SaveChanges`): a query never writes. Writes are [commands](commands.md), declared in the model and handled on the server.
- **Tracking and shaping** (`Include`, `AsNoTracking`, `AsSplitQuery`, …): these are server execution details. Clients shape results with `Select`.
- **Raw SQL** (`FromSql`, `EF.Functions.*`): the closed vocabulary exists precisely to stop a hostile client from sending free-form SQL or provider functions.

`IgnoreQueryFilters` is the one EF operator a client can write, as Scry's own, since what it changes is which rows are read rather than how. A server answers it only where its host allows it, for the callers its policy allows. See [Query filters](query-filters.md).


## Measured against EF Core

The closed set is necessarily a subset of what EF Core can translate, since the server rebinds every query onto EF to execute it. This section lists the rest of EF's surface, taken from EF's own source (the relational query pipeline and the SQL Server provider's translators, surveyed against the EF 11 previews). The items are grouped by what their absence means. Together with the sections above, this section accounts for every difference between the two.

### Carried here, refused there

In a few places, Scry supports something EF refuses. In each case the wire carries the *intent*, where EF is given a CLR construct whose meaning it will not guess:

- **`DayOfWeek`.** EF rejects it outright. `DATEPART(weekday, …)` depends on `@@DATEFIRST`, a session setting, so the same row would give different answers on two connections. Scry counts whole days from a fixed Monday and takes the remainder, which depends only on the date. See [functions](querying.md#functions).
- **The `StringComparison` overloads.** EF rejects them with a dedicated error. Scry reads the one thing they can mean in a database, a case sensitivity, and maps it to a [collation](querying.md#operators-1) the server has configured.
- **Interpolated strings.** In an expression tree, an interpolated string becomes a `string.Format` call, which EF does not translate. Scry rewrites the form with plain holes into the equivalent concatenation.

### Normalizable into the existing vocabulary

Some LINQ is shorthand that EF expands into operators the wire already carries. Scry supports these as client-side rewrites, with no wire change: `GroupBy(key, resultSelector)`, `Nullable<T>.GetValueOrDefault()`, and the `MaxByAsync` / `MinByAsync` terminals, which use the same `OrderBy` + `First` expansion that EF 11 itself applies to `MaxBy` / `MinBy`. The older precedent is `ElementAtAsync`, which is `Skip` + `First` underneath.

Two more work the same way, each the same rewrite EF's own translators perform:

- **`Equals`** is `==` written as a method. In both spellings and over any scalar, it becomes the same comparison node. The `StringComparison` overloads, including the static three-argument form, are the exception: they mean a case sensitivity, read as a [collation](querying.md#operators-1).
- **`Nullable<T>.Value` and `HasValue`.** Every wire operand can already be null, so `Value` is the member it wraps and `HasValue` is `!= null`. Sent as path segments, they would read as members no source has, and the server would reject them with a traversal error.

### Room to grow

These are translatable by EF and compatible with the wire model, and are missing only because nobody has asked for them yet. The following functions have an EF translation that Scry could rebind onto:

| Group | Candidates |
| --- | --- |
| String | `IndexOf(value, start)`, `TrimStart` / `TrimEnd` with explicit characters (SQL Server 2022+), `string.Join` over row values (`CONCAT_WS`). The `char` overloads of the single-argument functions are already supported, since a char constant is sent as text, and `Compare` / `CompareTo` are supported as the `CompareTo` function. |
| Temporal | `TimeOnly.IsBetween`, and date difference. EF blocks `d1 - d2` arithmetic outright, so the translatable form would be a dedicated function that the server rebinds to `EF.Functions.DateDiff*`, without exposing `EF.Functions` itself |

If a type the wire carries has a member with no matching function, the translator does not reject it. It reads the member as an ordinary path segment, and the server rejects it as a member the source does not have. The [analyzer](#reported-at-compile-time) reports it at the call site first, for every type whose members it checks against the callable set. For example, `_.Duration.TotalHours` is `SCRY107`.

One operator belongs here too: `Order()` / `OrderDescending()`, the orderings without a key that EF added in version 8. They order by the element itself, so they are only useful on a sequence of scalars. A Scry query's one `Select` [must construct an object](#anonymous-types), which is why nobody has asked for them.

Environmental values such as `DateTime.Now`, `Guid.NewGuid()` and `EF.Functions.Random()` could be represented, but there is no reason to yet. A closure's `DateTime.Now` is already sent as the constant it evaluates to, so all a wire function would add is the *database's* clock.

### The rest, by bucket

- **Bare-scalar and whole-entity projections.** A response is keyed by member name, so a projection [must construct an object](#anonymous-types). A whole-entity projection would return unshaped rows, which the projection contract exists to prevent.
- **Unshaped or deeper collection-valued projections**: `Select(_ => new { _.Posts })` without a `Select` that says what each element becomes, materialized `IGrouping`s, `CROSS APPLY` collections in the result, and a list inside a list. A [projected collection](querying.md#projected-collections) is one level of values or flat objects, and nothing deeper.
- **`Cast`, `DefaultIfEmpty`, `SelectMany` result selectors, projected `GroupJoin` groups**: [deliberately left out](#deliberately-left-out).
- **`SkipWhile`, `TakeWhile`, `Zip`, `Aggregate`, `SequenceEqual`, comparer overloads**: [not gaps](#not-gaps). EF recognizes them, and then its relational translation fails.
- **`Include`, tracking, split queries, `ExecuteUpdate` / `ExecuteDelete`, `FromSql`, table-valued functions, temporal tables, and the `EF.Functions` catalogue** (`Like`, `PatIndex`, full-text, JSON, `DataLength`, vector search, statistical aggregates): [out of scope](#out-of-scope). These are server-side features, and a hostile client is exactly the wrong party to give them to.
