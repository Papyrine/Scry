/// <summary>
/// Two API nodes behind one gateway. What makes that safe is that a node keeps nothing of its own:
/// these tests are each a way of catching one that did.
/// </summary>
public class NodeTests
{
    [ClassDataSource<Topology>(Shared = SharedType.PerTestSession)]
    public required Topology Topology { get; init; }

    [Test]
    public async Task TheGatewaySharesRequestsBetweenTheNodes()
    {
        var desk = await Topology.As("marcus");
        desk.Answers.Clear();

        for (var i = 0; i < 8; i++)
        {
            await desk.Query.Region.CountAsync();
        }

        string[] both = ["node-a", "node-b"];
        await Assert.That(desk.Answers.Nodes.Distinct().Order()).IsEquivalentTo(both);
    }

    [Test]
    public async Task ASignInOnOneNodeIsReadByTheOther()
    {
        // No gateway: the first node is asked to sign in, and the second is shown the cookie.
        var cookies = new CookieContainer();
        using var first = Topology.Client(Topology.Nodes[0].Url, cookies);
        using var second = Topology.Client(Topology.Nodes[1].Url, cookies);

        await new SessionClient(first).SignIn("priya");
        var session = await new SessionClient(second).Current();

        await Assert.That(session).IsNotNull();
        await Assert.That(session!.Login).IsEqualTo("priya");
    }

    [Test]
    public async Task EachNodeAnswersTheSameQuestionTheSame()
    {
        var cookies = new CookieContainer();
        var onFirst = await Topology.As("priya", Topology.Nodes[0].Url, cookies);
        var onSecond = await Topology.As("priya", Topology.Nodes[1].Url, cookies);

        var first = await onFirst.Query.OpenClaims().Take(50).ToListAsync();
        var second = await onSecond.Query.OpenClaims().Take(50).ToListAsync();

        await Assert.That(first).IsNotEmpty();
        await Assert.That(second).IsEquivalentTo(first);
        await Assert.That(onFirst.Answers.Nodes.Distinct()).IsEquivalentTo(["node-a"]);
        await Assert.That(onSecond.Answers.Nodes.Distinct()).IsEquivalentTo(["node-b"]);
    }

    [Test]
    public async Task NobodyIsAnsweredThroughTheGatewayEither()
    {
        using var http = Topology.Client(Topology.Url, new());
        var scry = ScryClient.ForHttp(http, Routes.Query);

        var refused = await Assert.ThrowsAsync<ScryRequestException>(() => new ScryQuery(scry).Claim.CountAsync());

        await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task TheGatewayServesTheStaffAppAtEveryAddressThatIsNotTheApi()
    {
        using var http = Topology.Client(Topology.Url, new());

        var home = await http.GetStringAsync("");
        var deep = await http.GetStringAsync("claims/BR-2026-000041");
        using var missing = await http.GetAsync("api/nothing-here");

        // A deep link is answered with the app, which then routes it. An address under /api belongs
        // to the nodes, and one they do not know is theirs to refuse.
        await Assert.That(home).Contains("<title>Brindle Claims</title>");
        await Assert.That(deep).IsEqualTo(home);
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }
}
