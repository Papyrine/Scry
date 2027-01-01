using Brindle.Model;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// A real SQL Server database per test server, cloned from a template that is built once: the
/// migrations, then the small seed at a fixed clock. So a test reads the schema production has, and
/// the rows it reads are the same rows on every machine and every run.
/// </summary>
static class TestDatabase
{
    // An instance per test project, named for it: this file is compiled into both. Two processes
    // building a template for one context on one instance each rebuild it under the other, and
    // dotnet test runs the two projects at once.
    // begin-snippet: brindleTestDatabase
    static readonly SqlInstance<ClaimsContext> instance = new(
        constructInstance: _ => new(_.Options),
        buildTemplate: async context =>
        {
            await Migrate.Run(context);
            await Seed.Run(context, Seed.ReferenceTime, SeedSize.Tests);

            // As the migrator does: the key a sign-in is protected with is in the database before
            // anything that signs anyone in is started on it.
            Brindle.Server.SigningKeys.EnsureFirst(context.Database.GetConnectionString()!);

            // Last, because every table was filled after its statistics were made, and EfLocalDb
            // builds a template in which nothing brings them up to date afterwards. Left describing
            // empty tables, they had SQL Server recompile a statement again and again wherever
            // several were first run at the same moment, which a suite does all the time: statements
            // of a few milliseconds ran into their thirty second timeout. A clone is the template's
            // files, so this is done once and is true of every database built from it.
            //
            // Before it, statistics on every column that has none. SQL Server otherwise makes them
            // the first time a query filters on a column, and making them is a write: the log moves,
            // and with it the tag every cached answer was given, once for each column, in each
            // clone. A production database does this too, in its first minutes and never again.
            await context.Database.ExecuteSqlRawAsync("exec sp_createstats @fullscan = 'fullscan'");
            await context.Database.ExecuteSqlRawAsync("exec sp_updatestats");
        },
        storage: Storage.FromSuffix<ClaimsContext>(typeof(TestDatabase).Assembly.GetName().Name!.Replace(".", "", StringComparison.Ordinal)),
        timestamp: Built(),
        sqlOptionsBuilder: _ => _.MigrationsAssembly(typeof(Seed).Assembly.GetName().Name));

    // A database cloned from the template is the one thing that says the template is there.
    static readonly Lazy<Task> templateBuilt = new(
        async () =>
        {
            await using var database = await instance.Build("TemplateBuilt");
        });

    public static async Task<SqlDatabase<ClaimsContext>> Build(string name)
    {
        var database = await instance.Build(name);
        await Settle(database);
        return database;
    }
    // end-snippet

    // The server tells a client its copy of an answer is current by reading where the database's
    // log ends. EfLocalDb makes its databases with delayed durability, under which a commit returns
    // before the log has moved, and a query straight after a write could be told nothing changed.
    // A production database commits durably, and so does every one a test runs on. Query Store is
    // turned off for the opposite reason: it writes when nothing else has, and each write of its
    // own would cost every client its next 304.
    //
    // So is the task that takes deleted rows off their pages (trace flag 661). It is run every few
    // seconds, over the databases that have any, and a clone has those the template was left with,
    // in SQL Server's own tables, from being built and shrunk. So it wrote to every clone once,
    // whenever it next came round, and a page asked for before that and again after was answered in
    // full. SQL Server 2022 leaves what it writes in memory, where it moves nothing, and 2025, which
    // the build machines have, does not. The flag is the whole instance's, and has no lesser form.
    static async Task Settle(SqlDatabase<ClaimsContext> database)
    {
        await using var command = database.Connection.CreateCommand();
        command.CommandText =
            """
            dbcc traceon (661, -1) with no_infomsgs;
            alter database current set delayed_durability = disabled;
            alter database current set query_store = off;
            exec sp_flush_log;
            """;
        await command.ExecuteNonQueryAsync();
    }

    // The two databases a server has beside the claims. Each is made once, as the migrator makes it, when
    // the first server asks for one, and its files are copied for every server, as the template's are:
    // made afresh each time, they took a build machine several times as long as the claims did. Templates
    // of their own because EfLocalDb keeps one to an instance, and apart from the claims because a write
    // beside them would cost every client its next 304.
    static readonly Lazy<Task<string>> queues = new(() => Make("QueuesMade", _ => Brindle.Server.MessageStore.EnsureCreated(_)));
    static readonly Lazy<Task<string>> record = new(() => Make("RecordMade", Brindle.Server.BrindleRecord.EnsureCreated));

    /// <summary>A database of that name with the queues and the mailbox in it, and its connection string.</summary>
    public static async Task<string> Messages(string name) =>
        await Copy(await queues.Value, name);

    /// <summary>A database of that name for the record of what is sent, and its connection string.</summary>
    public static async Task<string> Record(string name) =>
        await Copy(await record.Value, name);

    // Detached once it is made, so that its files are whole and nothing holds them. Made over connections
    // that are closed when they are done with: one left in a pool has to be thrown off the database
    // before it can be detached, and SQL Server takes three seconds over that.
    static async Task<string> Make(string name, Func<string, Task> make)
    {
        await make(
            new SqlConnectionStringBuilder(await Empty(name))
            {
                Pooling = false
            }.ConnectionString);
        await Execute(
            $"""
             alter database [{name}] set single_user with rollback immediate;
             exec sp_detach_db '{name}', 'true';
             """);
        return Files(name);
    }

    static async Task<string> Copy(string source, string name)
    {
        await Drop(name);
        var file = Files(name);
        File.Copy($"{source}.mdf", $"{file}.mdf");
        File.Copy($"{source}_log.ldf", $"{file}_log.ldf");
        await Execute(
            $"""
             create database [{name}]
                 on (filename = '{file}.mdf'), (filename = '{file}_log.ldf')
                 for attach;
             alter database [{name}] set auto_close off;
             """);
        return Connection(name);
    }

    /// <summary>
    /// An empty database of that name on the same instance, replacing one an earlier run left, and
    /// its connection string. What the migrator is handed by a platform that creates the database
    /// itself.
    /// </summary>
    public static async Task<string> Empty(string name)
    {
        // Not while the template is being built. Making a database holds a lock on the instance's
        // model database, and so does making the template: asked for at the same moment, one of
        // the two is refused, and where that one is the template every test in the run fails with
        // it. That is what a first run after a build used to do.
        await templateBuilt.Value;
        await Drop(name);

        // Growing a little at a time. Left to itself SQL Server grows a file by 64 MB, which the first
        // table made here would have it write, and every copy of the file carry. And left open while
        // nobody is connected: LocalDB closes a database it makes, and the next connection waits for
        // the disk to open it again.
        var file = Files(name);
        await Execute(
            $"""
             create database [{name}]
                 on (name = [{name}], filename = '{file}.mdf', filegrowth = 1MB)
                 log on (name = [{name}_log], filename = '{file}_log.ldf', size = 1MB, filegrowth = 1MB);
             alter database [{name}] set auto_close off;
             """);
        return Connection(name);
    }

    // One an earlier run left, and its files, which stay behind where it was detached from them.
    static async Task Drop(string name)
    {
        await Execute(
            $"""
             if db_id('{name}') is not null
             begin
                 alter database [{name}] set single_user with rollback immediate;
                 drop database [{name}];
             end;
             """);
        var file = Files(name);
        File.Delete($"{file}.mdf");
        File.Delete($"{file}_log.ldf");
    }

    // Beside the instance's others. Left to itself LocalDB puts a new database in the user's profile
    // folder, and nothing would ever take it away again.
    static string Files(string name) =>
        Path.Combine(instance.StorageDirectory, name);

    static string Connection(string name) =>
        new SqlConnectionStringBuilder(instance.MasterConnectionString)
        {
            InitialCatalog = name
        }.ConnectionString;

    static async Task Execute(string text)
    {
        await using var connection = new SqlConnection(instance.MasterConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = text;
        await command.ExecuteNonQueryAsync();
    }

    // The template is rebuilt when this moves: the newest of the assemblies that have a hand in it.
    // EfLocalDb's own default watches the context's assembly alone, which holds neither the
    // migrations nor the seed, and a changed seed would go on being tested against the old rows.
    // The last is this one, for the steps above: a step added to them is in no other assembly.
    static DateTime Built() =>
        new[]
            {
                typeof(ClaimsContext).Assembly,
                typeof(Seed).Assembly,
                typeof(Brindle.Server.SigningKeys).Assembly,
                typeof(TestDatabase).Assembly
            }
            .Max(_ => File.GetLastWriteTimeUtc(_.Location));
}
