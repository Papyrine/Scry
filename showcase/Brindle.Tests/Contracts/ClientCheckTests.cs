/// <summary>
/// What the model as it now is means for every release still out, as Scry's own check says it. It reads
/// the folders <see cref="ReleaseTests"/> replays, sends nothing, and opens no database.
/// </summary>
/// <remarks>
/// The two say different things, and neither takes the other's place. The replay sends a request with its
/// values, as the person who sent it, so it finds one the database cannot answer or a policy refuses. The
/// check says what is refused before that, and what the replay cannot see at all: an answer a client may
/// misread, and which old names are still asked for. See docs/contracts.md.
/// </remarks>
public class ClientCheckTests
{
    // begin-snippet: brindleClientCheck
    [Test]
    public async Task WhatThisReleaseMeansForTheClientsStillOut()
    {
        var app = await SharedApp.Instance;
        var processor = app.Services.GetRequiredService<ScryProcessor>();

        var report = processor.CheckClients(Sent().Read());

        await Verify(report.ToString());
    }
    // end-snippet

    /// <summary>
    /// A release has a break in the report where it has a request the replay expects to be refused, and
    /// nowhere else.
    /// </summary>
    [Test]
    public async Task TheReportBreaksWhereTheReplayIsRefused()
    {
        var app = await SharedApp.Instance;
        var processor = app.Services.GetRequiredService<ScryProcessor>();

        var report = processor.CheckClients(Sent().Read());

        await Assert.That(report.Breaks.Select(_ => _.Client).Distinct()).IsEquivalentTo(
            Releases
                .Supported()
                .Where(_ => Releases.Has(_, "refused.json") || Releases.Has(_, "portal-refused.json"))
                .Select(_ => $"v{_}"));
    }

    /// <summary>
    /// The list a deployment that answers only Brindle's own clients is started with: every query of
    /// every release still out. Made from the same files, so a query that changes is a difference here
    /// as well, and the list is never a release behind.
    /// </summary>
    // begin-snippet: brindleTrustedListTest
    [Test]
    public async Task TheTrustedListIsWhatEveryReleaseAsks()
    {
        var changed = Sent().ExportTrusted(Path.Combine(Releases.Folder(), "trusted.json"));

        await Assert.That(changed).IsEqualTo("");
    }
    // end-snippet

    // begin-snippet: brindleClientUsage
    /// <summary>What every supported release's clients send, from the files kept of each.</summary>
    static ScryMemoryUsageStore Sent()
    {
        var usage = new ScryMemoryUsageStore();
        foreach (var release in Releases.Supported())
        {
            var description = ScryJson.DeserializeIntrospection(Releases.Read(release, "description.json"));
            usage.AddClient(description, $"v{release}");

            foreach (var asked in Corpus.Read(Releases.Read(release, "requests.json")))
            {
                // What a caller may do is asked with no body, so there is nothing in it to check.
                if (asked.Request?.ToJsonString() is not { } request)
                {
                    continue;
                }

                switch (asked.Kind)
                {
                    case "command":
                        usage.Add(ScryJson.DeserializeCommandRequest(request));
                        break;

                    case "batch" or "batchUrl":
                        foreach (var query in ScryJson.DeserializeBatchRequest(request).Queries)
                        {
                            usage.Add(query);
                        }

                        break;

                    default:
                        usage.Add(ScryJson.DeserializeRequest(request));
                        break;
                }
            }

            foreach (var (_, request) in JsonNode.Parse(Releases.Read(release, "portal.json"))!.AsObject())
            {
                // The portal's snapshot leaves its stamp out, and it was built from this release's.
                usage.Add(ScryJson.DeserializeRequest(request!.ToJsonString()) with {Stamp = description.SchemaStamp});
            }
        }

        return usage;
    }
    // end-snippet
}
