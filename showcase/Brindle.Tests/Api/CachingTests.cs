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
        var desk = await app.As("marcus", new AnswerCache());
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

    [Test]
    public async Task ABatchIsNeverConfirmed()
    {
        // A batch is a body, and a body is part of no cache's key. The claim's page and the
        // dashboard are asked in full every time, which is the price of asking once.
        await using var app = await BrindleApp.Start("CachingBatch");
        var cache = new AnswerCache();
        var desk = await app.As("marcus", cache);

        await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);
        await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);

        int[] statuses = [200, 200];
        await Assert.That(desk.Traffic.Requests.Select(_ => _.Method)).IsEquivalentTo(["POST", "POST"]);
        await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
        await Assert.That(cache.Confirmed).IsEqualTo(0);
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
        cache.Keep("a", new("1", [], null));
        cache.Keep("b", new("2", [], null));

        // Used, so it is the other that goes when a third arrives.
        cache.Get("a");
        cache.Keep("c", new("3", [], null));

        await Assert.That(cache.Get("a")).IsNotNull();
        await Assert.That(cache.Get("b")).IsNull();
        await Assert.That(cache.Get("c")).IsNotNull();
    }

    [Test]
    public async Task ReferenceDataIsAskedForOnceHoweverManyPagesWantIt()
    {
        await using var app = await BrindleApp.Start("CachingOnce");
        var desk = await app.As("marcus", new AnswerCache());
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
