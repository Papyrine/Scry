Every package below is on nuget.org except `scry-client`, which is on npm. Keep the Scry packages a solution uses on one version, since the model, the generator and the server all read the same attributes.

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
| [Scry.Server.FluentValidation](https://nuget.org/packages/Scry.Server.FluentValidation/) | Opt-in: validates a command's payload with a [FluentValidation](https://docs.fluentvalidation.net) validator, each failure told against the payload member it is about. See [Saying what was wrong](/docs/command-policies.md#saying-what-was-wrong). |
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

Every package puts its public types in the `Scry` namespace, except the generated query models (`Scry.Generated`) and the client's async terminals (`Scry.Linq`). See [Namespaces](/docs/clients.md#namespaces).
