using Airport;
using Microsoft.EntityFrameworkCore;
using FlightQueryModel = Scry.Generated.FlightQueryModel;
using ScryQuery = Scry.Generated.ScryQuery;

/// <summary>
/// What each route makes of the same queries. PostgreSQL's plugin is asked for its statements and never
/// connects: that a query translates there is known from here, and what its server answers is not.
/// </summary>
public class NodaTimeSqlTests
{
    [Test]
    [Arguments("SqlServerPlugin")]
    [Arguments("SqlServerConverters")]
    [Arguments("PostgreSqlPlugin")]
    public async Task Statements(string route)
    {
        var services = new ServiceCollection().BuildServiceProvider();
        await using var context = Context(route);
        var processor = ScryProcessor.Create<AirportContext>(options =>
        {
            options.UseNodaTime();
            options.MaxPendingCommands = 1;
            options.AddPocoSource(_ => Seed.Readings);
            options.AddMaskPolicy<Flight, FirstGate>(_ => _.CrewCalled);
            options.AddAttachmentPolicy<ClosedDay, Nobody>();
        });

        var statements = Queries()
            .Select(_ => $"-- {_.Name}\n{processor.ToQueryString(_.Request, context, services)}");
        await Verify(string.Join("\n\n", statements));
    }

    static DbContext Context(string route)
    {
        switch (route)
        {
            case "SqlServerPlugin":
                return new AirportContext(new DbContextOptionsBuilder().UseSqlServer("Server=unused", _ => _.UseNodaTime()).Options);

            case "SqlServerConverters":
                return new ConvertedAirportContext(new DbContextOptionsBuilder<ConvertedAirportContext>().UseSqlServer("Server=unused").Options);

            default:
                return new AirportContext(new DbContextOptionsBuilder().UseNpgsql("Host=unused", _ => _.UseNodaTime()).Options);
        }
    }

    static IEnumerable<(string Name, QueryRequest Request)> Queries()
    {
        // Captured and never sent.
        var flights = new ScryQuery(ScryClient.ForHttp(new() {BaseAddress = new("http://unused")}, "/api/query")).Flight;
        LocalDate[] days = [Seed.Day, Seed.Day.PlusDays(1)];
        var at = Seed.Start;

        yield return ("a range", Ids(flights.Where(_ => _.Day >= Seed.Day && _.Day < days[1])));
        yield return ("each type", Ids(flights.Where(_ => _.Booked > at && _.Boards < new LocalTime(9, 0) && _.Departs != Seed.Day.AtMidnight() && _.Scheduled == at.WithOffset(Offset.Zero))));
        yield return ("a list", Ids(flights.Where(_ => days.Contains(_.Day))));
        yield return ("a fallback", Ids(flights.Where(_ => (_.Landed ?? at) > at)));
        yield return ("a masked member", Ids(flights.Where(_ => _.CrewCalled > new LocalTime(5, 0))));
        yield return ("groups", flights.GroupBy(_ => _.Day).Select(_ => new {_.Key, First = _.Min(flight => flight.Booked), Last = _.Max(flight => flight.Landed)}).ToScryRequest());
        yield return ("an ordering", Ids(flights.OrderBy(_ => _.Landed).ThenByDescending(_ => _.Scheduled).Take(5)));
    }

    static QueryRequest Ids(IQueryable<FlightQueryModel> query) =>
        query.Select(_ => new {_.Id}).ToScryRequest();

    class FirstGate :
        IMaskPolicy<Flight>
    {
        public Expression<Func<Flight, bool>> Visible(ScryPolicyContext context) =>
            _ => _.GateId == 1;
    }

    class Nobody :
        IAttachmentPolicy<ClosedDay>
    {
        public bool Authorize(ScryAttachmentContext context) =>
            false;
    }
}
