namespace Scry;

/// <summary>Wires PostgreSQL up as where the command mailbox is kept.</summary>
public static class ScryPostgreSqlCommandExtensions
{
    /// <summary>
    /// Turns the command mailbox on and keeps it in PostgreSQL, in a table in
    /// <paramref name="connectionString"/>'s database that every node of the deployment reads.
    /// </summary>
    /// <param name="options">The server's options.</param>
    /// <param name="connectionString">
    /// The database to keep the mailbox in. The application's own is the usual choice: a command is
    /// then refused only where the database its handler needs is down too.
    /// </param>
    /// <param name="store">The schema the table lives in, whether to create it, and how long to wait.</param>
    /// <param name="configure">The mailbox's own settings: how long outcomes are kept, which commands are.</param>
    public static ScryOptions UsePostgreSqlCommandMailbox(
        this ScryOptions options,
        string connectionString,
        Action<ScryPostgreSqlCommandOptions>? store = null,
        Action<ScryCommandMailboxOptions>? configure = null)
    {
        var settings = new ScryPostgreSqlCommandOptions
        {
            ConnectionString = connectionString
        };
        store?.Invoke(settings);

        // Made here rather than by the container, so that a processor built by hand — which has no
        // container — keeps commands in the same store one built by AddScry does. It holds no
        // connection until it is used.
        var kept = new ScryPostgreSqlCommandStore(settings);
        options.UseCommandMailbox(
            _ => _.GetService<ScryPostgreSqlCommandStore>() ?? kept,
            _ => _.TryAddSingleton(kept),
            configure);
        return options;
    }
}
