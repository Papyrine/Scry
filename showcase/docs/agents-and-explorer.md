# Agents and the explorer

Two more ways in to the same server: a program asking on a person's behalf, and a page for writing a query by hand. Neither is a way around anything. Both go through the endpoint, the row policies, the masks and [the record](audit.md) that the staff app goes through.


## An agent is a caller with a second name

An agent at Brindle is a program working for one member of staff: an assistant that reads a claim's file and drafts a summary, say. It is shown what that person is shown. It is not another class of caller with rules of its own, and there is no policy anywhere that mentions one.

What it adds is a name. Everything it is sent is recorded under the person, with the agent beside them, so "who has seen this customer?" is answered with both: the fraud analyst, through the claims assistant.

### Signing in

A person holds a cookie. An agent holds a key, sent as `Authorization: Bearer`.

<!-- snippet: brindleSignInSchemes -->
<a id='snippet-brindleSignInSchemes'></a>
```cs
// A person holds a cookie and an agent holds a key. A browser several people are signed in
// to holds a cookie for each, and its tabs say whose they are. What a request carries says
// which of the three checks it, and everything after that reads one principal.
schemes.AddPolicyScheme(SignIn, null, _ => _.ForwardDefaultSelector = Scheme);
schemes.AddScheme<AuthenticationSchemeOptions, AgentKeys>(AgentKeys.SchemeName, null);
schemes.AddCookie(Cookie);
schemes.AddCookie(
    TabSignIn.SchemeName,
    _ =>
    {
        Cookie(_);
        _.CookieManager = new TabCookies();
    });
```
<sup><a href='/showcase/Brindle.Server/BrindleServer.cs#L90-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSignInSchemes' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleAgentKeys -->
<a id='snippet-brindleAgentKeys'></a>
```cs
sealed class AgentKeys(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IConfiguration configuration,
    ClaimsContext data) :
    AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AgentKey";

    public const string Section = "Brindle:Agents";

    const string prefix = "Bearer ";

    public static bool Carried(HttpRequest request) =>
        request.Headers.Authorization.ToString().StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Carried(Request))
        {
            return AuthenticateResult.NoResult();
        }

        var presented = Digest(Request.Headers.Authorization.ToString()[prefix.Length..].Trim());
        var grants = configuration.GetSection(Section).Get<List<AgentGrant>>() ?? [];

        // Compared as digests and in constant time, so that how long a refusal takes says nothing
        // about how much of a key was right.
        var grant = grants.FirstOrDefault(_ => _.Key.Length > 0 && CryptographicOperations.FixedTimeEquals(Digest(_.Key), presented));
        if (grant is null)
        {
            return AuthenticateResult.Fail("That key was issued to nobody.");
        }

        // The person is read as a sign-in reads them, on every request: an agent whose person has
        // left, or changed desks, is answered as they now are.
        var caller = await SessionEndpoints.Find(data, grant.As, Context.RequestAborted);
        if (caller is null)
        {
            return AuthenticateResult.Fail("The person that key asks as cannot sign in.");
        }

        return AuthenticateResult.Success(new(CallerClaims.Write(caller, SchemeName, grant.Name), SchemeName));
    }

    static byte[] Digest(string key) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(key));
}
```
<sup><a href='/showcase/Brindle.Server/Callers/AgentKeys.cs#L26-L76' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAgentKeys' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**This is a demonstration**, as the persona picker is. The keys are settings: `Brindle:Agents:0:Name`, `Brindle:Agents:0:Key` and `Brindle:Agents:0:As`, the login the agent asks as. A production host takes a token from its identity provider in that handler's place, reads the person from the token's subject and the agent from its client claim, and changes nothing else: every policy, mask and record reads the principal the handler made.

The person is looked up on every request. An agent whose person has changed desks is answered as they now are, and one whose person can no longer sign in is refused.

A key opens every door a cookie does, since it is a sign-in and not a permission:

| Test | Holds |
| --- | --- |
| `AgentTests.AnAgentReadsThroughItsPersonsPoliciesAndMasksOnEveryDoor` | The query endpoint answers a key as it answers the person |
| `AgentTests.AKeyIssuedToNobodyOpensNothing` | A wrong key is a `401` everywhere |


## MCP

The door made for agents is the [Model Context Protocol](https://modelcontextprotocol.io), served by `Scry.Server.Mcp` at `/api/mcp`.

<!-- snippet: brindleMcpOption -->
<a id='snippet-brindleMcpOption'></a>
```cs
// An agent may ask what the person it works for may ask, over MCP, and may change nothing:
// every change at Brindle is a decision somebody is answerable for.
options.Mcp = ScryMcpAccess.Read;
```
<sup><a href='/showcase/Brindle.Server/BrindleScry.cs#L77-L81' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMcpOption' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleMapAgents -->
<a id='snippet-brindleMapAgents'></a>
```cs
// An agent's door: the same sign-in, by the key it was issued, and the same policies, masks
// and record as the person it asks for.
app.MapScryMcp(McpRoute).RequireAuthorization();

// Somewhere to write a query and see what it is sent as and what comes back. For staff, on
// a developer's machine or where the host is told to serve it. What it asks goes through
// the endpoint above as anybody's does.
app.MapScryExplorer(
    _ =>
    {
        _.Route = ExplorerRoute;
        _.QueryEndpoint = QueryRoute;
        _.EnableGuard = ExplorerOffered;
        _.EnableSqlPreview = ExplorerOffered;
    });
```
<sup><a href='/showcase/Brindle.Api/ApiHost.cs#L65-L81' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMapAgents' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An agent is offered three tools: one that describes what can be asked, one that asks, and one that says what its person may do. None of them writes. The server takes commands from people, and an agent connected to it is not told that there are any.

<!-- snippet: brindleAgentTools -->
<a id='snippet-brindleAgentTools'></a>
```cs
[Test]
public async Task AnAgentIsOfferedWaysToReadAndNoneToWrite()
{
    var app = await SharedApp.Instance;
    await using var agent = await Connect(app);

    var tools = await agent.ListToolsAsync();

    // The server takes commands, from people. An agent is not told there are any.
    await Assert.That(tools.Select(_ => _.Name)).IsEquivalentTo(["describe_schema", "query", "capabilities"]);
    await Assert.That(tools.All(_ => _.ProtocolTool.Annotations!.ReadOnlyHint == true)).IsTrue();
    await Assert.That(agent.ServerInstructions).DoesNotContain("send_command");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/AgentTests.cs#L12-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAgentTools' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

What an agent sends is the request a client's LINQ becomes, as JSON. It never sends code or SQL, and what it sends is checked against the same allow-list as a request from the staff app.

<!-- snippet: brindleAgentQuery -->
<a id='snippet-brindleAgentQuery'></a>
```cs
[Test]
public async Task AnAgentIsAnsweredAsItsPersonIsAndRecordedBesideThem()
{
    await using var app = await BrindleApp.Start("AgentRecord");
    var burglary = Stories.Burglary(app);
    await using var agent = await Connect(app);

    // What an agent sends is the request a client's LINQ becomes, as JSON. It never sends code.
    var result = await agent.CallToolAsync(
        "query",
        new Dictionary<string, object?>
        {
            ["root"] = "Claim",
            ["pipeline"] = JsonDocument
                .Parse(
                    """
                      [
                        {
                          "$type":"where",
                          "predicate":{
                            "$type":"binary",
                            "op":"Equal",
                            "left":{"$type":"member","path":"Id"},
                            "right":{"$type":"const","value":"KEY","tag":"Int32"}
                          }
                        },
                        {"$type":"select","projection":{"members":["Number","FraudScore","Reserve"]}}
                      ]
                      """.Replace("KEY", burglary.ToString(CultureInfo.InvariantCulture)))
                .RootElement
        });
    var answer = ScryJson.DeserializeResponse(((TextContentBlock) result.Content.Single()).Text);
    var claim = answer.Payload.EnumerateArray().Single();

    // The fraud analyst reads the score the screen gave it, so the agent working for her does.
    await Assert.That(result.IsError).IsNotEqualTo(true);
    await Assert.That(claim.GetProperty("fraudScore").GetInt32()).IsEqualTo(87);

    // And the record says who received the claim, and what was asking for her.
    var record = app.Services.GetRequiredService<IScryDisclosureReader>();
    var received = new List<ScryRowDisclosure>();
    await foreach (var row in record.ReceiversOf("Claim", [burglary]))
    {
        received.Add(row);
    }

    await Assert.That(received.Select(_ => $"{_.Event.Caller} through {_.Event.Agent}").Distinct()).IsEquivalentTo(["dana through claims-assistant"]);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/AgentTests.cs#L28-L77' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAgentQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The transport keeps no session on a node. Each tool call is a request of its own, so the gateway shares an agent's calls between the nodes as it shares a browser's:

<!-- snippet: brindleAgentThroughGateway -->
<a id='snippet-brindleAgentThroughGateway'></a>
```cs
[Test]
public async Task AnAgentConnectsThroughTheGatewayAndIsNamedInTheRecord()
{
    var burglary = await Claim("Jewellery and laptop stolen while away", 23_900);

    // MCP over HTTP, with no session kept on any node: each tool call is a request of its own,
    // and the gateway sends each to whichever node is next.
    await using var agent = await McpClient.CreateAsync(
        new HttpClientTransport(
            new()
            {
                Endpoint = new(Topology.Url + Routes.Mcp),
                TransportMode = HttpTransportMode.StreamableHttp
            },
            Topology.Agent(Topology.Url),
            ownsHttpClient: true));

    var tools = await agent.ListToolsAsync();
    var result = await agent.CallToolAsync(
        "query",
        new Dictionary<string, object?>
        {
            ["root"] = "Claim",
            ["pipeline"] = JsonDocument
                .Parse(
                    """
                    [
                      {
                        "$type":"where",
                        "predicate":{
                          "$type":"binary",
                          "op":"Equal",
                          "left":{"$type":"member","path":"Id"},
                          "right":{"$type":"const","value":"KEY","tag":"Int32"}
                        }
                      },
                      {"$type":"select","projection":{"members":["Number","FraudScore"]}}
                    ]
                    """.Replace("KEY", burglary.ToString(CultureInfo.InvariantCulture)))
                .RootElement
        });
    var answer = ScryJson.DeserializeResponse(((TextContentBlock) result.Content.Single()).Text);

    await Assert.That(tools.Select(_ => _.Name)).IsEquivalentTo(["describe_schema", "query", "capabilities"]);
    await Assert.That(answer.Payload.EnumerateArray().Single().GetProperty("fraudScore").GetInt32()).IsEqualTo(87);

    await Topology.RecordSettled();
    var received = new List<string>();
    await foreach (var row in Topology.Record().ReceiversOf("Claim", [burglary]))
    {
        received.Add($"{row.Event.Caller} through {row.Event.Agent}");
    }

    await Assert.That(received).IsEquivalentTo(["dana through claims-assistant"]);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/RecordNodeTests.cs#L37-L93' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAgentThroughGateway' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

### Trying it

[The AppHost](scenario-run-locally.md) gives its nodes one agent, `claims-assistant`, asking as the fraud analyst. With the app running, an MCP client is pointed at `http://localhost:5400/api/mcp` with the header `Authorization: Bearer brindle-demo-agent-key`. The key is printed here because it protects a demonstration's seed data on one machine. A deployment issues its own.

Then sign in to the staff app as Olive Brandt, follow The record in the rail, and ask who received the claim the agent read.


## The query explorer

`/api/explorer` is Scry's [query explorer](/docs/explorer.md): an editor with completion and diagnostics over the model as the signed-in caller may see it, the request a query is sent as, and what comes back.

It is served to staff, on a developer's machine or where `Brindle:Explorer` is set, which the AppHost and [the deployment in Azure](scenario-azure.md#a-desk-anyone-can-reach) do. To anyone else it is a `404`. What is typed there is sent to `/api/query` like any other request, so the explorer is not a privilege: an adjuster writing a query in it reads the rows an adjuster reads, and the record has every answer.

| Test | Holds |
| --- | --- |
| `AgentTests.TheExplorerIsForStaff` | Staff are served it, a customer and a stranger are not |
| `RecordNodeTests.TheExplorerIsServedThroughTheGatewayToStaff` | And through the gateway |
