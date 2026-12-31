using Brindle.Model;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// The schema a deployment gets is what the migrations say, and the model is what the code reads and
/// writes. A change to an entity with no migration scaffolded for it leaves the two apart, and the
/// first sign of that would otherwise be an invalid column name on whichever page reads it.
/// </summary>
public class MigrationTests
{
    [Test]
    public async Task EveryModelChangeHasAMigration()
    {
        var app = await SharedApp.Instance;
        await using var context = app.NewContext();

        // Compares the model with the snapshot the last migration left, without opening a connection:
        // what `dotnet ef migrations has-pending-model-changes` reports.
        await Assert.That(context.Database.HasPendingModelChanges()).IsFalse();
    }

    [Test]
    public async Task TheTemplateHasHadEveryMigration()
    {
        var app = await SharedApp.Instance;
        await using var context = app.NewContext();

        var pending = await context.Database.GetPendingMigrationsAsync();

        await Assert.That(pending).IsEmpty();
    }

    // begin-snippet: brindleBackfillTest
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
    // end-snippet

    [Test]
    public async Task TheWorkloadViewCanBeTakenBackAndBroughtForward()
    {
        // A view is not in the model's snapshot, so nothing checks a migration of one but running
        // it. Back to the view that read the clock, and forward to the one that does not.
        await using var database = await TestDatabase.Build("View");
        var options = new DbContextOptionsBuilder<ClaimsContext>();
        options.UseBrindle(database.ConnectionString);
        await using var context = new ClaimsContext(options.Options);
        var migrator = context.GetService<IMigrator>();
        FormattableString columns = $"SELECT COUNT(*) AS [Value] FROM sys.columns WHERE [object_id] = OBJECT_ID('RegionWorkload')";
        FormattableString clock = $"SELECT COUNT(*) AS [Value] FROM sys.sql_modules WHERE [object_id] = OBJECT_ID('RegionWorkload') AND [definition] LIKE '%SYSDATETIMEOFFSET%'";

        await Back(context, migrator, "PromiseOnEveryClaim");
        await Assert.That(await Count(context, columns)).IsEqualTo(5);
        await Assert.That(await Count(context, clock)).IsEqualTo(1);

        await migrator.MigrateAsync();
        await Assert.That(await Count(context, columns)).IsEqualTo(4);
        await Assert.That(await Count(context, clock)).IsEqualTo(0);

        // And it still answers: a line for each region, through the model.
        await Assert.That(await context.RegionWorkloads.CountAsync()).IsEqualTo(4);
    }

    // begin-snippet: brindleCoverBackfillTest
    [Test]
    public async Task ACoverRetiredBeforeThereWereThreeAnswersIsStillRetired()
    {
        // Back to the release before, where a cover was retired or it was not, and forward again:
        // the new column has to say for every row what the old one said.
        await using var database = await TestDatabase.Build("Availability");
        var options = new DbContextOptionsBuilder<ClaimsContext>();
        options.UseBrindle(database.ConnectionString);
        await using var context = new ClaimsContext(options.Options);
        var migrator = context.GetService<IMigrator>();

        await Back(context, migrator, "MonthEndFreeze");
        var retired = await Count(context, $"SELECT COUNT(*) AS [Value] FROM [CoverTypes] WHERE [Retired] = 1");

        await migrator.MigrateAsync();

        await Assert.That(retired).IsGreaterThan(0);
        await Assert.That(await Count(context, $"SELECT COUNT(*) AS [Value] FROM [CoverTypes] WHERE [Availability] = 2")).IsEqualTo(retired);
        await Assert.That(await Count(context, $"SELECT COUNT(*) AS [Value] FROM [CoverTypes] WHERE [Retired] = 0 AND [Availability] <> 0")).IsEqualTo(0);

        // And every claim there already was arrived by phone, which is how they all did.
        await Assert.That(await Count(context, $"SELECT COUNT(*) AS [Value] FROM [Claims] WHERE [Channel] <> 0")).IsEqualTo(0);
    }
    // end-snippet

    [Test]
    public async Task ACoverRetiredByAnOlderNodeMidRollIsSettledByTheReleaseAfter()
    {
        // The expand step is in, and a node of the release before it, still running while the
        // deployment rolls, retires a cover: it fills the column it knows and leaves the new one
        // at its default.
        await using var database = await TestDatabase.Build("Settled");
        var options = new DbContextOptionsBuilder<ClaimsContext>();
        options.UseBrindle(database.ConnectionString);
        await using var context = new ClaimsContext(options.Options);
        var migrator = context.GetService<IMigrator>();
        FormattableString apart = $"SELECT COUNT(*) AS [Value] FROM [CoverTypes] WHERE [Retired] = 1 AND [Availability] = 0";

        await Back(context, migrator, "IntakeChannelsAndCoverAvailability");
        await context.Database.ExecuteSqlAsync($"UPDATE [CoverTypes] SET [Retired] = 1 WHERE [Code] = 'LAND'");
        await Assert.That(await Count(context, apart)).IsEqualTo(1);

        await migrator.MigrateAsync();

        await Assert.That(await Count(context, apart)).IsEqualTo(0);
    }

    // begin-snippet: brindleTrackedTest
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
    // end-snippet

    [Test]
    public async Task TrackingCanBeTakenBackAndBroughtForward()
    {
        // Two migrations, since the database's own setting is changed outside a transaction and so
        // has one to itself. Going back has to stop tracking every table before the database's can
        // be turned off, which is the order the two are in.
        await using var database = await TestDatabase.Build("Tracking");
        var options = new DbContextOptionsBuilder<ClaimsContext>();
        options.UseBrindle(database.ConnectionString);
        await using var context = new ClaimsContext(options.Options);
        var migrator = context.GetService<IMigrator>();
        FormattableString tables = $"SELECT COUNT(*) AS [Value] FROM sys.change_tracking_tables";
        FormattableString databases = $"SELECT COUNT(*) AS [Value] FROM sys.change_tracking_databases WHERE [database_id] = DB_ID()";

        await Back(context, migrator, "BoardIndexesThatKnowTheArchive");
        await Assert.That(await Count(context, tables)).IsEqualTo(0);
        await Assert.That(await Count(context, databases)).IsEqualTo(0);

        await migrator.MigrateAsync();
        await Assert.That(await Count(context, tables)).IsEqualTo(15);
        await Assert.That(await Count(context, databases)).IsEqualTo(1);
    }

    // Going back drops columns, and the template has statistics on every column so that no query
    // in a test is the first to need them. SQL Server will not drop a column that has them.
    static async Task Back(ClaimsContext context, IMigrator migrator, string migration)
    {
        await context.Database.ExecuteSqlRawAsync(
            """
            declare @sql nvarchar(max) = N'';
            select @sql += N'drop statistics ' + quotename(object_name(s.object_id)) + N'.' + quotename(s.name) + N';'
            from sys.stats s
            join sys.objects o on o.object_id = s.object_id
            where s.user_created = 1 and o.is_ms_shipped = 0;
            exec sp_executesql @sql;
            """);
        await migrator.MigrateAsync(migration);
    }

    static Task<int> Count(ClaimsContext context, FormattableString sql) =>
        context.Database
            .SqlQuery<int>(sql)
            .SingleAsync();
}
