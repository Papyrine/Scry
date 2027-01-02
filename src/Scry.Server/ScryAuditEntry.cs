namespace Scry;

/// <summary>
/// One query as <see cref="ScryProcessor"/> handled it, reported to every registered
/// <see cref="IScryAuditor"/>. <see cref="Error"/> carries the real failure message — including for
/// outcomes the HTTP endpoint reports to the client as a generic 500 — so the audit trail is where
/// execution failures are readable.
/// </summary>
/// <param name="Request">
/// The deserialized request, exactly as validated — the full query AST. Null for an attachment fetch,
/// which carries no query, and for a batch refused at its envelope, which ran none;
/// <see cref="Attachment"/> or <see cref="Batch"/> describes those instead, and exactly one of the
/// three is ever set.
/// </param>
/// <param name="Outcome">How the query ended.</param>
/// <param name="Duration">
/// Validation through completion. For a stream this spans the whole read, not just query start-up.
/// </param>
public sealed record ScryAuditEntry(
    QueryRequest? Request,
    ScryQueryOutcome Outcome,
    TimeSpan Duration)
{
    /// <summary>
    /// The attachment fetched, when the entry describes one rather than a query: which member of which
    /// source, and the row key it was asked for. Null for a query.
    /// </summary>
    /// <remarks>
    /// Worth watching on its own. An attachment is reached by row key through an endpoint of its own,
    /// so a run of rejected or not-found fetches is what key-guessing looks like.
    /// </remarks>
    public AttachmentRequest? Attachment { get; init; }

    /// <summary>
    /// The batch refused whole, when the entry describes a rejection at the envelope — more entries
    /// than the server allows, or a wire version it does not speak — rather than a query. Null
    /// otherwise.
    /// </summary>
    /// <remarks>
    /// One entry for the whole batch, where a batch that ran is audited per entry: what was refused
    /// is the envelope, and a client sending oversized batches is what this makes visible.
    /// </remarks>
    public QueryBatchRequest? Batch { get; init; }

    /// <summary>
    /// The command sent, when the entry describes one rather than a query: its name, id and payload as
    /// the client sent them. Null for a query.
    /// </summary>
    /// <remarks>
    /// A command answered pending is recorded twice: once when it is answered, with
    /// <see cref="CommandStatus"/> <see cref="Scry.CommandStatus.Pending"/>, and once when it finishes —
    /// from a service scope of its own, since the request that sent it is long gone.
    /// </remarks>
    public CommandRequest? Command { get; init; }

    /// <summary>
    /// Where the command stood when this entry was written: pending, completed, or failed. Null for a
    /// command refused before it was accepted, and for a query.
    /// </summary>
    public CommandStatus? CommandStatus { get; init; }

    /// <summary>The result shape, when the query succeeded; null when it never produced one.</summary>
    public ResultKind? Kind { get; init; }

    /// <summary>Whether the rows were streamed rather than materialized into a response.</summary>
    public bool Streamed { get; init; }

    /// <summary>
    /// Whether this was one run of a live query rather than a query asked once. A live query is
    /// recorded every time it runs, first run included — each is a query against the database, with
    /// the policies applied again — so one subscription is as many entries as it had runs, whether or
    /// not the answer had changed and was sent.
    /// </summary>
    /// <remarks>
    /// What asked for the first run was the caller. What asked for each one after it was somebody
    /// else's write, a poll, or a probe — which is the difference worth having when reading the trail.
    /// </remarks>
    public bool Subscribed { get; init; }

    /// <summary>
    /// Rows delivered: a list or page's count, 0 or 1 for a single row, the rows read for a stream —
    /// including one that ended early. Null where rows are not the result (a scalar) or the query
    /// never ran.
    /// </summary>
    public int? Rows { get; init; }

    /// <summary>The rejection or failure message; null on success.</summary>
    public string? Error { get; init; }

    /// <summary>
    /// The limits this query came within <see cref="ScryOptions.LimitWatchFraction" /> of without
    /// exceeding. Null unless that option is set, and null for a rejected query, which broke a limit
    /// rather than approached one.
    /// </summary>
    /// <remarks>
    /// What a limit that only rejects cannot report: how close the traffic it accepts runs to it.
    /// Worth watching before tightening one.
    /// </remarks>
    public IReadOnlyList<ApproachedLimit>? ApproachedLimits { get; init; }

    /// <summary>
    /// True when a rejection was attributed to a stale client (a schema stamp differing from the
    /// server's) rather than an invalid query — the benign explanation. A rejection without it is
    /// the one worth watching.
    /// </summary>
    public bool StaleClient { get; init; }

    /// <summary>
    /// Whether <see cref="Request"/> compares a constant against a member the model marks
    /// <c>[Sensitive]</c>. The constant is in the request as sent: the trail is the host's own, and
    /// reading the query is its point, so nothing is redacted here. An auditor that forwards entries
    /// somewhere such a value must not go — a third-party sink, a store kept longer than the rows —
    /// has this to redact or drop on.
    /// </summary>
    public bool Sensitive { get; init; }

    /// <summary>
    /// The disclosure audit's event for this answer: what the record of everything sent is kept
    /// under. Null where the disclosure audit is off, and where nothing was sent — a query that was
    /// refused or failed, or one run of a live query whose answer had not changed.
    /// </summary>
    public Guid? Disclosure { get; init; }

    /// <summary>
    /// What became of the query for not being on the server's list of trusted queries. Null where it is
    /// on one, and where the server keeps none. See
    /// <see cref="ScryOptions.UseTrustedQueries(Action{ScryTrustedQueryOptions})"/>.
    /// </summary>
    /// <remarks>
    /// A query the list would refuse may be a screen no test opened, or somebody writing one of their
    /// own. What tells them apart is who asked and how often, which is for an auditor to know.
    /// </remarks>
    public ScryUnlistedOutcome? Unlisted { get; init; }

    /// <summary>
    /// Whether it is the query's shape that is not on the list or some of its filters, and then which:
    /// each as the list's file spells it, with no values. Null where <see cref="Unlisted"/> is. The
    /// caller is never told.
    /// </summary>
    public string? UnlistedReason { get; init; }
}
