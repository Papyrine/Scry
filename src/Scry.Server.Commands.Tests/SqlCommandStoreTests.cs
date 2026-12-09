/// <summary>
/// The SQL Server store against the contract every store meets, and the two things that are its
/// alone: it stays out of the host's transaction, and it never reads past a change still to commit.
/// </summary>
[InheritsTests]
public class SqlCommandStoreTests :
    CommandStoreContract
{
    // A database of the tests' own, holding nothing: the store makes the one table it needs.
    static SqlInstance<MailboxContext> instance = new(
        constructInstance: _ => new(_.Options),
        buildTemplate: _ => _.Database.EnsureCreatedAsync());

    List<SqlDatabase<MailboxContext>> databases = [];

    protected override async Task<IScryCommandStore> Store() =>
        Store(await Database());

    // A database per test, under a name of its own since the contract's tests all ask from one place,
    // and dropped when the test ends.
    async Task<SqlDatabase<MailboxContext>> Database()
    {
        var database = await instance.Build(testFile: nameof(SqlCommandStoreTests), databaseSuffix: Guid.NewGuid().ToString("N"));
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

    static ScrySqlServerCommandStore Store(SqlDatabase<MailboxContext> database) =>
        new(
            new()
            {
                ConnectionString = database.ConnectionString
            });

    [Test]
    public async Task AKeptCommandOutlivesTheHostsTransaction()
    {
        var database = await Database();
        var store = Store(database);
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
        var database = await Database();
        var store = Store(database);
        var held = Guid.NewGuid();
        var free = Guid.NewGuid();
        await store.Accept(Command(held, "ann"), Cancel.None);
        var from = (await store.ChangesSince(null, 10, Cancel.None)).Version;

        // A change that takes its version and does not commit yet, then one after it that does.
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction) await connection.BeginTransactionAsync();
        await using (var update = new SqlCommand("UPDATE [scry].[Commands] SET [Pending] = 1 WHERE [Id] = @id", connection, transaction))
        {
            update.Parameters.AddWithValue("@id", held);
            await update.ExecuteNonQueryAsync();
        }

        await store.Accept(Command(free, "bob"), Cancel.None);
        var during = await store.ChangesSince(from, 10, Cancel.None);
        await transaction.CommitAsync();
        var after = await store.ChangesSince(during.Version, 10, Cancel.None);

        using (Assert.Multiple())
        {
            // Not even the one that committed: it is above a version that may yet appear below it.
            await Assert.That(during.Changes).IsEmpty();
            await Assert.That(during.Version).IsEqualTo(from);
            await Assert.That(after.Changes.Select(_ => _.Id)).IsEquivalentTo([held, free], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task TheScriptCanBeRunAgain()
    {
        var database = await Database();
        var store = Store(database);
        await store.EnsureCreatedAsync();
        await store.Accept(Command(Guid.NewGuid(), "ann"), Cancel.None);

        await store.EnsureCreatedAsync();

        await Assert.That(await store.Waiting("ann", 10, Cancel.None)).Count().IsEqualTo(1);
    }

    [Test]
    public async Task TheStoreRefusesWhatItCannotBeConfiguredWith()
    {
        await Assert.That(() => new ScrySqlServerCommandStore(new())).Throws<ArgumentException>();
        await Assert.That(
                () => new ScrySqlServerCommandStore(
                    new()
                    {
                        ConnectionString = "Server=.",
                        Schema = "a]; DROP TABLE x; --"
                    }))
            .Throws<ArgumentException>();
    }
}

sealed class MailboxContext(DbContextOptions options) :
    DbContext(options);
