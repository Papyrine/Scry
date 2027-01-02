/// <summary>
/// Writes a warning to the host's log for every query that is on no list of trusted queries, and what
/// about it was not known. Writes nothing where a host was given no list.
/// </summary>
/// <remarks>
/// The client is told that its query was refused and nothing else, whoever it is and wherever the host
/// runs. This is where whoever wrote the query reads why. The reason names sources, members and
/// operators and holds no value from the request, so it can be kept where the request could not.
/// </remarks>
// begin-snippet: brindleUnlistedLog
sealed partial class UnlistedLog(ILogger<UnlistedLog> log) :
    IScryAuditor
{
    public void Record(ScryAuditEntry entry)
    {
        if (entry.Unlisted is not { } unlisted)
        {
            return;
        }

        Unlisted(log, entry.Request?.Root, unlisted, entry.UnlistedReason);
    }

    [LoggerMessage(LogLevel.Warning, "A query on {Root} is not a trusted query ({Outcome}): {Reason}")]
    static partial void Unlisted(ILogger log, string? root, ScryUnlistedOutcome outcome, string? reason);
}
// end-snippet
