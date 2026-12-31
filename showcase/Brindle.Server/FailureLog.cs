/// <summary>
/// Writes every query, attachment fetch and command that failed to the host's log.
/// </summary>
/// <remarks>
/// A client whose query failed is told only that it did: the message is the database's, and may name
/// a table or a column. Scry keeps no log of its own, and hands the real message to the host's
/// auditors instead. Without one, a failure is a 500 nobody can explain, so every host has this one.
/// The request is not written with it, since a constant in a request may be a customer's detail.
/// </remarks>
// begin-snippet: brindleFailureLog
sealed partial class FailureLog(ILogger<FailureLog> log) :
    IScryAuditor
{
    public void Record(ScryAuditEntry entry)
    {
        if (entry.Outcome != ScryQueryOutcome.Failed)
        {
            return;
        }

        var asked = entry switch
        {
            {Command: { } command} => $"command {command.Command}",
            {Attachment: { } attachment} => $"attachment {attachment.Root}.{attachment.Member}",
            {Request: { } request} => $"query on {request.Root}",
            _ => "batch"
        };
        Failed(log, asked, entry.Duration.TotalMilliseconds, entry.Error);
    }

    [LoggerMessage(LogLevel.Error, "Scry {Asked} failed after {Milliseconds:0} ms: {Error}")]
    static partial void Failed(ILogger log, string asked, double milliseconds, string? error);
}
// end-snippet
