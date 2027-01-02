/// <summary>
/// The disclosure audit beside conditional requests: a caller told that the copy it holds is still
/// current has been told something, and that is recorded before it is said.
/// </summary>
public partial class DisclosureTests
{
    // What the server needs to answer conditionally at all: a way to tell that nothing changed, and
    // whose cache a response belongs in.
    static void Conditional(ScryOptions options)
    {
        options.QueryFreshness = (_, _) => new("1");
        options.CacheScope = _ => _.Request.Headers["X-User"].ToString();
    }

    // The first answer is recorded as sent, and may be kept: it has to be asked about before it is
    // used again. The asking is answered 304 with nothing run, and recorded as a confirmation of the
    // same request, under whoever asked.
    [Test]
    public async Task BeingToldACopyIsStillCurrentIsRecorded()
    {
        await using var server = await Server.Start(database: null, extra: Conditional);

        using var first = await server.Get(holidays);
        var tag = first.Headers.ETag!.ToString();
        using var second = await server.Get(holidays, tag);

        var events = await server.Store
            .ReceivedBy("tester", DateTimeOffset.MinValue, DateTimeOffset.MaxValue)
            .ToListAsync();
        events.Reverse();

        // The confirmation says nothing was sent, so it is no answer to whether the caller was sent
        // a member: that is the first answer's to give, and it gives it once.
        var sent = await server.Store.MemberReceivedBy("tester", "Holiday", "Name").ToListAsync();
        using (Assert.Multiple())
        {
            await Assert.That(sent).Count().IsEqualTo(1);
            await Assert.That(sent[0].Event.Delivery).IsEqualTo(ScryDisclosureDelivery.Sent);
            await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(first.Headers.CacheControl!.ToString()).IsEqualTo("no-cache, private");
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(events).Count().IsEqualTo(2);
            await Assert.That(events[0].Event.Delivery).IsEqualTo(ScryDisclosureDelivery.Sent);
            await Assert.That(events[1].Event.Delivery).IsEqualTo(ScryDisclosureDelivery.Confirmed);
            await Assert.That(events[1].Event.Kind).IsEqualTo(events[0].Event.Kind);
            await Assert.That(events[1].Event.Source).IsEqualTo("Holiday");
            await Assert.That(events[1].Event.Request).IsEqualTo(events[0].Event.Request);
            await Assert.That(events[1].Close!.Units).IsEqualTo(0);
        }
    }

    // A confirmation the store will not take is not given: the caller is not told anything, as with
    // any other answer.
    [Test]
    public async Task ACopyIsNotConfirmedWhereThatCannotBeRecorded()
    {
        var failing = new Failing(after: 1);
        await using var server = await Server.Start(database: null, sink: failing.Over, extra: Conditional);

        using var first = await server.Get(holidays);
        using var second = await server.Get(holidays, first.Headers.ETag!.ToString());

        using (Assert.Multiple())
        {
            await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
            await Assert.That((await server.Store.Status()).Events).IsEqualTo(1);
        }
    }

    // A server that remembers nothing of a query has nothing to record a confirmation from, so it
    // answers in full: one answer more than it might have sent, and nothing unrecorded.
    [Test]
    public async Task AServerThatDoesNotRememberTheQueryAnswersItInFull()
    {
        await using var one = await Server.Start(database: null, extra: Conditional);
        await using var other = await Server.Start(database: null, extra: Conditional);

        using var first = await one.Get(holidays);
        using var elsewhere = await other.Get(holidays, first.Headers.ETag!.ToString());
        using var again = await other.Get(holidays, first.Headers.ETag!.ToString());

        using (Assert.Multiple())
        {
            await Assert.That(elsewhere.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That((await other.Store.Status()).Events).IsEqualTo(2);
        }
    }

    // What is remembered has a ceiling the host sets. At it everything is forgotten, so a query
    // asked about after that is answered in full once more, and remembered again.
    [Test]
    public async Task OnlySoManyQueriesAreRemembered()
    {
        await using var server = await Server.Start(
            database: null,
            extra: _ =>
            {
                Conditional(_);
                _.Disclosure!.RememberedQueries = 1;
            });

        using var first = await server.Get(holidays);
        var tag = first.Headers.ETag!.ToString();
        using var other = await server.Get(holidayNames);
        using var forgotten = await server.Get(holidays, tag);
        using var again = await server.Get(holidays, tag);

        using (Assert.Multiple())
        {
            await Assert.That(other.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(forgotten.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That((await server.Store.Status()).Events).IsEqualTo(4);
        }
    }

    // A server told to remember nothing never says a copy still stands: every asking is answered in
    // full, and recorded as sent.
    [Test]
    public async Task AServerToldToRememberNothingAnswersInFull()
    {
        await using var server = await Server.Start(
            database: null,
            extra: _ =>
            {
                Conditional(_);
                _.Disclosure!.RememberedQueries = 0;
            });

        using var first = await server.Get(holidays);
        using var second = await server.Get(holidays, first.Headers.ETag!.ToString());

        using (Assert.Multiple())
        {
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That((await server.Store.Status()).Events).IsEqualTo(2);
        }
    }

    // A source left out of the record is confirmed as it was sent: with nothing recorded, and with
    // nobody needing a name.
    [Test]
    public async Task ASourceLeftOutIsConfirmedUnrecorded()
    {
        await using var server = await Server.Start(
            database: null,
            extra: _ =>
            {
                Conditional(_);
                _.Disclosure!.Exclude<Sample.Model.Holiday>();
            });

        using var first = await server.Get(holidays, user: null);
        using var second = await server.Get(holidays, first.Headers.ETag!.ToString(), user: null);

        using (Assert.Multiple())
        {
            await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That((await server.Store.Status()).Events).IsEqualTo(0);
        }
    }

    // A list walked again from its top asks for the same URLs as the first time, its first page having
    // come back with the same cursor, so a later page is told that the copy held is still current as
    // the first one is. So is a page gone back to, whose cursor is a page's own in the same way.
    [Test]
    public async Task ALaterPageReachedAgainIsConfirmed()
    {
        await using var server = await Server.Start(shared, extra: Conditional);

        using var first = await server.Get(DepartmentPage(cursor: null));
        var cursor = await Cursor(first);
        using var second = await server.Get(DepartmentPage(cursor));
        using var back = await server.Get(DepartmentPage(await Cursor(second, "previous")));

        using var firstAgain = await server.Get(DepartmentPage(cursor: null), first.Headers.ETag!.ToString());
        using var unheld = await server.Get(DepartmentPage(cursor: null));
        using var secondAgain = await server.Get(DepartmentPage(await Cursor(unheld)), second.Headers.ETag!.ToString());
        using var secondUnheld = await server.Get(DepartmentPage(cursor));
        using var backAgain = await server.Get(DepartmentPage(await Cursor(secondUnheld, "previous")), back.Headers.ETag!.ToString());

        using (Assert.Multiple())
        {
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(back.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(firstAgain.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(secondAgain.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(backAgain.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
        }
    }

    // A batch was recorded as one answer for each of its queries, so being told that it still stands is
    // recorded as one confirmation for each, tied together as the answers were.
    [Test]
    public async Task BeingToldABatchIsStillCurrentIsRecordedForEachQueryOfIt()
    {
        await using var server = await Server.Start(database: null, extra: Conditional);

        using var first = await server.GetBatch([holidays, holidayNames]);
        using var second = await server.GetBatch([holidays, holidayNames], first.Headers.ETag!.ToString());

        var events = await server.Store
            .ReceivedBy("tester", DateTimeOffset.MinValue, DateTimeOffset.MaxValue)
            .Select(_ => _.Event)
            .ToListAsync();
        var sent = InOrder(ScryDisclosureDelivery.Sent);
        var confirmed = InOrder(ScryDisclosureDelivery.Confirmed);
        using (Assert.Multiple())
        {
            await Assert.That(first.Headers.CacheControl!.ToString()).IsEqualTo("no-cache, private");
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(events).Count().IsEqualTo(4);
            await Assert.That(confirmed.Select(_ => _.Request)).IsEquivalentTo(sent.Select(_ => _.Request), CollectionOrdering.Matching);
            await Assert.That(Batches(sent)).Count().IsEqualTo(1);
            await Assert.That(Batches(confirmed)).Count().IsEqualTo(1);
            await Assert.That(Batches(confirmed)[0]).IsNotEqualTo(Batches(sent)[0]);
        }

        List<ScryDisclosureEvent> InOrder(ScryDisclosureDelivery delivery) =>
            [.. events.Where(_ => _.Delivery == delivery).OrderBy(_ => _.Correlation)];

        static List<string> Batches(List<ScryDisclosureEvent> entries) =>
            [.. entries.Select(_ => _.Correlation!.Split('/')[0]).Distinct()];
    }

    // The caller is told of every query of a batch by one status, so a record that takes the first
    // confirmation and not the second has nobody told, and the first is withdrawn.
    [Test]
    public async Task ABatchIsNotConfirmedWhereOnlySomeOfThatCanBeRecorded()
    {
        // Two answers and one confirmation.
        var failing = new Failing(after: 3, count: 1);
        await using var server = await Server.Start(database: null, sink: failing.Over, extra: Conditional);

        using var first = await server.GetBatch([holidays, holidayNames]);
        using var second = await server.GetBatch([holidays, holidayNames], first.Headers.ETag!.ToString());

        var received = await server.Store
            .ReceivedBy("tester", DateTimeOffset.MinValue, DateTimeOffset.MaxValue)
            .ToListAsync();
        using (Assert.Multiple())
        {
            await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
            await Assert.That(received.Select(_ => _.Event.Delivery)).IsEquivalentTo([ScryDisclosureDelivery.Sent, ScryDisclosureDelivery.Sent]);
            await Assert.That((await server.Store.Status()).Events).IsEqualTo(3);
        }
    }

    // A node that never answered the batch has nothing to confirm it from, however well it remembers the
    // queries in it: those were asked by URLs of their own.
    [Test]
    public async Task AServerThatDoesNotRememberTheBatchAnswersItInFull()
    {
        await using var one = await Server.Start(database: null, extra: Conditional);
        await using var other = await Server.Start(database: null, extra: Conditional);

        using var first = await one.GetBatch([holidays, holidayNames]);
        var tag = first.Headers.ETag!.ToString();
        using var alone = await other.Get(holidays);
        using var elsewhere = await other.GetBatch([holidays, holidayNames], tag);
        using var again = await other.GetBatch([holidays, holidayNames], tag);

        using (Assert.Multiple())
        {
            await Assert.That(elsewhere.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
        }
    }

    // The ceiling is counted in queries, so a batch is not a way to have many kept for the price of one:
    // one that is past it alone is never remembered, and never confirmed.
    [Test]
    public async Task ABatchCountsForEachQueryInIt()
    {
        await using var server = await Server.Start(
            database: null,
            extra: _ =>
            {
                Conditional(_);
                _.Disclosure!.RememberedQueries = 2;
            });

        using var two = await server.GetBatch([holidays, holidayNames]);
        using var twoAgain = await server.GetBatch([holidays, holidayNames], two.Headers.ETag!.ToString());
        using var three = await server.GetBatch([holidays, holidayNames, holidays]);
        using var threeAgain = await server.GetBatch([holidays, holidayNames, holidays], three.Headers.ETag!.ToString());
        using var twoStill = await server.GetBatch([holidays, holidayNames], two.Headers.ETag!.ToString());
        using var single = await server.Get(holidays);
        using var twoForgotten = await server.GetBatch([holidays, holidayNames], two.Headers.ETag!.ToString());

        using (Assert.Multiple())
        {
            await Assert.That(twoAgain.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(threeAgain.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(twoStill.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(single.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(twoForgotten.StatusCode).IsEqualTo(HttpStatusCode.OK);
        }
    }

    // A source left out of the record leaves the batch's other queries in it: what is confirmed is what
    // was recorded as sent, entry for entry.
    [Test]
    public async Task AQueryLeftOutOfABatchIsConfirmedUnrecorded()
    {
        await using var server = await Server.Start(
            shared,
            extra: _ =>
            {
                Conditional(_);
                _.Disclosure!.Exclude<Sample.Model.Holiday>();
            });

        using var first = await server.GetBatch([holidays, names]);
        using var second = await server.GetBatch([holidays, names], first.Headers.ETag!.ToString());

        var events = await server.Store
            .ReceivedBy("tester", DateTimeOffset.MinValue, DateTimeOffset.MaxValue)
            .Select(_ => _.Event)
            .ToListAsync();
        using (Assert.Multiple())
        {
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(events.Select(_ => _.Source)).IsEquivalentTo(["Employee", "Employee"]);
            await Assert.That(events.Select(_ => _.Correlation!.Split('/')[1])).IsEquivalentTo(["1", "1"]);
        }
    }

    static string DepartmentPage(string? cursor) =>
        ScryJson.Serialize(
            QueryRequest.Create(
                "Department",
                [
                    new OrderByOp(new MemberNode(["Name"]), Descending: false),
                    new SelectOp(new([new("Name", new NodeValue(new MemberNode(["Name"])))])),
                    new PageOp(Size: 1, cursor)
                ]));

    static async Task<string> Cursor(HttpResponseMessage response, string way = "cursor")
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("payload").GetProperty(way).GetString()!;
    }
}
