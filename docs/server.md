# Server

`Scry.Server` validates an incoming query AST against the allow-list, rebinds it onto the real EF Core entity types, applies row policies, executes it against a `DbContext`, and returns the projected rows.


## Registration

<!-- snippet: serverRegistration -->
<a id='snippet-serverRegistration'></a>
```cs
services
    .AddScry<SampleContext>(_ =>
    {
        // Holiday is a [QueryablePoco]: it has no table, so the server supplies its rows. Every
        // [QueryablePoco] type must be registered here or AddScry throws at startup.
        _.AddPocoSource(_ => Holiday.Seed());
        // Department.Handbook and Employee.Photo are [Attachment]s, and one exposed without a
        // check is a startup failure. Registered here rather than by [AttachmentWith] because
        // the model project references the annotations alone and has no server type to name.
        _.AddAttachmentPolicy<Department, HandbookPolicy>();
        _.AddAttachmentPolicy<Employee, PhotoPolicy>();
        _.MaxPageSize = 200;

        // A row policy whose decision is too slow to run per row in SQL, so it runs in C# and
        // the server remembers what it answered. Revision is what tells it a row has changed
        // and needs deciding again — see /docs/policies.md and the /permissions page.
        _.AddCachedPolicy<Order, long, RegionAccessPolicy>(_ => _.Revision);

        // Repeat a query while nothing has been written and the answer is a 304 rather than a
        // re-execution. Optional, and off until a freshness source says how to tell — see
        // /docs/caching.md.
        _.UseDeltaFreshness<SampleContext>();

        // What a cached response belongs to. This server has sources whose answers depend on
        // who asked — the row policy above, and Department.Handbook's attachment check — and
        // MapScry refuses to start without this. The sample has no sign-in, so the caller
        // half is a constant; a real app returns its tenant or its principal, and a client
        // signing in as someone else is then never handed the previous one's rows.
        //
        // The grants version is the other half, and is the part worth copying. A response
        // varies by what the caller is allowed to see, and QueryFreshness only watches the
        // database — so a grant changing outside it would move nothing, and a cache holding
        // the old rows would go on answering with rows the caller has since lost.
        _.CacheScope = _ => $"sample-{_.RequestServices.GetRequiredService<RegionGrants>().Version}";

        // Live queries: the /live pages. Off until a server says how many it will hold open,
        // which is also what maps the route — see /docs/live-queries.md.
        _.MaxSubscriptions = 100;

        // The interceptor above reports this server's own saves, at once and by entity. This
        // watches the database's change marker for everything it cannot see: a bulk update,
        // another node, a script run by hand.
        _.UseDeltaChanges<SampleContext>();

        // Commands: the /commands page and the /live pages' Reprice. Off until a server says
        // how many it will have in flight, which is also what maps the routes — see
        // /docs/commands.md.
        _.UseSampleCommands();

        // An AI agent's way in: the schema, queries and commands over MCP, at /mcp. Off
        // until a server says what an agent may do — see /docs/mcp.md.
        _.Mcp = ScryMcpAccess.ReadWrite;
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L59-L119' title='Snippet source file'>snippet source</a> | <a href='#snippet-serverRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`AddPocoSource` registers the data for a `[QueryablePoco]` type — see [POCO sources](#poco-sources) below. `MaxPageSize` is one of the [limits](#options).

`AddScry<TContext>`:

- Scans the model assembly for types carrying `[Queryable]`, `[QueryableView]`, or `[QueryablePoco]`. The model assembly is `typeof(TContext).Assembly`, unless `options.ModelAssembly` names another. A host sets that option when its model ships as a package and it declares the context itself ([The model as a package](model-package.md#the-server)).
- Builds the allow-list schema **once**, at registration time.
- Registers the `ScryOptions` and a `ScryProcessor` as singletons.

The `DbContext` itself is resolved per request from DI, so the usual `AddDbContext` scoping applies.

These failures are reported at startup, not on the first request:

- A model assembly with nothing opted in. Without this check, a server reading the wrong assembly would serve no sources at all.
- A `[QueryablePoco]` type with no registered data.
- Two sources resolving to the same name.
- An opted-in entity or view type that the context does not map. `MapScry` checks every source against the model, because otherwise introspection would advertise a source on which every query fails. Where one model assembly serves several contexts, set `options.AllowUnmappedSources`. A query naming a source this context lacks is then rejected as unknown rather than failing.
- A row, attachment, or cached policy that neither DI nor a parameterless constructor can build.


## Mapping the endpoint

<!-- snippet: mapScry -->
<a id='snippet-mapScry'></a>
```cs
app.MapScry("/api/query");
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L140-L142' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapScry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The one call maps up to seven routes:

| Route | Method | Request | Response |
| --- | --- | --- | --- |
| the pattern given | `GET` or `POST` | [`QueryRequest`](wire-format.md), [in the URL](wire-format.md#the-url-form) or in the body | one `QueryResponse` |
| `…/stream` | `POST` | the same `QueryRequest` | [newline-delimited rows](wire-format.md#streamed-results), for [`ToAsyncEnumerable`](querying.md#streaming-rows) |
| `…/batch` | `POST` | [`QueryBatchRequest`](wire-format.md#batched-queries) | one result per entry, for [batching](batching.md) |
| `…/subscribe` | `POST` | the same `QueryRequest` | [server-sent events](wire-format.md#live-queries), each a whole `QueryResponse`, for [live queries](live-queries.md) — mapped only where `MaxSubscriptions` is set |
| `…/command` | `POST` | [`CommandRequest`](wire-format.md#commands) | the command's receipt, or a stream of receipts for a command that takes longer, for [commands](commands.md) — mapped only where `MaxPendingCommands` is set |
| `…/command/{id}` | `GET` | the command's id | the same response again, for the caller that sent the command |
| `…/capabilities` | `GET` | nothing | the commands this caller may send, and the [capabilities](capabilities.md) it has — mapped only where `MaxPendingCommands` is set or the model declares a capability |

(Plus `…/attachment`, which [attachments](attachments.md) covers. It is mapped here so that the same authorization convention applies to it.)

The query pattern handles both methods with the same handler. A `GET` carries the request base64url-encoded in a `q` parameter instead of in a body, and everything after that (validation, the allow-list, policies, shaping) is identical. Clients use `GET` by default, because a response identified by a URL can be cached and revalidated by existing infrastructure, which a `POST` response never can; see [Caching](caching.md).

Setting [`QueryUrlLimit`](#options) to `0` maps no `GET` route at all, and routing then rejects a `GET` with a `405` naming `POST`. A client learns the limit from every response and stops sending URLs once it is `0`. So it can get the `405` only before then: on its first queries, or after the limit is lowered while it is running.

The routes are mapped together deliberately. Streaming reads the same query surface a row at a time, and batching sends several of its queries at once. Neither widens what can be queried, so turning them on separately would only invite deployments where one route is protected and the others are not. `MapScry` returns an `IEndpointConventionBuilder` covering **every** route it mapped, so the usual conventions are applied once:

```cs
app.MapScry("/api/query")
    .RequireAuthorization()
    .RequireCors("client");
```

Authentication and authorization are **not** Scry's job — put them on the endpoint. See [Security model](security.md).


## Options

[Commands](commands.md#turning-commands-on) have their own options: `MaxPendingCommands`, which turns them on, and next to it the per-caller limit, the sync window, retention and the body limit.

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

Every limit except `MaxStreamRows` is enforced during validation, before any expression is rebound or executed. `MaxStreamRows` is enforced while the stream is written.

| Option | Default | Rejects |
| --- | --- | --- |
| `MaxPageSize` | 1000 | `Take n` where `n` exceeds it. Note this caps an explicit `Take`; it does not implicitly page an unbounded query. |
| `MaxNavigationDepth` | 4 | Member paths longer than the limit, and projection nesting deeper than it. |
| `MaxPipelineLength` | 32 | Pipelines with more operators than the limit, including the pipeline a [join](querying.md#joins)'s inner side or a set operand carries. |
| `MaxExpressionDepth` | 32 | Predicate/expression trees nested deeper than the limit. |
| `MaxExpressionNodes` | 4096 | A request carrying more expression nodes than the limit, counted across every predicate, key, selector and projection in it. |
| `MaxCorrelatedSubqueries` | 64 | A request carrying more correlated subqueries than the limit: every question about a collection, and every membership test against another source. |
| `MaxProjectionMembers` | 256 | A `Select` naming more members than the limit, nested members counted, and a join projecting more. A query writing no `Select` is unaffected. |
| `MaxInValues` | 1000 | `Contains` over a client-supplied set larger than the limit. Bounds the SQL `IN` list a single request can build. |
| `MaxBatchSize` | 20 | A [batch](batching.md) carrying more queries than the limit. The batch is rejected whole, before any entry runs. Every other limit is per query, so this is what stops one request from costing an arbitrary number of queries. |
| `MaxStreamRows` | unset | Nothing by default. Set it to cap a [streamed](querying.md#streaming-rows) result; a stream that reaches it ends with an error marker rather than a short result. Like `MaxPageSize`, it does not implicitly bound an unbounded query; it bounds only a query that is streamed. |

`MaxCachedPolicyKeys` is a related option, but it does not limit anything in the client's request. It bounds how many rows a [cached row policy](policies.md#when-the-decision-is-too-expensive-for-sql) may allow one caller before a query is refused rather than run. Every allowed key is sent to the database with each query, so with this set, an allow-list that has quietly grown without bound produces an error message rather than a slow query. Unset by default.

`CaseSensitiveCollation` and `CaseInsensitiveCollation` are capabilities, not limits. Both default to null, which rejects any request for that case sensitivity. Set them to collations the database has (`Latin1_General_CS_AS`, `Latin1_General_CI_AS` on SQL Server) to enable [case-sensitive matching](querying.md#operators-1). They are server settings because a collation is written into the SQL text rather than passed as a parameter. Accepting one from a request would be the only place an attacker-supplied string reached SQL as anything but a parameter.

Treat them like a connection string: **trusted configuration, never a value taken from a request** or from anywhere a caller can influence. A request cannot carry a collation: the wire names a case sensitivity, and the server looks up the collation string here. So the only remaining risk is a deployment that sets the option from a source it does not control. Both are checked at startup and must be plain names (letters, digits, underscores). A provider does quote the name as well, but a provider can override that behaviour, so it is not a guarantee.

Applying a collation also stops an index from being used. `WHERE col COLLATE X = @p` is not SARGable, so an index built under the column's own collation cannot be seeked, and the query falls back to a scan. Where a whole column should always be matched one way, setting the **column's** collation is faster and simpler than requesting it per query.


### Response size

`ResponseSpillThreshold` is not one of the limits above: crossing it rejects nothing and limits nothing a client may request. It is the size in bytes above which a response is not held in memory whole. `MaxResponseBytes` is the related limit: the most a response may carry at all.

| Option | Default | Does |
| --- | --- | --- |
| `ResponseSpillThreshold` | 65536 (64 KB) | Under it, a response is sent as one body with a `Content-Length`. Over it, the response is sent as it is written, so memory use is bounded by the threshold rather than by the size of the result. Zero holds every response whole. |
| `MaxResponseBytes` | unset | Nothing by default. Set it to cap the size of one response: its JSON and its [binary transfer](wire-format.md#binary-transfer) parts together, counted as they are written. |

`MaxPageSize` and `MaxProjectionMembers` limit how many rows and members a query requests, not how large each value is, so a thousand rows of `varbinary(max)` pass both. `MaxResponseBytes` limits their total size. What happens when a response reaches it depends on what has already been sent:

- **Held whole** (under the threshold, or carrying binary parts, which are always held whole): the response is refused with a `400` that says why. A result with binary parts costs the server the most to hold, and it is also the one that can always be refused cleanly.
- **Past the threshold:** the status has already been sent, so the response is truncated, as with any failure partway through a response.
- **A stream** ends with an error marker, as it does when it reaches `MaxStreamRows`.
- **A batch** counts the size of its entries, not the envelope around them. The entry that would cross the limit is refused, as that entry's own result. The entries before it are still answered, and the budget it would have used remains available to the entries after it.

It limits the total that accumulates, not the size of a single value: the database returns a column whole, so a single value is already in memory before it can be measured. It applies to the HTTP endpoints, the SignalR hub and MCP. A live query's answer is limited by [`MaxSubscriptionBytes`](live-queries.md) instead. The `ScryProcessor` overloads that return a result as objects leave serializing it to their caller.

Under the threshold, nothing is sent until the whole envelope is complete, so a failure partway through reading the rows still returns a `400` or a `500` with a body. Past the threshold, the status has already been sent, so a failure can only truncate the response. A reader can always tell a truncated response from a complete one; see [Wire format](wire-format.md#response) for why.

A result carrying [binary transfer](wire-format.md#binary-transfer) values is always held whole, whatever the threshold, because its raw parts have to come before the JSON that references them. For a single query, the projection plan decides this before the first row is read. A batch commits to one framing before its first entry runs, so it uses a coarser rule: if the model has any `[BinaryTransfer]` member anywhere, every batch is held whole.

Past the threshold, an unbounded `ToListAsync` is not held in memory twice, as rows and as bytes. The cost is that such a response keeps a connection and its database read open for as long as the client takes to read it. `…/stream` has the same exposure, and it is the reason `MaxStreamRows` exists.


## POCO sources

A `[QueryablePoco]` type is not in the EF model, so the server supplies its data.

Fixed collection:

<!-- snippet: pocoSourceItems -->
<a id='snippet-pocoSourceItems'></a>
```cs
options.AddPocoSource(PublicHoliday.SeedWithPublic());
```
<sup><a href='/src/Scry.Tests/PocoHierarchyTests.cs#L93-L95' title='Snippet source file'>snippet source</a> | <a href='#snippet-pocoSourceItems' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Resolved per request from the service provider:

<!-- snippet: pocoSourceFromServices -->
<a id='snippet-pocoSourceFromServices'></a>
```cs
options.AddPocoSource<Holiday>(services =>
    services.GetRequiredService<HolidayCalendar>().Current());
```
<sup><a href='/src/Scry.Tests/PolicyServiceTests.cs#L42-L45' title='Snippet source file'>snippet source</a> | <a href='#snippet-pocoSourceFromServices' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A POCO hierarchy is one collection of rows. A `[QueryablePoco]` derived from a registered one needs no registration of its own. It reads the rows of its nearest registered base, narrowed by type, which is exactly what `OfType` on the base reads. So a row policy on the base reaches the derived source either way. The server refuses to start only for a hierarchy with no registered type in it.

A factory is given the request's services and may return different rows for different callers, so a source registered this way counts as one whose rows depend on the caller. With [`QueryFreshness`](caching.md) set, `MapScry` refuses to start until `CacheScope` defines who a cached response belongs to. Register data that is the same for every caller as the collection itself, which does not depend on the caller.

The registered sequence is wrapped with `AsQueryable()`, so the pipeline runs in memory over LINQ to<!-- include: poco-in-memory. path: /docs/includes/poco-in-memory.include.md -->
Objects, with the same validation, shaping, and limits as a database source. Text operations run
ordinally there: prefix and suffix tests, searches, case conversion, three-way comparison, and text
that is ordered, sought past by a cursor, or aggregated by `Min`, `Max` or a string join. So, as with a
database source, the answer does not depend on the request's culture.<!-- endInclude -->


## Row policies

<!-- snippet: addPolicy -->
<a id='snippet-addPolicy'></a>
```cs
var response = Processor(_ => _.AddPolicy<Employee, ActiveOnlyPolicy>()).Execute(request, context);
```
<sup><a href='/src/Scry.Tests/ExecutionTests.cs#L192-L194' title='Snippet source file'>snippet source</a> | <a href='#snippet-addPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An `IReturnablePolicy<T>` is applied to the source before any client operator, so client filters can<!-- include: policy-ordering. path: /docs/includes/policy-ordering.include.md -->
only narrow an already-authorized set.<!-- endInclude -->

It overrides `[ReturnableWith]` on the same type. See [Row policies](policies.md).


## Hosting without the HTTP endpoint

`ScryProcessor` is the programmatic entry point that `MapScry` wraps. Use it directly for a different transport (SignalR, gRPC, a message queue) or in tests. `ScryProcessor.Create<TContext>` takes the same configuration delegate as `AddScry`:

<!-- snippet: processorCreate -->
<a id='snippet-processorCreate'></a>
```cs
public static ScryProcessor Instance { get; } = ScryProcessor.Create<TestContext>(
    options => options.AddPocoSource<Holiday>(_ => Holiday.Seed()));
```
<sup><a href='/src/Scry.Tests/SharedProcessor.cs#L9-L12' title='Snippet source file'>snippet source</a> | <a href='#snippet-processorCreate' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Execute a request against any `DbContext` instance:

<!-- snippet: processorExecute -->
<a id='snippet-processorExecute'></a>
```cs
var response = SharedProcessor.Instance.Execute(request, context);
```
<sup><a href='/src/Scry.Tests/EnumAliasTests.cs#L31-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-processorExecute' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

There are three `Execute` overloads: one that takes an `IServiceProvider` (used to resolve policies); one without it, which creates policies through their parameterless constructor; and one that also takes a request and a response `IHeaderDictionary`. This test passes an empty service provider, and a request header that its policy reads:

<!-- snippet: executeWithHeaders -->
<a id='snippet-executeWithHeaders'></a>
```cs
var requestHeaders = new HeaderDictionary {["X-Department"] = "Sales"};
var responseHeaders = new HeaderDictionary();

var response = Processor().Execute(
    request,
    context,
    EmptyProvider.Instance,
    requestHeaders,
    responseHeaders);
```
<sup><a href='/src/Scry.Tests/HeaderTests.cs#L173-L183' title='Snippet source file'>snippet source</a> | <a href='#snippet-executeWithHeaders' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

[Row policies](policies.md#reading-and-writing-headers) see these as `ScryPolicyContext.RequestHeaders` and `ResponseHeaders`. `MapScry` passes the live `HttpContext` dictionaries. A custom transport passes whatever headers it has, or none: the shorter overloads pass empty dictionaries, so a policy that reads a header outside the HTTP endpoint gets nothing rather than failing. `Stream` takes the same pair.

This is the only way to pass headers, because they are not part of the [wire request](wire-format.md). So the client's [per-query header operators](querying.md#headers) work only over HTTP. A query that uses them and is sent through a custom transport delegate is refused, rather than having its headers dropped.

`processor.Subscribe(request, dbContext, services, …)` is the [live query](live-queries.md) form. It returns an `IAsyncEnumerable<QueryResponse>` that a server-streaming call can return as it is. The limits on how many live queries may be open are enforced there, so every transport gets them.

`processor.SendCommand(request, dbContext, services, requestHeaders, caller)` is the [command](commands.md) form. It validates, authorizes, checks the target and the limits, dispatches, and yields the receipts: either the final one alone, or a pending one followed by the final one. Each refusal throws before anything is dispatched. `Receipt(id, services, caller)` fetches a receipt again, and `Capabilities(...)` returns the commands a caller may send and the [capabilities](capabilities.md) it has. A dispatcher calls `CompleteCommand` or `FailCommand` when the other end reports how a command ended.

A transport that carries requests across a process boundary passes the bytes it received to `ScryJson.DeserializeRequest`, rather than binding a `QueryRequest` with its own serializer. The settings that make the wire format fail closed (refusing an unknown member, a duplicated property, or a null array element) are in `ScryJson.Options`, not on the types. Such a transport also calls `processor.EnsureReady(services)` once at startup, which runs every check that `MapScry` runs. [Scry.Server.SignalR](live-queries.md#over-signalr-instead-of-http) is a transport built this way.

`processor.Describe()` returns the [introspection](explorer.md#introspection) contract. `app.WriteScryDescription(path)` writes it to a file when the host starts, in Development. The `Scry.Describe` tool writes the same description from the model DLL as a build step, without starting a host, so a client can be generated at build time rather than from a running server; see [TypeScript](typescript.md#generating-the-model).

Because `ScryClient` takes any transport delegate, the same processor also supports an in-process client: the whole pipeline, from LINQ to rows, with no web host:

<!-- snippet: inProcessClient -->
<a id='snippet-inProcessClient'></a>
```cs
static ScryClient ClientFor(TestContext context) =>
    new((request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context)));
```
<sup><a href='/src/Scry.Tests/ClientRoundTripTests.cs#L604-L607' title='Snippet source file'>snippet source</a> | <a href='#snippet-inProcessClient' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Execution pipeline

For each request the server, in order:

1. **Validates** the whole AST against the schema and the limits. Any violation throws `ScryValidationException` and nothing else runs.
2. **Resolves** the source — `DbContext.Set<T>()` for entities and views, the registered factory for POCOs.
3. **Applies the row policy**, if the source has one.
4. **Rebinds** each operator onto real CLR expression trees over the entity type. CLR types come only from the schema, never from the wire.
5. **Executes** through the underlying provider — EF Core translates to SQL for entities and views.
6. **Shapes** the result: a `Select` to `object[]` of the requested leaves, folded back into (possibly nested) JSON objects using the projection plan.

The same steps, with the response each failure gets (see [Error handling](#error-handling)):

```mermaid
flowchart TD
    R[A request] --> W{"Reads as the<br/>wire format?"}
    W -- No --> E1["400 WireFormat"]
    W -- Yes --> V{"Passes the schema<br/>and the limits?"}
    V -- No --> E2["400 Validation"]
    V -- Yes --> S["Resolves the source<br/>and applies its row policy"]
    S --> B["Rebinds each operator<br/>onto CLR expression trees"]
    B -- "A constant that does not parse" --> E2
    B -- "A denied row, where the policy says Error" --> E3["403 Forbidden"]
    B --> X["Executes through the provider"]
    X -- "A provider error" --> E4["500 ExecutionFailed"]
    X --> SH["Shapes the rows<br/>with the projection plan"]
    SH --> OK["200 with the result"]
```

Because the projection is applied inside the query, only the requested columns are read from the database.

When the [disclosure audit](disclosure-audit.md) is on, there is one more step before anything is sent: the record of what the response contains is passed to the audit's sink, and the response waits until the sink accepts it. For that record, the key of each row is read alongside the requested columns. The key is never sent.

Terminal handling:

- `Count` / `Any` execute as scalars.
- A predicate on `First` / `Single` is applied **before** the projection.
- `First` / `Single` return a single object, or `null` for the `OrDefault` variants over an empty sequence.


## Error handling

The endpoint maps each failure to a specific response:

| Cause | Status | `code` | Body |
| --- | --- | --- | --- |
| A body not declared `application/json` | `415` | `UnsupportedMedia` | `{"error":"...","code":"UnsupportedMedia"}` |
| Malformed JSON, unknown discriminator, wrong shape (`ScryWireException`) | `400` | `WireFormat` | `{"error":"...","code":"WireFormat"}` |
| Allow-list or limit violation (`ScryValidationException`) | `400` | `Validation` | `{"error":"...","code":"Validation"}` |
| A [row policy](policies.md) denied the rows (`ScryPermissionException`) | `403` | `Forbidden` | `{"error":"...","code":"Forbidden"}` |
| More live queries than the server (`503`) or this caller's share of it (`429`) allows | `503` / `429` | `SubscriptionLimit` | `{"error":"...","code":"SubscriptionLimit"}` |
| A command's target is absent, hidden, or refused by the command's row policy | `404` | `NotFound` | `{"error":"The command's target was not found.","code":"NotFound"}` |
| A command's target the caller can read, refused by a policy that gives a reason (`ICommandReasons`) | `409` | `Refused` | `{"error":"<the reason>","code":"Refused"}` |
| A command refused because the server is [read-only](commands.md#a-server-that-takes-no-commands) | `409` | `ReadOnly` | `{"error":"<the reason>","code":"ReadOnly"}` |
| A command payload that breaks its DataAnnotations or a registered validator | `400` | `InvalidPayload` | `{"error":"...","code":"InvalidPayload","errors":[...]}` |
| A command body past `MaxCommandBytes` | `413` | `PayloadTooLarge` | `{"error":"...","code":"PayloadTooLarge"}` |
| More commands in flight than the server (`503`) or this caller's share of it (`429`) allows | `503` / `429` | `CommandLimit` | `{"error":"...","code":"CommandLimit"}` |
| Anything else | `500` | `ExecutionFailed` | `{"error":"Query execution failed.","code":"ExecutionFailed"}` — `Command dispatch failed.` on the command route |

Clients branch on the `code`; the message is for a person. The code is deliberately coarser than the message. It identifies which of the endpoint's own responses this is, never which member or rule was involved. So it reveals nothing a caller could not already tell from the status, and it is as safe on the fixed `500` body as on a rejection. The status alone is not enough: a malformed query and an over-long `In` list are both `400`, and only one of them is worth a second look.

When the request's [schema stamp](schema-versioning.md#the-two-version-axes) differs from the server's, the `400` and `500` bodies carry `"code":"StaleClient"` **instead of** `Validation` or `ExecutionFailed`. The failure is attributed to a client generated against an older model surface rather than to the query itself, and the client's remedy is the same either way. A malformed request (`ScryWireException`) is never attributed to a stale client, because it carries no usable stamp.

When a request sent [as a URL](wire-format.md#the-url-form) is refused for comparing a [`[Sensitive]`](annotations.md#sensitive) member against a constant, the response body also carries `"requiresBody": true`. This is independent of the code: it says what to do next, not what went wrong. It can appear on a `StaleClient` rejection as well as on a `Validation` one, because a client generated before the member was marked is exactly the client that runs into it. Resending the request in a body is the fix either way, whether or not the client is also regenerated.

The `500` message is fixed — `Query execution failed.` — and stack traces, SQL, and EF Core<!-- include: error-500-body. path: /docs/includes/error-500-body.include.md -->
messages are never returned to the client. The only variable part is the `code`.<!-- endInclude -->

Log them with the application's normal exception logging.

On the client, the code determines the exception:

| `code` | Exception |
| --- | --- |
| `StaleClient` | `ScryStaleClientException` — the same type the payload reader throws for an unknown enum value, so one catch covers every failure whose remedy is regenerating the client (or reloading the deployed app); see [Schema versioning](schema-versioning.md#detecting-a-stale-client) |
| `Forbidden` | `ScryPermissionException` — retrying will not help, and only the caller knows what to tell a user |
| anything else | `ScryRequestException`, carrying `StatusCode`, `Code`, and the raw `Body` |

A response the endpoint did not write, such as a proxy's `502` or a gateway's `403`, carries no code, so the client throws a `ScryRequestException` with a `Code` of `Unknown`, and only the status to go on. Only the endpoint itself can report a denial.


## Result payloads

Responses are JSON with camelCased keys and enums as names:

<!-- snippet: ExecutionTests.GroupByWithAggregates.verified.txt -->
<a id='snippet-ExecutionTests.GroupByWithAggregates.verified.txt'></a>
```txt
{
  "version": 2,
  "kind": "List",
  "payload": [
    {
      "region": "North",
      "total": 350.00,
      "count": 2
    },
    {
      "region": "South",
      "total": 75.00,
      "count": 1
    }
  ],
  "stamp": "{scrubbed stamp}"
}
```
<sup><a href='/src/Scry.Tests/ExecutionTests.GroupByWithAggregates.verified.txt#L1-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-ExecutionTests.GroupByWithAggregates.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`kind` is `List`, `Single`, or `Scalar`, matching the terminal that was used.
