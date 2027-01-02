# Server

`Scry.Server` validates an incoming query AST against the allow-list, rebinds it onto the real EF Core entity types, applies row policies, executes it against a `DbContext`, and returns the projected rows.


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

`AddPocoSource` registers the data for a `[QueryablePoco]` type — see [POCO sources](#poco-sources) below. An `[Attachment]` needs a policy, which `AddAttachmentPolicy` attaches — see [Attachments](attachments.md). Everything else is a feature turned on here when it is wanted; the [sample's registration](sample.md#the-server) turns most of them on, and [All options](#all-options) lists every setting.

`AddScry<TContext>`:

- Scans the model assembly for types carrying `[Queryable]`, `[QueryableView]`, or `[QueryablePoco]`. The model assembly is `typeof(TContext).Assembly`, unless `options.ModelAssembly` names another. A host sets that option when its model ships as a package and it declares the context itself ([The model as a package](model-package.md#the-server)).
- Builds the allow-list schema **once**, at registration time.
- Registers the `ScryOptions` and a `ScryProcessor` as singletons.

The `DbContext` itself is resolved per request from DI, so the usual `AddDbContext` scoping applies.

A misconfiguration fails the startup, not the first request that meets it. Each refusal throws an exception naming the type, member or option at fault and what to do instead. `AddScry` (and `ScryProcessor.Create`) checks what the options and the model assembly show on their own. `EnsureReady`, which `MapScry`, `MapScryHub` and `MapScryMcp` run, checks the rest against the live EF model and the container, and `MapScry` adds the caching check. Every refusal, by kind:

| Kind | Refused | Checked in |
| --- | --- | --- |
| Options | A limit outside its allowed values ([Limits](#limits)). A negative `SubscriptionThrottle` or `CommandSyncWindow`. A `SubscriptionPollInterval`, `SubscriptionHeartbeat`, `SubscriptionLifetime`, `ChangeProbeInterval` or `CommandRetention` of zero or less. A collation that is not a plain name ([Collations](#collations)). `Mcp` at `ReadWrite` with commands off, which `MapScryMcp` refuses ([MCP](mcp.md#turning-it-on)). | `AddScry` |
| What the model opts in | Nothing, which usually means the wrong `ModelAssembly`. A `[QueryablePoco]` with no registered data ([POCO sources](#poco-sources)). A type carrying two opt-in attributes, and an opted-in generic type. Two sources, two commands or two capabilities with one name, or a capability named like a command. A name the generated client cannot hold: a source, command or capability name that is not a C# identifier, two opted-in types or two result classes with one class name, or any other name the client would generate twice, such as a `Can{X}` member its target already has. | `AddScry` |
| Annotations | A member, enum, base or collection type the generator could not read ([Annotations](annotations.md#which-members-are-exposed)). A misused attribute, such as a `[PreviousNames]` that clashes with a current name or a `[BinaryTransfer]` on a member that is not a `byte[]`. A command class that cannot be created, or a payload or result property of a type a command cannot carry. A command or capability target that is not a `[Queryable]` entity, and a command target whose key cannot be derived or is not in the payload under exactly one name. `IgnoreQueryFilters` on an untargeted command, or on a host serving commands that lifts no filter ([`[Command]`](annotations.md#command)). | `AddScry` |
| Policies, as attached | A policy written against a type the source does not derive from, or implementing its interface for no type or for several. A command policy or validator registered for a class with no `[Command]`, and a capability policy for one with no `[Capability]`. An attachment, a `[Masked]` member or a capability with no policy, and an `AddMaskPolicy` naming a member the model does not mark. A cached row policy on anything but an entity with a one-member key, or on two entities. A `[QueryableCollection]` whose element's policy refuses being read through a collection. | `AddScry` |
| The live model | `[Queryable]` on an EF complex type, or `[QueryableComplex]` on an entity. An opted-in entity or view the context does not map, which introspection would advertise and every query of it would fail on. Where one model assembly serves several contexts, `AllowUnmappedSources` lets such a source through, and a query naming it is refused as an unknown source. A key derived from the annotations, for an attachment, a cached row policy or a command's target, that is not the key EF has. A filter named in `AllowIgnoringQueryFilters` that no entity declares. A type, opted in or not, carrying a row policy that a source it derives from lacks, unless `AllowUnpolicedBaseSourcesOf<T>()` or `AllowUnpolicedBaseSources` allows it ([Inheritance runs downwards only](policies.md#inheritance-runs-downwards-only)). A type, opted in or not, declaring an attachment policy other than the one a source it derives from is answered for by, unless `AllowBaseAttachmentPolicyFor<T>()` allows it ([Fetching through a base source](attachments.md#fetching-through-a-base-source)). | `EnsureReady` |
| Policies, as built | A policy that neither DI nor a parameterless constructor can build: row, attachment, cached, mask, query-filter, read-only, command, command validator or capability. Unless `ProbePoliciedNavigations` is off, a row policy that does not translate where a navigation reads it ([The startup probe](policies.md#the-startup-probe)), and a command or capability row rule that does not translate or whose reason shows a member no query may read. | `EnsureReady` |
| Commands | With `MaxPendingCommands` set: a command that no dispatcher claims and no handler is registered for, one that two dispatchers claim, and a dispatcher added but not registered ([Dispatching to another bus](commands.md#dispatching-to-another-bus)). | `EnsureReady` |
| Caching | A source whose rows depend on the caller, or a query-filter policy, on a server with `QueryFreshness` set and no `CacheScope` ([When `CacheScope` is required](caching.md#when-cachescope-is-required)). | `MapScry` |
| Disclosure audit | A negative `StreamChunkBytes` or `RememberedQueries`, an `AddressKey` shorter than 16 bytes, or a blank `Node`. | `AddScry` |
| | A source with nothing to name its rows by, and a key or version member left out of the record ([Keys and versions](disclosure-audit.md#keys-and-versions)). | `EnsureReady` |
| Client usage | A [limit](client-usage.md#limits) below one, a `Retention` under a day, or a `WriteInterval` of zero or less. | `AddScry` |
| Trusted queries | `UseTrustedQueries` naming no list. A [list](trusted-queries.md#turning-it-on) that is missing, cannot be read, holds no query, is not a list of trusted queries, or holds a release recorded with something left out. | `AddScry` |
| | MCP, while the list is enforced ([With MCP](mcp.md#turning-it-on)). | `MapScryMcp` |


## Mapping the endpoint

<!-- snippet: minimalMapScry -->
<a id='snippet-minimalMapScry'></a>
```cs
// Behind the app's own authentication: Scry adds none.
app.MapScry("/api/query").RequireAuthorization();
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L30-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-minimalMapScry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The one call maps up to eight routes:

| Route | Method | Request | Response |
| --- | --- | --- | --- |
| the pattern given | `GET`, `POST` or `QUERY` | [`QueryRequest`](wire-format.md), [in the URL](wire-format.md#the-url-form) or in the body | one `QueryResponse` |
| `…/stream` | `POST` or `QUERY` | the same `QueryRequest` | [newline-delimited rows](wire-format.md#streamed-results), for [`ToAsyncEnumerable`](querying.md#streaming-rows) |
| `…/batch` | `POST`, `QUERY`, or `GET` with the batch [in the URL](wire-format.md#the-url-form) | [`QueryBatchRequest`](wire-format.md#batched-queries) | one result per entry, for [batching](batching.md) |
| `…/attachment` | `POST` or `QUERY` | an [attachment request](wire-format.md#attachment-retrieval): source, member and row key | the value's bytes, for [attachments](attachments.md) |
| `…/subscribe` | `POST` or `QUERY` | the same `QueryRequest` | [server-sent events](wire-format.md#live-queries), each a whole `QueryResponse`, for [live queries](live-queries.md) — mapped only where `MaxSubscriptions` is set |
| `…/command` | `POST` | [`CommandRequest`](wire-format.md#commands) | the command's receipt, or a stream of receipts for a command that takes longer, for [commands](commands.md) — mapped only where `MaxPendingCommands` is set |
| `…/command/{id}` | `GET` | the command's id | the same response again, for the caller that sent the command |
| `…/capabilities` | `GET` | nothing | the commands this caller may send, and the [capabilities](capabilities.md) it has — mapped only where `MaxPendingCommands` is set or the model declares a capability |

The query pattern handles every method with the same handler, and so does `…/batch`. A `GET` carries the request [compressed in a `q` parameter](wire-format.md#the-url-form) instead of in a body, and everything after that (validation, the allow-list, policies, shaping) is identical. Clients use `GET` by default, because a response identified by a URL can be cached and revalidated by existing infrastructure, which a `POST` response never can; see [Caching](caching.md).

[`QUERY`](https://www.rfc-editor.org/rfc/rfc10008.html) carries the same body as a `POST` and gets the same answer. It differs in what it tells everything between the client and the server: a `QUERY` changes nothing, so a proxy or a retry policy may safely send it again. Every route that only reads accepts it. A command writes, so `…/command` does not. Scry's own clients do not send `QUERY` yet; it is there for other clients. A cross-origin host has to allow the method in its CORS policy, and a proxy or firewall in front of the server has to let it through.

Setting [`QueryUrlLimit`](#limits) to `0` maps no `GET` route at all, and routing then rejects a `GET` with a `405` naming `POST` and `QUERY`. A client learns the limit from every response and stops sending URLs once it is `0`. So it can get the `405` only before then: on its first queries, or after the limit is lowered while it is running.

The routes are mapped together deliberately. Streaming reads the same query surface a row at a time, batching sends several of its queries at once, and the attachment route answers about rows of the same model. None widens what can be queried, so turning them on separately would only invite deployments where one route is protected and the others are not. `MapScry` returns an `IEndpointConventionBuilder` covering **every** route it mapped, so the usual conventions are applied once:

```cs
app.MapScry("/api/query")
    .RequireAuthorization()
    .RequireCors("client");
```

Authentication and authorization are **not** Scry's job — put them on the endpoint. See [Security model](security.md).


## Options

Every setting is a property or method of `ScryOptions`, set in the delegate `AddScry` takes. [All options](#all-options) lists each one with the page that documents it. This section covers the limits, the rows in a list, the response size and the collations.


### Limits

A limit bounds the work one request can ask for. The per-query limits are checked during validation, before any expression is rebound or executed, and a request over one is refused with a `400` that names the limit. `MaxListRows`, `MaxStreamRows` and `MaxResponseBytes` are checked while the response is written. Startup refuses a value outside the allowed range; "not checked" means any value is accepted.

| Option | Bounds | Default | Allowed values |
| --- | --- | --- | --- |
| **Per query** | | | |
| `MaxPageSize` | The rows one query may ask for: a `Take` count, a [page](paging.md) size, or a `Take` on a join's inner side or a set operand. A larger one is refused. It does not page a query that asks for no count, which `MaxListRows` bounds. | 1000 | Not checked |
| `DefaultPageSize` | The page size of a `ToPageAsync` that names none, capped at `MaxPageSize`. Refuses nothing. | 100 | Not checked |
| `MaxListRows` | The rows a query answered with a list may return, whatever it asked for; see [Rows in a list](#rows-in-a-list). One with more is refused, never cut to fit. It does not bound a page or a stream. | null (no limit) | null, or 1 or more |
| `MaxNavigationDepth` | How many members a member path may step through, each step into a complex member included, and how many navigations from the row a nested projection may go, a projected collection included. | 4 | Not checked |
| `MaxPipelineLength` | Operators in a pipeline, and in the pipeline a [join](querying.md#joins)'s inner side or a set operand carries. | 32 | Not checked |
| `MaxExpressionDepth` | How deeply an expression may nest. | 32 | Not checked |
| `MaxExpressionNodes` | Expression nodes in the whole request, counted across every predicate, key, selector and projection, a join's and a set operand's included. | 4096 | Not checked |
| `MaxCorrelatedSubqueries` | Correlated subqueries in the whole request: every question about a collection, and every membership test against another source. | 64 | Not checked |
| `MaxProjectionMembers` | Members one `Select` may name, nested members counted, and the members a join projects. A query with no `Select` is unaffected. | 256 | Not checked |
| `MaxInValues` | Values in one client-supplied `Contains` set, which becomes a SQL `IN` list. | 1000 | Not checked |
| **Per request** | | | |
| `MaxBatchSize` | Queries in one [batch](batching.md). A batch over it is refused whole, before any entry runs. Every other per-query limit applies to each entry, so this is what stops one request from costing an arbitrary number of queries. | 20 | Not checked |
| `MaxStreamRows` | Rows one [streamed](querying.md#streaming-rows) query may return; see [Rows in a list](#rows-in-a-list). A stream with more ends with an error marker rather than a short result. It does not bound a `ToListAsync`, which `MaxListRows` does. | null (no limit) | Not checked |
| `MaxResponseBytes` | The bytes one response may carry, its JSON and binary parts together; see [Response size](#response-size). | null (no limit) | null, or 1 or more |
| `QueryUrlLimit` | The longest encoded query or batch a client is asked to send [as a URL](caching.md#which-transport-a-query-gets), advertised on every response in `Scry-Url-Limit`. It refuses nothing: the request-line limit of the host and the proxies in front of it is what refuses a long URL. Zero maps no `GET` route. | 4096 | 0 or more |
| `LimitWatchFraction` | Not a limit. A query that used at least this fraction of a limit is [reported to the auditors](observability.md#watching-the-limits). Refuses nothing. | null (reports nothing) | null, or more than 0 and at most 1 |
| **Live queries** | | | |
| `MaxSubscriptions` | [Live queries](live-queries.md#what-it-costs-and-what-bounds-it) held open at once. One past it is refused with a `503`. Zero maps no subscribe route. | 0 | 0 or more |
| `MaxSubscriptionsPerCaller` | Live queries one caller, as `Caller` names it, may hold. One past it is refused with a `429`. | 20 | 1 or more |
| `MaxSubscriptionBytes` | The largest answer a live query may hold. One that outgrows it ends the live query with a rejection saying so. | 1,048,576 (1 MB) | 1 or more |
| `MaxConcurrentSubscriptionRuns` | Live queries running against the database at once. A run past it waits its turn; nothing is refused. | 8 | 1 or more |
| **Commands** | | | |
| `MaxPendingCommands` | [Commands](commands.md#turning-commands-on) accepted and not yet finished. One past it is refused with a `503`. Zero maps no command route. | 0 | 0 or more |
| `MaxPendingCommandsPerCaller` | Commands one caller may have in flight. One past it is refused with a `429`. | 20 | 1 or more |
| `MaxCommandBytes` | The largest command body read, its files apart. A larger one is refused with a `413`. | 65,536 (64 KB) | 1 or more |
| `MaxCommandFileBytes` | The most one command's [files](commands.md#limits-on-files) may come to together. A model whose `[CommandFile]`s add up to more refuses to start. | 30,000,000 | 1 or more |
| **Cached row policies** | | | |
| `MaxCachedPolicyKeys` | Rows a [cached row policy](policies.md#cost-and-shape) may allow one caller. Every allowed key is sent with each query, so past it the query fails rather than slows. | null (no limit) | Not checked |
| `MaxCachedPolicyRows` | Undecided rows one refresh of a cached row policy may read and decide. Past it the refresh is refused after counting, without reading the rows. | null (no limit) | Not checked |

A query refused by either cached-policy limit fails with the ordinary `500` and its fixed message. The message naming the policy and the count reaches the [audit trail](observability.md#the-audit-hook), not the caller.

The host sets three more limits that Scry relies on: the request body size, JSON nesting, and the URL length. [Resource limits](security.md#6-resource-limits) says what each is and what a deployment should set.


### Rows in a list

`MaxPageSize` bounds what a query asks for. One that asks for no count, such as a `ToListAsync` with no `Take`, passes it and returns every row its policies allow. `MaxListRows` bounds what comes back. It is unset by default, and while it is unset nothing changes.

A list is one way to ask for the rows, and a [stream](querying.md#streaming-rows) is the other. Each option bounds only its own, so a host that sets one leaves the other open. Set both:

```cs
builder.Services.AddScry<SampleContext>(options =>
{
    options.MaxListRows = 5000;
    options.MaxStreamRows = 5000;
});
```

Either way the database is asked for one row more than the limit, and that row arriving is what refuses the query. So the database sends no more than that one row past it, though it may still read and sort a whole table to find them. The extra row is not sent on. A list is refused and never cut to fit, because a client could not tell a shortened list from a whole one. A stream hands on the rows up to the limit and then ends with an error marker, which a client cannot take for its end.

| Query | What is counted |
| --- | --- |
| A list | Its rows, after any `Where`, `Distinct`, `SelectMany`, join or set operation. |
| A list of groups | The groups, not the rows they were made from. |
| A list that [projects a collection](querying.md#projected-collections) | The rows of the query, not the elements inside them. [`MaxResponseBytes`](#response-size) bounds those. |
| A list whose own `Take` is at or under the limit | Nothing. It is inside already, and its SQL does not change. |
| A list whose `Take` is over the limit | Its rows. The `Take` is not refused for asking, up to `MaxPageSize`: the query is refused only where more rows than the limit are there. |
| A page | Nothing. `MaxPageSize` bounds it, and may be the larger of the two. |
| A count, an aggregate or a single row | Nothing. |
| Any of these lists, streamed | The same rows, but against `MaxStreamRows`. `MaxListRows` counts nothing of a stream. |

A refused list is a `400` with the code `Validation`, and a message that gives the limit. Over the SignalR hub and MCP it is the same error. In a [batch](batching.md) it is that entry's own result, and the other entries are answered. A [live query](live-queries.md) is refused when it is opened, or ended by an `error` event if a later run finds too many rows. A list that has already passed `ResponseSpillThreshold` has its status sent, so it is [cut short](#response-size) instead, as one that reaches `MaxResponseBytes` is, and a client can tell that from a whole list.

A query that asks for no order is sent with `ORDER BY (SELECT 1)`, which gives it none. EF Core warns about a row limit without an ordering, and a host may have turned its warnings into errors. The [SQL preview](explorer.md#sql-preview) and `ToQueryString` show the SQL of a query answered as a list, so they show `MaxListRows` and this ordering, and not `MaxStreamRows`.

To choose a number, look at the `scry.server.query.rows` [histogram](observability.md), which shows how many rows lists return today. With a limit set, [`LimitWatchFraction`](observability.md#watching-the-limits) reports the lists that come near it.


### Response size

`ResponseSpillThreshold` decides where a response is kept while it is written, and `MaxResponseBytes` limits how large it may be.

| Option | Default | Does |
| --- | --- | --- |
| `ResponseSpillThreshold` | 65,536 (64 KB) | Under it, a response is held whole and sent as one body with a `Content-Length`. Over it, the response is sent as it is written, so memory use is bounded by the threshold rather than by the size of the result. Crossing it refuses nothing. Zero holds every response whole. |
| `MaxResponseBytes` | null (no limit) | The most one response may carry: its JSON and its [binary transfer](wire-format.md#binary-transfer) parts together, counted as they are written. |

Under the threshold, nothing is sent until the whole envelope is complete, so a failure partway through reading the rows still returns a `400` or a `500` with a body. Past it, the status has already been sent, so a failure can only cut the response short, and a reader can always tell a truncated response from a complete one ([Wire format](wire-format.md#response) says how). In exchange, an unbounded `ToListAsync` is not held in memory twice, as rows and as bytes, but it keeps a connection and its database read open for as long as the client takes to read it. `…/stream` has the same exposure. `MaxListRows` bounds the rows of the one and `MaxStreamRows` the rows of the other.

A result carrying binary transfer values is always held whole, whatever the threshold, because its raw parts have to come before the JSON that references them. For a single query, the projection plan decides this before the first row is read. A batch commits to one framing before its first entry runs, so it uses a coarser rule: if the model has any `[BinaryTransfer]` member anywhere, every batch is held whole.

`MaxPageSize` and `MaxProjectionMembers` limit how many rows and members a query requests, not how large each value is, so a thousand rows of `varbinary(max)` pass both. `MaxResponseBytes` limits their total. What happens when a response reaches it depends on what has already been sent:

- **Held whole** (under the threshold, or carrying binary parts): the response is refused with a `400` that says why. A result with binary parts costs the server the most to hold, and it is also the one that can always be refused cleanly.
- **Past the threshold:** the response is cut short, as with any other failure once the status is sent.
- **A stream** ends with an error marker, as it does when it reaches `MaxStreamRows`.
- **A batch** counts the size of its entries, not the envelope around them. The entry that would cross the limit is refused, as that entry's own result. The entries before it are still answered, and the budget it would have used remains available to the entries after it.

However the response ends, its query is cancelled, so the database sends little more than had been read by then, though it may have read and sorted a whole table to find the first row. A query is cancelled the same way when its client leaves or stops reading, and when a live query outgrows its own limit.

It limits the total that accumulates, not the size of a single value: the database returns a column whole, so a single value is already in memory before it can be measured. It applies to the HTTP endpoints, the SignalR hub and MCP. A live query's answer is limited by [`MaxSubscriptionBytes`](#limits) instead. The `ScryProcessor` overloads that return a result as objects leave serializing it to their caller.


### Collations

`CaseSensitiveCollation` and `CaseInsensitiveCollation` turn on [case-sensitive and case-insensitive matching](querying.md#case-sensitivity). Both default to null, which refuses any request for that case sensitivity. Set them to collations the database has: `Latin1_General_CS_AS` and `Latin1_General_CI_AS` on SQL Server.

A collation is written into the SQL text, not passed as a parameter, so a request never carries one: the wire names a case sensitivity, and the server looks up the collation here. Treat both options like a connection string, as **trusted configuration** that nothing a caller sends can influence. As a second guard, startup refuses any value that is not a plain name (ASCII letters, digits and underscores, at most 128 characters). A provider quotes the name as well, but a provider can override that behaviour, so it is not relied on.

Applying a collation also stops an index from being used. `WHERE col COLLATE X = @p` is not SARGable, so an index built under the column's own collation cannot be seeked, and the query falls back to a scan. Where a whole column should always be matched one way, setting the **column's** collation is faster than requesting it per query.


### Describing the model's comments

The server describes its model to the [explorer](explorer.md), and to the [TypeScript generator](typescript.md#generating-the-model), by way of the [introspection document](introspection.md). `DescribeComments` has that description carry the model's own documentation comments:

<!-- snippet: scryOptionsDescribeComments -->
<a id='snippet-scryOptionsDescribeComments'></a>
```cs
/// <summary>
/// Whether the description of the model carries its documentation comments: the summary the model's
/// source has on each type and member a client can see. Off by default.
/// </summary>
/// <remarks>
/// <para>
/// They are read from the documentation file the compiler writes beside the model's assembly, which
/// the model's project asks for with <c>GenerateDocumentationFile</c>. With no such file there is
/// nothing to carry, and nothing fails.
/// </para>
/// <para>
/// Off because a description is served to whoever the host lets read it, and a comment is written for
/// whoever can read the source. What the model hides is never described, and a comment's reference to
/// it is written as an ellipsis, but what the comment says in words is sent as it is.
/// </para>
/// </remarks>
public bool DescribeComments { get; set; }
```
<sup><a href='/src/Scry.Server/ScryOptions.cs#L150-L168' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsDescribeComments' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It needs the XML file the compiler writes beside the model's assembly, which the model's project asks for with `GenerateDocumentationFile`, and which has to be deployed with it: a publish copies it for a model referenced as a project, and for a [model package](model-package.md#comments) where it is told to. The file is read once, when the model is first described. Where there is none, the description is what it is with the option off.

It is off by default because a description is served over HTTP, to whoever the host lets read it, while a comment was written for whoever can read the source. The C# client has no such switch: it is generated from the file itself, by people who were given that file with the model ([Comments](source-generator.md#comments)). What is sent is the same either way: the summaries of what a client can see, with the name of anything hidden replaced by `…`. What they say in words is sent as it is, so read them first.

The option reaches the explorer, `WriteScryDescription` and `processor.Describe()`. Nothing else has comments in it: not the schema stamp, not the description kept for the [client check](client-usage.md), and not what an agent is told over [MCP](mcp.md). `scry-describe`, which writes the description without a server, has `--comments` for the same thing.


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

A factory is given the request's services and may return different rows for different callers, so a source registered this way counts as one whose rows depend on the caller, and needs [`CacheScope`](caching.md#when-cachescope-is-required) where conditional requests are on. Register data that is the same for every caller as the collection itself, which does not depend on the caller.

The registered sequence is wrapped with `AsQueryable()`, so the pipeline runs in memory over LINQ to<!-- include: poco-in-memory. path: /docs/includes/poco-in-memory.include.md -->
Objects, with the same validation, shaping, and limits as a database source. Text operations run
ordinally there: prefix and suffix tests, searches, case conversion, three-way comparison, and text
that is ordered, sought past by a cursor, or aggregated by `Min`, `Max` or a string join. So, as with a
database source, the answer does not depend on the request's culture.<!-- endInclude -->


## Row policies

An `IReturnablePolicy<T>` is applied to the source before any client operator, so client filters can<!-- include: policy-ordering. path: /docs/includes/policy-ordering.include.md -->
only narrow an already-authorized set.<!-- endInclude -->

A policy is attached with `[ReturnableWith<TPolicy>]` on the model, or with `options.AddPolicy<TEntity, TPolicy>()`, which overrides the attribute on the same type. [Row policies](policies.md) covers writing and registering one, and [Which mechanism](policies.md#which-mechanism) compares it with masks, query filters, capabilities and the attachment and command policies.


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

`processor.SendCommand(request, dbContext, services, requestHeaders, caller)` is the [command](commands.md) form. It validates, authorizes, checks the target and the limits, dispatches, and yields the receipts: either the final one alone, or a pending one followed by the final one. Each refusal throws before anything is dispatched. `Receipt(id, services, caller)` fetches a receipt again, and `Capabilities(...)` returns the commands a caller may send and the [capabilities](capabilities.md) it has. An `ICommandDispatcher`, added with `options.AddDispatcher`, hands an accepted command to another bus or queue as a `CommandEnvelope`, and `CompleteCommand` or `FailCommand` finishes the command when the report of how it ended arrives ([Dispatching to another bus](commands.md#dispatching-to-another-bus)).

A transport that carries requests across a process boundary passes the bytes it received to `ScryJson.DeserializeRequest`, rather than binding a `QueryRequest` with its own serializer. The settings that make the wire format fail closed (refusing an unknown member, a duplicated property, or a null array element) are in `ScryJson.Options`, not on the types. Such a transport also calls `processor.EnsureReady(services)` once at startup, which runs every check that `MapScry` runs except the `CacheScope` check, which concerns conditional `GET`s alone. [Scry.Server.SignalR](live-queries.md#over-signalr-instead-of-http) is a transport built this way.

`processor.Describe()` returns the [introspection](introspection.md) contract. `app.WriteScryDescription(path)` writes it to a file when the host starts, in Development. The `Scry.Describe` tool writes the same description from the model DLL as a build step, without starting a host, so a client can be generated at build time rather than from a running server; see [TypeScript](typescript.md#generating-the-model).

Because `ScryClient` takes any transport delegate, the same processor also supports an in-process client: the whole pipeline, from LINQ to rows, with no web host:

<!-- snippet: inProcessClient -->
<a id='snippet-inProcessClient'></a>
```cs
static ScryClient ClientFor(TestContext context) =>
    new((request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context)));
```
<sup><a href='/src/Scry.Tests/ClientRoundTripTests.cs#L722-L725' title='Snippet source file'>snippet source</a> | <a href='#snippet-inProcessClient' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Execution pipeline

For each request the server, in order:

1. **Validates** the whole AST against the schema and the limits. Any violation throws `ScryValidationException` and nothing else runs.
2. **Asks the query-filter policy**, where the query lifts the model's [query filters](query-filters.md). A refusal is a `403`.
3. **Resolves** the source: `DbContext.Set<T>()` for entities and views, with EF's query filters minus any lifted, and the registered factory for POCOs.
4. **Applies the row policies**, if the source has any, base-most first.
5. **Rebinds** each operator onto real CLR expression trees over the entity type. CLR types come only from the schema, never from the wire. Every member read goes through its [mask](masking.md), a navigation into a policied source through that source's policies, and a `Can{X}` or `WhyNot{X}` member through its policy.
6. **Probes for denied rows**, where a policy is set to report them, and refuses with a `403` if it finds one. Before the probe, each [cached policy](policies.md#when-the-decision-is-too-expensive-for-sql) decides the rows it has not yet decided.
7. **Executes** through the underlying provider — EF Core translates to SQL for entities and views.
8. **Shapes** the result: a `Select` to `object[]` of the requested leaves, folded back into (possibly nested) JSON objects using the projection plan.

[How they compose in a query](policies.md#how-they-compose-in-a-query) says what each policy step does. The flowchart below draws the same steps for one query sent to the query endpoint or `…/stream`, with the HTTP checks in front of them and the response each failure gets (see [Error handling](#error-handling)). A `GET` that the caller's copy still answers gets a `304` before any of it ([Caching](caching.md)), and a [batch](batching.md) answers a failed entry in that entry's own result:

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
    X -- "Past MaxListRows or<br/>MaxResponseBytes" --> E2
    X -- "Any failure, or past<br/>MaxStreamRows, once<br/>the status is sent" --> T["A stream ends with<br/>an error marker, and<br/>a spilled response<br/>is cut short"]
    X --> OK["200 with the result"]
```

The status is sent before the first row of a stream, and once a response passes [`ResponseSpillThreshold`](#response-size). A failure after that cannot change it: a stream ends with an error marker carrying the `code` the status would have had, and a response is cut short.

Because the projection is applied inside the query, only the requested columns are read from the database.

When the [disclosure audit](disclosure-audit.md) is on, there is one more step before anything is sent: the record of what the response contains is passed to the audit's sink, and the response waits until the sink accepts it. For that record, the key of each row is read alongside the requested columns. The key is never sent.

Terminal handling:

- `Count` / `Any` execute as scalars.
- A predicate on `First` / `Single` is applied **before** the projection.
- `First` / `Single` return a single object, or `null` for the `OrDefault` variants over an empty sequence.


## Error handling

A failure is answered with a status and a JSON body carrying `error`, a message for a person, and `code`, which a client branches on. [Status codes](wire-format.md#status-codes) lists every status and `code` the endpoints answer with, including `StaleClient` and `requiresBody`, and [Errors](querying.md#errors) the exception a client throws for each.

What the server decides about what a caller is told:

- **A rejection names its rule.** A wire or validation failure (`400`) carries a message naming the property or rule it broke, which discloses nothing the allow-list does not already imply ([Contained errors](security.md#7-contained-errors)).
- **A query's refusal says nothing about the policy.** A `403` from a row policy or a query-filter policy carries a fixed message. A command's carries the refusal its [policy](command-policies.md) gives.
- **Anything else is a `500` with a fixed message.**

A query's `500` carries the fixed message `Query execution failed.`. Stack traces, SQL and EF Core messages are never returned to the client. The only variable part is the `code`.<!-- singleLineInclude: error-500-body. path: /docs/includes/error-500-body.include.md -->

On the command route the fixed message is `Command dispatch failed.`, and on the attachment route `Attachment fetch failed.`.

Scry writes no log of its own. The exception behind a `500` is caught, so it never reaches ASP.NET Core's exception handling or its logs. Its real message goes to every registered [`IScryAuditor`](observability.md#the-audit-hook), as the audit entry's `Error`, and to the query's activity as its error status. A host that wants failures in its log registers an auditor that writes `Failed` entries there.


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

`kind` is `List`, `Single`, or `Scalar`, matching the terminal that was used.


## All options

Every public member of `ScryOptions`, and the extension methods other packages add to it, with the page that documents each.

### Sources and the model

| Member | Does | Documented in |
| --- | --- | --- |
| `ModelAssembly` | The assembly read for opted-in types and commands. The context's own assembly by default. | [The model as a package](model-package.md#the-server) |
| `AllowUnmappedSources` | Lets `MapScry` start with an opted-in entity or view type the context does not map; a query naming it is refused as an unknown source. Off by default. | [Registration](#registration) |
| `DescribeComments` | Whether the description of the model carries its documentation comments. Off by default. | [Describing the model's comments](#describing-the-models-comments) |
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
| `MaxPageSize`, `DefaultPageSize`, `MaxNavigationDepth`, `MaxPipelineLength`, `MaxExpressionDepth`, `MaxExpressionNodes`, `MaxCorrelatedSubqueries`, `MaxProjectionMembers`, `MaxInValues`, `MaxBatchSize`, `MaxListRows`, `MaxStreamRows`, `MaxResponseBytes`, `QueryUrlLimit` | Bound what one request may ask for, and what it is answered with. | [Limits](#limits) |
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
