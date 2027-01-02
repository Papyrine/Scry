// Settings, from the command line, the environment or appsettings.json, in that order:
//   ConnectionStrings:Brindle        the claims database. LocalDB where nothing says otherwise.
//   ConnectionStrings:messages       the database queues, the command mailbox and what clients send are
//                                    kept in. Created, with their tables, where it is named.
//   ConnectionStrings:BrindleRecord  the disclosure record's database. Created, with its tables, where it is named.
//   Brindle:Seed                     Demo (the default), Tests, Benchmarks, or None.
//   Brindle:Reset                    true drops the claims database first. LocalDB only: for a demo
//                                    whose data has aged, and refused anywhere a database matters.
//   Brindle:Refresh                  true empties the tables the seed writes and seeds them again, in
//                                    one transaction and in any database. For a deployment anyone can
//                                    reach, each night: what its visitors wrote is gone by morning.
var builder = Host.CreateApplicationBuilder(
    new HostApplicationBuilderSettings
    {
        Args = args,

        // Its own folder, wherever it is run from: a tool's settings are the ones shipped beside it,
        // and the default is whichever folder the caller happened to be in.
        ContentRootPath = AppContext.BaseDirectory
    });
var configuration = builder.Configuration;
var connection = configuration.GetConnectionString(BrindleDatabase.ConnectionName) ?? BrindleDatabase.LocalConnection;
builder.Services.AddDbContext<ClaimsContext>(_ => _.UseBrindle(connection));

using var host = builder.Build();
var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Brindle.Migrator");

await using var scope = host.Services.CreateAsyncScope();
var context = scope.ServiceProvider.GetRequiredService<ClaimsContext>();

// A database that is waking up can outlast one command's default patience.
context.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

// begin-snippet: brindleMigrator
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
// end-snippet

if (configuration.GetConnectionString(BrindleMessaging.ConnectionName) is { } messages)
{
    await Migrate.EnsureExists(messages);
    await MessageStore.EnsureCreated(messages);
    logger.LogInformation("The messages database is there, with its queues, the mailbox and what clients send");
}

if (configuration.GetConnectionString(BrindleDatabase.RecordConnectionName) is { } record)
{
    await Migrate.EnsureExists(record);
    await BrindleRecord.EnsureCreated(record);
    logger.LogInformation("The record database is there, with the tables the record is kept in");
}

var seed = configuration["Brindle:Seed"] ?? nameof(SeedSize.Demo);
if (string.Equals(seed, "None", StringComparison.OrdinalIgnoreCase))
{
    logger.LogInformation("No seed asked for");
    return 0;
}

var size = Enum.Parse<SeedSize>(seed, ignoreCase: true);
if (configuration.GetValue<bool>("Brindle:Refresh"))
{
    await Seed.Again(context, DateTimeOffset.UtcNow, size);
    logger.LogInformation("Put the data back as it started: {Size}, {Claims} claims", size, await context.Claims.IgnoreQueryFilters().CountAsync());
}
else if (await Seed.Run(context, DateTimeOffset.UtcNow, size))
{
    logger.LogInformation("Seeded {Size} data: {Claims} claims", size, await context.Claims.IgnoreQueryFilters().CountAsync());
}
else
{
    logger.LogInformation("The database already holds data, so it was left as it is");
}

return 0;
