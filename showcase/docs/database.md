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

Three tests hold the schema and the model together:

| Test | Fails when |
| --- | --- |
| `MigrationTests.EveryModelChangeHasAMigration` | An entity changed and no migration was scaffolded |
| `MigratorTests.ItBringsAnEmptyDatabaseUpAndLeavesAFinishedOneAlone` | The schema changed at all. It is a snapshot, table by table and column by column, so a migration is reviewed as the change it makes |
| `SeedTests.TheSeedWritesTheSameRowsEveryTime` | The seed writes other rows than it did |

The second of those also checks that what the migrator's process builds is what every test runs on.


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
<sup><a href='/showcase/Brindle.Migrator/Program.cs#L38-L58' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMigrator' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

In order: it applies every migration the database has not had, creating the database where there is none and the login may; it writes the first [signing key](security.md#signing-keys) where there is none; it creates the record database empty where one is named; and it seeds a database that holds no data.

| Setting | Meaning |
| --- | --- |
| `ConnectionStrings:Brindle` | The claims database. LocalDB where nothing says otherwise |
| `ConnectionStrings:BrindleRecord` | A second database, created empty. Reserved for the record of what was disclosed to whom, which nothing writes yet |
| `Brindle:Seed` | `Demo` (the default), `Tests`, `Benchmarks` or `None` |
| `Brindle:Reset` | `true` drops the claims database first |

It exits with 0 when the database is ready, and with 1 when it refused.

The migrator runs before the nodes, and during a rolling deployment the previous build's nodes are still answering while it does. A migration therefore has to leave the previous build working: add first, and take away in a later release.


### The seed

| Size | Writes | For |
| --- | --- | --- |
| `Tests` | 48 claims | Every snapshot. Small enough to read |
| `Demo` | 1,600 claims | The running app |
| `Benchmarks` | Enough rows for an index to matter | Measurement |

The same size and the same clock write the same rows every time, down to their keys. The tests seed at a fixed moment, `Seed.ReferenceTime`. The migrator seeds at the moment it runs, so that a new database has work due this week.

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

**Who creates the database.** EF Core creates it where it is missing and the login is allowed to. On a managed platform the database is usually created by the platform, and the migrator is handed an empty one. Both work: `MigratorTests` runs the second case.

**Two logins, not one.** The migrator changes the schema; a node never does.

| Runs as | Needs |
| --- | --- |
| The migrator | `db_ddladmin`, `db_datareader`, `db_datawriter` on the claims database |
| An API node | `db_datareader`, `db_datawriter` |

A node that cannot alter a table cannot be made to by a bug in it.

**Waiting for the server.** A serverless database that has paused can take a minute to answer its first connection. The connection string's retry settings cover the nodes, the migrator allows each of its commands five minutes, and the gateway leaves out a node whose `/health/ready` fails.

**Collation.** LocalDB's default is `SQL_Latin1_General_CP1_CI_AS`: case-insensitive. Every test that compares or orders text ran on it. Create the database with that collation, or expect searches and orderings to differ where the server's default does.

**Size.** LocalDB has the Express edition's limits, 10 GB for a database among them. None of the seeds comes near it.

**The tests stay on LocalDB.** Scenarios 1 and 2 build their databases from a template on a LocalDB instance of their own, whatever the deployed application runs on. That is what makes a test's database cost milliseconds.


## Where LocalDB keeps things

| Database | Instance | Files |
| --- | --- | --- |
| The running app's, `Brindle` | `MSSQLLocalDB`, LocalDB's default | `Brindle.mdf` and `Brindle_log.ldf` in the user's profile folder |
| Scenario 1's | `ClaimsContext_BrindleTests` | EfLocalDb's own folder for that instance |
| Scenario 2's | `ClaimsContext_BrindleIntegrationTests` | The same, for that instance |

`sqllocaldb info` lists the instances. A test instance can be stopped and deleted at any time, and the next run builds it again.
