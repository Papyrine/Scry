namespace Scry;

/// <summary>
/// How a host tells the server that a cached row policy's answers are out of date, and how it can
/// decide rows ahead of anyone reading them. A version column says a <em>row</em> changed; nothing but
/// this says a <em>grant</em> did.
/// </summary>
/// <remarks>
/// Invalidating is a promise about the future rather than about now: the answer is made again the next
/// time someone reads, and a query already running keeps the answers it started with. That lag is the
/// trade the cache exists to make.
/// </remarks>
public sealed class ScryPolicyCache
{
    Dictionary<Type, CachedPolicyRegistration> registrations;
    ScryChanges changes;

    internal ScryPolicyCache(IEnumerable<CachedPolicyRegistration> registrations, ScryChanges changes)
    {
        this.registrations = registrations.ToDictionary(_ => _.Entity);
        this.changes = changes;
    }

    /// <summary>
    /// Forgets everything decided for one caller, so the next query of theirs decides every row again.
    /// What to call when someone's role changed rather than one grant.
    /// </summary>
    /// <remarks>
    /// Also reported as a change to <typeparamref name="TEntity"/>, so a live query reading it is asked
    /// again: no row was written, but which rows that caller may see is part of its answer.
    /// </remarks>
    public void InvalidateScope<TEntity>(string scopeKey)
    {
        var registration = For<TEntity>();
        registration.Store.InvalidateScope(registration.Name, scopeKey);
        changes.Notify<TEntity>();
    }

    /// <summary>
    /// Forgets what was decided about these rows, for every caller. What to call when a grant on the
    /// rows themselves changed — the version column cannot see that, so nothing else would.
    /// </summary>
    /// <remarks>
    /// Also reported as a change to <typeparamref name="TEntity"/>, as <see cref="InvalidateScope{TEntity}"/> is.
    /// Each key has to be of the key member's own type — an <c>int</c> key is not invalidated by a
    /// <c>long</c> — and one that is not is refused here, before anything is forgotten.
    /// </remarks>
    public void InvalidateRows<TEntity>(IReadOnlyCollection<object> keys)
    {
        var registration = For<TEntity>();

        // Checked at the call, where it can still be refused. Pended, a key of the wrong type would
        // be cast to the key's type by every refresh of every scope, and each would fail before
        // deciding anything: every query of the source a 500, until each scope was invalidated.
        foreach (var key in keys)
        {
            if (key.GetType() != registration.Key)
            {
                throw new ArgumentException($"'{typeof(TEntity).Name}' is keyed by {registration.Key.Name}, so a key of its rows has to be one; {key.GetType().Name} was given.", nameof(keys));
            }
        }

        registration.Store.InvalidateRows(registration.Name, keys);
        changes.Notify<TEntity>();
    }

    /// <summary>
    /// Decides these rows for this caller now, so their first read costs nothing. What to call just
    /// after inserting them, where the work would otherwise land on whoever queries next.
    /// </summary>
    /// <remarks>
    /// The watermark does not move: these are rows chosen by the caller rather than every row up to a
    /// version, so moving it would mark rows nobody has decided as already answered. Instead each row
    /// is remembered as decided at the version it has, and the next read decides it again only where
    /// it has changed since. That memory is this node's: on a server of several nodes sharing a store,
    /// another node's next read decides the rows once more.
    /// </remarks>
    public void Prime<TEntity>(string scopeKey, IEnumerable<TEntity> rows, ScryPolicyContext context)
        where TEntity : class =>
        ((ICachedPolicyAdapter)For<TEntity>().Adapter).Prime(scopeKey, rows, context);

    CachedPolicyRegistration For<TEntity>() =>
        registrations.GetValueOrDefault(typeof(TEntity)) ??
        throw new($"'{typeof(TEntity).Name}' carries no cached row policy, so there is nothing cached about it. Register one with options.AddCachedPolicy.");
}

/// <summary>
/// The part of a cached policy's adapter reachable without naming the types it closed over, which is
/// what lets the cache facade hand it rows.
/// </summary>
interface ICachedPolicyAdapter
{
    /// <summary>
    /// Applies the membership test over what this scope is allowed. Called instead of the
    /// <see cref="IReturnablePolicy{T}"/> method a policy is normally applied through, because what
    /// this needs beyond the context — where to memo the answer, and whether it may be brought up to
    /// date — belongs to the call rather than to the policy, and would otherwise have to be hung off
    /// the context every host-written policy also sees.
    /// </summary>
    IQueryable Filter(IQueryable source, ScryPolicyContext context, CachedDecisions decisions, bool refresh);

    void Prime(string scopeKey, IEnumerable rows, ScryPolicyContext context);
}
