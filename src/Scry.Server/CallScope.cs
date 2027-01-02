/// <summary>
/// The per-call state the pipeline threads alongside the query being built: the request-scoped
/// services a policy resolves from, and the HTTP headers it can read and write.
/// </summary>
/// <remarks>
/// Bundled rather than passed as three parameters because every method that needs one needs all
/// three, and they travel together from the transport down to <see cref="ScryPolicyContext"/>. A
/// processor hosted outside the HTTP endpoint supplies empty header dictionaries, so a policy reads
/// nothing and its writes go nowhere rather than faulting.
/// </remarks>
readonly record struct CallScope(
    IServiceProvider Services,
    IHeaderDictionary RequestHeaders,
    IHeaderDictionary ResponseHeaders)
{
    /// <summary>
    /// Where the shapers divert <c>[BinaryTransfer]</c> values, when the transport supplied one. Only
    /// the HTTP endpoints do — multipart is a transport concern, so the public processor surface
    /// leaves this null and stays bit-identical.
    /// </summary>
    public BinaryPartCollector? Binary { get; init; }

    /// <summary>
    /// What each cached row policy answered with during this call. One per call, so the several sites
    /// that can apply the same policy to one query all read the same keys.
    /// </summary>
    public CachedDecisions Cached { get; init; } = new();

    /// <summary>The context and the policies this call's policy applications share.</summary>
    public CallPolicies Policies { get; init; } = new();

    /// <summary>
    /// Whether this call may bring a cached policy's answers up to date, which is every call that
    /// actually reads rows. Building a query without running it neither needs nor earns the work.
    /// </summary>
    public bool EnsureCachedFreshness { get; init; }

    /// <summary>
    /// Set when this call is one run of a live query, which wants to know what the query read so it
    /// can tell which changes are worth running it again for. Null for every other call, which pays
    /// nothing for the question.
    /// </summary>
    public SubscriptionRun? Subscription { get; init; }

    /// <summary>
    /// Where this call's answer is recorded as it is written, when the host turned the disclosure
    /// audit on. Null otherwise, which is the one check every write site makes.
    /// </summary>
    public DisclosureCapture? Disclosure { get; init; }

    /// <summary>
    /// What reports this call, to be told where its query is not on the host's list of trusted queries.
    /// Null for a call that is not reported, such as one showing a query's SQL.
    /// </summary>
    public QueryRecorder? Recorder { get; init; }

    /// <summary>
    /// The query filters every source this call reads is read past: set for a query that asked with
    /// <c>IgnoreQueryFilters</c> and was allowed, and for a command finding its row past them. Null for
    /// every other call, which reads through the model's filters.
    /// </summary>
    public QueryFilterAllowance? LiftedFilters { get; init; }
}
