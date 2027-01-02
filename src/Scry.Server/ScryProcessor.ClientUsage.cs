namespace Scry;

public sealed partial class ScryProcessor
{
    // begin-snippet: checkClients
    /// <summary>
    /// Checks what client versions have sent against this server's model and options: what it would
    /// refuse, what it would answer that a client may misread, and which previous names are still asked
    /// for.
    /// </summary>
    /// <param name="usage">What they sent.</param>
    /// <param name="since">
    /// Leaves out what was last sent before this day. What has no day, such as what a test run
    /// exported, is never left out. Null to check all of it.
    /// </param>
    /// <remarks>
    /// Nothing is run and no database is opened: a query is put through the validator and no further.
    /// </remarks>
    public ScryClientReport CheckClients(ScryClientUsage usage, Date? since = null)
        // end-snippet
        =>
            new ClientCheck(schema, options, binder).Run(usage, since);
}
