# <img src="/src/icon.png" height="30px"> Scry

Type-safe, serializable LINQ from a client to a server-side EF Core model.

When a UI changes quickly, server-side querying usually forces a choice. Either hand-code a bespoke endpoint and contract for each use case, or adopt GraphQL/OData and write queries in a separate query language. Scry removes that trade-off. Queries are written in the client's own language, C# or TypeScript, and are strongly typed end to end:

1. The EF Core model lives **server-side**. The client never references it.
1. Strongly-typed query types, and an entry point to query from, are **generated** from the part of the model an **allow-list** opens. For a .NET client, a source generator reads the model assembly directly by path (`System.Reflection.Metadata`). For a [TypeScript client](docs/typescript.md), a generator reads a description of the same surface.
1. The UI writes ordinary **LINQ** against the generated types, or the same operators in TypeScript.
1. The query is captured and **serialized to a restricted query AST**. Both clients send the same request for the same query.
1. The server **deserializes, re-validates against the allow-list at runtime, rebinds to the real EF types, executes**, and returns the projected rows.

To add or extend a query, write it in the client. No new endpoint or contract is needed, and the server stays in full control of which types, properties, shapes, and rows can ever be returned.

**See it running:** [showcase.webscry.net](https://showcase.webscry.net/) is [Brindle Claims](showcase/readme.md), a whole application built on Scry. Signing in is a choice of persona, and the data is made up.


## Intended use

Scry is designed for a **client that runs outside the server's process** and talks to its own back end. That client is written in one of two ways:

- **.NET**: a Blazor WebAssembly front end, a WPF or Windows Forms desktop app, a console tool, or another service. [Client hosts](docs/clients.md) covers what each host needs.
- **TypeScript**: a browser front end or a Node app. See [TypeScript](docs/typescript.md).

Both are strongly typed against the server's EF Core model, and neither depends on EF. A .NET client therefore stays small in a trimmed WebAssembly publish and light in an installed desktop app.

Scry also assumes the client and the back end are built by the **same team** and deployed together. A generated client is bound to the model surface it was generated against, and the two are expected to change in lockstep. Scry is deliberately *not* a general-purpose web API: it is not intended as a stable public contract for multiple external consumers, third-party apps, or clients on release cycles the team does not control. See [docs/schema-versioning.md](docs/schema-versioning.md) for how drift between the two is detected and mitigated.

"Same team" is about coupling, not trust. The client is still treated as hostile — the generated code, the LINQ, and the wire request are all attacker-controlled — and every guarantee is re-enforced server-side at runtime. See [docs/security.md](docs/security.md).


## Compared to other approaches

Scry fills a narrow slot next to hand-written endpoints, schema-language query APIs, URL query conventions, expression-tree serializers, and database-generated APIs. [Comparisons](docs/comparisons.md) compares Scry with each of them, both by category and by named product, and lists when Scry is the wrong choice.


## How it works

The build-time and runtime flows are deliberately independent. Nothing is referenced across the client/server boundary: the only things that cross it are the model DLL *by path* (build time) and the serialized wire AST (run time).


### Build time — generating the client

The source generator reads the EF model assembly *by path* and emits strongly-typed client query types from the allow-listed surface only. The assembly is never referenced, loaded, or executed.

```mermaid
flowchart TB
    subgraph model["Server model"]
        EF["EF model<br/>+ Scry.Annotations<br/>([Queryable], [QueryIgnore], …)"]
        DLL["Model DLL"]
        EF --> DLL
    end

    subgraph client["Client (no EF dependency)"]
        GEN["Source generator<br/>reads the DLL via<br/>System.Reflection.Metadata"]
        GENTYPES["Generated query types<br/>(Scry.Generated)"]
        GEN --> GENTYPES
    end

    DLL -. "by path, never referenced" .-> GEN
```

The [TypeScript client](docs/typescript.md#generating-the-model) is generated from a description of the same allow-listed surface rather than from the DLL itself. `Scry.Describe` writes that description from the DLL by path during the build, or a running server serves it.


### Run time — a query round-trip

The client's LINQ is captured (never executed client-side) and serialized to a restricted AST. The server re-validates that AST against the allow-list, to completion and before anything is rebound. It then narrows each source by its row policies, rebinds the client's operators to the real EF types on top, executes the query, and returns only the projected rows. The diagram below is the outline; [Execution pipeline](docs/server.md#execution-pipeline) draws every step the server takes, with the response each failure gets.

Binary members have two other paths: a `[BinaryTransfer]` member travels as a raw multipart part beside the JSON ([binary transfer](docs/wire-format.md#binary-transfer)), and an `[Attachment]` member is never sent with the rows, but fetched on demand by row key under a check of its own ([attachments](docs/attachments.md)).

```mermaid
flowchart TB
    subgraph client["Client"]
        LINQ["UI writes LINQ<br/>against generated types"]
        CAPTURE["QueryProvider<br/>captures expression tree<br/>(never executed here)"]
        TRANS["QueryTranslator<br/>→ restricted query AST"]
        LINQ --> CAPTURE --> TRANS
    end

    subgraph wire["Scry.Wire"]
        REQ["QueryRequest AST<br/>(closed operator + node set)"]
    end

    subgraph server["Server"]
        SCHEMA["Schema.Build<br/>allow-list from the real model"]
        VALID["QueryValidator<br/>validates against<br/>the allow-list and<br/>the limits, to completion"]
        POLICY["Applies the row policies<br/>to each source, before<br/>any client operator"]
        BUILD["ExpressionBuilder<br/>rebinds each operator<br/>onto the model's<br/>CLR types"]
        EXEC["QueryExecutor<br/>executes through EF Core"]
        DB[("Database")]
        SHAPE["ProjectionPlan<br/>shapes each row"]
        RESP["QueryResponse"]
        SCHEMA -. "allow-list" .-> VALID
        SCHEMA -. "CLR types" .-> BUILD
        VALID --> POLICY --> BUILD --> EXEC --> DB
        DB -- "the projected columns" --> SHAPE --> RESP
    end

    TRANS -- "serialize + send" --> REQ
    REQ -- "deserialize" --> VALID
    RESP -- "rows" --> LINQ
```

See [docs/security.md](docs/security.md) for the full threat model.


### Writes — commands

Queries never write. Writes are [commands](docs/commands.md). A command is a class in the model marked `[Command]`, generated into the client next to the query models and sent through `Query.Commands`. The server binds the payload into its own class and checks it against the command's policy, row by row for a command that targets a row. A command can carry [files](docs/commands.md#files), which are sent after it and read once it has been accepted. The server then runs the command's handler in the request, or hands the command to a message bus, and answers with the outcome on the same response: when the handler returns, or streamed when a command on a bus finishes later ([Commands](#commands) below). The command's changes reach every screen through the live queries that read the changed data.


## Packages

Every package below is on nuget.org except `scry-client`, which is on npm. Keep the Scry packages a solution uses on one version, since the model, the generator and the server all read the same attributes.<!-- include: packages. path: /docs/includes/packages.include.md -->

| Package | Purpose |
| --- | --- |
| [Scry.Annotations](https://nuget.org/packages/Scry.Annotations/) | The allow-list attributes applied to the server model. `[Queryable]`, `[QueryableView]`, `[QueryablePoco]`, `[QueryableComplex]` and `[QueryableCollection]` opt types and collections in. `[QueryIgnore]`, `[Sensitive]` and `[Masked]` hide or guard members. `[BinaryTransfer]`, `[Attachment]` and `[AttachmentWith]` carry binary members. `[ReturnableWith]` attaches a row policy, and `[PreviousNames]` keeps old names working. `[Command]`, `[CommandIgnore]` and `[Capability]` declare writes and what a caller may do. See [Annotations](/docs/annotations.md). |
| [Scry.Wire](https://nuget.org/packages/Scry.Wire/) | The serializable query AST shared by client and server: a closed set of operators and nodes. See [Wire format](/docs/wire-format.md). |
| [Scry.Client](https://nuget.org/packages/Scry.Client/) | The client: an `IQueryable` provider with no EF dependency, plus live queries and commands. Ships the source generator. See [Client hosts](/docs/clients.md). |
| [Scry.Server](https://nuget.org/packages/Scry.Server/) | Validates each query against the allow-list, applies row policies, rebinds it to the EF Core model and runs it. See [Server](/docs/server.md). |
| [Scry.Server.Explorer](https://nuget.org/packages/Scry.Server.Explorer/) | Opt-in: a GraphiQL-style [query explorer](/docs/explorer.md) that runs Roslyn in the browser. |
| [scry-client](https://www.npmjs.com/package/scry-client) | The [TypeScript client](/docs/typescript.md). Generated from the server's description rather than the model DLL, and sends the same requests as `Scry.Client`. |
| [Scry.Describe](https://nuget.org/packages/Scry.Describe/) | A .NET tool, `scry-describe`, that writes the server's description from the model DLL at build time, for the [TypeScript client](/docs/typescript.md#at-build-time). |
| [Scry.Server.Delta](https://nuget.org/packages/Scry.Server.Delta/) | Opt-in: `304 Not Modified` for a repeated query, and a change probe for live queries, both read from the database's change marker through [Delta](https://github.com/SimonCropp/Delta). See [Caching and 304](/docs/caching.md). |
| [Scry.Server.FluentValidation](https://nuget.org/packages/Scry.Server.FluentValidation/) | Opt-in: validates a command's payload with a [FluentValidation](https://docs.fluentvalidation.net) validator, each failure told against the payload member it is about. See [Command policies](/docs/command-policies.md#fluentvalidation). |
| [Scry.Server.SignalR](https://nuget.org/packages/Scry.Server.SignalR/) | Opt-in: the query surface over a SignalR hub, so many [live queries](/docs/live-queries.md) share one connection. |
| [Scry.Client.SignalR](https://nuget.org/packages/Scry.Client.SignalR/) | Opt-in: a `ScryClient` over a SignalR hub connection. |
| [Scry.Server.Mcp](https://nuget.org/packages/Scry.Server.Mcp/) | Opt-in: the schema, queries and optionally commands, served to AI agents over [MCP](/docs/mcp.md). |
| [Scry.Server.Redis](https://nuget.org/packages/Scry.Server.Redis/) | Opt-in: carries live-query change notifications between server nodes over Redis pub/sub. |
| [Scry.Server.MessagePipe](https://nuget.org/packages/Scry.Server.MessagePipe/) | Opt-in: the same over [MessagePipe](https://github.com/Cysharp/MessagePipe)'s distributed pub/sub, with any transport behind it. |
| [Scry.Server.NServiceBus](https://nuget.org/packages/Scry.Server.NServiceBus/) | Opt-in: the same over [NServiceBus](https://docs.particular.net/nservicebus/), including changes saved by a worker endpoint's handlers. Also carries [commands](/docs/commands-nservicebus.md) to a worker, and completes each one when the worker replies. |
| [Scry.Server.MassTransit](https://nuget.org/packages/Scry.Server.MassTransit/) | Opt-in: carries [commands](/docs/commands-masstransit.md) over [MassTransit](https://masstransit.io/). |
| [Scry.Server.Rebus](https://nuget.org/packages/Scry.Server.Rebus/) | Opt-in: carries [commands](/docs/commands-rebus.md) over [Rebus](https://github.com/rebus-org/Rebus). |
| [Scry.Server.Wolverine](https://nuget.org/packages/Scry.Server.Wolverine/) | Opt-in: carries [commands](/docs/commands-wolverine.md) over [Wolverine](https://wolverinefx.net/). |
| [Scry.Server.Commands.SqlServer](https://nuget.org/packages/Scry.Server.Commands.SqlServer/) | Opt-in: keeps the [command mailbox](/docs/command-mailbox.md), how each command ended until its caller has been told, in SQL Server, for every node to read. |
| [Scry.Server.Commands.PostgreSql](https://nuget.org/packages/Scry.Server.Commands.PostgreSql/) | Opt-in: keeps the same [command mailbox](/docs/command-mailbox.md#the-postgresql-store) in PostgreSQL. |
| [Scry.Server.Disclosure.SqlServer](https://nuget.org/packages/Scry.Server.Disclosure.SqlServer/) | Opt-in: stores the [disclosure audit](/docs/disclosure-audit.md), a record of everything the server sent to each caller, in SQL Server. |
| [Scry.Server.Disclosure.Explorer](https://nuget.org/packages/Scry.Server.Disclosure.Explorer/) | Opt-in: a browser explorer over that record, for anyone who has to find out who saw what. |
| [Scry.Server.Usage.SqlServer](https://nuget.org/packages/Scry.Server.Usage.SqlServer/) | Opt-in: keeps [client usage](/docs/client-usage.md), what each deployed client version has sent, in SQL Server, for every node to write to. |

The [source generator](/src/Scry.SourceGenerator) is not published on its own. It is packed inside `Scry.Client` as an analyzer, so a client project references `Scry.Client` alone.

Every package puts its public types in the `Scry` namespace, except the generated query models (`Scry.Generated`) and the client's async terminals (`Scry.Linq`). See [Namespaces](/docs/clients.md#namespaces).<!-- endInclude -->


## At a glance

Annotate the server model:

<!-- snippet: queryableEntity -->
<a id='snippet-queryableEntity'></a>
```cs
/// <summary>Someone who works here, or did.</summary>
[Queryable]
public class Employee
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public Status Status { get; set; }

    /// <summary>False once they have left.</summary>
    public bool Active { get; set; }

    /// <summary>The day they started.</summary>
    public DateOnly Created { get; set; }

    public int? ManagerId { get; set; }

    /// <summary>Who they report to, or <see langword="null"/> for someone who reports to nobody.</summary>
    public Employee? Manager { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    // Never returned by a query: a client fetches the bytes by row key, under a check the server registers.
    [Attachment(ContentType = "image/svg+xml")]
    public byte[]? Photo { get; set; }

    // Never exposed to clients.
    [QueryIgnore]
    public decimal Salary { get; set; }

    // Queryable, but its values never travel in a URL or sit in a cache.
    [Sensitive]
    public string Password { get; set; } = "";
}
```
<sup><a href='/samples/Sample.Model/Entities/Employee.cs#L3-L38' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableEntity' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Register and map on the server:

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

The two lines inside are what the sample model requires. A model with no `[QueryablePoco]` and no `[Attachment]` passes an empty delegate ([Getting started](docs/getting-started.md#2-the-server)).

<!-- snippet: minimalMapScry -->
<a id='snippet-minimalMapScry'></a>
```cs
// Behind the app's own authentication: Scry adds none.
app.MapScry("/api/query").RequireAuthorization();
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L30-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-minimalMapScry' title='Start of snippet'>anchor</a></sup>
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

A project reference to the model with `ReferenceOutputAssembly="false"` makes the model build first, and adds no reference ([Getting started](docs/getting-started.md#3-the-client)). Where the model's project has `GenerateDocumentationFile` on, its comments are on the generated types too ([Comments](docs/source-generator.md#comments)). Then write LINQ:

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
const employees = await scry.employee
    .where(_ => _.active)
    .orderBy(_ => _.name)
    .select(_ => (
        {
          name: _.name,
          status: _.status,
          manager: _.manager.name,
          department: _.department.name
        }))
    .toList();
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L54-L66' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptClientQuery' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/samples/Sample.ConsoleClient/Program.cs#L137-L165' title='Snippet source file'>snippet source</a> | <a href='#snippet-consoleCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Live queries

Any query can be made live. Call `Live()` instead of `ToListAsync()`, or use `LiveCount()`, `LiveLongCount()`, `LiveAny()`, `LiveFirstOrDefault()` or `LiveSingleOrDefault()`. The query returns its result now, and again whenever the result changes:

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

    // A count can be live too. This one is a second subscription of its own, and the server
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

Each command is a class in the model marked `[Command]`. Of the sample's employee commands below, the three that name `Employee` each target one row, and `CreateEmployee` answers with a result:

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

A targeted command adds a `Can{Command}` member to its target's query model. The member is computed in the database from the command's policy, so a screen can enable a row's button from the row itself. Inside a live query, the member is computed again for every result. A command still running after the client's wait (`CommandWait`, three seconds by default) is reported `Pending`. The client follows it to the end on the same response, and lists it in `PendingWork`, which a Blazor app can show with the `ScryPendingWork` component. Commands are off until a server sets `MaxPendingCommands`, and they can be carried to a worker over NServiceBus, MassTransit, Rebus or Wolverine. A server that keeps a [command mailbox](docs/command-mailbox.md) tells a caller how each such command ended wherever they next connect: on another node, after a restart, or in another browser. See [Commands](docs/commands.md).

<img src="samples/Sample.Tests/CommandUiTests.SampleCommands.verified.png" border="1" alt="The sample's commands page: a live table of employees, each row with Deactivate, Rename and Delete buttons, only the inactive row's Delete enabled, and a form to hire">


## Query explorer

`Scry.Server.Explorer` contains an opt-in, GraphiQL-style query explorer. It runs Roslyn in the browser for real IntelliSense and diagnostics against the allow-listed schema, and shows exactly what is sent over the wire:

```csharp
app.MapScryExplorer("/scry");
```

<img src="samples/Sample.Tests/UiScreenshotTests.ExplorerRun.verified.png" border="1" alt="The Scry explorer: the schema pane, the LINQ, the wire request it translated to, and the rows the server returned">

The explorer is off unless mapped, and Development-only by default. A [query builder](docs/explorer.md#query-builder) next to the editor shows the query as rows of columns, filters, sorts and paging. Changes made there are written back into the query, so a query can be built without typing it. See [Query explorer](docs/explorer.md).

A Blazor WebAssembly client can also use the [debug sidecar](docs/sidecar.md). It opens over the running app (<kbd>Alt</kbd>+<kbd>Q</kbd>) and shows every Scry exchange the page has made: decoded requests, pretty-printed responses and headers. One click opens the explorer with the captured query already filled in.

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

The [documentation index](docs/readme.md) lists every page, grouped by what it is for. Places to start:

- [Getting started](docs/getting-started.md): the three projects and a first query.
- [Writing queries](docs/querying.md): the LINQ a client can send.
- [Server](docs/server.md): registration, options and limits.
- [Security model](docs/security.md): what is enforced, and where.
- [Sample](docs/sample.md): running the sample solution.
- [Brindle Claims](showcase/readme.md): a whole application built on Scry, with a tour of every feature it uses. It runs at [showcase.webscry.net](https://showcase.webscry.net/), where signing in is a choice of persona and the data is made up.

[contributing.md](contributing.md) covers editing these docs.


## Icon

[Ripple](https://thenounproject.com/icon/ripple-2664516/) by [Zach Bogart](https://thenounproject.com/creator/zachbogart/) via [The Noun Project](https://thenounproject.com)
