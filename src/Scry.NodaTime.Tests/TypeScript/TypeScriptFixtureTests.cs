using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Scry.Generated;

/// <summary>
/// What the TypeScript client holds itself to over a model with NodaTime members: the description it is
/// generated from, and the exact bytes of each request and of its answer. The same kind of fixture as
/// <c>Scry.Tests/TypeScript</c>, and here because that suite's model has no such member.
/// </summary>
[ClassDataSource<PluginHost>(Shared = SharedType.PerClass)]
public partial class TypeScriptFixtureTests(PluginHost host)
{
    [Test]
    public Task Introspection() =>
        Verify(JsonSerializer.Serialize(host.Processor.Describe(), indented), "json")
            .UseFileName("introspection")
            .NotInline();

    /// <summary>
    /// Each request compact, as it travels, held as text beside the text of its answer. The stamp is
    /// left out of an answer, and a cursor written as <c>{cursor}</c>, as in the other corpus.
    /// </summary>
    [Test]
    public async Task Requests()
    {
        var buffer = new ArrayBufferWriter<byte>();
        await using (var writer = new Utf8JsonWriter(
                         buffer,
                         new()
                         {
                             Indented = true,
                             NewLine = "\n",
                             Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                         }))
        {
            writer.WriteStartArray();
            foreach (var (name, request) in Queries())
            {
                var text = ScryJson.Serialize(request);
                writer.WriteStartObject();
                writer.WriteString("name", name);
                writer.WriteString("request", text);
                writer.WriteString("response", await Answer(text));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        await Verify(Encoding.UTF8.GetString(buffer.WrittenSpan), "json")
            .UseFileName("requests")
            .NotInline();
    }

    IEnumerable<(string Name, QueryRequest Request)> Queries()
    {
        var flights = host.Query.Flight;
        var fine = Seed.Start.PlusNanoseconds(500);
        LocalDate[] days = [Seed.Day, Seed.Day.PlusDays(1)];
        List<Instant?> landings = [null, Seed.Flights[0].Landed];
        Instant? none = null;
        var early = new LocalTime(6, 30);

        yield return ("an instant, to the second", Ids(_ => _.Booked == Seed.Start));
        yield return ("an instant, with a fraction", Ids(_ => _.Booked >= fine));
        yield return ("a date", Ids(_ => _.Day < new LocalDate(2026, 3, 2)));
        yield return ("a time", Ids(_ => _.Boards <= early));
        yield return ("a time, with a fraction", Ids(_ => _.Boards != new LocalTime(6, 30, 0, 250)));
        yield return ("a date and time", Ids(_ => _.Departs > new LocalDateTime(2026, 3, 5, 23, 59, 59)));
        yield return ("an offset ahead", Ids(_ => _.Scheduled == new LocalDateTime(2026, 3, 1, 16, 30).WithOffset(Offset.FromHoursAndMinutes(9, 30))));
        yield return ("an offset behind", Ids(_ => _.Scheduled == new LocalDateTime(2026, 3, 1, 3, 30).WithOffset(Offset.FromHoursAndMinutes(-3, -30))));
        yield return ("an offset of zero", Ids(_ => _.Scheduled == new LocalDateTime(2026, 3, 1, 7, 0).WithOffset(Offset.Zero)));
        yield return ("a nullable member", Ids(_ => _.Landed > Seed.Start));
        yield return ("a null", Ids(_ => _.Landed == none));
        yield return ("a list", Ids(_ => days.Contains(_.Day)));
        yield return ("a list with a null", Ids(_ => landings.Contains(_.Landed)));
        yield return ("a fallback", flights.OrderBy(_ => _.Id).Take(3).Select(_ => new {At = _.Landed ?? Seed.Start}).ToScryRequest());
        yield return ("a choice", flights.OrderBy(_ => _.Id).Take(3).Select(_ => new {Capped = _.Boards < early ? early : _.Boards}).ToScryRequest());
        yield return ("a group", flights.GroupBy(_ => _.GateId).Select(_ => new {Gate = _.Key, First = _.Min(flight => flight.Day), Last = _.Max(flight => flight.Landed)}).ToScryRequest());
        yield return ("a page", flights.OrderBy(_ => _.Day).ThenByDescending(_ => _.Booked).Select(_ => new {_.Id, _.Day, _.Booked}).ToScryRequest(new PageOp(2)));
        yield return ("the greatest", flights.ToScryRequest(new AggregateOp(AggregateFn.Max, new MemberNode(["Booked"]))));
        yield return ("whole rows", flights.Where(_ => _.Id < 3).OrderBy(_ => _.Id).ToScryRequest());
        yield return ("nanoseconds, in memory", host.Query.Reading.Where(_ => _.At == Seed.Start.PlusNanoseconds(7)).ToScryRequest());
    }

    QueryRequest Ids(Expression<Func<FlightQueryModel, bool>> filter) =>
        host.Query.Flight.Where(filter).OrderBy(_ => _.Id).Select(_ => new {_.Id}).ToScryRequest();

    static JsonSerializerOptions indented = new(ScryJson.Options)
    {
        WriteIndented = true
    };

    [return: Json]
    async Task<string> Answer([Json] string request)
    {
        using var content = new StringContent(request, Encoding.UTF8, "application/json");
        using var response = await host.Http.PostAsync("/api/query", content);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync();
        return Cursor().Replace(Stamp().Replace(text, ""), "$1{cursor}$2");
    }

    [GeneratedRegex(",\"stamp\":\"[^\"]*\"")]
    private static partial Regex Stamp();

    [GeneratedRegex("(\"(?:cursor|previous)\":\")[^\"]*(\")")]
    private static partial Regex Cursor();
}
