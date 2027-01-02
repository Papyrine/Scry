namespace Scry;

/// <summary>Where and how <see cref="ScrySqlServerUsageStore"/> keeps client usage.</summary>
public sealed class ScrySqlServerUsageOptions
{
    /// <summary>
    /// The database client usage is kept in: one every node of the deployment reaches. Not one that a
    /// freshness source such as Delta watches, where each write costs every client its next <c>304</c>.
    /// </summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>The schema the tables live in. Letters, digits and underscores.</summary>
    public string Schema { get; set; } = "scry";

    /// <summary>
    /// Whether the store makes its schema and tables on first use. Off, a deployment runs
    /// <see cref="ScrySqlServerUsageStore.Script"/> itself, and the server's login needs no right to
    /// create anything.
    /// </summary>
    public bool CreateTables { get; set; } = true;

    /// <summary>
    /// How long one statement may take. No request waits on any of them: they are made in the
    /// background, and by whoever reads the record.
    /// </summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromMinutes(1);
}
