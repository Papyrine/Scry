using Scry.Linq;

/// <summary>
/// The workboard, read as the page reads it: its top in one request, then a page at a time from
/// where the last one ended. The seed for tests is a few dozen claims, so these ask for small pages.
/// </summary>
public class WorkboardTests
{
    static readonly BoardFilter everything = new(Stage: Stage.All);

    // begin-snippet: brindleBoardWalk
    [Test]
    public async Task ABoardWalkedByCursorListsEveryClaimOnceAndInOrder()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var start = await desk.Scry.StartBoard(desk.Query, everything, size: 7);
        var walked = start.Page.Items.ToList();
        var page = start.Page;
        while (page.HasMore)
        {
            // A page with more after it always says where they start. A null here would be the
            // server saying this order is not one it can resume, and the board falling back to
            // counting rows off from the top.
            await Assert.That(page.Cursor).IsNotNull();
            page = await desk.Query.MoreOfBoard(everything, page.Cursor!, size: 7);
            walked.AddRange(page.Items);
        }

        var asked = await desk.Query.Board(everything).Take(200).ToListAsync();

        await Assert.That(walked.Count).IsEqualTo(start.Total);
        await Assert.That(walked.Select(_ => _.Id)).IsEquivalentTo(asked.Select(_ => _.Id), CollectionOrdering.Matching);
        await Assert.That(walked.Count).IsGreaterThan(7 * 3);
    }
    // end-snippet

    // begin-snippet: brindleBoardRoundTrips
    [Test]
    public async Task TheTopOfABoardIsOneRequestAndEachPageAfterItOneMore()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var start = await desk.Scry.StartBoard(desk.Query, everything, size: 10);

        // The first page and the count of the whole board: two queries of the claims, one round trip.
        var top = desk.Traffic.Requests.Single();
        string[] expected = ["Claim", "Claim"];
        await Assert.That(top.Path).IsEqualTo($"{ApiHost.QueryRoute}/batch");
        await Assert.That(top.Batch).IsEquivalentTo(expected);

        await desk.Query.MoreOfBoard(everything, start.Page.Cursor!, size: 10);

        await Assert.That(desk.Traffic.Requests.Count).IsEqualTo(2);
        await Assert.That(desk.Traffic.Requests[1].Path).IsEqualTo(ApiHost.QueryRoute);
    }
    // end-snippet

    [Test]
    public async Task AFilterChangedBetweenPagesStillResumes()
    {
        // The cursor is a place in an order, and narrowing what is ordered leaves the place where it
        // was. A board filtered after its first page carries on from the same row.
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var start = await desk.Scry.StartBoard(desk.Query, everything, size: 10);
        var last = start.Page.Items[^1];
        var open = new BoardFilter();

        var next = await desk.Query.MoreOfBoard(open, start.Page.Cursor!, size: 200);

        var expected = (await desk.Query.Board(open).Take(200).ToListAsync())
            .Where(_ => _.DueAt > last.DueAt || (_.DueAt == last.DueAt && _.Id > last.Id))
            .Select(_ => _.Id);
        await Assert.That(next.Items).IsNotEmpty();
        await Assert.That(next.Items.Select(_ => _.Id)).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task WhatEachFilterLeaves()
    {
        // The supervisor's board, narrowed each way the page can narrow it. A reviewed record: a
        // change to the seed, to a policy or to what a filter means shows here as a changed count.
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");
        var filters = new Dictionary<string, BoardFilter>
        {
            ["Open"] = new(),
            ["Closed"] = new(Stage: Stage.Closed),
            ["All"] = everything,
            ["Open, storm"] = new(Loss: LossType.Storm),
            ["Open, overdue"] = new(DueBefore: Seed.ReferenceTime),
            ["All, 'gale'"] = new("gale", Stage.All),
            ["All, 'Lowe'"] = new("Lowe", Stage.All),
            ["All, '000041'"] = new("000041", Stage.All),
            ["Open, '  fire '"] = new("  fire "),
            ["All, storm, 'roof'"] = new("roof", Stage.All, LossType.Storm),
            ["All, 'nothing like this'"] = new("nothing like this", Stage.All)
        };

        var left = new Dictionary<string, object>();
        foreach (var (name, filter) in filters)
        {
            var start = await desk.Scry.StartBoard(desk.Query, filter, size: 3);
            left[name] = new
            {
                start.Total,
                First = start.Page.Items.Select(_ => $"{_.Number} {_.Status}: {_.Summary} ({_.Customer})")
            };
        }

        await Verify(left);
    }

    [Test]
    public async Task ASearchFindsOnlyWhatTheCallerMayRead()
    {
        // The burglary is in the South. The supervisor's search finds it by its number, and the
        // North's adjuster, typing the same number, is told there is no such claim: the search
        // runs over her rows.
        var app = await SharedApp.Instance;
        var supervisor = await app.As("marcus");
        var adjuster = await app.As("priya");
        var burglary = Stories.Burglary(app);
        var filter = new BoardFilter(Stories.Number(app, burglary), Stage.All);

        var found = await supervisor.Scry.StartBoard(supervisor.Query, filter);
        var hidden = await adjuster.Scry.StartBoard(adjuster.Query, filter);

        await Assert.That(found.Total).IsEqualTo(1);
        await Assert.That(found.Page.Items.Single().Id).IsEqualTo(burglary);
        await Assert.That(hidden.Total).IsEqualTo(0);
        await Assert.That(hidden.Page.Items).IsEmpty();
    }

    [Test]
    public async Task WhatIsTypedIsAValueAndNeverPartOfTheQuery()
    {
        // The characters that mean something to SQL's LIKE, and one that ends a string. Each is
        // looked for as itself, finds nothing, and breaks nothing.
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        foreach (var text in new[] {"%", "_", "[a-z]", "'; DROP TABLE Claims; --", "%' OR '1'='1"})
        {
            var start = await desk.Scry.StartBoard(desk.Query, new(text, Stage.All));

            await Assert.That(start.Total).IsEqualTo(0);
        }

        await Assert.That((await desk.Scry.StartBoard(desk.Query, everything)).Total).IsGreaterThan(0);
    }
}
