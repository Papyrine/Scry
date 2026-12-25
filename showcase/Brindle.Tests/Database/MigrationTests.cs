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
}
