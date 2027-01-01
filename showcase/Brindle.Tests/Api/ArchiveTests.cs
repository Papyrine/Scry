using Scry.Linq;

/// <summary>
/// Archived claims: hidden from every query by the model's own filter, and read past it only by a
/// query that asks to, from a caller the server lets.
/// </summary>
public class ArchiveTests
{
    static readonly string[] everyone = ["priya", "marcus", "dana", "felix", "olive", "sam", "tomas", "harriet"];

    static readonly BoardFilter archive = new(Stage: Stage.Archived);

    // begin-snippet: brindleArchiveWho
    [Test]
    public async Task WhoMayReadTheArchive()
    {
        // A line for each persona: what the capability tells their screen, and what the server does
        // when a query of theirs asks to read past the filter. The first is advice and the second
        // is the decision, and on every line here the two agree.
        var app = await SharedApp.Instance;
        var record = new Dictionary<string, object>();
        foreach (var login in everyone)
        {
            var desk = await app.As(login);
            await desk.Scry.Ready;

            string asked;
            try
            {
                var count = await desk.Query.Claim.IgnoreQueryFilters().Where(_ => _.Archived).CountAsync();
                asked = $"{count} archived claims";
            }
            catch (ScryPermissionException refused)
            {
                // What a 403 reaches a client as.
                asked = $"Refused. {refused.Message}";
            }

            record[login] = new
            {
                Can = desk.Query.Commands.CanReadArchive,
                WhyNot = desk.Query.Commands.WhyNotReadArchive,
                Asked = asked
            };
        }

        await Verify(record);
    }
    // end-snippet

    [Test]
    public async Task AnArchivedClaimIsOnNoListButTheArchive()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var listed = await desk.Query.Board(new(Stage: Stage.All)).Take(200).ToListAsync();
        var archived = await desk.Scry.StartBoard(desk.Query, archive, size: 200);

        // Open and closed together are every claim the filter leaves, the archive is the rest, and
        // between them they are every claim there is. A supervisor reads every region.
        await Assert.That(archived.Total).IsGreaterThan(0);
        await Assert.That(archived.Page.Items.Count).IsEqualTo(archived.Total);
        await Assert.That(listed.Select(_ => _.Id).Intersect(archived.Page.Items.Select(_ => _.Id))).IsEmpty();
        await Assert.That(listed.Count + archived.Total).IsEqualTo(Stories.EveryClaim(app));
    }

    [Test]
    public async Task TheArchiveIsReadAPageAtATimeAsEveryBoardIs()
    {
        // Reading past the filter is said once, for the whole query, and the cursor that comes back
        // resumes it as it would any other.
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var start = await desk.Scry.StartBoard(desk.Query, archive, size: 5);
        var walked = start.Page.Items.ToList();
        var page = start.Page;
        while (page.HasMore)
        {
            page = await desk.Query.MoreOfBoard(archive, page.Cursor!, size: 5);
            walked.AddRange(page.Items);
        }

        await Assert.That(start.Total).IsGreaterThan(5);
        await Assert.That(walked.Count).IsEqualTo(start.Total);
        await Assert.That(walked.Select(_ => _.Id).Distinct().Count()).IsEqualTo(start.Total);
        await Assert.That(walked.Select(_ => _.DueAt)).IsEquivalentTo(walked.Select(_ => _.DueAt).Order(), CollectionOrdering.Matching);
    }

    // begin-snippet: brindleArchivedFile
    [Test]
    public async Task AnArchivedClaimOpensWithItsWholeFileOnceTheFilterIsLifted()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");
        var id = Stories.Archived(app);

        var hidden = await desk.Scry.ReadClaimFile(desk.Query, id, ClaimParts.All);
        var file = await desk.Scry.ReadClaimFile(desk.Query, id, ClaimParts.All, archive: true);

        // Asked as any claim is, it is not there. Asked past the filter, it is all there: the
        // claim, and the notes the same filter hides because their claim is archived.
        await Assert.That(hidden).IsNull();
        await Assert.That(file).IsNotNull();
        await Assert.That(file!.Claim.Archived).IsTrue();
        await Assert.That(file.Policy).IsNotNull();
        await Assert.That(file.Customer).IsNotNull();
        await Assert.That(file.Notes).IsNotEmpty();

        // Still one batch each.
        await Assert.That(desk.Traffic.Requests.Count(_ => _.Batch.Count > 0)).IsEqualTo(2);
    }
    // end-snippet

    [Test]
    public async Task ReadingPastTheFilterLiftsNoPolicy()
    {
        // The filter is the model's and the policies are the host's. The privacy officer may read
        // the archive, and may not read a note carrying legal advice, archived or not.
        var app = await SharedApp.Instance;
        var supervisor = await app.As("marcus");
        var officer = await app.As("olive");

        var his = await supervisor.Query.ClaimNote.IgnoreQueryFilters().Where(_ => _.Privileged).CountAsync();
        var hers = await officer.Query.ClaimNote.IgnoreQueryFilters().Where(_ => _.Privileged).CountAsync();
        var all = await officer.Query.ClaimNote.IgnoreQueryFilters().CountAsync();

        await Assert.That(his).IsGreaterThan(0);
        await Assert.That(hers).IsEqualTo(0);
        await Assert.That(all).IsGreaterThan(0);
    }
}
