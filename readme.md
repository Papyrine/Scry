# <img src="/src/icon.png" height="30px"> Scry

Type-safe, serializable LINQ from a client to a server-side EF Core model.

When a UI changes quickly, server-side querying usually forces a choice. Either hand-code a bespoke endpoint and contract for each use case, or adopt GraphQL/OData and write queries in a separate query language. Scry removes that trade-off, and keeps everything in C# and strongly typed end to end:

1. The EF Core model lives **server-side**. The client never references it — it is *pointed at by path*.
1. A **source generator** in the client reads the model assembly directly by path (`System.Reflection.Metadata`), applies an **allow-list**, and generates strongly-typed client query DTOs plus a queryable entry point.
1. The UI writes ordinary **LINQ** against the generated types.
1. The LINQ is captured and **serialized to a restricted query AST**.
1. The server **deserializes, re-validates against the allow-list at runtime, rebinds to the real EF types, executes**, and returns the projected rows.

To add or extend a query, write LINQ in the client. No new endpoint or contract is needed, and the server stays in full control of which types, properties, shapes, and rows can ever be returned.


## Intended use

Scry is designed for a **.NET client that runs outside the server's process** — a Blazor WebAssembly front end, a WPF or Windows Forms desktop app, a console tool, or another service — that talks to its own back end. A [TypeScript client](docs/typescript.md) covers a browser or Node front end in the same position. The client has no EF dependency, so it stays small in a trimmed WebAssembly publish and light in an installed desktop app, while still being strongly typed against the server's EF Core model. [Client hosts](docs/clients.md) covers what each host needs.

It also assumes the client and the back end are built by the **same team** and deployed together. A generated client is bound to the model surface it was generated against, and the two are expected to change in lockstep. Scry is deliberately *not* a general-purpose web API: it is not intended as a stable public contract for multiple external consumers, third-party apps, or clients on release cycles the team does not control. See [docs/schema-versioning.md](docs/schema-versioning.md) for how drift between the two is detected and mitigated.

"Same team" is about coupling, not trust. The client is still treated as hostile — the generated code, the LINQ, and the wire request are all attacker-controlled — and every guarantee is re-enforced server-side at runtime. See [docs/security.md](docs/security.md).


## Compared to other approaches

Scry fills a narrow slot next to hand-written endpoints, schema-language query APIs, URL query conventions, expression-tree serializers, and database-generated APIs. [Comparisons](docs/comparisons.md) compares Scry with each of them, both by category and by named product, and lists when Scry is the wrong choice.


## How it works

The build-time and runtime flows are deliberately independent. Nothing is referenced across the client/server boundary: the only things that cross it are the model dll *by path* (build time) and the serialized wire AST (run time).


### Build time — generating the client

The source generator reads the EF model assembly *by path* and emits strongly-typed client query types from the allow-listed surface only. The assembly is never referenced, loaded, or executed.

```mermaid
flowchart TB
    subgraph model["Server model"]
        EF["EF model<br/>+ Scry.Annotations<br/>([Queryable], [QueryIgnore], …)"]
        DLL["Model dll"]
        EF --> DLL
    end

    subgraph client["Client (no EF dependency)"]
        GEN["Source generator<br/>reads dll via<br/>System.Reflection.Metadata"]
        GENTYPES["Generated query types<br/>(Scry.Generated)"]
        GEN --> GENTYPES
    end

    DLL -. "by path, never referenced" .-> GEN
```

The [TypeScript client](docs/typescript.md#generating-the-model) is generated from a description of the same allow-listed surface rather than from the DLL itself. `Scry.Describe` writes that description from the DLL by path during the build, or a running server serves it.


### Run time — a query round-trip

The client's LINQ is captured (never executed client-side) and serialized to a restricted AST. The server re-validates that AST against the allow-list, to completion and before anything is rebound. It then rebinds the AST to the real EF types, executes it, and returns only the projected rows. A `byte[]` member marked `[BinaryTransfer]` skips base64 and is sent as a raw multipart part next to the JSON ([binary transfer](docs/wire-format.md#binary-transfer)). A member marked `[Attachment]` is not sent with the rows at all. The client fetches it on demand by row key, and the server authorizes each fetch with a separate check ([attachments](docs/attachments.md)).

```mermaid
flowchart TB
    subgraph client["Client"]
        LINQ["UI writes linq<br/>against generated types"]
        CAPTURE["QueryProvider<br/>captures expression tree<br/>(never executed here)"]
        TRANS["QueryTranslator<br/>→ restricted query AST"]
        LINQ --> CAPTURE --> TRANS
    end

    subgraph wire["Scry.Wire"]
        REQ["QueryRequest AST<br/>(closed operator + node set)"]
    end

    subgraph server["Server"]
        SCHEMA["Schema.Build<br/>allow-list from the real model"]
        VALID["QueryValidator<br/>authoritative gate<br/>(runs to completion first)"]
        BUILD["ExpressionBuilder<br/>rebind to real EF types"]
        EXEC["QueryExecutor + ProjectionPlan<br/>execute + shape rows"]
        DB[("EF → DB")]
        RESP["QueryResponse"]
        SCHEMA -. "allow-list" .-> VALID
        VALID --> BUILD --> EXEC --> DB
        DB -- "projected rows" --> RESP
    end

    TRANS -- "serialize + send" --> REQ
    REQ -- "deserialize" --> VALID
    RESP -- "rows" --> LINQ
```

See [docs/security.md](docs/security.md) for the full threat model.


### Writes — commands

Queries never write. Writes are [commands](docs/commands.md). A command is a class in the model marked `[Command]`, generated into the client next to the query models and sent through `Query.Commands`. The server binds the payload into its own class and checks it against the command's policy, row by row for a command that targets a row. It then hands the command to an in-process handler or a message bus. If the command finishes within a second, the server returns the outcome at once. Otherwise it answers `Pending` and streams the outcome on the same response. The command's changes reach every screen through the live queries that read the changed data.


## Packages

| Package | Purpose |
| --- | --- |
| [Scry.Annotations](https://nuget.org/packages/Scry.Annotations/) | Allow-list attributes applied to the server model. |
| [Scry.Wire](https://nuget.org/packages/Scry.Wire/) | The serializable query AST shared by client and server. |
| [Scry.Client](https://nuget.org/packages/Scry.Client/) | Client-side `IQueryable` provider (no EF dependency). Ships the source generator. |
| [Scry.Server](https://nuget.org/packages/Scry.Server/) | Server-side validation + execution against EF Core. |
| [Scry.Server.Explorer](https://nuget.org/packages/Scry.Server.Explorer/) | Opt-in, GraphiQL-style query explorer. |
| [scry-client](https://www.npmjs.com/package/scry-client) | The [TypeScript client](docs/typescript.md), on npm. Generated from the server's description rather than the model DLL, and sends the same requests as `Scry.Client`. |
| [Scry.Describe](https://nuget.org/packages/Scry.Describe/) | A .NET tool, `scry-describe`, that writes the server's description from the model DLL at build time, for the [TypeScript client](docs/typescript.md#at-build-time). |
| [Scry.Server.Delta](https://nuget.org/packages/Scry.Server.Delta/) | Opt-in `304 Not Modified`, and a change probe for live queries, backed by [Delta](https://github.com/SimonCropp/Delta). |
| [Scry.Server.SignalR](https://nuget.org/packages/Scry.Server.SignalR/) | Opt-in: the query surface over a SignalR hub, so many [live queries](docs/live-queries.md) share one connection. |
| [Scry.Client.SignalR](https://nuget.org/packages/Scry.Client.SignalR/) | Opt-in: a `ScryClient` over a SignalR hub connection. |
| [Scry.Server.Mcp](https://nuget.org/packages/Scry.Server.Mcp/) | Opt-in: the query surface, and optionally [commands](docs/commands.md), served to AI agents over [MCP](docs/mcp.md). |
| [Scry.Server.Redis](https://nuget.org/packages/Scry.Server.Redis/) | Opt-in: carries live-query change notifications between server nodes over Redis pub/sub. |
| [Scry.Server.MessagePipe](https://nuget.org/packages/Scry.Server.MessagePipe/) | Opt-in: the same over [MessagePipe](https://github.com/Cysharp/MessagePipe)'s distributed pub/sub. |
| [Scry.Server.NServiceBus](https://nuget.org/packages/Scry.Server.NServiceBus/) | Opt-in: the same over [NServiceBus](https://docs.particular.net/nservicebus/), including changes saved by a worker endpoint's handlers. Also carries [commands](docs/commands-nservicebus.md) to a worker, and answers each one when the worker replies. |
| [Scry.Server.MassTransit](https://nuget.org/packages/Scry.Server.MassTransit/) | Opt-in: [commands](docs/commands-masstransit.md) carried over [MassTransit](https://masstransit.io/). |
| [Scry.Server.Rebus](https://nuget.org/packages/Scry.Server.Rebus/) | Opt-in: [commands](docs/commands-rebus.md) carried over [Rebus](https://github.com/rebus-org/Rebus). |
| [Scry.Server.Wolverine](https://nuget.org/packages/Scry.Server.Wolverine/) | Opt-in: [commands](docs/commands-wolverine.md) carried over [Wolverine](https://wolverinefx.net/). |
| [Scry.Server.Disclosure.SqlServer](https://nuget.org/packages/Scry.Server.Disclosure.SqlServer/) | Opt-in: stores the [disclosure audit](docs/disclosure-audit.md), a record of everything the server sent to each caller, in SQL Server. |
| [Scry.Server.Disclosure.Explorer](https://nuget.org/packages/Scry.Server.Disclosure.Explorer/) | Opt-in: a browser explorer over that record, for anyone who has to find out who saw what. |

`Scry.SourceGenerator` is packed inside `Scry.Client` rather than published separately.

Every package puts its public types in the single `Scry` namespace, so one `using Scry;` covers all of them. There are two exceptions. The generated query models are in `Scry.Generated`, and the client's async terminals (`ToListAsync`, `FirstOrDefaultAsync`, …) are in `Scry.Linq`. The generated client imports `Scry.Linq` itself. A project that references EF Core as well as `Scry.Client` only gets those terminals if it imports `Scry.Linq` explicitly.


## At a glance

Annotate the server model:

<!-- snippet: queryableEntity -->
<a id='snippet-queryableEntity'></a>
```cs
[Queryable]
public class Employee
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public Status Status { get; set; }
    public bool Active { get; set; }
    public DateOnly Created { get; set; }

    public int? ManagerId { get; set; }
    public Employee? Manager { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    // A claim check rather than a value: no query reads it, and what a client gets back is a handle
    // carrying this row's key. A photo is the case the attribute exists for — bytes nothing wants on
    // every row of every query, fetched by the one thing that actually wants to draw them. The check
    // that authorizes the fetch is registered by the server; this project references the annotations
    // alone, so [AttachmentWith] has no policy type to name here.
    [Attachment(ContentType = "image/svg+xml")]
    public byte[]? Photo { get; set; }

    // Never exposed to clients.
    [QueryIgnore]
    public decimal Salary { get; set; }

    // The other half of that pair: queryable, but never in a URL and never in a cache. [QueryIgnore]
    // hides a member outright; [Sensitive] keeps it askable while refusing the two ways its value
    // escapes — a query comparing it against a constant travels as a body rather than a URL, where the
    // constant would land in every access log on the way, and a response projecting it is sent
    // no-store, where a cacheable one would be written to the caller's disk.
    [Sensitive]
    public string Password { get; set; } = "";
}
```
<sup><a href='/samples/Sample.Model/Entities/Employee.cs#L3-L39' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableEntity' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Register and map on the server:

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

`AddPocoSource` supplies the rows for a `[QueryablePoco]` type — see [POCO sources](docs/server.md#poco-sources).

<!-- snippet: mapScry -->
<a id='snippet-mapScry'></a>
```cs
app.MapScry("/api/query");
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L140-L142' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapScry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Point the client at the model by path — no reference:

<!-- snippet: clientModelPath -->
<a id='snippet-clientModelPath'></a>
```csproj
<!-- The server model, pointed at by path. NOT referenced. -->
<ScryModelDll>$(MSBuildThisFileDirectory)..\Sample.Model\bin\$(Configuration)\net11.0\Sample.Model.dll</ScryModelDll>
```
<sup><a href='/samples/Sample.WebClient/Sample.WebClient.csproj#L7-L10' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientModelPath' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Then write LINQ:

<!-- snippet: clientQuery -->
<a id='snippet-clientQuery'></a>
```cs
employees = await Query
    .Employee
    .Where(_ => _.Active)
    .OrderBy(_ => _.Name)
    .Select(_ => new EmployeeRow(_.Name, _.Status, _.Manager!.Name, _.Department!.Name))
    .ToListAsync();
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L82-L89' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The [TypeScript client](docs/typescript.md) writes the same query against a model generated from the server's description, and sends the same request:

<!-- snippet: typescriptClientQuery -->
<a id='snippet-typescriptClientQuery'></a>
```ts
const rows = await scry.employee
    .where(_ => _.active)
    .orderBy(_ => _.name)
    .select(_ =>
        ({
          name: _.name,
          status: _.status,
          manager: _.manager.name,
          department: _.department.name
        }))
    .toList();
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L84-L96' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptClientQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Then send a command and read its outcome:

<!-- snippet: consoleCommand -->
<a id='snippet-consoleCommand'></a>
```cs
static async Task<int> Reprice(ScryQuery query, int id)
{
    var outcome = await query.Commands
        .RepriceOrder(
            new()
            {
                Id = id
            });
    if (outcome.Status == ScryCommandStatus.Pending)
    {
        Console.WriteLine($"Order {id} is being repriced…");
        outcome = await outcome.Completion;
    }

    switch (outcome.Status)
    {
        case ScryCommandStatus.Completed:
            Console.WriteLine($"Order {id} repriced.");
            return 0;
        case ScryCommandStatus.Failed:
            await Console.Error.WriteLineAsync($"Order {id} was not repriced: {outcome.Error}");
            return 1;
        default:
            await Console.Error.WriteLineAsync($"Whether order {id} was repriced is unknown: {outcome.Error}");
            return 1;
    }
}
```
<sup><a href='/samples/Sample.ConsoleClient/Program.cs#L108-L136' title='Snippet source file'>snippet source</a> | <a href='#snippet-consoleCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Live queries

Any query can be made live. Call `Live()` instead of `ToListAsync()`, or use `LiveCount()`, `LiveAny()` or `LiveFirstOrDefault()`. The query returns its result now, and again whenever the result changes:

<!-- snippet: liveCallback -->
<a id='snippet-liveCallback'></a>
```cs
protected override void Start()
{
    // The LINQ is what it would be for ToListAsync. Live() in its place means the answer keeps
    // arriving: now, and again whenever the rows it reads change.
    rows = Query
        .Order
        .OrderBy(_ => _.Id)
        .Select(_ => new OrderRow(_.Id, _.Region, _.Amount))
        .Live()
        .Subscribe(
            answer =>
            {
                orders = answer;
                InvokeAsync(StateHasChanged);
            },
            Failed);

    // Any terminal can be live. This one is a second subscription of its own, and the server
    // sends it a number rather than the rows.
    counting = Query
        .Order
        .LiveCount()
        .Subscribe(
            answer =>
            {
                count = answer;
                InvokeAsync(StateHasChanged);
            },
            Failed);
}

// A subscription outlives nothing: leaving the page ends it, and the server is told.
protected override async ValueTask Stop()
{
    if (rows is not null)
    {
        await rows.DisposeAsync();
    }

    if (counting is not null)
    {
        await counting.DisposeAsync();
    }
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Live/LiveCallback.razor.cs#L25-L70' title='Snippet source file'>snippet source</a> | <a href='#snippet-liveCallback' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A live query can be read as a stream (`await foreach`), through a callback, or as a plain `IObservable` for Rx. Scry itself references no reactive library. Each new result comes from running the query again through the allow-list and the row policies. It is sent only if it differs from the previous one, so a change the caller is not allowed to see sends nothing. Live queries are off until a server sets `MaxSubscriptions`.

<img src="samples/Sample.Tests/UiScreenshotTests.SampleLive.verified.png" border="1" alt="The sample's live page: a table of orders and a live count, with buttons that write to the server and a switch between the SSE and SignalR transports">

A live query runs again when an EF `SaveChanges` interceptor, the host, or the database's own change marker signals a change, and a poll catches anything they miss. Opt-in packages carry changes between server nodes over Redis, MessagePipe or NServiceBus, and serve the whole query surface over a SignalR hub. See [Live queries](docs/live-queries.md).


## Commands

A write is a class in the model marked `[Command]`. The client sends it through the generated `Query.Commands`. The server binds it into its own class, checks it against the command's policy, and hands it to a handler:

<!-- snippet: commandMessages -->
<a id='snippet-commandMessages'></a>
```cs
/// <summary>Deletes one employee — an inactive one, by the sample's policy.</summary>
[Command(typeof(Employee))]
public class DeleteEmployee
{
    public int Id { get; set; }
}

/// <summary>Renames one employee. A name containing "slow" takes a while, to show a command going pending.</summary>
[Command(typeof(Employee))]
public class RenameEmployee
{
    public int Id { get; set; }

    [StringLength(100, MinimumLength = 1)]
    public string Name { get; set; } = "";
}

/// <summary>Deactivates or reactivates one employee: what makes a row deletable, and deletable again.</summary>
[Command(typeof(Employee))]
public class SetEmployeeActive
{
    public int Id { get; set; }
    public bool Active { get; set; }
}

/// <summary>Hires an employee, answering with the new row's id.</summary>
[Command(Result = typeof(EmployeeCreated))]
public class CreateEmployee
{
    [StringLength(100, MinimumLength = 1)]
    public string Name { get; set; } = "";

    public int DepartmentId { get; set; }
    public Status Status { get; set; }
}

public class EmployeeCreated
{
    public int Id { get; set; }
}
```
<sup><a href='/samples/Sample.Model/Commands/EmployeeCommands.cs#L3-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandMessages' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A targeted command adds a `Can{Command}` member to its target's query model. The member is computed in the database from the command's policy, so a screen can enable a row's button from the row itself. Inside a live query, the member is computed again for every result. A command that takes longer than the server's sync window is answered `Pending`. The client follows it to the end on the same response, and lists it in a pending-work panel. The command's changes reach the screen through the live queries that read the changed data. Commands are off until a server sets `MaxPendingCommands`, and they can be carried to a worker over NServiceBus, MassTransit, Rebus or Wolverine. See [Commands](docs/commands.md).

<img src="samples/Sample.Tests/CommandUiTests.SampleCommands.verified.png" border="1" alt="The sample's commands page: a live table of employees, each row with Deactivate, Rename and Delete buttons, only the inactive row's Delete enabled, and a form to hire">


## Query explorer

`Scry.Server.Explorer` contains an opt-in, GraphiQL-style query explorer. It runs Roslyn in the browser for real IntelliSense and diagnostics against the allow-listed schema, and shows exactly what is sent over the wire:

```csharp
app.MapScryExplorer("/scry");
```

<img src="samples/Sample.Tests/UiScreenshotTests.ExplorerRun.verified.png" border="1" alt="The Scry explorer: the schema pane, the LINQ, the wire request it translated to, and the rows the server returned">

The explorer is off unless mapped, and Development-only by default. A [query builder](docs/explorer.md#query-builder) next to the editor shows the query as rows of columns, filters, sorts and paging. Changes made there are written back into the query, so a query can be built without typing it. See [Query explorer](docs/explorer.md).

A Blazor client can also use the [debug sidecar](docs/sidecar.md). It opens over the running app (<kbd>Alt</kbd>+<kbd>Q</kbd>) and shows every Scry exchange the page has made: decoded requests, pretty-printed responses and headers. One click opens the explorer with the captured query already filled in.

<img src="samples/Sample.Tests/UiScreenshotTests.SampleSidecar.verified.png" border="1" alt="The sidecar open over the sample app: the captured exchanges, queries and attachment fetches alike, and one query's decoded request, response, and headers">


## Disclosure audit

The server can keep a record of everything it sends. The [disclosure audit](docs/disclosure-audit.md) is opt-in, and its store answers three questions: which callers received a row and which version of it, what a caller received in a range of time, and whether a caller ever received a member.

```csharp
builder.Services.AddScry<SampleContext>(
    _ => _.UseSqlServerDisclosureAudit(connectionString));
```

Each response is recorded before it is sent. If the store does not accept the record, the response is not sent. Content is stored once, however often it is sent, and separately from the record of who received it. So a row's content can be erased while the record that it was sent is kept. `Scry.Server.Disclosure.Explorer` contains an explorer over the record, and reading the record through it is recorded too:

<img src="samples/Sample.Tests/DisclosureScreenshotTests.Row.verified.png" border="1" alt="The disclosure explorer answering who received one employee's row: two callers, the members each answer sent with the sensitive one flagged, the version each was sent, and the reviewer who has since opened one of those answers">

The audit is off until a server is given somewhere to write the record. That record is the most sensitive data the host keeps. See [Disclosure audit](docs/disclosure-audit.md).


## Documentation

- [Getting started](docs/getting-started.md)
- [Comparisons](docs/comparisons.md)
- [Annotations](docs/annotations.md)
- [Source generator](docs/source-generator.md)
- [The model as a package](docs/model-package.md)
- [F#](docs/fsharp.md)
- [TypeScript](docs/typescript.md)
- [Writing queries](docs/querying.md)
- [Server](docs/server.md)
- [Row policies](docs/policies.md)
- [Masked members](docs/masking.md)
- [Query filters](docs/query-filters.md)
- [Capabilities](docs/capabilities.md)
- [Attachments](docs/attachments.md)
- [Batching](docs/batching.md)
- [Live queries](docs/live-queries.md)
- [Commands](docs/commands.md)
- [MCP](docs/mcp.md)
- [Observability](docs/observability.md)
- [Disclosure audit](docs/disclosure-audit.md)
- [Caching and 304](docs/caching.md)
- [Performance](docs/performance.md)
- [Security model](docs/security.md)
- [Wire format](docs/wire-format.md)
- [Schema versioning](docs/schema-versioning.md)
- [Query explorer](docs/explorer.md)
- [Debug sidecar](docs/sidecar.md)
- [Sample](docs/sample.md)


## Icon

[Ripple](https://thenounproject.com/icon/ripple-2664516/) by [Zach Bogart](https://thenounproject.com/creator/zachbogart/) via [The Noun Project](https://thenounproject.com)
