using Scry.Linq;

/// <summary>
/// The record of what was sent: every row and value the server has handed to anyone, and to whom.
/// Each test has a server of its own, so that its record holds what the test asked and nothing else.
/// </summary>
public class RecordTests
{
    static readonly DateTimeOffset start = DateTimeOffset.MinValue;

    static readonly DateTimeOffset end = DateTimeOffset.MaxValue;

    // begin-snippet: brindleWhoWasSent
    [Test]
    public async Task WhoWasSentTheKitchenFire()
    {
        await using var app = await BrindleApp.Start("RecordReceivers");
        var kitchen = Stories.Kitchen(app);

        // Its adjuster opens the file, the fraud analyst reads one line of it, and a repair firm
        // with no job on it asks for every claim it may read.
        var priya = await app.As("priya");
        await priya.Scry.ReadClaimFile(priya.Query, kitchen, ClaimParts.All);
        var dana = await app.As("dana");
        await dana.Query.ClaimById(kitchen).FirstOrDefaultAsync();
        var tomas = await app.As("tomas");
        await tomas.Query.OpenClaims().ToListAsync();

        // The question a customer may put to an insurer, and a regulator will: who has seen this?
        var record = app.Services.GetRequiredService<IScryDisclosureReader>();
        var received = new List<ScryRowDisclosure>();
        await foreach (var row in record.ReceiversOf("Claim", [kitchen]))
        {
            received.Add(row);
        }

        // The firm asked, and was answered, and is not here: the row was never among what it was sent.
        string?[] callers = ["dana", "priya"];
        await Assert.That(received.Select(_ => _.Event.Caller).Distinct().Order()).IsEquivalentTo(callers);
        await Verify(
            received
                .Select(_ => new
                {
                    _.Event.Caller,
                    _.Event.Kind,
                    _.Event.Source,
                    _.Via,
                    Versioned = _.Version is not null
                })
                .Distinct()
                .OrderBy(_ => _.Caller)
                .ThenBy(_ => _.Source)
                .ThenBy(_ => _.Via)
                .ThenBy(_ => _.Kind));
    }
    // end-snippet

    [Test]
    public async Task AnAnswerOfReferenceDataAloneIsSentAsItWasAndNotRecorded()
    {
        await using var app = await BrindleApp.Start("RecordReference");
        var desk = await app.As("priya");

        await desk.Query.Regions().ToListAsync();
        await desk.Query.CoverTypes().ToListAsync();

        // Regions and cover types are about nobody, and are left out of the record: so an answer
        // of nothing else is one a browser may keep, as it could before anything was recorded.
        await Assert.That(await Received(app, "priya")).IsEmpty();
    }

    // begin-snippet: brindleRecordedAnswer
    [Test]
    public async Task WhatACallerWasSentCanBeReadBackAsItWasSent()
    {
        await using var app = await BrindleApp.Start("RecordReadBack");
        var roof = Stories.Roof(app);
        var desk = await app.As("harriet");

        var sent = await desk.Query.ClaimById(roof).FirstOrDefaultAsync();

        var record = app.Services.GetRequiredService<IScryDisclosureReader>();
        var entry = (await Received(app, "harriet")).Single();
        var answer = await record.Reconstruct(entry.Event.Id);

        // Not a log line saying that a claim was asked for: the bytes that were sent, which name
        // the customer's own claim and hold no reserve, since a customer is not shown one.
        var text = Encoding.UTF8.GetString(answer!.Units.Single().Content.Bytes.Span);
        await Assert.That(text).Contains(sent!.Number);
        await Assert.That(entry.Close!.Outcome).IsEqualTo(ScryDisclosureOutcome.Released);
        await Assert.That(answer.Units.Single().Entities.Select(_ => _.Source)).Contains("Claim");
    }
    // end-snippet

    [Test]
    public async Task BeingToldACopyStillStandsIsRecordedToo()
    {
        await using var app = await BrindleApp.Start("RecordConfirmed");
        var roof = Stories.Roof(app);
        var desk = await app.As("priya", new AnswerCache());

        await desk.Query.ClaimById(roof).FirstOrDefaultAsync();
        await desk.Query.ClaimById(roof).FirstOrDefaultAsync();

        // The second was a 304 with no rows in it. The caller's browser showed the claim again all
        // the same, so the record says they were shown it twice.
        int[] statuses = [200, 304];
        await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
        var deliveries = (await Received(app, "priya")).Select(_ => _.Event.Delivery).Order();
        await Assert.That(deliveries).IsEquivalentTo([ScryDisclosureDelivery.Sent, ScryDisclosureDelivery.Confirmed]);
    }

    // begin-snippet: brindleErasure
    [Test]
    public async Task ACustomerErasedFromTheRecordLeavesWhoWasSentThemAndNotWhatWasSent()
    {
        await using var app = await BrindleApp.Start("RecordErasure");
        var roof = Stories.Roof(app);
        var desk = await app.As("priya");
        await desk.Query.CustomerOf(roof).FirstAsync();
        int customer;
        await using (var context = app.NewContext())
        {
            customer = context.Claims.Where(_ => _.Id == roof).Select(_ => _.Policy!.PolicyholderId).Single();
        }

        var services = app.Services;
        var erased = await services.GetRequiredService<IScryDisclosureEraser>().EraseAsync("Policyholder", [customer], "olive");

        // The record still says that Priya was sent this customer, and when. What she was sent is gone.
        var record = services.GetRequiredService<IScryDisclosureReader>();
        var entry = (await Received(app, "priya")).Single();
        var answer = await record.Reconstruct(entry.Event.Id);
        await Assert.That(erased.Units).IsGreaterThan(0);
        await Assert.That(answer!.Units.Single().Erased).IsTrue();
        await Assert.That(answer.Units.Single().Content.Held).IsFalse();
    }
    // end-snippet

    static async Task<List<ScryDisclosureEntry>> Received(BrindleApp app, string? caller)
    {
        var record = app.Services.GetRequiredService<IScryDisclosureReader>();
        var entries = new List<ScryDisclosureEntry>();
        await foreach (var entry in record.ReceivedBy(caller, start, end))
        {
            entries.Add(entry);
        }

        return entries;
    }
}
