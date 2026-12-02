# Scry.Server.Mcp

Serves [Scry](https://github.com/Papyrine/Scry) to AI agents over the [Model Context Protocol](https://modelcontextprotocol.io).

It is off by default. It can be turned on read-only, which serves the schema and queries, or read-write, which adds commands.

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.Mcp = ScryMcpAccess.Read;
    });
builder.Services.AddScryMcp();

app.MapScryMcp("/mcp").RequireAuthorization();
```

An agent is held to exactly the same rules as every other client, because the same `ScryProcessor` handles its requests:

- validation and the allow-list
- row and command policies
- limits and auditing

An agent writes queries in Scry's JSON wire format, which the server reads as strictly as a generated client's requests. It can never send C# for the server to compile. `MapScryMcp` runs the same startup checks as `MapScry`.

Docs: [MCP](https://github.com/Papyrine/Scry/blob/main/docs/mcp.md)
