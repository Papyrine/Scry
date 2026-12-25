namespace Brindle.Database;

/// <summary>How every host opens Brindle's database, so that no two of them open it differently.</summary>
public static class BrindleDatabase
{
    /// <summary>The connection string name every host reads: <c>ConnectionStrings:Brindle</c>.</summary>
    public const string ConnectionName = "Brindle";

    /// <summary>
    /// The name of the second database, which holds the disclosure record. It is apart from the first
    /// because every recorded read is a write, and a write to the claims database would move the change
    /// marker the caches and live queries watch.
    /// </summary>
    public const string RecordConnectionName = "BrindleRecord";

    /// <summary>What a developer's machine runs against when nothing says otherwise.</summary>
    public const string LocalConnection =
        @"Server=(LocalDB)\MSSQLLocalDB;Database=Brindle;Integrated Security=true;TrustServerCertificate=true";

    /// <summary>
    /// Whether that connection string names a LocalDB instance: a developer's machine or a test run,
    /// and so somewhere a database may be thrown away.
    /// </summary>
    public static bool IsLocalDb(string connectionString) =>
        new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString)
            .DataSource
            .StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase);

    /// <summary>SQL Server, with the migrations found in this assembly.</summary>
    /// <remarks>
    /// No retrying execution strategy, on purpose: one refuses a transaction the caller began, and a
    /// command runs inside exactly that. A database that is waking up is waited for by the connection
    /// itself, through <c>ConnectRetryCount</c> and <c>Connect Timeout</c> in the connection string.
    /// </remarks>
    // begin-snippet: brindleUseBrindle
    public static DbContextOptionsBuilder UseBrindle(this DbContextOptionsBuilder builder, string connectionString) =>
        builder.UseSqlServer(
            connectionString,
            _ => _.MigrationsAssembly(typeof(BrindleDatabase).Assembly.GetName().Name));
    // end-snippet
}
