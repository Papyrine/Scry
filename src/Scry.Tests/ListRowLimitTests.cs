using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// What <see cref="ScryOptions.MaxListRows"/> refuses and what it leaves alone, and that a list inside it
/// is answered as it would be with no limit set.
/// </summary>
public class ListRowLimitTests
{
    /// <summary>
    /// Every list in the <see cref="WireShapeTests"/> corpus: held to exactly the rows it has it is the
    /// same bytes as with no limit, and held to one fewer it is refused, whatever its rows were joined,
    /// grouped or deduplicated from.
    /// </summary>
    /// <remarks>
    /// Over a context that throws for a <c>Take</c> with no ordering, as a host that treats EF's warnings
    /// as errors has, so a shape the limit left in no order would fail rather than warn.
    /// </remarks>
    [Test]
    public async Task EveryListIsTheSameAtItsLimitAndRefusedPastIt()
    {
        await using var context = Strict();
        var unlimited = Processor(null, Corpus);
        var limited = new Dictionary<int, ScryProcessor>();
        var wrong = new List<string>();
        var refused = 0;
        foreach (var (query, _, request) in (await WireShapeTests.Groups()).SelectMany(_ => _.Entries))
        {
            QueryResponse expected;
            try
            {
                expected = unlimited.Execute(request, context);
            }
            catch (Exception)
            {
                // A shape the server refuses, or that faults on the seeded rows
                continue;
            }

            if (expected.Kind != ResultKind.List)
            {
                continue;
            }

            var count = expected.Payload.GetArrayLength();
            var json = ScryJson.Serialize(expected);
            var held = Limited(Math.Max(count, 1));
            try
            {
                if (ScryJson.Serialize(held.Execute(request, context)) != json)
                {
                    wrong.Add($"Differs at its limit of {count}: {query}");
                }

                if (await Written(held, request, context) != json)
                {
                    wrong.Add($"Is written differently at its limit of {count}: {query}");
                }
            }
            catch (Exception exception)
            {
                wrong.Add($"Fails at its limit of {count}: {query}: {exception.Message}");
            }

            if (count < 2)
            {
                continue;
            }

            refused++;
            var past = Limited(count - 1);
            foreach (var run in new Func<Task>[]
                     {
                         () => Task.Run(() => past.Execute(request, context)),
                         () => Written(past, request, context)
                     })
            {
                try
                {
                    await run();
                    wrong.Add($"Is answered past its limit of {count - 1}: {query}");
                }
                catch (Exception exception)
                {
                    if (exception is not ScryValidationException ||
                        exception.Message != Refusal(count - 1))
                    {
                        wrong.Add($"Is refused otherwise past its limit of {count - 1}: {query}: {exception.Message}");
                    }
                }
            }
        }

        using (Assert.Multiple())
        {
            await Assert.That(wrong).IsEmpty();
            await Assert.That(refused).IsGreaterThan(50).Because("the corpus is here to have a shape of every kind refused");
        }

        ScryProcessor Limited(int limit)
        {
            if (!limited.TryGetValue(limit, out var processor))
            {
                processor = limited[limit] = Processor(limit, Corpus);
            }

            return processor;
        }
    }

    /// <summary>
    /// What a list is not: a page, a stream and every query that folds to one value or one row ask the
    /// database exactly what they ask it with no limit set.
    /// </summary>
    [Test]
    public async Task NothingButAListIsLimited()
    {
        var spy = new StatementSpy();
        await using var context = Strict(spy);
        var unlimited = Processor(null, Corpus);
        var limited = Processor(1, Corpus);
        var folded = 0;
        foreach (var (query, _, request) in (await WireShapeTests.Groups()).SelectMany(_ => _.Entries))
        {
            try
            {
                if (unlimited.Execute(request, context).Kind == ResultKind.List)
                {
                    spy.Statements.Clear();
                    await Read(unlimited.Stream(request, context).Rows);
                    var unlimitedStream = spy.Take();
                    await Read(limited.Stream(request, context).Rows);
                    await Assert.That(spy.Take()).IsEquivalentTo(unlimitedStream, CollectionOrdering.Matching).Because($"streamed: {query}");
                    continue;
                }
            }
            catch (Exception exception) when (exception is not TUnit.Assertions.Exceptions.AssertionException)
            {
                // A shape the server refuses, or that faults on the seeded rows
                spy.Statements.Clear();
                continue;
            }

            folded++;
            var expected = spy.Take();
            limited.Execute(request, context);
            await Assert.That(spy.Take()).IsEquivalentTo(expected, CollectionOrdering.Matching).Because(query);
        }

        await Assert.That(folded).IsGreaterThan(10);
    }

    // No order is asked for that the query did not ask for, and EF is told so: a Take with no ordering is
    // one it warns of.
    [Test]
    public Task AListInNoOrderIsAskedForOneMore() =>
        Verify(Sql(3, Source<Employee>().Select(_ => new NameRow(_.Name))))
            .Snapshot(
                """
                DECLARE @Value int = 4;

                SELECT TOP(@Value) [e].[Name]
                FROM [Employees] AS [e]
                ORDER BY (SELECT 1)
                """);

    // Another database's spelling of the same. Nothing is run, so none is needed.
    [Test]
    public Task AnotherDatabaseIsAskedForOneMoreToo()
    {
        using var context = new TestContext(
            new DbContextOptionsBuilder<TestContext>()
                .UseNpgsql("Host=unused")
                .ConfigureWarnings(_ => _.Throw(CoreEventId.RowLimitingOperationWithoutOrderByWarning))
                .Options);
        using var services = new ServiceCollection().BuildServiceProvider();
        var request = Source<Employee>().Select(_ => new NameRow(_.Name)).ToScryRequest();

        return Verify(Processor(3).ToQueryString(request, context, services))
            .Snapshot(
                """
                -- @Value='4'
                SELECT e."Name"
                FROM "Employees" AS e
                ORDER BY (SELECT 1)
                LIMIT @Value
                """);
    }

    [Test]
    public Task AnOrderedListKeepsItsOrder() =>
        Verify(Sql(3, Source<Employee>().OrderBy(_ => _.Name).Select(_ => new NameRow(_.Name))))
            .Snapshot(
                """
                DECLARE @Value int = 4;

                SELECT TOP(@Value) [e].[Name]
                FROM [Employees] AS [e]
                ORDER BY [e].[Name]
                """);

    // What is counted is the groups, and not the rows they were made from
    [Test]
    public Task GroupsAreWhatIsCounted() =>
        Verify(Sql(3, Source<Order>().GroupBy(_ => _.Region).Select(_ => new {_.Key, Total = _.Sum(order => order.Amount)})))
            .Snapshot(
                """
                DECLARE @Value int = 4;

                SELECT TOP(@Value) [o].[Region], COALESCE(SUM([o].[Amount]), 0.0)
                FROM [Orders] AS [o]
                GROUP BY [o].[Region]
                ORDER BY (SELECT 1)
                """);

    [Test]
    public Task DistinctRowsAreWhatIsCounted() =>
        Verify(Sql(3, Source<Employee>().Select(_ => new {_.Status}).Distinct()))
            .Snapshot(
                """
                DECLARE @Value int = 4;

                SELECT TOP(@Value) [e0].[Status]
                FROM (
                    SELECT DISTINCT [e].[Status]
                    FROM [Employees] AS [e]
                ) AS [e0]
                ORDER BY (SELECT 1)
                """);

    // The limit is on the orders, whose lines are values of theirs
    [Test]
    public Task TheRowsAProjectedCollectionHangsOffAreWhatIsCounted() =>
        Verify(Sql(3, Source<Order>().Select(_ => new {_.Region, Skus = _.Lines.Select(line => line.Sku).ToList()})))
            .Snapshot(
                """
                DECLARE @Value int = 4;

                SELECT [o1].[Region], [o1].[Id], [o0].[Sku], [o0].[Id]
                FROM (
                    SELECT TOP(@Value) [o].[Region], [o].[Id], 1 AS [c]
                    FROM [Orders] AS [o]
                    ORDER BY (SELECT 1)
                ) AS [o1]
                LEFT JOIN [OrderLines] AS [o0] ON [o1].[Id] = [o0].[OrderId]
                ORDER BY [o1].[c], [o1].[Id]
                """);

    [Test]
    public Task ATakePastTheLimitIsHeldToIt() =>
        Verify(Sql(3, Source<Employee>().OrderBy(_ => _.Name).Take(10).Select(_ => new NameRow(_.Name))))
            .Snapshot(
                """
                DECLARE @Value int = 10;
                DECLARE @Value1 int = 4;

                SELECT TOP(LEAST(@Value, @Value1)) [e].[Name]
                FROM [Employees] AS [e]
                ORDER BY [e].[Name]
                """);

    [Test]
    public async Task ATakeInsideTheLimitIsLeftAlone()
    {
        IQueryable<object>[] inside =
        [
            Source<Employee>().OrderBy(_ => _.Name).Take(3).Select(_ => new NameRow(_.Name)),
            Source<Employee>().OrderBy(_ => _.Name).Take(10).Take(2).Select(_ => new NameRow(_.Name)),
            Source<Employee>().OrderBy(_ => _.Name).Take(2).Where(_ => _.Active).Select(_ => new NameRow(_.Name)),
            Source<Employee>().OrderBy(_ => _.Name).Take(3).Select(_ => new {_.Status}).Distinct(),
            Source<Order>().OrderBy(_ => _.Id).Take(3).GroupBy(_ => _.Region).Select(_ => new {_.Key, Count = _.Count()})
        ];

        using (Assert.Multiple())
        {
            foreach (var query in inside)
            {
                await Assert.That(Sql(3, query)).IsEqualTo(Sql(null, query));
            }
        }
    }

    // A Take ahead of what adds rows says nothing of how many come out
    [Test]
    public async Task ATakeThatIsNotTheLastWordOnTheRowsIsNotCounted()
    {
        IQueryable<object>[] past =
        [
            Source<Order>().OrderBy(_ => _.Id).Take(2).SelectMany(_ => _.Lines).Select(_ => new {_.Sku}),
            Source<Order>().OrderBy(_ => _.Id).Take(2).Join(Source<Order>(), _ => _.Grade, _ => _.Grade, (outer, inner) => new {outer.Code, inner.Amount}),
            Source<Order>().OrderBy(_ => _.Id).Take(2).Select(_ => new {_.Code}).Concat(Source<Order>().Select(_ => new {_.Code}))
        ];

        await using var context = Strict();
        var processor = Processor(2);
        using (Assert.Multiple())
        {
            foreach (var query in past)
            {
                await Assert.That(() => processor.Execute(query.ToScryRequest(), context))
                    .ThrowsExactly<ScryValidationException>()
                    .WithMessage(Refusal(2));
            }
        }
    }

    /// <summary>
    /// Asked for more than the limit, a query is refused for the rows there are and not for the asking: a
    /// <c>Take</c> is held to <see cref="ScryOptions.MaxPageSize"/>, as it was.
    /// </summary>
    [Test]
    public async Task ATakePastTheLimitIsAnsweredWhereTheRowsAreFewer()
    {
        await using var context = Strict();
        var request = Source<Employee>().OrderBy(_ => _.Name).Take(50).Select(_ => new NameRow(_.Name)).ToScryRequest();

        await Assert.That(Processor(4).Execute(request, context).Payload.GetArrayLength()).IsEqualTo(4);
    }

    /// <summary>
    /// An order the query gave before something that loses it. EF drops the ordering there, so a limit
    /// that took the query for an ordered one would leave its <c>Take</c> with none.
    /// </summary>
    [Test]
    public async Task AnOrderLostAlongTheWayIsNotCountedOn()
    {
        IQueryable<object>[] lost =
        [
            Source<Employee>().OrderBy(_ => _.Name).Select(_ => new {_.Status}).Distinct(),
            Source<Order>().OrderBy(_ => _.Code).GroupBy(_ => _.Region).Select(_ => new {_.Key, Count = _.Count()}),
            Source<Order>().OrderBy(_ => _.Code).Select(_ => new {_.Code}).Concat(Source<Order>().Select(_ => new {_.Code})),
            Source<Order>().OrderBy(_ => _.Code).Select(_ => new {_.Code}).Union(Source<Order>().Select(_ => new {_.Code})),
            Source<Order>().OrderBy(_ => _.Code).SelectMany(_ => _.Lines).Select(_ => new {_.Sku}),
            Source<Order>().OrderBy(_ => _.Code).Join(Source<Order>(), _ => _.Region, _ => _.Region, (outer, inner) => new {outer.Code, inner.Amount}),
            Source<Order>().OrderBy(_ => _.Code).LeftJoin(Source<Order>(), _ => _.Region, _ => _.Region, (outer, inner) => new {outer.Code, inner!.Amount}),
            Source<Order>().OrderBy(_ => _.Code).RightJoin(Source<Order>(), _ => _.Region, _ => _.Region, (outer, inner) => new {outer!.Code, inner.Amount}),
            Source<Department>().OrderBy(_ => _.Name).GroupJoin(Source<Employee>(), _ => _.Id, _ => _.DepartmentId, (department, employees) => new {department.Name, Size = employees.Count()}),
            Source<Order>().OrderBy(_ => _.Code).Skip(1).Select(_ => new {_.Region}).Distinct()
        ];

        await using var context = Strict();
        var processor = Processor(100);
        using (Assert.Multiple())
        {
            foreach (var query in lost)
            {
                var request = query.ToScryRequest();
                var expected = ScryJson.Serialize(SharedProcessor.Instance.Execute(request, context));
                await Assert.That(ScryJson.Serialize(processor.Execute(request, context))).IsEqualTo(expected).Because(ScryJson.Serialize(request));
            }
        }
    }

    // A host's own ordering, which a query that gives none is answered in, and which a second would replace
    [Test]
    public async Task AnOrderARowPolicyGaveIsKept()
    {
        await using var context = Strict();
        var processor = Processor(3, _ => _.AddPolicy<Employee, ByNameBackward>());

        var rows = processor.Execute(Source<Employee>().Where(_ => _.Name != "Carol").Select(_ => new NameRow(_.Name)).ToScryRequest(), context);

        await Assert.That(rows.Payload.GetRawText()).IsEqualTo("""[{"name":"Bob"},{"name":"Alice"},{"name":"Aaron"}]""");
    }

    // The rows of a source in memory are never asked for past the one that refuses them, so one that has
    // no end to it is refused like any other.
    [Test]
    public async Task ASourceInMemoryIsReadNoFurtherThanOnePastTheLimit()
    {
        var read = 0;
        await using var context = Strict();
        var processor = ScryProcessor.Create<TestContext>(
            options =>
            {
                options.AddPocoSource(_ => Endless());
                options.MaxListRows = 3;
            });
        var request = Source<Holiday>().Select(_ => new NameRow(_.Name)).ToScryRequest();

        using (Assert.Multiple())
        {
            await Assert.That(() => processor.Execute(request, context)).ThrowsExactly<ScryValidationException>().WithMessage(Refusal(3));
            await Assert.That(read).IsEqualTo(4);
        }

        IEnumerable<Holiday> Endless()
        {
            while (true)
            {
                read++;
                yield return new()
                {
                    Name = "Another"
                };
            }
            // ReSharper disable once IteratorNeverReturns
        }
    }

    /// <summary>
    /// The one row past the limit is read and nothing behind it, which is what has the refusal cost no
    /// more than the largest list that is answered.
    /// </summary>
    [Test]
    public async Task TheDatabaseSendsOneRowPastTheLimit()
    {
        var spy = new StatementSpy();
        await using var context = Strict(spy);
        var request = Source<Employee>().Select(_ => new NameRow(_.Name)).ToScryRequest();

        Assert.ThrowsExactly<ScryValidationException>(() => Processor(2).Execute(request, context));

        // Of four
        await Assert.That(spy.Read).IsEqualTo(3);
    }

    // There is no number past it to ask for, and it refuses nothing
    [Test]
    public async Task TheLargestLimitThereIsIsNoLimit()
    {
        var query = Source<Employee>().Select(_ => new NameRow(_.Name));

        await Assert.That(Sql(int.MaxValue, query)).IsEqualTo(Sql(null, query));
    }

    [Test]
    public async Task NoLimitIsTheDefault() =>
        await Assert.That(new ScryOptions(typeof(TestContext)).MaxListRows).IsNull();

    [Test]
    [Arguments(0)]
    [Arguments(-1)]
    public async Task ALimitBelowOneIsRefusedAtStartup(int limit)
    {
        var exception = Assert.Throws<Exception>(() => Processor(limit));

        await Assert.That(exception.Message).Contains($"ScryOptions.{nameof(ScryOptions.MaxListRows)} ");
    }

    [Test]
    public async Task ALimitOfOneIsAccepted() =>
        await Assert.That(() => Processor(1)).ThrowsNothing();

    sealed class ByNameBackward :
        IReturnablePolicy<Employee>
    {
        public IQueryable<Employee> Filter(IQueryable<Employee> source, ScryPolicyContext context) =>
            source.OrderByDescending(_ => _.Name);
    }

    record NameRow(string Name);

    // One client, since a query reads every source it names from the one
    static ScryClient client = new((_, _) => throw new("Nothing here is sent"));

    static IQueryable<T> Source<T>() =>
        client.Source<T>(typeof(T).Name);

    static string Sql(int? limit, IQueryable<object> query)
    {
        using var context = Strict();
        using var services = new ServiceCollection().BuildServiceProvider();
        return Processor(limit).ToQueryString(query.ToScryRequest(), context, services);
    }

    static async Task Read(IAsyncEnumerable<Dictionary<string, object?>> rows)
    {
        await foreach (var _ in rows)
        {
        }
    }

    static string Refusal(int limit) =>
        $"The query returned more than the maximum of {limit} rows in one list. Ask for fewer rows, or page it.";

    // The path every transport takes, where the rows are written as they are read
    [return: Json]
    static async Task<string> Written(ScryProcessor processor, QueryRequest request, DbContext context)
    {
        using var output = new PooledBufferWriter();
        await using var services = new ServiceCollection().BuildServiceProvider();
        await processor.TryExecuteBufferedAsync(
            request,
            context,
            services,
            new HeaderDictionary(),
            new HeaderDictionary(),
            output);
        return Encoding.UTF8.GetString(output.WrittenMemory.Span);
    }

    static void Corpus(ScryOptions options)
    {
        options.CaseSensitiveCollation = "Latin1_General_CS_AS";
        options.CaseInsensitiveCollation = "Latin1_General_CI_AS";
        options.AllowIgnoringQueryFilters();
    }

    static ScryProcessor Processor(int? limit, Action<ScryOptions>? configure = null) =>
        ScryProcessor.Create<TestContext>(
            options =>
            {
                options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                options.MaxListRows = limit;
                configure?.Invoke(options);
            });

    static TestContext Strict(params IInterceptor[] interceptors)
    {
        using var seeded = TestContext.CreateSeeded();
        return new(
            new DbContextOptionsBuilder<TestContext>()
                .UseSqlServer(seeded.Database.GetConnectionString())
                .ConfigureWarnings(_ => _.Throw(CoreEventId.RowLimitingOperationWithoutOrderByWarning))
                .AddInterceptors(interceptors)
                .Options);
    }

    // Each statement with the values it was sent with, and how many rows the last one was read for
    sealed class StatementSpy :
        DbCommandInterceptor
    {
        public List<string> Statements { get; } = [];

        public int Read { get; private set; }

        public IReadOnlyList<string> Take()
        {
            var taken = Statements.ToList();
            Statements.Clear();
            return taken;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Keep(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, Cancel cancellationToken = default)
        {
            Keep(command);
            return new(result);
        }

        public override InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
        {
            Read = eventData.ReadCount;
            return result;
        }

        void Keep(DbCommand command)
        {
            var values = command.Parameters
                .Cast<DbParameter>()
                .Select(_ => $"{_.ParameterName}={_.Value}");
            Statements.Add($"{command.CommandText} [{string.Join(", ", values)}]");
        }
    }
}
