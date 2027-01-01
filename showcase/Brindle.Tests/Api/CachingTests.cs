using Scry.Linq;

/// <summary>
/// A query asked again while nothing has been written is answered <c>304 Not Modified</c>: the
/// server reads the database's change marker and sends no rows. These hold what that depends on.
/// Each has a server of its own, since a write anywhere in a database moves its marker.
/// </summary>
public class CachingTests
{
    // begin-snippet: brindleNotModified
    [Test]
    public async Task ReferenceDataAskedAgainIsConfirmedAndNotSent()
    {
        await using var app = await BrindleApp.Start("CachingRepeat");
        var cache = new AnswerCache();
        var desk = await app.As("priya", cache);

        var first = await desk.Query.Regions().ToListAsync();
        var second = await desk.Query.Regions().ToListAsync();

        // Both went to the server, as a URL. The first was answered with the rows and a tag, the
        // second with a status and nothing else, and the caller cannot tell them apart.
        int[] statuses = [200, 304];
        await Assert.That(desk.Traffic.Requests.Select(_ => _.Method)).IsEquivalentTo(["GET", "GET"]);
        await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
        await Assert.That(second).IsEquivalentTo(first, CollectionOrdering.Matching);
        await Assert.That(cache.Confirmed).IsEqualTo(1);
    }
    // end-snippet

    // begin-snippet: brindleModified
    [Test]
    public async Task AWriteAnywhereMeansTheNextAskIsAnsweredInFull()
    {
        await using var app = await BrindleApp.Start("CachingWrite");
        var desk = await app.As("marcus", new());
        await desk.Query.Regions().ToListAsync();

        await using (var context = app.NewContext())
        {
            context.Regions.Add(
                new()
                {
                    Code = "ISL",
                    Name = "Islands"
                });
            await context.SaveChangesAsync();
        }

        var after = await desk.Query.Regions().ToListAsync();

        // No stale list: the marker moved with the write, so the tag the client held matched
        // nothing and the rows were sent again, the new one among them.
        int[] statuses = [200, 200];
        await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
        await Assert.That(after.Select(_ => _.Name)).Contains("Islands");
    }
    // end-snippet

    // begin-snippet: brindleCacheScope
    [Test]
    public async Task OneCallersTagConfirmsNothingForAnother()
    {
        // A browser profile outlives a sign-out. Whoever signs in next sends the tags the last
        // person was given, and must not be told that those answers are still current: they were
        // never theirs. The tag is made from who asked, so it matches for nobody else.
        await using var app = await BrindleApp.Start("CachingScope");
        var cache = new AnswerCache();
        var supervisor = await app.As("marcus", cache);
        var all = await supervisor.Query.OpenClaims().Take(200).ToListAsync();

        var adjuster = await app.As("priya", cache);
        var hers = await adjuster.Query.OpenClaims().Take(200).ToListAsync();

        await Assert.That(adjuster.Traffic.Statuses).IsEquivalentTo([200]);
        await Assert.That(hers.Count).IsLessThan(all.Count);
        await Assert.That(hers.All(_ => _.Region == "North")).IsTrue();
    }
    // end-snippet

    // begin-snippet: brindleBatchNotModified
    [Test]
    public async Task APagesWholeBatchIsConfirmedAsOne()
    {
        await using var app = await BrindleApp.Start("CachingBatch");
        var desk = await app.As("marcus", new());

        // The dashboard's ten queries, asked twice. They go as one address, so they have one tag,
        // and the second asking is answered with a status and nothing else. A few seconds on, it is
        // still the same question.
        var first = await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);
        var second = await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime.AddSeconds(20));

        int[] statuses = [200, 304];
        await Assert.That(desk.Traffic.Requests.Select(_ => _.Method)).IsEquivalentTo(["GET", "GET"]);
        await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
        await Assert.That(second.Totals).IsEqualTo(first.Totals);
        await Assert.That(second.Losses).IsEquivalentTo(first.Losses, CollectionOrdering.Matching);
    }
    // end-snippet

    [Test]
    public async Task ABoardComeBackToIsConfirmedPageByPage()
    {
        // Each page's address holds the cursor the one before it was answered with, and a cursor is
        // the same each time its page is. So coming back to a board costs no rows, however far down it
        // was read.
        await using var app = await BrindleApp.Start("CachingBoard");
        var desk = await app.As("marcus", new());

        var before = await ReadBoard();
        desk.Traffic.Clear();
        var after = await ReadBoard();

        await Assert.That(desk.Traffic.Requests.Count).IsGreaterThan(1);
        await Assert.That(desk.Traffic.Statuses.All(_ => _ == 304)).IsTrue();
        await Assert.That(after).IsEquivalentTo(before, CollectionOrdering.Matching);

        async Task<List<int>> ReadBoard()
        {
            var every = new BoardFilter(Stage: Stage.All);
            var start = await desk.Scry.StartBoard(desk.Query, every);
            var page = start.Page;
            var read = page.Items.Select(_ => _.Id).ToList();
            while (page.Cursor is { } cursor)
            {
                page = await desk.Query.MoreOfBoard(every, cursor);
                read.AddRange(page.Items.Select(_ => _.Id));
            }

            return read;
        }
    }

    // begin-snippet: brindleSensitiveApart
    [Test]
    public async Task AClaimOpenedAgainIsConfirmedButForTheValueNoCacheKeeps()
    {
        await using var app = await BrindleApp.Start("CachingClaim");
        Stories.Remember(app);
        var desk = await app.As("dana", new());
        var claim = Stories.Kitchen(app);

        var first = await desk.Scry.ReadClaimFile(desk.Query, claim, ClaimParts.All);
        desk.Traffic.Clear();
        var second = await desk.Scry.ReadClaimFile(desk.Query, claim, ClaimParts.All);

        // Dana is shown the national identifier. It is in an answer of its own, sent in full each
        // time and kept nowhere, and the eleven queries of the rest of the file are one 304: the
        // photos' previews among them, which come as bytes beside the JSON and are kept with it.
        var statuses = desk.Traffic.Statuses.Order();
        await Assert.That(statuses).IsEquivalentTo([200, 304], CollectionOrdering.Matching);
        await Assert.That(second!.Identity!.NationalId).IsNotNull();
        await Assert.That(second.Identity).IsEqualTo(first!.Identity);
        await Assert.That(second.Documents.Count(_ => _.Thumbnail is {Length: > 0})).IsGreaterThan(0);

        // Asked as the page asks it, to read what a cache is told of each.
        using var identity = await desk.Http.GetAsync(
            $"{ApiHost.QueryRoute}?{QueryUrl.Parameter}={QueryUrl.Encode(desk.Query.IdentityOf(claim).ToScryRequest())}");
        await Assert.That(identity.Headers.CacheControl!.NoStore).IsTrue();
        await Assert.That(identity.Headers.ETag).IsNull();
    }
    // end-snippet

    [Test]
    public async Task AFreezeIsNeverHiddenByAnAnswerMadeBeforeTheNodeHeardOfIt()
    {
        // This node reads the freeze so seldom that it will not notice one by itself. Whoever starts
        // it does so on another node: the row is written, and nothing here is told.
        await using var app = await BrindleApp.Start("CachingFreeze", _ => _["Brindle:FreezeKeptFor"] = "01:00:00");
        Stories.Remember(app);
        var desk = await app.As("priya", new());
        var claim = Stories.Roof(app);
        await desk.Scry.ReadClaimFile(desk.Query, claim, ClaimParts.None);

        await using (var context = app.NewContext())
        {
            context.Freezes.Add(
                new()
                {
                    Id = 1,
                    Reason = "May's books are closing.",
                    StartedBy = "Felix Marsh",
                    StartedAt = Seed.ReferenceTime
                });
            await context.SaveChangesAsync();
        }

        // Asked after the write and before this node has read the freeze: the answer is the old one,
        // and it is tagged under the marker the write moved.
        var unaware = await desk.Scry.ReadClaimFile(desk.Query, claim, ClaimParts.None);
        await Assert.That(unaware!.Actions!.CanReserve).IsTrue();

        // The node hears of it. Nothing more is written, so the marker stands where it did, and the
        // answer just given is refused confirmation all the same.
        app.Services.GetRequiredService<FreezeState>().Set("May's books are closing.", Seed.ReferenceTime);
        var aware = await desk.Scry.ReadClaimFile(desk.Query, claim, ClaimParts.None);

        int[] statuses = [200, 200, 200];
        await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
        await Assert.That(aware!.Actions!.CanReserve).IsFalse();
        await Assert.That(aware.Actions.WhyNotReserve).Contains("frozen for month end");
    }

    [Test]
    public async Task EveryAnswerToAUrlSaysWhoMayKeepIt()
    {
        // Private, so no proxy between the browser and the gateway keeps one caller's rows for the
        // next, and no-cache, so a kept copy is checked with the server before it is used again.
        await using var app = await BrindleApp.Start("CachingHeaders");
        var desk = await app.As("priya");
        var request = desk.Query.Regions().ToScryRequest();

        using var response = await desk.Http.GetAsync($"{ApiHost.QueryRoute}?{QueryUrl.Parameter}={QueryUrl.Encode(request)}");

        await Assert.That(response.Headers.ETag).IsNotNull();
        await Assert.That(response.Headers.CacheControl!.Private).IsTrue();
        await Assert.That(response.Headers.CacheControl.NoCache).IsTrue();
    }

    [Test]
    public async Task TheStoreHoldsSoManyAnswersAndForgetsTheOneLeastUsed()
    {
        var cache = new AnswerCache(capacity: 2);
        cache.Keep("a", new("1", [], "application/json", null));
        cache.Keep("b", new("2", [], "application/json", null));

        // Used, so it is the other that goes when a third arrives.
        cache.Get("a");
        cache.Keep("c", new("3", [], "application/json", null));

        await Assert.That(cache.Get("a")).IsNotNull();
        await Assert.That(cache.Get("b")).IsNull();
        await Assert.That(cache.Get("c")).IsNotNull();
    }

    [Test]
    public async Task ReferenceDataIsAskedForOnceHoweverManyPagesWantIt()
    {
        await using var app = await BrindleApp.Start("CachingOnce");
        var desk = await app.As("marcus", new());
        var reference = new ReferenceData(desk.Query);

        // Two pages at once, then a third later: one request.
        var together = await Task.WhenAll(reference.Regions(), reference.Regions());
        await reference.Regions();
        await Assert.That(desk.Traffic.Requests).HasSingleItem();
        await Assert.That(together[0].Count).IsEqualTo(4);

        // Forgotten, it checks with the server, which says nothing changed.
        reference.Forget();
        await reference.Regions();
        int[] statuses = [200, 304];
        await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
    }
}
