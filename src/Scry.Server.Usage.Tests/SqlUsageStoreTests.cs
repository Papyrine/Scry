/// <summary>
/// The SQL Server store against the contract every store meets, and what is its alone: several nodes
/// write to it at once, and its tables are a deployment's to make.
/// </summary>
[InheritsTests]
public class SqlUsageStoreTests :
    UsageStoreContract
{
    // A database of the tests' own, holding nothing: the store makes the tables it needs.
    static SqlInstance<UsageContext> instance = new(
        constructInstance: _ => new(_.Options),
        buildTemplate: _ => _.Database.EnsureCreatedAsync());

    List<SqlDatabase<UsageContext>> databases = [];

    protected override async Task<IScryUsageStore> Store() =>
        Store(await Database());

    // A database per test, under a name of its own since the contract's tests all ask from one place,
    // and dropped when the test ends.
    async Task<SqlDatabase<UsageContext>> Database()
    {
        var database = await instance.Build(testFile: nameof(SqlUsageStoreTests), databaseSuffix: Guid.NewGuid().ToString("N"));
        databases.Add(database);
        return database;
    }

    [After(Test)]
    public async Task Drop()
    {
        foreach (var database in databases)
        {
            await database.Delete();
        }
    }

    static ScrySqlServerUsageStore Store(SqlDatabase<UsageContext> database, Action<ScrySqlServerUsageOptions>? configure = null)
    {
        var options = new ScrySqlServerUsageOptions
        {
            ConnectionString = database.ConnectionString
        };
        configure?.Invoke(options);
        return new(options);
    }

    static async Task Run(SqlDatabase<UsageContext> database, string statement)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync();
    }

    // Every node starts at once, makes the tables, describes the same model, and writes what its own
    // clients sent: the count has to be all of theirs, and the limit one that is held between them.
    [Test]
    public async Task NodesThatWriteAtOnceLoseNothing()
    {
        const int nodes = 8;
        const int writes = 5;
        var database = await Database();
        var limits = Roomy with {Shapes = 10};

        await Task.WhenAll(
            Enumerable
                .Range(0, nodes)
                .Select(async node =>
                {
                    var store = Store(database);
                    await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
                    for (var write = 0; write < writes; write++)
                    {
                        await store.Merge(
                            [Sent("one", Query("shared", Seen(Monday), [Filter("f", Seen(Monday))]), Query($"own {node} {write}", Seen(Monday)))],
                            limits,
                            Cancel.None);
                    }
                }));

        var client = (await Store(database).Read(Cancel.None)).Clients.Single();
        var shared = client.Shapes.Single(_ => _.Shape == "\"shared\"");
        using (Assert.Multiple())
        {
            await Assert.That(shared.Seen.Count).IsEqualTo(nodes * writes);
            await Assert.That(shared.Conditions.Single().Seen.Count).IsEqualTo(nodes * writes);
            await Assert.That(client.Shapes.Count).IsEqualTo(10);
            await Assert.That(client.Incomplete).IsTrue();
        }
    }

    // A few hundred writes of whatever comes, in days and counts of every sort, and the two stores are
    // asked what they hold.
    [Test]
    public async Task ItHoldsWhatTheOneInMemoryHolds()
    {
        var random = new Random(20270104);
        var memory = new ScryMemoryUsageStore();
        var store = Store(await Database());
        foreach (var stamp in (string[]) ["one", "two", "three"])
        {
            await memory.SaveDescription(Described(stamp), stamp, Cancel.None);
            await store.SaveDescription(Described(stamp), stamp, Cancel.None);
        }

        ScryUsageSeen Sometime()
        {
            if (random.Next(20) == 0)
            {
                return new(null, null, random.Next(5));
            }

            var first = Monday.AddDays(random.Next(200));
            return new(first, first.AddDays(random.Next(20)), random.Next(5));
        }

        List<T> Some<T>(int most, Func<int, T> make) =>
            [.. Enumerable.Range(0, most).Where(_ => random.Next(2) == 0).Select(make)];

        for (var write = 0; write < 200; write++)
        {
            List<ScryUsageEntries> entries =
            [
                .. ((string[]) ["one", "two", "three", "unknown"])
                    .Where(_ => random.Next(3) > 0)
                    .Select(stamp => new ScryUsageEntries(
                        stamp,
                        Some(
                            8,
                            index => Query($"q{index}", Sometime(), Some(5, filter => Filter($"f{filter}", Sometime()))) with
                            {
                                Rows = random.Next(200),
                                InValues = random.Next(50),
                                Nodes = random.Next(40)
                            })))
            ];
            var limits = Roomy with {KeepFrom = Monday.AddDays(write - 50)};
            await memory.Merge(entries, limits, Cancel.None);
            await store.Merge(entries, limits, Cancel.None);
        }

        var held = await Told(memory);
        await Assert.That(held.Length).IsGreaterThan(1_000);
        await Assert.That(await Told(store)).IsEqualTo(held);
    }

    [Test]
    public async Task WhatIsWrittenOutlivesTheHostsTransaction()
    {
        var database = await Database();
        var store = Store(database);
        await store.EnsureCreatedAsync();

        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
            await store.Merge([Sent("one", Query("q", Seen(Monday)))], Roomy, Cancel.None);

            // Left without completing: whatever the host did in it is undone.
        }

        await Assert.That((await store.Read(Cancel.None)).Clients.Single().Shapes).Count().IsEqualTo(1);
    }

    [Test]
    public async Task ADeploymentMakesTheTablesItself()
    {
        var database = await Database();
        var store = Store(
            database,
            _ =>
            {
                _.Schema = "usage";
                _.CreateTables = false;
            });
        await Assert.That(() => store.Read(Cancel.None)).Throws<SqlException>();

        await Run(database, store.Script);
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);

        // And running it again, as every deployment after the first does, changes nothing.
        await Run(database, store.Script);
        await Assert.That((await store.Read(Cancel.None)).Clients).Count().IsEqualTo(1);
    }

    [Test]
    public async Task ARowDeletedByHandTakesEverythingOfItsClient()
    {
        var database = await Database();
        var store = Store(database);
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);
        await store.SaveDescription(Described("two"), "2027.2", Cancel.None);
        await store.Merge(
            [
                Sent("one", Query("q", Seen(Monday), [Filter("a", Seen(Monday))])),
                Sent("two", Query("q", Seen(Monday), [Filter("a", Seen(Monday))]))
            ],
            Roomy,
            Cancel.None);

        await Run(database, "DELETE FROM [scry].[UsageClients] WHERE [Release] = N'2027.1';");

        await Assert.That(await Told(store)).IsEqualTo(
            """
            2027.2
              Query "q" 2027-01-04 to 2027-01-04, 1
                "a" 2027-01-04 to 2027-01-04, 1

            """);
    }

    [Test]
    public async Task AWriteThatAnotherNodeHoldsUpSaysSoAndChangesNothing()
    {
        var database = await Database();
        var store = Store(database, _ => _.CommandTimeout = TimeSpan.FromSeconds(4));
        await store.SaveDescription(Described("one"), "2027.1", Cancel.None);

        await using (var connection = new SqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var transaction = (SqlTransaction) await connection.BeginTransactionAsync();
            await using (var hold = new SqlCommand("EXEC sp_getapplock @Resource = N'Scry.Usage.scry', @LockMode = N'Exclusive', @LockOwner = N'Transaction';", connection, transaction))
            {
                await hold.ExecuteNonQueryAsync();
            }

            await Assert.That(() => store.Merge([Sent("one", Query("q", Seen(Monday)))], Roomy, Cancel.None))
                .Throws<SqlException>()
                .WithMessage("Another node is writing client usage, and did not finish.");
        }

        await Assert.That((await store.Read(Cancel.None)).Clients.Single().Shapes).IsEmpty();
    }

    [Test]
    [Arguments("", "scry", 60, "ScrySqlServerUsageOptions.ConnectionString names the database client usage is kept in, and is empty.")]
    [Arguments("Server=x", "a]b", 60, "ScrySqlServerUsageOptions.Schema 'a]b' is not a name made of letters, digits and underscores.")]
    [Arguments("Server=x", "scry", 0, "ScrySqlServerUsageOptions.CommandTimeout is how long a statement may take, and has to be more than zero.")]
    public async Task AnOptionThatCannotBeIsRefusedAtTheStart(string connection, string schema, int seconds, string message) =>
        await Assert.That(() => new ScryOptions(typeof(UsageContext)).UseSqlServerClientUsage(
                connection,
                _ =>
                {
                    _.Schema = schema;
                    _.CommandTimeout = TimeSpan.FromSeconds(seconds);
                }))
            .Throws<ArgumentException>()
            .WithMessage(message);
}

sealed class UsageContext(DbContextOptions options) :
    DbContext(options);
