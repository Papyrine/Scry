using Scry.Generated;

/// <summary>
/// A <c>[QueryablePoco]</c> source, whose rows are held in memory. The same query runs as LINQ to
/// objects there, so what differs is what a column cannot hold and what a database alone can order.
/// </summary>
[ClassDataSource<PluginHost>(Shared = SharedType.PerClass)]
public class InMemoryTests(PluginHost host)
{
    ScryQuery Query => host.Query;

    // The readings are a nanosecond apart: a column would not tell one from the next, and here nothing
    // is rounded or refused.
    [Test]
    public async Task ComparedToTheNanosecond()
    {
        var at = Seed.Start.PlusNanoseconds(5);
        Instant[] moments = [at, at.PlusNanoseconds(1)];

        using (Assert.Multiple())
        {
            await Same(await Ids(_ => _.At == at), Seed.Readings.Where(_ => _.At == at).Select(_ => _.Id));
            await Same(await Ids(_ => _.At < at), Seed.Readings.Where(_ => _.At < at).Select(_ => _.Id));
            await Same(await Ids(_ => moments.Contains(_.At)), Seed.Readings.Where(_ => moments.Contains(_.At)).Select(_ => _.Id));
            await Same(await Ids(_ => _.Day > new LocalDate(-44, 3, 15)), Seed.Readings.Select(_ => _.Id));
        }
    }

    [Test]
    public async Task OrderedGroupedAndFolded()
    {
        var ordered = await Query.Reading
            .OrderByDescending(_ => _.At)
            .Select(_ => new {_.Id, _.At})
            .ToListAsync();
        var grouped = await Query.Reading
            .GroupBy(_ => _.Day)
            .Select(_ => new {_.Key, Last = _.Max(reading => reading.At)})
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Same(ordered, Seed.Readings.OrderByDescending(_ => _.At).Select(_ => new {_.Id, _.At}));
            await Assert.That(grouped).IsEquivalentTo(Seed.Readings.GroupBy(_ => _.Day).Select(_ => new {_.Key, Last = _.Max(reading => reading.At)}));
            await Assert.That(await Query.Reading.MinAsync(_ => _.At)).IsEqualTo(Seed.Readings.Min(_ => _.At));
        }
    }

    // A cursor holds all nine digits, so a page resumes at the row it stopped at and not at one the same
    // to a tenth of a microsecond.
    [Test]
    public async Task PagedToTheNanosecond()
    {
        var ids = new List<int>();
        string? cursor = null;
        do
        {
            var page = await Query.Reading.OrderBy(_ => _.At).Select(_ => new {_.Id}).ToPageAsync(2, cursor);
            ids.AddRange(page.Items.Select(_ => _.Id));
            cursor = page.Cursor;
        }
        while (cursor is not null);

        await Same(ids, Seed.Readings.OrderBy(_ => _.At).ThenBy(_ => _.Id).Select(_ => _.Id));
    }

    [Test]
    public async Task ACollectionOfThem()
    {
        var half = new LocalTime(8, 30);
        var rows = await Query.Reading
            .Where(_ => _.Checks.Contains(half))
            .Select(_ => new {_.Id, Last = _.Checks.Max()})
            .ToListAsync();

        await Same(rows, Seed.Readings.Where(_ => _.Checks.Contains(half)).Select(_ => new {_.Id, Last = _.Checks.Max()}));
    }

    // Equality here is NodaTime's own: the same wall clock at the same offset.
    [Test]
    public async Task AnOffsetDateTimeIsEqualAsNodaTimeSays()
    {
        var local = Seed.Readings[0].Local;
        var elsewhere = local.WithOffset(Offset.FromHours(8));

        using (Assert.Multiple())
        {
            await Same(await Ids(_ => _.Local == local), Seed.Readings.Where(_ => _.Local == local).Select(_ => _.Id));
            await Assert.That(await Ids(_ => _.Local == elsewhere)).IsEmpty();
        }
    }

    // A database orders a column of them by the moment. Nothing orders two in memory, and LINQ would
    // fault on the first pair.
    [Test]
    public async Task AnOffsetDateTimeHasNoOrder()
    {
        var local = new MemberNode(["Local"]);
        var ordered = await host.Refusal(Reading(new OrderByOp(local, Descending: false)));
        var then = await host.Refusal(Reading(new OrderByOp(new MemberNode(["Day"]), Descending: false), new ThenByOp(local, Descending: true)));
        var least = await host.Refusal(Reading(new AggregateOp(AggregateFn.Min, local)));
        var grouped = await host.Refusal(
            Reading(
                new GroupByOp([new MemberNode(["Day"])]),
                new SelectOp(new([new("Last", new NodeValue(new AggregateNode(AggregateFn.Max, local)))]))));

        await Verify(new {ordered, then, least, grouped}).IgnoreParameters();
    }

    async Task<List<int>> Ids(Expression<Func<ReadingQueryModel, bool>> filter) =>
        [.. (await Query.Reading.Where(filter).Select(_ => new {_.Id}).ToListAsync()).Select(_ => _.Id)];

    static QueryRequest Reading(params QueryOp[] operators) =>
        QueryRequest.Create("Reading", operators);

    static async Task Same<T>(IEnumerable<T> actual, IEnumerable<T> expected) =>
        await Assert.That(actual).IsEquivalentTo(expected, CollectionOrdering.Matching);
}
