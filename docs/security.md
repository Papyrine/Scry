# Security model

Scry lets a client compose queries, so it assumes that **the client is hostile**. An attacker controls the generated code, the LINQ and the request. Every guarantee is enforced on the server, at runtime, against the real model.


## Threat model

Assumed:

- An attacker can send any JSON to the query endpoint, in a body or [encoded in a `GET` URL](wire-format.md#the-url-form). Both are validated the same way.
- An attacker can read the generated client code, and any schema the [explorer](explorer.md) shows.
- An attacker will name types and properties that were never generated for them.

Not assumed:

- That the client's types constrain anything. They help the developer, and are not a control.

[`[Sensitive]`](annotations.md#sensitive) is not access control. The allow-list and the [row policies](policies.md) decide who may read a member. Marking it changes how its value travels: it never appears in a URL, where an access log would keep it, and a response that holds it is never stored.


## Layers

The layers are numbered by subject, and not by when they run. The diagram shows the order, with the layer each step belongs to. [Trusted queries](#trusted-queries) are off unless a host turns them on. The content-type check is covered under [Left to the host](#left-to-the-host):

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
    X -- "Past<br/>MaxResponseBytes<br/>layer 6" --> F
    X -- "Any failure, once<br/>the status is sent" --> T["A stream ends with<br/>an error marker, and<br/>a spilled response<br/>is cut short"]
    X --> OK["200 with the<br/>projected rows"]
```


### 1. Default-deny allow-list

A type is invisible unless it carries `[Queryable]`, `[QueryableView]`, `[QueryablePoco]` or `[QueryableComplex]`. A property is invisible if it carries `[QueryIgnore]`, has no public getter, or is not a scalar, a navigation to another opted-in type, or an opted-in collection.

Adding an entity to the `DbContext` does not expose it. **Adding a property to an exposed entity does.** This is the one case where the default is open, so review what is exposed whenever the model changes.

**Collections** stay invisible until the *member itself* carries `[QueryableCollection]`. An exposed collection can be used in three ways:

- **Aggregated.** `Any`, `All`, `Count`, `Sum`, `Average`, `Min` or `Max` runs as a subquery and returns one value.
- **Projected, as one list.** Each element is one value, or one object of the values its allow-list exposes. The object can read through the element's navigations, each under its own type's allow-list, row policy and masks, as far as `MaxNavigationDepth` allows. A list cannot hold another list, a subquery or a membership test, so the cost does not multiply. The page size does not limit how long the list is: only [`MaxResponseBytes`](server.md#response-size) does, and it is unset by default.
- **Flattened.** `SelectMany` replaces the rows with the elements.

The element type's own allow-list applies in all three, and so does its [row policy](#5-row-policies). A subquery cannot go inside another subquery. A membership test cannot go inside a subquery, or inside another membership test. A `[QueryableComplex]` type that carries a policy is refused at startup, since it has no source of its own for a policy to filter.

A collection of **values** uses the same opt-in and the same aggregates. Its element is read with the wire's `element` node, which is accepted **only** where the row being read is a scalar, so it can never name a whole entity. Such a collection cannot be flattened, because its elements have no members.

**An opt-in is not inherited.** A subclass of an exposed type stays invisible, rows and members alike, until it opts in itself. [`OfType`](querying.md#narrowing-to-a-derived-type) names its target as a string, which the server looks up in the allow-list and checks is derived from the type being queried. So it can only narrow, and never reach a base type or an unrelated source.

**A [row policy](policies.md) is inherited, [downwards only](policies.md#inheritance-runs-downwards-only).** A subclass cannot drop its base's policy, and where both have one, both apply. But a policy on a subclass does not filter the base source, which still returns those rows, with the base's members only. To restrict a hierarchy however it is reached, put the policy on the base. Startup refuses a policy that the base source lacks, unless `AllowUnpolicedBaseSourcesOf<T>()` or `AllowUnpolicedBaseSources` says that is intended.

**Complex types and JSON columns** stay invisible until they carry `[QueryableComplex]`, and then only their allow-listed members can be reached. A JSON array also needs `[QueryableCollection]` on the member. Exposing a complex type exposes nothing else: a type nested inside it has to opt in too, and a `[QueryIgnore]`d member stays unreadable even though EF still writes it to the JSON. Each step into one counts against `MaxNavigationDepth`. How EF stores the type makes no difference.


### 2. A closed AST

The wire format has no way to express an arbitrary method call, raw SQL, or a CLR type. Each part of its vocabulary is a fixed set:

- **Operators**, such as `where`, `orderBy` and `select`. See [Operators](wire-format.md#operators).
- **Expressions**, such as `member`, `const` and `binary`. See [Expressions](wire-format.md#expressions).
- **Functions.** A `call` names a value of the `KnownFunction` enum, never a method, and the number of arguments is checked. See [`call`](wire-format.md#call).
- **Types.** Where a request has to name a type, as `ofType` does, it sends the type's wire name, which is looked up in the allow-list.

The JSON is read strictly. An unknown operator, node, enum name or member, a duplicated property, or a null array element is refused with a `400` and never ignored. An enum sent as a number is read, and the validator then refuses any number the enum does not declare. [Serialization](wire-format.md#serialization) has the details.


### 3. Server-side revalidation

At startup the server builds the allow-list from the real model, whatever the client was generated against. `QueryValidator` then checks every request and rejects:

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

All of this happens **before** any expression is built or executed. A rejected query never reaches EF Core.

The [schema stamp](wire-format.md#schema-stamp) on a request is **not** a security input. An attacker can forge it or leave it out, and neither changes what a query may read. A stamp that differs from the server's only changes what the client is told:

- A rejection says that the client looks stale.
- A rejection or a `500` carries the code `StaleClient`, with the exceptions in [Every status](wire-format.md#every-status).
- A successful answer carries the table of [renamed enum values](wire-format.md#response), if there are any.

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

CLR types come from the server's schema, and never from the wire. A member name is looked up in the allow-list, and the property found there is the one used, so a string in a request cannot reach any other member.

Constants are the only values from the client that reach the database. Each is parsed into the **member's** type, not the type the request claims. An enum constant has to name a value the enum defines.

The parsed value is then sent as a **query parameter**, and never written into the SQL text. To keep it that way, `ExpressionBuilder` reads the value from a holder object, as C# does a captured variable. EF would write a bare `Expression.Constant` into the SQL. That is escaped, so it is not an injection, but each value would then compile and cache a plan of its own, which lets a hostile client flood the plan cache. Null is the exception, and is written as a literal.

A **collation** cannot be a parameter, so a request never carries one. The client asks only for a [case sensitivity](querying.md#case-sensitivity), and the server's configuration says which collation that is.


### 5. Row policies

An `IReturnablePolicy<T>` is applied to the source before any client operator, so client filters can<!-- include: policy-ordering. path: /docs/includes/policy-ordering.include.md -->
only narrow an already-authorized set.<!-- endInclude -->

The same policy applies however the rows are reached:

- **A [join](querying.md#joins), a set operation or a [membership test](querying.md#membership-of-another-source).** The second source's policy is applied **before** the two are combined.
- **A [reference navigation](policies.md#reached-through-a-navigation).** A hidden row reads as null, in a projection, an ordering, a key and, above all, a filter, which would otherwise reveal facts about rows the caller cannot see. The server translates each of these once at startup, and refuses to start if a policy does not work there, unless `ProbePoliciedNavigations` is cleared. The policy applies either way.
- **A [collection](annotations.md#collections).** An aggregate, a flatten and a projected list all see only the rows a direct query would return. That is the default, `DeniedCollectionMode.Hide`. With `Refuse`, exposing such a collection fails at startup, and with `Error`, a request that meets a hidden row fails.

After a flatten, the element's policies apply in place of the source's, so narrowing with `OfType` afterwards applies the derived type's policies too.

See [Row policies](policies.md), and [Which mechanism](policies.md#which-mechanism) for how policies, masks, query filters and capabilities differ.

#### Reporting a denial discloses that there was one

By default a denied row is hidden, which is the only response that gives nothing away. A policy can instead [fail the request](policies.md#what-a-denied-row-produces), with `DeniedRowMode.Error` or `DeniedCollectionMode.Error`. The failure is a `403` with a fixed message that names no source, member, row or policy.

**That still tells the caller that hidden rows matched the query.** By varying the query, the caller can work out what those rows are. Turn it on only where that is harmless, such as in an internal tool, and never where the existence of a row is the secret. A row that another policy already hid is not reported. Each refusal is audited as `Denied`, so they can be counted.

#### Cached decisions are server-held state

A [cached row policy](policies.md#when-the-decision-is-too-expensive-for-sql) decides outside the query, and caches the decision by policy, scope and row key. Three things follow:

- **The scope key must come from the authenticated principal**, through `context.Services`, and never from a request header. A caller that could choose it would be choosing its own permissions.
- **No row is served without a decision.** One that is new or changed is decided when it is first read. Decisions are made over the raw source, so one caller's view never ends up in a decision that others read.
- **A changed permission takes effect only when the host reports it**, with `InvalidateRows` or `InvalidateScope`. Those calls are part of the authorization, and not a cache optimization.

An [attachment](attachments.md#security) is fetched by its row's key and not by a query, so the allow-list does not cover it. Every source that exposes an `[Attachment]` therefore needs an `IAttachmentPolicy<T>`, or the server refuses to start. The source's row policies apply too, and a refusal looks like a row that does not exist. The policy asked is the one of the source the client names, so the server also refuses to start where [a base source](attachments.md#fetching-through-a-base-source) would skip a policy that a derived type declares.

#### Masked members

`[QueryIgnore]` hides a column from everyone. A [masked member](masking.md) is decided per caller and per row, by an `IMaskPolicy<T>`. Where the policy hides it, the member reads as null, a navigation as no row, and a collection as empty.

- **The mask applies everywhere the member is read**: in a filter, an ordering, a key, a membership test and an aggregate, as well as in a projection. A caller cannot find a masked value by filtering on guesses, because the filter reads the masked value too.
- **When in doubt, it hides.** A condition that the database cannot call true hides the member, and so does a mask whose policy cannot be asked.
- **Only the model can mark a member.** A host can change the policy, but cannot mask an unmarked member, because clients are generated to expect a null only on marked ones. A key, an attachment and a complex member cannot be masked. The server refuses to start if a marked member has no policy.

#### Query filters

An EF query filter applies wherever a query reads its type. A client can ask to [read past it](query-filters.md) with `IgnoreQueryFilters`, which is refused unless the host calls `AllowIgnoringQueryFilters`. The host names the filters that may be lifted, and **naming none allows all of them**. A name that no filter declares stops the server from starting. An `IQueryFilterPolicy` can decide which callers may lift them, and refuses the others with a `403`.

Lifting a filter does not lift anything else: row policies, masks and command policies still apply. So use a filter for rows that somebody may ask to see, and a policy for rows that no client may.

A command marked `IgnoreQueryFilters` finds its row past the same filters, and never past a policy.


### 6. Resource limits

[Limits](server.md#limits) lists every limit with its default. They bound what one request can ask for: how many rows, how long a path or a pipeline, how deep and how large an expression, how many subqueries, how many values in a `Contains`, and how wide a projection. They are checked during validation, so a request over one never reaches the database. The pipeline on the inner side of a join or a set operation is held to the same length.

Every limit but one is **per query**. `MaxBatchSize` is the other: a [batch](batching.md) carries many queries, and without it the rest would bound nothing. Each query in a batch is validated, filtered and audited as if it were sent alone.

Three more limits come from the host, and not from Scry:

- **The size of a request body** is limited by Kestrel's `MaxRequestBodySize`, 30 MB by default. A query is a few kilobytes, so put a much lower `RequestSizeLimit` on the builder that `MapScry` returns. It covers every endpoint mapped there, so leave room for [files](commands.md#limits-on-files) if the server takes them. This matters for `Contains`, whose values are read in full before `MaxInValues` counts them. Commands have a limit of their own, `MaxCommandBytes` (64 KB by default), plus whatever files the model allows. Files are read only once the command has been accepted, 16 KB at a time. Until then Kestrel buffers up to `MaxRequestBufferSize` for each connection, 1 MB by default.
- **JSON nesting** is limited to 64 levels by the JSON reader. Anything deeper is a `400`.
- **The length of a URL** is limited by Kestrel's `MaxRequestLineSize`, 8 KB by default, and by any proxy in front of it. `QueryUrlLimit` enforces nothing: it tells clients when to send a body instead. The request in a URL is compressed, so Scry stops decompressing at 64 KB of JSON and refuses anything longer.

[`ResponseSpillThreshold`](server.md#response-size) is not one of these limits. It decides when a response stops being held in memory, and rejects nothing. [`MaxResponseBytes`](server.md#response-size) is the one that limits the size of a response. It is unset by default, and it is the only limit that counts bytes and not rows or members.

Before lowering a limit, find out how close real traffic comes to it. [`LimitWatchFraction`](observability.md#watching-the-limits) reports the queries that come within a given fraction of one, and rejects nothing.


### 7. Contained errors

A query that cannot be answered gets one of three statuses. None of them tells the caller anything it could not already know:

- **`400`, for a request that is not valid.** The message names the property or the rule. Types are given their wire names, so a CLR name that the allow-list hides is never shown.
- **`403`, for a policy's refusal**: a row policy set to fail the request, or a [query-filter policy](query-filters.md). The message is fixed, and names no source, member, row or policy. A command's policy also refuses with a `403`, which carries whatever reason the policy chose to give.
- **`500`, for a query that fails while it executes**, with a fixed message.

The command, live-query and attachment endpoints have some statuses of their own, and a body of the wrong content type is a `415`. [Status codes](wire-format.md#status-codes) lists every status and `code`. A `code` says which of the responses it is, and never which member or rule was involved.

A query's `500` carries the fixed message `Query execution failed.`. Stack traces, SQL and EF Core messages are never returned to the client. The only variable part is the `code`.<!-- singleLineInclude: error-500-body. path: /docs/includes/error-500-body.include.md -->

A client can cause a `500` at will, by dividing by zero or converting text that is not a number, since validation checks the shape of a query and not its arithmetic. Nothing leaks, but a caller can push the [failure metric](observability.md) up, which matters where it feeds an alert.


## End to end

The generated client has no `Salary` member, so an attacker has to write the request by hand. The server rejects it:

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

A [live query](live-queries.md) is an ordinary request, answered more than once. Each answer comes from running the query again, through validation, the allow-list and the row policies, and is audited. An answer is never cached, and never shared between two subscriptions.

The server decides when to answer, and that must not give anything away either:

- **An answer is sent only if it changed.** A write the caller may not see does not change the rows it may see, so nothing is sent.
- **Heartbeats keep to a fixed clock.** A run that found nothing to send cannot delay one, so a late heartbeat is not a sign of a hidden write.
- **Change signals name entities, never rows.** Somebody who can write to a [backplane](live-queries.md#more-than-one-server) can make live queries run again, as often as the throttle allows, and nothing else.
- **A failure after the first answer** carries the same message an ordinary error response would.

A live query can outlast what it was authorized with:

- **The authorization.** A request is authorized once. Over HTTP, the server ends a stream at `SubscriptionLifetime`, or when the caller's ticket expires if that is sooner, and the client's new request is authorized again. Over a [hub](live-queries.md#over-signalr-instead-of-http) the client asks again on the same connection, which is not authenticated again. `MapScryHub` closes that connection when the ticket expires.
- **Scoped services.** A policy resolved from the request's services lives as long as the subscription, with anything it has cached. One that loads a caller's grants once sees a revoked grant only at the next connection, unless the host invalidates a [cached policy](policies.md), which runs the query again.
- **What the query does not read.** A policy that decides by a claim, the clock, or a list loaded in C# reads nothing the server can watch. A change to one is seen at the next poll, within `SubscriptionPollInterval` (thirty seconds by default), or never if that is null.

[What it costs, and what bounds it](live-queries.md#what-it-costs-and-what-bounds-it) lists the limits. They apply over any transport. A hub carries requests as strings that `ScryJson` reads, because its own serializer is not strict ([why](server.md#hosting-without-the-http-endpoint)).


## Commands

A [command](commands.md) is a write. It follows the same rules as a query, and these:

- **It is bound into the server's class.** Only the properties the server allows are set. An unknown member is refused, a `[CommandIgnore]` property is never read, enums are bound by name only, nesting depth is bounded, and a null is refused where the class does not allow one. Nothing the client says about its own class is trusted.
- **A row the caller may not act on looks like one that does not exist.** A missing row, a hidden row and a row the command's policy refuses all get the same `404`, so a caller probing keys learns nothing.
- **A reason says nothing a query would not.** A policy that gives reasons (`ICommandReasons`) answers with a `409` for a row the caller can read, whose `WhyNot*` member already shows the reason. A hidden row still gets the `404`. A reason is made of fixed text and, as a piece of a longer one, string members of the row itself, each read as a query would read it: allow-listed, masked, and recorded by the disclosure audit. It is never read through a navigation, and a mask cannot decide whether a row is refused.
- **The payload is decided on the server the caller reached, after the target.** So an `ICommandPayloadPolicy` never sees a row the caller may not act on, and a command on a bus has been decided before a worker gets it. Its refusal is a `403`.
- **A file is read last.** A command's [files](commands.md#files) are read by its handler alone, once every check has passed. Each is held to its size limit as it arrives, whatever length it claimed, and is never in memory whole. Its name and content type are only what the sender says. If any file does not arrive whole, the command fails, and nothing it left to be saved is kept. The bytes are in neither the audit trail nor the mailbox.
- **Every refusal comes before the handler.** So each is an ordinary status code, and nothing has run.
- **An outcome goes only to the caller that sent the command**, as `ScryOptions.Caller` names it. Anybody else who asks by its id gets the same answer as for an unknown one.
- **A mailbox belongs to a name.** [The command mailbox](command-mailbox.md) is read and acknowledged only under the name the command was sent under, and a caller with no name has none. So `ScryOptions.Caller` must name one person, the same on every device. Two people who share a name see each other's commands, keys and results. What a mailbox sends is recorded by the [disclosure audit](disclosure-audit.md) first.
- **`Can*` members are advisory.** They decide what a screen enables, and the server decides again on every command. A [capability](capabilities.md) that is not a command enforces nothing: whatever it allows has to be checked where it happens.
- **Commands are off by default.** With `MaxPendingCommands` at zero no command route is mapped. With it set, the server refuses to start while any command is not handled anywhere.
- **A handler's failure is contained.** The caller sees only the message of a `ScryCommandException`. Any other exception is `Command execution failed.`, and the real one goes to the audit trail.
- **The read-only switch tells every caller the same.** A [read-only server](command-policies.md#a-server-that-takes-no-commands) refuses a command before it looks at the caller or the payload. It stops commands only, and not queries.
- **An error names only what the sender set.** A [command's error](command-policies.md#saying-what-was-wrong) that names anything else is reported as the fixed failure. Validators run only once the caller and the payload have been allowed, so one that reads the database cannot tell a refused caller whether a name is taken.

**A hub that authenticates by cookie needs care.** A write over SignalR has no content-type check, and a WebSocket is not subject to CORS. Keep the cookie at `SameSite=Lax` or `Strict`, or check the handshake's `Origin`. A bearer token is not exposed. See [Writes over a hub](live-queries.md#writes-over-a-hub).


## AI agents over MCP

An agent connected through [MCP](mcp.md) is one more hostile client, and gets no extra trust for acting for a user: anything it has read can steer what it sends. Its tools go through the same `ScryProcessor` as every other request.

- **Off by default.** With `ScryOptions.Mcp` at `Off`, no route is mapped. `Read` serves the schema and queries, and neither registers nor describes anything that writes. `ReadWrite` adds commands.
- **The wire format, read strictly.** A query arrives as JSON, and goes through the same reader, validator and allow-list as any other.
- **No code is run.** The server accepts no C#, so an agent's code never runs in it.
- **The caller is the request's user.** Each tool call is an HTTP request of its own. Authentication, policies and `ScryOptions.Caller` see the same user they would over `MapScry`.
- **A rejected query says what was wrong with it**, so that the agent can correct itself. Any other failure gets the fixed text.

Put authorization on the endpoint, and prefer a bearer token to a cookie. A row policy that scopes by the authenticated principal then scopes the agent too.


## Trusted queries

The layers above decide what a query may read. They do not stop a caller from writing a query of its own. [Trusted queries](trusted-queries.md) do: the server answers only what the host's own clients were built to ask. They are off until a host names a list.

**What the list closes:**

- **A member that no client reads or filters on is out of reach**, even if the allow-list exposes it by mistake.
- **A query that no client asks is never run**, such as one that joins two large tables.
- **A refused caller learns only that it was refused.** The message is fixed in every environment, and what was unknown goes to the audit entry alone.

**What it does not:**

- **It is not authorization.** Every value is the caller's, so `Where(_ => _.TenantId == tenant)` can be sent with another tenant, and every filter can be left out. Which rows a caller may have is still decided by a [row policy](#5-row-policies).
- **It does not say who is asking.** Anyone who can reach the endpoint can send a listed query.
- **It does not stop guessing.** Where a client filters on a member, a caller can find its values by asking again and again.
- **It does not bound cost.** A listed query can be sent too often, or with the value that makes it slowest. Rate limits and a command timeout stay [the host's](#left-to-the-host).

**How it holds:**

- **It stands beside the validator, and never replaces it.** A listed query still meets the allow-list, the limits, the policies and the masks. A fault in the list can refuse too much, and cannot answer what should be refused.
- **Every query is checked**: each entry of a batch, each run of a live query, a stream, a hub call, the SQL preview. A `304` is given without reading the query, so a hash of the list is [part of its tag](caching.md#what-identifies-a-response).
- **Queries are compared whole**, by their text with the values taken out, and not by a hash, which an attacker could try to match.
- **The size of a request is checked first**, so refusing a very large one costs little more than reading it did.
- **The list is never learned from traffic.** Only a test can write one. A file recorded by a running server is refused at startup.
- **The stamp makes no difference.** A query on any release's list is answered, whatever stamp it came with.

The list is not a secret, since it only says what is in the client's code. Review a line added to it as carefully as an annotation: it is a question that anyone may ask from then on.


## The disclosure audit

The [disclosure audit](disclosure-audit.md) records what was sent to each caller, where the audit hook records what was asked for. It is off until a host gives it somewhere to record.

**The record is the most sensitive data the host stores.** It holds every row sent to every caller, kept after the rows themselves are gone, and indexed by the questions an attacker would ask.

- **Nothing is sent that is not recorded.** An answer is sent only once its record has been accepted. If the store refuses the record, the answer is not sent. A record can exist for an answer that never arrived, but never the other way round.
- **It records what was sent, not what was asked for.** A row that a policy hid, or a member that the allow-list hides, is never in it. The one addition is each row's key, which makes it possible to answer "who received this row". The key is not sent to the client.
- **Every answer has a named receiver.** Without one, the answer is refused. The name comes from `ScryOptions.Caller`, which must read the authenticated principal. A caller that could name itself could be recorded as anybody.
- **No answer is reused unchecked.** A recorded response is `no-store`, unless the caller can ask whether it is still current. Then it is `private, no-cache`, and each time the server says that a copy is still current, that is recorded too.
- **Reading the record is recorded.** Every question put to the [disclosure explorer](disclosure-audit.md#the-disclosure-explorer) is recorded before it is answered, and a reviewer who opens an answer counts among those who received its rows.
- **The explorer is closed until opened.** By default it is mapped only in Development, and answers `404` where its guard refuses. Exporting has a guard of its own, and erasing is off until a host turns it on. Its page calls only its own origin and cannot be framed. It sends questions in request bodies, so keys and names never reach an access log.

What the audit leaves to the host:

- **Protecting the store.** The tables, the content, and a journal's directory (where content is unencrypted until it is shipped) need at least as much protection as the data they describe. Where another process moves the batches on, the login that serves queries needs only to insert into the outbox.
- **Who may read it.** The explorer has guards but no roles. Put `RequireAuthorization` on what `MapScryDisclosureExplorer` returns, and read the reviewer from the authenticated principal.
- **What is left out.** `Exclude<T>` leaves out a source, or some of its members. An answer that reads nothing else is sent unrecorded, and may be cached. Any other answer is recorded, with a marker in place of each value left out, so the record still says who was sent them. A member of a row's key, and the one named as its version, cannot be left out.
- **Retention and erasure.** The in-memory store keeps everything until it is erased. The SQL Server store drops its oldest segment where `Keep` is set, and a host that needs a copy has to make one. Erasing a row removes its content, but keeps the fact that it was sent, to whom and when: row keys and caller names remain. With an `AddressKey` set, an address left in the record cannot be confirmed by guessing.
- **Evidence that the record is unchanged.** The store keeps a chain of hashes, in an append-only ledger table where the database has them. By default the record itself is in plain tables, so the chain reveals a changed row but does not prevent the change. `LedgerScope = Record` keeps the whole record in ledger tables, where the database refuses any change, and none of it can ever be dropped. Neither shows that the end of the chain was cut off, unless its head is kept somewhere else.
- **Caches above Scry.** A host that widens `Cache-Control`, or puts an output cache in front of the endpoint, serves answers that nothing recorded.


## What Scry does not do

Some protections are the host's to provide, and some inputs are never trusted.


### Left to the host

**Authentication and authorization.** Scry has no notion of a user. Put it on the endpoint:

<!-- snippet: requireAuthorization -->
<a id='snippet-requireAuthorization'></a>
```cs
app.MapScry("/api/query").RequireAuthorization("Reader");
```
<sup><a href='/IntegrationTests/SubscriptionHttpTests.cs#L822-L824' title='Snippet source file'>snippet source</a> | <a href='#snippet-requireAuthorization' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**Rate limiting and cost control.** The limits bound the *shape* of a query, not its cost. An allowed query over a large unindexed table is still expensive, and `MaxPageSize` does nothing to a query that asks for no `Take` or page. Apply ASP.NET Core rate limiting and a command timeout. Rate limiting counts a [live query](live-queries.md) as one request, however often it runs. `MaxSubscriptions` and `SubscriptionThrottle` bound that load instead.

**Slow readers.** A response larger than [`ResponseSpillThreshold`](server.md#response-size) is written as it is read, so it holds a connection *and* a database read open for as long as the client takes. `…/stream` always does. `MapScry` maps every endpoint on one builder, so a protection put there covers them all. Raise the threshold to hold larger responses whole, at the cost of memory, and set [`MaxResponseBytes`](server.md#response-size) to bound how large any response can be.

**Retrying, ordering or deduplicating commands.** A command whose outcome is `Unknown` may have run, and commands on a bus arrive in any order. A command that must not run twice needs a [handler that guards against it](commands.md#idempotent-handlers).

**Auditing.** Nothing is recorded by default. Register an [`IScryAuditor`](observability.md#the-audit-hook) to hear of every query with its outcome, use the [traces and metrics](observability.md), and alert on rejections. To record what was sent, turn on the [disclosure audit](#the-disclosure-audit).

**CORS, CSRF, TLS.** These are ordinary ASP.NET Core concerns. The endpoints do one thing themselves: they refuse a body that is not `application/json`, or `multipart/mixed` for a command with files, with a `415`. An HTML form can send neither, so a cross-site page cannot use one to run a `POST` query or a command, or to fetch an [attachment](attachments.md#security), with the browser's credentials.

**The [`GET` form](caching.md) of a query has no such check.** A cross-site page can make the browser request a query URL, or a [batch](batching.md) of up to `MaxBatchSize` queries, with the browser's cookies. The page cannot read the answer, but the query still runs, and is audited and recorded as the caller's. A host that authenticates by cookie should keep the cookie at `SameSite=Strict`, use a bearer token instead, or set `QueryUrlLimit = 0`, which maps no `GET` route.

**Caching an [attachment](attachments.md), or serving ranges of one.** Every fetch is authorized afresh, and there is no `ETag`, `Cache-Control` or `Range` support, because a policy never sees a fetch that a cache answers.


### Never trusted or widened

**A request header.** The client chooses every header it sends, [per query](querying.md#headers) or otherwise. A policy that scopes rows by `X-Tenant` scopes nothing, because an attacker can send a different one. Use headers as hints, such as a correlation id. Identity and tenancy come from the authenticated principal, through `context.Services`.

**[Binary transfer](wire-format.md#binary-transfer).** `[BinaryTransfer]` changes how a `byte[]` is encoded in the response, and nothing about what a request may ask for. Validation, policies and limits are the same. The client bounds the headers it reads, so a misbehaving server cannot make it buffer without end.


## Review checklist

- [ ] Every `[Queryable]` type is meant to be client-readable, and its exposed properties have been reviewed.
- [ ] Sensitive columns carry `[QueryIgnore]`, including newly added ones.
- [ ] Multi-tenant sources have a row policy.
- [ ] A column only some callers may read is `[Masked]`, with a policy that decides by the authenticated principal.
- [ ] Every filter that decides who may read a row, such as a tenant filter, is left out of the names given to `AllowIgnoringQueryFilters`, or is a row policy instead. Naming none lifts every filter.
- [ ] A policy meant to cover a hierarchy is on the base. `AllowUnpolicedBaseSources` is off, and every type given to `AllowUnpolicedBaseSourcesOf<T>()` is one whose rows may be read through its base.
- [ ] Every `[Attachment]` has a policy that authorizes the caller, and does not only return true. Every type given to `AllowBaseAttachmentPolicyFor<T>()` is one whose attachments may be fetched by its base's policy alone.
- [ ] No row policy, and no cached policy's `ScopeKey`, reads a request header.
- [ ] `DeniedRowMode.Error` is set only where revealing that hidden rows exist is acceptable.
- [ ] Every `[QueryableCollection]` of a policied type is one whose aggregates are meant to be answerable at all.
- [ ] Every grant change that affects a cached row policy calls `InvalidateRows` or `InvalidateScope`. Nothing else can detect it.
- [ ] Where conditional requests are on, everything a cached policy's decisions depend on is in `CacheScope`. Invalidating the policy does not change an `ETag`, so a caller holding one gets a `304` for rows it has lost access to.
- [ ] The query endpoint requires authentication and authorization.
- [ ] A query endpoint that authenticates by cookie keeps it at `SameSite=Strict`, or maps no `GET` route (`QueryUrlLimit = 0`).
- [ ] `MaxPageSize` matches what the UI needs.
- [ ] A `RequestSizeLimit` far below Kestrel's 30 MB default is on the builder that `MapScry` returns.
- [ ] `MaxResponseBytes` is set where a source exposes large values, such as a `varbinary(max)`, a long text or a projected collection.
- [ ] The [explorer](explorer.md) is unmapped in production, or behind a real guard.
- [ ] If the explorer is open to anyone in production, its [SQL preview](explorer.md#sql-preview) is off. The SQL shows real table and column names, and the shape of every row policy.
- [ ] Rate limiting and a database command timeout are configured.
- [ ] Where [trusted queries](trusted-queries.md) are on, `ReportOnly` is off in production, every line added to the list was reviewed, and no row is kept from a caller by a filter in the client.
- [ ] Where live queries or commands are on, `Caller` reads the authenticated principal, never a header. A caller that names itself could ask for another caller's command outcome.
- [ ] Commands are on (`MaxPendingCommands`) only on the servers meant to accept writes.
- [ ] Every targeted command has a policy that decides its rows for the caller, and does not only return true.
- [ ] A SignalR hub that carries commands and authenticates by cookie keeps that cookie at `SameSite=Lax` or `Strict`, or checks the handshake's `Origin`.
- [ ] A SignalR hub that serves live queries is mapped with `MapScryHub`, not `MapHub`, and reached with a ticket that expires (`ExpiresUtc`). That expiry is the only time a hub caller is authenticated again.
- [ ] Where a row policy decides by something the query does not read, such as a claim or the clock, `SubscriptionPollInterval` is no longer than a revoked permission may be allowed to last.
- [ ] Where the [disclosure audit](disclosure-audit.md) is on, its store is protected at least as well as the data it records, is backed up, and is kept for a period somebody decided on.
- [ ] The [disclosure explorer](disclosure-audit.md#the-disclosure-explorer) is unmapped, or behind `RequireAuthorization` and a real guard. Its reviewer is read from the authenticated principal, and exporting and erasing are open only to those allowed to do each.
- [ ] Nothing above the endpoint caches a recorded response or widens its `Cache-Control`.
- [ ] Every source with no key was given one with `Key<T>` on purpose, or marked with `Unkeyed<T>` in the knowledge that the record cannot then say who received a given row.
- [ ] A row key or a caller name that is personal data, such as an email address, is avoided or pseudonymised before it reaches the record. The record keeps both after an erasure.
