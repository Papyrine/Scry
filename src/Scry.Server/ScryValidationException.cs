namespace Scry;

/// <summary>
/// Thrown when an incoming query violates the allow-list or a resource limit. The executor fails
/// closed: the query is rejected before any expression is rebound or executed.
/// </summary>
public sealed class ScryValidationException(string message) :
    Exception(Bounded(message))
{
    /// <summary>
    /// The most of a message that is kept. A rejection names what it rejected, and what it rejected
    /// is often the client's own text — a root name, a member path, a constant — so an unbounded
    /// message would hand a client a way to have its own megabytes echoed into the response body,
    /// the audit trail, and the trace. No message of the server's own comes near the bound.
    /// </summary>
    public const int MaxMessageLength = 1024;

    static string Bounded(string message)
    {
        if (message.Length <= MaxMessageLength)
        {
            return message;
        }

        return string.Concat(message.AsSpan(0, MaxMessageLength), "…");
    }

    /// <summary>
    /// True when the rejection is attributed to the request's schema stamp differing from the
    /// server's — a stale client rather than an invalid query. Set by <see cref="ScryProcessor"/>;
    /// the HTTP endpoint reports it as <see cref="ScryErrorCode.StaleClient"/> in place of
    /// <see cref="ScryErrorCode.Validation"/>.
    /// </summary>
    public bool StaleClient { get; init; }

    /// <summary>
    /// True when the query was refused for the way it travelled rather than for what it asked: it
    /// compared a <c>[Sensitive]</c> member against a constant while being asked as a URL. The HTTP
    /// endpoint forwards it as <see cref="ScryError.RequiresBody"/>, and a client re-sends the same
    /// request in a body rather than failing.
    /// </summary>
    public bool RequiresBody { get; init; }

    /// <summary>
    /// What was wrong with a command's payload, member by member, where it broke the command's own
    /// rules: its DataAnnotations, or an <see cref="ICommandValidator{TCommand}"/>. Reported as
    /// <see cref="ScryErrorCode.InvalidPayload"/>, carrying these, in place of
    /// <see cref="ScryErrorCode.Validation"/>. Null for every other rejection.
    /// </summary>
    public IReadOnlyList<CommandError>? Errors { get; init; }

    /// <summary>
    /// True when what was refused is the paging cursor the query was sent with, and nothing else
    /// about it. Reported as <see cref="ScryErrorCode.InvalidCursor"/> in place of
    /// <see cref="ScryErrorCode.Validation"/>, so a client can tell a place that was lost, which
    /// reading the first page again recovers, from a query that will never be accepted.
    /// </summary>
    public bool InvalidCursor { get; init; }

    /// <summary>
    /// True when the query was refused for not being on the host's list of trusted queries, and nothing
    /// else about it was judged. Reported as <see cref="ScryErrorCode.UnlistedQuery"/> in place of
    /// <see cref="ScryErrorCode.Validation"/>. Which part of it was unknown is in
    /// <see cref="ScryAuditEntry.UnlistedReason"/>, and not in the message.
    /// </summary>
    public bool Unlisted { get; init; }
}
