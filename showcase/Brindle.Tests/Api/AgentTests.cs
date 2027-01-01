using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Scry.Linq;

/// <summary>
/// An agent: a program asking on a person's behalf, over MCP or as any client does. It signs in with
/// a key, is shown what its person is shown, may change nothing, and is named in the record beside
/// the person on everything it is sent.
/// </summary>
public class AgentTests
{
    // begin-snippet: brindleAgentTools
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
    // end-snippet

    // begin-snippet: brindleAgentQuery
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
    // end-snippet

    [Test]
    public async Task AnAgentReadsThroughItsPersonsPoliciesAndMasksOnEveryDoor()
    {
        // The key is a sign-in, so it opens the query endpoint as it opens MCP, and what answers
        // is decided by who the agent asks as and never by which door it came through.
        var app = await SharedApp.Instance;
        using var http = app.Agent();
        var asAgent = new ScryQuery(ScryClient.ForHttp(http, ApiHost.QueryRoute));
        var asPerson = (await app.As("dana")).Query;

        await Assert.That(await asAgent.Claim.CountAsync()).IsEqualTo(await asPerson.Claim.CountAsync());
        await Assert.That(await asAgent.Claim.CountAsync(_ => _.FraudScore != null))
            .IsEqualTo(await asPerson.Claim.CountAsync(_ => _.FraudScore != null));

        // The fraud analyst is not shown a bank account, so neither is the agent.
        await Assert.That(await asAgent.Policyholder.CountAsync(_ => _.BankAccount != null)).IsEqualTo(0);
    }

    [Test]
    public async Task AKeyIssuedToNobodyOpensNothing()
    {
        var app = await SharedApp.Instance;
        using var http = app.Agent("a-key-nobody-was-issued");

        var mcp = await http.PostAsync(ApiHost.McpRoute, new StringContent("{}", Encoding.UTF8, "application/json"));
        var query = await http.GetAsync(ApiHost.QueryRoute + "/capabilities");

        await Assert.That((int) mcp.StatusCode).IsEqualTo(401);
        await Assert.That((int) query.StatusCode).IsEqualTo(401);
    }

    [Test]
    public async Task TheExplorerIsForStaff()
    {
        var app = await SharedApp.Instance;
        var staff = await app.As("priya");
        var customer = await app.As("harriet");

        var offered = await staff.Http.GetAsync(ApiHost.ExplorerRoute + "/");
        var refused = await customer.Http.GetAsync(ApiHost.ExplorerRoute + "/");
        var nobody = await app.Anonymous().GetAsync(ApiHost.ExplorerRoute + "/");

        // Not there at all for anyone else: a 404, which says nothing of whether there is one.
        await Assert.That((int) offered.StatusCode).IsEqualTo(200);
        await Assert.That((int) refused.StatusCode).IsEqualTo(404);
        await Assert.That((int) nobody.StatusCode).IsEqualTo(404);
    }

    // The client's addresses are constants of its own, since no client references the API.
    [Test]
    public async Task TheDoorsAreWhereEveryClientLooksForThem()
    {
        await Assert.That(Routes.Mcp).IsEqualTo(ApiHost.McpRoute);
        await Assert.That(Routes.Explorer).IsEqualTo(ApiHost.ExplorerRoute);
        await Assert.That(Routes.Audit).IsEqualTo(Brindle.Server.BrindleRecord.ExplorerRoute);
    }

    // With no limit on the client's first request, which is five seconds otherwise. A machine starting
    // many apps at once can take longer, and the error page of an app in Development answers a request
    // given up on with a 499. Over a real connection nobody is there to read that, and the client tries
    // again another way. Here it is read, and is a refusal.
    static Task<McpClient> Connect(BrindleApp app) =>
        McpClient.CreateAsync(
            new HttpClientTransport(
                new()
                {
                    Endpoint = new("http://localhost" + ApiHost.McpRoute),
                    TransportMode = HttpTransportMode.StreamableHttp
                },
                app.Agent(),
                ownsHttpClient: true),
            new() {DiscoverProbeTimeout = Timeout.InfiniteTimeSpan});
}
