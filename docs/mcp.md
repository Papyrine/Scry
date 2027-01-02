# MCP

`Scry.Server.Mcp` serves Scry to AI agents over the [Model Context Protocol](https://modelcontextprotocol.io). An agent connected to it can read the schema and run queries. If the host allows it, the agent can also send commands.

The agent is a client like any other. It can read only what the allow-list exposes, and it sees only the rows its user's row policies let through. Validation, limits and auditing all apply unchanged, because every tool is a thin transport over the same `ScryProcessor` that `MapScry` and `MapScryHub` use.


## Turning it on

MCP is off by default. It has three settings:

| `ScryOptions.Mcp` | Serves |
| --- | --- |
| `Off` (default) | Nothing. `MapScryMcp` maps no route. |
| `Read` | `describe_schema`, `query` and `capabilities`. |
| `ReadWrite` | Those, plus `send_command` and `command_receipt`. Needs [commands](commands.md) turned on (`MaxPendingCommands`); otherwise the server refuses to start. |

Turning it on takes three lines. The sample sets the access in its Scry options:

<!-- snippet: mcpAccessSample -->
<a id='snippet-mcpAccessSample'></a>
```cs
// An AI agent's way in: the schema, queries and commands over MCP. Off until a server
// says what an agent may do.
_.Mcp = ScryMcpAccess.ReadWrite;
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L138-L142' title='Snippet source file'>snippet source</a> | <a href='#snippet-mcpAccessSample' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It registers the MCP server beside `AddScry`:

<!-- snippet: addScryMcpSample -->
<a id='snippet-addScryMcpSample'></a>
```cs
// For MapScryMcp.
services.AddScryMcp();
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L151-L154' title='Snippet source file'>snippet source</a> | <a href='#snippet-addScryMcpSample' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

And it maps the endpoint at `/mcp`:

<!-- snippet: mapScryMcpSample -->
<a id='snippet-mapScryMcpSample'></a>
```cs
app.MapScryMcp("/mcp");
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L196-L198' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapScryMcpSample' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`AddScryMcp` registers a stateless MCP server: each tool call is an HTTP request of its own, answered in that request's scope ([Who is asking](#who-is-asking)). `MapScryMcp` runs the same startup checks as `MapScry`, as well as the `ReadWrite` check in the table above and one more: it refuses to start on a server that enforces a list of [trusted queries](trusted-queries.md#where-it-is-checked), since an agent writes its own queries and every one would be refused. Under `ReportOnly` they are answered, and reported. Authorization goes on what it returns, and applies to every tool.

Each tool call takes this path. From `ScryProcessor` on, it is the path a request to `MapScry` takes, so the same validation, allow-list, row policies, limits and audit apply:

```mermaid
flowchart TD
    Agent["The agent's MCP client"] -->|"a tool call, as an HTTP request of its own"| Auth["The host's authentication, and<br/>RequireAuthorization on MapScryMcp"]
    Auth -->|"refused"| Denied["401 or 403"]
    Auth --> Mcp["The stateless MCP server,<br/>in that request's scope"]
    Mcp --> Tool{"Which tool?"}
    Tool -->|"describe_schema"| Describe["The introspection document,<br/>commands left out under Read"]
    Tool -->|"capabilities"| Capabilities["ScryProcessor.Capabilities"]
    Tool -->|"query"| ReadQuery["Read by ScryJson,<br/>with this server's wire version"]
    Tool -->|"send_command, command_receipt<br/>(ReadWrite only)"| ReadCommand["A command held to MaxCommandBytes<br/>and read by ScryJson, or an id read"]
    ReadQuery --> Query["ScryProcessor runs the query"]
    ReadCommand --> Command["ScryProcessor sends the command,<br/>or reads its receipt"]
    ReadQuery -->|"unreadable"| ToolError
    ReadCommand -->|"too large or unreadable"| ToolError
    Query --> Refused{"Refused?"}
    Command --> Refused
    Describe --> Result["A tool result: the JSON answer"]
    Capabilities --> Result
    Refused -->|"no"| Result
    Refused -->|"yes"| ToolError["A tool error, isError true:<br/>a ScryError with its code"]
```


## Connecting an agent

Any MCP client that supports **streamable HTTP** can connect. Give it the URL passed to `MapScryMcp`, and any credential the endpoint requires. The examples below use the sample's `http://localhost:5000/mcp`, where `dotnet run --project samples/Sample.WebServer` serves it.

The server handles each request independently, so a client needs no session affinity. The server also sends the agent its instructions when the client connects. They tell the agent to call `describe_schema` first and to write queries as the JSON AST, so the agent's prompt needs nothing extra.

### Claude Code

```bash
claude mcp add --transport http scry http://localhost:5000/mcp
```

Where the endpoint requires authorization, pass the token as a header:

```bash
claude mcp add --transport http scry https://example.com/mcp --header "Authorization: Bearer <token>"
```

To share the server with everyone working in a repository, commit it as `.mcp.json` at the repository root instead:

```json
{
  "mcpServers": {
    "scry": {
      "type": "http",
      "url": "http://localhost:5000/mcp"
    }
  }
}
```

### Claude Desktop and claude.ai

Add it as a custom connector under **Settings → Connectors**. Anthropic's servers make the connection to a connector, so it needs an HTTPS URL that is reachable from the internet.

For a server running locally, bridge it through `mcp-remote` in `claude_desktop_config.json` instead:

```json
{
  "mcpServers": {
    "scry": {
      "command": "npx",
      "args": ["mcp-remote", "http://localhost:5000/mcp"]
    }
  }
}
```

### VS Code (GitHub Copilot agent mode)

In `.vscode/mcp.json`:

```json
{
  "servers": {
    "scry": {
      "type": "http",
      "url": "http://localhost:5000/mcp"
    }
  }
}
```

### Cursor

In `.cursor/mcp.json`, or `~/.cursor/mcp.json` for every project:

```json
{
  "mcpServers": {
    "scry": {
      "url": "http://localhost:5000/mcp"
    }
  }
}
```

### From .NET

Use the MCP SDK's own client, as the tests do:

<!-- snippet: mcpClientConnect -->
<a id='snippet-mcpClientConnect'></a>
```cs
var transport = new HttpClientTransport(
    new()
    {
        Endpoint = new("http://localhost/mcp"),
        TransportMode = HttpTransportMode.StreamableHttp
    },
    httpClient,
    ownsHttpClient: true);
await using var client = await McpClient.CreateAsync(transport);

var schema = await client.CallToolAsync("describe_schema");
var answer = await client.CallToolAsync(
    "query",
    new Dictionary<string, object?>
    {
        ["root"] = "Ledger",
        ["pipeline"] = JsonDocument.Parse("""[{"$type":"count"}]""").RootElement
    });
```
<sup><a href='/IntegrationTests/McpTests.cs#L108-L127' title='Snippet source file'>snippet source</a> | <a href='#snippet-mcpClientConnect' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

### Checking it works

Ask the agent a question the data can answer, such as *"Which active employees are in Engineering?"*. It should call `describe_schema` once, then `query`. If a query is rejected, the error says what was wrong, and a well-behaved agent fixes the query and tries again. If a client lists no tools, the cause is usually one of these two:

- `ScryOptions.Mcp` is still `Off`, so the route is not mapped and returns `404`.
- The endpoint's authorization refused the client (`401` or `403`).


## The tools

| Tool | Access | Does |
| --- | --- | --- |
| `describe_schema` | `Read` | Returns the [introspection](introspection.md) document: sources, types and members, enums, capabilities and, under `ReadWrite`, commands. Under `Read` the commands are left out entirely, so an agent that cannot write is not shown what a write would look like. A command that has to carry a [file](commands.md#files) is left out too, since a tool call has no way to send one, and a file that may be left out is not listed on its command. The `Can{Command}` and `WhyNot{Command}` members stay on their targets, because a read-only agent can query them like any other member. |
| `query` | `Read` | Takes `root` (a source name) and `pipeline` (the operators, written as in the [wire format](wire-format.md)). Returns the query's response: `kind`, `payload`, `stamp`, and `multiple` where a `single` matched more than one row ([Response](wire-format.md#response)). |
| `send_command` | `ReadWrite` | Takes `command` and `payload`. Returns the command's receipt: `Completed` with its `result`, `Failed` with its `error`, or `Pending` with the `id` to check on later. |
| `command_receipt` | `ReadWrite` | Takes that `id` and returns the receipt in its current state. Only the caller that sent the command gets an answer. |
| `command_mailbox` | `ReadWrite`, and a host that keeps [a command mailbox](command-mailbox.md) | Returns what the mailbox holds for this caller: each command still being handled, and each outcome nobody has acknowledged, whichever of the caller's clients sent it. Read once per call, never held open. |
| `acknowledge_commands` | The same | Takes `ids`, the commands whose outcomes the agent has read, and returns how many were marked. An acknowledged outcome is not listed again, to the agent or to any other client of the caller. |
| `capabilities` | `Read` | Returns the [capabilities](capabilities.md) this caller has and, under `ReadWrite`, the commands its policies allow at all, in one list by name. Under `ReadWrite` it also says whether the server is read-only, and why. Under `Read` the commands are left out, as `describe_schema` leaves them out, and the disclosure audit records the answer as sent. |

Every tool carries MCP's tool annotations (`readOnlyHint`, `destructiveHint`, `idempotentHint` and `openWorldHint`), set as follows:

| Tool | `ReadOnly` | `Destructive` | `Idempotent` | `OpenWorld` |
| --- | --- | --- | --- | --- |
| `send_command` | `false` | `true` | `false` | `false` |
| `acknowledge_commands` | `false` | `true` | `false` | `false` |
| Every other tool, `command_receipt` and `command_mailbox` included | `true` | `false` | `true` | `false` |

So a client that asks before running a destructive tool asks before each command. No tool is open-world: each reaches only this server's data.

### Writing a query

An agent writes a query as wire JSON: the same AST a generated client produces from LINQ, read by the same strict reader. The server's MCP instructions and the `query` tool's description give the agent enough to start:

- the names of the pipeline operators, nodes, functions, value operators and constant tags, read from the wire types themselves, so those lists cannot drift from what the server accepts (the prose around them is written by hand)
- the two ways to write a member path and a projection member
- worked examples

For example, the first three active employees by name, with their department:

```json
{
  "root": "Employee",
  "pipeline": [
    {"$type": "where", "predicate": {"$type": "member", "path": "Active"}},
    {"$type": "orderBy", "key": {"$type": "member", "path": "Name"}, "descending": false},
    {"$type": "take", "count": 3},
    {"$type": "select", "projection": {"members": [
      "Name",
      {"name": "Department", "value": {"$type": "node", "node": {"$type": "member", "path": ["Department", "Name"]}}}
    ]}}
  ]
}
```

The agent never sends a version or a schema stamp. It writes against the server it is talking to, so the server fills in its own wire version.

### When something is refused

A rejected call returns an MCP tool error (`isError: true`). Its text is the same `ScryError` an HTTP endpoint returns, with `error` and `code`:

- A query rejected because of its shape gets an error that names the problem, such as an unknown operator (`WireFormat`) or a member off the allow-list (`Validation`). This lets an agent read the error, fix the query and try again.
- A command is rejected the same way the command endpoint rejects it: `Forbidden`, `NotFound` (the same answer for a target that is absent, hidden or denied), `Refused` (a row a policy refuses, with its reason), `InvalidPayload`, `ReadOnly`, `CommandLimit` and `PayloadTooLarge`.
- Any other failure returns the fixed text `"Query execution failed."` or `"Command dispatch failed."`, and the real exception goes to the audit trail.


## Who is asking

The server is stateless. Each tool call is a separate HTTP request, handled in that request's scope, so everything that identifies the caller works as it does for `MapScry`:

- authentication middleware
- `RequireAuthorization` on what `MapScryMcp` returns
- a scoped service that a middleware fills from the user and a row policy reads
- `ScryOptions.Caller`, which identifies who sent a command and who may ask about it again

To require a signed-in caller for every tool:

```cs
app.MapScryMcp("/mcp").RequireAuthorization();
```

A [SignalR hub](live-queries.md#over-signalr-instead-of-http) needs a hub filter to fill that scoped service on every call. MCP needs nothing extra, because each tool call is its own HTTP request.

Where the [disclosure audit](disclosure-audit.md) is on, it records an agent's answers under that same caller: the schema the agent read, and each query's rows.

MCP's own authorization is OAuth with bearer tokens, described in the specification's [Authorization](https://modelcontextprotocol.io/specification/2025-06-18/basic/authorization) page. `MapScryMcp` returns an ordinary endpoint, so the host's bearer-token authentication (such as ASP.NET Core's `AddJwtBearer`) and `RequireAuthorization` protect it as they protect any other. For an MCP client to find the authorization server by itself, add the MCP SDK's authentication scheme as well: `AddMcp` on the host's `AuthenticationBuilder`, from `ModelContextProtocol.AspNetCore`. It serves the protected-resource metadata the specification describes, and points a challenge at it. Prefer a bearer token to a cookie: a browser never attaches a bearer token on another site's behalf.


## What it does not do

- **Live queries, streams, batches, attachments.** An agent sends a question and reads one answer. `take` or `page` limits how much comes back, and a count above `MaxPageSize` is refused. A query with neither returns every row its policies allow, so set [`MaxListRows`](server.md#rows-in-a-list) to refuse one with too many, and [`MaxResponseBytes`](server.md#response-size) to cap the size of any one answer.
- **C#.** The [explorer](explorer.md) compiles LINQ in the browser. The MCP transport accepts only the JSON AST, because compiling an agent's snippet on the server would run code of the agent's choosing in the server's process, before any check. See [Security](security.md#ai-agents-over-mcp).
- **Anything beyond the allow-list.** An agent sees only what `describe_schema` lists, filtered by the same row policies as its user.
- **The model's comments.** `describe_schema` leaves them out, whatever [`DescribeComments`](server.md#describing-the-models-comments) says. That option is about what people read, and to an agent a comment is text it may act on.
