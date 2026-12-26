using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

/// <summary>
/// The record of what was sent, kept by two nodes in one database and read back through a host of
/// its own, and an agent reaching the nodes through the gateway. A topology of its own, so that its
/// record holds what these tests asked and nothing else.
/// </summary>
[NotInParallel(nameof(RecordNodeTests))]
public class RecordNodeTests
{
    [ClassDataSource<Topology>(Shared = SharedType.PerClass)]
    public required Topology Topology { get; init; }

    // begin-snippet: brindleRecordAcrossNodes
    [Test]
    public async Task WhatEitherNodeSentIsInTheOneRecord()
    {
        var pipe = await Claim("Burst pipe in loft flooded two bedrooms", 6_200);

        // One caller answered by each node, by going to it directly.
        var adjuster = await Topology.As("priya", Topology.Nodes[0].Url);
        await adjuster.Query.ClaimById(pipe).FirstOrDefaultAsync();
        var supervisor = await Topology.As("marcus", Topology.Nodes[1].Url);
        await supervisor.Query.ClaimById(pipe).FirstOrDefaultAsync();

        // Each answer was committed to the record's database before it was sent, by the node that
        // sent it. Read here past every host, as the audit host reads it.
        await Topology.RecordSettled();
        var received = new List<string>();
        await foreach (var row in Topology.Record().ReceiversOf("Claim", [pipe]))
        {
            received.Add($"{row.Event.Caller} from {row.Event.Node}");
        }

        await Assert.That(received.Order()).IsEquivalentTo(["marcus from node-b", "priya from node-a"]);
    }
    // end-snippet

    // begin-snippet: brindleAgentThroughGateway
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
                        """.Replace("KEY", burglary.ToString(System.Globalization.CultureInfo.InvariantCulture)))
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
    // end-snippet

    [Test]
    public async Task TheRecordIsReadBackByThePrivacyOfficerAndNobodyElse()
    {
        // The audit host is behind the gateway, at the staff app's own origin, so the cookie a
        // person was given by a node is the one it reads.
        var officer = await Topology.As("olive");
        var adjuster = await Topology.As("priya");
        using var nobody = Topology.Client(Topology.Url, new());

        var offered = await officer.Http.GetAsync(Routes.Audit + "/");
        var refused = await adjuster.Http.GetAsync(Routes.Audit + "/");
        var unknown = await nobody.GetAsync(Routes.Audit + "/");

        // A 404 and not a 403: whether there is a record to read is not said to anyone who may not read it.
        await Assert.That((int) offered.StatusCode).IsEqualTo(200);
        await Assert.That(await offered.Content.ReadAsStringAsync()).Contains("<base href=\"/audit/\"");
        await Assert.That((int) refused.StatusCode).IsEqualTo(404);
        await Assert.That((int) unknown.StatusCode).IsEqualTo(404);
    }

    [Test]
    public async Task TheExplorerIsServedThroughTheGatewayToStaff()
    {
        var staff = await Topology.As("priya");
        var customer = await Topology.As("harriet");

        var offered = await staff.Http.GetAsync(Routes.Explorer + "/");
        var refused = await customer.Http.GetAsync(Routes.Explorer + "/");

        await Assert.That((int) offered.StatusCode).IsEqualTo(200);
        await Assert.That((int) refused.StatusCode).IsEqualTo(404);
    }

    // Found in the database and not by asking: asking is a read, and would be in the record.
    Task<int> Claim(string summary, decimal claimed) =>
        Topology.Scalar<int>(
            $"SELECT Id FROM Claims WHERE Summary = '{summary}' AND ClaimedAmount = {claimed.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
}
