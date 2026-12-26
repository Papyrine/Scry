namespace Brindle.Database;

/// <summary>
/// What <c>dotnet ef</c> builds the context with. Scaffolding a migration compares the model with the
/// last snapshot and never opens a connection, so the connection string here is only ever used by
/// <c>dotnet ef database update</c>, which the migrator replaces.
/// </summary>
// ReSharper disable once UnusedType.Global
sealed class DesignTimeFactory :
    IDesignTimeDbContextFactory<ClaimsContext>
{
    public ClaimsContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ClaimsContext>();
        options.UseBrindle(BrindleDatabase.LocalConnection);
        return new(options.Options);
    }
}
