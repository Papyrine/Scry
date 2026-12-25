/// <summary>
/// The first moments of a new deployment, which is when two nodes can disagree about the key
/// sign-ins are protected with. On a topology of its own: it has to be one nobody has signed in to.
/// </summary>
public class FirstSignInTests
{
    static readonly string[] logins = ["priya", "marcus", "dana", "felix", "olive", "sam", "tomas", "harriet"];

    [ClassDataSource<Topology>(Shared = SharedType.None)]
    public required Topology Topology { get; init; }

    [Test]
    public async Task NodesAskedAtOnceForTheirFirstSignInShareOneKey()
    {
        // A node with no key makes one, so two nodes asked together would each make one, and each
        // would then write cookies the other cannot read. The migrator writes the key before either
        // starts. This is that failure, asked for directly: eight sign-ins at once, half on each node.
        const string keys = "select count(*) from SigningKeys";
        await Assert.That(await Topology.Scalar<int>(keys)).IsEqualTo(1);

        var desks = await Task.WhenAll(
            logins.Select((login, index) => Topology.As(login, Topology.Nodes[index % 2].Url)));

        for (var index = 0; index < desks.Length; index++)
        {
            // Each cookie, shown to the node that did not write it.
            var other = Topology.Nodes[(index + 1) % 2].Url;
            using var http = Topology.Client(other, desks[index].Answers.Cookies);

            var session = await new SessionClient(http).Current();

            await Assert.That(session?.Login).IsEqualTo(logins[index]);
        }

        await Assert.That(await Topology.Scalar<int>(keys)).IsEqualTo(1);
    }
}
