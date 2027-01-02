namespace Scry;

/// <summary>
/// What became of a query that is not on the server's list of trusted queries, for being so. Whether it
/// was then answered is <see cref="ScryAuditEntry.Outcome"/>.
/// </summary>
public enum ScryUnlistedOutcome
{
    /// <summary>It was refused, and nothing else about it was looked at.</summary>
    Refused,

    /// <summary>
    /// It was let through, since the list is <see cref="ScryTrustedQueryOptions.ReportOnly"/>.
    /// </summary>
    Reported
}
