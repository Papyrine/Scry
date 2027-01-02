# Scry documentation

Type-safe, serializable LINQ from a client to a server-side EF Core model. This page lists every page of the documentation once, grouped by what it is for.


## Overview

| Page | What it is for |
| --- | --- |
| [Getting started](getting-started.md) | The three projects a solution needs, their package references, and a first query end to end. |
| [Comparisons](comparisons.md) | Scry against GraphQL, OData, hand-written endpoints, gRPC, expression-tree serializers, filter DTOs, APIs generated from the database (Hasura, PostgREST, Supabase), tRPC and server-rendered UIs, and when to choose one of those instead. |
| [Sample](sample.md) | Running the sample solution, and what each project and page in it shows. |


## The model

| Page | What it is for |
| --- | --- |
| [Annotations](annotations.md) | Every allow-list attribute: which types, members and collections are queryable, and the attributes for sensitive and masked members, binary members, row policies, commands and capabilities. |
| [NodaTime](nodatime.md) | Members of NodaTime's types: turning them on, what a query may do with one, storing them, precision, and the types left out. |
| [Source generator](source-generator.md) | How the client reads the model DLL by path, the MSBuild wiring, what is generated, the diagnostics, and troubleshooting. |
| [The model as a package](model-package.md) | A model shipped as a NuGet package: the client's package reference, one version on both sides, `ModelAssembly`, and what the package must contain. |
| [Schema versioning](schema-versioning.md) | The wire version and the schema stamp, and how a deployed client generated against an older model is detected. |


## Clients

| Page | What it is for |
| --- | --- |
| [Client hosts](clients.md) | Getting a `ScryClient` in Blazor WebAssembly, WPF, Windows Forms, a console tool or a service: registration, lifetime, namespaces, and what differs by host. |
| [Writing queries](querying.md) | The LINQ a client can send: operators, expressions, functions, projections, grouping, joins, terminals and errors. |
| [LINQ coverage](linq-coverage.md) | Scry's surface against what EF Core can translate: what is supported, and why the rest is not. |
| [Paging](paging.md) | `ToPageAsync`, offset paging, and keyset paging, forward and back, with sealed cursors. |
| [Batching](batching.md) | Several queries sent as one request, and what stays per entry. |
| [Attachments](attachments.md) | `[Attachment]`: a binary member that no query returns, fetched on demand by row key under a check of its own. |
| [TypeScript](typescript.md) | The TypeScript client: generated from the server's description, and sending the same request bytes as the C# client. |
| [F#](fsharp.md) | Querying from F# through a C# project that holds the generated models. |


## Server and access control

| Page | What it is for |
| --- | --- |
| [Server](server.md) | `AddScry`, `MapScry`, every option and limit, POCO sources, hosting without HTTP, and error handling. |
| [Row policies](policies.md) | `IReturnablePolicy<T>` and cached policies for tenant scoping and row-level security, and which access-control mechanism suits which job. |
| [Masked members](masking.md) | `[Masked]` and `IMaskPolicy<T>`: a member whose value only the callers and rows a policy allows can read. Everyone else reads null. |
| [Query filters](query-filters.md) | `IgnoreQueryFilters()`: reading past the model's EF Core query filters, such as soft delete, where the host allows it and for the callers it allows. |
| [Capabilities](capabilities.md) | `[Capability]` and `ICapabilityPolicy<T>`: something a caller may or may not do that is not a command, read for the caller and row by row. |
| [MCP](mcp.md) | Serving the schema, queries and optionally commands to AI agents over the Model Context Protocol: off, read, or read-write. |


## Live queries and commands

| Page | What it is for |
| --- | --- |
| [Live queries](live-queries.md) | A query answered again whenever its answer changes, read as a stream, a callback or an observable. Also what signals a change, backplanes, SignalR, and the limits. |
| [Commands](commands.md) | Writes: declaring `[Command]` classes, handling and sending them, outcomes and pending work, and the per-row `Can*` members. |
| [Command policies](command-policies.md) | The checks a host writes for commands: who may send one and against which rows, the reasons a refusal gives, payload errors and validation, and the read-only switch. |
| [The command mailbox](command-mailbox.md) | How each command a bus carries ended, kept for its caller until one of their clients has been told: turning it on, the SQL Server and PostgreSQL stores, following it from a client, and the wire. |
| [Commands over NServiceBus](commands-nservicebus.md) | Sending commands to a worker endpoint over NServiceBus, the worker's reply, and how the reply travels with the worker's change event. |
| [Commands over MassTransit](commands-masstransit.md) | Publishing commands to MassTransit consumers, and how a consumer's success or fault completes them. |
| [Commands over Rebus](commands-rebus.md) | Sending commands to Rebus handlers, and the reply sent inside each message's transaction. |
| [Commands over Wolverine](commands-wolverine.md) | Sending commands to Wolverine handlers, the middleware that responds, and the error policy that reports a failure. |


## Operations

| Page | What it is for |
| --- | --- |
| [Caching and 304](caching.md) | Answering a repeated query with `304 Not Modified`, the freshness sources (Delta among them), and `CacheScope`. |
| [Observability](observability.md) | The traces, metrics and per-query audit hook the server emits. |
| [Client usage](client-usage.md) | Which deployed clients a model change would break, and which old names can go: recording what each client version sends, and a test that checks it against the model. |
| [Trusted queries](trusted-queries.md) | A server that answers only the queries its own clients were built to ask: making the list from a test, turning it on, what counts as the same query, and what it does not protect. |
| [Performance](performance.md) | Measured costs of preparing requests, writing and reading responses, and the disclosure audit, and how to re-run the benchmarks. |
| [Disclosure audit](disclosure-audit.md) | A record of everything the server sent to each caller: turning it on, what it changes, the stores, retention, erasure, and the explorer that reads the record back. |


## Reference

| Page | What it is for |
| --- | --- |
| [Wire format](wire-format.md) | The JSON request and response, every operator and node, the status codes, and versioning. |
| [Security model](security.md) | The threat model, every enforcement layer, a review checklist, and what Scry does *not* protect. |
| [Introspection](introspection.md) | The JSON document that describes a server's allow-listed surface, what reads it (the explorer, the TypeScript generator, MCP), and its fields. |
| [Disclosure audit internals](disclosure-audit-internals.md) | How the disclosure audit is built: the decisions behind it, the record's schema, the canonical form of content, capture, and how the SQL Server store keeps the record. |


## Tools

| Page | What it is for |
| --- | --- |
| [Query explorer](explorer.md) | The opt-in explorer that runs Roslyn in the browser: write LINQ with IntelliSense, see the wire request and the SQL, and run it. |
| [Debug sidecar](sidecar.md) | A panel over a running Blazor WebAssembly app that shows every Scry exchange the page made, and opens any of them in the explorer. |


## How it works

The [front page](../readme.md) lists the five steps from model to rows, and [How it works](../readme.md#how-it-works) draws the build-time and run-time flows. In one picture:

```mermaid
flowchart TD
    M["Sample.Model<br/>EF Core + [Queryable]"] -- "built DLL, read as metadata<br/>through ScryModelDll" --> G["Scry.SourceGenerator<br/>EmployeeQueryModel.g.cs<br/>ScryEnums.g.cs<br/>ScryCommands.g.cs<br/>ScryQuery.g.cs"]
    G --> C["Any client, writing ordinary LINQ:<br/>Blazor WASM, WPF, Windows Forms,<br/>console, a service"]
    C -- "QueryRequest (JSON AST)<br/>GET or POST /api/query" --> S["Sample.WebServer<br/>validate, apply row policies, rebind,<br/>run on EF Core, shape the rows"]
    M -- "referenced normally" --> S
    S -- "QueryResponse<br/>(the projected rows as JSON)" --> C
```

The generator writes one query model per source, the model's enums, the commands and capabilities (only where the model declares any), and the `ScryQuery` entry point. See [What is emitted](source-generator.md#what-is-emitted).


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


## Requirements

- .NET 11 (`net11.0`) for `Scry.Server` and every other server package: `Scry.Server.Explorer`, `Scry.Server.Delta`, `Scry.Server.SignalR`, `Scry.Server.Mcp`, the backplane and bus packages, `Scry.Server.Disclosure.SqlServer`, `Scry.Server.Disclosure.Explorer` and `Scry.Server.Usage.SqlServer`.
- `Scry.Wire` and `Scry.Client` target both `net10.0` and `net11.0`. `Scry.Client.SignalR` targets `net11.0`.
- `Scry.Annotations` targets `net11.0`, so a model project that references it must target `net11.0` or later.
- `Scry.Describe` is a .NET tool built for `net11.0`, and rolls forward to a later major runtime.
- EF Core on the server. The client has no EF dependency and is [trimmable](clients.md#trimming), which keeps it small under Blazor WebAssembly and light in a desktop or console app.
- The [TypeScript client](typescript.md) (`scry-client`) runs on Node 22.18 or later, and in any browser a bundler targets.

Editing these docs is covered in [contributing.md](../contributing.md).
