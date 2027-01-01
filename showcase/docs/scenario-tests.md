# Scenario 1: tests

Everything that can be tested in one process. The API runs on a test server, the staff app's pages render in bUnit against it, and the database is a real SQL Server LocalDB. No sockets, no browser, no second process. The whole project runs in a few seconds once its database template exists.

```
dotnet test --project showcase/Brindle.Tests
```

It needs the .NET SDK named in `global.json` and SQL Server LocalDB. `sqllocaldb info` lists the instances on a machine, and fails where LocalDB is not installed.

One class, or one test:

```
dotnet test --project showcase/Brindle.Tests --treenode-filter "/*/*/RowPolicyTests/*"
dotnet test --project showcase/Brindle.Tests --treenode-filter "/*/*/RowPolicyTests/AnAdjusterSeesOnlyTheirRegion"
```

The tests are [TUnit](https://tunit.dev), and the assertions that compare with a file are [Verify](https://github.com/VerifyTests/Verify).


## The database

A test reads the schema production has, because the same migrations made it, and the rows it reads are the same on every machine and every run, because the seed writes them from a fixed clock.

[EfLocalDb](https://github.com/SimonCropp/LocalDb) builds a template database once and hands each test server a copy of it, which takes milliseconds.

<!-- snippet: brindleTestDatabase -->
<a id='snippet-brindleTestDatabase'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.Tests/Setup/TestDatabase.cs#L14-L57' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTestDatabase' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Several things about that are deliberate:

- **The template is built by `Migrate.Run`**, not by `EnsureCreated`. A model change with no migration then fails here, and so does a migration that does not apply.
- **The seed's clock is `Seed.ReferenceTime`**, a fixed moment. A promise that was nine days away when the seed was written is nine days away in every snapshot.
- **Its statistics are brought up to date last**, with `sp_updatestats`. EfLocalDb builds a template in which SQL Server never updates statistics of its own accord. This one is seeded after its tables are made, so its statistics would describe empty tables, and every copy would inherit them. With those, SQL Server recompiled a statement again and again wherever several were first run at the same moment. Queries that take milliseconds then ran into their thirty second timeout, a different few on each run. One statement at the end of the template makes the statistics true in every copy.
- **Every column has statistics before that**, from `sp_createstats`. SQL Server otherwise makes a column's the first time a query filters on it, and making them is a write. The server tells a client its copy of an answer is [still current](queries.md#once-changed) by where the database's log ends, so in a database minutes old the first queries would each move it, and a tag issued a moment earlier would match nothing.
- **Each copy commits durably and has Query Store off** (`Settle`). EfLocalDb's databases use delayed durability, under which a query straight after a write can find the log where it was, and Query Store writes when nothing else has.
- **Deleted rows stay where they are** (`Settle`, trace flag 661). SQL Server marks a deleted row and takes it off its page later, in a [background task](https://learn.microsoft.com/en-us/sql/relational-databases/ghost-record-cleanup-process-guide) that runs every few seconds. Building the template leaves over a hundred such rows in SQL Server's own tables, and each copy has them too. So each copy was written to once with nobody writing, and on SQL Server 2025 that moves the log: a page asked for again straight after was sent in full, in a different test on each run. The flag turns the task off for the whole instance, which costs nothing where every database is thrown away.
- **The template is rebuilt when any of four assemblies changes**: the model, the migrations and seed, the server, and the test project, which holds the steps above. EfLocalDb's default watches the context's assembly alone, which holds neither the migrations nor the seed.

The instance is named for the context and the test project, `ClaimsContext_BrindleTests`, so the two test projects never rebuild a template under one another. In a linked git worktree EfLocalDb adds a hash of the worktree's path to that name, so the suites of two worktrees can run at once.

`SeedTests` snapshots what the seed wrote. Every other snapshot rests on those rows, so a seed that moved fails there first, with the reason, and not as thirty unrelated differences.


## The API, in process

`BrindleApp` hosts the API on ASP.NET Core's test server. It calls the same `ApiHost.Configure` and `ApiHost.Map` that `Brindle.Api`'s `Program.cs` calls, so a passing test is a statement about the real startup.

<!-- snippet: brindleTestServer -->
<a id='snippet-brindleTestServer'></a>
```cs
public static async Task<BrindleApp> Start(string name, Action<ConfigurationManager>? configure = null)
{
    var database = await TestDatabase.Build(name);

    // From before the server's first command, for the tests that count them.
    global::Statements.Listen();

    // Development, so that the container checks every registration and every scope as it starts.
    var builder = WebApplication.CreateBuilder(
        new WebApplicationOptions
        {
            EnvironmentName = "Development"
        });
    builder.WebHost.UseTestServer();
    var log = new CapturedLog();
    builder.Logging.AddProvider(log);
    builder.Configuration[$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = database.ConnectionString;

    // The moment the seed was made at, so that what a command writes is dated the same every run.
    // The desk's clock and not the host's: a sign-in is timed by the host's, and a ticket dated
    // at the seed's moment has long expired by the time a live query asks how long it may be held.
    builder.Configuration["Brindle:Clock"] = Seed.ReferenceTime.ToString("O", CultureInfo.InvariantCulture);

    // What is sent is recorded, as it is anywhere Brindle is deployed, in the process.
    builder.Configuration[Brindle.Server.BrindleRecord.StoreSetting] = nameof(Brindle.Server.RecordStore.Memory);

    // One agent, with a key of its own, reading as the fraud analyst reads.
    builder.Configuration["Brindle:Agents:0:Name"] = "claims-assistant";
    builder.Configuration["Brindle:Agents:0:Key"] = AgentKey;
    builder.Configuration["Brindle:Agents:0:As"] = "dana";

    // The stand-ins for the bank and the screening run, quick enough for a test to wait out and
    // slow enough for a command to be seen pending first.
    builder.Configuration["Brindle:Work:BankDelay"] = "00:00:00.600";
    builder.Configuration["Brindle:Work:ScreeningDelay"] = "00:00:00.050";
    builder.Configuration["Brindle:CommandSyncWindow"] = "00:00:00.150";
    configure?.Invoke(builder.Configuration);
    ApiHost.Configure(builder);

    var app = builder.Build();
    ApiHost.Map(app);
    await app.StartAsync();
    return new(app, database, log);
}
```
<sup><a href='/showcase/Brindle.Tests/Setup/BrindleApp.cs#L29-L74' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTestServer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`SharedApp.Instance` is one such server for every test that only reads. A test that writes starts a server of its own, under a name of its own.

`app.As("priya")` signs in through the real endpoint and hands back what a front end would then hold: an `HttpClient` carrying the cookie, a `ScryClient` over it, and the generated `ScryQuery`.


## What the tests are of

**Who may change what.** `CommandTests`, `FreezeTests` and `CarriedCommandTests` send every command as the people who may and may not, and read back what was written. In this scenario the API is its own worker and the queues are in memory, so a command that a worker would do is tested like any other. Tests that write do it in an application of their own, and find the seed's story claims once, when it starts: a test running beside them may since have changed the figure a story was known by. [Commands](commands.md) and [Messaging](messaging.md) quote them.

**What was sent, afterwards.** Every test server records what it sends, in memory, as every deployed node records it in SQL Server. `RecordTests` asks that record who received a claim, reads an answer back as it was sent, and erases a customer from it; each has an application of its own, so that its record holds what the test asked. `AgentTests` connects as an agent does, with a key and over MCP, and finds it answered as its person is and named beside them. [The record](audit.md#tests) and [Agents](agents-and-explorer.md) quote them.

**What a page is told without asking.** `LiveTests` holds queries open as a stream and writes as somebody else: a note reaching a claim held open, a note its holder may not read reaching nobody, the freeze reaching everyone. `LivePageTests` does it to rendered pages. [Live queries](live.md#tests) quotes them.

**Who reads what.** `RowPolicyTests` asks the same queries as each of the eight personas and snapshots the counts. Nothing in a query says whose rows it wants, so every difference in that snapshot was made by a row policy.

<!-- snippet: brindleNarrowingTest -->
<a id='snippet-brindleNarrowingTest'></a>
```cs
[Test]
public async Task AClientFilterCanOnlyNarrowWhatThePolicyAllows()
{
    // Priya asks for the South's claims by name. The policy has already narrowed the query to the
    // North, so the filter she sent has nothing left to match.
    var app = await SharedApp.Instance;
    var desk = await app.As("priya");

    var south = await desk.Query
        .Claim
        .Where(_ => _.Region!.Name == "South")
        .CountAsync();

    await Assert.That(south).IsEqualTo(0);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/RowPolicyTests.cs#L93-L109' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleNarrowingTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**What a hostile client is refused.** Scry assumes the client is hostile, so `HostileClientTests` is one. Each test asks for something its caller must not have, by the most direct route, and passes only when the server says no. Where the generated types make the request impossible to write, the test writes the wire request by hand:

<!-- snippet: brindleHostileRequest -->
<a id='snippet-brindleHostileRequest'></a>
```cs
[Test]
public async Task AMemberTheModelHidesCannotBeAskedFor()
{
    // Claim.Version is [QueryIgnore]: it is not in the generated model, so no query a client can
    // write names it. A hostile client writes the request by hand instead.
    var app = await SharedApp.Instance;
    var desk = await app.As("marcus");
    var request = desk.Query
        .Claim
        .Where(_ => _.Number == "x")
        .ToScryRequest();
    var json = JsonSerializer.Serialize(request, ScryJson.Options).Replace("\"Number\"", "\"Version\"");

    using var content = new StringContent(json, Encoding.UTF8, "application/json");
    using var response = await desk.Http.PostAsync(ApiHost.QueryRoute, content);

    await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    await Verify(await response.Content.ReadAsStringAsync());
}
```
<sup><a href='/showcase/Brindle.Tests/Api/HostileClientTests.cs#L234-L254' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleHostileRequest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**A policy on its own.** `ClaimPolicyTests` runs the claim policy over rows held in memory, with no server and no database. A policy is an expression over the row, so it can be asked directly which rows it lets through, once for each role.

**The contract.** `ContractTests` snapshots everything a client can ask. See [Contracts](contracts.md).

**The schema.** `MigrationTests` fails when the model has changed and no migration was added for it. See [Database](database.md).

**The pages.** The real component, rendered by bUnit against the in-process API, signed in as someone:

<!-- snippet: brindlePageTest -->
<a id='snippet-brindlePageTest'></a>
```cs
[Test]
[Arguments("priya")]
[Arguments("tomas")]
[Arguments("harriet")]
public async Task TheWorkboardAsEachKindOfCaller(string login)
{
    await using var context = await PageHost.SignedIn(login);

    var page = context.Render<Workboard>();
    await page.WaitForStateAsync(
        () => page.FindAll("[data-testid='workboard'] .row").Count > 0,
        patience);

    await Verify(page).UseParameters(login);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/WorkboardPageTests.cs#L14-L30' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePageTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`PageHost.SignedIn` registers what the staff app's `Program.cs` registers, pointed at the test server, with a clock fixed at the seed's. The three snapshots that test writes are one page as an adjuster, a repair firm and a customer. They differ, and no line of the page decides how.

**The Lens.** That a region with the Lens off is its content and nothing else, and that every feature the Lens can name has a key of its own and a page of Scry's documentation that exists. See [The Lens](lens.md).


## Snapshots

A `*.verified.*` file is an expectation, and is committed. When a test's output differs, Verify writes a `*.received.*` file beside it and fails the test. Read the difference. Where the change is intended, accept it by moving the received file over the verified one, or with a Verify diff tool. Received files are ignored by git.

Two scrubbers from the library's own tests are linked into this project, so that a paging cursor and a schema stamp never reach a verified file.


## When it fails for no reason of the test's

| What is seen | Why | What to do |
| --- | --- | --- |
| Every test fails to connect | LocalDB is not installed, or its instance will not start | `sqllocaldb info`, then `sqllocaldb start ClaimsContext_BrindleTests` to read the error |
| Rows or a schema no build here would write | The instance holds a template it should have replaced | `sqllocaldb stop ClaimsContext_BrindleTests`, then `sqllocaldb delete ClaimsContext_BrindleTests`. The next run builds it again |
| Queries time out after thirty seconds, a different few on each run | The template's statistics describe empty tables. See [The database](#the-database) | The same two commands, so that the template is built with its last step |
| A storm of missing BCL types in `src/` files | Another tree was built or tested at the same time | `dotnet build src/Scry.slnx`, then run one tree at a time |


## In CI

[`showcase.yml`](../../.github/workflows/showcase.yml) builds the solution once in Release and runs this project with `--no-build`. A snapshot that failed there is uploaded as an artifact named `showcase-received`.
