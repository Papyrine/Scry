# Feature map

Every Scry feature Brindle uses, and where. This page is written by a test from the same catalog [the Lens](lens.md) labels a page with and [the tour](lens.md#the-tour) is laid out from, and the test fails while the two differ: change `Brindle.Web/Lens/Feature.cs` or `Tour.cs`, and accept the page it writes beside this one.


## In the staff app

Turn the Lens on and each of these is a chip on the part of the page it is at work in.

| Feature | Where to see it | In Scry's docs |
| --- | --- | --- |
| Typed LINQ | The workboard, A claim, Running the desk | [querying.md](/docs/querying.md) |
| Projection | The workboard, A claim | [querying.md](/docs/querying.md) |
| Functions | The workboard, The dashboard | [querying.md](/docs/querying.md) |
| Keyset paging | The workboard | [paging.md](/docs/paging.md) |
| Row policies | The workboard, A claim, The dashboard | [policies.md](/docs/policies.md) |
| Masked values | The workboard, A claim, The dashboard | [masking.md](/docs/masking.md) |
| Query filters | The workboard, A claim | [query-filters.md](/docs/query-filters.md) |
| Capabilities | The workboard | [capabilities.md](/docs/capabilities.md) |
| One round trip | The workboard, A claim, The dashboard | [batching.md](/docs/batching.md) |
| Derived types | A claim | [querying.md](/docs/querying.md) |
| Joins | A claim | [querying.md](/docs/querying.md) |
| Aggregates | The dashboard | [querying.md](/docs/querying.md) |
| Grouping | The dashboard | [querying.md](/docs/querying.md) |
| Set operations | The dashboard | [querying.md](/docs/querying.md) |
| Database views | The dashboard | [annotations.md](/docs/annotations.md) |
| Sources with no table | The dashboard | [annotations.md](/docs/annotations.md) |
| 304 Not Modified | The workboard, A claim, The dashboard, Lodge a claim | [caching.md](/docs/caching.md) |
| Attachments | A claim | [attachments.md](/docs/attachments.md) |
| Binary parts | A claim | [annotations.md](/docs/annotations.md) |
| Commands | A claim, Lodge a claim, Running the desk | [commands.md](/docs/commands.md) |
| Can and WhyNot | A claim | [command-policies.md](/docs/command-policies.md) |
| Refusals with reasons | A claim, Lodge a claim, Running the desk | [command-policies.md](/docs/command-policies.md) |
| Validation | A claim, Lodge a claim, Running the desk | [commands.md](/docs/commands.md) |
| One transaction | Lodge a claim | [commands.md](/docs/commands.md) |
| Work handed on | A claim, Running the desk | [commands-wolverine.md](/docs/commands-wolverine.md) |
| Command mailbox | Running the desk | [command-mailbox.md](/docs/command-mailbox.md) |
| Read-only mode | A claim, Running the desk | [commands.md](/docs/commands.md) |
| Live query | The workboard, A claim, The dashboard | [live-queries.md](/docs/live-queries.md) |
| Change signals | The workboard, A claim | [live-queries.md](/docs/live-queries.md) |
| SignalR transport | A claim | [live-queries.md](/docs/live-queries.md) |
| Disclosure audit | A claim | [disclosure-audit.md](/docs/disclosure-audit.md) |


## Elsewhere in Brindle

| Feature | What it does here | Where | Brindle's page | In Scry's docs |
| --- | --- | --- | --- | --- |
| Streaming | A long answer read a row at a time as it arrives, and stopped part way without the server reading the rest. | brindle export, in the operations tool | [cli.md](cli.md) | [querying.md](/docs/querying.md) |
| The TypeScript client | The same queries, commands, live queries and files from TypeScript, generated from the server's description of itself. | The customer portal, at /portal | [portal.md](portal.md) | [typescript.md](/docs/typescript.md) |
| The debug sidecar | Every exchange the app has made with the server, with its request, its answer and the headers of both, and every query held open with each answer it was given. | Over any page of the staff app: the Scry button in the corner, or Alt+Q, while the Lens is on | [lens.md](lens.md) | [sidecar.md](/docs/sidecar.md) |
| The disclosure explorer | The record of what was sent, read back in a browser: who was sent a person's data, and the answer each of them was given. | The record, at /audit, for the privacy officer | [audit.md](audit.md) | [disclosure-audit.md](/docs/disclosure-audit.md) |
| MCP | An agent asks through the same policies and masks as the person it works for, and is named beside them in the record. | /api/mcp, with an agent's key | [agents-and-explorer.md](agents-and-explorer.md) | [mcp.md](/docs/mcp.md) |
| The query explorer | A page to write a query in and run it, with completion from the model as this caller may read it. | /api/explorer, for staff | [agents-and-explorer.md](agents-and-explorer.md) | [explorer.md](/docs/explorer.md) |
| Schema versions | A client built against an older contract is still answered, a renamed member is still found by its old name, and a page left behind is told so. | Three released contracts, and the banner over a stale page | [contracts.md](contracts.md) | [schema-versioning.md](/docs/schema-versioning.md) |
| Limits on a hostile client | Every request is checked against an allow-list and a set of limits before anything is run, whatever the client that sent it. | Every host, and a test for each refusal | [security.md](security.md) | [security.md](/docs/security.md) |
| Auditing and telemetry | Each request is handed to an auditor with its caller and its outcome, and timed and counted for whatever collects telemetry. | The request log, and the Aspire dashboard when run locally | [audit.md](audit.md) | [observability.md](/docs/observability.md) |


## Not used

Left out on purpose, each a setting or a package away: the Redis, MessagePipe and NServiceBus backplanes, since the database's own change marker carries a change between nodes; the MassTransit, Rebus and NServiceBus command adapters, since Wolverine carries the commands; the PostgreSQL mailbox; and the F# client.
