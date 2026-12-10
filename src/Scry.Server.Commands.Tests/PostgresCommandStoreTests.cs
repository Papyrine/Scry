/// <summary>
/// The PostgreSQL store against the contract every store meets, and the things that are its alone: it
/// stays out of the host's transaction, it never reads past a change still to commit anywhere on the
/// server, and a page never stops inside the rows of one transaction.
/// </summary>
/// <remarks>
/// <para>
/// Needs a server. Set ScryPostgres to a connection string, such as
/// <c>Host=localhost;Username=postgres;Password=root</c> against
/// <c>docker run -d -p 5432:5432 -e POSTGRES_PASSWORD=root postgres:17</c>. Without it the tests skip,
/// except on CI, which starts the runner's PostgreSQL and sets it, so that a step that failed to is
/// a failure rather than a quiet skip.
/// </para>
/// <para>
/// One test at a time: transaction ids are numbered across the whole server, so one test's write
/// still in flight would hold back what another test's change feed reads, and a database per test
/// would not keep them apart. Each test has a schema of its own in one database instead.
/// </para>
/// </remarks>
[InheritsTests]
[NotInParallel(nameof(PostgresCommandStoreTests))]
public class PostgresCommandStoreTests :
    CommandStoreContract
{
    const string database = "scry_tests";
    static Lazy<Task> made = new(Make);
    List<(string Connection, string Schema)> schemas = [];

    protected override async Task<IScryCommandStore> Store()
    {
        var (connection, schema) = await Schema();
        return Store(connection, schema);
    }

    [After(Test)]
    public async Task Drop()
    {
        foreach (var (connectionString, schema) in schemas)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Test]
    public async Task AKeptCommandOutlivesTheHostsTransaction()
    {
        var (connection, schema) = await Schema();
        var store = Store(connection, schema);
        await store.EnsureCreatedAsync();
        var id = Guid.NewGuid();

        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await store.Accept(Command(id, "ann"), Cancel.None);
            // Left without completing: whatever the host did in it is undone.
        }

        await Assert.That(await store.Find(id, "ann", Cancel.None)).IsNotNull();
    }

    [Test]
    public async Task AChangeStillToCommitIsNotReadPast()
    {
        var (connectionString, schema) = await Schema();
        var store = Store(connectionString, schema);
        var held = Guid.NewGuid();
        var free = Guid.NewGuid();
        await store.Accept(Command(held, "ann"), Cancel.None);
        var from = (await store.ChangesSince(null, 10, Cancel.None)).Version;

        // A change that takes its transaction id and does not commit yet, then one after it that does.
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var update = new NpgsqlCommand($"UPDATE \"{schema}\".commands SET pending = true, version = pg_current_xact_id() WHERE id = @id;", connection, transaction))
        {
            update.Parameters.AddWithValue("id", held);
            await update.ExecuteNonQueryAsync();
        }

        await store.Accept(Command(free, "bob"), Cancel.None);
        var during = await store.ChangesSince(from, 10, Cancel.None);
        await transaction.CommitAsync();
        var after = await store.ChangesSince(during.Version, 10, Cancel.None);

        using (Assert.Multiple())
        {
            // Not even the one that committed: it is above a transaction that may yet commit below it.
            await Assert.That(during.Changes).IsEmpty();
            await Assert.That(during.Version).IsEqualTo(from);
            await Assert.That(after.Changes.Select(_ => _.Id)).IsEquivalentTo([held, free], CollectionOrdering.Matching);
        }
    }

    // Transaction ids are the server's, not the database's: a transaction that has written something in
    // another database holds the feed back as one on the table would, until it ends.
    [Test]
    public async Task AWriteAnywhereOnTheServerHoldsTheFeedBackAndLosesNothing()
    {
        var (connection, schema) = await Schema();
        var store = Store(connection, schema);
        var id = Guid.NewGuid();
        var from = (await store.ChangesSince(null, 10, Cancel.None)).Version;

        await using var elsewhere = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(Server())
            {
                Database = "postgres"
            }.ConnectionString);
        await elsewhere.OpenAsync();
        await using var transaction = await elsewhere.BeginTransactionAsync();
        await using (var write = new NpgsqlCommand("SELECT pg_current_xact_id();", elsewhere, transaction))
        {
            // Asking for its id gives the transaction one, as a write would.
            await write.ExecuteScalarAsync();
        }

        await store.Accept(Command(id, "ann"), Cancel.None);
        var during = await store.ChangesSince(from, 10, Cancel.None);
        await transaction.RollbackAsync();
        var after = await store.ChangesSince(during.Version, 10, Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(during.Changes).IsEmpty();
            await Assert.That(after.Changes.Single().Id).IsEqualTo(id);
        }
    }

    // One acknowledgement is one transaction, so its rows share a version: a page of one runs on to
    // all of them, since the next read asks from after that version.
    [Test]
    public async Task APageRunsOnToEveryRowOfItsLastTransaction()
    {
        var (connection, schema) = await Schema();
        var store = Store(connection, schema);
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            await store.Accept(Command(id, "ann"), Cancel.None);
            await store.Finish(id, "done"u8.ToArray(), DateTimeOffset.UnixEpoch, Cancel.None);
        }

        var from = (await store.ChangesSince(null, 10, Cancel.None)).Version;
        await store.Acknowledge("ann", ids, DateTimeOffset.UnixEpoch, Cancel.None);
        var page = await store.ChangesSince(from, 1, Cancel.None);
        var next = await store.ChangesSince(page.Version, 10, Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(page.Changes.Select(_ => _.Id)).IsEquivalentTo(ids);
            await Assert.That(page.Changes.Select(_ => _.Version).Distinct()).Count().IsEqualTo(1);
            await Assert.That(page.Version).IsEqualTo(page.Changes[0].Version);
            await Assert.That(next.Changes).IsEmpty();
        }
    }

    // Two nodes starting at once both make the table, which without the lock in the script can fail
    // in one of them as a duplicate in the catalog.
    [Test]
    public async Task NodesStartingAtOnceMakeTheTableOnce()
    {
        var (connection, schema) = await Schema();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Store(connection, schema).EnsureCreatedAsync())));

        await Assert.That(await Store(connection, schema).Waiting("ann", 10, Cancel.None)).IsEmpty();
    }

    [Test]
    public async Task TheScriptCanBeRunAgain()
    {
        var (connection, schema) = await Schema();
        var store = Store(connection, schema);
        await store.EnsureCreatedAsync();
        await store.Accept(Command(Guid.NewGuid(), "ann"), Cancel.None);

        await store.EnsureCreatedAsync();

        await Assert.That(await store.Waiting("ann", 10, Cancel.None)).Count().IsEqualTo(1);
    }

    [Test]
    public async Task TheStoreRefusesWhatItCannotBeConfiguredWith()
    {
        using (Assert.Multiple())
        {
            await Assert.That(() => new ScryPostgreSqlCommandStore(new())).Throws<ArgumentException>();
            await Assert.That(() => Store("Host=localhost", "a\"; DROP TABLE x; --")).Throws<ArgumentException>();
            await Assert.That(() => Store("Host=localhost", new('a', 64))).Throws<ArgumentException>();
            await Assert.That(() => Store("Host=localhost", new('a', 63))).ThrowsNothing();
        }
    }

    static ScryPostgreSqlCommandStore Store(string connection, string schema) =>
        new(
            new()
            {
                ConnectionString = connection,
                Schema = schema
            });

    // A schema of the test's own, in the tests' database, dropped when the test ends.
    async Task<(string Connection, string Schema)> Schema()
    {
        var server = Server();
        await made.Value;
        var connection = new NpgsqlConnectionStringBuilder(server)
        {
            Database = database
        }.ConnectionString;
        var schema = $"t_{Guid.NewGuid():N}";
        schemas.Add((connection, schema));
        return (connection, schema);
    }

    static string Server()
    {
        var server = Environment.GetEnvironmentVariable("ScryPostgres");
        if (string.IsNullOrEmpty(server))
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            {
                throw new("CI starts the runner's PostgreSQL and sets ScryPostgres, which is not set.");
            }

            Skip.Test("Set the ScryPostgres environment variable to a PostgreSQL connection string to run this.");
        }

        return server!;
    }

    // The tests' database, made once a run where the server has none yet. It is kept between runs:
    // every test drops what it made in it.
    static async Task Make()
    {
        await using var connection = new NpgsqlConnection(Server());
        await connection.OpenAsync();
        await using var exists = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name;", connection);
        exists.Parameters.AddWithValue("name", database);
        if (await exists.ExecuteScalarAsync() is null)
        {
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database};", connection);
            await create.ExecuteNonQueryAsync();
        }
    }
}
