/// <summary>
/// Turns an <see cref="ICachedRowPolicy{T}"/> into an ordinary row policy. What the query carries is a
/// membership test against the keys this scope is known to be allowed — cheap, translatable, and
/// composable wherever a policy applies. The expensive decision runs beside the query, only for rows
/// whose answer is not already known.
/// </summary>
/// <remarks>
/// Being an <see cref="IReturnablePolicy{T}"/> is the whole design: the root, a join's inner side, a
/// narrowing, a membership test and a traversal all apply policies through one place, so a cached one
/// reaches every route to a row without any of them knowing it is cached.
/// </remarks>
sealed class CachedRowPolicyAdapter<TEntity, TKey, TVersion>(
    CachedPolicyRegistration registration,
    Expression<Func<TEntity, TKey>> key,
    Expression<Func<TEntity, TVersion>> version) :
    IReturnablePolicy<TEntity>,
    ICachedPolicyAdapter
    where TEntity : class
    where TKey : notnull
    where TVersion : struct
{
    // Compiled once. Read per undecided row, which on a cold scope is every row there is.
    Func<TEntity, TKey> readKey = key.Compile();
    Func<TEntity, TVersion> readVersion = version.Compile();

    /// <summary>
    /// Reached where a policy is applied without the call's own state — the startup probe, which builds
    /// a traversal to prove it translates. Nothing is being read, so nothing is decided.
    /// </summary>
    public IQueryable<TEntity> Filter(IQueryable<TEntity> source, ScryPolicyContext context) =>
        Apply(source, context, new(), refresh: false);

    /// <inheritdoc/>
    public IQueryable Filter(IQueryable source, ScryPolicyContext context, CachedDecisions decisions, bool refresh) =>
        Apply((IQueryable<TEntity>)source, context, decisions, refresh);

    IQueryable<TEntity> Apply(IQueryable<TEntity> source, ScryPolicyContext context, CachedDecisions decisions, bool refresh)
    {
        // Bound as one parameter rather than written into the statement, so a scope's keys do not
        // become part of the SQL text and one plan serves every caller.
        var predicate = Expression.Lambda<Func<TEntity, bool>>(
            Expression.Call(contains, Allowed(context, decisions, refresh), key.Body),
            key.Parameters[0]);

        return source.Where(predicate);
    }

    /// <summary>
    /// The keys this caller is allowed, as the parameter the membership test binds. Where the call
    /// may bring them up to date, that is put off to where the executor asks the database — after
    /// the query is built, before it runs — and the parameter is filled then; otherwise the store's
    /// current answer fills it now.
    /// </summary>
    Expression Allowed(ScryPolicyContext context, CachedDecisions decisions, bool refresh)
    {
        // Once per call however many sites apply this policy: they are all reading the same query's
        // rows, and a set that moved between them would be two answers to one question.
        if (decisions.Get(registration) is Parameterization.Slot<TKey[]> memo)
        {
            return memo.Parameter;
        }

        var policy = Resolve(context);
        var scopeKey = policy.ScopeKey(context);
        var slot = new Parameterization.Slot<TKey[]>();
        decisions.Set(registration, slot);
        if (refresh)
        {
            decisions.Defer(new Pending(this, slot, policy, scopeKey, context));
        }
        else
        {
            slot.Value = Bounded(registration.Store.Get(registration.Name, scopeKey) ?? CachedPolicyScope.Empty);
        }

        return slot.Parameter;
    }

    TKey[] Bounded(CachedPolicyScope scope)
    {
        var allowed = scope.AllowedKeys.Cast<TKey>().ToArray();
        if (registration.MaxKeys is { } max &&
            allowed.Length > max)
        {
            throw new(
                $"Cached row policy '{registration.Policy.Name}' allows {allowed.Length} rows for one caller, past the configured MaxCachedPolicyKeys of {max}. Every allowed key travels to the database with each query, so a policy that admits an unbounded set is one to write as an ordinary IReturnablePolicy filter instead.");
        }

        return allowed;
    }

    /// <summary>
    /// The bound on the work of a refresh rather than on its result: refused from a count, before a
    /// row is read, since the cost being bounded is the read itself. Counted rather than taken from
    /// the rows because a cold scope's undecided set is the whole table, and the point is not to
    /// materialize one that size to find out.
    /// </summary>
    void Bounded(int undecided, int max)
    {
        if (undecided > max)
        {
            throw new(
                $"Cached row policy '{registration.Policy.Name}' has {undecided} rows to decide for one scope, past the configured MaxCachedPolicyRows of {max}. A scope nothing has been decided for reads and decides every row once, per scope key, so a policy over a table this size is one to write as an ordinary IReturnablePolicy filter instead.");
        }
    }

    sealed class Pending(
        CachedRowPolicyAdapter<TEntity, TKey, TVersion> adapter,
        Parameterization.Slot<TKey[]> slot,
        ICachedRowPolicy<TEntity> policy,
        string scopeKey,
        ScryPolicyContext context) :
        IPendingDecision
    {
        public void Run() =>
            slot.Value = adapter.Bounded(adapter.Refresh(policy, scopeKey, context));

        public async ValueTask RunAsync(Cancel cancel = default) =>
            slot.Value = adapter.Bounded(await adapter.RefreshAsync(policy, scopeKey, context, cancel));
    }

    /// <summary>
    /// Brings a scope up to date and returns it: the rows changed since the last decision, plus the
    /// ones a host threw away, decided and recorded.
    /// </summary>
    /// <remarks>
    /// One caller at a time per scope. A cold scope decides every row, so letting a burst of requests
    /// each do that would multiply the one cost this exists to avoid; the ones that wait find the work
    /// already done.
    /// </remarks>
    CachedPolicyScope Refresh(ICachedRowPolicy<TEntity> policy, string scopeKey, ScryPolicyContext context)
    {
        var gate = registration.Enter(scopeKey);
        try
        {
            gate.Wait();
            try
            {
                for (var attempt = 0;; attempt++)
                {
                    var current = registration.Store.Get(registration.Name, scopeKey) ?? Reserve(scopeKey);
                    var (changed, invalidated) = Undecided(current, context);
                    if (registration.MaxRows is { } max)
                    {
                        Bounded(changed.Count() + (invalidated?.Count() ?? 0), max);
                    }

                    var rows = Merge(changed.ToList(), invalidated?.ToList());
                    if (Round(policy, scopeKey, context, current, rows, last: attempt == 2) is { } answer)
                    {
                        return answer;
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }
        finally
        {
            registration.Leave(scopeKey, gate);
        }
    }

    // The same, with the rows read asynchronously and the gate waited for the same way.
    async ValueTask<CachedPolicyScope> RefreshAsync(ICachedRowPolicy<TEntity> policy, string scopeKey, ScryPolicyContext context, Cancel cancel)
    {
        var gate = registration.Enter(scopeKey);
        try
        {
            await gate.WaitAsync(cancel);
            try
            {
                for (var attempt = 0;; attempt++)
                {
                    var current = registration.Store.Get(registration.Name, scopeKey) ?? Reserve(scopeKey);
                    var (changed, invalidated) = Undecided(current, context);
                    if (registration.MaxRows is { } max)
                    {
                        Bounded(
                            await changed.CountAsync(cancel) + (invalidated is null ? 0 : await invalidated.CountAsync(cancel)),
                            max);
                    }

                    var rows = Merge(
                        await changed.ToListAsync(cancel),
                        invalidated is null ? null : await invalidated.ToListAsync(cancel));
                    if (Round(policy, scopeKey, context, current, rows, last: attempt == 2) is { } answer)
                    {
                        return answer;
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }
        finally
        {
            registration.Leave(scopeKey, gate);
        }
    }

    /// <summary>
    /// One round of a refresh: the undecided rows decided against the state read at the round's
    /// start, and applied under that state's generation. Deciding is the one long window here, and
    /// the host may invalidate rows or the whole scope while it runs; the store then keeps what was
    /// re-pended pending, or drops the round where the scope was forgotten, and the generation it
    /// hands back says so. Null asks for another round to pick those up, so the answer returned
    /// already reflects what the host said meanwhile — bounded by <paramref name="last"/>, for a
    /// host that never stops saying it.
    /// </summary>
    CachedPolicyScope? Round(
        ICachedRowPolicy<TEntity> policy,
        string scopeKey,
        ScryPolicyContext context,
        CachedPolicyScope current,
        List<TEntity> rows,
        bool last)
    {
        if (rows.Count == 0)
        {
            return current;
        }

        var settling = registration.Settling<Unsettled>(scopeKey);
        var known = current.Watermark as TVersion?;
        CatchUp(settling, current);

        var now = Stopwatch.GetTimestamp();
        var pending = current.PendingKeys.Count > 0
            ? new HashSet<object>(current.PendingKeys)
            : null;
        var deciding = new List<TEntity>(rows.Count);
        foreach (var row in rows)
        {
            var read = readVersion(row);
            var rowKey = readKey(row);

            // Rows above the watermark are read again until it passes them; one already decided at the
            // version it still has is not decided again, unless the host has asked for it to be. Seen
            // all the same: a primed row was decided without being read here, and the watermark can
            // only pass a version a read has seen.
            if (settling.Decided.TryGetValue(rowKey, out var decided) &&
                Comparer<TVersion>.Default.Compare(decided, read) == 0 &&
                pending?.Contains(rowKey) != true)
            {
                settling.Seen.TryAdd(read, now);
                continue;
            }

            settling.Decided[rowKey] = read;
            settling.Seen.TryAdd(read, now);
            deciding.Add(row);
        }

        var watermark = Settled(settling, known, now);

        // Every key that was pending has now been decided or found gone, so none of them is still
        // waiting for an answer — unless the host re-pended some meanwhile, which the generation
        // tells the store.
        registration.Store.Apply(
            registration.Name,
            scopeKey,
            new(Decide(policy, deciding, scopeKey, context), watermark, current.PendingKeys)
            {
                Generation = current.Generation
            });

        var applied = registration.Store.Get(registration.Name, scopeKey) ?? CachedPolicyScope.Empty;
        if (applied.Generation == current.Generation || last)
        {
            return applied;
        }

        return null;
    }

    /// <summary>
    /// Brings what this node knows of a scope up to the store's state: emptied where the store has
    /// forgotten the scope since this node last wrote it, then marked with the state now read.
    /// </summary>
    /// <remarks>
    /// The store says where it last forgot the scope: a Cleared past the one last seen here is a
    /// forgetting since, whatever the host pended or primed after it. A store that does not carry
    /// Cleared leaves it zero, and the scope's shape is then all there is to go on — nothing known,
    /// nothing allowed, nothing pending, and a generation that moved — which is also how a scope any
    /// store has evicted reads, since what is read then is one reserved afresh.
    /// </remarks>
    static void CatchUp(Unsettled settling, CachedPolicyScope current)
    {
        var forgotten = current.Cleared > settling.Cleared ||
                        (current.Watermark is null &&
                         settling.Generation != current.Generation &&
                         current.AllowedKeys.Count == 0 &&
                         current.PendingKeys.Count == 0);
        if (forgotten)
        {
            // A scope the host forgot is read whole again, and what was decided of it is gone with it.
            // Rows it invalidated are pending instead, and are decided again by their keys.
            settling.Clear();
        }

        settling.Cleared = current.Cleared;
        settling.Generation = current.Generation;
    }

    // The highest version seen at least the settle window ago, which every writer that took a lower
    // one has had that long to commit. Only ever forward: a row decided out of order cannot pull it
    // back and leave the rows between as already answered. What it passes is forgotten.
    TVersion? Settled(Unsettled settling, TVersion? known, long now)
    {
        var watermark = known;
        foreach (var (seen, at) in settling.Seen)
        {
            if (Stopwatch.GetElapsedTime(at, now) < registration.Settle)
            {
                continue;
            }

            if (watermark is not { } high ||
                Comparer<TVersion>.Default.Compare(seen, high) > 0)
            {
                watermark = seen;
            }
        }

        if (watermark is not { } passed)
        {
            return null;
        }

        foreach (var seen in settling.Seen.Keys.Where(_ => Comparer<TVersion>.Default.Compare(_, passed) <= 0).ToList())
        {
            settling.Seen.Remove(seen);
        }

        foreach (var (rowKey, _) in settling.Decided.Where(_ => Comparer<TVersion>.Default.Compare(_.Value, passed) <= 0).ToList())
        {
            settling.Decided.Remove(rowKey);
        }

        return passed;
    }

    // What a scope has read above its watermark: when each version was first seen, and the version
    // each row was last decided at.
    sealed class Unsettled
    {
        public Dictionary<TVersion, long> Seen { get; } = [];

        public Dictionary<TKey, TVersion> Decided { get; } = [];

        // The scope's generation when this was last written, which moves when the host forgets it.
        public long Generation { get; set; } = -1;

        // The scope's Cleared when this was last written: where the store had last forgotten it.
        public long Cleared { get; set; }

        public void Clear()
        {
            Seen.Clear();
            Decided.Clear();
        }
    }

    /// <inheritdoc/>
    public void Prime(string scopeKey, IEnumerable rows, ScryPolicyContext context)
    {
        var primed = rows.Cast<TEntity>().ToList();
        if (primed.Count == 0)
        {
            return;
        }

        var policy = Resolve(context);
        var gate = registration.Enter(scopeKey);
        try
        {
            gate.Wait();
            try
            {
                var current = registration.Store.Get(registration.Name, scopeKey) ?? Reserve(scopeKey);

                // Each row is recorded as decided at the version it has, as a refresh records what it
                // decides, so the next read finds it answered and decides it only if it has changed
                // since. Not as seen: the watermark may only pass a version a read of every row above
                // it has seen, and these rows are the caller's choice rather than such a read.
                var settling = registration.Settling<Unsettled>(scopeKey);
                CatchUp(settling, current);
                foreach (var row in primed)
                {
                    settling.Decided[readKey(row)] = readVersion(row);
                }

                // No watermark and nothing resolved, for the same reason. Applied under the generation
                // read first, so a scope the host forgets meanwhile is not re-seeded with them; the
                // next refresh then finds it forgotten, and forgets these records with it.
                registration.Store.Apply(
                    registration.Name,
                    scopeKey,
                    new(Decide(policy, primed, scopeKey, context), Watermark: null, Resolved: [])
                    {
                        Generation = current.Generation
                    });
            }
            finally
            {
                gate.Release();
            }
        }
        finally
        {
            registration.Leave(scopeKey, gate);
        }
    }

    // A scope nothing has been said about yet, written to the store as exactly that before a round
    // decides against it: an invalidation the host raises during the round needs a scope to land in,
    // and one the store does not hold has no generation to move.
    CachedPolicyScope Reserve(string scopeKey)
    {
        registration.Store.Apply(registration.Name, scopeKey, new([], Watermark: null, Resolved: []));
        return registration.Store.Get(registration.Name, scopeKey) ?? CachedPolicyScope.Empty;
    }

    List<(object, bool)> Decide(ICachedRowPolicy<TEntity> policy, List<TEntity> rows, string scopeKey, ScryPolicyContext context)
    {
        var decisions = new List<(object, bool)>(rows.Count);
        foreach (var row in rows)
        {
            decisions.Add((readKey(row), policy.Allow(row, scopeKey, context)));
        }

        return decisions;
    }

    ICachedRowPolicy<TEntity> Resolve(ScryPolicyContext context) =>
        (ICachedRowPolicy<TEntity>)(context.Services.GetService(registration.Policy) ??
                                    Activator.CreateInstance(registration.Policy) ??
                                    throw new($"Could not create cached row policy '{registration.Policy.Name}'."));

    /// <summary>
    /// The queries for the rows whose answer is not known: those changed past the watermark — every
    /// row, where there is no watermark yet — and those a host invalidated, where any are.
    /// </summary>
    /// <remarks>
    /// Read straight off the set rather than through the source's policies: a decision is remembered
    /// per scope and shared, so narrowing the rows it is made over by another policy would bake that
    /// caller's view into an answer other callers go on to read. The other policies still apply to the
    /// query itself, where they belong.
    /// </remarks>
    (IQueryable<TEntity> Changed, IQueryable<TEntity>? Invalidated) Undecided(CachedPolicyScope current, ScryPolicyContext context)
    {
        var set = context.Db.Set<TEntity>().AsNoTracking();
        var changed = current.Watermark is TVersion watermark
            ? set.Where(Newer(watermark))
            : set;

        if (current.PendingKeys.Count == 0)
        {
            return (changed, null);
        }

        var pending = current.PendingKeys.Cast<TKey>().ToArray();
        var invalidated = set.Where(
            Expression.Lambda<Func<TEntity, bool>>(
                Expression.Call(contains, Parameterization.Parameterize(pending, typeof(TKey[])), key.Body),
                key.Parameters[0]));

        return (changed, invalidated);
    }

    // A pending row that has since been deleted simply never comes back, which drops its key from
    // the allowed set as surely as a decision against it would have. Deduplicated by key: a row can
    // be both changed and invalidated, and deciding it twice would be work for one answer.
    List<TEntity> Merge(List<TEntity> changed, List<TEntity>? invalidated)
    {
        if (invalidated is null)
        {
            return changed;
        }

        var seen = changed.Select(readKey).ToHashSet();
        changed.AddRange(invalidated.Where(_ => seen.Add(readKey(_))));
        return changed;
    }

    Expression<Func<TEntity, bool>> Newer(TVersion watermark) =>
        Expression.Lambda<Func<TEntity, bool>>(
            Expression.GreaterThan(version.Body, Parameterization.Parameterize(watermark, typeof(TVersion))),
            version.Parameters[0]);

    static MethodInfo contains = typeof(Enumerable)
        .GetMethods()
        .Single(_ => _.Name == nameof(Enumerable.Contains) && _.GetParameters().Length == 2)
        .MakeGenericMethod(typeof(TKey));
}
