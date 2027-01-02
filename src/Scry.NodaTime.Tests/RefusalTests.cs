using Scry.Generated;

/// <summary>
/// What a query may not do with a NodaTime member, said by the client as it translates and by the
/// server to a request no client of ours would send.
/// </summary>
[ClassDataSource<PluginHost>(Shared = SharedType.PerClass)]
public class RefusalTests(PluginHost host)
{
    ScryQuery Query => host.Query;

    static string[] members = ["Booked", "Day", "Boards", "Departs", "Scheduled"];

    [Test]
    public async Task TheClientSaysSoFirst()
    {
        var day = Seed.Day;
        var week = Duration.FromDays(7);
        var bahai = new LocalDate(183, 1, 1, CalendarSystem.Badi);
        var seconds = new LocalDateTime(2026, 1, 2, 3, 4).WithOffset(Offset.FromSeconds(3601));

        await Verify(new
            {
                part = Refused(_ => _.Day.Year == 2026),
                nestedPart = Refused(_ => _.Departs.Date == day),
                nullablePart = Refused(_ => _.Landed!.Value.ToUnixTimeSeconds() > 5),
                method = Refused(_ => _.Day.PlusDays(1) > day),
                methodTakingTheMember = Refused(_ => Period.Between(day, _.Day) == Period.Zero),
                arithmetic = Refused(_ => _.Booked + week > Seed.Start),
                difference = Refused(_ => _.Booked - Seed.Start > week),
                text = Refused(_ => _.Day.ToString() == "2026"),
                joined = Refused(_ => _.Number + _.Day == "SC001"),
                anotherCalendar = Refused(_ => _.Day == bahai),
                anOffsetWithSeconds = Refused(_ => _.Scheduled == seconds)
            }).IgnoreParameters();
    }

    // Any value a client computes before the query is captured is its own affair.
    [Test]
    public async Task AValueWorkedOutFirstIsCarried()
    {
        var day = Seed.Day;
        var request = Query.Flight.Where(_ => _.Day > day.PlusDays(1) && _.Booked < Seed.Start + Duration.FromDays(1)).ToScryRequest();

        await Assert.That(JsonSerializer.Serialize(request, ScryJson.Options)).Contains("2026-03-02").And.Contains("2026-01-03T03:04:05Z");
    }

    // Year and its like have functions, and the server finds the property by its name on whatever type it
    // is given, so a request could otherwise ask for one the provider then failed on.
    [Test]
    public async Task EveryFunctionButInIsRefusedByTheServer()
    {
        var one = new ConstNode("1", ClrTypeTag.Int32);
        foreach (var function in Enum.GetValues<KnownFunction>())
        {
            if (function == KnownFunction.In)
            {
                continue;
            }

            foreach (var member in members)
            {
                IReadOnlyList<Node> target = [new MemberNode([member])];
                foreach (var arguments in new IReadOnlyList<Node>[] {[], [one], [one, one]})
                {
                    await host.Refusal(Ordered(new CallNode(function, target[0], arguments)));
                }

                // And handed to one over text, or over a number.
                await host.Refusal(Ordered(new CallNode(function, new MemberNode(["Number"]), target)));
            }
        }
    }

    [Test]
    public async Task ArithmeticIsRefusedByTheServer()
    {
        foreach (var member in members)
        {
            foreach (var op in new[] {BinaryOp.Add, BinaryOp.Subtract, BinaryOp.Multiply})
            {
                await host.Refusal(Ordered(new BinaryNode(op, new MemberNode([member]), new MemberNode([member]))));
                await host.Refusal(Ordered(new BinaryNode(op, new MemberNode([member]), new ConstNode("1", ClrTypeTag.Int32))));
            }

            await host.Refusal(QueryRequest.Create("Flight", [new AggregateOp(AggregateFn.Sum, new MemberNode([member]))]));
            await host.Refusal(QueryRequest.Create("Flight", [new AggregateOp(AggregateFn.Average, new MemberNode([member]))]));
        }
    }

    [Test]
    public async Task WhatTheServerSays()
    {
        var day = new MemberNode(["Day"]);

        await Verify(new
            {
                part = await host.Refusal(Ordered(new CallNode(KnownFunction.DateYear, day, []))),
                arithmetic = await host.Refusal(Ordered(new BinaryNode(BinaryOp.Add, day, day))),
                text = await host.Refusal(Where("Day", "the first of May")),
                anotherForm = await host.Refusal(Where("Day", "01/05/2026")),
                aMomentForADay = await host.Refusal(Where("Day", "2026-05-01T00:00:00Z")),
                aNumberForAMoment = await host.Refusal(Where("Booked", "1767323045", ClrTypeTag.Int64)),
                aTimeWithoutAnOffset = await host.Refusal(Where("Scheduled", "2026-05-01T00:00:00")),
                anOffsetWithSeconds = await host.Refusal(Where("Scheduled", "2026-05-01T00:00:00+01:00:01")),
                tooFine = await host.Refusal(Where("Booked", "2026-05-01T00:00:00.00000001Z")),
                tenDigits = await host.Refusal(Where("Booked", "2026-05-01T00:00:00.0000000001Z")),
                tooOld = await host.Refusal(Where("Day", "-0044-03-15")),
                anOffsetDateTimeByOrder = await host.Refusal(Where("Scheduled", "2026-05-01T00:00:00Z", ClrTypeTag.String, BinaryOp.GreaterThan))
            }).IgnoreParameters();
    }

    // Duration and Period are NodaTime's too, and no client is told of them: not exposed is the same as
    // not there.
    [Test]
    [Arguments("Turnaround")]
    [Arguments("Notice")]
    public async Task ATypeOutsideTheSetIsHidden(string member)
    {
        var refusal = await host.Refusal(Ordered(new MemberNode([member])));

        using (Assert.Multiple())
        {
            await Assert.That(typeof(FlightQueryModel).GetProperty(member)).IsNull();
            await Assert.That(refusal).IsEqualTo($"Property '{member}' is not allow-listed on 'Flight'.");
        }
    }

    string Refused(Expression<Func<FlightQueryModel, bool>> filter)
    {
        try
        {
            Query.Flight.Where(filter).ToScryRequest();
        }
        catch (NotSupportedException exception)
        {
            return exception.Message;
        }

        throw new($"Nothing refused {filter}.");
    }

    static QueryRequest Ordered(Node key) =>
        QueryRequest.Create("Flight", [new OrderByOp(key, Descending: false), new SelectOp(new([new("Id", new NodeValue(new MemberNode(["Id"])))]))]);

    static QueryRequest Where(string member, string text, ClrTypeTag tag = ClrTypeTag.String, BinaryOp op = BinaryOp.Equal) =>
        QueryRequest.Create("Flight", [new WhereOp(new BinaryNode(op, new MemberNode([member]), new ConstNode(text, tag)))]);
}
