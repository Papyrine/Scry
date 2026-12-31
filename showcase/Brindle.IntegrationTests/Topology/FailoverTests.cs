/// <summary>
/// A node going away and coming back, which is what every deployment and every crash is. On a
/// topology of its own: this stops a node, and the other tests are using theirs.
/// </summary>
public class FailoverTests
{
    [ClassDataSource<Topology>(Shared = SharedType.None)]
    public required Topology Topology { get; init; }

    // begin-snippet: brindleFailover
    [Test]
    public async Task ANodeThatStopsIsLeftOutAndOneThatReturnsIsUsedAgain()
    {
        var desk = await Topology.As("marcus");
        var leaving = Topology.Nodes[1];

        await leaving.Stop();

        // The gateway finds out by asking: a request or two may be sent to the node that has gone
        // before it is left out. After that, everything is answered, and by the node that stayed.
        // The caller is still signed in, on a cookie the other node may have written.
        await Until(desk, answers => answers.All(_ => _ == "node-a"));

        await leaving.Start();

        await Until(desk, answers => answers.Contains("node-b"));
    }
    // end-snippet

    // Asks until twelve requests in a row are answered and their answers are as expected, or gives up.
    static async Task Until(Desk desk, Func<IReadOnlyList<string>, bool> expected)
    {
        const int run = 12;
        var patience = Stopwatch.StartNew();
        while (patience.Elapsed < TimeSpan.FromSeconds(30))
        {
            desk.Answers.Clear();
            try
            {
                for (var i = 0; i < run; i++)
                {
                    await desk.Query.Region.CountAsync();
                }
            }
            catch (Exception exception) when (exception is ScryRequestException or HttpRequestException)
            {
                // Sent to the node that has gone. The gateway has not yet noticed.
                await Task.Delay(250);
                continue;
            }

            if (expected(desk.Answers.Nodes))
            {
                return;
            }

            await Task.Delay(250);
        }

        Assert.Fail($"The gateway did not settle within thirty seconds. The last answers came from: {string.Join(", ", desk.Answers.Nodes)}");
    }
}
