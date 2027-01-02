using System.Runtime.Loader;
using System.Text.Json.Nodes;

/// <summary>
/// A server with a list of trusted queries answers what its clients were built to ask and refuses the
/// rest before reading a name in it. The list stands ahead of the validator and in place of nothing: what
/// was refused or hidden without it still is.
/// </summary>
public class TrustedQueryTests
{
    static ScryClient client = new((_, _) => throw new("Nothing is sent."));

    static IQueryable<Order> Orders => client.Source<Order>("Order");

    // One key, so that two processors seal one cursor and sign one tag.
    static byte[] key = [.. Enumerable.Range(1, 32).Select(_ => (byte) _)];

    // Every request the client can write, answered as it was before and with the same bytes, by a server
    // whose list was made from those requests.
    [Test]
    public async Task AListedQueryIsAnsweredAsItWasWithoutAList()
    {
        var corpus = await Corpus();
        using var directory = new TemporaryFolder();
        Save(directory.File, corpus);
        var without = Processor();
        var with = Processor(_ => _.Load(directory.File));
        await using var context = TestContext.CreateSeeded();

        foreach (var request in corpus)
        {
            await Assert.That(Answer(with, request, context)).IsEqualTo(Answer(without, request, context)).Because(ScryJson.Serialize(request));
        }

        await Assert.That(corpus.Count).IsGreaterThan(150);
    }

    // The same requests, each of a server whose list has every other query and not that one.
    [Test]
    public async Task ARequestWhoseShapeWasTakenOutIsRefused()
    {
        var corpus = await Corpus();
        using var directory = new TemporaryFolder();
        foreach (var shape in corpus.GroupBy(_ => TrustedForm.Of(_).Shape.Text))
        {
            var taken = shape.ToHashSet();
            var others = corpus.Where(_ => !taken.Contains(_)).ToList();
            Save(directory.File, others);
            var trusted = Load(directory.File);

            using (Assert.Multiple())
            {
                foreach (var request in taken)
                {
                    await Assert.That(trusted.Missing(request)).StartsWith("Its shape is not on the list: {").Because(ScryJson.Serialize(request));
                }

                await Assert.That(others.Select(trusted.Missing)).All(_ => _ is null);
            }
        }
    }

    // And each of its filters likewise: its shape is there, with everything else it was ever sent with.
    [Test]
    public async Task ARequestWithAFilterThatWasTakenOutIsRefused()
    {
        var corpus = await Corpus();
        using var directory = new TemporaryFolder();
        var filters = 0;
        foreach (var request in corpus)
        {
            foreach (var filter in TrustedForm.Of(request).Conditions.Select(_ => _.Text).Distinct())
            {
                filters++;
                Save(
                    directory.File,
                    corpus.Select(
                        _ => Recorded(
                            _,
                            ([Json] condition) => TrustedForm.Of(UsageForm.Restore(_, condition)).Conditions.All(found => found.Text != filter))));
                var trusted = Load(directory.File);

                using (Assert.Multiple())
                {
                    await Assert.That(trusted.Missing(request)).StartsWith("Its shape is on the list, and not with every filter it was sent with: {").Because(ScryJson.Serialize(request));
                    await Assert.That(trusted.Missing(request with {Pipeline = [.. request.Pipeline.Where(_ => _ is not WhereOp)]}))
                        .IsNull()
                        .Or
                        .Contains("filter");
                }
            }
        }

        await Assert.That(filters).IsGreaterThan(40);
    }

    /// <summary>
    /// What two requests may differ in and still be one query, and what makes them two: each row of the
    /// table in <c>docs/trusted-queries.md</c>, from both sides.
    /// </summary>
    [Test]
    public async Task WhatMakesTwoRequestsOneQuery()
    {
        // A list does not say how many filters a query has, in what order, or how often.
        Same("filters in another order", [Large().Where(_ => _.Region == "North")], Orders.Where(_ => _.Region == "North").Where(_ => _.Amount > 100));
        Same("one of the filters", [Large().Where(_ => _.Region == "North")], Large());
        Same("none of the filters", [Large()], Orders);
        Same("a filter twice", [Large()], Large().Where(_ => _.Amount > 5));
        Same("filters from two requests", [Large(), Orders.Where(_ => _.Region == "North")], Large().Where(_ => _.Region == "West"));
        Same("one && and two Wheres", [Orders.Where(_ => _.Amount > 100 && _.Region == "North")], Large().Where(_ => _.Region == "North"));
        Different("a filter never sent", [Large()], Large().Where(_ => _.Region == "North"));
        Different("another operator", [Large()], Orders.Where(_ => _.Amount >= 100));
        Different("another member", [Large()], Orders.Where(_ => _.Discount > 100));
        Different("half of an ||", [Orders.Where(_ => _.Amount > 100 || _.Region == "North")], Large());

        // Where it stands among the operators is part of a filter, and among the orderings is not.
        Same("a filter after the ordering", [Large().OrderBy(_ => _.Id)], Orders.OrderBy(_ => _.Id).Where(_ => _.Amount > 100));
        Different("a filter after the Take", [Large().Take(5)], Orders.Take(5).Where(_ => _.Amount > 100));

        // A value is anything, null included. What was only ever null stays null.
        Same("another value", [Large()], Orders.Where(_ => _.Amount > 7));
        Same("a null for a value", [Coded("a")], Coded(null));
        Same("a null for a null", [Coded(null)], Coded(null));
        Same("a value, recorded both ways", [Coded(null), Coded("a")], Coded("b"));
        Different("a value for a null", [Coded(null)], Coded("a"));

        // A set is a set, however many are in it. One value is not a set.
        Same("a larger set", [In("a")], In("b", "c", "d"));
        Same("an empty set", [In("a")], In());
        Same("a full set, recorded empty", [In()], In("a", "b"));
        Different("an equals for a Contains", [In("a")], Coded("a"));

        // That there was a Take, and never of how many.
        Same("another Take", [Orders.Take(5)], Orders.Take(50));
        Same("another Skip", [Orders.Skip(5)], Orders.Skip(50));
        Different("no Take", [Orders.Take(5)], Orders);
        Different("a Take", [Orders], Orders.Take(5));

        // Each ordering is a query, and a filter known under one is known under the rest.
        Different("another ordering", [Orders.OrderBy(_ => _.Id)], Orders.OrderBy(_ => _.Amount));
        Different("the other way round", [Orders.OrderBy(_ => _.Id)], Orders.OrderByDescending(_ => _.Id));
        Same("a filter known under another ordering", [Large().OrderBy(_ => _.Id), Orders.OrderBy(_ => _.Amount)], Large().OrderBy(_ => _.Amount));

        // What is returned, under the names it is returned by.
        Same("a projection", [Orders.Select(_ => new {_.Id, _.Region})], Orders.Select(_ => new {_.Id, _.Region}));
        Different("one more member", [Orders.Select(_ => new {_.Id})], Orders.Select(_ => new {_.Id, _.Region}));
        Different("another name for it", [Orders.Select(_ => new {_.Id})], Orders.Select(_ => new {Key = _.Id}));
        Different("another source", [Orders], client.Source<Employee>("Employee"));

        // What a client cannot be told to write, so these are written by hand.
        QueryRequest Page(int? size, string? cursor) =>
            Orders.OrderBy(_ => _.Id).ToScryRequest(new PageOp(size, cursor));

        QueryRequest Typed(ClrTypeTag tag) =>
            QueryRequest.Create("Order", [new WhereOp(new BinaryNode(BinaryOp.Equal, new MemberNode(["Id"]), new ConstNode("5", tag)))]);

        QueryRequest Joined(string separator) =>
            QueryRequest.Create(
                "Order",
                [
                    new GroupByOp([new MemberNode(["Region"])]),
                    new SelectOp(new([new("Codes", new NodeValue(new AggregateNode(AggregateFn.Join, new MemberNode(["Code"]), separator)))]))
                ]);

        // A page is the same query whatever size it asks for, or leaves to the server, and wherever it
        // goes on from.
        Row("another page size", [Page(10, null)], Page(50, null), known: true);
        Row("no page size", [Page(10, null)], Page(null, null), known: true);
        Row("a page size, recorded without", [Page(null, null)], Page(10, null), known: true);
        Row("a later page", [Page(10, null)], Page(10, "sealed"), known: true);
        Row("a list for a page", [Page(10, null)], Orders.OrderBy(_ => _.Id).ToScryRequest(), known: false);
        Row("a page for a list", [Orders.OrderBy(_ => _.Id).ToScryRequest()], Page(10, null), known: false);
        Row("a count for a list", [Orders.ToScryRequest()], Orders.ToScryRequest(new CountOp()), known: false);
        Row("a value of another type", [Typed(ClrTypeTag.Int32)], Typed(ClrTypeTag.Int64), known: true);
        Row("another separator", [Joined(", ")], Joined("; "), known: true);
        Row("another model's stamp", [Orders.ToScryRequest()], Orders.ToScryRequest() with {Stamp = "another"}, known: true);

        await Assert.That(wrong).IsEmpty();
        return;

        IQueryable<Order> Large() =>
            Orders.Where(_ => _.Amount > 100);

        IQueryable<Order> Coded(string? code) =>
            Orders.Where(_ => _.Code == code);

        IQueryable<Order> In(params string[] codes) =>
            Orders.Where(_ => codes.Contains(_.Code));

        void Same(string difference, IQueryable[] listed, IQueryable asked) =>
            Row(difference, [.. listed.Select(Request)], Request(asked), known: true);

        void Different(string difference, IQueryable[] listed, IQueryable asked) =>
            Row(difference, [.. listed.Select(Request)], Request(asked), known: false);
    }

    List<string> wrong = [];

    void Row(string difference, QueryRequest[] listed, QueryRequest asked, bool known)
    {
        using var directory = new TemporaryFolder();
        Save(directory.File, listed);
        var missing = Load(directory.File).Missing(asked);
        if (missing is null != known)
        {
            wrong.Add($"{difference}: {missing ?? "known"}");
        }
    }

    // Asked for once, as a test that makes the list would, and then read to its end and back. Which way
    // a page goes is in its cursor, which no list holds.
    [Test]
    public async Task APageIsAnsweredWhicheverWayItGoes()
    {
        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.OrderBy(_ => _.Id).ToScryRequest(new PageOp())]);
        var processor = Processor(_ => _.Load(directory.File));
        await using var context = TestContext.CreateSeeded();
        var paged = new ScryClient((request, _) => Task.FromResult(processor.Execute(request, context)))
            .Source<Order>("Order")
            .OrderBy(_ => _.Id);

        List<ScryPage<Order>> pages = [await paged.ToPageAsync(1)];
        while (pages[^1].Cursor is { } cursor)
        {
            pages.Add(await paged.ToPageAsync(1, cursor));
        }

        await Assert.That(pages.Count).IsGreaterThan(2);
        var back = pages[^1];
        for (var i = pages.Count - 2; i >= 0; i--)
        {
            back = await paged.ToPageAsync(1, back.Previous);
            await Assert.That(back.Items.Single().Id).IsEqualTo(pages[i].Items.Single().Id);
        }

        await Assert.That(back.Previous).IsNull();
    }

    // A filter of a join's inner side and one of a set operand are theirs: known there and nowhere else,
    // and so is one inside another filter.
    [Test]
    public async Task AFilterIsKnownOnTheSideItWasSentOn()
    {
        static QueryRequest Joined(IQueryable<Order> outer, IQueryable<Order> inner) =>
            outer.Join(inner, _ => _.Region, _ => _.Region, (left, right) => new Pair(left.Region, right.Amount)).ToScryRequest();

        static QueryRequest Both(IQueryable<Order> first, IQueryable<Order> second) =>
            first.Select(_ => new {_.Id}).Concat(second.Select(_ => new {_.Id})).ToScryRequest();

        var large = Orders.Where(_ => _.Amount > 100);

        Row("an inner side's filter", [Joined(Orders, large)], Joined(Orders, large), known: true);
        Row("an inner side with none", [Joined(Orders, large)], Joined(Orders, Orders), known: true);
        Row("an inner side's filter, outside", [Joined(Orders, large)], Joined(large, Orders), known: false);
        Row("an outer filter, inside", [Joined(large, Orders)], Joined(Orders, large), known: false);
        Row("an operand's filter", [Both(Orders, large)], Both(Orders, large), known: true);
        Row("an operand's filter, outside", [Both(Orders, large)], Both(large, Orders), known: false);

        await Assert.That(wrong).IsEmpty();
    }

    // A filter given back must not be one put together from parts of two: each way a text was recorded
    // with nulls in it is kept apart.
    [Test]
    public async Task TheNullsOfTwoRecordingsAreNotMixed()
    {
        static QueryRequest Between(string? code, string? region) =>
            Orders.Where(_ => _.Code == code || _.Region == region).ToScryRequest();

        Row("the first as it was", [Between(null, "a"), Between("a", null)], Between(null, "b"), known: true);
        Row("the second as it was", [Between(null, "a"), Between("a", null)], Between("b", null), known: true);
        Row("fewer values than either", [Between(null, "a"), Between("a", null)], Between(null, null), known: true);
        Row("more values than either", [Between(null, "a"), Between("a", null)], Between("a", "b"), known: false);

        await Assert.That(wrong).IsEmpty();
    }

    // A client still in use asks what it was built to ask, whatever the newest one asks, and a client
    // with a file of its own has that beside the rest.
    [Test]
    public async Task EveryReleaseOfEveryListIsAnswered()
    {
        using var directory = new TemporaryFolder();
        var second = Path.Combine(directory.Path, "portal.json");
        var old = Orders.Where(_ => _.Amount > 1).ToScryRequest();
        var current = Orders.Where(_ => _.Region == "North").ToScryRequest();
        var portal = Orders.Take(5).ToScryRequest();
        TrustedFile.Save(directory.File, [new("2026.4", [Recorded(old)]), new("2027.1", [Recorded(current)])]);
        TrustedFile.Save(second, [new(null, [Recorded(portal)])]);

        var all = Load(directory.File, second);
        var one = Load(directory.File);
        TrustedFile.Save(directory.File, [new("2027.1", [Recorded(current)])]);
        var dropped = Load(directory.File);

        using (Assert.Multiple())
        {
            await Assert.That(new[] {old, current, portal}.Select(all.Missing)).All(_ => _ is null);
            await Assert.That(one.Missing(portal)).IsNotNull();
            await Assert.That(dropped.Missing(current)).IsNull();
            await Assert.That(dropped.Missing(old)).IsNotNull();
        }
    }

    // The caller is told the same thing whatever was unknown, by every host. The audit entry says what.
    [Test]
    public async Task TheRefusalSaysNothingAndTheAuditEntrySaysWhat()
    {
        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.Where(_ => _.Amount > 1).ToScryRequest()]);
        var auditor = new RecordingAuditor();
        await using var services = Auditing(auditor);
        var processor = Processor(_ => _.Load(directory.File));
        await using var context = TestContext.CreateSeeded();

        QueryRequest[] unlisted =
        [
            // Its shape, one of its filters, a source and a member there are not, and one that is ignored.
            Orders.Take(5).ToScryRequest(),
            Orders.Where(_ => _.Amount > 1).Where(_ => _.Region == "North").ToScryRequest(),
            QueryRequest.Create("Secret", []),
            QueryRequest.Create("Order", [new WhereOp(new UnaryNode(UnaryOp.Not, new MemberNode(["Missing"])))]),
            QueryRequest.Create("Employee", [new WhereOp(new BinaryNode(BinaryOp.GreaterThan, new MemberNode(["Salary"]), new ConstNode("100", ClrTypeTag.Decimal)))])
        ];

        List<string> told = [];
        foreach (var request in unlisted)
        {
            var exception = Assert.ThrowsExactly<ScryValidationException>(() => processor.Execute(request, context, services));
            told.Add(exception.Message);
            await Assert.That(ErrorCodes.Classify(exception)).IsEqualTo(ScryErrorCode.UnlistedQuery);
        }

        using (Assert.Multiple())
        {
            await Assert.That(told.Distinct()).IsEquivalentTo(["This server answers only the queries its clients were built with, and this is not one of them."]);
            await Assert.That(auditor.Entries.Select(_ => _.Unlisted)).All(_ => _ == ScryUnlistedOutcome.Refused);
            await Assert.That(auditor.Entries.Select(_ => _.Outcome)).All(_ => _ == ScryQueryOutcome.Rejected);
        }

        await Verify(auditor.Entries.Select(_ => _.UnlistedReason))
            .Snapshot(
                """
                [
                  Its shape is not on the list: {"version":1,"root":"Order","pipeline":[{"$type":"take","count":0}]},
                  Its shape is on the list, and not with every filter it was sent with: {"at":[0],"where":{"$type":"binary","op":"Equal","left":{"$type":"member","path":"Region"},"right":{"$type":"const","tag":"String"}}},
                  Its shape is not on the list: {"version":1,"root":"Secret","pipeline":[]},
                  Its shape is on the list, and not with every filter it was sent with: {"at":[0],"where":{"$type":"unary","op":"Not","operand":{"$type":"member","path":"Missing"}}},
                  Its shape is not on the list: {"version":1,"root":"Employee","pipeline":[]}
                ]
                """);
    }

    // A client of another build is told to reload, which is what would help it, and the audit entry still
    // says that the list had refused it.
    [Test]
    public async Task ADriftedClientIsToldToReload()
    {
        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.ToScryRequest()]);
        var auditor = new RecordingAuditor();
        await using var services = Auditing(auditor);
        var processor = Processor(_ => _.Load(directory.File));
        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<ScryValidationException>(
            () => processor.Execute(Orders.Take(5).ToScryRequest() with {Stamp = "another"}, context, services));

        var entry = auditor.Entries.Single();
        using (Assert.Multiple())
        {
            await Assert.That(ErrorCodes.Classify(exception)).IsEqualTo(ScryErrorCode.StaleClient);
            await Assert.That(exception.Message).StartsWith(TrustedQueries.Refusal);
            await Assert.That(entry.StaleClient).IsTrue();
            await Assert.That(entry.Unlisted).IsEqualTo(ScryUnlistedOutcome.Refused);
        }

        // Listed, it is answered: the stamp asks for nothing of the list.
        await Assert.That(() => processor.Execute(Orders.ToScryRequest() with {Stamp = "another"}, context, services)).ThrowsNothing();
    }

    // On a list and refused all the same: the validator, a row policy and a mask each do what they did.
    [Test]
    public async Task WhatRefusedOrHidStillDoes()
    {
        var salary = QueryRequest.Create(
            "Employee",
            [new WhereOp(new BinaryNode(BinaryOp.GreaterThan, new MemberNode(["Salary"]), new ConstNode("100", ClrTypeTag.Decimal)))]);
        var tickets = QueryRequest.Create("Ticket", [new SelectOp(new([new("IsOpen", new NodeValue(new MemberNode(["IsOpen"])))]))]);
        var pay = QueryRequest.Create("Engagement", [new SelectOp(new([new("Rate", new NodeValue(new MemberNode(["Rate"])))]))]);
        using var directory = new TemporaryFolder();
        Save(directory.File, [salary, tickets, pay]);
        var without = Processor();
        var with = Processor(_ => _.Load(directory.File));
        await using var context = TestContext.CreateSeeded();

        var refused = Assert.ThrowsExactly<ScryValidationException>(() => with.Execute(salary, context));
        using (Assert.Multiple())
        {
            await Assert.That(ErrorCodes.Classify(refused)).IsEqualTo(ScryErrorCode.Validation);
            await Assert.That(Answer(with, salary, context)).IsEqualTo(Answer(without, salary, context));

            await Assert.That(Answer(with, tickets, context)).Contains("""{"isOpen":true}""").And.DoesNotContain("false}");
            await Assert.That(Answer(with, pay, context)).Contains("""{"rate":null},{"rate":null},{"rate":null}]""");
        }
    }

    // A sensitive constant in a URL is asked for again in a body, which tells a caller that the member is
    // marked. One whose query is on no list is told only that.
    [Test]
    public async Task AnUnlistedQueryLearnsNothingOfWhatIsSensitive()
    {
        var reviewed = QueryRequest.Create(
            "Invoice",
            [new WhereOp(new BinaryNode(BinaryOp.Equal, new MemberNode(["Reviewer"]), new ConstNode("Ann", ClrTypeTag.String)))]);
        var returned = QueryRequest.Create("Invoice", [new SelectOp(new([new("Reviewer", new NodeValue(new MemberNode(["Reviewer"])))]))]);
        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.ToScryRequest()]);
        var unlisted = Processor(_ => _.Load(directory.File));
        Save(directory.File, [reviewed, returned]);
        var listed = Processor(_ => _.Load(directory.File));
        await using var context = TestContext.CreateSeeded();

        ScryValidationException Refused(ScryProcessor processor, QueryRequest request, out string caching)
        {
            IHeaderDictionary headers = new HeaderDictionary();
            var exception = Assert.ThrowsExactly<ScryValidationException>(
                () => processor.Execute(request, context, EmptyServiceProvider.Instance, new HeaderDictionary(), headers, binary: null, fromUrl: true));
            caching = headers.CacheControl.ToString();
            return exception;
        }

        var first = Refused(unlisted, reviewed, out var firstCaching);
        var second = Refused(unlisted, returned, out var secondCaching);
        var known = Refused(listed, reviewed, out _);
        using (Assert.Multiple())
        {
            await Assert.That(first.RequiresBody).IsFalse();
            await Assert.That(first.Message).IsEqualTo(TrustedQueries.Refusal);
            await Assert.That(second.Message).IsEqualTo(TrustedQueries.Refusal);
            await Assert.That(firstCaching).IsEmpty();
            await Assert.That(secondCaching).IsEmpty();
            await Assert.That(known.RequiresBody).IsTrue();
            await Assert.That(ErrorCodes.Classify(known)).IsEqualTo(ScryErrorCode.Validation);
        }
    }

    // Each entry by itself: one that is on no list costs the others nothing.
    [Test]
    public async Task OneEntryOfABatchIsRefusedAlone()
    {
        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.ToScryRequest(new CountOp())]);
        var auditor = new RecordingAuditor();
        await using var services = Auditing(auditor);
        var processor = Processor(_ => _.Load(directory.File));
        await using var context = TestContext.CreateSeeded();

        var results = processor.ExecuteBatch(
                QueryBatchRequest.Create(
                [
                    Orders.ToScryRequest(new CountOp()),
                    Orders.Take(5).ToScryRequest(),
                    Orders.ToScryRequest(new CountOp())
                ]),
                context,
                services)
            .Results;

        using (Assert.Multiple())
        {
            await Assert.That(results.Select(_ => _.Response is not null)).IsEquivalentTo([true, false, true], CollectionOrdering.Matching);
            await Assert.That(results[1].Code).IsEqualTo(ScryErrorCode.UnlistedQuery);
            await Assert.That(results[1].Error).IsEqualTo(TrustedQueries.Refusal);
            await Assert.That(results[1].Status).IsEqualTo(HttpStatusCode.BadRequest);
            await Assert.That(auditor.Entries.Select(_ => _.Unlisted))
                .IsEquivalentTo(new ScryUnlistedOutcome?[] {null, ScryUnlistedOutcome.Refused, null}, CollectionOrdering.Matching);
        }
    }

    // Answered, and said. What the validator refuses it refuses, with its own message.
    [Test]
    public async Task ReportingAnswersAndSaysSo()
    {
        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.ToScryRequest()]);
        var auditor = new RecordingAuditor();
        await using var services = Auditing(auditor);
        var without = Processor();
        var reporting = Processor(
            _ =>
            {
                _.Load(directory.File);
                _.ReportOnly = true;
            });
        await using var context = TestContext.CreateSeeded();

        QueryRequest[] requests =
        [
            Orders.ToScryRequest(),
            Orders.OrderBy(_ => _.Id).ToScryRequest(),
            QueryRequest.Create("Secret", [])
        ];
        foreach (var request in requests)
        {
            await Assert.That(Answer(reporting, request, context, services)).IsEqualTo(Answer(without, request, context));
        }

        using (Assert.Multiple())
        {
            await Assert.That(auditor.Entries.Select(_ => _.Unlisted))
                .IsEquivalentTo(new ScryUnlistedOutcome?[] {null, ScryUnlistedOutcome.Reported, ScryUnlistedOutcome.Reported}, CollectionOrdering.Matching);
            await Assert.That(auditor.Entries.Select(_ => _.UnlistedReason))
                .IsEquivalentTo(
                    new[]
                    {
                        null,
                        """Its shape is not on the list: {"version":1,"root":"Order","pipeline":[{"$type":"orderBy","key":{"$type":"member","path":"Id"},"descending":false}]}""",
                        """Its shape is not on the list: {"version":1,"root":"Secret","pipeline":[]}"""
                    },
                    CollectionOrdering.Matching);
            await Assert.That(auditor.Entries.Select(_ => _.Outcome))
                .IsEquivalentTo([ScryQueryOutcome.Success, ScryQueryOutcome.Success, ScryQueryOutcome.Rejected], CollectionOrdering.Matching);
        }
    }

    // The metric and the trace say that a query was on no list, and of one that was on it say nothing
    // they did not say before.
    [Test]
    [NotInParallel]
    public async Task TheMetricAndTheTraceSayIt()
    {
        List<Dictionary<string, object?>> measured = [];
        using var meters = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == "scry.server.query.duration")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        meters.SetMeasurementEventCallback<double>((_, _, tags, _) => measured.Add(tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value)));
        meters.Start();
        List<Activity> traced = [];
        using var activities = new ActivityListener
        {
            ShouldListenTo = _ => _.Name == ScryInstrumentation.ActivitySourceName,
            Sample = (ref _) => ActivitySamplingResult.AllData,
            ActivityStopped = traced.Add
        };
        ActivitySource.AddActivityListener(activities);

        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.ToScryRequest()]);
        var enforcing = Processor(_ => _.Load(directory.File));
        var reporting = Processor(
            _ =>
            {
                _.Load(directory.File);
                _.ReportOnly = true;
            });
        await using var context = TestContext.CreateSeeded();

        enforcing.Execute(Orders.ToScryRequest(), context);
        Answer(enforcing, Orders.OrderBy(_ => _.Id).ToScryRequest(), context);
        reporting.Execute(Orders.OrderBy(_ => _.Id).ToScryRequest(), context);

        using (Assert.Multiple())
        {
            await Assert.That(measured.Select(_ => _.GetValueOrDefault("scry.unlisted")))
                .IsEquivalentTo(new object?[] {null, "refused", "reported"}, CollectionOrdering.Matching);
            await Assert.That(measured[0].ContainsKey("scry.unlisted")).IsFalse();
            await Assert.That(traced.Select(_ => _.GetTagItem("scry.unlisted")))
                .IsEquivalentTo(new object?[] {null, "refused", "reported"}, CollectionOrdering.Matching);
        }
    }

    // A release the list refuses is still out there, which is what its count is watched for. What was
    // refused is no use of anything, and a record that kept it would hold what nobody was answered.
    [Test]
    [NotInParallel]
    public async Task ARefusalIsCountedUnderItsReleaseAndNotKept()
    {
        List<string> counted = [];
        using var meters = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == "scry.server.usage.requests")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        meters.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var named = tags.ToArray().ToDictionary();
            counted.Add($"{named["scry.client"]} {named["scry.outcome"]}");
        });
        meters.Start();

        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.ToScryRequest()]);
        await using var context = TestContext.CreateSeeded();

        async Task<IEnumerable<string>> Asked(bool reportOnly)
        {
            counted.Clear();
            var store = new ScryMemoryUsageStore();
            store.AddClient(SharedProcessor.Instance.Describe() with {SchemaStamp = "before"}, "2026.4");
            var services = new ServiceCollection();
            services.AddScry<TestContext>(
                options =>
                {
                    options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                    options.UseClientUsage(store, _ => _.Release = "2027.1");
                    options.UseTrustedQueries(
                        _ =>
                        {
                            _.Load(directory.File);
                            _.ReportOnly = reportOnly;
                        });
                });
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<ScryProcessor>();
            var listed = Orders.ToScryRequest() with {Stamp = processor.SchemaStamp};
            var unlisted = Orders.OrderBy(_ => _.Id).ToScryRequest() with {Stamp = processor.SchemaStamp};

            Answer(processor, listed, context, scope.ServiceProvider);
            Answer(processor, unlisted, context, scope.ServiceProvider);
            Answer(processor, unlisted with {Stamp = "before"}, context, scope.ServiceProvider);
            Answer(processor, unlisted with {Stamp = "made up"}, context, scope.ServiceProvider);
            processor.ExecuteBatch(QueryBatchRequest.Create([listed, unlisted]), context, scope.ServiceProvider);

            return
            [
                .. counted
                    .CountBy(_ => _)
                    .Select(_ => $"{_.Key}: {_.Value}")
                    .Order(StringComparer.Ordinal),
                .. store.Read().Clients
                    .SelectMany(_ => _.Shapes.Select(shape => $"{_.Name} kept {shape.Shape}, {shape.Seen.Count}"))
                    .Order(StringComparer.Ordinal)
            ];
        }

        await Assert.That(await Asked(reportOnly: false)).IsEquivalentTo(
            [
                "(unknown) rejected: 1",
                "2026.4 rejected: 1",
                "2027.1 rejected: 2",
                "2027.1 success: 2",
                """2027.1 kept {"version":1,"root":"Order","pipeline":[]}, 2"""
            ],
            CollectionOrdering.Matching);

        // Reported, it was answered, and so it is counted and kept as anything else that was.
        await Assert.That(await Asked(reportOnly: true)).IsEquivalentTo(
            [
                "(unknown) success: 1",
                "2026.4 success: 1",
                "2027.1 success: 4",
                """2026.4 kept {"version":1,"root":"Order","pipeline":[{"$type":"orderBy","key":{"$type":"member","path":"Id"},"descending":false}]}, 1""",
                """2027.1 kept {"version":1,"root":"Order","pipeline":[]}, 2""",
                """2027.1 kept {"version":1,"root":"Order","pipeline":[{"$type":"orderBy","key":{"$type":"member","path":"Id"},"descending":false}]}, 2"""
            ],
            CollectionOrdering.Matching);
    }

    // A tag confirms an answer without the query being read, so one given before the list changed is not
    // for a list that may no longer have it. Where nothing is refused, no tag changes.
    [Test]
    public async Task ATagFromBeforeTheListChangedIsNotConfirmed()
    {
        using var directory = new TemporaryFolder();
        var order = Orders.ToScryRequest();
        var off = Processor();
        Save(directory.File, [order]);
        var before = Processor(_ => _.Load(directory.File));
        var again = Processor(_ => _.Load(directory.File));
        var reporting = Processor(
            _ =>
            {
                _.Load(directory.File);
                _.ReportOnly = true;
            });
        Save(directory.File, [Orders.Take(5).ToScryRequest()]);
        var after = Processor(_ => _.Load(directory.File));

        static async Task<bool> Confirmed(ScryProcessor asked, ScryProcessor tagged)
        {
            var options = new ScryOptions(typeof(TestContext))
            {
                CursorKey = key,
                QueryFreshness = (_, _) => new("fresh")
            };
            var context = new DefaultHttpContext
            {
                Request =
                {
                    Method = "GET",
                    QueryString = new($"?{QueryUrl.Parameter}=abc")
                }
            };
            context.Request.Headers.IfNoneMatch = QueryEtag.Etag(key, tagged.SchemaStamp, "fresh", QueryEtag.Query(context.Request)!, scope: null, tagged.TrustedHash);
            return await QueryEtag.NotModified(context, asked, options);
        }

        using (Assert.Multiple())
        {
            await Assert.That(await Confirmed(after, before)).IsFalse();
            await Assert.That(await Confirmed(before, off)).IsFalse();
            await Assert.That(await Confirmed(off, before)).IsFalse();

            // The same list is the same tag on every node, and where nothing is refused the tag is the
            // one there always was.
            await Assert.That(await Confirmed(again, before)).IsTrue();
            await Assert.That(await Confirmed(reporting, off)).IsTrue();
            await Assert.That(off.TrustedHash).IsNull();
            await Assert.That(QueryEtag.Etag(key, "stamp", "fresh", "abc", "scope"))
                .IsEqualTo(QueryEtag.Etag(key, "stamp", "fresh", "abc", "scope", trusted: null));
        }
    }

    // With it off a server has nothing of it: no service, no tag, and nothing said of a query.
    [Test]
    public async Task AServerWithNoListHasNothingOfThis()
    {
        static List<string> Registered(Action<ScryOptions> configure)
        {
            var services = new ServiceCollection();
            services.AddScry<TestContext>(
                _ =>
                {
                    _.AddPocoSource<Holiday>(_ => Holiday.Seed());
                    configure(_);
                });
            return [.. services.Select(_ => _.ServiceType.Name).Order(StringComparer.Ordinal)];
        }

        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.ToScryRequest()]);
        var auditor = new RecordingAuditor();
        await using var services = Auditing(auditor);
        await using var context = TestContext.CreateSeeded();

        Processor().Execute(Orders.OrderBy(_ => _.Id).ToScryRequest(), context, services);

        var entry = auditor.Entries.Single();
        using (Assert.Multiple())
        {
            await Assert.That(entry.Unlisted).IsNull();
            await Assert.That(entry.UnlistedReason).IsNull();
            await Assert.That(Registered(_ => _.UseTrustedQueries(trusted => trusted.Load(directory.File))))
                .IsEquivalentTo(
                    Registered(_ =>
                    {
                    }),
                    CollectionOrdering.Matching);
        }
    }

    // A client built before this has the same reader and no such name, which is this one's assembly with
    // the name spelled another way. It reads the code as none, and acts on the status and the message.
    [Test]
    public async Task AnOlderClientReadsTheCodeAsUnknown()
    {
        var assembly = await File.ReadAllBytesAsync(typeof(ScryErrorCode).Assembly.Location);
        var name = Encoding.UTF8.GetBytes(nameof(ScryErrorCode.UnlistedQuery));
        var found = 0;
        for (var at = assembly.AsSpan().IndexOf(name); at >= 0; at = assembly.AsSpan().IndexOf(name))
        {
            assembly[at] = (byte) 'X';
            found++;
        }

        var loader = new AssemblyLoadContext("older", isCollectible: true);
        var older = loader.LoadFromStream(new MemoryStream(assembly)).GetType("Scry.ScryJson", throwOnError: true)!;
        object Read(QueryBatchResponse response) =>
            older.GetMethod(nameof(ScryJson.DeserializeBatchResponse), [typeof(string)])!.Invoke(null, [ScryJson.Serialize(response)])!;

        dynamic read = Read(
            new(
                WireFormat.Version,
                [
                    new()
                    {
                        Error = "no",
                        Code = ScryErrorCode.UnlistedQuery,
                        Status = HttpStatusCode.BadRequest
                    }
                ]));
        var entry = read.Results[0];

        using (Assert.Multiple())
        {
            await Assert.That(found).IsPositive();
            await Assert.That((string) entry.Code.ToString()).IsEqualTo(nameof(ScryErrorCode.Unknown));
            await Assert.That((string) entry.Error).IsEqualTo("no");
            await Assert.That((HttpStatusCode) entry.Status).IsEqualTo(HttpStatusCode.BadRequest);
        }

        loader.Unload();
    }

    // A caller writes what it likes, and it is read here before the validator has looked at it. Every
    // value of every request of the corpus is put to something it should not be, and what the reader lets
    // through is refused as any other is.
    [Test]
    public async Task ARequestTheValidatorWouldRefuseDoesNotFaultTheWalk()
    {
        using var directory = new TemporaryFolder();
        Save(directory.File, [QueryRequest.Create("Holiday", [new TakeOp(1)])]);
        var processor = Processor(_ => _.Load(directory.File));
        await using var context = TestContext.CreateSeeded();
        HashSet<string> others = [];
        var read = 0;

        foreach (var request in await Corpus())
        {
            var json = ScryJson.Serialize(request);
            foreach (var path in Places(JsonNode.Parse(json)!))
            {
                foreach (var (_, make) in replacements)
                {
                    QueryRequest hostile;
                    try
                    {
                        hostile = ScryJson.DeserializeRequest(Replaced(json, path, make));
                    }
                    catch (ScryWireException)
                    {
                        continue;
                    }

                    read++;
                    try
                    {
                        processor.Execute(hostile, context);
                        others.Add("answered");
                    }
                    catch (ScryValidationException exception)
                        when (exception.Unlisted || exception.Message.StartsWith("Unsupported wire version", StringComparison.Ordinal))
                    {
                    }
                    catch (Exception exception)
                    {
                        others.Add($"{exception.GetType().Name}: {exception.Message}");
                    }
                }
            }
        }

        using (Assert.Multiple())
        {
            await Assert.That(others).IsEmpty();
            await Assert.That(read).IsGreaterThan(2_500);
        }
    }

    static (string Name, Func<JsonNode?> Make)[] replacements =
    [
        ("null", () => null),
        ("empty text", () => JsonValue.Create("")),
        ("a number below nought", () => JsonValue.Create(-1)),
        ("nothing in a list", () => new JsonArray()),
        ("an object", () => new JsonObject()),
        ("an element", () => new JsonObject {["$type"] = "element"}),
        ("a null with a value", () => new JsonObject {["$type"] = "const", ["value"] = "1", ["tag"] = "Null"}),
        ("a set of sets", () => new JsonObject
        {
            ["$type"] = "call",
            ["function"] = "In",
            ["arguments"] = new JsonArray(new JsonObject {["$type"] = "call", ["function"] = "In", ["arguments"] = new JsonArray()})
        })
    ];

    // The path to each value under a node, itself left out.
    static IEnumerable<object[]> Places(JsonNode node)
    {
        IEnumerable<(object Step, JsonNode? Child)> children = node switch
        {
            JsonObject item => item.Select(_ => ((object) _.Key, _.Value)),
            JsonArray items => items.Select((child, index) => ((object) index, child)),
            _ => []
        };
        foreach (var (step, child) in children)
        {
            yield return [step];
            if (child is null)
            {
                continue;
            }

            foreach (var rest in Places(child))
            {
                yield return [step, .. rest];
            }
        }
    }

    [return: Json]
    static string Replaced(string json, object[] path, Func<JsonNode?> make)
    {
        var root = JsonNode.Parse(json)!;
        var parent = root;
        foreach (var step in path[..^1])
        {
            parent = step is string name ? parent[name]! : parent[(int) step]!;
        }

        if (path[^1] is string last)
        {
            parent[last] = make();
        }
        else
        {
            parent[(int) path[^1]] = make();
        }

        return root.ToJsonString();
    }

    // The largest the limits allow, each filled another way: many filters, one filter as deep as the
    // reader goes, and sets of values. What looking one up costs is bounded by what was sent, and what is
    // said of one is bounded whatever was sent.
    [Test]
    public async Task TheLargestRequestAllowedIsBounded()
    {
        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.Where(_ => _.Amount > 1).ToScryRequest()]);
        var trusted = Load(directory.File);
        var limits = new ScryOptions(typeof(TestContext));

        foreach (var (name, request) in Largest(limits))
        {
            // Through the reader and the count first, as the transport would.
            var json = ScryJson.Serialize(request);
            var sent = ScryJson.DeserializeRequest(json);
            await Assert.That(() => RequestBudget.Check(sent, limits)).ThrowsNothing().Because(name);
            trusted.Missing(sent);

            var before = GC.GetAllocatedBytesForCurrentThread();
            var missing = trusted.Missing(sent)!;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            using (Assert.Multiple())
            {
                await Assert.That(missing.Length).IsLessThanOrEqualTo(ScryValidationException.MaxMessageLength + 1).Because(name);
                await Assert.That(allocated).IsLessThan(40L * json.Length).Because(name);
            }
        }
    }

    // One past the limit is counted, and told so as it was before, without being looked up.
    [Test]
    public async Task ARequestPastTheLimitsIsCountedFirst()
    {
        using var directory = new TemporaryFolder();
        Save(directory.File, [Orders.ToScryRequest()]);
        var auditor = new RecordingAuditor();
        await using var services = Auditing(auditor);
        var without = Processor();
        var with = Processor(_ => _.Load(directory.File));
        await using var context = TestContext.CreateSeeded();
        var limits = new ScryOptions(typeof(TestContext));
        QueryRequest[] requests =
        [
            QueryRequest.Create("Order", [.. Enumerable.Range(0, limits.MaxPipelineLength + 1).Select(_ => new DistinctOp())]),
            QueryRequest.Create("Order", [new WhereOp(Or(Enumerable.Range(0, limits.MaxExpressionNodes).Select(_ => (Node) Equal()).ToList()))])
        ];

        foreach (var request in requests)
        {
            await Assert.That(Answer(with, request, context, services)).IsEqualTo(Answer(without, request, context));
        }

        await Assert.That(auditor.Entries.Select(_ => _.Unlisted)).All(_ => _ is null);
    }

    internal static IEnumerable<(string Name, QueryRequest Request)> Largest(ScryOptions limits)
    {
        // Two operators hold what the rest would, and a filter is three nodes and the && before it.
        var filters = Enumerable.Range(0, limits.MaxExpressionNodes / 4 - 1)
            .Select(_ => (Node) Equal())
            .ToList();
        yield return ("filters", QueryRequest.Create("Order", [new WhereOp(Balanced(BinaryOp.AndAlso, filters))]));
        yield return ("one filter", QueryRequest.Create("Order", [new WhereOp(Or(filters))]));

        Node deep = Equal();
        for (var i = 0; i < 24; i++)
        {
            deep = new UnaryNode(UnaryOp.Not, deep);
        }

        yield return ("one deep filter", QueryRequest.Create("Order", [new WhereOp(deep)]));

        List<Node> values =
        [
            .. Enumerable.Range(0, limits.MaxInValues)
                .Select(_ => new ConstNode(_.ToString(CultureInfo.InvariantCulture), ClrTypeTag.String))
        ];
        yield return ("values", QueryRequest.Create(
            "Order",
            [new WhereOp(new CallNode(KnownFunction.In, new MemberNode(["Code"]), values))]));
    }

    static BinaryNode Equal() =>
        new(BinaryOp.Equal, new MemberNode(["Id"]), new ConstNode("1", ClrTypeTag.Int32));

    static Node Or(IReadOnlyList<Node> nodes) =>
        Balanced(BinaryOp.OrElse, nodes);

    // Halved each time, since the reader bounds how deep a request goes.
    static Node Balanced(BinaryOp op, IReadOnlyList<Node> nodes)
    {
        if (nodes.Count == 1)
        {
            return nodes[0];
        }

        var half = nodes.Count / 2;
        return new BinaryNode(
            op,
            Balanced(op, [.. nodes.Take(half)]),
            Balanced(op, [.. nodes.Skip(half)]));
    }

    static ScryProcessor Processor(Action<ScryTrustedQueryOptions>? trusted = null) =>
        ScryProcessor.Create<TestContext>(
            options =>
            {
                options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                options.CaseSensitiveCollation = "Latin1_General_CS_AS";
                options.CaseInsensitiveCollation = "Latin1_General_CI_AS";
                options.AllowIgnoringQueryFilters();
                options.CursorKey = key;
                if (trusted is not null)
                {
                    options.UseTrustedQueries(trusted);
                }
            });

    static async Task<List<QueryRequest>> Corpus() =>
        [.. (await WireShapeTests.Groups()).SelectMany(_ => _.Entries).Select(_ => _.Request)];

    static ServiceProvider Auditing(RecordingAuditor auditor) =>
        new ServiceCollection()
            .AddSingleton<IScryAuditor>(auditor)
            .BuildServiceProvider();

    // What a caller is answered, or what it is refused or failed with.
    static string Answer(ScryProcessor processor, QueryRequest request, TestContext context, IServiceProvider? services = null)
    {
        try
        {
            return $"answered: {ScryJson.Serialize(processor.Execute(request, context, services ?? EmptyServiceProvider.Instance))}";
        }
        catch (Exception exception)
        {
            return $"{exception.GetType().Name}: {exception.Message}";
        }
    }

    static QueryRequest Request(IQueryable query) =>
        query switch
        {
            IQueryable<Order> orders => orders.ToScryRequest(),
            IQueryable<Employee> employees => employees.ToScryRequest(),
            _ => Projected((dynamic) query)
        };

    static QueryRequest Projected<T>(IQueryable<T> query) =>
        query.ToScryRequest();

    static void Save(string path, IEnumerable<QueryRequest> requests) =>
        Save(path, requests.Select(_ => Recorded(_)));

    static void Save(string path, IEnumerable<ScryUsageShape> queries) =>
        TrustedFile.Save(path, [new("2027.1", [.. queries])]);

    // As client usage keeps it, with the filters wanted of it.
    static ScryUsageShape Recorded(QueryRequest request, Func<string, bool>? keep = null)
    {
        var form = UsageForm.Of(request);
        return new(ScryUsageKind.Query, form.Shape, default)
        {
            Conditions =
            [
                .. form.Conditions
                    .Where(_ => keep is null || keep(_))
                    .Select(([Json] _) => new ScryUsageCondition(_, default))
            ]
        };
    }

    static TrustedQueries Load(params string[] paths)
    {
        var options = new ScryTrustedQueryOptions();
        foreach (var path in paths)
        {
            options.Load(path);
        }

        return TrustedQueries.Load(options);
    }

    record Pair(string Region, decimal Amount);
}
