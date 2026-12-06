# Scry documentation

Type-safe, serializable LINQ from a client to a server-side EF Core model.


## Guides

| Page | Contents |
| --- | --- |
| [Getting started](getting-started.md) | The core project layout, wiring the model, server, and client end to end. |
| [Client hosts](clients.md) | Blazor WebAssembly, WPF, Windows Forms, console, and service clients: what each needs, and how they differ. |
| [TypeScript](typescript.md) | The TypeScript client. It is generated from the server's introspection, sends the same request bytes as the C# client, and reads every answer with its type. |
| [Comparisons](comparisons.md) | Scry against GraphQL, OData, hand-written endpoints, gRPC, and expression-tree serializers — and when to pick one of those instead. |
| [Annotations](annotations.md) | `[Queryable]`, `[QueryableView]`, `[QueryablePoco]`, `[QueryIgnore]`, `[ReturnableWith]`, `[Command]`, and what each exposes. |
| [Source generator](source-generator.md) | How the model assembly is read by path, the MSBuild wiring, what is emitted, and troubleshooting. |
| [The model as a package](model-package.md) | A model shipped as a NuGet package: the client's package reference, one version on both sides, `ModelAssembly`, and what the package must contain. |
| [Writing queries](querying.md) | The supported LINQ surface: operators, expressions, functions, projections, grouping, terminals. |
| [LINQ coverage](linq-coverage.md) | Scry vs the EF Core–translatable surface: what is supported, and why the rest is not. |
| [Paging](paging.md) | The `ToPageAsync` page envelope and its limits, offset paging, and keyset paging with sealed cursors. |
| [Batching](batching.md) | Sending several queries as one request, and what stays per-entry. |
| [Live queries](live-queries.md) | A query whose result is sent again whenever it changes, read as a stream, a callback or an observable. Also what signals a change, backplanes, SignalR, and the limits. |
| [Commands](commands.md) | Writes: declaring and sending `[Command]` classes, the handlers and policies that decide them, the per-row `Can*` members, and commands carried over a message bus. |
| [Commands over NServiceBus](commands-nservicebus.md) | Sending commands to a worker endpoint over NServiceBus, the worker's reply, and how the reply is sent with the worker's change event. |
| [Commands over MassTransit](commands-masstransit.md) | Publishing commands to MassTransit consumers, and how a consumer's success or fault completes them. |
| [Commands over Rebus](commands-rebus.md) | Sending commands to Rebus handlers, and the reply sent inside each message's transaction. |
| [Commands over Wolverine](commands-wolverine.md) | Sending commands to Wolverine handlers, the middleware that responds, and the error policy that reports a failure. |
| [MCP](mcp.md) | Serving the schema, queries and optionally commands to an AI agent over the Model Context Protocol: off, read, or read-write. |
| [Server](server.md) | `AddScry`, `MapScry`, `ScryOptions`, limits, POCO sources, hosting without HTTP, error handling. |
| [Row policies](policies.md) | `IReturnablePolicy<T>` for tenant scoping, soft delete, and row-level security. |
| [Masked members](masking.md) | `[Masked]` and `IMaskPolicy<T>`: a member whose value only the callers and rows a policy allows can read. Everyone else reads null. |
| [Capabilities](capabilities.md) | `[Capability]` and `ICapabilityPolicy<T>`: something a caller may or may not do that is not a command, read by the client as a command's capability is, for the caller and row by row. |
| [Query filters](query-filters.md) | `IgnoreQueryFilters()`: reading past the model's query filters, such as soft delete, where the host allows it and for the callers it allows; and commands that restore a hidden row. |
| [Attachments](attachments.md) | `[Attachment]`: a binary member fetched on demand by row key, not returned by the query. |
| [Observability](observability.md) | The traces, metrics, and per-query audit hook the server emits. |
| [Disclosure audit](disclosure-audit.md) | A record of everything the server sent to each caller: what is captured, the guarantee, the stores, and the explorer that reads the record back. |
| [Caching and 304](caching.md) | Answering a repeated query with `304 Not Modified`, using Delta for the database timestamp. |
| [Performance](performance.md) | Measured costs of writing and reading a response, and how to re-run the benchmarks. |
| [Security model](security.md) | The threat model, every enforcement layer, and what Scry does *not* protect. |
| [Wire format](wire-format.md) | The JSON query AST: request, response, every node type, versioning. |
| [Schema versioning](schema-versioning.md) | The wire version and schema stamp axes, and detecting a stale deployed client. |
| [Query explorer](explorer.md) | The opt-in browser-Roslyn explorer UI and the introspection endpoint. |
| [Sample](sample.md) | Running the bundled sample and what each part of it demonstrates. |


## How it works

1. The EF Core model lives **server-side**. The client never references it; the client project is *pointed at it by path*.
2. A **source generator** in the client reads the model assembly directly by path (`System.Reflection.Metadata`), applies an **allow-list**, and generates strongly-typed client query DTOs plus a queryable entry point.
3. The app writes ordinary **LINQ** against the generated types.
4. The LINQ is captured and **serialized to a restricted query AST**.
5. The server **deserializes, re-validates against the allow-list at runtime, rebinds to the real EF types, executes**, and returns the projected rows.

```mermaid
flowchart TD
    M["Sample.Model<br/>EF Core + [Queryable]"] -- "built DLL, read as metadata<br/>through ScryModelDll" --> G["Scry.SourceGenerator<br/>EmployeeQueryModel.g.cs<br/>ScryEnums.g.cs<br/>ScryQuery.g.cs"]
    G --> C["Any client, writing ordinary LINQ:<br/>Blazor WASM, WPF, Windows Forms,<br/>console, a service"]
    C -- "QueryRequest (JSON AST)<br/>GET or POST /api/query" --> S["Sample.WebServer<br/>validate, apply policies, rebind,<br/>run on EF Core, project to JSON"]
    M -- "referenced normally" --> S
```


## Packages

| Package | Purpose |
| --- | --- |
| [Scry.Annotations](https://nuget.org/packages/Scry.Annotations/) | Allow-list attributes applied to the server model. |
| [Scry.Wire](https://nuget.org/packages/Scry.Wire/) | The serializable query AST shared by client and server. |
| [Scry.Client](https://nuget.org/packages/Scry.Client/) | Client-side `IQueryable` provider (no EF dependency). Ships the source generator. |
| [Scry.Server](https://nuget.org/packages/Scry.Server/) | Server-side validation + execution against EF Core. |
| [Scry.Server.Explorer](https://nuget.org/packages/Scry.Server.Explorer/) | Opt-in query explorer UI. |
| [scry-client](https://www.npmjs.com/package/scry-client) | The [TypeScript client](typescript.md), on npm. Generated from the server's description rather than the model DLL, and sends the same requests as `Scry.Client`. |
| [Scry.Describe](https://nuget.org/packages/Scry.Describe/) | A .NET tool, `scry-describe`, that writes the server's description from the model DLL at build time, for the [TypeScript client](typescript.md#at-build-time). |
| [Scry.Server.Delta](https://nuget.org/packages/Scry.Server.Delta/) | Opt-in `304 Not Modified`, and a change probe for live queries, using Delta for the database's change marker. |
| [Scry.Server.SignalR](https://nuget.org/packages/Scry.Server.SignalR/) | Opt-in: the query surface over a SignalR hub, so many live queries share one connection. |
| [Scry.Client.SignalR](https://nuget.org/packages/Scry.Client.SignalR/) | Opt-in: a `ScryClient` over a SignalR hub connection. |
| [Scry.Server.Mcp](https://nuget.org/packages/Scry.Server.Mcp/) | Opt-in: the query surface, and optionally commands, served to AI agents over MCP. |
| [Scry.Server.Redis](https://nuget.org/packages/Scry.Server.Redis/) | Opt-in: carries live-query change notifications between server nodes over Redis pub/sub. |
| [Scry.Server.MessagePipe](https://nuget.org/packages/Scry.Server.MessagePipe/) | Opt-in: the same over MessagePipe's distributed pub/sub, with any transport behind it. |
| [Scry.Server.NServiceBus](https://nuget.org/packages/Scry.Server.NServiceBus/) | Opt-in: the same over NServiceBus, including changes saved by a worker endpoint's handlers. Also carries [commands](commands-nservicebus.md) to a worker and completes them when the worker replies. |
| [Scry.Server.MassTransit](https://nuget.org/packages/Scry.Server.MassTransit/) | Opt-in: carries [commands](commands-masstransit.md) over MassTransit. |
| [Scry.Server.Rebus](https://nuget.org/packages/Scry.Server.Rebus/) | Opt-in: carries [commands](commands-rebus.md) over Rebus. |
| [Scry.Server.Wolverine](https://nuget.org/packages/Scry.Server.Wolverine/) | Opt-in: carries [commands](commands-wolverine.md) over Wolverine. |
| [Scry.Server.Disclosure.SqlServer](https://nuget.org/packages/Scry.Server.Disclosure.SqlServer/) | Opt-in: stores the [disclosure audit](disclosure-audit.md), a record of everything the server sent to each caller, in SQL Server. |
| [Scry.Server.Disclosure.Explorer](https://nuget.org/packages/Scry.Server.Disclosure.Explorer/) | Opt-in: a browser explorer for that record, for anyone who has to find out who saw what. |

`Scry.SourceGenerator` is not published on its own. It is packed inside `Scry.Client` as an analyzer, so a client project only needs a reference to `Scry.Client`.

Every package puts its public types in the single `Scry` namespace, so one `using Scry;` covers all of them. There are two exceptions. The generated query models are in `Scry.Generated`, which keeps names derived from the server model out of Scry's own API. The client's async terminals (`ToListAsync`, `FirstOrDefaultAsync` and the rest) are in `Scry.Linq`, because EF Core's own terminals have the same names. The generated `ScryQuery` imports `Scry.Linq` globally, so a project that generates a client needs no `using` for it. A project that references both `Scry.Client` and EF Core, such as a server that hosts its Blazor client, never imports `Scry.Linq`, so neither set of names is ambiguous there.

## Requirements

- .NET 11 (`net11.0`) for `Scry.Server`, `Scry.Server.Explorer`, `Scry.Server.Delta`, and the SignalR, backplane and bus packages.
- `Scry.Wire` and `Scry.Client` target both `net10.0` and `net11.0`.
- `Scry.Annotations` targets `net11.0`, so a model project that references it must target `net11.0` or later.
- EF Core on the server. The client has no EF dependency, which keeps it small under trimmed Blazor WebAssembly and light in a desktop or console app.
- The [TypeScript client](typescript.md) (`scry-client`) runs on Node 22 or later, and in any browser a bundler targets.


## Editing these docs

The markdown under `/docs` has its code blocks **generated in place**. Edit the `.md` files directly, then build `src/Scry.Tests`, which runs [MarkdownSnippets](https://github.com/SimonCropp/MarkdownSnippets) to overwrite the content inside each `snippet` region with the current source. Prose outside those regions is written by hand; only the snippet blocks are generated.

```bash
dotnet build src/Scry.Tests/Scry.Tests.csproj
```

Every code block sourced from the repo is pulled in with a `snippet: key` directive, where the key is defined in a real source file:

```cs
// begin-snippet: myKey
...code...
// end-snippet
```

This keeps the code in the documentation compiling and tested along with the code it describes.
