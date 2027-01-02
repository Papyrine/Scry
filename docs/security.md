# Security model

Scry lets a client compose queries. The design assumption is that **the client is hostile**: the generated code, the LINQ, and the serialized request are all attacker-controlled. Every guarantee is enforced on the server, at runtime, against the real model assembly.


## Threat model

Assumed:

- An attacker can craft arbitrary JSON and send it to the query endpoint, either in a `POST` or `QUERY` body or [encoded into a `GET` URL](wire-format.md#the-url-form). Both forms reach the same handler and are validated the same way, and neither is trusted more than the other. A URL that does not decode into a request the server can parse is rejected before anything is bound.
- An attacker can read the generated client code, and can see any schema the [explorer](explorer.md) exposes.
- An attacker will try to name types and properties that were never generated for them.

Not assumed:

- That the client-side type system constrains anything. It is a developer-experience feature, not a control.

Sensitivity is separate from access. [`[Sensitive]`](annotations.md#sensitive) does not decide *whether* a member may be read; the allow-list and [row policies](policies.md) decide that. It decides how the value may be sent and whether the response may be kept. A caller allowed to read a member can read it whether or not the member is marked. The marking changes two things: the value never reaches an access log, and the response is never stored.


## Layers

The layers below are numbered by subject, not by when they run, and a request meets several of them at more than one step. The diagram shows the order, with the layer each step belongs to. The allow-list is built once, at startup, and the validator checks every request against it. The list of trusted queries is off unless a host turns it on, and has [a part of its own](#trusted-queries). The content-type check in front of them all is described with CORS and CSRF under [Left to the host](#left-to-the-host), and what happens once the status is sent under [Execution pipeline](server.md#execution-pipeline):

```mermaid
flowchart TD
    R["A request as JSON,<br/>in a body or a URL"] --> CT{"A body<br/>declared<br/>application/json?"}
    CT -- No --> U["415 UnsupportedMedia"]
    CT -- "Yes, or a GET" --> J{"Reads as the<br/>closed AST?<br/>layer 2"}
    J -- No --> W["400 WireFormat"]
    J -- Yes --> TQ{"On the host's list,<br/>where it enforces<br/>trusted queries?"}
    TQ -- No --> UQ["400 UnlistedQuery"]
    TQ -- "Yes, or no list" --> V{"Passes the<br/>allow-list and<br/>the limits?<br/>layers 1, 3, 6"}
    V -- No --> F["400 Validation"]
    V -- Yes --> L{"Carries<br/>ignoreQueryFilters?"}
    L -- Yes --> Q{"Query-filter<br/>policy allows<br/>the caller?<br/>layer 5"}
    Q -- No --> D["403 Forbidden"]
    Q -- Yes --> S
    L -- No --> S["Resolves the source,<br/>EF query filters<br/>less any lifted<br/>layer 5"]
    S --> P["Applies the row policies,<br/>base-most first, before<br/>any client operator<br/>layer 5"]
    P --> B["Rebinds each operator<br/>onto the model's<br/>CLR types, with constants<br/>as parameters<br/>layer 4"]
    B -- "A constant that<br/>does not parse" --> F
    B --> PR["Brings cached policies<br/>up to date, then probes<br/>for denied rows where<br/>a policy says Error<br/>layer 5"]
    PR -- "A denied row" --> D
    PR -- "A cached-policy limit" --> E["500 ExecutionFailed<br/>layer 7"]
    PR --> X["Executes through<br/>the provider, shaping<br/>each row with the<br/>projection plan"]
    X -- "A provider error" --> E
    X -- "Past MaxListRows or<br/>MaxResponseBytes<br/>layer 6" --> F
    X -- "Any failure, once<br/>the status is sent" --> T["A stream ends with<br/>an error marker, and<br/>a spilled response<br/>is cut short"]
    X --> OK["200 with the<br/>projected rows"]
```


### 1. Default-deny allow-list

A type is invisible unless it carries `[Queryable]`, `[QueryableView]`, `[QueryablePoco]`, or `[QueryableComplex]`. A property is invisible if it carries `[QueryIgnore]`, has no public instance getter, or is not a scalar, a navigation to another opted-in type, or an opted-in collection.

Adding an entity to the `DbContext` does not expose it. Adding a property to an exposed entity does expose it. This is the one case where the default is open, which is why the exposed surface should be reviewed whenever the model changes.

**Comments follow the allow-list, and their words do not.** Where the model's compiler writes its documentation comments to a file, the C# client is generated with them, and a server with [`DescribeComments`](server.md#describing-the-models-comments) on sends them in the description it serves. Only what a client can see has its comment carried, and only the `<summary>`. A `<see cref="…"/>` or `<paramref name="…"/>` that names anything hidden is written as `…`, and so is one the compiler could not resolve, so no hidden name arrives by reference. But no rule can read prose. "The margin is worked out from `CostPrice`, which is hidden" tells every client that there is a `CostPrice`. A comment on an exposed member is published text, and belongs in the same review as the member. For the same reason the server sends none until it is told to: the description may be readable by people the source is not.

**Collection navigations are the exception**: they stay invisible, even on an exposed type, until the *member itself* carries `[QueryableCollection]`. Adding one to a model therefore never widens the surface by accident. An exposed collection can be used in three ways:

- **Aggregated.** `Any`, `All`, `Count`, `Sum`, `Average`, `Min` or `Max` runs as a correlated subquery and returns a scalar.
- **Projected, as one list.** A top-level projection member can return the collection's elements as a list, each element one value or one object of the values the element's allow-list exposes. That object can hold objects read through the element's navigations, each under its own type's allow-list, row policy and masks, and `MaxNavigationDepth` limits how far they go. A list cannot contain a list, a subquery or a membership test, so each projected collection costs one correlated subquery and the cost never compounds. Neither the page size nor `MaxListRows` limits how large such a row can be. Only [`MaxResponseBytes`](server.md#response-size) does, and it is unset by default. A host accepts that trade-off when it opts the collection in.
- **Flattened.** `SelectMany` replaces the rows with the collection's elements.

Inside the subquery, the element type's own allow-list applies, and a `[QueryIgnore]`d member stays hidden. A subquery cannot appear inside another subquery, and a membership test against another source cannot appear inside a subquery or inside another membership test.

A collection whose element type carries a [row policy](policies.md) is **read through that policy**, as [Row policies](#5-row-policies) describes. A `[QueryableComplex]` type that carries a policy is refused at startup: it has no source of its own for a policy to filter, so the policy could never run.

A collection of **values** (an EF primitive collection, typically a JSON column) uses the same opt-in and supports the same aggregates. It differs in two ways, both because an element is a value rather than a row. Its element is read with the wire's `element` node, which the validator accepts **only** where the row being read is a scalar, so the node can never be used to name a whole entity. And it cannot be flattened, because the rows a flatten would produce have no members for the later operators to name.

**An opt-in is not inherited either.** An opt-in attribute applies only to the type it is written on, so a subclass of an exposed type stays invisible until it opts in itself. Adding a subclass to a model exposes neither its rows nor the members it declares, and no query can narrow to it. [`OfType`](querying.md#narrowing-to-a-derived-type) names the target type as a wire string. The server resolves that string through the allow-list and then checks that the type actually derives from the type being queried, so `OfType` can only narrow. It can never widen back to a base or cross to an unrelated source. A [row policy](policies.md) is the deliberate exception: it *is* inherited, so a subclass cannot drop the policy its base carries, and where both carry one, both apply. That inheritance runs [downwards only](policies.md#inheritance-runs-downwards-only). A policy on a derived type does not filter the base source, which returns and counts those rows as instances of the base (exposing the base's members, never the derived type's). To restrict a hierarchy however it is reached, attach the policy to the base. Startup refuses a policy that a base source lacks, on a type that is not opted in as well as on a source, unless `AllowUnpolicedBaseSourcesOf<T>()` says for that type, or `AllowUnpolicedBaseSources` for every type, that reading those rows through the base is intended.

**Complex types and JSON columns** follow the same default-deny rule. A complex or value type, including one mapped to a JSON column, stays invisible until it carries `[QueryableComplex]`, and even then only its allow-listed scalar leaves can be reached (`[QueryIgnore]` still hides members). A JSON *array* (a collection of such a type, or a collection of values) also needs `[QueryableCollection]` on the member itself, and is aggregable like any other collection. Exposing a complex type does not expose anything else: a nested type it references can be reached only if it is opted in too. So a JSON column cannot smuggle in an entity or an unlisted field, and a `[QueryIgnore]`d member stays unreadable inside an array even though EF still writes it there. Each step into a complex member counts against `MaxNavigationDepth`, as a navigation does, which limits how deep a client can go into nested JSON. How EF stores the type (as JSON or as columns) never changes what can be reached, because the allow-list is built from the CLR types and their annotations, not from the storage mapping.


### 2. A closed AST

The wire format has no node for an arbitrary method call, for raw SQL, or for a CLR type. Every part of its vocabulary is a closed set:

- **Operators.** A pipeline step is one of a fixed list of operators (`where`, `orderBy`, `select`, `join`, the terminals, and the rest), listed in [Operators](wire-format.md#operators).
- **Expressions.** An expression is built from a fixed list of node kinds (`member`, `const`, `binary`, `call`, and the rest), listed in [Expressions](wire-format.md#expressions).
- **Functions.** A `call` node names a value of the `KnownFunction` enum, never a method, and the validator checks the number of arguments each function takes. [`call`](wire-format.md#call) lists them.
- **Types.** Where a request has to name a type, as `ofType` does, it carries the type's wire name, which the server resolves through the allow-list (see [layer 1](#1-default-deny-allow-list)). A request never carries a CLR type name.

The JSON is read with `ScryJson.Options`, which fail closed. An unknown discriminator, an enum name the enum does not declare, a member the vocabulary does not name, a duplicated property, or a null array element fails deserialization rather than being ignored, and is a `400`. An enum sent as a number instead of its name is the one exception: the reader accepts the number, and the validator then refuses any number the enum does not declare (see [layer 3](#3-server-side-revalidation)). Either way, a request that names anything outside these sets is rejected with a `400`. [Serialization](wire-format.md#serialization) says what else the options fix.


### 3. Server-side revalidation

The server rebuilds the allow-list at startup from the real model assembly, independently of whatever the client was generated against. `QueryValidator` then walks every incoming AST and rejects:

- A wire version below 1, or newer than the server understands.
- An unknown source, whether it is the root or the source a join, a set operation, a membership test or an `OfType` names.
- An enum value (a binary operator, a function, a constant's tag, a join kind, and the rest) sent as a number the enum does not declare.
- A property that is not allow-listed on the type reached so far, and traversal through a non-navigation member (`Name.Length`).
- An [attachment](attachments.md) member named anywhere in a query. Its value is fetched through the attachment endpoint, never read by a query.
- A member read as a value that is not a scalar, such as a bare navigation compared with a constant.
- An `element` node anywhere but inside a subquery over a collection of values, and a `groupKey` node anywhere but the `Select` or `Where` that follows a `GroupBy`, or with an index past the keys.
- An `OfType` that does not narrow to a type derived from the one being queried, and a `SelectMany` over anything but a collection of rows.
- An ill-formed pipeline, such as a `ThenBy` anywhere but directly after an `OrderBy` or another `ThenBy`; a `Skip`, `Take`, `Last`, `Reverse` or page with no ordering before it; an operator after a terminal; more than one `GroupBy`, `Select`, `Distinct`, join or set operation; a `Where` after `Select`; an `OrderBy`, `Skip` or `Take` after `GroupBy`; `GroupBy` without a following `Select`; or a terminal predicate after a `Select` or a join. A `Where` after `GroupBy` is allowed: it filters the groups, and reads only the keys and aggregates. [Ordering rules](querying.md#ordering-rules) shows every legal ordering.
- A group aggregate anywhere but the `Select` or `Where` that follows a `GroupBy` and the inner side of a group join, and a member that is not a key read in that `Select` or `Where`.
- An empty projection; a projection leaf that is not a scalar, or, outside a grouped `Select`, that reads no member of the row; and a collection projected anywhere but the top level, or with an element that holds another collection.
- A projection member whose name starts with `$`, which the wire reserves for its own markers, or two whose names collide once camel-cased.
- A subquery inside another subquery or inside what a membership test reads of its other source, and a membership test inside a subquery or inside another membership test.
- A `Contains` set holding anything but constants, a function called with the wrong count of arguments, and a negative constant index or length for `StringSubstring` or `BytesElementAt`.
- A case sensitivity the server has configured no collation for.
- A `RightJoin` whose outer side carries a row policy or is narrowed before the join. EF would move that condition into the combined query's `WHERE` and quietly drop the unmatched rows, so the shape is refused rather than answered wrongly.
- `ignoreQueryFilters` written anywhere but first in the pipeline, a side pipeline included, or sent to a server that lifts no [query filters](query-filters.md).
- A join, set operation, subquery or aggregate whose parts do not fit together, by the rules [Operators](wire-format.md#operators) and [Expressions](wire-format.md#expressions) give for each.
- A request over a per-query limit: pipeline length, path length, expression depth, expression nodes, correlated subqueries, projection width, `Contains` set size, or page size.

Validation runs to completion **before** any expression is rebound or executed. A rejected query never reaches EF Core.

The optional [schema stamp](wire-format.md#schema-stamp) on a request is **not** a security input. It is attacker-controlled like the rest of the wire. The server never consults it when deciding whether a query is allowed, and it cannot widen the allow-list or unlock a source. Where it differs from the server's stamp, it changes three things, none of them what the query may read:

- A rejection's message gains a note that the client looks stale.
- A rejection or a `500` carries the code `StaleClient` instead of `Validation` or `ExecutionFailed`, with the exceptions [Every status](wire-format.md#every-status) lists.
- A successful answer carries the table of [renamed enum values](wire-format.md#response), where the model has any.

Forging or omitting it changes nothing about what a client may query.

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

**Collations are the exception that proves the rule.** A collation cannot be a query parameter, because the provider writes it into the SQL text, so a request never carries one. A client only requests a [case sensitivity](querying.md#case-sensitivity). Which collation implements it is server configuration, and a server that has configured none rejects the request. This keeps the invariant below intact: no attacker-supplied string reaches SQL except as a parameter.

Constants are the only attacker-supplied values that reach the query. Each is sent as a string plus a type tag, and is parsed into the **member's** type where it is compared, not into whatever type the tag claims. An enum constant has to name a value the server's enum defines: an undefined number, or one past the enum's range, is refused like any other constant that does not parse.

The parsed value is then emitted the same way a captured variable reaches a query: as a member read from a holder object. EF Core's funcletizer turns that shape into a **query parameter**, so the value is bound and never written into the statement text.

This shape is deliberate and should be kept. A bare `Expression.Constant` is *not* parameterized: EF inlines it into the SQL, escaped by the provider's type mapping. Escaping protects against injection, but the statement text then differs for each value, so every distinct value a client sends compiles and caches its own plan. That gives a hostile client a cheap way to flood the plan cache. Binding gives one plan for all values. Null is the exception and stays a literal: there is only one null, so binding gains nothing, and a literal null keeps EF's `IS NULL` rewriting straightforward.


### 5. Row policies

An `IReturnablePolicy<T>` is applied to the source before any client operator, so client filters can<!-- include: policy-ordering. path: /docs/includes/policy-ordering.include.md -->
only narrow an already-authorized set.<!-- endInclude -->

A [join](querying.md#joins) and a [membership test against another source](querying.md#membership-of-another-source) both resolve their second source the same way: that source's policy is applied **before** the two sides are combined. So a join can only narrow, and can never be used to see rows through a source whose policy hides them.

A [reference navigation](policies.md#reached-through-a-navigation) into a policied type is a third route to the same rows, and it is closed the same way. The traversal is rebound to read through the target's policy, so a hidden row reads as null wherever the path appears: in a projection leaf, an ordering, a key, and above all a predicate. A predicate runs in SQL, and would otherwise reveal facts about rows a direct query could never return. Every rooted member path is rebound in one place, so this holds for all of them, not operator by operator. At startup the server translates each such traversal once, and refuses to start if a policy does not compose there, unless `ProbePoliciedNavigations` is cleared; the policy still applies per request either way.

A [collection navigation](annotations.md#collections) of a policied type is the fourth route, and it is closed the same way. An aggregate over the owner's collection has no source of its own for a policy to filter, so the collection is rewritten into the same policy-filtered subquery that a reference navigation uses (`DeniedCollectionMode.Hide`, the default). An aggregate over it then counts exactly what a direct query of the element source would have reached, a flatten reaches exactly those rows, and a projected collection returns exactly those rows. The policy's `CollectionNavigation` setting can choose otherwise: with `DeniedCollectionMode.Refuse`, exposing the collection fails at startup, and with `DeniedCollectionMode.Error`, a request fails where it would have skipped a denied row, as the next section describes.

A flatten replaces the rows with the collection's elements. It also replaces the query's policy chain with the element's own: the element's whole chain if the element is policied and read through it, and no chain otherwise. So a narrowing after a flatten applies the derived type's policies exactly as a query rooted at the derived source would, instead of skipping as many of them as the root happened to carry.

See [Row policies](policies.md), and [Which mechanism](policies.md#which-mechanism) for how row policies, masks, query filters, capabilities and attachment and command policies differ.

#### Reporting a denial discloses that there was one

By default a denied row is hidden, at every one of those positions, and hiding is the only response that discloses nothing. A policy can instead be configured to [fail the request](policies.md#what-a-denied-row-produces), separately for each position (`DeniedRowMode.Error` for a root query or a reference navigation, `DeniedCollectionMode.Error` for a collection). The failure is a 403 with a fixed message that names no source, member, row, or policy.

That is a **deliberate existence oracle**. A caller that receives the 403 learns that rows it may not see matched its query, which is exactly what hiding is meant to withhold. By varying the query, the caller can narrow down what those rows are. Enable it only where telling a caller that it lacks permission is not sensitive in itself, such as an internal tool or an auditable tenant, and never on a source where the existence of a row is the secret. A row that another policy already hid is never reported, so raising one policy's mode cannot expose what a different policy is hiding. The outcome is audited as `Denied`, so these disclosures can be counted.

#### Cached decisions are server-held state

A [cached row policy](policies.md#when-the-decision-is-too-expensive-for-sql) makes its decision outside the query and caches it, keyed by policy, scope, and row key. Three things follow. First, the scope key must come from the authenticated principal through `context.Services`, never from a request header. It selects which set of cached decisions applies, so a caller that could choose it would be choosing its own permissions. Second, a row that is new or has changed is decided when it is first read, so no row is ever served on the basis of a decision that was never made. Third, a permission change reaches queries only when the host reports it, so the decisions can be stale by design. The delay is bounded by how promptly the host calls `InvalidateRows`/`InvalidateScope`, which makes those calls part of the authorization path rather than a cache optimization.

Decisions are made over the raw source, not through the source's other policies, so one caller's view is never baked into a decision that other callers read. The other policies still apply to the query itself.

An [`IAttachmentPolicy<T>`](attachments.md#security) applies the same idea to a value that no query returns. The server refuses to start if a source exposes an `[Attachment]` without one. The fetch endpoint is reached by row key rather than through a composed query, so the allow-list, which guards everything else, does not cover it. The row is still resolved through its source's row policies, so both kinds of policy apply, and a refusal looks exactly like a row that never existed. The policy asked is that of the source the client names, so the server also refuses to start where a type declares one that [a source it derives from](attachments.md#fetching-through-a-base-source) would not ask.

#### Masked members

`[QueryIgnore]` decides a column for everyone. A [masked member](masking.md) is decided per caller and per row, by an `IMaskPolicy<T>` whose condition is read in the database. Where it does not hold, the member reads as null: a navigation as no row, a collection as no elements.

- **Everywhere it is read.** The rewrite is made where every rooted member path is rebound, so it holds in a predicate, an ordering, a group or join key, a membership test and an aggregate, as well as in a projection leaf. A filter cannot be run once per guess to read a masked value a bit at a time, because the filter reads the masked value too.
- **Closed when in doubt.** A condition the database cannot call true hides the member, and a context that cannot ask the policy shows it nowhere.
- **Marked by the model alone.** A host can change the policy of a marked member, but it cannot mask an unmarked one, because the client is generated to expect a null only where the model marks the member. A key, an attachment and a complex member cannot be masked, and a marked member with no policy refuses to start.

#### Query filters

An EF query filter is applied to every query EF composes, so it holds wherever a query reads its type: a navigation, a collection, a join's other side. A client can ask to [read past the filters](query-filters.md) with the `ignoreQueryFilters` operator, and the server lifts nothing until its host calls `AllowIgnoringQueryFilters`, refusing the operator otherwise. The host names which filters may be lifted, or lifts every one by naming none. A name that no filter in the model declares stops the server from starting, because EF would accept that name and lift nothing. An `IQueryFilterPolicy` decides which callers may lift them, asked on every query that does. A caller it refuses has the query refused as a 403 rather than answered without the hidden rows. Lifting reaches only the model's filters: row policies, masks and command policies apply as before, so a filter is for rows an admin may ask to see, and a policy is for rows no client may. A command marked `IgnoreQueryFilters` finds its row past the same filters, through the target's row policies and its own policy.


### 6. Resource limits

[Limits](server.md#limits) lists every limit with its default and the values it allows. They bound the work a single request can ask for: how many rows, how long a member path, how long a pipeline, how deeply an expression nests, how many nodes and correlated subqueries it carries, how many values a `Contains` set holds, and how wide a projection is. A join's inner side and a set operand each carry a pipeline of their own, held to the same length. The per-query limits are checked during validation, before anything is rebound, so a request over one is refused before it reaches the database.

How many rows a query returns is the exception, since only the database can say. `MaxPageSize` refuses a request that *asks* for too many, and one that asks for no count passes it. [`MaxListRows`](server.md#rows-in-a-list) refuses a list that *has* too many: the database is asked for one row past the limit, and the query is refused if it comes. `MaxStreamRows` is the same limit for a stream. Both are unset by default, and setting only one leaves the other way of asking for the rows open.

All but one of these are **per query**, which is why `MaxBatchSize` matters: a [batch](batching.md) is the only request that carries more than one query, so without that limit every other limit would apply to any number of queries at once. Apart from that, each entry is validated, policy-filtered, and audited exactly as if it were sent alone. Batching is a transport concern and affects nothing else on this page.

Three limits come from the host rather than from Scry, and a deployment should know that it relies on them. The **size of a request body** is limited by Kestrel's `MaxRequestBodySize`, 30 MB by default. Only the command endpoint sets one of its own: `MaxCommandBytes` (64 KB by default, refused with a `413`), and, for a command carrying [files](commands.md#limits-on-files), that and the files the model allows, which come to at most `MaxCommandFileBytes`. The files are read only once the command has been accepted, 16 KB at a time. Until then Kestrel holds what has arrived, up to its `MaxRequestBufferSize` (1 MB by default) for each connection. Put a `RequestSizeLimit` on the builder that `MapScry` returns, and every endpoint it mapped is held to it: the host refuses a body past it with a `413`, and nothing of that body is bound. A query is small (a few kilobytes is a long one), so a limit far below the default costs nothing, unless the server takes files, which it then has to leave room for. It also limits how much a body can carry before `MaxInValues` rejects it, which matters because an `In` list is deserialized whole before it is counted. **JSON nesting** is limited by the reader to 64 levels, its default. The reader applies it while it reads, before the validator counts `MaxExpressionDepth`, so a deeper document is a malformed body and gets a `400`. And the **URL** of a `GET` query is limited by the host's request line (Kestrel's `MaxRequestLineSize`, 8 KB by default) and by every proxy in front of it. `QueryUrlLimit` enforces nothing: it is the length the server tells clients to keep a URL under, and a client sends a longer query as a body. The request in a URL is compressed, so a short URL could be made to hold a very long one: the server stops decompressing at 64 KB of JSON and refuses what is longer, and that is the one limit here that is Scry's own. `HostLimitTests` and `HttpRoundTripTests.ADeeplyNestedBodyIsRejected` test the first two.

[`ResponseSpillThreshold`](server.md#response-size) is deliberately not one of these limits. It decides when a response stops being held in memory, not how large a response can be. Crossing it rejects nothing, and a request that would produce a gigabyte still produces a gigabyte; the threshold only changes where those bytes are kept while they are produced. [`MaxResponseBytes`](server.md#response-size) limits how large a response can be. It is unset by default, and it is the only limit that sees the size of a value rather than the number of rows and members a query asked for.

Tightening one of these limits is guesswork until it is known how close accepted traffic comes to it, because a limit that only rejects leaves no trace of the queries that stayed inside it. [`LimitWatchFraction`](observability.md#watching-the-limits) answers that question. It reports to the audit trail any query that came within a given fraction of a limit, rejects nothing, and covers `MaxListRows` and seven of the nine request-shape limits: all but `MaxBatchSize` and `MaxExpressionDepth` ([why](observability.md#watching-the-limits)).


### 7. Contained errors

Apart from the `415` for a body not declared as JSON (see [Left to the host](#left-to-the-host)), a query that cannot be answered gets one of three statuses, and none of them discloses more than the caller could already know:

- **`400`, for a validation or wire failure**, with a specific message. The message names the rejected property or rule, which discloses nothing beyond what the allow-list already implies. A type is named the way the wire names it: a source by its wire name, which is the whole point of `[Queryable(Name = ...)]`, and a complex type by the generated model's name, which introspection already publishes. A message never uses a CLR name that the allow-list chose to hide. A constant that fails to parse into its member's type is also a validation failure. Parsing happens while the expression is rebound, after validation has passed, but the request is still rejected with a message naming the value instead of being reported as a server fault.
- **`403`, for a policy's refusal**: a row policy set to fail the request, or a [query-filter policy](query-filters.md). The message is fixed, and names no source, member, row or policy. A command's policy refuses with a `403` too, carrying the reason the policy chose to give.
- **`500`, for a query that fails while it executes**, with a fixed message.

The command, live-query and attachment endpoints answer some refusals with statuses of their own (`404`, `409`, `413`, `429`, `503`), and [Status codes](wire-format.md#status-codes) lists every status and `code`. The `code` names which of the endpoint's responses this is, never the member or rule involved, so it is as safe on the fixed `500` body as on a rejection.

A query's `500` carries the fixed message `Query execution failed.`. Stack traces, SQL and EF Core messages are never returned to the client. The only variable part is the `code`.<!-- singleLineInclude: error-500-body. path: /docs/includes/error-500-body.include.md -->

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
<sup><a href='/IntegrationTests/HttpRoundTripTests.cs#L460-L487' title='Snippet source file'>snippet source</a> | <a href='#snippet-rawRequestRejected' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Live queries

A [live query](live-queries.md) is the same request, answered more than once. None of the protections above is relaxed for it, because none of them is skipped: each answer comes from running the query again through validation, the allow-list and the row policies, and the auditors record each one. An answer is never a cached result, and a run is never shared between two subscriptions. Sharing a run across callers would be exactly the leak that row policies exist to prevent.

What is new is that the server decides when to answer, so it has to be shown that this decision discloses nothing:

- **An answer is compared before it is sent.** A write the caller may not see does not change the rows the caller is allowed to see, so nothing is sent. The timing of an answer therefore reveals no more than sending the query again would have.
- **Heartbeats keep to a fixed clock** while a live query over HTTP is idle, and the clock restarts only when an answer is sent. A run that found nothing to send happens on a task of its own and cannot delay one, so a late heartbeat does not signal that something the caller cannot see was written.
- **Change signals name entities, never rows.** Anyone who can write to a [backplane](live-queries.md#more-than-one-server) can make live queries run again. That costs only what the throttle allows, and does nothing else.
- **A failure after the first answer carries the message an ordinary error response would**: the full message if the client caused it, and otherwise the fixed `"Query execution failed."`.

A live query relies on three things for longer than a one-off query does:

- **The authorization decision.** ASP.NET Core authorizes a request once, and a live query is one request. Over HTTP, the server ends every stream when `SubscriptionLifetime` is reached, or when the authentication ticket that opened it expires if that is sooner. The client then reconnects with a new request, which is authorized like any other. A [hub](live-queries.md#over-signalr-instead-of-http) ends a live query at `SubscriptionLifetime` too, but the client asks again over the same connection, which is not authenticated again. What makes a hub caller authenticate again is the ticket's expiry: `MapScryHub` closes a connection when the ticket that opened it expires.
- **Scoped services.** A row policy resolved from the request's services lives as long as the subscription, and so does anything it has cached. A policy that loads a caller's grants once per scope sees a revoked grant at the next connection rather than the next run, unless the host signals the change: invalidating a [cached policy](policies.md) runs the live queries that read that entity again.
- **A policy input the query does not read.** A live query runs again when something it read is written. A policy that decides by a claim, the clock, or a list it loaded in C# reads nothing the server can watch, so a change to those reaches a live query only at its next poll: within `SubscriptionPollInterval`, thirty seconds by default, or never if that is set to null.

The limits are listed in [What it costs, and what bounds it](live-queries.md#what-it-costs-and-what-bounds-it). The processor enforces them, not the endpoint, so a [hub](live-queries.md#over-signalr-instead-of-http) or any other transport gets them too. The heartbeat is the exception: the HTTP endpoint sends it on its own connections, and a hub relies on SignalR's keep-alive. Requests are sent over a hub as strings and read by `ScryJson`, for the reason given in [Hosting without the HTTP endpoint](server.md#hosting-without-the-http-endpoint): the wire format's strictness comes from its serializer options, and a hub's own serializer has none of it.


## Commands

A [command](commands.md) is a write. It is held to the same rules as a query, plus the ones a write needs:

- **Bound into the server's class.** The payload arrives as JSON and is bound into the server's own command class, through only the properties the server allows. Unknown members are rejected, `[CommandIgnore]` properties are never read, enums are bound by name only, nesting depth is bounded, nulls are rejected where the server's class disallows them, and DataAnnotations are checked. The command's name is looked up among the server's commands, and nothing the client claims about its own class is trusted.
- **One response for any target the caller may not act on.** A targeted command's row is checked with one query that combines the source's row policies with the command's own. A row that does not exist, a row the source hides, and a row the command's policy refuses all get the same `404` with the same body, so a caller probing keys learns nothing about rows it may not see.
- **A reason says nothing a query would not.** A policy that says why (`ICommandReasons`) answers a refused row it lets the caller read with `409` and its reason, which the row's `WhyNot*` member already shows. Rows the source hides still get the `404`. Every reason a row expression can give is made of string literals and values captured before the expression was written. The one exception is a string member of the row itself, as a piece of a joined reason. Such a member is read as a query of it would be: allow-listed, under its mask, and recorded by the disclosure audit. It is never read through a navigation, and never as a reason of its own, so a mask cannot decide whether a row is refused. This is checked whenever the policy is asked, so no reason can carry text from a row the caller may not read.
- **The payload is decided where the caller connected, after the target.** An `ICommandPayloadPolicy` is asked at the server the caller reached, where the caller's identity is, and only after the target has been found and allowed. So it never sees a row the caller may not act on, and a command carried over a bus has already been decided when its handler receives it. Its refusal is a `403`, and nothing is accepted until it has answered.
- **A file is read last, and is only what arrived.** A command's [files](commands.md#files) follow it in the request and are read by its handler alone, once everything the command can be refused for has been decided, so a refused caller cannot make the server take in a file. Each is held to its own size as it arrives, whatever length it said it had, and is never in memory whole. Its name and content type are the sender's word: a name with a path in it is refused, and neither is evidence of what the bytes are. A command whose files did not all arrive whole is failed, and nothing it left to be saved is kept. The bytes are in neither the audit trail nor the mailbox.
- **A refusal is decided before anything runs.** Every reason a command can be refused (malformed, unknown, denied, a missing target, one too many) is decided before the command is dispatched and before the response is committed. So each refusal is an ordinary status code, and nothing has run.
- **An outcome is returned again only to its caller.** A command that is in flight, or that finished within `CommandRetention`, can be requested again by its id. The answer goes only to the caller that sent the command, as identified by `ScryOptions.Caller`. Any other caller, and any id this node does not hold, gets the same not-found response.
- **A mailbox is the caller's, by name.** Where the host keeps [a command mailbox](command-mailbox.md), what it holds is read and acknowledged only by a caller with the name the command was sent under, and a caller with no name is refused one and has nothing kept. The name is all that addresses it, so `ScryOptions.Caller` has to name one person, and the same person on every device: a name two people share shows each of them the other's commands, their targets' keys and their results. What a mailbox sends is a receipt, held to what a receipt may carry, and recorded by the [disclosure audit](disclosure-audit.md) before it is sent.
- **Capabilities are advisory.** The facade's `Can*` and each row's `Can*` member decide what a screen enables. The server decides again on every command, whatever the screen showed. A [capability](capabilities.md) that is not a command enforces nothing at all: whatever it allows is checked where it happens. Its reasons are held to a command's rules, and its row members are computed after the target's row policies.
- **Off by default.** With `MaxPendingCommands` at zero, no command route is mapped and every command's `Can*` member reads `false`. A capability that is not a command is still decided, and `…/capabilities` stays mapped for it. A server with commands on refuses to start while any command the model declares is not routed anywhere.
- **A handler's failure is contained.** The caller sees only what a handler throws as `ScryCommandException`. Any other exception is reported as the fixed `"Command execution failed."`, and the real exception goes to the audit trail, as it does for a query.
- **The read-only switch tells every caller the same.** A [read-only server](command-policies.md#a-server-that-takes-no-commands) refuses a command before its policy or its payload is looked at, so the refusal says nothing about the caller or the command. It closes commands only: what a query may read is decided as at any other time.
- **An error names only what the sender set.** A [command's errors](command-policies.md#saying-what-was-wrong) name a payload member or none, checked as they are answered: one naming a server-filled property, or anything else outside the payload, is reported as the fixed failure. A validator runs only after the caller and the payload policy have allowed the command, so a validator that reads the database cannot tell a refused caller whether a name is taken.

A write over a SignalR hub lacks the content-type protection a write over HTTP has, and a WebSocket handshake is not subject to CORS. So a hub that authenticates by cookie keeps that cookie at `SameSite=Lax` or `Strict`, or checks the handshake's `Origin`; one that authenticates by bearer token is not exposed. [Writes over a hub](live-queries.md#writes-over-a-hub) explains why, and how a policy reads the caller on a hub call.


## AI agents over MCP

An agent connected through [MCP](mcp.md) is one more hostile client, and it is held to exactly the same rules as any other. Acting for a user does not earn a model any extra trust, because anything it has read can steer what it sends. Every tool is a thin transport over the same `ScryProcessor`:

- **Off by default.** With `ScryOptions.Mcp` at `Off`, no route is mapped. `Read` serves the schema and queries; nothing that writes is registered, or described in the schema the agent receives. `ReadWrite` adds commands, and the server refuses to start with it while commands are off.
- **The wire format, read strictly.** A query arrives as the JSON AST and is read by `ScryJson`, exactly as a generated client's is. Unknown operators, nodes and members are rejected, and the result then goes through the validator and the allow-list.
- **No code is run.** The explorer compiles C# in the browser; the MCP transport accepts no C# at all. Compiling an agent's snippet on the server would run attacker-chosen code in-process, before any of the checks the processor makes.
- **The caller is the request's user.** The MCP server is stateless, so each tool call is a separate HTTP request, handled in its own scope. Authentication, `RequireAuthorization` on `MapScryMcp`, row and command policies, and `ScryOptions.Caller` all see the same user they would see over `MapScry`.
- **Rejections are explained to the agent.** When a query is rejected for its shape, the message names what was wrong, so the agent can correct itself. Any other failure gets the fixed text, as over HTTP.

Put authorization on the endpoint, and prefer a bearer token to a cookie, as MCP's own authorization does. An agent's requests are its user's requests, so a row policy that scopes by the authenticated principal scopes the agent too.


## Trusted queries

The layers above decide what a query may read and which rows it is sent. They do not decide which queries there are: anyone who can reach the endpoint can write one. [Trusted queries](trusted-queries.md) narrow that to what the host's own clients were built to ask. They are off until a host names a list.

**What the list closes:**

- **A member no client reads or filters on is out of reach**, though the allow-list exposes it. That includes one exposed by mistake.
- **A query no client asks is never run**, such as one that joins two large tables for no screen's purpose.
- **A refused caller learns only that it was refused.** The list is asked before the validator, whose messages name members. The refusal is one fixed text in every environment, and what was unknown is in the audit entry alone.

**What it does not:**

- **It is not authorization.** Every value is the caller's, so `Where(_ => _.TenantId == tenant)` can be sent with another tenant. Every filter can be left out, too. Which rows a caller may have is decided by a [row policy](#5-row-policies), with a list as without one.
- **It does not say who is asking.** Anyone who can reach the endpoint can send a listed query.
- **It does not stop guessing.** Where a client filters on a member, a caller can find its values out by asking again and again.
- **It does not bound cost.** A listed query can be sent too often, or with the value that makes it slowest. Rate limits and a command timeout stay [the host's](#left-to-the-host).

**How it holds:**

- **Beside the validator, and never in place of it.** A listed query meets the allow-list, the limits, the policies and the masks exactly as it would with no list. So a fault in the list can refuse what should be answered, and cannot answer what should be refused.
- **Asked of every query**, whatever brought it: each entry of a batch, each run of a live query, a stream, the hub, the SQL preview. The one answer given without reading a query is a `304`, so a hash of the list is [part of its tag](caching.md#what-identifies-a-response).
- **Compared whole.** A query is looked up by its text with the values taken out, and not by a hash of it, since a caller here is somebody trying to find two that match.
- **Bounded before it starts.** The counts that bound a request's size come first, so what it costs to refuse the largest request is in proportion to what had already been read.
- **Never learned from traffic.** What a hostile caller sent is no evidence of what a client sends, so only a test can write a list. A file recorded by a running server is refused at startup, whatever it is named.
- **The stamp narrows nothing.** It is the caller's to write, so a query on any release's list is answered whatever stamp it came with.

The list itself is not a secret: it says what is in the client's code, which a caller has. It is worth the same care in review as an annotation, because a line added to it is a question anyone may ask from then on.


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

Some protections are the host's to provide, and some inputs Scry never trusts however they arrive.


### Left to the host

**Authentication and authorization.** Scry has no notion of a user. Put it on the endpoint:

<!-- snippet: requireAuthorization -->
<a id='snippet-requireAuthorization'></a>
```cs
app.MapScry("/api/query").RequireAuthorization("Reader");
```
<sup><a href='/IntegrationTests/SubscriptionHttpTests.cs#L851-L853' title='Snippet source file'>snippet source</a> | <a href='#snippet-requireAuthorization' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**Rate limiting and cost control.** The limits bound the *shape* of a query, not its cost. An allow-listed query over a large unindexed table is still expensive, and `MaxPageSize` refuses a `Take` or a page size above it, but does not page a query that asks for neither. [`MaxListRows`](server.md#rows-in-a-list) and `MaxStreamRows`, both unset by default, refuse one that returns too many rows, but not one that reads many to return a few. Apply ASP.NET Core rate limiting, a command timeout, and the usual database-side controls. Rate limiting counts a [live query](live-queries.md) as the one request it is, however many runs follow. The most load it can put on the database is bounded by `MaxSubscriptions` and `SubscriptionThrottle`, not by a rate limiter, and is driven by other callers' writes.

**Bound how long a slow reader can hold a connection.** A response larger than [`ResponseSpillThreshold`](server.md#response-size) is written out as it is read, so it keeps a connection *and* its database read open for as long as the client takes to read it. `…/stream` has the same exposure. `MapScry` maps every endpoint on one builder, so a protection put on that builder covers all of them, instead of one endpoint being protected while its neighbours are not. It applies to `ToListAsync` too, which `MaxStreamRows` does not bound and `MaxListRows` does. Set the threshold above the largest response expected (up to `int.MaxValue`) to hold every response whole, at the cost of holding an unbounded result in memory. A threshold of zero does the opposite: every response is written out as it is read. Set [`MaxResponseBytes`](server.md#response-size) to bound how much any one response can carry, which the threshold never does. A result written out as it is read is not held in memory *twice*, as rows and as serialized bytes.

**Retry, order, or deduplicate commands.** Resending a refused command is up to the caller. A command whose outcome is `Unknown` may have run. Nothing orders two commands carried over a bus. A client that must not apply a command twice should say so in the command, with an idempotency key its handler checks, rather than relying on the transport.

**Auditing, by default.** Nothing is recorded until something subscribes, and what was sent is not recorded at all until a host turns on the [disclosure audit](#the-disclosure-audit). The hooks exist: every query is reported, with its full request AST and outcome, to any registered [`IScryAuditor`](observability.md#the-audit-hook), alongside [traces and metrics](observability.md). But turning them on, and alerting on rejections, is deployment work.

**CORS, CSRF, TLS.** These are ordinary ASP.NET Core concerns, mostly unchanged by Scry. The one thing the endpoints do themselves is reject a request body that is not `application/json`, with a `415`. A command carrying files is the one exception, and is sent as `multipart/mixed`. An HTML form can make a browser `POST` a `text/plain` field shaped as JSON to an endpoint, but it cannot set either content type. The multipart type a form can set is `multipart/form-data`, which is refused. So requiring them stops a cross-site page from running a `POST` query, or fetching an [attachment](attachments.md#security) as a document, with whatever credentials the browser sends.

The [`GET` form](caching.md) of a query has no body to check. A cross-site page can make the browser request a query URL, from a link or an `<img>`, with the browser's cookies. The page cannot read the answer, but the query still runs: it is audited, recorded by the [disclosure audit](#the-disclosure-audit), and probed for denied rows like any other. A [batch](batching.md) has a `GET` form too, so one such request can run up to `MaxBatchSize` queries. A host that authenticates by cookie keeps that cookie at `SameSite=Strict`, authenticates by bearer token instead, or sets `QueryUrlLimit = 0`, which maps no `GET` route. An anti-forgery token, where the host wants one, can be added on top.

**Cache or range-serve an [attachment](attachments.md).** Every fetch is authorized from scratch, and there is no `ETag`, `Cache-Control`, or `Range` support, because the policy never sees a fetch that a cache serves. Add caching in middleware only where that trade-off is acceptable.


### Never trusted or widened

**Trusting a request header.** A row policy can read the call's headers from `ScryPolicyContext.RequestHeaders`, and the client can attach headers [per query](querying.md#headers). The client chooses every one of them, so they are all attacker-controlled. A policy that scopes rows by `X-Tenant` scopes nothing, because an attacker can send a different `X-Tenant`. Headers are hints only: correlation ids, trace ids, a client build. Identity and tenancy come from the authenticated principal, resolved through `context.Services`.

**Widen anything for [binary transfer](wire-format.md#binary-transfer).** `[BinaryTransfer]` changes how an already allow-listed `byte[]` value is *encoded in the response* (as a raw multipart part instead of base64), and changes nothing about what a request may ask for. It adds no request-side input at all, and leaves validation, policies, and limits untouched. The response goes from server to client, outside the hostile-client model. The client still bounds what it reads (the multipart reader, from the HttpMultipart package, keeps its limits on header count and length), so a compromised or misbehaving server cannot make it buffer unbounded headers.


## Review checklist

- [ ] Every `[Queryable]` type is intended to be client-readable, and its exposed properties have been reviewed.
- [ ] Sensitive columns carry `[QueryIgnore]`, including newly added ones.
- [ ] Where the model's project has `GenerateDocumentationFile` on, or `DescribeComments` is, the comments on exposed types and members say nothing a client should not read.
- [ ] Multi-tenant sources have a row policy.
- [ ] A column only some callers may read is `[Masked]` with a policy that decides by the authenticated principal, not merely one that returns true, and not left to the client to blank out.
- [ ] Where queries may lift the model's query filters, every filter that decides who may read a row (a tenant, a visibility rule) is left out of the names `AllowIgnoringQueryFilters` is given, or is a row policy instead. Naming none lifts every filter.
- [ ] A policy meant to cover a hierarchy is attached to the base, not only to a subclass, because a policy does not filter upwards. Startup refuses one that is not, so `AllowUnpolicedBaseSources` is off, and every type given to `AllowUnpolicedBaseSourcesOf<T>()` is one whose rows may be read through its base.
- [ ] Every `[Attachment]` has a policy that authorizes the caller, not merely one that returns true. Every type given to `AllowBaseAttachmentPolicyFor<T>()` is one whose attachments may be fetched by its base's policy alone.
- [ ] No row policy scopes rows by a request header, since the client chooses those. Nor does a cached policy's `ScopeKey`, which selects a whole set of decisions.
- [ ] Every position set to `DeniedRowMode.Error` is one where revealing that hidden rows exist is acceptable. Hiding is the default because it discloses nothing.
- [ ] Every `[QueryableCollection]` of a policied type, left at the default `DeniedCollectionMode.Hide`, is one whose aggregates are meant to be answerable at all.
- [ ] Every grant change that a cached row policy would decide differently calls `InvalidateRows` or `InvalidateScope`, because nothing else can detect it.
- [ ] Where conditional requests are on, everything a cached policy's decisions depend on is in `CacheScope`. Invalidating the policy does not change an `ETag`, so a caller holding one gets a `304` for rows it no longer has access to.
- [ ] The query endpoint requires authentication/authorization.
- [ ] A query endpoint that authenticates by cookie keeps the cookie at `SameSite=Strict`, or maps no `GET` route (`QueryUrlLimit = 0`), since a cross-site page can make the browser request a query URL.
- [ ] `MaxPageSize` matches what the UI actually needs.
- [ ] `MaxListRows` and `MaxStreamRows` are both set. With either unset, a query that asks for no count is answered that way with every row its policies allow.
- [ ] A `RequestSizeLimit` far below Kestrel's 30 MB default is on the builder `MapScry` returns, since a query is a few kilobytes.
- [ ] `MaxResponseBytes` is set where a source exposes large values (a `varbinary(max)`, a long text, a projected collection), because no other limit sees the size of a value.
- [ ] The [explorer](explorer.md) is either unmapped or behind a real guard in production.
- [ ] If the explorer is exposed to anyone in production, its [SQL preview](explorer.md#sql-preview) is left off, because the SQL discloses real table and column names and the shape of every row policy.
- [ ] Rate limiting and a database command timeout are configured.
- [ ] Where [trusted queries](trusted-queries.md) are on, `ReportOnly` is off in production, every line added to the list was read as a question anyone may ask, and no row is kept from a caller by a filter in the client.
- [ ] Where live queries or commands are on, `Caller` reads the authenticated principal, never a header. A caller that names itself is bound by nothing, and could request another caller's command outcome by its id.
- [ ] Commands are on (`MaxPendingCommands`) only on the servers meant to accept writes.
- [ ] Every targeted command has a policy that decides its rows for the caller, not merely one that returns true.
- [ ] A SignalR hub that carries commands and authenticates by cookie keeps that cookie at `SameSite=Lax` or `Strict`, or checks the handshake's `Origin`.
- [ ] A SignalR hub that serves live queries is reached with a ticket that expires (`ExpiresUtc`), since the hub authenticates a caller again only when it closes the connection at that expiry. It is mapped with `MapScryHub`, which closes it then, rather than with `MapHub`.
- [ ] Where a row policy decides by something the query does not read (a claim, the clock, a list loaded in C#), `SubscriptionPollInterval` is no longer than a revoked permission may be allowed to last.
- [ ] Where the [disclosure audit](disclosure-audit.md) is on, its store (the tables, the content, and any journal directory) is protected at least as well as the data it records, and is backed up and kept for a period someone decided on, not by default.
- [ ] The [disclosure explorer](disclosure-audit.md#the-disclosure-explorer) is either unmapped or behind `RequireAuthorization` and a real guard, its reviewer is read from the authenticated principal, and exporting and erasing are open only to those allowed to do each.
- [ ] Nothing above the endpoint caches a recorded response or widens its `Cache-Control`, because the record never learns of an answer served from a cache.
- [ ] Every source with no key was given one with `Key<T>` on purpose, or marked with `Unkeyed<T>` in the knowledge that the record then cannot say who received a given row of it.
- [ ] A row key or a caller name that is itself personal data, such as an email address, is avoided or pseudonymised before it reaches the record, because the record keeps both after an erasure.
