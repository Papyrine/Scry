using Scry.Generated;

/// <summary>The suite over columns the SQL Server plugin maps.</summary>
[InheritsTests]
[ClassDataSource<PluginHost>(Shared = SharedType.PerClass)]
public class PluginTests(PluginHost host) :
    AirportTests(host);

/// <summary>The same suite over columns a value converter maps, which is the route any provider has.</summary>
[InheritsTests]
[ClassDataSource<ConverterHost>(Shared = SharedType.PerClass)]
public class ConverterTests(ConverterHost host) :
    AirportTests(host);

/// <summary>
/// What a query may do with a NodaTime member, each answer held to the same question asked of the seed
/// in memory. The client is generated from the model's DLL, and everything crosses HTTP.
/// </summary>
public abstract class AirportTests(AirportHost host)
{
    ScryQuery Query => host.Query;

    [Test]
    public async Task ARowComesBackAsItWasStored()
    {
        var rows = await Query.Flight
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                _.Id,
                _.Day,
                _.Boards,
                _.Departs,
                _.Scheduled,
                _.Booked,
                _.Landed
            })
            .ToListAsync();

        var expected = Seed.Flights
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                _.Id,
                _.Day,
                _.Boards,
                _.Departs,
                _.Scheduled,
                _.Booked,
                _.Landed
            });
        await Same(rows, expected);
    }

    // With no projection the rows are the generated type's, whose members are NodaTime's own.
    [Test]
    public async Task AWholeRowIsOfTheSameTypes()
    {
        var flight = await Query.Flight.SingleAsync(_ => _.Id == 7);

        var expected = Seed.Flights.Single(_ => _.Id == 7);
        using (Assert.Multiple())
        {
            await Assert.That(flight!.Day).IsEqualTo(expected.Day);
            await Assert.That(flight.Booked).IsEqualTo(expected.Booked);
            await Assert.That(flight.Landed).IsEqualTo(expected.Landed);
            await Assert.That(flight.Scheduled).IsEqualTo(expected.Scheduled);
        }
    }

    [Test]
    public async Task Instants()
    {
        var at = Seed.Flights[5].Booked;

        using (Assert.Multiple())
        {
            await Same(await Ids(_ => _.Booked == at), Expected(_ => _.Booked == at));
            await Same(await Ids(_ => _.Booked != at), Expected(_ => _.Booked != at));
            await Same(await Ids(_ => _.Booked < at), Expected(_ => _.Booked < at));
            await Same(await Ids(_ => _.Booked <= at), Expected(_ => _.Booked <= at));
            await Same(await Ids(_ => _.Booked > at), Expected(_ => _.Booked > at));
            await Same(await Ids(_ => at <= _.Booked), Expected(_ => at <= _.Booked));
            await Same(await Ids(_ => _.Booked.Equals(at)), Expected(_ => _.Booked == at));
        }
    }

    [Test]
    public async Task LocalValues()
    {
        var day = Seed.Day.PlusDays(2);
        var boards = Seed.Flights[3].Boards;
        var departs = Seed.Flights[3].Departs;

        using (Assert.Multiple())
        {
            await Same(await Ids(_ => _.Day == day), Expected(_ => _.Day == day));
            await Same(await Ids(_ => _.Day >= day && _.Day < day.PlusDays(2)), Expected(_ => _.Day >= day && _.Day < day.PlusDays(2)));
            await Same(await Ids(_ => _.Boards == boards), Expected(_ => _.Boards == boards));
            await Same(await Ids(_ => _.Boards > boards), Expected(_ => _.Boards > boards));
            await Same(await Ids(_ => _.Departs == departs), Expected(_ => _.Departs == departs));
            await Same(await Ids(_ => _.Departs <= departs), Expected(_ => _.Departs <= departs));
        }
    }

    [Test]
    public async Task OneMemberAgainstAnother() =>
        await Same(await Ids(_ => _.Day == _.Gate!.Inspected), Expected(_ => _.Day == Gate(_).Inspected));

    [Test]
    public async Task ANullableMember()
    {
        var at = Seed.Flights[4].Landed;
        Instant? none = null;
        var instead = Seed.Start;

        using (Assert.Multiple())
        {
            await Same(await Ids(_ => _.Landed == null), Expected(_ => _.Landed == null));
            await Same(await Ids(_ => _.Landed == none), Expected(_ => _.Landed == null));
            await Same(await Ids(_ => _.Landed.HasValue), Expected(_ => _.Landed != null));
            await Same(await Ids(_ => _.Landed > at), Expected(_ => _.Landed > at));
            await Same(await Ids(_ => _.Landed!.Value <= at), Expected(_ => _.Landed <= at));
            await Same(await Ids(_ => (_.Landed ?? instead) == instead), Expected(_ => _.Landed == null));
        }
    }

    // The database says when two are equal, and it goes by the moment, as it does for a DateTimeOffset.
    // NodaTime's own == would tell these two apart.
    [Test]
    public async Task AnOffsetDateTimeIsEqualByItsMoment()
    {
        var at = Seed.Flights[6].Scheduled;
        var elsewhere = at.WithOffset(Offset.FromHours(-7));
        await Assert.That(elsewhere == at).IsFalse();

        using (Assert.Multiple())
        {
            await Same(await Ids(_ => _.Scheduled == at), Expected(_ => _.Scheduled.ToInstant() == at.ToInstant()));
            await Same(await Ids(_ => _.Scheduled == elsewhere), Expected(_ => _.Scheduled.ToInstant() == at.ToInstant()));
            await Same(await Ids(_ => _.Scheduled != elsewhere), Expected(_ => _.Scheduled.ToInstant() != at.ToInstant()));
        }
    }

    [Test]
    public async Task Contains()
    {
        LocalDate[] days = [Seed.Day, Seed.Day.PlusDays(4), Seed.Day.PlusDays(400)];
        List<Instant> moments = [Seed.Flights[0].Booked, Seed.Flights[1].Booked];
        List<Instant?> landings = [null, Seed.Flights[0].Landed];
        OffsetDateTime[] stamps = [Seed.Flights[2].Scheduled.WithOffset(Offset.FromHours(9))];

        using (Assert.Multiple())
        {
            await Same(await Ids(_ => days.Contains(_.Day)), Expected(_ => days.Contains(_.Day)));
            await Same(await Ids(_ => !days.Contains(_.Day)), Expected(_ => !days.Contains(_.Day)));
            await Same(await Ids(_ => moments.Contains(_.Booked)), Expected(_ => moments.Contains(_.Booked)));
            await Same(await Ids(_ => landings.Contains(_.Landed)), Expected(_ => landings.Contains(_.Landed)));
            await Same(await Ids(_ => stamps.Contains(_.Scheduled)), Expected(_ => _.Scheduled.ToInstant() == stamps[0].ToInstant()));
        }
    }

    // Of a query rather than of a list: the days of one gate, asked of another.
    [Test]
    public async Task ContainsOverASubquery()
    {
        var flights = Query.Flight;
        var closed = await Query.ClosedDay
            .Where(_ => flights
                .Where(flight => flight.GateId == 2)
                .Select(flight => flight.Day)
                .Contains(_.Day))
            .Select(_ => new {_.Day})
            .ToListAsync();

        var expected = Seed.ClosedDays
            .Select(_ => _.Day)
            .Where(_ => Seed.Flights.Any(flight => flight.GateId == 2 && flight.Day == _));
        await Assert.That(closed.Select(_ => _.Day)).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Ordering()
    {
        using (Assert.Multiple())
        {
            await Same(
                await Ids(Query.Flight.OrderByDescending(_ => _.Day).ThenBy(_ => _.Boards).ThenBy(_ => _.Id)),
                Ids(Seed.Flights.OrderByDescending(_ => _.Day).ThenBy(_ => _.Boards).ThenBy(_ => _.Id)));
            await Same(
                await Ids(Query.Flight.OrderBy(_ => _.Booked).ThenByDescending(_ => _.Departs).ThenBy(_ => _.Id)),
                Ids(Seed.Flights.OrderBy(_ => _.Booked).ThenByDescending(_ => _.Departs).ThenBy(_ => _.Id)));

            // By its moment, as it is compared.
            await Same(
                await Ids(Query.Flight.OrderBy(_ => _.Scheduled).ThenBy(_ => _.Id)),
                Ids(Seed.Flights.OrderBy(_ => _.Scheduled.ToInstant()).ThenBy(_ => _.Id)));
        }
    }

    [Test]
    public async Task Grouping()
    {
        var groups = await Query.Flight
            .GroupBy(_ => _.Day)
            .Select(_ => new
            {
                Day = _.Key,
                Count = _.Count(),
                First = _.Min(flight => flight.Booked),
                Last = _.Max(flight => flight.Departs),
                Landed = _.Max(flight => flight.Landed)
            })
            .ToListAsync();

        var expected = Seed.Flights
            .GroupBy(_ => _.Day)
            .Select(_ => new
            {
                Day = _.Key,
                Count = _.Count(),
                First = _.Min(flight => flight.Booked),
                Last = _.Max(flight => flight.Departs),
                Landed = _.Max(flight => flight.Landed)
            });
        await Assert.That(groups).IsEquivalentTo(expected);
    }

    // On two at once, and on the groups themselves.
    [Test]
    public async Task GroupingByTwoAndFilteringTheGroups()
    {
        var after = Seed.Day.PlusDays(1);
        var groups = await Query.Flight
            .GroupBy(_ => new {_.Day, _.GateId})
            .Where(_ => _.Key.Day > after && _.Min(flight => flight.Booked) > Seed.Start)
            .Select(_ => new {_.Key.Day, _.Key.GateId, Count = _.Count()})
            .ToListAsync();

        var expected = Seed.Flights
            .GroupBy(_ => new {_.Day, _.GateId})
            .Where(_ => _.Key.Day > after && _.Min(flight => flight.Booked) > Seed.Start)
            .Select(_ => new {_.Key.Day, _.Key.GateId, Count = _.Count()});
        await Assert.That(groups).IsEquivalentTo(expected);
    }

    [Test]
    public async Task MinMaxAndDistinct()
    {
        using (Assert.Multiple())
        {
            await Assert.That(await Query.Flight.MinAsync(_ => _.Booked)).IsEqualTo(Seed.Flights.Min(_ => _.Booked));
            await Assert.That(await Query.Flight.MaxAsync(_ => _.Day)).IsEqualTo(Seed.Flights.Max(_ => _.Day));
            await Assert.That(await Query.Flight.MinAsync(_ => _.Boards)).IsEqualTo(Seed.Flights.Min(_ => _.Boards));
            await Assert.That(await Query.Flight.MaxAsync(_ => _.Departs)).IsEqualTo(Seed.Flights.Max(_ => _.Departs));
            await Assert.That(await Query.Flight.MaxAsync(_ => _.Landed)).IsEqualTo(Seed.Flights.Max(_ => _.Landed));
            await Assert.That(await Query.Flight.Where(_ => _.Id == -1).MaxAsync(_ => _.Landed)).IsNull();
            await Assert.That((await Query.Flight.MaxAsync(_ => _.Scheduled)).ToInstant()).IsEqualTo(Seed.Flights.Max(_ => _.Scheduled.ToInstant()));
            await Assert.That(await Query.Flight.Select(_ => new {_.Day}).Distinct().ToListAsync()).IsEquivalentTo(Seed.Flights.Select(_ => new {_.Day}).Distinct());
        }
    }

    [Test]
    public async Task AValueChosenInTheQuery()
    {
        var early = new LocalTime(6, 30);
        var rows = await Query.Flight
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                Shown = _.Landed ?? _.Booked,
                Capped = _.Boards < early ? early : _.Boards
            })
            .ToListAsync();

        var expected = Seed.Flights
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                Shown = _.Landed ?? _.Booked,
                Capped = _.Boards < early ? early : _.Boards
            });
        await Same(rows, expected);
    }

    [Test]
    public async Task ThroughANavigationAndACollection()
    {
        var gates = await Query.Gate
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                _.Inspected,
                Days = _.Flights.Select(flight => new {flight.Id, flight.Day}).ToList(),
                Last = _.Flights.Max(flight => flight.Departs)
            })
            .ToListAsync();

        for (var i = 0; i < gates.Count; i++)
        {
            var gate = Seed.Gates[i];
            var flights = Seed.Flights.Where(_ => _.GateId == gate.Id).ToList();
            await Assert.That(gates[i].Inspected).IsEqualTo(gate.Inspected);
            await Assert.That(gates[i].Days).IsEquivalentTo(flights.Select(_ => new {_.Id, _.Day}));
            await Assert.That(gates[i].Last).IsEqualTo(flights.Max(_ => _.Departs));
        }
    }

    [Test]
    public async Task Streamed()
    {
        var days = new List<LocalDate>();
        await foreach (var row in Query.Flight.OrderBy(_ => _.Id).Select(_ => new {_.Day}).ToAsyncEnumerable())
        {
            days.Add(row.Day);
        }

        await Same(days, Seed.Flights.OrderBy(_ => _.Id).Select(_ => _.Day));
    }

    // Required in the model and nullable here, since a caller may not be shown it. Hidden, it is null to
    // a filter as much as to a projection.
    [Test]
    public async Task AMaskedMember()
    {
        var rows = await Query.Flight
            .OrderBy(_ => _.Id)
            .Select(_ => new {_.Id, _.CrewCalled})
            .ToListAsync();
        var expected = Seed.Flights
            .OrderBy(_ => _.Id)
            .Select(_ => new {_.Id, CrewCalled = _.GateId == 1 ? _.CrewCalled : (LocalTime?) null});

        var latest = new LocalTime(23, 0);
        using (Assert.Multiple())
        {
            await Same(rows, expected);
            await Same(await Ids(_ => _.CrewCalled < latest), Expected(_ => _.GateId == 1));
        }
    }

    // A key can be one: it is what the rows are told apart by, and what an attachment is asked for with.
    [Test]
    public async Task ADayAsAKey()
    {
        var day = Seed.ClosedDays[2].Day;
        var closed = await Query.ClosedDay
            .Where(_ => _.Day == day)
            .Select(_ => new {_.Day, _.Reason, _.Notice})
            .SingleAsync();

        await using var notice = (await closed!.Notice.OpenAsync())!;
        using var reader = new StreamReader(notice);
        await Assert.That(await reader.ReadToEndAsync()).IsEqualTo("Closed 3");
    }

    // Spelled as names and made into an ordering here, since a test's arguments are written down by a
    // generator of TUnit's, which does not see the types Scry's generates.
    static IOrderedQueryable<FlightQueryModel> Ordered(IQueryable<FlightQueryModel> flights, string order) =>
        order switch
        {
            "Booked" => flights.OrderBy(_ => _.Booked),
            "-Booked" => flights.OrderByDescending(_ => _.Booked),
            "Day" => flights.OrderBy(_ => _.Day),
            "-Boards" => flights.OrderByDescending(_ => _.Boards),
            "Departs" => flights.OrderBy(_ => _.Departs),
            "Landed" => flights.OrderBy(_ => _.Landed),
            "-Landed" => flights.OrderByDescending(_ => _.Landed),
            "-Day,Boards,-Landed" => flights.OrderByDescending(_ => _.Day).ThenBy(_ => _.Boards).ThenByDescending(_ => _.Landed),
            _ => throw new ArgumentOutOfRangeException(nameof(order))
        };

    // Every row once, in the order the same rows are read in at once, forward by cursor and back again.
    // The bookings are 100 nanoseconds apart, so a cursor that lost a digit would skip one or repeat it.
    [Test]
    [Arguments("Booked")]
    [Arguments("-Booked")]
    [Arguments("Day")]
    [Arguments("-Boards")]
    [Arguments("Departs")]
    [Arguments("Landed")]
    [Arguments("-Landed")]
    [Arguments("-Day,Boards,-Landed")]
    public async Task PagingByCursor(string order)
    {
        var all = await Ids(Ordered(Query.Flight, order).ThenBy(_ => _.Id));
        foreach (var size in new[] {1, 5, 24})
        {
            var paged = Ordered(Query.Flight, order).Select(_ => new Row(_.Id));
            var pages = new List<ScryPage<Row>>();
            string? cursor = null;
            do
            {
                var page = await paged.ToPageAsync(size, cursor);
                pages.Add(page);
                cursor = page.Cursor;
            }
            while (cursor is not null);

            await Same(pages.SelectMany(_ => _.Items).Select(_ => _.Id), all);

            for (var i = pages.Count - 2; i >= 0; i--)
            {
                var before = await paged.ToPageAsync(size, pages[i + 1].Previous);
                await Same(before.Items, pages[i].Items);
            }
        }
    }

    [Test]
    public async Task PagingByAKeyThatIsADay()
    {
        var first = await Query.ClosedDay.OrderByDescending(_ => _.Reason).Select(_ => new {_.Day}).ToPageAsync(2);
        var second = await Query.ClosedDay.OrderByDescending(_ => _.Reason).Select(_ => new {_.Day}).ToPageAsync(3, first.Cursor);

        await Same(
            [.. first.Items, .. second.Items],
            Seed.ClosedDays.OrderByDescending(_ => _.Reason).ThenBy(_ => _.Day).Select(_ => new {_.Day}));
    }

    // NodaTime gives it no <, so there is no seeking past one. Such a page says there is more, and the
    // rest is asked for by offset.
    [Test]
    public async Task APageOrderedByAnOffsetDateTimeHasNoCursor()
    {
        var page = await Query.Flight.OrderBy(_ => _.Scheduled).Select(_ => new {_.Id}).ToPageAsync(5);

        using (Assert.Multiple())
        {
            await Assert.That(page.HasMore).IsTrue();
            await Assert.That(page.Cursor).IsNull();
        }
    }

    // A provider cuts a parameter down to what its type holds and says nothing, so the comparison would
    // be with another value than the one in the query. RefusalTests has the words.
    [Test]
    public async Task AConstantNoColumnHoldsIsRefused()
    {
        var at = Seed.Start.PlusNanoseconds(50);
        Instant[] moments = [at];

        await Assert.That(async () => await Ids(_ => _.Booked == at)).Throws<ScryRequestException>();
        await Assert.That(async () => await Ids(_ => moments.Contains(_.Booked))).Throws<ScryRequestException>();
        await Assert.That(async () => await Ids(_ => _.Day > new LocalDate(-44, 3, 15))).Throws<ScryRequestException>();
    }

    async Task<List<int>> Ids(Expression<Func<FlightQueryModel, bool>> filter) =>
        await Ids(Query.Flight.Where(filter).OrderBy(_ => _.Id));

    static async Task<List<int>> Ids(IQueryable<FlightQueryModel> query) =>
        [.. (await query.Select(_ => new Row(_.Id)).ToListAsync()).Select(_ => _.Id)];

    static IEnumerable<int> Ids(IEnumerable<Airport.Flight> flights) =>
        flights.Select(_ => _.Id);

    static IEnumerable<int> Expected(Func<Airport.Flight, bool> filter)
    {
        var ids = Ids(Seed.Flights.Where(filter).OrderBy(_ => _.Id)).ToList();

        // A filter that every row passes, or none, would say nothing about the comparison.
        if (ids.Count is 0 or 24)
        {
            throw new("The seed has no rows this filter tells apart.");
        }

        return ids;
    }

    record Row(int Id);

    static Airport.Gate Gate(Airport.Flight flight) =>
        Seed.Gates.Single(_ => _.Id == flight.GateId);

    static async Task Same<T>(IEnumerable<T> actual, IEnumerable<T> expected) =>
        await Assert.That(actual).IsEquivalentTo(expected, CollectionOrdering.Matching);
}
