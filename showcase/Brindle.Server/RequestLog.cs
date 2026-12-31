/// <summary>
/// A line in the host's log for everything Scry was asked: what, by whom, how it ended and how long
/// it took. For whoever is watching the host run. It is not the record of what was sent, which is
/// kept apart, in full, and is not a log.
/// </summary>
/// <remarks>
/// At Information, so a host that logs at Warning writes none of it. The request itself is left
/// out, as it is from the failure log: a constant in one may be a customer's detail.
/// </remarks>
// begin-snippet: brindleRequestLog
sealed partial class RequestLog(ILogger<RequestLog> log, IHttpContextAccessor http) :
    IScryAuditor
{
    public void Record(ScryAuditEntry entry)
    {
        if (!log.IsEnabled(LogLevel.Information))
        {
            return;
        }

        var asked = entry switch
        {
            {Command: { } command} => $"command {command.Command}",
            {Attachment: { } attachment} => $"attachment {attachment.Root}.{attachment.Member}",
            {Request: { } request} => $"{(entry.Subscribed ? "live query" : "query")} on {request.Root}",
            {Batch: { } batch} => $"batch of {batch.Queries.Count}",
            _ => "request"
        };
        var user = http.HttpContext?.User;
        Asked(
            log,
            asked,
            user?.Identity?.Name ?? "nobody",
            user?.FindFirst(BrindleRecord.AgentClaim)?.Value,
            entry.Outcome,
            entry.Rows,
            entry.Duration.TotalMilliseconds,
            entry.Disclosure);
    }

    [LoggerMessage(
        LogLevel.Information,
        "Scry {Asked} by {Caller} (agent {Agent}): {Outcome}, {Rows} rows, {Milliseconds:0.0} ms, recorded as {Disclosure}")]
    static partial void Asked(
        ILogger log,
        string asked,
        string caller,
        string? agent,
        ScryQueryOutcome outcome,
        int? rows,
        double milliseconds,
        Guid? disclosure);
}
// end-snippet
