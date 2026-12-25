using Brindle.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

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

        await migrator.MigrateAsync("SigningKeys");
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

        await migrator.MigrateAsync("PromiseOnEveryClaim");
        await Assert.That(await Count(context, columns)).IsEqualTo(5);
        await Assert.That(await Count(context, clock)).IsEqualTo(1);

        await migrator.MigrateAsync();
        await Assert.That(await Count(context, columns)).IsEqualTo(4);
        await Assert.That(await Count(context, clock)).IsEqualTo(0);

        // And it still answers: a line for each region, through the model.
        await Assert.That(await context.RegionWorkloads.CountAsync()).IsEqualTo(4);
    }

    static Task<int> Count(ClaimsContext context, FormattableString sql) =>
        context.Database
            .SqlQuery<int>(sql)
            .SingleAsync();
}
