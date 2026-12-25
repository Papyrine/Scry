using Brindle.Model;
using Microsoft.Data.SqlClient;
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
            await context.Database.ExecuteSqlRawAsync("exec sp_updatestats");
        },
        storage: Storage.FromSuffix<ClaimsContext>(typeof(TestDatabase).Assembly.GetName().Name!.Replace(".", "", StringComparison.Ordinal)),
        timestamp: Built(),
        sqlOptionsBuilder: _ => _.MigrationsAssembly(typeof(Seed).Assembly.GetName().Name));

    public static Task<SqlDatabase<ClaimsContext>> Build(string name) =>
        instance.Build(name);
    // end-snippet

    /// <summary>
    /// An empty database of that name on the same instance, replacing one an earlier run left, and
    /// its connection string. What the migrator is handed by a platform that creates the database
    /// itself.
    /// </summary>
    public static async Task<string> Empty(string name)
    {
        // The files are placed beside the instance's others. Left to itself LocalDB puts a new
        // database in the user's profile folder, and nothing would ever take it away again.
        var file = Path.Combine(instance.StorageDirectory, name);
        await using var connection = new SqlConnection(instance.MasterConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
             if db_id('{name}') is not null
             begin
                 alter database [{name}] set single_user with rollback immediate;
                 drop database [{name}];
             end;
             create database [{name}]
                 on (name = [{name}], filename = '{file}.mdf')
                 log on (name = [{name}_log], filename = '{file}_log.ldf');
             """;
        await command.ExecuteNonQueryAsync();

        return new SqlConnectionStringBuilder(instance.MasterConnectionString)
        {
            InitialCatalog = name
        }.ConnectionString;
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
