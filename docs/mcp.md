# MCP

`Scry.Server.Mcp` serves Scry to AI agents over the [Model Context Protocol](https://modelcontextprotocol.io). An agent connected to it can read the schema and run queries. If the host allows it, the agent can also send commands.

The agent is a client like any other. It can read only what the allow-list exposes, and it sees only the rows its user's row policies let through. Validation, limits and auditing all apply unchanged, because every tool is a thin transport over the same `ScryProcessor` that `MapScry` and `MapScryHub` use.


## Turning it on

MCP is off by default. It has three settings:

| `ScryOptions.Mcp` | Serves |
| --- | --- |
| `Off` (default) | Nothing. `MapScryMcp` maps no route. |
| `Read` | `describe_schema` and `query`. |
| `ReadWrite` | Those, plus `send_command`, `command_receipt` and `capabilities`. Needs [commands](commands.md) turned on (`MaxPendingCommands`); otherwise the server refuses to start. |

<!-- snippet: scryOptionsMcp -->
<a id='snippet-scryOptionsMcp'></a>
```cs
/// <summary>
/// What an AI agent may do over MCP, where Scry.Server.Mcp is mapped. Default
/// <see cref="ScryMcpAccess.Off"/>, which maps no MCP route at all.
/// </summary>
/// <remarks>
/// <see cref="ScryMcpAccess.Read"/> serves the schema and queries;
/// <see cref="ScryMcpAccess.ReadWrite"/> adds commands, and so needs
/// <see cref="MaxPendingCommands"/> set, or the server refuses to start. Either way an agent is
/// held to exactly what any other client is: the allow-list, validation, row and command policies,
/// the limits and the audit.
/// </remarks>
public ScryMcpAccess Mcp { get; set; }
```
<sup><a href='/src/Scry.Server/ScryOptions.cs#L302-L315' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsMcp' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Register the MCP server beside `AddScry`:

<!-- snippet: addScryMcp -->
<a id='snippet-addScryMcp'></a>
```cs
/// <summary>
/// Registers the MCP server <c>MapScryMcp</c> maps, serving the tools
/// <see cref="ScryOptions.Mcp"/> allows. Needs <c>AddScry</c>.
/// </summary>
/// <remarks>
/// The server is stateless: each tool call is an HTTP request of its own, answered in that request's
/// scope, so a row policy reads the caller exactly as it does for <c>MapScry</c>.
/// </remarks>
public static IServiceCollection AddScryMcp(this IServiceCollection services)
{
    services.AddHttpContextAccessor();
    services.AddSingleton<IConfigureOptions<McpServerOptions>, ConfigureScryMcp>();
    services
        .AddMcpServer()
        .WithHttpTransport(_ => _.Stateless = true);
    return services;
}
```
<sup><a href='/src/Scry.Server.Mcp/ScryMcpExtensions.cs#L6-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-addScryMcp' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Then map its endpoint:

<!-- snippet: mapScryMcp -->
<a id='snippet-mapScryMcp'></a>
```cs
/// <summary>
/// Maps the MCP endpoint at <paramref name="pattern"/>, where <see cref="ScryOptions.Mcp"/> is not
/// <see cref="ScryMcpAccess.Off"/>. Off, it maps nothing: a server serves agents because it said it
/// would.
/// </summary>
/// <remarks>
/// Runs the same startup checks <c>MapScry</c> does. Authorization goes on what this returns, and
/// applies to every tool; a row policy then narrows what that caller sees, as it does over HTTP.
/// </remarks>
public static IEndpointConventionBuilder MapScryMcp(this IEndpointRouteBuilder endpoints, string pattern)
{
    var services = endpoints.ServiceProvider;
    var options = services.GetRequiredService<ScryOptions>();
    services
        .GetRequiredService<ScryProcessor>()
        .EnsureReady(services);
    if (options.Mcp == ScryMcpAccess.Off)
    {
        return new NoEndpoints();
    }

    EnsureCommandsServed(options);
    return endpoints.MapMcp(pattern);
}
```
<sup><a href='/src/Scry.Server.Mcp/ScryMcpExtensions.cs#L26-L51' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapScryMcp' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The sample does all three, at `/mcp`:

<!-- snippet: mapScryMcpSample -->
<a id='snippet-mapScryMcpSample'></a>
```cs
app.MapScryMcp("/mcp");
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L162-L164' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapScryMcpSample' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Connecting an agent

Any MCP client that supports **streamable HTTP** can connect. Give it the URL passed to `MapScryMcp`, and any credential the endpoint requires. The examples below use the sample's `http://localhost:5249/mcp`.

The server handles each request independently, so a client needs no session affinity. The server also sends the agent its instructions when the client connects. They tell the agent to call `describe_schema` first and to write queries as the JSON AST, so the agent's prompt needs nothing extra.

### Claude Code

```bash
claude mcp add --transport http scry http://localhost:5249/mcp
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
      "url": "http://localhost:5249/mcp"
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
      "args": ["mcp-remote", "http://localhost:5249/mcp"]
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
      "url": "http://localhost:5249/mcp"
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
      "url": "http://localhost:5249/mcp"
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
<sup><a href='/IntegrationTests/McpTests.cs#L78-L97' title='Snippet source file'>snippet source</a> | <a href='#snippet-mcpClientConnect' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

### Checking it works

Ask the agent a question the data can answer, such as *"Which active employees are in Engineering?"*. It should call `describe_schema` once, then `query`. If a query is rejected, the error says what was wrong, and a well-behaved agent fixes the query and tries again. If a client lists no tools, the cause is usually one of these two:

- `ScryOptions.Mcp` is still `Off`, so the route is not mapped and returns `404`.
- The endpoint's authorization refused the client (`401` or `403`).


## The tools

| Tool | Access | Does |
| --- | --- | --- |
| `describe_schema` | `Read` | Returns the [introspection](explorer.md#introspection) document: sources, types and members, enums and, under `ReadWrite`, commands. Under `Read` the commands are left out entirely, so an agent that cannot write is not shown what a write would look like. The `Can{Command}` capability members stay on their targets, because a read-only agent can query them like any other member. |
| `query` | `Read` | Takes `root` (a source name) and `pipeline` (the operators, written as in the [wire format](wire-format.md)). Returns the query's response: `kind`, `payload`, `stamp`. |
| `send_command` | `ReadWrite` | Takes `command` and `payload`. Returns the command's receipt: `Completed` with its `result`, `Failed` with its `error`, or `Pending` with the `id` to check on later. |
| `command_receipt` | `ReadWrite` | Takes that `id` and returns the receipt in its current state. Only the caller that sent the command gets an answer. |
| `capabilities` | `ReadWrite` | Returns the commands this caller's policies allow at all, and the [capabilities](capabilities.md) it has, in one list by name. Also says whether the server is read-only, and why. |

Every tool carries MCP's annotations: the read tools are marked read-only, and `send_command` is marked as one that writes.

### Writing a query

An agent writes a query as wire JSON: the same AST a generated client produces from LINQ, read by the same strict reader. The server's MCP instructions and the `query` tool's description give the agent enough to start:

- the names of the pipeline operators, nodes, functions, value operators and constant tags, read from the wire types themselves, so the text cannot drift from what the server accepts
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

MCP's own authorization is OAuth with bearer tokens. Prefer that to a cookie: a browser never attaches a bearer token on another site's behalf.


## What it does not do

- **Live queries, streams, batches, attachments.** An agent sends a question and reads one answer. `take` or `page` limits how much comes back, and `MaxPageSize` caps the count either one asks for. A query with neither returns every row its policies allow, so set [`MaxResponseBytes`](server.md#response-size) to cap the size of any one answer.
- **C#.** The [explorer](explorer.md) compiles LINQ in the browser. The MCP transport accepts only the JSON AST, because compiling an agent's snippet on the server would run code of the agent's choosing in the server's process, before any check. See [Security](security.md#ai-agents-over-mcp).
- **Anything beyond the allow-list.** An agent sees only what `describe_schema` lists, filtered by the same row policies as its user.
