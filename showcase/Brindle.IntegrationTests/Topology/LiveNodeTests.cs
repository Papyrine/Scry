using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

/// <summary>
/// Queries held open against a topology with more than one node: a write on one node reaching a
/// query held on the other, work done by the worker reaching both, a node going away under a held
/// query, and the hub behind the gateway. A topology of its own, since every test here writes and
/// one of them stops a node.
/// </summary>
[NotInParallel(nameof(LiveNodeTests))]
public class LiveNodeTests
{
    [ClassDataSource<Topology>(Shared = SharedType.PerClass)]
    public required Topology Topology { get; init; }

    static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    // begin-snippet: brindleLiveAcrossNodes
    [Test]
    public async Task AWriteOnOneNodeReachesAQueryHeldOnTheOther()
    {
        // Held on node B, by going to it directly: through the gateway there is no saying which
        // node a request lands on.
        var reading = await Topology.As("priya", Topology.Nodes[1].Url);
        var claim = await Claim(reading, "Burst pipe in loft flooded two bedrooms", 6_200);
        await using var answers = reading.Query.ClaimNow(claim).GetAsyncEnumerator();
        var first = await Next(answers);

        // Written on node A. Node B was not told: nothing connects the two but the database, whose
        // change marker each node with a query held open reads once a second.
        var writing = await Topology.As("marcus", Topology.Nodes[0].Url);
        await writing.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Plumber has isolated the supply."});

        var second = await Next(answers);
        await Assert.That(second!.Notes).IsEqualTo(first!.Notes + 1);
        await Assert.That(reading.Answers.Nodes.Distinct()).IsEquivalentTo(["node-b"]);
    }
    // end-snippet

    // begin-snippet: brindleLiveWorker
    [Test]
    public async Task WorkDoneByTheWorkerReachesAQueryHeldOnANode()
    {
        var reading = await Topology.As("priya", Topology.Nodes[0].Url);
        var claim = await Claim(reading, "Kitchen fire from chip pan", 18_500);
        await using var answers = reading.Query.ClaimNow(claim).GetAsyncEnumerator();
        var first = await Next(answers);
        await Assert.That(first!.Issued).IsEqualTo(0);

        // Approved on one node by a supervisor, which the held query hears of as any write.
        var supervisor = await Topology.As("marcus", Topology.Nodes[1].Url);
        var payment = await supervisor.Query
            .Payment
            .Where(_ => _.ClaimId == claim && _.Status == PaymentStatus.Proposed)
            .Select(_ => new Found(_.Id))
            .FirstAsync();
        await supervisor.Query.Commands.ApprovePayment(new() {Id = payment!.Id});
        var approved = await Next(answers);
        await Assert.That(approved!.Approved).IsEqualTo(1);

        // Sent to the bank by finance. The node only queues that; the worker, a third process
        // with no query held and no caller, does it and saves.
        var finance = await Topology.As("felix", Topology.Nodes[1].Url);
        await finance.Query.Commands.IssuePayment(new() {Id = payment!.Id});

        var issued = await Next(answers);
        await Assert.That(issued!.Issued).IsEqualTo(1);
    }
    // end-snippet

    // begin-snippet: brindleLiveHub
    [Test]
    public async Task AQueryIsHeldOverTheHubBehindTheGateway()
    {
        // Signed in over HTTP, as a browser is. The cookie is then the socket's too.
        var desk = await Topology.As("priya");
        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                $"{Topology.Url}{Routes.Hub}",
                _ =>
                {
                    _.Cookies = desk.Answers.Cookies;

                    // No negotiation: the gateway shares requests out between the nodes, and a
                    // socket opened on one node knows nothing of what was negotiated with another.
                    _.SkipNegotiation = true;
                    _.Transports = HttpTransportType.WebSockets;
                })
            .Build();
        await connection.StartAsync();
        var hub = new ScryQuery(ScrySignalRClient.Create(connection));

        var claim = await Claim(desk, "Roof tiles lifted in overnight gale", 4_800);
        await using var answers = hub.ClaimNow(claim).GetAsyncEnumerator();
        var first = await Next(answers);

        var supervisor = await Topology.As("marcus");
        await supervisor.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Roofer's quote received."});

        // The same query, the same policies, the same answer: only the way it travelled differs.
        var second = await Next(answers);
        await Assert.That(second!.Notes).IsEqualTo(first!.Notes + 1);
    }
    // end-snippet

    [Test]
    public async Task NobodyOpensTheHubWithoutSigningIn()
    {
        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                $"{Topology.Url}{Routes.Hub}",
                _ =>
                {
                    _.SkipNegotiation = true;
                    _.Transports = HttpTransportType.WebSockets;
                })
            .Build();

        await Assert.That(async () => await connection.StartAsync()).ThrowsException();
    }

    // begin-snippet: brindleLiveRestart
    [Test]
    public async Task AQueryHeldOnANodeThatRestartsIsAskedAgainAndGoesOn()
    {
        var node = Topology.Nodes[1];
        var reading = await Topology.As("priya", node.Url);
        var claim = await Claim(reading, "Roof tiles lifted in overnight gale", 4_800);
        var live = reading.Query.ClaimNow(claim);
        await using var answers = live.GetAsyncEnumerator();
        var first = await Next(answers);

        // The node goes, as in a deployment, and comes back. Nothing here asks again: the client
        // does, for as long as it takes, and is signed in to the new process by the same cookie.
        await node.Stop();
        await node.Start();

        // Asked again, the query came to the answer its caller already had, so nothing was sent.
        // A write, on the other node, is the next thing heard.
        var writing = await Topology.As("marcus", Topology.Nodes[0].Url);
        await writing.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Scaffolding booked for Thursday."});

        var second = await Next(answers);
        await Assert.That(second!.Notes).IsEqualTo(first!.Notes + 1);
    }
    // end-snippet

    // One of the seed's stories, which are the claims written by hand: known by what happened and
    // what was claimed, since the generated claims draw on the same few sentences.
    static async Task<int> Claim(Desk desk, string summary, decimal claimed) =>
        (await desk.Query.Claim.Where(_ => _.Summary == summary && _.ClaimedAmount == claimed).Select(_ => new Found(_.Id)).SingleAsync())!.Id;

    sealed record Found(int Id);

    static async Task<T> Next<T>(IAsyncEnumerator<T> answers)
    {
        await Assert.That(await answers.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        return answers.Current;
    }
}
