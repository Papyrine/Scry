using Scry.Linq;

/// <summary>
/// The dashboard, read as the page reads it. Every figure on it is worked out by the database over
/// the rows the caller may read, so the same request is a different dashboard to each desk.
/// </summary>
public class DashboardTests
{
    static readonly string[] everyone = ["priya", "marcus", "dana", "felix", "olive", "sam", "tomas", "harriet"];

    [Test]
    [MethodDataSource(nameof(Desks))]
    public async Task TheDashboardAsEachDeskReadsIt(string login)
    {
        var app = await SharedApp.Instance;
        var desk = await app.As(login);

        var dashboard = await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);

        // Every member written, a nought and a first enum value included: a count of none is a finding.
        await Verify(dashboard)
            .UseParameters(login)
            .AddExtraSettings(_ => _.DefaultValueHandling = Argon.DefaultValueHandling.Include)
            .DontScrubDateTimes();
    }

    public static IEnumerable<string> Desks() => ["marcus", "priya", "felix", "tomas"];

    // begin-snippet: brindleDashboardRoundTrip
    [Test]
    public async Task TheWholeDashboardIsOneRequest()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);

        // Ten queries over five sources, one of them not a table at all, and one round trip.
        var sent = desk.Traffic.Requests.Single();
        string[] expected =
        [
            "Claim", "Claim", "Claim", "Claim",
            "RegionWorkload", "Claim", "Payment", "CatastropheEvent", "Claim", "ClaimNote"
        ];
        await Assert.That(sent.Path).IsEqualTo($"{ApiHost.QueryRoute}/batch");
        await Assert.That(sent.Batch).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }
    // end-snippet

    // begin-snippet: brindleDashboardAgrees
    [Test]
    [MethodDataSource(nameof(Staff))]
    public async Task EveryFigureIsTheSameClaimsCountedAnotherWay(string login)
    {
        // The headline is four aggregates, the regions are a view written in SQL, and the kinds of
        // loss are a grouped query. Three ways to the same claims, narrowed by the same policy, and
        // they have to add up to one another for every desk.
        var app = await SharedApp.Instance;
        var desk = await app.As(login);

        var dashboard = await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);
        var board = await desk.Query.OpenClaims().Take(200).ToListAsync();

        await Assert.That(dashboard.Totals.Open).IsEqualTo(board.Count);
        await Assert.That(dashboard.Totals.Overdue).IsEqualTo(board.Count(_ => _.DueAt < Seed.ReferenceTime));
        await Assert.That(dashboard.Totals.Unassigned).IsEqualTo(board.Count(_ => _.Adjuster is null));
        await Assert.That(dashboard.Regions.Sum(_ => _.Open)).IsEqualTo(board.Count);
        await Assert.That(dashboard.Regions.Sum(_ => _.Unassigned)).IsEqualTo(dashboard.Totals.Unassigned);
        await Assert.That(dashboard.Regions.Sum(_ => _.Reserve)).IsEqualTo(dashboard.Totals.Reserve ?? 0);
        await Assert.That(dashboard.Losses.Sum(_ => _.Claims)).IsEqualTo(board.Count);
        await Assert.That(dashboard.Losses.Sum(_ => _.Overdue)).IsEqualTo(dashboard.Totals.Overdue);
        await Assert.That(dashboard.Losses.Sum(_ => _.Claimed)).IsEqualTo(board.Sum(_ => _.ClaimedAmount));
        await Assert.That(dashboard.Exposures.Sum(_ => _.Claims)).IsEqualTo(board.Count);
    }
    // end-snippet

    public static IEnumerable<string> Staff() => ["priya", "marcus", "dana", "felix", "olive", "sam"];

    [Test]
    public async Task ARegionWithNothingOpenStillHasItsLine()
    {
        // Which is what the view is for: it is written from the regions outward, and a query that
        // grouped the claims would have no group for a region with none.
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var regions = await desk.Query.Workload().ToListAsync();
        var every = await desk.Query.Region.CountAsync();

        await Assert.That(regions.Count).IsEqualTo(every);
    }

    [Test]
    public async Task TheFeedIsTheSameForEveryoneWhoHasSignedIn()
    {
        // The catastrophe feed is published by the industry and says nothing about a person or a
        // claim, so it has no policy. What it is read beside does.
        var app = await SharedApp.Instance;
        foreach (var login in everyone)
        {
            var desk = await app.As(login);

            var feed = await desk.Query.Catastrophes().ToListAsync();

            await Assert.That(feed.Select(_ => _.Code)).IsEquivalentTo(["CAT-2605", "CAT-2603", "CAT-2511", "CAT-2508"], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task TheLatestIsTheNewestOfBothKindsNewestFirst()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var dashboard = await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);
        var combined = await desk.Query.Latest().ToListAsync();

        // The server hands back both sides whole: the newest few notes and the newest few payments.
        await Assert.That(combined.Count).IsEqualTo(DashboardQueries.Newest * 2);
        await Assert.That(combined.Count(_ => _.What.StartsWith("Payment proposed to ", StringComparison.Ordinal))).IsEqualTo(DashboardQueries.Newest);

        // The page shows the newest of the two together, in an order made on the client.
        var shown = dashboard.Latest;
        await Assert.That(shown.Count).IsEqualTo(DashboardQueries.Newest);
        await Assert.That(shown.Select(_ => _.At)).IsEquivalentTo(shown.Select(_ => _.At).OrderDescending(), CollectionOrdering.Matching);
        await Assert.That(shown[0].At).IsEqualTo(combined.Max(_ => _.At));
    }

    // begin-snippet: brindleDashboardOutside
    [Test]
    public async Task AskedFromOutsideTheDashboardIsOnlyTheCallersOwn()
    {
        // The page is not offered to a repair firm or a customer. The request is theirs to send all
        // the same, and it is answered like any other: from the rows they may read. The workload
        // view is management information and has no line for them, the desk's notes are not theirs,
        // and the reserve is masked. A masked value reads as null and a sum skips a null, so the
        // sum of a figure nobody showed them is nought: the answer a caller with no claims gets.
        var app = await SharedApp.Instance;
        var firm = await app.As("tomas");
        var customer = await app.As("harriet");

        var asFirm = await firm.Scry.ReadDashboard(firm.Query, Seed.ReferenceTime);
        var asCustomer = await customer.Scry.ReadDashboard(customer.Query, Seed.ReferenceTime);

        await Assert.That(asFirm.Totals.Open).IsEqualTo(1);
        await Assert.That(asFirm.Totals.Reserve).IsEqualTo(0);
        await Assert.That(asFirm.Regions).IsEmpty();
        await Assert.That(asFirm.Payments).IsEmpty();
        await Assert.That(asFirm.Latest).IsEmpty();
        await Assert.That(asFirm.Losses.Single().Claimed).IsEqualTo(0);

        await Assert.That(asCustomer.Totals.Reserve).IsEqualTo(0);
        await Assert.That(asCustomer.Regions).IsEmpty();
        await Assert.That(asCustomer.Latest.All(_ => _.What.StartsWith("Payment proposed to ", StringComparison.Ordinal))).IsTrue();
    }
    // end-snippet
}
