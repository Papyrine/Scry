using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// What <see cref="ScryOptions.MaxListRows"/> and <see cref="ScryOptions.MaxStreamRows"/> refuse and what
/// they leave alone, and that a list or a stream inside its limit is answered as it would be with none.
/// </summary>
public class RowLimitTests
{
    /// <summary>
    /// Every list in the <see cref="WireShapeTests"/> corpus, answered whole and as a stream: held to
    /// exactly the rows it has it is the same bytes as with no limit, and held to one fewer it is refused,
    /// whatever its rows were joined, grouped or deduplicated from. A stream is refused once the rows up to
    /// the limit have been handed on. Either way the database is asked the same.
    /// </summary>
    /// <remarks>
    /// Over a context that throws for a <c>Take</c> with no ordering, as a host that treats EF's warnings
    /// as errors has, so a shape the limit left in no order would fail rather than warn.
    /// </remarks>
    [Test]
    public async Task EveryListIsTheSameAtItsLimitAndRefusedPastIt()
    {
        var spy = new StatementSpy();
        await using var context = Strict(spy);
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
            var (lines, _) = await Lines(unlimited, request, context);
            spy.Take();
            var held = Limited(Math.Max(count, 1));
            try
            {
                if (ScryJson.Serialize(held.Execute(request, context)) != json)
                {
                    wrong.Add($"Differs at its limit of {count}: {query}");
                }

                var asked = spy.Take();
                if (await Written(held, request, context) != json)
                {
                    wrong.Add($"Is written differently at its limit of {count}: {query}");
                }

                spy.Take();
                var (streamed, refusal) = await Lines(held, request, context);
                if (refusal is not null ||
                    !streamed.SequenceEqual(lines))
                {
                    wrong.Add($"Is streamed differently at its limit of {count}: {query}: {refusal}");
                }

                if (!spy.Take().SequenceEqual(asked))
                {
                    wrong.Add($"Is asked for differently as a stream at its limit of {count}: {query}");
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
            var limit = count - 1;
            var past = Limited(limit);
            IReadOnlyList<string> refusing = [];
            foreach (var run in new Func<Task>[]
                     {
                         () => Task.Run(() => past.Execute(request, context)),
                         () => Written(past, request, context)
                     })
            {
                try
                {
                    await run();
                    wrong.Add($"Is answered past its limit of {limit}: {query}");
                }
                catch (Exception exception)
                {
                    if (exception is not ScryValidationException ||
                        exception.Message != Refusal(limit))
                    {
                        wrong.Add($"Is refused otherwise past its limit of {limit}: {query}: {exception.Message}");
                    }
                }

                refusing = spy.Take();
            }

            var (handed, ended) = await Lines(past, request, context);
            if (ended != StreamRefusal(limit))
            {
                wrong.Add($"Is ended otherwise past its limit of {limit}: {query}: {ended}");
            }

            // Whichever of its rows they are, where the query gives no order
            if (handed.Count != limit ||
                handed.Except(lines).Any())
            {
                wrong.Add($"Is not handed on up to its limit of {limit}: {query}");
            }

            if (!spy.Take().SequenceEqual(refusing))
            {
                wrong.Add($"Is asked for differently as a stream past its limit of {limit}: {query}");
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
                processor = limited[limit] = Processor(
                    limit,
                    options =>
                    {
                        Corpus(options);
                        options.MaxStreamRows = limit;
                    });
            }

            return processor;
        }
    }

    /// <summary>
    /// What a list is not: a page, a stream and every query that folds to one value or one row ask the
    /// database exactly what they ask it with no limit set. Nor does a stream's limit change what is asked
    /// for anything but a stream.
    /// </summary>
    [Test]
    public async Task NothingButAListIsLimited()
    {
        var spy = new StatementSpy();
        await using var context = Strict(spy);
        var unlimited = Processor(null, Corpus);
        var limited = Processor(1, Corpus);
        var streams = Processor(
            null,
            options =>
            {
                Corpus(options);
                options.MaxStreamRows = 1;
            });
        var folded = 0;
        foreach (var (query, _, request) in (await WireShapeTests.Groups()).SelectMany(_ => _.Entries))
        {
            IReadOnlyList<string> expected;
            try
            {
                var kind = unlimited.Execute(request, context).Kind;
                expected = spy.Take();
                streams.Execute(request, context);
                await Assert.That(spy.Take()).IsEquivalentTo(expected, CollectionOrdering.Matching).Because($"held to a stream's limit: {query}");
                if (kind == ResultKind.List)
                {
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
                options.MaxStreamRows = 3;
            });
        var request = Source<Holiday>().Select(_ => new NameRow(_.Name)).ToScryRequest();

        using (Assert.Multiple())
        {
            await Assert.That(() => processor.Execute(request, context)).ThrowsExactly<ScryValidationException>().WithMessage(Refusal(3));
            await Assert.That(read).IsEqualTo(4);

            read = 0;
            var (lines, ended) = await Lines(processor, request, context);
            await Assert.That(lines).Count().IsEqualTo(3);
            await Assert.That(ended).IsEqualTo(StreamRefusal(3));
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

    // Nor does a stream's refuse anything below nought, which startup lets through and no count of rows
    // comes to.
    [Test]
    [Arguments(int.MaxValue)]
    [Arguments(-1)]
    [Arguments(int.MinValue)]
    public async Task AStreamsLimitThatNoRowsReachIsNoLimit(int limit)
    {
        var spy = new StatementSpy();
        await using var context = Strict(spy);
        var request = Source<Employee>().Select(_ => new NameRow(_.Name)).ToScryRequest();

        var (expected, _) = await Lines(Processor(null), request, context);
        var asked = spy.Take();
        var (lines, ended) = await Lines(Processor(null, _ => _.MaxStreamRows = limit), request, context);

        using (Assert.Multiple())
        {
            await Assert.That(lines).IsEquivalentTo(expected, CollectionOrdering.Matching);
            await Assert.That(ended).IsNull();
            await Assert.That(spy.Take()).IsEquivalentTo(asked, CollectionOrdering.Matching);
        }
    }

    // Startup lets this through too. It ends at the first row, as it always did, and asks for that one.
    [Test]
    public async Task AStreamsLimitOfNoughtEndsAtTheFirstRow()
    {
        var spy = new StatementSpy();
        await using var context = Strict(spy);
        var request = Source<Employee>().Select(_ => new NameRow(_.Name)).ToScryRequest();

        var (lines, ended) = await Lines(Processor(null, _ => _.MaxStreamRows = 0), request, context);

        using (Assert.Multiple())
        {
            await Assert.That(lines).IsEmpty();
            await Assert.That(ended).IsEqualTo(StreamRefusal(0));
            await Assert.That(spy.Take().Single()).Contains("TOP(@Value)").And.EndsWith("[@Value=1]");
        }
    }

    [Test]
    public async Task NoLimitIsTheDefault()
    {
        var options = new ScryOptions(typeof(TestContext));

        await Assert.That(options.MaxListRows).IsNull();
        await Assert.That(options.MaxStreamRows).IsNull();
    }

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

    static string StreamRefusal(int limit) =>
        $"The query returned more than the maximum of {limit} streamed rows.";

    // The path both transports take a stream by, where each row arrives as the line it is sent as
    static async Task<(List<string> Lines, string? Ended)> Lines(ScryProcessor processor, QueryRequest request, DbContext context)
    {
        var (_, _, rows) = await processor.StreamBufferedAsync(
            request,
            context,
            EmptyServiceProvider.Instance,
            new HeaderDictionary(),
            new HeaderDictionary());
        var lines = new List<string>();
        try
        {
            await foreach (var row in rows)
            {
                lines.Add(Encoding.UTF8.GetString(row.Span));
            }
        }
        catch (ScryValidationException exception)
        {
            return (lines, exception.Message);
        }

        return (lines, null);
    }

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
