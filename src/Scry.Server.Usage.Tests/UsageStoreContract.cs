/// <summary>
/// What an <see cref="IScryUsageStore"/> does, said once and run against each store: the in-memory one,
/// which is the plainest statement of it, and the SQL Server one, which has to agree.
/// </summary>
public abstract class UsageStoreContract
{
    protected static Date Monday { get; } = new(2027, 1, 4);

    protected static ScryUsageLimits Roomy { get; } = new(Shapes: 1_000, Conditions: 1_000, Size: 1_000_000, KeepFrom: null);

    protected abstract Task<IScryUsageStore> Store();

    [Test]
    public async Task ADescriptionIsKeptOnceUnderTheLabelItWasFirstServedUnder()
    {
        var store = await Store();

        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
        await store.SaveDescription(Described("two"), null, Cancel.None);
        var known = await store.SaveDescription(Described("one"), "2027.2", Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(known.OrderBy(_ => _.Key, StringComparer.Ordinal).Select(_ => (_.Key, _.Value)))
                .IsEquivalentTo([("one", "2027.1"), ("two", (string?) null)]);
            await Assert.That(await Told(store)).IsEqualTo(
                """
                two
                2027.1

                """);
        }
    }

    // A stamp is told from another by its case, as it is everywhere else.
    [Test]
    public async Task TwoStampsThatDifferInCaseAreTwoClients()
    {
        var store = await Store();
        await store.SaveDescription(Described("abc"), "lower", Cancel.None);
        await store.SaveDescription(Described("ABC"), "upper", Cancel.None);
        await store.Merge([Sent("abc", Query("q", Seen(Monday)))], Roomy, Cancel.None);

        await Assert.That(await Told(store)).IsEqualTo(
            """
            lower
              Query "q" 2027-01-04 to 2027-01-04, 1
            upper

            """);
    }

    [Test]
    public async Task WhatSeveralNodesSentIsAddedTogetherInAnyOrder()
    {
        ScryUsageEntries[] sent =
        [
            Sent(
                "one",
                Query("q", Seen(Monday.AddDays(3), Monday.AddDays(5), 4), [Filter("a", Seen(Monday.AddDays(3)))]) with
                {
                    Rows = 50,
                    InValues = 2,
                    Nodes = 9
                }),
            Sent(
                "one",
                Query("q", Seen(Monday, Monday.AddDays(4), 2), [Filter("a", Seen(Monday)), Filter("b", Seen(Monday.AddDays(4)))]) with
                {
                    Rows = 20,
                    InValues = 7,
                    Nodes = 12
                },
                new(ScryUsageKind.Command, "\"q\"", Seen(Monday)))
        ];

        async Task<string> Merged(IEnumerable<ScryUsageEntries> order)
        {
            var store = await Store();
            await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
            foreach (var entry in order)
            {
                await store.Merge([entry], Roomy, Cancel.None);
            }

            return await Told(store);
        }

        using (Assert.Multiple())
        {
            await Assert.That(await Merged(sent)).IsEqualTo(
                """
                2027.1
                  Query "q" 2027-01-04 to 2027-01-09, 6, rows 50, in 7, nodes 12
                    "a" 2027-01-04 to 2027-01-07, 2
                    "b" 2027-01-08 to 2027-01-08, 1
                  Command "q" 2027-01-04 to 2027-01-04, 1

                """);
            await Assert.That(await Merged(sent.Reverse())).IsEqualTo(await Merged(sent));
        }
    }

    [Test]
    public async Task WhatHasNoDayKeepsHavingNone()
    {
        var store = await Store();
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
        await store.Merge([Sent("one", Query("dated", Seen(Monday)), Query("undated", default))], Roomy, Cancel.None);

        await store.Merge(
            [Sent("one", Query("dated", default), Query("undated", Seen(Monday)))],
            Roomy with {KeepFrom = Monday.AddDays(100)},
            Cancel.None);

        await Assert.That(await Told(store)).IsEqualTo(
            """
            2027.1
              Query "dated" no day, 1
              Query "undated" no day, 1

            """);
    }

    [Test]
    public async Task WhatAnUnknownStampSentIsLeftOut()
    {
        var store = await Store();
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);

        await store.Merge(
            [
                Sent("another", Query("q", Seen(Monday), [Filter("a", Seen(Monday))])) with {Incomplete = true},
                Sent("one", Query("q", Seen(Monday)))
            ],
            Roomy,
            Cancel.None);

        await Assert.That(await Told(store)).IsEqualTo(
            """
            2027.1
              Query "q" 2027-01-04 to 2027-01-04, 1

            """);
    }

    [Test]
    public async Task PastTheMostShapesWhatIsNewIsLeftOutAndTheClientMarked()
    {
        var store = await Store();
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
        await store.SaveDescription(Described("two"), "2027.2", Cancel.None);
        var limits = Roomy with {Shapes = 2};
        await store.Merge([Sent("one", Query("a", Seen(Monday)))], limits, Cancel.None);

        await store.Merge(
            [
                Sent("one", Query("a", Seen(Monday)), Query("b", Seen(Monday)), Query("c", Seen(Monday), [Filter("f", Seen(Monday))])),
                // A limit is one client's, and each has its own.
                Sent("two", Query("a", Seen(Monday)), Query("b", Seen(Monday)))
            ],
            limits,
            Cancel.None);

        await Assert.That(await Told(store)).IsEqualTo(
            """
            2027.1, incomplete
              Query "a" 2027-01-04 to 2027-01-04, 2
              Query "b" 2027-01-04 to 2027-01-04, 1
            2027.2
              Query "a" 2027-01-04 to 2027-01-04, 1
              Query "b" 2027-01-04 to 2027-01-04, 1

            """);
    }

    [Test]
    public async Task PastTheMostConditionsWhatIsNewIsLeftOutAndTheClientMarked()
    {
        var store = await Store();
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
        var limits = Roomy with {Conditions = 2};
        await store.Merge([Sent("one", Query("q", Seen(Monday), [Filter("a", Seen(Monday))]))], limits, Cancel.None);

        await store.Merge(
            [
                Sent(
                    "one",
                    Query("q", Seen(Monday), [Filter("a", Seen(Monday)), Filter("b", Seen(Monday)), Filter("c", Seen(Monday))]),
                    // And one query's, so another has its own.
                    Query("r", Seen(Monday), [Filter("b", Seen(Monday)), Filter("c", Seen(Monday))]))
            ],
            limits,
            Cancel.None);

        await Assert.That(await Told(store)).IsEqualTo(
            """
            2027.1, incomplete
              Query "q" 2027-01-04 to 2027-01-04, 2
                "a" 2027-01-04 to 2027-01-04, 2
                "b" 2027-01-04 to 2027-01-04, 1
              Query "r" 2027-01-04 to 2027-01-04, 1
                "b" 2027-01-04 to 2027-01-04, 1
                "c" 2027-01-04 to 2027-01-04, 1

            """);
    }

    [Test]
    public async Task PastTheMostCharactersWhatIsNewIsLeftOutAndTheClientMarked()
    {
        var store = await Store();
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);

        // Each is three characters with its quotes: a query and its filter, then room for one more.
        var limits = Roomy with {Size = 9};
        await store.Merge([Sent("one", Query("q", Seen(Monday), [Filter("a", Seen(Monday))]))], limits, Cancel.None);
        await Assert.That((await store.Read(Cancel.None)).Clients.Single().Incomplete).IsFalse();

        await store.Merge(
            [Sent("one", Query("q", Seen(Monday), [Filter("a", Seen(Monday)), Filter("b", Seen(Monday)), Filter("c", Seen(Monday))]))],
            limits,
            Cancel.None);
        await store.Merge([Sent("one", Query("r", Seen(Monday)))], limits, Cancel.None);

        await Assert.That(await Told(store)).IsEqualTo(
            """
            2027.1, incomplete
              Query "q" 2027-01-04 to 2027-01-04, 2
                "a" 2027-01-04 to 2027-01-04, 2
                "b" 2027-01-04 to 2027-01-04, 1

            """);
    }

    [Test]
    public async Task AClientMarkedIncompleteStaysSo()
    {
        var store = await Store();
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
        await store.Merge([Sent("one") with {Incomplete = true}], Roomy, Cancel.None);
        await store.Merge([Sent("one", Query("q", Seen(Monday)))], Roomy, Cancel.None);

        await Assert.That(await Told(store)).IsEqualTo(
            """
            2027.1, incomplete
              Query "q" 2027-01-04 to 2027-01-04, 1

            """);
    }

    [Test]
    public async Task WhatIsTooOldIsForgotten()
    {
        var store = await Store();
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
        await store.Merge(
            [
                Sent(
                    "one",
                    Query("old", Seen(Monday), [Filter("a", Seen(Monday))]),
                    Query("again", Seen(Monday)),
                    Query("q", Seen(Monday, Monday.AddDays(2), 2), [Filter("old", Seen(Monday)), Filter("new", Seen(Monday.AddDays(2)))]))
            ],
            Roomy,
            Cancel.None);

        // Forgotten after what has arrived is added, so one sent again keeps the day it was first seen.
        await store.Merge(
            [Sent("one", Query("again", Seen(Monday.AddDays(3))))],
            Roomy with {KeepFrom = Monday.AddDays(2)},
            Cancel.None);

        await Assert.That(await Told(store)).IsEqualTo(
            """
            2027.1
              Query "again" 2027-01-04 to 2027-01-07, 2
              Query "q" 2027-01-04 to 2027-01-06, 2
                "new" 2027-01-06 to 2027-01-06, 1

            """);
    }

    // With nothing sent since the last time, which is most nights.
    [Test]
    public async Task ForgettingNeedsNothingToAdd()
    {
        var store = await Store();
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
        await store.Merge([Sent("one", Query("q", Seen(Monday)))], Roomy, Cancel.None);

        await store.Merge([], Roomy with {KeepFrom = Monday.AddDays(1)}, Cancel.None);

        await Assert.That(await Told(store)).IsEqualTo(
            """
            2027.1

            """);
    }

    // Names are a model's, and a projection's are whatever its author typed.
    [Test]
    public async Task WhatWasSentIsReadBackToTheCharacter()
    {
        var store = await Store();
        await store.SaveDescription(Described("one"), "Frühling ❄", Cancel.None);
        string[] names = ["a", "A", "á", "a ", "❄", "𝒳", new('x', 20_000), new('x', 20_001)];
        await store.Merge(
            [Sent("one", [.. names.Select(_ => Query(_, Seen(Monday), [.. names.Select(name => Filter(name, Seen(Monday)))]))])],
            Roomy with {Size = int.MaxValue},
            Cancel.None);

        var client = (await store.Read(Cancel.None)).Clients.Single();
        var expected = names.Select(Text).Order(StringComparer.Ordinal).ToList();
        using (Assert.Multiple())
        {
            await Assert.That(client.Release).IsEqualTo("Frühling ❄");
            await Assert.That(client.Shapes.Select(_ => _.Shape).Order(StringComparer.Ordinal).SequenceEqual(expected)).IsTrue();
            await Assert.That(client.Shapes.All(_ => _.Conditions.Select(condition => condition.Condition).Order(StringComparer.Ordinal).SequenceEqual(expected))).IsTrue();
            await Assert.That(ScryJson.Serialize(client.Description)).IsEqualTo(ScryJson.Serialize(Described("one")));
        }
    }

    protected static ScryIntrospection Described(string stamp) =>
        new(
            ScryIntrospection.CurrentVersion,
            MaxPageSize: 200,
            [new("Region", "Table", "RegionQueryModel")],
            [new("RegionQueryModel", [new("Name", "string", NeedsNullDefault: true, IsNavigation: false)])],
            [])
        {
            SchemaStamp = stamp
        };

    protected static ScryUsageEntries Sent(string stamp, params ScryUsageShape[] shapes) =>
        new(stamp, shapes);

    // What a store holds of a query is some JSON, and a store reads none of it.
    protected static ScryUsageShape Query(string name, ScryUsageSeen seen, IReadOnlyList<ScryUsageCondition>? conditions = null) =>
        new(ScryUsageKind.Query, Text(name), seen)
        {
            Conditions = conditions ?? []
        };

    protected static ScryUsageCondition Filter(string name, ScryUsageSeen seen) =>
        new(Text(name), seen);

    protected static ScryUsageSeen Seen(Date day) =>
        new(day, day, 1);

    protected static ScryUsageSeen Seen(Date first, Date last, long count) =>
        new(first, last, count);

    [return: Json]
    static string Text(string name) =>
        $"\"{name}\"";

    /// <summary>Everything a store holds, in one order.</summary>
    protected static async Task<string> Told(IScryUsageStore store)
    {
        var text = new StringBuilder();
        foreach (var client in (await store.Read(Cancel.None)).Clients)
        {
            text.Append($"{client.Name}{(client.Incomplete ? ", incomplete" : "")}\n");
            foreach (var shape in client.Shapes.OrderBy(_ => _.Kind).ThenBy(_ => _.Shape, StringComparer.Ordinal))
            {
                text.Append($"  {shape.Kind} {shape.Shape} {When(shape.Seen)}{Number("rows", shape.Rows)}{Number("in", shape.InValues)}{Number("nodes", shape.Nodes)}\n");
                foreach (var condition in shape.Conditions.OrderBy(_ => _.Condition, StringComparer.Ordinal))
                {
                    text.Append($"    {condition.Condition} {When(condition.Seen)}\n");
                }
            }
        }

        return text.ToString();
    }

    static string When(ScryUsageSeen seen)
    {
        if (seen is {First: { } first, Last: { } last})
        {
            return $"{first:O} to {last:O}, {seen.Count}";
        }

        return $"no day, {seen.Count}";
    }

    static string Number(string name, int value)
    {
        if (value == 0)
        {
            return "";
        }

        return $", {name} {value}";
    }
}

[InheritsTests]
public class MemoryUsageStoreTests :
    UsageStoreContract
{
    protected override Task<IScryUsageStore> Store() =>
        Task.FromResult<IScryUsageStore>(new ScryMemoryUsageStore());
}
