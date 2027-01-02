namespace Scry;

/// <summary>Wires SQL Server up as where client usage is kept.</summary>
public static class ScrySqlServerUsageExtensions
{
    /// <summary>
    /// Records what each client version sends and keeps it in SQL Server, in tables in
    /// <paramref name="connectionString"/>'s database that every node of the deployment writes to.
    /// </summary>
    /// <param name="options">The server's options.</param>
    /// <param name="connectionString">
    /// The database to keep it in. Not one that a freshness source such as Delta watches, where each
    /// write costs every client its next <c>304</c>.
    /// </param>
    /// <param name="store">The schema the tables live in, whether to create them, and how long to wait.</param>
    /// <param name="configure">What the release is called, and how much is kept.</param>
    public static ScryOptions UseSqlServerClientUsage(
        this ScryOptions options,
        string connectionString,
        Action<ScrySqlServerUsageOptions>? store = null,
        Action<ScryClientUsageOptions>? configure = null)
    {
        var settings = new ScrySqlServerUsageOptions
        {
            ConnectionString = connectionString
        };
        store?.Invoke(settings);
        options.UseClientUsage(new ScrySqlServerUsageStore(settings), configure);
        return options;
    }
}
