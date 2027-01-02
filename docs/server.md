# Server

`Scry.Server` checks each incoming query against the allow-list, applies row policies, runs it through EF Core, and returns the projected rows.


## Registration

<!-- snippet: minimalServerRegistration -->
<a id='snippet-minimalServerRegistration'></a>
```cs
var services = builder.Services;
services.AddDbContext<SampleContext>(_ => _.UseSqlServer(connectionString));
services.AddScry<SampleContext>(_ =>
{
    // Holiday is a [QueryablePoco]: it has no table, so the server is given its rows.
    _.AddPocoSource(Holiday.Seed());

    // Department.Handbook and Employee.Photo are [Attachment]s, and each needs a policy
    // saying who may fetch it.
    _.AddAttachmentPolicy<Department, HandbookPolicy>();
    _.AddAttachmentPolicy<Employee, PhotoPolicy>();
});
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L10-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-minimalServerRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`AddPocoSource` supplies the rows of a [`[QueryablePoco]`](#poco-sources), and `AddAttachmentPolicy` says who may fetch an [attachment](attachments.md). A model with neither passes an empty delegate. Every other feature is also turned on here: [All options](#all-options) lists them, and the [sample's registration](sample.md#the-server) turns most of them on.

`AddScry<TContext>` builds the allow-list once, at startup, from the assembly that declares `TContext`. Set `options.ModelAssembly` if the model is in another assembly ([The model as a package](model-package.md#the-server)). The `DbContext` is resolved for each request, as usual.

A misconfiguration stops the server from starting, with an exception that names what is at fault and what to do. The common causes are:

- **Nothing is opted in.** Usually the wrong `ModelAssembly`.
- **Something has no data or no policy.** A `[QueryablePoco]` needs [rows](#poco-sources). An [attachment](attachments.md#the-policy), a [masked member](masking.md#attaching-the-policy) and a [capability](capabilities.md) each need a policy.
- **The context does not map an opted-in type.** Where one model assembly serves several contexts, set `AllowUnmappedSources`. A query for an unmapped type is then refused as an unknown source.
- **A base type lacks a policy that a derived type has**, so querying the base could return the rows the policy hides ([Inheritance runs downwards only](policies.md#inheritance-runs-downwards-only)).
- **A row policy does not translate to SQL** where a navigation reads it ([The startup probe](policies.md#the-startup-probe)).
- **A command has no handler** and no dispatcher claims it ([Commands](commands.md#turning-commands-on)).
- **Caching has no `CacheScope`**, and some rows depend on the caller ([When `CacheScope` is required](caching.md#when-cachescope-is-required)).

`AddScry` checks the options and the annotations. `MapScry` checks the rest, against the live EF model and the container.


## Mapping the endpoint

<!-- snippet: minimalMapScry -->
<a id='snippet-minimalMapScry'></a>
```cs
// Behind the app's own authentication: Scry adds none.
app.MapScry("/api/query").RequireAuthorization();
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L30-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-minimalMapScry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

One call maps every route:

| Route | Method | Request | Response |
| --- | --- | --- | --- |
| the pattern given | `GET`, `POST`, `QUERY` | a [query](wire-format.md) | the rows |
| `…/stream` | `POST`, `QUERY` | a query | the rows [one at a time](querying.md#streaming-rows) |
| `…/batch` | `GET`, `POST`, `QUERY` | [several queries](batching.md) | one result per query |
| `…/attachment` | `POST`, `QUERY` | a source, a member and a row key | the [attachment](attachments.md)'s bytes |
| `…/subscribe` | `POST`, `QUERY` | a query | a [live query](live-queries.md)'s results, as server-sent events |
| `…/command` | `POST` | a [command](commands.md) | its receipt, or a stream of receipts if it takes longer |
| `…/command/{id}` | `GET` | nothing | the same response again, for the caller that sent the command |
| `…/capabilities` | `GET` | nothing | the commands this caller may send, and the [capabilities](capabilities.md) it has |

`…/subscribe` is mapped only where `MaxSubscriptions` is set, and the command routes only where `MaxPendingCommands` is. `…/capabilities` needs `MaxPendingCommands` or a model that declares a capability.

Clients send a query by `GET`, [compressed into the URL](wire-format.md#the-url-form), because a browser or proxy can then [cache and revalidate](caching.md) the response. A query too long for a URL goes by `POST`. The server treats both the same. Set [`QueryUrlLimit`](#limits) to `0` to turn `GET` off.

[`QUERY`](https://www.rfc-editor.org/rfc/rfc10008.html) is a `POST` that promises to change nothing, so a proxy may safely retry it. Scry's own clients do not send it yet. Other clients can, if the CORS policy and any proxy in front allow the method.

`MapScry` returns an `IEndpointConventionBuilder` that covers **every** route, so none can be left unprotected by mistake:

```cs
app.MapScry("/api/query")
    .RequireAuthorization()
    .RequireCors("client");
```

Authentication and authorization are **not** Scry's job, so put them on the endpoint. See [Security model](security.md).


## Options

Every setting is on `ScryOptions`, set in the delegate `AddScry` takes. [All options](#all-options) lists each one. This section covers limits, response size and collations.


### Limits

Each limit bounds what one request can ask for. A query over a per-query limit is refused with a `400` that names the limit, before anything reaches the database.

| Option | Limits | Default |
| --- | --- | --- |
| **Per query** | | |
| `MaxPageSize` | The rows a `Take` or a [page](paging.md) may ask for. A `ToListAsync` with no `Take` is **not** limited by it. | 1000 |
| `DefaultPageSize` | The page size when `ToPageAsync` names none. | 100 |
| `MaxNavigationDepth` | Members in one path: `Manager.Department.Name` has 3. Also how many navigations deep a nested projection may go. | 4 |
| `MaxPipelineLength` | Operators in a query. The second side of a [join](querying.md#joins) or set operation is held to the same limit. | 32 |
| `MaxExpressionDepth` | How deeply an expression may nest. | 32 |
| `MaxExpressionNodes` | Expression nodes in the whole request. | 4096 |
| `MaxCorrelatedSubqueries` | Questions about a collection, and membership tests against another source, in the whole request. | 64 |
| `MaxProjectionMembers` | Members one `Select` may name, nested ones included. | 256 |
| `MaxInValues` | Values in one `Contains` list. | 1000 |
| **Per request** | | |
| `MaxBatchSize` | Queries in one [batch](batching.md). A larger batch is refused whole. | 20 |
| `MaxStreamRows` | Rows one [streamed](querying.md#streaming-rows) query may return. A stream that reaches it ends with an error. | none |
| `MaxResponseBytes` | The size of one response. See [Response size](#response-size). | none |
| `QueryUrlLimit` | The longest URL a client is asked to send before it uses a body instead. It refuses nothing. Zero turns `GET` off. | 4096 |
| `LimitWatchFraction` | Not a limit. Reports a query that came [close to one](observability.md#watching-the-limits). | off |
| **Live queries** | | |
| `MaxSubscriptions` | [Live queries](live-queries.md#what-it-costs-and-what-bounds-it) open at once. Past it, `503`. Zero turns live queries off. | 0 |
| `MaxSubscriptionsPerCaller` | Live queries one caller may hold. Past it, `429`. | 20 |
| `MaxSubscriptionBytes` | The largest answer a live query may hold. One that outgrows it is ended. | 1 MB |
| `MaxConcurrentSubscriptionRuns` | Live queries running against the database at once. The rest wait their turn. | 8 |
| **Commands** | | |
| `MaxPendingCommands` | [Commands](commands.md#turning-commands-on) accepted and not yet finished. Past it, `503`. Zero turns commands off. | 0 |
| `MaxPendingCommandsPerCaller` | Commands one caller may have in flight. Past it, `429`. | 20 |
| `MaxCommandBytes` | The largest command body, without its files. Past it, `413`. | 64 KB |
| `MaxCommandFileBytes` | The total size of one command's [files](commands.md#limits-on-files). | 30,000,000 |
| **Cached row policies** | | |
| `MaxCachedPolicyKeys` | Rows a [cached row policy](policies.md#cost-and-shape) may allow one caller. Every allowed key is sent with each query. | none |
| `MaxCachedPolicyRows` | Undecided rows one refresh of a cached row policy may read. | none |

A query past either cached-policy limit fails with the ordinary `500`. Only the [audit trail](observability.md#the-audit-hook) says which policy and how many rows.

Three more limits come from the host: the request body size, JSON nesting and the URL length. [Resource limits](security.md#6-resource-limits) says what to set.


### Response size

By default, a response of up to 64 KB is held whole and sent with a `Content-Length`. A larger one is sent as it is written, so memory use does not grow with the result. `ResponseSpillThreshold` moves that point, and zero holds every response whole.

The difference shows when something fails partway. A response held whole can still become a `400` or a `500`. One already being sent can only be cut short, which a client can always [detect](wire-format.md#response). A large response also keeps its connection and its database read open for as long as the client takes to read it.

A result that carries [binary transfer](wire-format.md#binary-transfer) values is always held whole. So is every batch, if the model has any `[BinaryTransfer]` member.

`MaxResponseBytes` limits the total size, JSON and binary parts together. `MaxPageSize` does not do that: a thousand rows of `varbinary(max)` pass it. What happens at the limit depends on the response:

- **Held whole:** refused with a `400` that says why.
- **Already being sent:** cut short.
- **A stream:** ended with an error marker.
- **A batch:** the entry that would cross the limit is refused, and the other entries are still answered.

The limit applies to HTTP, SignalR and MCP. A live query's answer has [`MaxSubscriptionBytes`](#limits) instead, and the `ScryProcessor` overloads that return objects have no size limit. A single value is read whole before it can be measured, so neither option limits the memory one value takes.


### Collations

`CaseSensitiveCollation` and `CaseInsensitiveCollation` turn on [case-sensitive and case-insensitive matching](querying.md#case-sensitivity). Until one is set, a query that asks for that matching is refused. Name collations the database has, such as `Latin1_General_CS_AS` and `Latin1_General_CI_AS` on SQL Server.

A collation is written into the SQL text, so treat both options as **trusted configuration**, like a connection string. A request never carries a collation, and startup refuses a value that is not a plain name.

Matching this way cannot use an index built under the column's own collation, so the query scans. To always match a column one way, set the **column's** collation instead.


## POCO sources

A `[QueryablePoco]` type has no table, so the server supplies its rows.

A fixed collection:

<!-- snippet: pocoSourceItems -->
<a id='snippet-pocoSourceItems'></a>
```cs
options.AddPocoSource(PublicHoliday.SeedWithPublic());
```
<sup><a href='/src/Scry.Tests/PocoHierarchyTests.cs#L93-L95' title='Snippet source file'>snippet source</a> | <a href='#snippet-pocoSourceItems' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Or a factory, given the request's services:

<!-- snippet: pocoSourceFromServices -->
<a id='snippet-pocoSourceFromServices'></a>
```cs
options.AddPocoSource<Holiday>(services =>
    services.GetRequiredService<HolidayCalendar>().Current());
```
<sup><a href='/src/Scry.Tests/PolicyServiceTests.cs#L42-L45' title='Snippet source file'>snippet source</a> | <a href='#snippet-pocoSourceFromServices' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A `[QueryablePoco]` that derives from a registered one needs no registration of its own. It reads the base's rows of its type, under the base's row policies.

A factory may return different rows to different callers, so it needs a [`CacheScope`](caching.md#when-cachescope-is-required) where conditional requests are on. Register rows that are the same for everyone as a collection.

The registered sequence is wrapped with `AsQueryable()`, so the pipeline runs in memory over LINQ to<!-- include: poco-in-memory. path: /docs/includes/poco-in-memory.include.md -->
Objects, with the same validation, shaping, and limits as a database source. Text operations run
ordinally there: prefix and suffix tests, searches, case conversion, three-way comparison, and text
that is ordered, sought past by a cursor, or aggregated by `Min`, `Max` or a string join. So, as with a
database source, the answer does not depend on the request's culture.<!-- endInclude -->


## Row policies

An `IReturnablePolicy<T>` is applied to the source before any client operator, so client filters can<!-- include: policy-ordering. path: /docs/includes/policy-ordering.include.md -->
only narrow an already-authorized set.<!-- endInclude -->

Attach a policy with `[ReturnableWith<TPolicy>]` on the model, or with `options.AddPolicy<TEntity, TPolicy>()`, which replaces the attribute. [Row policies](policies.md) covers writing one, and [Which mechanism](policies.md#which-mechanism) compares it with the other access controls.


## Hosting without the HTTP endpoint

`MapScry` is a wrapper over `ScryProcessor`. Use the processor directly for another transport (gRPC, a message queue) or in tests:

<!-- snippet: processorCreate -->
<a id='snippet-processorCreate'></a>
```cs
public static ScryProcessor Instance { get; } = ScryProcessor.Create<TestContext>(
    options => options.AddPocoSource<Holiday>(_ => Holiday.Seed()));
```
<sup><a href='/src/Scry.Tests/SharedProcessor.cs#L9-L12' title='Snippet source file'>snippet source</a> | <a href='#snippet-processorCreate' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Run a request against any `DbContext`:

<!-- snippet: processorExecute -->
<a id='snippet-processorExecute'></a>
```cs
var response = SharedProcessor.Instance.Execute(request, context);
```
<sup><a href='/src/Scry.Tests/EnumAliasTests.cs#L31-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-processorExecute' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Two more overloads take an `IServiceProvider`, to resolve policies from, and a pair of `IHeaderDictionary`. This test passes a request header that its policy reads:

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

A [row policy](policies.md#reading-and-writing-headers) sees the headers as `ScryPolicyContext.RequestHeaders` and `ResponseHeaders`. With the shorter overloads, both are empty.

Headers are not part of the [wire request](wire-format.md), so a client's [per-query headers](querying.md#headers) work only over HTTP. A query that uses them over a custom transport is refused.

The processor has the other operations too, each with its limits and checks built in:

- `Subscribe(request, dbContext, services, …)` is a [live query](live-queries.md), returned as an `IAsyncEnumerable<QueryResponse>`.
- `SendCommand(request, dbContext, services, requestHeaders, caller)` sends a [command](commands.md) and yields its receipts. `Receipt(id, services, caller)` fetches one again.
- `Capabilities(...)` returns the commands a caller may send and the [capabilities](capabilities.md) it has.
- `Describe()` returns the [introspection](introspection.md) document, which [TypeScript clients](typescript.md#generating-the-model) are generated from.

A transport that receives requests from another process must do two things. Read each request with `ScryJson.DeserializeRequest` and never with its own serializer, since that is where unknown and duplicated members are refused. And call `processor.EnsureReady(services)` once at startup, to run the checks `MapScry` runs. It leaves out the `CacheScope` check, which concerns only HTTP caching. [Scry.Server.SignalR](live-queries.md#over-signalr-instead-of-http) is a transport built this way.

`ScryClient` takes any transport delegate, so the whole pipeline can also run in one process, with no web host:

<!-- snippet: inProcessClient -->
<a id='snippet-inProcessClient'></a>
```cs
static ScryClient ClientFor(TestContext context) =>
    new((request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context)));
```
<sup><a href='/src/Scry.Tests/ClientRoundTripTests.cs#L722-L725' title='Snippet source file'>snippet source</a> | <a href='#snippet-inProcessClient' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Execution pipeline

For each request the server:

1. **Validates** the whole query against the allow-list and the limits. Nothing else runs if it fails.
2. **Asks the query-filter policy**, if the query lifts the model's [query filters](query-filters.md).
3. **Resolves** the source: a `DbSet`, or the registered rows of a POCO.
4. **Applies the row policies**, base type first.
5. **Rebinds** each operator onto the real CLR types, which come only from the allow-list and never from the request. [Masks](masking.md) and the policies of any navigation are applied here.
6. **Checks for denied rows**, where a policy is set to report them. [Cached policies](policies.md#when-the-decision-is-too-expensive-for-sql) decide any new rows first.
7. **Executes** the query. Only the requested columns are read from the database.
8. **Shapes** the rows into JSON.

The flowchart draws the same steps, with the HTTP checks before them and the response each failure gets. A [cached](caching.md) `GET` can be answered `304` before any of this, and a [batch](batching.md) reports each failure in that entry's own result. [How they compose in a query](policies.md#how-they-compose-in-a-query) has more on the policy steps.

```mermaid
flowchart TD
    R["A GET carrying q,<br/>or a POST or QUERY<br/>with a body"] --> CT{"A body<br/>declared<br/>application/json?"}
    CT -- No --> E0["415 UnsupportedMedia"]
    CT -- "Yes, or a GET" --> W{"Reads as the<br/>wire format?"}
    W -- No --> E1["400 WireFormat"]
    W -- Yes --> V{"Passes the<br/>allow-list and<br/>the limits?"}
    V -- No --> E2["400 Validation"]
    V -- Yes --> L{"Carries<br/>ignoreQueryFilters?"}
    L -- Yes --> Q{"Query-filter<br/>policy allows<br/>the caller?"}
    Q -- No --> E3["403 Forbidden"]
    Q -- Yes --> S
    L -- No --> S["Resolves the source,<br/>EF query filters<br/>less any lifted"]
    S --> RP["Applies the row policies,<br/>base-most first"]
    RP --> B["Rebinds each operator<br/>onto the model's<br/>CLR types"]
    B -- "A constant that<br/>does not parse" --> E2
    B --> P["Brings cached policies<br/>up to date, then probes<br/>for denied rows where<br/>a policy says Error"]
    P -- "A denied row" --> E3
    P -- "A cached-policy limit" --> E4["500 ExecutionFailed"]
    P --> X["Executes through<br/>the provider, shaping<br/>each row with the<br/>projection plan"]
    X -- "A provider error" --> E4
    X -- "Past<br/>MaxResponseBytes" --> E2
    X -- "Any failure, or past<br/>MaxStreamRows, once<br/>the status is sent" --> T["A stream ends with<br/>an error marker, and<br/>a spilled response<br/>is cut short"]
    X --> OK["200 with the result"]
```

Once a stream or a [large response](#response-size) has started, a failure cannot change its status. A stream ends with an error marker, and a response is cut short.

With the [disclosure audit](disclosure-audit.md) on, the response also waits until its record has been accepted. Each row's key is read for that record, and never sent.

`First` and `Single` return one object, or `null` for an `OrDefault` form that finds nothing. A predicate on either is applied **before** the projection.


## Error handling

A failure has a status and a JSON body with two fields: `error`, a message for a person, and `code`, for a client to branch on. [Status codes](wire-format.md#status-codes) lists them all, and [Errors](querying.md#errors) the exception a client throws for each.

How much a caller is told depends on the failure:

- **An invalid query** (`400`) is told which property or rule was wrong.
- **A query a policy refuses** (`403`) gets a fixed message. A command gets the reason its [policy](command-policies.md) gives.
- **Anything else** is a `500` with a fixed message.

A query's `500` carries the fixed message `Query execution failed.`. Stack traces, SQL and EF Core messages are never returned to the client. The only variable part is the `code`.<!-- singleLineInclude: error-500-body. path: /docs/includes/error-500-body.include.md -->

Commands and attachments have fixed messages of their own, `Command dispatch failed.` and `Attachment fetch failed.`.

Scry catches the exception behind a `500` and writes no log. To see the real message, register an [`IScryAuditor`](observability.md#the-audit-hook) and log the entries that are `Failed`. It is also on the query's trace.


## Result payloads

Responses are JSON with camelCased keys and enums as names:

<!-- snippet: ExecutionTests.GroupByWithAggregates.verified.txt -->
<a id='snippet-ExecutionTests.GroupByWithAggregates.verified.txt'></a>
```txt
{
  "version": 1,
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

`kind` is `List`, `Single` or `Scalar`, to match the terminal.


## All options

Every setting on `ScryOptions`, and those other packages add to it.

### Sources and the model

| Member | Does | Documented in |
| --- | --- | --- |
| `ModelAssembly` | The assembly read for opted-in types and commands. The context's own assembly by default. | [The model as a package](model-package.md#the-server) |
| `AllowUnmappedSources` | Lets `MapScry` start with an opted-in entity or view type the context does not map; a query naming it is refused as an unknown source. Off by default. | [Registration](#registration) |
| `AddPocoSource<T>(items)`, `AddPocoSource<T>(factory)` | Supplies the rows of a `[QueryablePoco]` type: a fixed collection, or a factory given the request's services. | [POCO sources](#poco-sources) |
| `ProbePoliciedNavigations` | Whether startup translates each navigation into a row-policied source once, to prove the policy composes there. On by default. | [The startup probe](policies.md#the-startup-probe) |

### Policies

| Member | Does | Documented in |
| --- | --- | --- |
| `AddPolicy<TEntity, TPolicy>()`, `AddPolicy<TEntity, TPolicy>(handling)` | Attaches a row policy, replacing `[ReturnableWith]` on the same type. The second form says what a denied row produces. | [Registering a policy](policies.md#registering-a-policy) |
| `AllowUnpolicedBaseSourcesOf<T>()`, `AllowUnpolicedBaseSources` | Lets `MapScry` start although a source above a type lacks a row policy that type declares, so the base source may return the rows the policy hides: for one type, or for every type. Off by default. | [Inheritance runs downwards only](policies.md#inheritance-runs-downwards-only) |
| `AddCachedPolicy<TEntity, TVersion, TPolicy>(version, handling)` | Attaches a row policy decided one row at a time in C#, whose answers are remembered. | [When the decision is too expensive for SQL](policies.md#when-the-decision-is-too-expensive-for-sql) |
| `CachedPolicyStore` | Where cached row policies keep their answers. In this process by default. | [Cost and shape](policies.md#cost-and-shape) |
| `CachedPolicySettle` | How long a cached row policy waits after first reading a version before its watermark passes it. Thirty seconds by default. | [Keeping it current](policies.md#keeping-it-current) |
| `MaxCachedPolicyKeys`, `MaxCachedPolicyRows` | Bound a cached row policy's allow-list per caller, and the rows one refresh decides. | [Limits](#limits) |
| `AddAttachmentPolicy<TEntity, TPolicy>()` | Attaches the check for an entity's `[Attachment]` members, replacing `[AttachmentWith]`. | [Attachments](attachments.md#the-policy) |
| `AllowBaseAttachmentPolicyFor<T>()` | Lets `MapScry` start although an attachment of `T` can be fetched through a source it derives from, whose attachment policy is another. | [Fetching through a base source](attachments.md#fetching-through-a-base-source) |
| `AddMaskPolicy<TEntity, TPolicy>(members)` | Attaches the policy deciding where the named `[Masked]` members are shown. | [Attaching the policy](masking.md#attaching-the-policy) |
| `AllowIgnoringQueryFilters(filters)`, `AllowIgnoringQueryFilters<TPolicy>(filters)` | Lets a query lift the model's query filters, for every caller or for the callers the policy allows. | [Allowing it](query-filters.md#allowing-it) |
| `AddCapabilityPolicy<TCapability, TPolicy>()` | Attaches the policy deciding a capability, replacing `[Capability(Policy = ...)]`. | [Replacing the policy](capabilities.md#replacing-the-policy) |

### Requests and responses

| Member | Does | Documented in |
| --- | --- | --- |
| `MaxPageSize`, `DefaultPageSize`, `MaxNavigationDepth`, `MaxPipelineLength`, `MaxExpressionDepth`, `MaxExpressionNodes`, `MaxCorrelatedSubqueries`, `MaxProjectionMembers`, `MaxInValues`, `MaxBatchSize`, `MaxStreamRows`, `MaxResponseBytes`, `QueryUrlLimit` | Bound what one request may ask for. | [Limits](#limits) |
| `LimitWatchFraction` | Reports to the auditors a query that used at least this fraction of a limit. | [Watching the limits](observability.md#watching-the-limits) |
| `ResponseSpillThreshold` | The size past which a response is sent as it is written. 64 KB by default. | [Response size](#response-size) |
| `CaseSensitiveCollation`, `CaseInsensitiveCollation` | The collations that case-sensitive and case-insensitive matching use. Null refuses such a request. | [Collations](#collations) |

### Caching and paging

| Member | Does | Documented in |
| --- | --- | --- |
| `QueryFreshness` | What the rows are current as of. Set, a query asked as a URL gets an `ETag` and can be answered `304`. | [The server half](caching.md#the-server-half) |
| `CacheScope` | Who a cached response belongs to. | [When `CacheScope` is required](caching.md#when-cachescope-is-required) |
| `CursorKey` | The key paging cursors are sealed with, and `ETag`s signed with. A random per-process key when null. | [Paging](paging.md#limits) |
| `NullOrder` | Where the database sorts null, for a page ordered by a nullable member. Goes by the context's provider when null. | [Nullable keys](paging.md#nullable-keys) |

### Live queries

| Member | Does | Documented in |
| --- | --- | --- |
| `MaxSubscriptions`, `MaxSubscriptionsPerCaller`, `MaxSubscriptionBytes`, `MaxConcurrentSubscriptionRuns` | Bound live queries. Zero `MaxSubscriptions`, the default, maps no subscribe route. | [Limits](#limits) |
| `SubscriptionThrottle` | The least time between two runs of one live query. One second by default. | [Turning it on](live-queries.md#turning-it-on) |
| `SubscriptionPollInterval` | How often a live query runs whether or not a change was reported. Thirty seconds by default; null runs it only when told. | [Turning it on](live-queries.md#turning-it-on) |
| `SubscriptionHeartbeat` | How often an idle live query is sent a heartbeat. Fifteen seconds by default. | [Turning it on](live-queries.md#turning-it-on) |
| `SubscriptionLifetime` | How long one connection may last before the server ends it and the client asks again. Thirty minutes by default; null ends it when the authentication ticket expires. | [Turning it on](live-queries.md#turning-it-on) |
| `ChangeProbe`, `ChangeProbeInterval` | A value that moves whenever the database is written, asked every interval (one second by default) while a live query is open. A change runs every live query again. | [What tells a live query to run again](live-queries.md#what-tells-a-live-query-to-run-again) |
| `UseBackplane<TBackplane>()`, `UseBackplane(factory)`, `UseBackplane(factory, services)` | Carries change signals between the nodes of a deployment. | [More than one server](live-queries.md#more-than-one-server) |
| `Caller` | Who is asking: what live queries and pending commands are counted against, what a command is handed and audited under, and whom the disclosure audit records. The authenticated name by default. | [Turning it on](live-queries.md#turning-it-on) |

### Commands

| Member | Does | Documented in |
| --- | --- | --- |
| `MaxPendingCommands`, `MaxPendingCommandsPerCaller`, `MaxCommandBytes`, `MaxCommandFileBytes` | Bound commands. Zero `MaxPendingCommands`, the default, maps no command route. | [Turning commands on](commands.md#turning-commands-on), [Limits](#limits) |
| `CommandSyncWindow` | How long a command a dispatcher carries is waited for before it is answered as pending. One second by default. A command with an in-process handler is answered when the handler returns. | [A command that takes longer](commands.md#a-command-that-takes-longer) |
| `CommandRetention` | How long a finished command's outcome is kept for a caller asking again. A command still pending after twelve times this is failed. Five minutes by default. | [Turning commands on](commands.md#turning-commands-on) |
| `DefaultRefusal` | What a refusal reads as where the policy that refused gave no reason. `"Not permitted."` by default. | [Command policies](command-policies.md) |
| `AddCommandPolicy<TCommand, TPolicy>()` | Attaches the policy deciding who may send a command, and against which rows, replacing `[Command(Policy = ...)]`. | [Command policies](command-policies.md) |
| `AddCommandPayloadPolicy<TCommand, TPolicy>()` | Attaches a policy that decides from what the command carries, replacing `[Command(Policy = ...)]`. A command has one policy. | [Command policies](command-policies.md) |
| `AddCommandValidator<TCommand, TValidator>()` | Adds a validator that says what is wrong with a command's payload. | [Command policies](command-policies.md) |
| `UseCommandMailbox(...)` | Keeps each command a dispatcher carries, with how it ended, for the caller that sent it, in a store every node shares, until one of the caller's clients acknowledges the outcome. Off unless called. | [The command mailbox](command-mailbox.md) |
| `UseReadOnlyPolicy<TPolicy>()` | Puts every command not marked `WhileReadOnly` behind a policy that says whether the server takes commands right now. | [Command policies](command-policies.md) |
| `UseCommandTransaction<TTransaction>()` | Runs every command inside an `ICommandTransaction` of the host's: begun before the request's context is first resolved, committed before the command is answered, and rolled back where anything failed. | [A transaction around a command](commands.md#a-transaction-around-a-command) |
| `AddDispatcher<TDispatcher>()`, `AddDispatcher<TDispatcher>(factory)` | Adds an `ICommandDispatcher`, which hands commands on to another bus or queue. Dispatchers are asked in the order added, and the first that claims a command carries it; a command none claims goes to its in-process handler. The factory form registers the dispatcher as a singleton. | [Dispatching to another bus](commands.md#dispatching-to-another-bus) |

### Disclosure audit, client usage, trusted queries and MCP

| Member | Does | Documented in |
| --- | --- | --- |
| `UseDisclosureAudit(sink, configure)`, and overloads taking a sink factory and services for it | Turns the disclosure audit on: every answer is recorded with the sink before it is sent, and an answer the sink does not accept is not sent. | [Disclosure audit](disclosure-audit.md) |
| `Disclosure` | The audit's settings, set by `UseDisclosureAudit`. Null where the audit is off. | [Disclosure audit](disclosure-audit.md) |
| `UseClientUsage(configure)`, and overloads taking a store or a factory for one | Records what each client version sends, with its values taken out, for `ScryProcessor.CheckClients` to check a changed model against. Off unless called. | [Client usage](client-usage.md) |
| `ClientUsage` | Its settings, set by `UseClientUsage`. Null where it is off. | [Client usage](client-usage.md) |
| `UseTrustedQueries(configure)` | Answers only the queries on the lists `Load` names, and refuses every other, or only reports it where `ReportOnly` is set. Off unless called. | [Trusted queries](trusted-queries.md) |
| `TrustedQueries` | Its settings, set by `UseTrustedQueries`. Null where it is off. | [Trusted queries](trusted-queries.md) |
| `Mcp` | What an AI agent may do over MCP: `Off` (the default, which maps nothing), `Read` or `ReadWrite`. | [MCP](mcp.md#turning-it-on) |

### From other packages

| Member | Package | Does | Documented in |
| --- | --- | --- | --- |
| `UseDeltaFreshness<TContext>()` | Scry.Server.Delta | Sets `QueryFreshness` from the database's change marker. | [The freshness source](caching.md#the-freshness-source) |
| `UseDeltaChanges<TContext>()` | Scry.Server.Delta | Sets `ChangeProbe` from the same marker. | [What tells a live query to run again](live-queries.md#what-tells-a-live-query-to-run-again) |
| `UseRedisBackplane`, `UseMessagePipeBackplane`, `UseNServiceBusBackplane` | Scry.Server.Redis, Scry.Server.MessagePipe, Scry.Server.NServiceBus | A backplane over that transport. | [More than one server](live-queries.md#more-than-one-server) |
| `UseNServiceBusCommands`, `UseMassTransitCommands`, `UseRebusCommands`, `UseWolverineCommands` | Scry.Server.NServiceBus, Scry.Server.MassTransit, Scry.Server.Rebus, Scry.Server.Wolverine | Carries commands over that bus. | [NServiceBus](commands-nservicebus.md), [MassTransit](commands-masstransit.md), [Rebus](commands-rebus.md), [Wolverine](commands-wolverine.md) |
| `UseSqlServerDisclosureAudit(connectionString, store, configure)` | Scry.Server.Disclosure.SqlServer | The disclosure audit, with its record kept in SQL Server. | [Disclosure audit](disclosure-audit.md) |
| `UseSqlServerClientUsage(connectionString, store, configure)` | Scry.Server.Usage.SqlServer | Client usage, kept in SQL Server for every node to write to. | [Client usage](client-usage.md#in-sql-server) |
