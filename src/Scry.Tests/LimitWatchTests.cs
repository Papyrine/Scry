/// <summary>
/// What a limit that only rejects cannot say: how close the traffic it accepts runs to it. With
/// <see cref="ScryOptions.LimitWatchFraction" /> set, a query that came within the fraction is
/// reported to an auditor and still answered, which is what makes tightening a limit something other
/// than a guess.
/// </summary>
public class LimitWatchTests
{
    [Test]
    public async Task ReportsALimitAQueryApproached()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);

        await using var context = TestContext.CreateSeeded();
        Watching(0.5).Execute(Take(6), context, provider);

        await Verify(auditor.Entries.Single().ApproachedLimits)
            .Snapshot(
                """
                [
                  {
                    Limit: MaxPageSize,
                    Used: 6,
                    Maximum: 10
                  }
                ]
                """);
    }

    [Test]
    public async Task ReportsNothingUnderTheFraction()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);

        await using var context = TestContext.CreateSeeded();
        Watching(0.5).Execute(Take(4), context, provider);

        await Assert.That(auditor.Entries.Single().ApproachedLimits).IsNull();
    }

    [Test]
    public async Task ReportsNothingWhileUnset()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);

        await using var context = TestContext.CreateSeeded();
        SharedProcessor.Instance.Execute(Take(6), context, provider);

        await Assert.That(auditor.Entries.Single().ApproachedLimits).IsNull();
    }

    // A rejected query broke a limit rather than approached one, and measuring it would mean walking
    // a request the gate has already refused.
    [Test]
    public async Task ARejectedQueryIsNotMeasured()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);
        var processor = Watching(0.5);

        await using var context = TestContext.CreateSeeded();
        Assert.ThrowsExactly<ScryValidationException>(() => processor.Execute(Take(50), context, provider));

        var entry = auditor.Entries.Single();
        using (Assert.Multiple())
        {
            await Assert.That(entry.Outcome).IsEqualTo(ScryQueryOutcome.Rejected);
            await Assert.That(entry.ApproachedLimits).IsNull();
        }
    }

    // Nothing is measured until something is there to read it, so the walk is not paid for by a
    // deployment that registered no auditor.
    [Test]
    public async Task NothingIsMeasuredWithoutAnAuditor()
    {
        await using var context = TestContext.CreateSeeded();

        await Assert.That(() => Watching(0.5).Execute(Take(6), context)).ThrowsNothing();
    }

    // Each of the counts below mirrors a rule the validator applies as it walks, so both sides are
    // pinned to the same number: a request at the limit is reported, and the same request one past it
    // is refused. A mirror that drifted low would stop reporting the first; one that drifted high
    // would see the first refused.

    [Test]
    public async Task ReportsAnInSetAtItsLimit()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);

        await using var context = TestContext.CreateSeeded();
        Watching(1, _ => _.MaxInValues = 3).Execute(In(3), context, provider);

        await Verify(auditor.Entries.Single().ApproachedLimits)
            .Snapshot(
                """
                [
                  {
                    Limit: MaxInValues,
                    Used: 3,
                    Maximum: 3
                  }
                ]
                """);
    }

    [Test]
    public async Task RefusesAnInSetPastTheSameLimit()
    {
        var processor = Watching(1, _ => _.MaxInValues = 3);

        await using var context = TestContext.CreateSeeded();
        Assert.ThrowsExactly<ScryValidationException>(() => processor.Execute(In(4), context));
    }

    [Test]
    public async Task ReportsANavigationPathAtItsLimit()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);

        await using var context = TestContext.CreateSeeded();
        Watching(1, _ => _.MaxNavigationDepth = 2).Execute(Path(["Manager", "Name"]), context, provider);

        await Verify(auditor.Entries.Single().ApproachedLimits)
            .Snapshot(
                """
                [
                  {
                    Limit: MaxNavigationDepth,
                    Used: 2,
                    Maximum: 2
                  }
                ]
                """);
    }

    [Test]
    public async Task RefusesANavigationPathPastTheSameLimit()
    {
        var processor = Watching(1, _ => _.MaxNavigationDepth = 2);

        await using var context = TestContext.CreateSeeded();
        Assert.ThrowsExactly<ScryValidationException>(
            () => processor.Execute(Path(["Manager", "Manager", "Name"]), context));
    }

    // Nesting is counted in hops from the row, through the objects on the way down.
    [Test]
    public async Task ReportsNestingAtItsLimit()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);

        await using var context = TestContext.CreateSeeded();
        Watching(1, _ => _.MaxNavigationDepth = 3).Execute(Nested(["Manager"], ["Manager", "Manager"]), context, provider);

        await Verify(auditor.Entries.Single().ApproachedLimits)
            .Snapshot(
                """
                [
                  {
                    Limit: MaxNavigationDepth,
                    Used: 3,
                    Maximum: 3
                  }
                ]
                """);
    }

    [Test]
    public async Task RefusesNestingPastTheSameLimit()
    {
        var processor = Watching(1, _ => _.MaxNavigationDepth = 3);

        await using var context = TestContext.CreateSeeded();
        Assert.ThrowsExactly<ScryValidationException>(
            () => processor.Execute(Nested(["Manager", "Manager"], ["Manager", "Manager"]), context));
    }

    [Test]
    public async Task ReportsAProjectionAtItsLimit()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);

        await using var context = TestContext.CreateSeeded();
        Watching(1, _ => _.MaxProjectionMembers = 2).Execute(Select(2), context, provider);

        await Verify(auditor.Entries.Single().ApproachedLimits)
            .Snapshot(
                """
                [
                  {
                    Limit: MaxProjectionMembers,
                    Used: 2,
                    Maximum: 2
                  }
                ]
                """);
    }

    [Test]
    public async Task RefusesAProjectionPastTheSameLimit()
    {
        var processor = Watching(1, _ => _.MaxProjectionMembers = 2);

        await using var context = TestContext.CreateSeeded();
        Assert.ThrowsExactly<ScryValidationException>(() => processor.Execute(Select(3), context));
    }

    // Of the answer rather than the request, so what is reported is how many rows there were
    [Test]
    public async Task ReportsAListAtItsLimit()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);

        await using var context = TestContext.CreateSeeded();
        Watching(1, _ => _.MaxListRows = 4).Execute(Select(1), context, provider);

        await Verify(auditor.Entries.Single().ApproachedLimits)
            .Snapshot(
                """
                [
                  {
                    Limit: MaxListRows,
                    Used: 4,
                    Maximum: 4
                  }
                ]
                """);
    }

    [Test]
    public async Task RefusesAListPastTheSameLimit()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);
        var processor = Watching(1, _ => _.MaxListRows = 3);

        await using var context = TestContext.CreateSeeded();
        Assert.ThrowsExactly<ScryValidationException>(() => processor.Execute(Select(1), context, provider));

        var entry = auditor.Entries.Single();
        using (Assert.Multiple())
        {
            await Assert.That(entry.Outcome).IsEqualTo(ScryQueryOutcome.Rejected);
            await Assert.That(entry.ApproachedLimits).IsNull();
        }
    }

    // Neither is held to the limit, so neither can have come near it
    [Test]
    public async Task APageAndAStreamAreNotLists()
    {
        var auditor = new RecordingAuditor();
        await using var provider = Services(auditor);
        var processor = Watching(0.5, _ => _.MaxListRows = 4);
        var page = QueryRequest.Create("Employee", [new OrderByOp(new MemberNode(["Name"]), Descending: false), new PageOp(4)]);

        await using var context = TestContext.CreateSeeded();
        processor.Execute(page, context, provider);
        await foreach (var _ in processor.Stream(Select(1), context, provider).Rows)
        {
        }

        using (Assert.Multiple())
        {
            await Assert.That(auditor.Entries.Select(_ => _.Rows)).IsEquivalentTo(new int?[] {4, 4});
            await Assert.That(auditor.Entries.Where(_ => _.ApproachedLimits is not null)).IsEmpty();
        }
    }

    [Test]
    [Arguments(0d)]
    [Arguments(1.5d)]
    [Arguments(-0.5d)]
    public async Task TheFractionIsCheckedAtStartup(double fraction)
    {
        var exception = Assert.ThrowsExactly<Exception>(() => Watching(fraction));

        await Assert.That(exception.Message).Contains("LimitWatchFraction");
    }

    [Test]
    public async Task OneIsAllowed() =>
        await Assert.That(() => Watching(1)).ThrowsNothing();

    static ScryProcessor Watching(double fraction, Action<ScryOptions>? configure = null) =>
        ScryProcessor.Create<TestContext>(
            options =>
            {
                options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                options.MaxPageSize = 10;
                options.LimitWatchFraction = fraction;
                configure?.Invoke(options);
            });

    static QueryRequest In(int values)
    {
        var arguments = new List<Node>();
        for (var index = 0; index < values; index++)
        {
            arguments.Add(new ConstNode(index.ToString(), ClrTypeTag.Int32));
        }

        return QueryRequest.Create(
            "Employee",
            [new WhereOp(new CallNode(KnownFunction.In, new MemberNode(["Id"]), arguments))]);
    }

    static QueryRequest Path(string[] path) =>
        QueryRequest.Create(
            "Employee",
            [
                new WhereOp(
                    new BinaryNode(BinaryOp.Equal, new MemberNode(path), new ConstNode("Ann", ClrTypeTag.String)))
            ]);

    static QueryRequest Nested(string[] outer, string[] inner) =>
        QueryRequest.Create(
            "Employee",
            [
                new SelectOp(new(
                [
                    new("Outer", new NestedValue(
                        outer,
                        new(
                        [
                            new("Inner", new NestedValue(inner, new([new("Name", new NodeValue(new MemberNode(["Name"])))])))
                        ])))
                ]))
            ]);

    static QueryRequest Select(int members)
    {
        string[] names = ["Name", "Id", "Active"];
        var projected = new List<ProjectionMember>();
        for (var index = 0; index < members; index++)
        {
            projected.Add(new(names[index], new NodeValue(new MemberNode([names[index]]))));
        }

        return QueryRequest.Create("Employee", [new SelectOp(new(projected))]);
    }

    // Ordered, because a Take over an unordered query is refused before any of this is reached
    static QueryRequest Take(int count) =>
        QueryRequest.Create(
            "Employee",
            [
                new OrderByOp(new MemberNode(["Name"]), Descending: false),
                new TakeOp(count)
            ]);

    static ServiceProvider Services(RecordingAuditor auditor)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IScryAuditor>(auditor);
        return services.BuildServiceProvider();
    }

    sealed class RecordingAuditor :
        IScryAuditor
    {
        public List<ScryAuditEntry> Entries { get; } = [];

        public void Record(ScryAuditEntry entry) =>
            Entries.Add(entry);
    }
}
