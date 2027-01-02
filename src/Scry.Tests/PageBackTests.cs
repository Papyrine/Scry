using Microsoft.EntityFrameworkCore;

/// <summary>
/// Going back a page: what each page says of its neighbours, what becomes of it when rows come and go
/// in between, and the cursors that are not taken. That the rows themselves are right, over every kind
/// of ordering, is <see cref="PageWalkTests"/>.
/// </summary>
public class PageBackTests
{
    static byte[] sharedKey = [.. Enumerable.Range(1, 32).Select(_ => (byte) _)];

    const string keys = "-Rank,Label";

    // Written as the wire has it: absent, and not null, where there is no page that way.
    [Test]
    public async Task APageSaysWhatLiesEitherSideOfIt()
    {
        await using var model = PagingModel.Unopened();
        await using var context = model.Open();

        var first = Members(model, context, size: 8, cursor: null);
        var middle = Members(model, context, size: 8, first["cursor"]);
        var last = Members(model, context, size: 8, middle["cursor"]);
        var middleAgain = Members(model, context, size: 8, last["previous"]);
        var firstAgain = Members(model, context, size: 8, middleAgain["previous"]);

        using (Assert.Multiple())
        {
            await Assert.That(first.Keys).IsEquivalentTo(["items", "hasMore", "cursor"], CollectionOrdering.Matching);
            await Assert.That(middle.Keys).IsEquivalentTo(["items", "hasMore", "cursor", "previous"], CollectionOrdering.Matching);
            await Assert.That(last.Keys).IsEquivalentTo(["items", "hasMore", "previous"], CollectionOrdering.Matching);
            await Assert.That(last["hasMore"]).IsEqualTo("false");

            // A page is the same page whichever way it was come to, but for the cursors, which are
            // made from its own rows: so those are the same as well.
            await Assert.That(middleAgain).IsEquivalentTo(middle);
            await Assert.That(firstAgain).IsEquivalentTo(first);
        }
    }

    // The endpoint writes an answer as bytes and a host's own call is given an object: one envelope.
    [Test]
    public async Task APageIsWrittenTheSameBothWays()
    {
        var processor = ScryProcessor.Create<TestContext>(_ =>
        {
            _.AddPocoSource<Holiday>(_ => Holiday.Seed());
            _.CursorKey = sharedKey;
        });
        var first = Disclosures.Direct(processor, Employees(cursor: null));
        var second = Employees(first.Payload.GetProperty("cursor").GetString());

        var direct = ScryJson.Serialize(Disclosures.Direct(processor, second));
        var buffered = Encoding.UTF8.GetString(await Disclosures.Buffered(processor, second));

        using (Assert.Multiple())
        {
            await Assert.That(buffered).IsEqualTo(direct);
            await Assert.That(buffered).Contains("\"previous\":\"");
        }
    }

    // A query that gets no cursor is paged by offset, where the page before is a smaller offset.
    [Test]
    public async Task AQueryWithNoCursorHasNoWayBackEither()
    {
        await using var context = TestContext.CreateSeeded();
        QueryOp[] skipped = [new OrderByOp(new MemberNode(["Name"]), Descending: false), new SkipOp(1), new PageOp(Size: 1)];
        QueryOp[] navigated = [new OrderByOp(new MemberNode(["Department", "Name"]), Descending: false), new PageOp(Size: 1)];

        foreach (var pipeline in new[] {skipped, navigated})
        {
            var page = SharedProcessor.Instance.Execute(QueryRequest.Create("Employee", pipeline), context).Payload;
            using (Assert.Multiple())
            {
                await Assert.That(page.GetProperty("hasMore").GetBoolean()).IsTrue();
                await Assert.That(page.TryGetProperty("cursor", out _)).IsFalse();
                await Assert.That(page.TryGetProperty("previous", out _)).IsFalse();
            }
        }
    }

    // A cursor is a place in the order and not a row, so it stands where its own row was, and the rows
    // either side are whatever is there now.
    [Test]
    public async Task RowsComeAndGoBetweenPages()
    {
        await using var model = await PagingModel.Start("PagesWhileRowsMove");
        await using var context = model.Open();

        var first = model.Page(context, "Entry", keys, 5, cursor: null);
        var second = model.Page(context, "Entry", keys, 5, first.Cursor);
        var third = model.Page(context, "Entry", keys, 5, second.Cursor);

        // One ahead of them all, one among the nulls at the end, and one level with a row of each page.
        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO PagingEntries (Id, Shelf, Title, Rank, Label)
            VALUES (101, 0, 'new', 99, NULL), (102, 0, 'new', NULL, 'new');
            INSERT INTO PagingEntries (Id, Shelf, Title, Rank, Label)
            SELECT Id + 200, 0, 'new', Rank, Label FROM PagingEntries WHERE Id < 25;
            """);
        var all = model.All(context, "Entry", keys);

        // The rows both cursors were made from, and one more off each of the first two pages.
        var (after, before) = (second.Items[^1], third.Items[0]);
        string[] gone = [after, before, second.Items[1], first.Items[2]];
        foreach (var row in gone)
        {
            await Delete(context, row);
        }

        var left = all.Except(gone).ToList();
        var onward = model.Page(context, "Entry", keys, 5, second.Cursor);
        var back = model.Page(context, "Entry", keys, 5, third.Previous);

        using (Assert.Multiple())
        {
            await Assert.That(onward.Items).IsEquivalentTo(
                all.SkipWhile(_ => _ != after).Where(left.Contains).Take(5),
                CollectionOrdering.Matching);
            await Assert.That(back.Items).IsEquivalentTo(
                all.TakeWhile(_ => _ != before).Where(left.Contains).TakeLast(5),
                CollectionOrdering.Matching);

            // And everything ahead of that page, still each of them once.
            await Assert.That(ToTheStart(model, context, back)).IsEquivalentTo(
                all.TakeWhile(_ => _ != before).Where(left.Contains),
                CollectionOrdering.Matching);
        }
    }

    // Fewer rows than a page holds are left ahead of the cursor: a short page, which is the first one.
    [Test]
    public async Task TheFirstPageGoneBackToCanBeShort()
    {
        await using var model = await PagingModel.Start("ShortPageBack");
        await using var context = model.Open();

        var first = model.Page(context, "Entry", keys, 4, cursor: null);
        var second = model.Page(context, "Entry", keys, 4, first.Cursor);
        await Delete(context, first.Items[1]);

        var back = model.Page(context, "Entry", keys, 4, second.Previous);

        using (Assert.Multiple())
        {
            await Assert.That(back.Items).IsEquivalentTo([first.Items[0], first.Items[2], first.Items[3]], CollectionOrdering.Matching);
            await Assert.That(back.HasMore).IsTrue();
            await Assert.That(back.Previous).IsNull();

            // It was come back to from the second page, and leads to it.
            await Assert.That(model.Page(context, "Entry", keys, 4, back.Cursor).Items).IsEquivalentTo(second.Items, CollectionOrdering.Matching);
        }
    }

    // Every row ahead of the cursor has gone. There is no row to make a cursor from, and what follows
    // is the first page, which is what asking with none gives.
    [Test]
    public async Task GoingBackToNothingLeavesTheFirstPageNext()
    {
        await using var model = await PagingModel.Start("EmptyPageBack");
        await using var context = model.Open();

        var first = model.Page(context, "Entry", keys, 3, cursor: null);
        var second = model.Page(context, "Entry", keys, 3, first.Cursor);
        foreach (var row in first.Items)
        {
            await Delete(context, row);
        }

        var back = model.Page(context, "Entry", keys, 3, second.Previous);

        using (Assert.Multiple())
        {
            await Assert.That(back.Items).IsEmpty();
            await Assert.That(back.HasMore).IsTrue();
            await Assert.That(back.Cursor).IsNull();
            await Assert.That(back.Previous).IsNull();
            await Assert.That(model.Page(context, "Entry", keys, 3, back.Cursor).Items).IsEquivalentTo(second.Items, CollectionOrdering.Matching);
        }
    }

    // Either of a page's cursors against another ordering, the reverse of its own among them: which way
    // a cursor goes is no more the caller's to change than where it stands.
    [Test]
    [Arguments("Rank,-Label")]
    [Arguments("Rank,Label")]
    [Arguments("-Rank,-Label")]
    [Arguments("-Rank")]
    [Arguments("-Rank,Label,Flag")]
    [Arguments("-Tally,Label")]
    public async Task ACursorForAnotherOrderingIsRefused(string other)
    {
        await using var model = PagingModel.Unopened();
        await using var context = model.Open();
        var second = Second(model, context);

        await Refused(model, context, other, second.Cursor);
        await Refused(model, context, other, second.Previous);
    }

    // Any part of it, the part that says which way it goes with the rest: it is sealed whole.
    [Test]
    public async Task AnAlteredCursorIsRefused()
    {
        await using var model = PagingModel.Unopened();
        await using var context = model.Open();
        var cursor = Second(model, context).Previous!;

        for (var i = 0; i < cursor.Length - 1; i++)
        {
            var flipped = cursor[i] == 'A' ? 'B' : 'A';
            await Refused(model, context, keys, $"{cursor[..i]}{flipped}{cursor[(i + 1)..]}");
        }
    }

    // A server released before there was a way back compares a cursor's stamp with its ordering's and
    // nothing else, and so has to find them different: one that took it would seek forward from it.
    [Test]
    public async Task AServerThatCannotGoBackRefusesACursorThatDoes()
    {
        await using var model = PagingModel.Unopened(_ => _.CursorKey = sharedKey);
        await using var context = model.Open();
        var second = model.Page(context, "Loose", "Title", 5, model.Page(context, "Loose", "Title", 5, cursor: null).Cursor);
        SeekKey[] ordering = [new(new MemberNode(["Title"]), Descending: false), new(new MemberNode(["Id"]), Descending: false)];
        var stamp = CursorCodec.OrderStamp("Loose", [], ordering, back: false);

        using (Assert.Multiple())
        {
            await Assert.That(CursorCodec.Decode(second.Cursor!, sharedKey).Order).IsEqualTo(stamp);
            await Assert.That(CursorCodec.Decode(second.Previous!, sharedKey).Order).IsNotEqualTo(stamp);
        }
    }

    // The same key over a database that sorts its nulls at the other end: the place the cursor stands
    // is the same, and the rows past it are not.
    [Test]
    public async Task ACursorFromWhereNullsSortElsewhereIsRefused()
    {
        await using var database = await PagingModel.Start("NullOrderChanged", _ => _.CursorKey = sharedKey);
        await using var changed = PagingModel.Unopened(_ =>
        {
            _.CursorKey = sharedKey;
            _.NullOrder = ScryNullOrder.Last;
        });
        await using var context = database.Open();

        var nullable = database.Page(context, "Entry", "Rank", 5, cursor: null).Cursor;
        var never = database.Page(context, "Entry", "Title", 5, cursor: null).Cursor;

        await Refused(changed, context, "Rank", nullable, root: "Entry");

        // An ordering with no nulls in it is the same order wherever they sort.
        await Assert.That(changed.Page(context, "Entry", "Title", 5, never).Items).Count().IsEqualTo(5);
    }

    // Two equal cursors over a sensitive member would say that its value has not changed, to whoever
    // reads the URLs. Every other cursor is the same each time, or no next page could be a cached one.
    [Test]
    [Arguments("Secret", false)]
    [Arguments("Rank,-Secret", false)]
    [Arguments("Rank,-Label", true)]
    [Arguments("Title", true)]
    public async Task ACursorIsTheSameEachTimeUnlessItsOrderingIsSensitive(string ordering, bool same)
    {
        await using var model = PagingModel.Unopened();
        await using var context = model.Open();
        var start = model.Page(context, "Loose", ordering, 5, cursor: null).Cursor;

        var once = model.Page(context, "Loose", ordering, 5, start);
        var again = model.Page(context, "Loose", ordering, 5, start);

        using (Assert.Multiple())
        {
            await Assert.That(once.Cursor == again.Cursor).IsEqualTo(same);
            await Assert.That(once.Previous == again.Previous).IsEqualTo(same);
            await Assert.That(model.Page(context, "Loose", ordering, 5, again.Previous).Items)
                .IsEquivalentTo(model.Page(context, "Loose", ordering, 5, once.Previous).Items, CollectionOrdering.Matching);
        }
    }

    // The rows are read outwards from the cursor and turned around before they are written, and the
    // record is of what was written.
    [Test]
    public async Task GoingBackRecordsTheRowsThatWereSent()
    {
        var (processor, store) = Disclosures.Audited();
        var first = await Ask(cursor: null);
        var second = await Ask(first.GetProperty("cursor").GetString());
        var back = await Ask(second.GetProperty("previous").GetString());

        var answers = new List<ScryDisclosedResponse>();
        foreach (var entry in await Disclosures.Events(store))
        {
            answers.Add((await store.Reconstruct(entry.Event.Id))!);
        }

        using (Assert.Multiple())
        {
            await Assert.That(Sent(back)).IsEquivalentTo(Sent(first), CollectionOrdering.Matching);
            await Assert.That(answers).Count().IsEqualTo(3);
            await Assert.That(Recorded(answers[2])).IsEquivalentTo(Sent(back), CollectionOrdering.Matching);

            // Each against the row it came from, as the first time.
            await Assert.That(Rows(answers[2])).IsEquivalentTo(Rows(answers[0]), CollectionOrdering.Matching);
        }

        async Task<JsonElement> Ask(string? cursor)
        {
            var answer = await Disclosures.Buffered(processor, Employees(cursor));
            return JsonDocument.Parse(Encoding.UTF8.GetString(answer)).RootElement.GetProperty("payload");
        }

        static IEnumerable<string> Sent(JsonElement payload) =>
            payload.GetProperty("items").EnumerateArray().Select(_ => _.GetRawText());

        static IEnumerable<string> Recorded(ScryDisclosedResponse answer) =>
            answer.Units.OrderBy(_ => _.Ordinal).Select(_ => Encoding.UTF8.GetString(_.Content.Bytes.Span));

        static IEnumerable<string> Rows(ScryDisclosedResponse answer) =>
            answer.Units.OrderBy(_ => _.Ordinal).SelectMany(_ => _.Entities).Select(Disclosures.Row);
    }

    // Neither limit is a matter of which way the page is read.
    [Test]
    public async Task ThePageSizeIsLimitedAndWatchedGoingBackToo()
    {
        var auditor = new RecordingAuditor();
        await using var services = new ServiceCollection()
            .AddSingleton<IScryAuditor>(auditor)
            .BuildServiceProvider();
        await using var model = PagingModel.Unopened(_ =>
        {
            _.MaxPageSize = 10;
            _.LimitWatchFraction = 0.5;
        });
        await using var context = model.Open();
        var previous = Second(model, context).Previous;

        model.Processor.Execute(Asking(size: 6), context, services);
        Assert.ThrowsExactly<ScryValidationException>(() => model.Processor.Execute(Asking(size: 11), context, services));

        var watched = auditor.Entries.Select(_ => _.ApproachedLimits?.Single()).ToList();
        using (Assert.Multiple())
        {
            await Assert.That(watched).Count().IsEqualTo(2);
            await Assert.That(watched[0]!.Limit).IsEqualTo("MaxPageSize");
            await Assert.That(watched[0]!.Used).IsEqualTo(6);
            await Assert.That(watched[0]!.Maximum).IsEqualTo(10);
            await Assert.That(watched[1]).IsNull();
            await Assert.That(auditor.Entries[1].Outcome).IsEqualTo(ScryQueryOutcome.Rejected);
        }

        QueryRequest Asking(int size) =>
            QueryRequest.Create("Loose", [.. PagingModel.Ordering(keys), new PageOp(size, previous)]);
    }

    static PagingModel.Paged Second(PagingModel model, DbContext context) =>
        model.Page(context, "Loose", keys, 5, model.Page(context, "Loose", keys, 5, cursor: null).Cursor);

    static async Task Refused(PagingModel model, DbContext context, string ordering, string? cursor, string root = "Loose")
    {
        var exception = Assert.ThrowsExactly<ScryValidationException>(() => model.Page(context, root, ordering, 5, cursor));
        await Assert.That(exception.InvalidCursor).IsTrue().Because(exception.Message);
    }

    static IEnumerable<string> ToTheStart(PagingModel model, DbContext context, PagingModel.Paged page)
    {
        var rows = new List<string>(page.Items);
        while (page.Previous is not null)
        {
            page = model.Page(context, "Entry", keys, 5, page.Previous);
            rows.InsertRange(0, page.Items);
        }

        return rows;
    }

    static Task Delete(DbContext context, [Json] string row)
    {
        using var identity = JsonDocument.Parse(row);
        return context.Database.ExecuteSqlAsync($"DELETE FROM PagingEntries WHERE Id = {identity.RootElement.GetProperty("id").GetInt32()}");
    }

    // A page's members in the order they are written, each as text.
    static Dictionary<string, string> Members(PagingModel model, DbContext context, int size, string? cursor)
    {
        var request = QueryRequest.Create("Loose", [.. PagingModel.Ordering(keys), new PageOp(size, cursor)]);
        return model.Processor.Execute(request, context)
            .Payload
            .EnumerateObject()
            .ToDictionary(_ => _.Name, _ => _.Value.ValueKind == JsonValueKind.String ? _.Value.GetString()! : _.Value.GetRawText());
    }

    static QueryRequest Employees(string? cursor) =>
        Disclosures.From<Employee>("Employee")
            .OrderByDescending(_ => _.Name)
            .Select(_ => new
            {
                _.Name,
                Department = _.Department!.Name
            })
            .ToScryRequest(new PageOp(Size: 1, cursor));
}
