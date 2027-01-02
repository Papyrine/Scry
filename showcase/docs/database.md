# Database

Brindle's schema is owned by EF Core migrations, applied by one program, `Brindle.Migrator`, before anything else starts. A developer's machine and the tests run on SQL Server LocalDB. Nothing in the code is specific to it, and [moving to a real server](#from-localdb-to-sql-server) is a connection string and some decisions about who may do what.


## Where things are

| Project | Holds |
| --- | --- |
| `Brindle.Model` | The entities and `ClaimsContext`. What the schema is of |
| `Brindle.Database` | The migrations, the seed, and `UseBrindle`, the one place a connection is configured |
| `Brindle.Migrator` | The program that applies them |

The migrations are kept out of the model's assembly because that assembly is the one a client is generated from. Every host opens the database the same way:

<!-- snippet: brindleUseBrindle -->
<a id='snippet-brindleUseBrindle'></a>
```cs
public static DbContextOptionsBuilder UseBrindle(this DbContextOptionsBuilder builder, string connectionString) =>
    builder.UseSqlServer(
        connectionString,
        _ => _.MigrationsAssembly(typeof(BrindleDatabase).Assembly.GetName().Name));
```
<sup><a href='/showcase/Brindle.Database/BrindleDatabase.cs#L35-L40' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleUseBrindle' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

There is no retrying execution strategy, on purpose. One refuses a transaction the caller began, and a command will run inside exactly that. A database that is slow to answer is waited for by the connection itself, through `ConnectRetryCount`, `ConnectRetryInterval` and `Connect Timeout` in the connection string.


## Changing the schema

Change the entity, then scaffold a migration. The EF tool is pinned in `showcase/dotnet-tools.json`, so the commands run from `showcase/`:

```
dotnet tool restore
dotnet ef migrations add AddClaimPriority --project Brindle.Database
```

Scaffolding compares the model with the snapshot the last migration left and never opens a connection. Read what it wrote before committing it: a rename can be scaffolded as a drop and an add, which loses the column's data.

A view is written by hand. `RegionWorkload` is mapped with `ToView`, which tells the scaffolder to leave the object to the migration, so its `CREATE VIEW` is a `migrationBuilder.Sql` call in the migration that introduced it. Its counts are wrapped in `ISNULL`, since SQL Server reports a column made that way as not null and the schema then agrees with the model.

Files under `Migrations/` are marked as generated code. A migration that has shipped is history, and is never restyled.

Four tests hold the schema and the model together:

| Test | Fails when |
| --- | --- |
| `MigrationTests.EveryModelChangeHasAMigration` | An entity changed and no migration was scaffolded |
| `MigratorTests.ItBringsAnEmptyDatabaseUpAndLeavesAFinishedOneAlone` | The schema changed at all. It is a snapshot, table by table and column by column, so a migration is reviewed as the change it makes |
| `SeedTests.TheSeedWritesTheSameRowsEveryTime` | The seed writes other rows than it did |
| `MigrationTests.EveryTableIsTracked` | A migration made a table and did not turn change tracking on for it, which [a host with a lesser login](#from-localdb-to-sql-server) needs |

The second of those also checks that what the migrator's process builds is what every test runs on.


### A change that needs the rows filled in

`PromiseOnEveryClaim` made a claim's promise date required. Closed claims had none, and the workboard [pages in the order of that date](queries.md#an-order-a-cursor-can-resume), which the server will only do over a member that is never null.

The scaffolder cannot know what date a closed claim should have. For a column that stops taking nulls it writes a default, and for a date that default is the first day of year 1: every closed claim would have sorted to the top of every board. So the migration was edited by hand. It fills the rows in first, with the date each claim's last stage ran to, and only then changes the column:

<!-- snippet: brindleBackfill -->
<a id='snippet-brindleBackfill'></a>
```cs
// A closed claim had no promise date. Each gets the one its last stage ran to, 28 days from
// being lodged, which is what a claim closed from now on keeps. It runs before the column
// stops taking nulls, and in place of the default the scaffolder offered: year 1 would have
// sorted every closed claim to the top of a board ordered by this column.
migrationBuilder.Sql(
    """
    UPDATE [Claims]
    SET [DueAt] = DATEADD(day, 28, [LodgedAt])
    WHERE [DueAt] IS NULL;
    """);

migrationBuilder.AlterColumn<DateTimeOffset>(
    name: "DueAt",
    table: "Claims",
    type: "datetimeoffset",
    nullable: false,
    oldClrType: typeof(DateTimeOffset),
    oldType: "datetimeoffset",
    oldNullable: true);
```
<sup><a href='/showcase/Brindle.Database/Migrations/20261225063552_PromiseOnEveryClaim.cs#L14-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBackfill' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The order matters on a database with rows in it and on no other, so a test of the migration needs one. `MigrationTests` takes a seeded database back to the migration before, where its closed claims have no date again, and brings it forward:

<!-- snippet: brindleBackfillTest -->
<a id='snippet-brindleBackfillTest'></a>
```cs
[Test]
public async Task AClaimClosedBeforeEveryClaimHadAPromiseDateIsGivenOne()
{
    // A database of this test's own, taken back to the schema before the promise date was
    // required: what a deployment made last month looks like the moment before it is upgraded.
    // Going back empties the date on every closed claim, which is how they were then.
    await using var database = await TestDatabase.Build("Backfill");
    var options = new DbContextOptionsBuilder<ClaimsContext>();
    options.UseBrindle(database.ConnectionString);
    await using var context = new ClaimsContext(options.Options);
    var migrator = context.GetService<IMigrator>();

    await Back(context, migrator, "SigningKeys");
    var without = await Count(context, $"SELECT COUNT(*) AS [Value] FROM [Claims] WHERE [DueAt] IS NULL");

    await migrator.MigrateAsync();

    // Every one of them now has the date its last stage ran to, and none was given the first
    // day of year 1, which is what the scaffolded migration would have written.
    var closed = await Count(context, $"SELECT COUNT(*) AS [Value] FROM [Claims] WHERE [Status] NOT IN (0, 1, 2)");
    var filled = await Count(
        context,
        $"SELECT COUNT(*) AS [Value] FROM [Claims] WHERE [Status] NOT IN (0, 1, 2) AND [DueAt] = DATEADD(day, 28, [LodgedAt])");
    var ancient = await Count(context, $"SELECT COUNT(*) AS [Value] FROM [Claims] WHERE [DueAt] < '2000-01-01'");
    await Assert.That(without).IsGreaterThan(0);
    await Assert.That(closed).IsEqualTo(without);
    await Assert.That(filled).IsEqualTo(without);
    await Assert.That(ancient).IsEqualTo(0);
}
```
<sup><a href='/showcase/Brindle.Tests/Database/MigrationTests.cs#L33-L63' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBackfillTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

On a table of millions of rows the `UPDATE` would be run in batches ahead of the deployment, and the migration left to find nothing to do. Brindle's has thousands.


### A change made while nodes are running

A deployment replaces nodes one at a time, so the release before runs for a while on the schema the new one made. A migration is held to leaving it everything it maps (`ReleaseTests.TheReleaseBeforeCanRunOnThisDatabase`), which makes a rename or a drop a change spread over releases: add, fill, and drop later. [Contracts](contracts.md#7-the-database-under-a-rolling-deployment) walks through one.

A test that takes a database back a migration goes through `MigrationTests.Back`, which first drops the statistics the test template makes on every column: SQL Server refuses to drop a column that has them.


### A view that read the clock

`RegionWorkload` first had a fifth column, the overdue claims in each region, counted against `SYSDATETIMEOFFSET()`. It was wrong in a way no test of the view alone would show. A page is tested at a pinned moment, the moment the seed was written at, and the database's clock cannot be pinned: the [dashboard](queries.md#the-dashboard) said one claim was late in its headline and the view, read months after the seed's moment, said all of them were.

The column was taken out, and the count is now [a query that is handed the moment it means](queries.md#grouped). The scaffolder writes nothing for a view, so `WorkloadWithoutAClock` is by hand in both directions:

<!-- snippet: brindleViewChange -->
<a id='snippet-brindleViewChange'></a>
```cs
// The view counted overdue claims by reading SYSDATETIMEOFFSET(), so what it said depended on
// when it was asked, and a page shown at one moment disagreed with the view read at the next.
// The count is now a query that is handed the moment it means. The scaffolder writes nothing
// for a view, so both directions are by hand: a view's columns are changed by making it again.
migrationBuilder.Sql(
    """
    CREATE OR ALTER VIEW [RegionWorkload] AS
    SELECT
        r.[Name] AS [Region],
        ISNULL(COUNT(c.[Id]), 0) AS [Open],
        ISNULL(SUM(CASE WHEN c.[Id] IS NOT NULL AND c.[AdjusterId] IS NULL THEN 1 ELSE 0 END), 0) AS [Unassigned],
        ISNULL(CAST(SUM(c.[Reserve]) AS decimal(18, 2)), 0) AS [Reserve]
    FROM [Regions] r
    LEFT JOIN [Claims] c
        ON c.[RegionId] = r.[Id]
        AND c.[Archived] = 0
        AND c.[Status] IN (0, 1, 2)
    GROUP BY r.[Name]
    """);
```
<sup><a href='/showcase/Brindle.Database/Migrations/20261225072848_WorkloadWithoutAClock.cs#L13-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleViewChange' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Nothing in the model's snapshot describes a view either, so `EveryModelChangeHasAMigration` cannot tell whether this migration matches the model. `MigrationTests.TheWorkloadViewCanBeTakenBackAndBroughtForward` runs it down and up on a seeded database and reads the view's columns each way, and `MigratorTests` holds the view's columns in its snapshot of the schema.

A rule worth keeping from it: a view, a computed column or a default that reads the clock makes whatever reads it untestable at a fixed time. Hand the moment in.


## The migrator

A console program that runs to completion. A deployment runs it before the new build takes traffic, the [app host](scenario-run-locally.md) runs it before the nodes start, and it is safe to run again.

<!-- snippet: brindleMigrator -->
<a id='snippet-brindleMigrator'></a>
```cs
if (configuration.GetValue<bool>("Brindle:Reset"))
{
    if (!BrindleDatabase.IsLocalDb(connection))
    {
        logger.LogError("Brindle:Reset drops the database, so it is refused for anything but LocalDB");
        return 1;
    }

    logger.LogWarning("Dropping {Database}, as Brindle:Reset asks", context.Database.GetDbConnection().Database);
    await context.Database.EnsureDeletedAsync();
}

var pending = (await context.Database.GetPendingMigrationsAsync()).ToList();
logger.LogInformation("Applying {Count} migration(s) to {Database}", pending.Count, context.Database.GetDbConnection().Database);
await Migrate.Run(context);

// Before any node starts, so that every node starts with the same key. See SigningKeys.
SigningKeys.EnsureFirst(connection);
logger.LogInformation("The key sign-ins are protected with is there");
```
<sup><a href='/showcase/Brindle.Migrator/Program.cs#L34-L54' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMigrator' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

In order: it applies every migration the database has not had, creating the database where there is none and the login may; it writes the first [signing key](security.md#signing-keys) where there is none; it creates the record database empty where one is named; it creates [the messages database](#the-messages-database), with its queues, the mailbox and the tables of client usage, where one is named; and it seeds a database that holds no data.

| Setting | Meaning |
| --- | --- |
| `ConnectionStrings:Brindle` | The claims database. LocalDB where nothing says otherwise |
| `ConnectionStrings:BrindleRecord` | A second database, created empty. Reserved for the record of what was disclosed to whom, which nothing writes yet |
| `ConnectionStrings:messages` | A third database, for the queues, the command mailbox and client usage. Created with its tables where named, and left out where not |
| `Brindle:Seed` | `Demo` (the default), `Tests`, `Benchmarks` or `None` |
| `Brindle:Reset` | `true` drops the claims database first |

It exits with 0 when the database is ready, and with 1 when it refused.

The migrator runs before the nodes, and during a rolling deployment the previous build's nodes are still answering while it does. A migration therefore has to leave the previous build working: add first, and take away in a later release.


### The messages database

The queues Wolverine carries work in and the mailbox Scry keeps each caller's commands in are tables, and they are in a database of their own. [Messaging](messaging.md#the-messages-database) has the reason, which is the claims database's log: a queue is written to whether or not there is work, and every write there would cost every client its cached answers.

| Schema | Tables | Whose | Made by |
| --- | --- | --- | --- |
| `wolverine` | The `work` and `done` queues, each with a table of scheduled messages, and Wolverine's own inbox, outbox, dead letters and node records | Wolverine | The migrator, through a host that starts, makes them and stops |
| `scry` | `Commands`, the mailbox | Scry | The migrator, through `ScrySqlServerCommandStore.EnsureCreatedAsync` |
| `scry` | `UsageClients`, `UsageShapes` and `UsageConditions`, [what each release's clients send](contracts.md#4-removing) | Scry | The migrator, through `ScrySqlServerUsageStore.EnsureCreatedAsync` |

Nothing in it is migrated by EF, and nothing in it is the application's own data: what is waiting in a queue, what a caller has not yet been told, and what clients have asked for, without the values. `MigratorTests` holds the list of its tables in a snapshot.

Neither library makes its tables when a node starts. Wolverine makes them without being asked only in Development, and a node tells Scry not to (`CreateTables = false`). So an API node or a worker needs no right to change a schema, in either database.


### The seed

| Size | Writes | For |
| --- | --- | --- |
| `Tests` | 48 claims | Every snapshot. Small enough to read |
| `Demo` | 1,600 claims | The running app |
| `Benchmarks` | Enough rows for an index to matter | Measurement |

The same size and the same clock write the same rows every time, down to their keys. The tests seed at a fixed moment, `Seed.ReferenceTime`. The migrator seeds at the moment it runs, so that a new database has work due this week.

A seeded document has a file: a drawn picture for a photo, a one-page PDF for anything else, made by `SeedFiles` from a number the seed drew. The repository holds no binaries, and a file opened in the app is a file.

The seed writes only into a database with no regions in it. It never tops up or repairs.


### Starting again

```
dotnet run --project showcase/Brindle.Migrator -- --Brindle:Reset=true
```

`Brindle:Reset` drops the database, so the migrator refuses it for any connection string whose server is not LocalDB, before it opens a connection. `MigratorTests.ItRefusesToDropAnythingButLocalDb` is the test.


## From LocalDB to SQL Server

LocalDB is SQL Server's engine started on demand under the developer's own account. What it leaves out is everything about a server: a network, logins, other people. These are the decisions it has been hiding.

**The connection string.** `ConnectionStrings:Brindle`, on the API nodes and the migrator. LocalDB's has `Integrated Security=true` and `TrustServerCertificate=true`. A server's names how to sign in, and leaves certificate trust alone unless the server's certificate is self-signed:

```
Server=tcp:sql.brindle.example,1433;Database=Brindle;Encrypt=true;Connect Timeout=30;ConnectRetryCount=4;ConnectRetryInterval=10
```

followed by `Integrated Security=true` on a domain, `Authentication=Active Directory Default` for a managed identity on Azure SQL, or a user and password read from a secret store and never from a file in the repository.

**Who creates the database.** EF Core creates the claims database where it is missing and the login is allowed to, and the migrator makes the other two where they are missing. On a managed platform the database is usually created by the platform, and the migrator is handed an empty one. Both work, and `MigratorTests` runs both.

The second has a catch, which the first deployment in Azure [found](scenario-azure.md#what-the-first-deployment-found). Whether a database is there is a question for `master`, and a platform that makes the databases gives the migrator a place in each of them and none in `master`. So the migrator asks the database itself first, by opening it, and goes to `master` only where that says there is none:

<!-- snippet: brindleDatabaseExists -->
<a id='snippet-brindleDatabaseExists'></a>
```cs
static async Task<bool> Exists(string connectionString, Cancel cancel)
{
    var builder = new SqlConnectionStringBuilder(connectionString)
    {
        // A pool remembers a refused connection against its connection string for some seconds,
        // and whoever opened the database next, a moment after it was made, would be told the same.
        Pooling = false
    };

    await using var connection = new SqlConnection(builder.ConnectionString);
    try
    {
        await connection.OpenAsync(cancel);
        return true;
    }

    // 4060 is "cannot open database", which is what a missing one answers. Anything else is a
    // failure of its own, and is the caller's to hear.
    catch (SqlException exception) when (exception.Number == 4060)
    {
        return false;
    }
}
```
<sup><a href='/showcase/Brindle.Database/Migrate.cs#L40-L64' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDatabaseExists' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**Two logins, not one.** The migrator changes the schema; a node never does.

| Runs as | Needs |
| --- | --- |
| The migrator | `db_ddladmin`, `db_datareader`, `db_datawriter` on the claims database |
| An API node | `db_datareader`, `db_datawriter` |

A node that cannot alter a table cannot be made to by a bug in it.

**Waiting for the server.** A serverless database that has paused can take a minute to answer its first connection. The connection string's retry settings cover the nodes, the migrator allows each of its commands five minutes, and the gateway leaves out a node whose `/health/ready` fails.

**Collation.** LocalDB's default is `SQL_Latin1_General_CP1_CI_AS`: case-insensitive. Every test that compares or orders text ran on it. Create the database with that collation, or expect searches and orderings to differ where the server's default does.

**Size.** LocalDB has the Express edition's limits, 10 GB for a database among them. None of the seeds comes near it.

**What moves the log.** A cached answer is [confirmed](queries.md#once-changed) for as long as the database's log has not moved, so anything that writes when no row changed costs every client a full answer. Three things to check on a real server. Durability: leave `DELAYED_DURABILITY` disabled, its default, or a commit can return before the log shows it and a query straight after a write be told nothing changed. Query Store: on by default on Azure SQL, and it writes on its own schedule; either turn it off for this database or accept fewer confirmations. And the disclosure audit, when it arrives: it records every read as a write, so its record goes in a second database. SQL Server's own cleanup writes too, some seconds after rows are deleted, when it takes them off their pages. Leave that on: it costs one more full answer after a delete, and only the [tests](scenario-tests.md#the-database) turn it off.

**Who may read the log.** Where the log ends is the server's state, and reading it takes `VIEW SERVER STATE`. Neither login above has that, and nor has a managed identity in Azure SQL, which has a place in its databases and none on the server. For such a host Delta reads a second marker in place of the first: the database's change tracking version beside its last row version. That pair moves only for a table that is tracked or has a row version, so every table is tracked:

<!-- snippet: brindleChangeTracking -->
<a id='snippet-brindleChangeTracking'></a>
```cs
// A cached answer is confirmed, and a held query run again, by a marker read from the
// database. Where a host may read the server's state the marker is where the transaction
// log ends, which any write moves. A host signed in as an identity of its own, with a place
// in this database and none on the server, may not, and the marker is then the change
// tracking version beside the last row version. Until this migration that pair moved for
// one table, Claims, the only one with a row version: a note written to a claim left every
// cached answer confirmed.
foreach (var table in tables)
{
    migrationBuilder.Sql($"ALTER TABLE [{table}] ENABLE CHANGE_TRACKING WITH (TRACK_COLUMNS_UPDATED = OFF)");
}
```
<sup><a href='/showcase/Brindle.Database/Migrations/20261231050859_ChangesTrackedInEveryTable.cs#L37-L49' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleChangeTracking' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A table left out would fail nothing. A write to it would leave every cached answer confirmed and every held query as it was, on a host with the lesser login and on no developer's machine, which is how the first deployment in Azure [found it](scenario-azure.md#what-the-first-deployment-found). So a migration that makes a table turns tracking on for it, and a test holds every table the model maps to that:

<!-- snippet: brindleTrackedTest -->
<a id='snippet-brindleTrackedTest'></a>
```cs
[Test]
public async Task EveryTableIsTracked()
{
    // A host that may not read the server's state learns that something was written from the
    // change tracking version, which moves only for a table that is tracked. A table a
    // migration makes and does not track is one whose writes leave every cached answer
    // confirmed and every held query as it was, on such a host and on no developer's machine.
    var app = await SharedApp.Instance;
    await using var context = app.NewContext();
    var mapped = context.Model
        .GetEntityTypes()
        .Select(_ => _.GetTableName())
        .OfType<string>()
        .Distinct()
        .ToList();

    var tracked = await context.Database
        .SqlQuery<string>($"SELECT OBJECT_NAME([object_id]) AS [Value] FROM sys.change_tracking_tables")
        .ToListAsync();

    await Assert.That(mapped).IsNotEmpty();
    await Assert.That(mapped.Except(tracked)).IsEmpty();
}
```
<sup><a href='/showcase/Brindle.Tests/Database/MigrationTests.cs#L138-L162' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTrackedTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

No test runs a node under a login that may not read the server's state, so which marker such a node reads has been seen on the deployment and nowhere else.

**The tests stay on LocalDB.** Scenarios 1 and 2 build their databases from a template on a LocalDB instance of their own, whatever the deployed application runs on. That is what makes a test's database cost milliseconds.


## Where LocalDB keeps things

| Database | Instance | Files |
| --- | --- | --- |
| The running app's, `Brindle` | `MSSQLLocalDB`, LocalDB's default | `Brindle.mdf` and `Brindle_log.ldf` in the user's profile folder |
| Scenario 1's | `ClaimsContext_BrindleTests` | EfLocalDb's own folder for that instance |
| Scenario 2's | `ClaimsContext_BrindleIntegrationTests` | The same, for that instance |

The two test instances have longer names in some places. EfLocalDb puts `chatbot_` in front where an AI CLI runs the tests, and `_worktree_` and a hash of the path at the end in a [linked git worktree](https://git-scm.com/docs/git-worktree). Each worktree then has test databases of its own. The running app has one database wherever it is started from.

`sqllocaldb info` lists the instances. A test instance can be stopped and deleted at any time, and the next run builds it again.
