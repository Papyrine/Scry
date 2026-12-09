namespace Scry;

/// <summary>Where and how <see cref="ScrySqlServerCommandStore"/> keeps the command mailbox.</summary>
public sealed class ScrySqlServerCommandOptions
{
    /// <summary>
    /// The database the mailbox is kept in: one every node of the deployment reaches. The
    /// application's own is the usual choice.
    /// </summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>The schema the table lives in. Letters, digits and underscores.</summary>
    public string Schema { get; set; } = "scry";

    /// <summary>
    /// Whether the store makes its schema and table on first use. Off, a deployment runs
    /// <see cref="ScrySqlServerCommandStore.Script"/> itself, and the server's login needs no right to
    /// create anything.
    /// </summary>
    public bool CreateTables { get; set; } = true;

    /// <summary>
    /// How long one statement may take. A command is refused where accepting it takes longer, so this
    /// is also how long a sender waits on a database that is not answering.
    /// </summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(15);
}
