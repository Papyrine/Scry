/// <summary>
/// What the clients of each release sent, kept by two nodes in one database whose tables the migrator
/// made, and read as one file from either.
/// </summary>
public class ClientUsageNodeTests
{
    [ClassDataSource<Topology>(Shared = SharedType.PerTestSession)]
    public required Topology Topology { get; init; }

    // begin-snippet: brindleUsageAcrossNodes
    [Test]
    public async Task WhatOneNodeWasSentIsInTheFileTheOtherGives()
    {
        // A page somebody has had open since the first release, on a node it went to directly.
        var old = await Topology.As("priya", Topology.Nodes[0].Url);
        old.Scry.SchemaStamp = Stamp("v1");
        await old.Query.Region.Where(_ => _.Name != "a place no region is called").CountAsync();

        // A node keeps what it was sent for a few minutes before writing it down, and writes it at
        // once when it is asked for the file.
        var first = await Topology.As("sam", Topology.Nodes[0].Url);
        await first.Http.GetByteArrayAsync("api/client-usage");

        // The other node was never asked that query, and gives it all the same.
        var second = await Topology.As("sam", Topology.Nodes[1].Url);
        var file = await second.Http.GetStringAsync("api/client-usage");
        await Assert.That(second.Answers.Nodes.Distinct()).IsEquivalentTo(["node-b"]);

        // Under the release that sent it, by the name the migrator gave that release's stamp.
        var released = Read(file).Clients.Single(_ => _.Release == "v1");
        var asked = released.Shapes.SelectMany(_ => _.Conditions).Select(_ => _.Condition);
        await Assert.That(asked.Any(_ => _.Contains("NotEqual"))).IsTrue();

        // The query, and not what it asked about: a value is not kept, whoever sent it.
        await Assert.That(file).DoesNotContain("a place no region is called");
    }
    // end-snippet

    static ScryClientUsage Read(string file)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, file);
            return ScryClientUsage.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    static string Stamp(string release, [CallerFilePath] string file = "")
    {
        var description = Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "contracts", release, "description.json");
        return ScryJson.DeserializeIntrospection(File.ReadAllText(description)).SchemaStamp!;
    }
}
