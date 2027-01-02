/// <summary>
/// Orchestrates the full server pipeline for one request: validate against the allow-list, resolve
/// the source, apply the row policy, rebind the AST to an EF query, execute, and shape the result.
/// </summary>
/// <param name="schema">The allow-list.</param>
/// <param name="options">The limits.</param>
/// <param name="trusted">The queries the host's clients were built to ask. Null where any may be asked.</param>
sealed class QueryExecutor(Schema schema, ScryOptions options, TrustedQueries? trusted)
{
    QueryValidator validator = new(schema, options);

    /// <summary>
    /// A list result that has not been read yet: the row source, how to shape each row, and whether
    /// the rows arrive as <see cref="DistinctRow"/> records rather than shaped arrays. Materializing it
    /// and streaming it differ only in how the rows are pulled, so both go through one pipeline walk.
    /// <paramref name="MaxRows"/> is how many of a list's rows may be read before the query is refused,
    /// where <see cref="Capped"/> has asked the database for one more than that.
    /// <paramref name="Asked"/> is the most rows the database was asked for, where <see cref="OneMore"/>
    /// has said, so that what has read them all knows there are none behind them.
    /// </summary>
    internal readonly record struct RowSet(
        IQueryable Rows,
        ProjectionPlan Plan,
        bool Deduplicated,
        BinaryPartCollector? Binary = null,
        int? MaxRows = null,
        int? Asked = null);

    /// <summary>
    /// A page's rows, already read, plus what the envelope around them says. Read rather than unread
    /// because a page is bounded and its extra row has to be fetched to know whether a further page
    /// exists — so unlike a <see cref="RowSet"/> there is nothing left to defer.
    /// </summary>
    internal readonly record struct PageSet(
        IReadOnlyList<object?[]> Rows,
        ProjectionPlan Plan,
        bool HasMore,
        string? Cursor,
        string? Previous,
        BinaryPartCollector? Binary = null);

    /// <summary>
    /// What a folding terminal produced, before anything has been written: a scalar's value, or the one
    /// row and the plan that shapes it. Held unserialized like a <see cref="RowSet"/> is unread, so the
    /// buffered path writes it straight into the response and the general path builds the
    /// <see cref="JsonElement"/> it returns from the same thing.
    /// </summary>
    internal readonly record struct Terminal(
        ResultKind Kind,
        object? Value,
        object?[]? Row,
        ProjectionPlan? Plan,
        BinaryPartCollector? Binary,
        bool Multiple = false);

    public QueryResponse Execute(QueryRequest request, DbContext db, CallScope scope)
    {
        var plan = Walk(request, db, scope);
        Prepare(plan, scope);
        var capture = scope.Disclosure?.Recording;
        if (plan.Fold is { } fold)
        {
            return Materialize(Disclosed(fold.Finish(fold.Run()), capture));
        }

        if (plan.Page is { } page)
        {
            return Envelope(Disclosed(page.Finish(page.Rows.ToList()), capture));
        }

        var set = Capped(request, plan.Rows!.Value);
        capture?.Begin(ScryDisclosureKind.List);
        var shaped = new List<Dictionary<string, object?>>();
        foreach (var row in set.Rows)
        {
            if (shaped.Count == set.MaxRows)
            {
                throw TooManyRows(shaped.Count);
            }

            shaped.Add(ShapeRow(row!, set, capture));
        }

        return ListResponse(shaped);
    }

    /// <summary>
    /// <see cref="Execute"/> with every question the database is asked awaited rather than blocked
    /// on: the cached policies brought up to date, the probes, and the query itself.
    /// </summary>
    public async ValueTask<QueryResponse> ExecuteAsync(QueryRequest request, DbContext db, CallScope scope, Cancel cancel)
    {
        var plan = Walk(request, db, scope);
        ListenFor(plan, db, scope);
        await PrepareAsync(plan, scope, cancel);
        var capture = scope.Disclosure?.Recording;
        if (plan.Fold is { } fold)
        {
            return Materialize(Disclosed(fold.Finish(await fold.RunAsync(cancel)), capture));
        }

        if (plan.Page is { } page)
        {
            return Envelope(Disclosed(page.Finish(await Execution.ReadAsync(page.Rows, cancel)), capture));
        }

        var set = Capped(request, plan.Rows!.Value);
        capture?.Begin(ScryDisclosureKind.List);
        var shaped = new List<Dictionary<string, object?>>();
        await foreach (var row in Enumerate(set, cancel))
        {
            shaped.Add(ShapeRow(row, set, capture));
        }

        return ListResponse(shaped);
    }

    // What the general path hands the disclosure audit, where it is on: the same units the writer
    // would have recorded, taken from the same projected values before they are shaped into the
    // dictionaries the serializer reads.
    static Terminal Disclosed(Terminal terminal, DisclosureCapture? capture)
    {
        if (capture is null)
        {
            return terminal;
        }

        if (terminal.Kind == ResultKind.Scalar)
        {
            capture.Begin(ScryDisclosureKind.Scalar);
            capture.AddScalar(terminal.Value);
            return terminal;
        }

        // A single row the query matched none of is an answer too, and is recorded as one with no
        // unit: the caller learned there was nothing.
        capture.Begin(ScryDisclosureKind.Single);
        if (terminal.Row is { } row)
        {
            capture.AddRow(terminal.Plan!, row);
        }

        return terminal;
    }

    static PageSet Disclosed(PageSet paged, DisclosureCapture? capture)
    {
        if (capture is null)
        {
            return paged;
        }

        capture.Begin(ScryDisclosureKind.Page);
        foreach (var row in paged.Rows)
        {
            capture.AddRow(paged.Plan, row);
        }

        return paged;
    }

    static Dictionary<string, object?> ShapeRow(object row, RowSet set, DisclosureCapture? capture)
    {
        if (capture is null)
        {
            return ShapeRow(row, set);
        }

        var values = ResponseWriter.Row(row, set);
        capture.AddRow(set.Plan, values);
        return Shape(values, set.Plan, set.Binary);
    }

    static QueryResponse Envelope(PageSet paged)
    {
        var envelope = new ScryPage<Dictionary<string, object?>>(
            [.. paged.Rows.Select(_ => Shape(_, paged.Plan, paged.Binary))],
            paged.HasMore,
            paged.Cursor)
        {
            Previous = paged.Previous
        };
        return QueryResponse.Create(
            ResultKind.Page,
            JsonSerializer.SerializeToElement(envelope, ScryJson.Options));
    }

    static QueryResponse ListResponse(List<Dictionary<string, object?>> shaped) =>
        QueryResponse.Create(
            ResultKind.List,
            JsonSerializer.SerializeToElement(shaped, ScryJson.Options));

    /// <summary>
    /// Everything the database is asked before the query itself: the cached policies brought up to
    /// date, then each probe in the order the walk met it. Both are questions a plan holds unasked,
    /// so the blocking surface and the endpoint each ask them their own way.
    /// </summary>
    static void Prepare(Plan plan, CallScope scope)
    {
        scope.Cached.Refresh();
        foreach (var probe in plan.Probes)
        {
            probe.Ensure();
        }
    }

    // Read off the plan rather than the request: by now the policies are in the query, so a table
    // only a policy reads is one the live query listens for. The probes apply subsets of the same
    // policies, so they name nothing the query itself does not.
    static void ListenFor(Plan plan, DbContext db, CallScope scope)
    {
        if (scope.Subscription is { } subscription)
        {
            subscription.Dependencies = DependencyWalker.Read(
                db.Model,
                [plan.Fold?.Query.Expression, plan.Fold?.Call, plan.Page?.Rows.Expression, plan.Rows?.Rows.Expression]);
        }
    }

    static async ValueTask PrepareAsync(Plan plan, CallScope scope, Cancel cancel)
    {
        await scope.Cached.RefreshAsync(cancel);
        foreach (var probe in plan.Probes)
        {
            await probe.EnsureAsync(cancel);
        }
    }

    /// <summary>
    /// Executes like <see cref="Execute"/>, but writes the complete response envelope straight into
    /// <paramref name="output"/> — every result kind, never passing through dictionaries or a
    /// <see cref="JsonElement"/>. The returned row count is what the result counts: the rows written
    /// for a list or page, one or none for a single row, and nothing for a scalar, which folds the
    /// rows away.
    /// </summary>
    /// <remarks>
    /// This is also the only place that knows the projection plan before the first row is read, so it
    /// is where <paramref name="spill"/> is told whether it may send anything early. The decision is
    /// the plan's rather than the data's — the same rule <c>StreamBufferedAsync</c> applies to a different
    /// question — because a plan carrying no binary slot can never produce a part, and so can never
    /// need one to precede JSON that has already gone out.
    /// </remarks>
    public async ValueTask<(ResultKind Kind, int? Rows)> ExecuteBufferedAsync(
        QueryRequest request,
        DbContext db,
        CallScope scope,
        string stamp,
        IReadOnlyList<EnumAlias>? aliases,
        IBufferWriter<byte> output,
        ResponseSpill? spill,
        Cancel cancel)
    {
        var plan = Walk(request, db, scope);
        ListenFor(plan, db, scope);
        await PrepareAsync(plan, scope, cancel);

        // Told what kind of answer this is before the writer's first row: a response that is sent as
        // it is written has its record begun before its end is known.
        var capture = scope.Disclosure?.Recording;

        // A terminal folded its rows away, so there is nothing to spill and permission stays withheld.
        if (plan.Fold is { } fold)
        {
            var folded = fold.Finish(await fold.RunAsync(cancel));
            capture?.Begin(Disclosure(folded.Kind));
            return (folded.Kind, ResponseWriter.WriteTerminal(output, folded, stamp, aliases, capture));
        }

        if (plan.Page is { } page)
        {
            var paged = page.Finish(await Execution.ReadAsync(page.Rows, cancel));
            spill?.AllowSpill(paged.Plan.BinarySlots is null);
            capture?.Begin(ScryDisclosureKind.Page);
            return (
                ResultKind.Page,
                await ResponseWriter.WritePageAsync(output, spill, paged, stamp, aliases, capture, cancel));
        }

        var rowSet = Capped(request, plan.Rows!.Value);
        spill?.AllowSpill(rowSet.Plan.BinarySlots is null);
        capture?.Begin(ScryDisclosureKind.List);
        return (
            ResultKind.List,
            await ResponseWriter.WriteListAsync(output, spill, rowSet, stamp, aliases, capture, cancel));
    }

    static ScryDisclosureKind Disclosure(ResultKind kind)
    {
        if (kind == ResultKind.Scalar)
        {
            return ScryDisclosureKind.Scalar;
        }

        return ScryDisclosureKind.Single;
    }

    /// <summary>
    /// Prepares a list-shaped query for streaming. Everything a request can be rejected for has already
    /// happened by the time this returns — validation runs to completion before anything is rebound —
    /// so a caller that has a <see cref="RowSet"/> in hand can commit to a success status before
    /// writing a row.
    /// </summary>
    /// <remarks>
    /// The database is asked for one row past <see cref="ScryOptions.MaxStreamRows"/>, and the row
    /// arriving is refused by what reads the stream, which has its own words for it and its own way of
    /// reporting it. So <see cref="RowSet.MaxRows"/>, which is a list's, is not set.
    /// </remarks>
    public RowSet Stream(QueryRequest request, DbContext db, CallScope scope)
    {
        var plan = Walk(request, db, scope);
        var set = Streamable(plan);
        Prepare(plan, scope);
        return OneMore(request, set, options.MaxStreamRows);
    }

    /// <summary>The same, awaiting what the database is asked before the first row.</summary>
    public async ValueTask<RowSet> StreamAsync(QueryRequest request, DbContext db, CallScope scope, Cancel cancel)
    {
        var plan = Walk(request, db, scope);
        var set = Streamable(plan);
        await PrepareAsync(plan, scope, cancel);
        return OneMore(request, set, options.MaxStreamRows);
    }

    static RowSet Streamable(Plan plan)
    {
        if (plan.Rows is { } set)
        {
            return set;
        }

        // A page is bounded and answered whole, so it is as unstreamable as a folding terminal and
        // says so the same way.
        var kind = plan.Page is null ? plan.Fold!.Value.Kind : ResultKind.Page;
        throw new ScryValidationException(
            $"Only a query that returns rows can be streamed; this one returns {kind}. Drop the terminal operator, or use the non-streaming endpoint.");
    }

    /// <summary>
    /// Pulls a <see cref="RowSet"/>'s rows without materializing them. A provider that enumerates
    /// asynchronously — every EF one does — is read that way, so a streamed response never buffers the
    /// result server-side and never blocks a request thread on the database. An in-memory source (a
    /// POCO one) has nothing to await and is read directly.
    /// </summary>
    /// <remarks>
    /// Rows are given up on part way where an answer reaches its size limit, and where whoever is reading
    /// stops. Every read of them is through here, so here is where the database is told:
    /// see <see cref="GiveUp"/>.
    /// </remarks>
    public static IAsyncEnumerable<object> Enumerate(RowSet set, Cancel cancel)
    {
        var rows = enumerators.GetOrAdd(set.Rows.ElementType, Enumerator)(set.Rows, set.Asked, cancel);
        if (set.MaxRows is { } limit)
        {
            return Limited(rows, limit);
        }

        return rows;
    }

    // Thrown in place of the row past the limit, so that row is never written and never recorded as
    // sent. The query asked for no more than that one, so there is nothing left behind it to read.
    static async IAsyncEnumerable<object> Limited(IAsyncEnumerable<object> rows, int limit)
    {
        var count = 0;
        await foreach (var row in rows)
        {
            if (count++ == limit)
            {
                throw TooManyRows(limit);
            }

            yield return row;
        }
    }

    static ScryValidationException TooManyRows(int limit) =>
        new($"The query returned more than the maximum of {limit} rows in one list. Ask for fewer rows, or page it.");

    // One closed enumerator per element type, held as a delegate rather than a MethodInfo: a list or a
    // stream reads its rows through here once per request, and a reflective invoke would box the
    // cancellation and build an argument array for each. The typed method takes the untyped query and
    // casts inside, since a delegate cannot bind an IQueryable argument to an IQueryable<T> parameter.
    // Bounded, because the element type is one the request chose: a deduplicated projection closes a
    // row type over whatever member types it names.
    static BoundedTypeCache<Func<IQueryable, int?, Cancel, IAsyncEnumerable<object>>> enumerators = new(1024);

    static MethodInfo enumerateTyped = typeof(QueryExecutor)
        .GetMethod(nameof(EnumerateTyped), BindingFlags.NonPublic | BindingFlags.Static)!;

    static Func<IQueryable, int?, Cancel, IAsyncEnumerable<object>> Enumerator(Type element) =>
        QueryComposition.Close(enumerateTyped, element)
            .CreateDelegate<Func<IQueryable, int?, Cancel, IAsyncEnumerable<object>>>();

    static async IAsyncEnumerable<object> EnumerateTyped<T>(IQueryable untyped, int? asked, [EnumeratorCancellation] Cancel cancel)
    {
        var rows = (IQueryable<T>)untyped;
        if (rows is IAsyncEnumerable<T> asynchronous)
        {
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            var enumerator = asynchronous.GetAsyncEnumerator(reading.Token);

            // Left true by a caller that took a row and never came back for the next. A read that ended or
            // failed has nothing more to be sent, and nor has one at the last row it was asked for, which
            // is where a row limit refuses it.
            var unread = false;
            var count = 0;
            try
            {
                while (await enumerator.MoveNextAsync())
                {
                    unread = ++count != asked;
                    yield return enumerator.Current!;
                    unread = false;
                }
            }
            finally
            {
                if (unread)
                {
                    await GiveUp(enumerator, reading);
                }
                else
                {
                    await enumerator.DisposeAsync();
                }
            }

            yield break;
        }

        foreach (var row in rows)
        {
            cancel.ThrowIfCancellationRequested();
            yield return row!;
        }
    }

    // The most rows a driver is asked for after it has been told to stop. PostgreSQL's hands out what it
    // already holds before it looks at the token, which is 8 KB of rows, and so never this many. One that
    // does not look at all is closed after them, as it would have been without being asked.
    const int heldRows = 1000;

    /// <summary>
    /// Ends a read that has rows still to come, as it is ended where the caller leaves: its token is
    /// cancelled and it is asked for the next row, which is when a driver looks at the token and tells the
    /// database to stop.
    /// </summary>
    /// <remarks>
    /// Closing the reader alone is not enough. Both SQL Server's client and PostgreSQL's read what is left
    /// of the answer before they close it, so a response refused at its first thousand rows would wait for
    /// the rest of the table, with a thread held for it on SQL Server.
    /// </remarks>
    static async ValueTask GiveUp<T>(IAsyncEnumerator<T> rows, CancellationTokenSource reading)
    {
        try
        {
            await using (rows)
            {
                await reading.CancelAsync();
                for (var i = 0; i < heldRows && await rows.MoveNextAsync(); i++)
                {
                }
            }
        }
        catch (Exception)
        {
            // The database saying that it stopped. Why the read was given up on is on its way to the
            // caller already, and this would replace it.
        }
    }

    /// <summary>The same, for a row already read out into its values.</summary>
    internal static Dictionary<string, object?> ShapeValues(object?[] values, RowSet set) =>
        Shape(values, set.Plan, set.Binary);

    /// <summary>Shapes one row of a <see cref="RowSet"/> into its response object.</summary>
    internal static Dictionary<string, object?> ShapeRow(object row, RowSet set)
    {
        if (set.Deduplicated)
        {
            return Shape(ExpressionBuilder.ReadDistinctRow(row), set.Plan, set.Binary);
        }

        return Shape((object?[]) row, set.Plan, set.Binary);
    }

    /// <summary>
    /// Builds a request into its EF query without executing it — for reading back the SQL it would
    /// run. A terminal folds the rows to a value the database has to be asked for, so a request
    /// carrying one is refused rather than run: a preview that executed would not be one.
    /// </summary>
    public RowSet Build(QueryRequest request, DbContext db, CallScope scope)
    {
        if (Walk(request, db, scope, buildOnly: true).Rows is { } rows)
        {
            return Capped(request, rows);
        }

        throw new ScryValidationException("The query produced no rows to read SQL from.");
    }

    /// <summary>
    /// What one request resolved to, short of running it: the probes to ask first, in the order the
    /// walk met them, and then exactly one of a call the provider folds to a value or a row, a page to
    /// read, or the unread rows of a list. Held unrun so the two ways of running a request — blocking,
    /// for a processor hosted outside HTTP, and awaiting, for the endpoint — differ only in how the
    /// database is asked, never in what.
    /// </summary>
    readonly record struct Plan(
        IReadOnlyList<DeniedRowProbe> Probes,
        Fold? Fold,
        PagePlan? Page,
        RowSet? Rows);

    /// <summary>
    /// A folding terminal, unrun: the call that answers it, over the query it folds. A scalar's call
    /// answers with the value; a single row's answers with the shaped <c>object[]</c> that
    /// <paramref name="Plan"/> describes, or with the <see cref="DistinctRow"/> holding those values
    /// where <paramref name="Deduplicated"/>. Where <paramref name="UpToTwo"/>, the call is a query
    /// of at most two rows, read whole: what <c>Single</c> is answered from.
    /// </summary>
    internal readonly record struct Fold(
        IQueryable Query,
        MethodCallExpression Call,
        ProjectionPlan? Plan,
        BinaryPartCollector? Binary,
        bool Deduplicated = false,
        bool UpToTwo = false)
    {
        public object? Run() =>
            UpToTwo
                ? Execution.ReadRows(Query, Call)
                : Execution.Run(Query, Call);

        public ValueTask<object?> RunAsync(Cancel cancel) =>
            UpToTwo
                ? Execution.ReadRowsAsync(Query, Call, cancel)
                : Execution.RunAsync(Query, Call, cancel);

        public ResultKind Kind
        {
            get
            {
                if (Plan is null)
                {
                    return ResultKind.Scalar;
                }

                return ResultKind.Single;
            }
        }

        public Terminal Finish(object? value)
        {
            if (Plan is { } plan)
            {
                if (UpToTwo)
                {
                    // Two rows answer no row, and say so: nothing of either is sent.
                    var rows = (List<object?>)value!;
                    if (rows.Count > 1)
                    {
                        return Single(null, plan, Binary, multiple: true);
                    }

                    value = rows.Count == 0 ? null : rows[0];
                }

                if (value is null)
                {
                    return Single(null, plan, Binary);
                }

                if (Deduplicated)
                {
                    return Single(ExpressionBuilder.ReadDistinctRow(value), plan, Binary);
                }

                return Single((object?[])value, plan, Binary);
            }

            return Scalar(value);
        }
    }

    /// <summary>
    /// A page, unread: the rows to fetch — one more than the page holds, to learn whether a further
    /// page exists — and how what came back becomes the page and its envelope.
    /// </summary>
    internal readonly record struct PagePlan(IQueryable<object?[]> Rows, Func<List<object?[]>, PageSet> Finish);

    /// <summary>
    /// Refuses a query that is not on the host's list of trusted queries, or has
    /// <paramref name="recorder"/> say so where the list only reports. Does nothing where there is no list.
    /// </summary>
    /// <remarks>
    /// Before the validator, whose messages name what they refuse: what is turned away here is told
    /// nothing of the model. What bounds the work it makes is asked first, and needs nothing of the
    /// model either.
    /// </remarks>
    public void EnsureTrusted(QueryRequest request, QueryRecorder? recorder)
    {
        if (trusted is null)
        {
            return;
        }

        validator.EnsureBounded(request);
        if (trusted.Missing(request) is not { } reason)
        {
            return;
        }

        if (trusted.ReportOnly)
        {
            recorder?.Unlisted(ScryUnlistedOutcome.Reported, reason);
            return;
        }

        recorder?.Unlisted(ScryUnlistedOutcome.Refused, reason);
        throw new ScryValidationException(TrustedQueries.Refusal)
        {
            Unlisted = true
        };
    }

    /// <summary>Whether <see cref="EnsureTrusted"/> lets a query through.</summary>
    public bool Trusts(QueryRequest request)
    {
        try
        {
            EnsureTrusted(request, recorder: null);
            return true;
        }
        catch (ScryValidationException)
        {
            return false;
        }
    }

    // Walks the pipeline once and plans exactly one of three things: a folding terminal's call, the
    // unread rows of a list result, which the caller materializes or streams, or a page's fetch.
    //
    // Everything that answers a query comes through here, and so does what shows its SQL. So this is
    // where the list is asked, and where the validator is.
    Plan Walk(
        QueryRequest request,
        DbContext db,
        CallScope scope,
        bool buildOnly = false)
    {
        EnsureTrusted(request, scope.Recorder);
        var source = validator.Validate(request);

        // What the disclosure audit learns while the query is rebound: the members it read, and
        // which rows each row of the answer is read from. Handed over once the walk is whole, so the
        // record of an answer says what it was made of before its first row is written.
        DisclosurePlanner? planner = null;
        if (scope.Disclosure is not null &&
            options.Disclosure is { } audit)
        {
            planner = new(schema, () => db.Model, audit, inMemory: source.Kind == SourceKind.Poco);
            planner.Reads(source.ClrType);
        }

        var plan = Walk(request, db, scope, buildOnly, source, planner);

        // A query that read nothing but sources the host left out of the record is not recorded:
        // settled here, and from here on its capture answers as no capture at all.
        if (planner is not null)
        {
            scope.Disclosure!.Settle(planner);
        }

        return plan;
    }

    Plan Walk(
        QueryRequest request,
        DbContext db,
        CallScope scope,
        bool buildOnly,
        ScrySource source,
        DisclosurePlanner? planner)
    {
        var elementType = source.ClrType;

        // A query that runs reads rows, so a cached policy's answers are brought up to date for it. A
        // SQL preview reads none and leaves them as they are.
        scope = scope with
        {
            EnsureCachedFreshness = !buildOnly
        };

        var policyContext = new ScryPolicyContext(scope.Services, db, scope.RequestHeaders, scope.ResponseHeaders);

        // Decided before anything is resolved, so every source the query reads — the root, a side, a
        // policied navigation's target, a probe — is read past the same filters. The validator has
        // already refused the operator on a host that allows no lifting.
        if (request.Pipeline is [IgnoreQueryFiltersOp, ..])
        {
            var allowance = options.QueryFilters!;
            if (!allowance.Allows(policyContext))
            {
                throw new ScryPermissionException("This caller may not lift the query filters.");
            }

            scope = scope with
            {
                LiftedFilters = allowance
            };
        }

        // Built per request so a node that reads another source resolves it the same way the root was
        // resolved — through the schema, and policy-filtered — rather than reaching a DbSet directly.
        // The same resolution backs a traversal into a policied source, which is read through its
        // policy rather than off the owner it was reached from.
        // The questions asked of the database before the query runs, in the order the walk meets
        // them. A SQL preview runs nothing, so it asks nothing either.
        var probes = new List<DeniedRowProbe>();
        var resolve = (string name) =>
        {
            // A membership set reads the other source as a list, so its list position answers for
            // it — asked about the source whole, since the filter a membership test carries is
            // applied where the set is built, after this. Erring wide is the documented direction.
            if (!buildOnly &&
                schema.TryGetSource(name, out var setSource) &&
                ProbeSideSource(setSource, db, scope) is { } setProbe)
            {
                probes.Add(setProbe);
            }

            Reads(planner, name);
            return ResolveSource(name, db, scope);
        };
        var builder = new ExpressionBuilder(
            schema,
            options,
            resolve,
            // A traversal into a source whose policy reports denials plans a question about it as it
            // is built, asked with the others before anything this query runs.
            new(
                schema,
                () => db.Model,
                (name, include) =>
                {
                    Reads(planner, name);
                    return ResolveSource(name, db, scope, include);
                },
                buildOnly ? null : probes),
            // Decides each command's capability once for this call, however often the query reads it.
            new(schema, policyContext, options.DefaultRefusal),
            planner,
            // Asks each mask policy once for this call, however many members it decides.
            new(policyContext));

        var query = Resolve(source, db, scope);
        query = ApplyPolicy(query, source, db, scope);
        // How much of the policy chain the query already carries, so narrowing to a subclass applies
        // only what that subclass adds rather than repeating its base's.
        var appliedPolicies = source.Policies.Count;

        GroupByOp? groupBy = null;
        SelectOp? select = null;
        QueryOp? terminal = null;
        Node? groupFilter = null;
        JoinOp? join = null;
        SetOp? set = null;
        // Captured alongside inline application so the page terminal can rebuild the ordering into a
        // total order (append the primary key) and a keyset seek predicate.
        List<(Node Key, bool Descending)> orderings = [];
        // The steps that changed what the rows are — a flatten, a narrowing — for the cursor's
        // ordering stamp, so a cursor issued over the root's rows cannot resume over the element's.
        List<string> steps = [];
        // A cursor can only append its primary-key tiebreak when the ordering is the trailing restricting
        // op (so the query is still IOrderedQueryable) and no offset (Skip/Take) is in play.
        var tailIsOrdered = false;
        var sawSkipOrTake = false;
        // Distinct deduplicates the projected rows, so it is applied after the projection is built
        // rather than inline with the operators over the entity query. Ordering and paging written
        // after it describe those deduplicated values and are held back with it.
        var distinct = false;
        List<QueryOp> afterDistinct = [];
        // What the denied-row probe replays over a root carrying only the policies that hide, to ask
        // whether one that fails the request instead denied a row this query would otherwise have read.
        var probeSteps = new ProbeSteps();

        foreach (var op in request.Pipeline)
        {
            switch (op)
            {
                // A Where after GroupBy filters the groups, not the rows, so it cannot be applied to the
                // entity query — it waits for the grouping to be built. Several of them conjoin.
                case WhereOp having when groupBy is not null:
                    if (groupFilter is null)
                    {
                        groupFilter = having.Predicate;
                    }
                    else
                    {
                        groupFilter = new BinaryNode(BinaryOp.AndAlso, groupFilter, having.Predicate);
                    }
                    break;
                case WhereOp where:
                    tailIsOrdered = false;
                    var filter = builder.BuildPredicate(where.Predicate, elementType);
                    probeSteps.Where(filter);
                    query = Apply(query, "Where", filter);
                    break;
                case ReverseOp:
                    // The declared ordering no longer describes the rows, so a keyset cursor cannot
                    // seek over it; paging falls back to offset.
                    tailIsOrdered = false;
                    query = Reverse(query);
                    break;
                // Over a deduplicated query the ordering describes the projected values, so it is held
                // back and applied to those rather than to the rows that fed them.
                case OrderByOp deduplicated when distinct:
                    afterDistinct.Add(deduplicated);
                    break;
                case SkipOp or TakeOp when distinct:
                    probeSteps.Stop();
                    afterDistinct.Add(op);
                    break;
                case OrderByOp orderBy:
                    // A later OrderBy replaces the ordering before it, as LINQ and EF apply it, so a
                    // cursor seeks over this one alone: seeking over both would go past rows by a key
                    // they are no longer ordered by, and skip or repeat them.
                    orderings.Clear();
                    orderings.Add((orderBy.Key, orderBy.Descending));
                    tailIsOrdered = true;
                    query = ApplyOrder(query, builder.BuildKeySelector(orderBy.Key, elementType), orderBy.Descending, then: false);
                    break;
                case ThenByOp thenBy:
                    orderings.Add((thenBy.Key, thenBy.Descending));
                    tailIsOrdered = true;
                    query = ApplyOrder(query, builder.BuildKeySelector(thenBy.Key, elementType), thenBy.Descending, then: true);
                    break;
                case SkipOp skip:
                    sawSkipOrTake = true;
                    tailIsOrdered = false;
                    // Paging selects among the rows that matched, so nothing after it says which rows
                    // the query asked for: the probe keeps the filters written before it and asks about
                    // the unpaged set, which is the set a policy denying a row would have hidden from.
                    probeSteps.Stop();
                    query = ApplyPaging(query, "Skip", skip.Count);
                    break;
                case TakeOp take:
                    sawSkipOrTake = true;
                    tailIsOrdered = false;
                    probeSteps.Stop();
                    query = ApplyPaging(query, "Take", take.Count);
                    break;
                case OfTypeOp narrowed:
                    tailIsOrdered = false;
                    if (!schema.TryGetSource(narrowed.Type, out var derived))
                    {
                        throw new ScryValidationException($"Unknown source '{narrowed.Type}'.");
                    }

                    query = QueryComposition.Compose(
                        query,
                        QueryComposition.Call("OfType", [derived.ClrType], query.Expression));
                    steps.Add($"narrow {narrowed.Type}");

                    // The derived type's own policies apply on top of the base's. Both narrow, so the
                    // rows that survive are those a direct query of either source would have returned.
                    probeSteps.Narrow(derived, appliedPolicies);
                    query = ApplyPolicies(query, derived, appliedPolicies, db, scope);
                    appliedPolicies = derived.Policies.Count;
                    elementType = derived.ClrType;
                    break;

                case SelectManyOp flatten:
                    tailIsOrdered = false;
                    // An ordering written before the flatten ordered the rows it consumed, not the
                    // elements, so it is no key a cursor over the elements can seek by.
                    orderings.Clear();
                    // The rows are the collection's from here on, not the root's.
                    probeSteps.Stop();
                    var (collection, child) = builder.BuildCollectionSelector(flatten.Path, elementType);
                    query = QueryComposition.Compose(
                        query,
                        QueryComposition.Call(
                            "SelectMany",
                            [elementType, child],
                            query.Expression,
                            Expression.Quote(collection)));
                    elementType = child;
                    steps.Add($"flatten {string.Join('.', flatten.Path)}");

                    // The policies the rows now carry are the element's, not the root's: the flatten
                    // read a policied element through its whole chain (the correlated rewrite), and an
                    // unpolicied one through none. A narrowing after the flatten skips exactly that
                    // much of the derived chain — counting the root's here would skip the derived
                    // type's own policies instead.
                    appliedPolicies = schema.TryGetPoliciedSource(child, out var elementSource)
                        ? elementSource.Policies.Count
                        : 0;
                    break;
                case DistinctOp:
                    distinct = true;
                    break;
                case JoinOp joined:
                    join = joined;
                    break;
                case SetOp combined:
                    set = combined;
                    break;
                case GroupByOp group:
                    groupBy = group;
                    break;
                case SelectOp projection:
                    select = projection;
                    break;
                // Already applied, to every source the query reads, before the walk began.
                case IgnoreQueryFiltersOp:
                    break;
                default:
                    terminal = op;
                    break;
            }
        }

        // Checked here, against the terminal the loop above already identified, rather than by
        // re-deciding what a terminal is: this is the last point before one would be executed, and
        // reading it off the executor's own classification is what keeps the two from drifting.
        if (buildOnly &&
            terminal is not null)
        {
            var name = terminal.GetType().Name.Replace("Op", "");
            throw new ScryValidationException(
                $"SQL can only be shown for a query that returns rows; this one ends in {name}, which the database answers rather than lists. Drop the terminal to see the SQL underneath it.");
        }

        // Every terminal predicate narrows the rows before anything else the terminal does, so they are
        // all applied here rather than each terminal repeating it.
        if (TerminalPredicate(terminal) is { } predicate)
        {
            var narrowing = builder.BuildPredicate(predicate, elementType);
            probeSteps.Where(narrowing);
            query = Apply(query, "Where", narrowing);
        }

        // Before anything executes: a denied row must not reach a result, and a folding terminal would
        // leave nothing to inspect after one had. Skipped for a SQL preview, which runs nothing.
        if (!buildOnly &&
            ProbeDeniedRows(source, probeSteps, terminal, db, scope) is { } rootProbe)
        {
            probes.Add(rootProbe);
        }

        if (terminal is PageOp paging)
        {
            return new(probes, null, Page(builder, query, elementType, select, orderings, steps, tailIsOrdered && !sawSkipOrTake, paging, source, db, scope.Binary), null);
        }

        // A join projects straight to the shaped row, so it replaces the projection step entirely and
        // the folding terminals below fold the joined rows.
        if (join is not null)
        {
            // The inner side reads the joined source as a list, narrowed by the filters it carries.
            if (!buildOnly &&
                schema.TryGetSource(join.Root, out var joinedSource) &&
                ProbeSideSource(joinedSource, db, scope, side => SideFilters(builder, side, joinedSource.ClrType, join.InnerOps)) is { } innerProbe)
            {
                probes.Add(innerProbe);
            }

            var (joined, joinPlan) = BuildJoined(builder, query, elementType, join, db, scope);

            return terminal switch
            {
                CountOp => Folds(probes, joined, "Count"),
                LongCountOp => Folds(probes, joined, "LongCount"),
                AnyOp => Folds(probes, joined, "Any"),
                FirstOp or SingleOp => Picks(probes, joined, terminal, joinPlan, scope.Binary),
                _ => Lists(probes, new(joined, joinPlan, Deduplicated: false, scope.Binary))
            };
        }

        // Both sides of a set operation are materialized as the same row type, which is what lets a
        // provider compare them — and, for every kind but Concat, deduplicate across them.
        if (set is not null)
        {
            if (builder.BuildDistinctRow(select!.Projection, elementType) is not var (leftSelector, shape, binarySlots, leftOut))
            {
                throw new ScryValidationException(
                    $"A set operation is limited to {DistinctRow.ByArity.Length} projected members.");
            }

            // The operand reads its source as a list, narrowed by the filters it carries.
            if (!buildOnly &&
                schema.TryGetSource(set.Root, out var operandSource) &&
                ProbeSideSource(operandSource, db, scope, side => SideFilters(builder, side, operandSource.ClrType, set.OperandOps)) is { } operandProbe)
            {
                probes.Add(operandProbe);
            }

            Reads(planner, set.Root);
            var otherSource = ResolveSource(set.Root, db, scope);
            var otherType = otherSource.ElementType;
            if (set.OperandOps is { } operandOps)
            {
                otherSource = ApplySideOps(builder, otherSource, operandOps, otherType);
            }

            if (builder.BuildDistinctRow(set.Projection, otherType) is not var (rightSelector, _, _, rightLeftOut) ||
                rightSelector.ReturnType != leftSelector.ReturnType)
            {
                throw new ScryValidationException(
                    "Both sides of a set operation must project members of the same types.");
            }

            var rowType = leftSelector.ReturnType;
            var left = ApplySelectTyped(query, leftSelector);
            var combined = QueryComposition.Compose(
                left,
                QueryComposition.Call(
                    set.Kind.ToString(),
                    [rowType],
                    left.Expression,
                    ApplySelectTyped(otherSource, rightSelector).Expression));

            switch (terminal)
            {
                case CountOp:
                    return Folds(probes, combined, "Count");
                case LongCountOp:
                    return Folds(probes, combined, "LongCount");
                case AnyOp:
                    return Folds(probes, combined, "Any");
            }

            // A row of a set operation is from either side, so a slot is left out where either side's is.
            return Lists(probes, new(combined, new(leftSelector, shape, binarySlots, builtLeftOut: ProjectionPlan.Either(leftOut, rightLeftOut)), Deduplicated: true, scope.Binary));
        }

        // Ordering, paging and folding all need the deduplicated rows to have equality and ordering of
        // their own, which a shaped object[] does not. Those go through a row type instead; plain
        // enumeration keeps the object[] path below, which has no arity limit.
        if (distinct &&
            (terminal is CountOp or LongCountOp or AnyOp || afterDistinct.Count > 0))
        {
            if (builder.BuildDistinctRow(select!.Projection, elementType) is not var (selector, shape, binarySlots, leftOut))
            {
                throw new ScryValidationException(
                    $"A Distinct query of more than {DistinctRow.ByArity.Length} projected members can only be enumerated.");
            }

            var rowType = selector.ReturnType;
            var selected = ApplySelectTyped(query, selector);
            var deduped = QueryComposition.Compose(
                selected,
                QueryComposition.Call("Distinct", [rowType], selected.Expression));

            foreach (var op in afterDistinct)
            {
                deduped = op switch
                {
                    OrderByOp order => ApplyOrder(
                        deduped,
                        ExpressionBuilder.BuildDistinctRowKey(rowType, DistinctLeaf(select.Projection, order.Key)),
                        order.Descending,
                        then: false),
                    SkipOp skip => ApplyPaging(deduped, "Skip", skip.Count),
                    TakeOp take => ApplyPaging(deduped, "Take", take.Count),
                    _ => throw new ScryValidationException($"Unsupported operator '{op.GetType().Name}' after Distinct.")
                };
            }

            var rowPlan = new ProjectionPlan(selector, shape, binarySlots, builtLeftOut: leftOut);
            return terminal switch
            {
                CountOp => Folds(probes, deduped, "Count"),
                LongCountOp => Folds(probes, deduped, "LongCount"),
                AnyOp => Folds(probes, deduped, "Any"),
                FirstOp or SingleOp or LastOp => Picks(probes, deduped, terminal, rowPlan, scope.Binary, deduplicated: true),
                _ => Lists(probes, new(deduped, rowPlan, Deduplicated: true, scope.Binary))
            };
        }

        // A grouped query's rows are its groups, so a terminal that counts or probes them folds the
        // grouping, the filter over it and the projection — not the rows that fed them, which the
        // folds below read: that counted the orders where the regions were asked for, and never ran
        // a filter written over the groups. Built as the projection would be, since that is the
        // shape the provider folds as a subquery; nothing of what it projects is sent.
        if (groupBy is not null &&
            terminal is CountOp or LongCountOp or AnyOp)
        {
            var (groups, _) = BuildProjected(builder, query, elementType, groupBy, select, groupFilter, identified: false, folded: true);
            return terminal switch
            {
                CountOp => Folds(probes, groups, "Count"),
                LongCountOp => Folds(probes, groups, "LongCount"),
                _ => Folds(probes, groups, "Any")
            };
        }

        // Every other folding terminal reads the rows themselves and projects nothing. None of them can
        // co-occur with a Distinct: the validator allows only the three folded above.
        switch (terminal)
        {
            case CountOp:
                return Folds(probes, query, "Count");
            case LongCountOp:
                return Folds(probes, query, "LongCount");
            case AnyOp:
                return Folds(probes, query, "Any");
            case AllOp all:
                return Folds(probes, query, "All", Expression.Quote(builder.BuildPredicate(all.Predicate, elementType)));
            case AggregateOp aggregate:
                return new(probes, Aggregate(builder, query, aggregate, elementType), null, null);
        }

        // Deduplicated rows are rows of no source, and a key read beside one would be a column the
        // database deduplicated on as well.
        var (projected, plan) = BuildProjected(builder, query, elementType, groupBy, select, groupFilter, identified: !distinct);

        if (distinct)
        {
            projected = ApplyDistinct(projected, source.Kind);
        }

        return terminal switch
        {
            FirstOp or SingleOp or LastOp => Picks(probes, projected, terminal, plan, scope.Binary),
            _ => Lists(probes, new(projected, plan, Deduplicated: false, scope.Binary))
        };
    }

    static Plan Folds(List<DeniedRowProbe> probes, IQueryable query, string method, params Expression[] arguments) =>
        new(probes, new Fold(query, QueryComposition.Call(method, [query.ElementType], [query.Expression, .. arguments]), null, null), null, null);

    /// <summary>
    /// A terminal that picks one row. <c>First</c> and <c>Last</c> ask for the row or nothing, and
    /// <c>Single</c> for up to two rows, whether or not the terminal is the <c>OrDefault</c> form — so no
    /// pick faults in the provider, and an empty or crowded answer is an answer rather than a server
    /// fault. What it means for the caller's terminal is the client's to say, as LINQ says it: a
    /// <c>null</c> payload where the terminal wanted a row, and <c>multiple</c> where <c>Single</c>
    /// found two.
    /// </summary>
    /// <remarks>
    /// The one-argument overloads: the terminal's predicate, where it had one, was applied as a filter
    /// before this. Deduplicated rows are <see cref="DistinctRow"/> records rather than shaped arrays.
    /// </remarks>
    static Plan Picks(List<DeniedRowProbe> probes, IQueryable rows, QueryOp terminal, ProjectionPlan plan, BinaryPartCollector? binary, bool deduplicated = false)
    {
        var type = rows.ElementType;
        var call = terminal switch
        {
            SingleOp => QueryComposition.Call("Take", [type], InNoOrder(rows.Expression, type), Expression.Constant(2)),
            LastOp => QueryComposition.Call("LastOrDefault", [type], rows.Expression),
            _ => QueryComposition.Call("FirstOrDefault", [type], rows.Expression)
        };
        return new(probes, new Fold(rows, call, plan, binary, deduplicated, UpToTwo: terminal is SingleOp), null, null);
    }

    // EF Core refuses a Take with no ordering before it. Which two rows Single reads does not change its
    // answer — none, one, or more than one — so the rows are ordered by a constant, which a relational
    // provider writes as no particular order. A Skip before it is ordered already, and is kept in a
    // subquery of its own.
    static MethodCallExpression InNoOrder(Expression rows, Type type) =>
        QueryComposition.Call(
            "OrderBy",
            [type, typeof(int)],
            rows,
            Expression.Quote(Expression.Lambda(Expression.Constant(1), Expression.Parameter(type, "_"))));

    static Plan Lists(List<DeniedRowProbe> probes, RowSet rows) =>
        new(probes, null, null, rows);

    /// <summary>
    /// A list held to <see cref="ScryOptions.MaxListRows"/>, where that is set: the database is asked for
    /// one row past it, and that row arriving is what refuses the query.
    /// </summary>
    RowSet Capped(QueryRequest request, RowSet set) =>
        OneMore(request, set, options.MaxListRows) with
        {
            MaxRows = options.MaxListRows
        };

    /// <summary>
    /// The rows, with the database asked for one past <paramref name="maxRows"/> and no more. Unchanged
    /// where there is no limit, and where the query's own <c>Take</c> already keeps it inside.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked of the database as well as counted here, so that it plans for no more rows than that and
    /// stops of its own accord, whatever its driver does with a read that is given up on.
    /// </para>
    /// <para>
    /// Applied to what the walk made rather than within it. Every list and every stream ends as one
    /// <see cref="RowSet"/>, whatever its rows were joined, grouped or deduplicated from, so its rows are
    /// counted in one place. A projected collection is one value of its row, so its elements are not
    /// counted.
    /// </para>
    /// </remarks>
    static RowSet OneMore(QueryRequest request, RowSet set, int? maxRows)
    {
        // The largest number there is refuses nothing, and has no number past it to ask for. Nor does a
        // stream's limit below nought, which startup lets through and no count ever reaches.
        if (maxRows is not { } limit ||
            limit is < 0 or int.MaxValue ||
            MostRows(request.Pipeline) <= limit)
        {
            return set;
        }

        // In memory the rows are in the order they are held in, and ordering them would read them all.
        var rows = set.Rows;
        if (rows is not EnumerableQuery &&
            !IsOrdered(rows.Expression))
        {
            rows = QueryComposition.Compose(rows, InNoOrder(rows.Expression, rows.ElementType));
        }

        return set with
        {
            Rows = ApplyPaging(rows, "Take", limit + 1),
            Asked = limit + 1
        };
    }

    // The most rows the query's own Take leaves it, or null where nothing in it says. An operator not
    // named here is taken to add rows, so one the wire gains is capped until somebody has said that it
    // cannot.
    static int? MostRows(IReadOnlyList<QueryOp> pipeline)
    {
        int? most = null;
        foreach (var op in pipeline)
        {
            most = op switch
            {
                TakeOp take => Math.Min(take.Count, most ?? take.Count),
                WhereOp or OfTypeOp or OrderByOp or ThenByOp or ReverseOp or SkipOp or SelectOp or GroupByOp or DistinctOp or IgnoreQueryFiltersOp => most,
                _ => null
            };
        }

        return most;
    }

    // Whether a query's rows are in an order already, a row policy's included. Ordering them again would
    // replace it. What combines rows or folds them together leaves them in none, whatever they were in.
    static bool IsOrdered(Expression rows)
    {
        while (rows is MethodCallExpression {Arguments: [var source, ..]} call)
        {
            if (call.Type.IsAssignableTo(typeof(IOrderedQueryable)))
            {
                return true;
            }

            if (call.Method.Name is "GroupBy" or "Distinct" or "Union" or "Concat" or "Intersect" or "Except")
            {
                return false;
            }

            rows = source;
        }

        return false;
    }

    /// <summary>
    /// Resolves the joined source and combines it with the outer query. The inner source goes through
    /// the same resolution and <b>row policy</b> the outer did, before the two meet — so a join can
    /// only narrow, and no row hidden from a direct query of the inner source is observable through one.
    /// </summary>
    (IQueryable<object?[]> Query, ProjectionPlan Plan) BuildJoined(
        ExpressionBuilder builder,
        IQueryable outer,
        Type outerType,
        JoinOp join,
        DbContext db,
        CallScope scope)
    {
        if (!schema.TryGetSource(join.Root, out var innerSource))
        {
            throw new ScryValidationException($"Unknown source '{join.Root}'.");
        }

        var innerType = innerSource.ClrType;
        var inner = ApplyPolicy(Resolve(innerSource, db, scope), innerSource, db, scope);

        if (join.InnerOps is { } innerOps)
        {
            inner = ApplySideOps(builder, inner, innerOps, innerType);
        }

        var (outerKey, innerKey) = builder.BuildJoinKeys(join.OuterKey, outerType, join.InnerKey, innerType);
        var (selector, shape, binarySlots, entities, leftOut) = builder.BuildJoinProjection(join.Result, outerType, innerType, join.Kind);

        var joined = (IQueryable<object?[]>)QueryComposition.Compose(
            outer,
            QueryComposition.Call(
                JoinMethod(join.Kind),
                [outerType, innerType, outerKey.ReturnType, typeof(object[])],
                outer.Expression,
                inner.Expression,
                Expression.Quote(outerKey),
                Expression.Quote(innerKey),
                Expression.Quote(selector)));

        return (joined, new(selector, shape, binarySlots, entities, leftOut));
    }

    /// <summary>
    /// Applies the pipeline a join's inner side or a set operand carries — filters, then an ordering
    /// bounded by paging — to that side's own query, before the two sides meet. The validator has
    /// already pinned the grammar, so anything else arriving here is a defect rather than a request.
    /// </summary>
    static IQueryable ApplySideOps(ExpressionBuilder builder, IQueryable side, IReadOnlyList<QueryOp> ops, Type elementType)
    {
        foreach (var op in ops)
        {
            side = op switch
            {
                WhereOp where => Apply(side, "Where", builder.BuildPredicate(where.Predicate, elementType)),
                OrderByOp orderBy => ApplyOrder(side, builder.BuildKeySelector(orderBy.Key, elementType), orderBy.Descending, then: false),
                ThenByOp thenBy => ApplyOrder(side, builder.BuildKeySelector(thenBy.Key, elementType), thenBy.Descending, then: true),
                SkipOp skip => ApplyPaging(side, "Skip", skip.Count),
                TakeOp take => ApplyPaging(side, "Take", take.Count),
                _ => throw new ScryValidationException($"'{op.GetType().Name}' is not allowed on the side of a join or set operation.")
            };
        }

        return side;
    }

    static string JoinMethod(JoinKind kind) =>
        kind switch
        {
            JoinKind.Inner => "Join",
            JoinKind.Left => "LeftJoin",
            JoinKind.Right => "RightJoin",
            JoinKind.Group => "GroupJoin",
            _ => throw new ScryValidationException($"Unsupported join kind '{kind}'.")
        };

    static Node? TerminalPredicate(QueryOp? terminal) =>
        terminal switch
        {
            CountOp count => count.Predicate,
            LongCountOp longCount => longCount.Predicate,
            AnyOp any => any.Predicate,
            FirstOp first => first.Predicate,
            SingleOp single => single.Predicate,
            LastOp last => last.Predicate,
            _ => null
        };

    /// <summary>
    /// Folds the whole sequence to one scalar. The selected values are projected first so the provider
    /// picks its aggregate overload from the value type, which <see cref="ExpressionBuilder"/> has
    /// already widened to one that exists.
    /// </summary>
    static Fold Aggregate(ExpressionBuilder builder, IQueryable query, AggregateOp aggregate, Type elementType)
    {
        var selector = builder.BuildAggregateSelector(aggregate.Selector, elementType, aggregate.Function);
        var values = ApplySelectTyped(query, selector);
        var name = aggregate.Function.ToString();

        // Min/Max are generic in the value type; Sum/Average have one overload per numeric type.
        var call = QueryComposition.Fold(name, aggregate.Function is AggregateFn.Min or AggregateFn.Max, values);

        // Text over an in-memory source compares ordinally, as its ordering does.
        if (aggregate.Function is AggregateFn.Min or AggregateFn.Max &&
            values.ElementType == typeof(string) &&
            values is EnumerableQuery)
        {
            call = Expression.Call(
                aggregate.Function == AggregateFn.Min ? queryableMinComparing : queryableMaxComparing,
                values.Expression,
                ExpressionBuilder.ordinalText);
        }

        return new(values, call, null, null);
    }

    /// <summary>
    /// Translates every navigation into a policied source once, at startup. Runs through the same
    /// resolution a request does, so what is probed is what will execute.
    /// </summary>
    internal void ProbeNavigationPolicies(DbContext db, IServiceProvider services)
    {
        var scope = new CallScope(services, new HeaderDictionary(), new HeaderDictionary());
        NavigationPolicyProbe.Run(schema, db.Model, (name, include) => ResolveSource(name, db, scope, include), db);
    }

    // Tells the disclosure audit that a query reads another source by name: a join's other side, a
    // set operation's, a membership test's, a policied navigation's target.
    void Reads(DisclosurePlanner? planner, string name)
    {
        if (planner is not null &&
            schema.TryGetSource(name, out var named))
        {
            planner.Reads(named.ClrType);
        }
    }

    // A source's rows as this call reads them: past the query filters it lifts, where it lifts any.
    // Every source a call reads is resolved here, so a side read as a query of its own — a probe, a
    // membership list — is lifted as the query it answers for is.
    static IQueryable Resolve(ScrySource source, DbContext db, CallScope scope)
    {
        var query = source.Resolve(db, scope.Services);
        if (scope.LiftedFilters is { } lifted)
        {
            return lifted.Lift(query);
        }

        return query;
    }

    IQueryable ResolveSource(string name, DbContext db, CallScope scope, Func<PolicyUse, bool>? include = null)
    {
        if (!schema.TryGetSource(name, out var source))
        {
            throw new ScryValidationException($"Unknown source '{name}'.");
        }

        return ApplyPolicy(Resolve(source, db, scope), source, db, scope, include);
    }

    /// <summary>
    /// Fetches one attachment's bytes by its row's key. Shaped like a query and validated like one —
    /// the source and member are resolved through the allow-list, the key values are parsed into the
    /// key members' own types and bound as parameters — but it reads a single column of a single row
    /// rather than running a pipeline, since none arrives.
    /// </summary>
    public ScryAttachmentResult FetchAttachment(AttachmentRequest request, DbContext db, CallScope scope)
    {
        if (PlanAttachment(request, db, scope) is not { } fetch)
        {
            return ScryAttachmentResult.NotFound;
        }

        scope.Cached.Refresh();
        return Disclosed(fetch, fetch.Finish(Execution.Run(fetch.Rows, fetch.Call)), scope.Disclosure);
    }

    public async ValueTask<ScryAttachmentResult> FetchAttachmentAsync(AttachmentRequest request, DbContext db, CallScope scope, Cancel cancel)
    {
        if (PlanAttachment(request, db, scope) is not { } fetch)
        {
            return ScryAttachmentResult.NotFound;
        }

        await scope.Cached.RefreshAsync(cancel);
        return Disclosed(fetch, fetch.Finish(await Execution.RunAsync(fetch.Rows, fetch.Call, cancel)), scope.Disclosure);
    }

    // What an attachment that was found is recorded as: the row it is a member of, the member, and
    // the bytes by their digest — the same digest the same bytes have when a query returns them, so
    // the two are one content. A row whose value is absent is recorded as that: the caller learned the
    // row is there and holds nothing. One that was not found sent nothing, and is not recorded.
    static ScryAttachmentResult Disclosed(AttachmentFetch fetch, ScryAttachmentResult result, DisclosureCapture? capture)
    {
        if (capture is null ||
            !result.Found ||
            fetch.Field is not { } field)
        {
            return result;
        }

        capture.Begin(ScryDisclosureKind.Attachment);
        capture.ContentType = result.ContentType;
        capture.Describe([field], field.Sensitive);
        if (fetch.Key is { } key)
        {
            capture.AddEntity(slot: 0, field.Source, key, via: "");
        }

        if (result.Value is { } bytes)
        {
            capture.AddBinary(bytes);
        }
        else
        {
            capture.AddScalar(null);
        }

        return result;
    }

    /// <summary>
    /// An attachment read, unrun: the one-column query and the call that reads its one row, with what
    /// the model or the policy said the bytes are. Null where the request was refused or names a row
    /// that cannot exist, which answer alike so a guessed key learns nothing.
    /// </summary>
    readonly record struct AttachmentFetch(IQueryable Rows, MethodCallExpression Call, string? ContentType)
    {
        /// <summary>The member being fetched, as the disclosure audit names it. Null where the audit is off.</summary>
        public ScryDisclosureField? Field { get; init; }

        /// <summary>The row's key as the disclosure audit records keys, where the row has one it can name.</summary>
        [Json]
        public string? Key { get; init; }

        public ScryAttachmentResult Finish(object? row)
        {
            if (row is object?[] found)
            {
                return new()
                {
                    Found = true,
                    Value = (byte[]?) found[0],
                    ContentType = ContentType
                };
            }

            return ScryAttachmentResult.NotFound;
        }
    }

    AttachmentFetch? PlanAttachment(AttachmentRequest request, DbContext db, CallScope scope)
    {
        if (request.Version is < 1 or > AttachmentRequest.CurrentVersion)
        {
            throw new ScryValidationException($"Unsupported attachment request version {request.Version}; this server supports up to {AttachmentRequest.CurrentVersion}.");
        }

        // An attachment is a row read like any other, so the policies deciding whether it is readable
        // answer from decisions as current as a query's would be.
        scope = scope with {EnsureCachedFreshness = true};

        var (source, meta, member) = schema.ResolveAttachment(request.Root, request.Member, request.Keys.Count);

        // Non-null because the member above is an attachment, which is what makes the schema derive one.
        var keys = meta.AttachmentKeys!;
        var builder = new ExpressionBuilder(schema, options);
        var values = new List<object>(keys.Count);
        for (var i = 0; i < keys.Count; i++)
        {
            // A primary key is never null, so a null key value cannot match a row. Answered as
            // not-found rather than rejected: it is a key that identifies nothing, not a malformed one.
            if (request.Keys[i].Value is not { } value)
            {
                return null;
            }

            values.Add(builder.ParseKey(value, keys[i].Type));
        }

        // Before the database is touched, so a refusal costs no read. That makes a refusal answer
        // sooner than a row that is missing, which is the one thing a caller holding a guessed key
        // can tell the two 404s apart by; a policy that must not give that away reads the row
        // itself through the context's Db before deciding, and then both answers cost a lookup.
        var policy = source.AttachmentPolicy ??
                     throw new($"Source '{request.Root}' exposes an attachment with no policy to authorize it.");
        var context = new ScryAttachmentContext(scope.Services, db, member.Name, values, scope.RequestHeaders, scope.ResponseHeaders)
        {
            // The model's declaration, which the policy may replace where the row rather than the
            // member decides what its bytes are.
            ContentType = member.ContentType
        };
        if (!AttachmentPolicy.Authorize(policy, scope.Services, context))
        {
            return null;
        }

        // The model's declaration was checked at startup; a policy's replacement is checked here, or
        // a value that is not a media type would become a response header. Host code rather than the
        // client's, so a fault rather than a rejection: the fixed 500, and the real message in the
        // audit trail.
        if (context.ContentType is { } overridden &&
            !Schema.IsMediaType(overridden))
        {
            throw new($"Attachment policy '{policy.Name}' set ContentType '{overridden}' for '{request.Root}.{member.Name}', which is not a media type. Write one as 'type/subtype' — for example 'image/png' — or leave the declared type in place.");
        }

        // Resolved through the same path a query's root takes, so the source's row policies apply and
        // a row a query could not have returned is not one an attachment can be pulled from.
        var query = ResolveSource(request.Root, db, scope);
        var parameter = Expression.Parameter(source.ClrType, "_");
        Expression? predicate = null;
        for (var i = 0; i < keys.Count; i++)
        {
            var comparison = Expression.Equal(
                Expression.Property(parameter, keys[i].ClrProperty),
                Expression.Convert(Parameterization.Parameterize(values[i], values[i].GetType()), keys[i].Type));
            predicate = predicate is null ? comparison : Expression.AndAlso(predicate, comparison);
        }

        query = Apply(query, "Where", Expression.Lambda(predicate!, parameter));

        // Only the one column is selected: the row may be wide, and nothing else about it is being
        // asked for. Projected into object[] — the shape the rest of the executor reads — so a row
        // holding a null value stays distinguishable from no row at all.
        var selector = Expression.Lambda(
            Expression.NewArrayInit(typeof(object), Expression.Convert(Expression.Property(parameter, member.ClrProperty), typeof(object))),
            parameter);
        var rows = ApplySelect(query, selector);
        var fetch = new AttachmentFetch(rows, QueryComposition.Call("SingleOrDefault", [typeof(object[])], rows.Expression), context.ContentType);
        if (scope.Disclosure is null ||
            options.Disclosure is not { } audit)
        {
            return fetch;
        }

        // The wire names the row by key in name order; the record keeps a key in the key's own.
        return fetch with
        {
            Field = new(
                DisclosurePlanner.SourceName(schema, source.ClrType),
                member.Name,
                ScryDisclosureFieldUse.Returned,
                member.Sensitive || meta.Sensitive),
            Key = DisclosurePlanner.OrderedKey(db.Model, audit, source.ClrType, keys, values)
        };
    }

    /// <summary>
    /// Whether the row a targeted command names is there for its caller: read by its key through the
    /// target's policies — the rows a query of it would return — and the command's own row condition.
    /// One query and one answer, so a row that is absent, hidden, or denied all read as not there.
    /// </summary>
    public async ValueTask<CommandTarget> CommandTargetAsync(
        CommandMeta meta,
        IReadOnlyList<object> keys,
        RowDecision? rows,
        DbContext db,
        CallScope scope,
        Cancel cancel)
    {
        // A command's row is read as a query's would be, so the policies deciding it answer from
        // decisions as current as a query's. A restore's row is one a query filter hides, so it is
        // found past the filters the host lets be lifted — through the same row policies.
        scope = scope with
        {
            EnsureCachedFreshness = true,
            LiftedFilters = meta.IgnoresQueryFilters ? options.QueryFilters : null
        };

        var target = meta.Target!;
        var query = ResolveSource(target.Name, db, scope);
        var parameter = Expression.Parameter(target.ClrType, "_");
        var predicate = KeyPredicate(parameter, meta.TargetKeys.Select(_ => _.Key).ToList(), keys);
        if (rows is {Reasons: { } reasons})
        {
            // The row the source lets the caller read, and what the policy says of it, in one read: no
            // row is not found; a row it gives no reason for is allowed; one it gives a reason for is
            // refused with it. Marked rather than read as a bare string, which could not tell a row the
            // policy allows from no row at all.
            query = Apply(query, "Where", Expression.Lambda(predicate, parameter));

            // A value of the row the reason shows is read as a query reads it, so under its mask: the
            // reason told here is the one the row's WhyNot{Command} reads.
            var policyContext = new ScryPolicyContext(scope.Services, db, scope.RequestHeaders, scope.ResponseHeaders);
            var builder = new ExpressionBuilder(schema, options, masks: new(policyContext));
            var reason = CapabilityContext.InlineReason(reasons, parameter, builder.ReasonValue);
            var marked = Expression.Condition(
                CapabilityContext.Inline(rows.Rows, parameter),
                CapabilityContext.Fixed(allowedMark),
                Expression.Add(
                    CapabilityContext.Fixed(refusedMark),
                    reason,
                    typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])));
            query = ApplySelectTyped(query, Expression.Lambda(marked, parameter));
            await scope.Cached.RefreshAsync(cancel);
            var read = (string?) await Execution.RunAsync(query, QueryComposition.Call("FirstOrDefault", [typeof(string)], query.Expression), cancel);
            return read switch
            {
                null => CommandTarget.NotFound,
                allowedMark => CommandTarget.Allowed,
                _ => new(Found: true, Reason: read[refusedMark.Length..])
            };
        }

        if (rows is not null)
        {
            predicate = Expression.AndAlso(predicate, CapabilityContext.Inline(rows.Rows, parameter));
        }

        query = Apply(query, "Where", Expression.Lambda(predicate, parameter));
        await scope.Cached.RefreshAsync(cancel);
        var found = await Execution.RunAsync(query, QueryComposition.Call("Any", [target.ClrType], query.Expression), cancel);
        if (found is true)
        {
            return CommandTarget.Allowed;
        }

        return CommandTarget.NotFound;
    }

    const string allowedMark = "+";
    const string refusedMark = "-";

    /// <summary>
    /// Translates a command policy's row condition over its target once, without running it — what
    /// the startup probe asks, so one EF cannot translate fails the deployment instead of a caller.
    /// </summary>
    public static void ProbeCommandRows(ScrySource target, RowDecision rows, DbContext db, IServiceProvider services, Func<Expression, PropertyInfo, Expression> read)
    {
        var query = target.Resolve(db, services);
        var parameter = Expression.Parameter(target.ClrType, "_");
        query = Apply(query, "Where", Expression.Lambda(CapabilityContext.Inline(rows.Rows, parameter), parameter));
        if (rows.Reasons is { } reasons)
        {
            // Read as a query reads the refusal: the reason chosen per row, in the projection.
            query = ApplySelectTyped(query, Expression.Lambda(CapabilityContext.InlineReason(reasons, parameter, read), parameter));
        }

        _ = query.ToQueryString();
    }

    // The row a key names: each key member equal to its value, each value bound as a parameter.
    static Expression KeyPredicate(ParameterExpression row, List<Member> members, IReadOnlyList<object> values)
    {
        Expression? predicate = null;
        for (var i = 0; i < members.Count; i++)
        {
            var comparison = Expression.Equal(
                Expression.Property(row, members[i].ClrProperty),
                Expression.Convert(Parameterization.Parameterize(values[i], values[i].GetType()), members[i].Type));
            predicate = predicate is null ? comparison : Expression.AndAlso(predicate, comparison);
        }

        return predicate!;
    }

    // `folded` says a grouped projection is counted or probed rather than returned, which the builder
    // keeps out of the disclosure record.
    static (IQueryable<object?[]> Query, ProjectionPlan Plan) BuildProjected(
        ExpressionBuilder builder,
        IQueryable query,
        Type elementType,
        GroupByOp? groupBy,
        SelectOp? select,
        Node? groupFilter,
        bool identified,
        bool folded = false)
    {
        if (groupBy is not null)
        {
            var keySelector = builder.BuildGroupKeySelector(groupBy.Keys, elementType);
            var keyType = keySelector.ReturnType;
            var grouped = ApplyGroupBy(query, keySelector, elementType, keyType);
            if (groupFilter is not null)
            {
                grouped = Apply(grouped, "Where", builder.BuildGroupPredicate(groupFilter, elementType, keyType));
            }

            var groupPlan = builder.BuildGroupProjection(select!.Projection, elementType, keyType, folded);
            return (ApplySelect(grouped, groupPlan.Selector), groupPlan);
        }

        var plan = select is null
            ? builder.BuildDefaultProjection(elementType, identified)
            : builder.BuildProjection(select.Projection, elementType, identified);
        return (ApplySelect(query, plan.Selector), plan);
    }

    // The type a policy filters and the typed call that applies it, keyed by the policy type — not by
    // the source's, which is a different type whenever the policy is inherited. Bounded by the schema.
    static ConcurrentDictionary<Type, (Type EntityType, IRowPolicyInvoker Invoker)> policyFilters = new();

    /// <summary>
    /// Applies every policy the source carries, base-most first, so the rows a client can go on to
    /// filter are those all of them allow. A policy declared on a base filters that base's rows, so the
    /// query is widened to the type the policy was written against and narrowed back afterwards.
    /// </summary>
    static IQueryable ApplyPolicy(IQueryable query, ScrySource source, DbContext db, CallScope scope, Func<PolicyUse, bool>? include = null) =>
        ApplyPolicies(query, source, 0, db, scope, include);

    /// <summary>
    /// The same, for a query that already carries the first <paramref name="from"/> of the source's
    /// policies. A source's chain extends its base's rather than replacing it, so narrowing to a
    /// subclass leaves only the levels below the base still to apply — and a policy is a filter to
    /// apply once, not one to repeat per narrowing.
    /// </summary>
    /// <remarks>
    /// <paramref name="include"/> selects a subset of the chain, which is how the denied-row probe
    /// builds the same query minus the policies that fail rather than hide: everything a caller may see
    /// once the hiding policies have run. Null applies the whole chain, which is every real query.
    /// </remarks>
    static IQueryable ApplyPolicies(
        IQueryable query,
        ScrySource source,
        int from,
        DbContext db,
        CallScope scope,
        Func<PolicyUse, bool>? include = null)
    {
        if (source.Policies.Count == from)
        {
            return Retype(query, source.ClrType);
        }

        var context = scope.Policies.Context(scope, db);
        foreach (var use in source.Policies.Skip(from))
        {
            if (include is not null &&
                !include(use))
            {
                continue;
            }

            var policy = use.Instance ?? scope.Services.GetService(use.Policy) ?? scope.Policies.Created(use.Policy);
            if (policy is null)
            {
                throw new($"Could not create policy '{use.Policy.Name}'.");
            }

            var (entityType, invoker) = policyFilters.GetOrAdd(use.Policy, PolicyFilter);

            // A cached policy is applied directly rather than through the interface: what it needs
            // beyond the context — where to remember this call's answer, and whether it may decide any
            // rows — belongs to the call, not to the policy, and hanging it off the context would put
            // it in front of every host-written policy too.
            query = policy is ICachedPolicyAdapter cached
                ? cached.Filter(Retype(query, entityType), context, scope.Cached, scope.EnsureCachedFreshness)
                : invoker.Filter(policy, Retype(query, entityType), context);
        }

        return Retype(query, source.ClrType);
    }

    /// <summary>
    /// The denied-row question for a source a query reads beside its root — a join's inner side, a
    /// set operand, a membership set. Each reads that source as a list, so its <c>RootList</c> mode
    /// applies: where a policy there reports denials, the source is probed before this query runs,
    /// narrowed by <paramref name="narrow"/>, the filters the side carries. Its ordering and paging
    /// are left out, as the root's are — a denied row beyond the page is still one the query asked for.
    /// </summary>
    static DeniedRowProbe? ProbeSideSource(ScrySource source, DbContext db, CallScope scope, Func<IQueryable, IQueryable>? narrow = null)
    {
        if (!source.Policies.Any(_ => _.Errors(DeniedPosition.RootList)))
        {
            return null;
        }

        IQueryable Side(Func<PolicyUse, bool>? include)
        {
            var side = ApplyPolicy(Resolve(source, db, scope), source, db, scope, include);
            if (narrow is null)
            {
                return side;
            }

            return narrow(side);
        }

        return DeniedRowProbe.Rows(Side(use => !use.Errors(DeniedPosition.RootList)), Side(include: null), db);
    }

    // The filters a side pipeline carries: the operators before its ordering and paging, which the
    // validator has pinned to come first.
    static IQueryable SideFilters(ExpressionBuilder builder, IQueryable side, Type elementType, IReadOnlyList<QueryOp>? ops)
    {
        foreach (var where in ops?.OfType<WhereOp>() ?? [])
        {
            side = Apply(side, "Where", builder.BuildPredicate(where.Predicate, elementType));
        }

        return side;
    }

    /// <summary>
    /// The question that fails the request where a policy configured to error denied a row this query
    /// would otherwise have read, or null where no policy in the chain says so — which is every query
    /// until a host asks for one, and costs nothing.
    /// </summary>
    static DeniedRowProbe? ProbeDeniedRows(ScrySource source, ProbeSteps steps, QueryOp? terminal, DbContext db, CallScope scope)
    {
        // A single-row terminal answers with the row itself; everything else lists rows or folds them,
        // and a policy can want a denial to fail one and not the other.
        var position = terminal is FirstOp or SingleOp or LastOp
            ? DeniedPosition.RootSingle
            : DeniedPosition.RootList;

        if (!steps.Sources(source).Any(_ => _.Policies.Any(_ => _.Errors(position))))
        {
            return null;
        }

        return DeniedRowProbe.Rows(
            ProbeRoot(source, steps, use => !use.Errors(position), db, scope),
            ProbeRoot(source, steps, include: null, db, scope),
            db);
    }

    /// <summary>
    /// Rebuilds the rows the query read over a root carrying only the policies <paramref name="include"/>
    /// keeps, by replaying what the fold recorded.
    /// </summary>
    static IQueryable ProbeRoot(ScrySource source, ProbeSteps steps, Func<PolicyUse, bool>? include, DbContext db, CallScope scope)
    {
        var query = ApplyPolicy(Resolve(source, db, scope), source, db, scope, include);
        foreach (var step in steps.Recorded)
        {
            if (step.Where is { } predicate)
            {
                query = Apply(query, "Where", predicate);
                continue;
            }

            // Narrowed exactly as the fold narrowed it, the same levels of the chain skipped as already
            // applied, so the two builds differ in nothing but which policies they carry.
            var derived = step.Narrow!;
            query = QueryComposition.Compose(
                query,
                QueryComposition.Call("OfType", [derived.ClrType], query.Expression));
            query = ApplyPolicies(query, derived, step.NarrowFrom, db, scope, include);
        }

        return query;
    }

    static (Type EntityType, IRowPolicyInvoker Invoker) PolicyFilter(Type policyType)
    {
        var entityType = RowPolicy.EntityType(policyType);
        return (entityType, RowPolicyInvoker.For(entityType));
    }

    /// <summary>
    /// Moves a query between two types of one hierarchy. Widening is a Cast — every row already is one
    /// — and narrowing is an OfType, which the discriminator answers. Both are no-ops when the types
    /// already agree, which is every source whose policies are all its own.
    /// </summary>
    static IQueryable Retype(IQueryable query, Type target)
    {
        if (query.ElementType == target)
        {
            return query;
        }

        var method = target.IsAssignableFrom(query.ElementType) ? "Cast" : "OfType";
        return QueryComposition.Compose(query, QueryComposition.Call(method, [target], query.Expression));
    }

    static IQueryable Apply(IQueryable query, string method, LambdaExpression argument) =>
        QueryComposition.Compose(
            query,
            QueryComposition.Call(method, [query.ElementType], query.Expression, Expression.Quote(argument)));

    static IQueryable ApplyOrder(IQueryable query, LambdaExpression keySelector, bool descending, bool then)
    {
        var method = (then ? "ThenBy" : "OrderBy") + (descending ? "Descending" : "");

        // Text over an in-memory source is ordered ordinally, as it is compared there: the default
        // comparer is the current culture's, so the same request would otherwise be ordered per
        // Accept-Language, and disagree with CompareTo and with the seek a cursor resumes by.
        if (keySelector.ReturnType == typeof(string) &&
            query is EnumerableQuery)
        {
            return QueryComposition.Compose(
                query,
                Expression.Call(
                    ordinalOrders.GetOrAdd(method, OrdinalOrder).MakeGenericMethod(query.ElementType, typeof(string)),
                    query.Expression,
                    Expression.Quote(keySelector),
                    ExpressionBuilder.ordinalText));
        }

        return QueryComposition.Compose(
            query,
            QueryComposition.Call(
                method,
                [query.ElementType, keySelector.ReturnType],
                query.Expression,
                Expression.Quote(keySelector)));
    }

    // Every key of the ordering the other way round, where its nulls sort with it: a relational
    // provider flips each in the ORDER BY it writes, and adds no step of its own.
    static IQueryable Reverse(IQueryable query) =>
        QueryComposition.Compose(
            query,
            QueryComposition.Call("Reverse", [query.ElementType], query.Expression));

    static ConcurrentDictionary<string, MethodInfo> ordinalOrders = new();
    static MethodInfo queryableMinComparing = ExpressionBuilder.ComparingFold(typeof(Queryable), "Min");
    static MethodInfo queryableMaxComparing = ExpressionBuilder.ComparingFold(typeof(Queryable), "Max");

    static MethodInfo OrdinalOrder(string method) =>
        typeof(Queryable).GetMethods()
            .Single(_ => _.Name == method && _.GetParameters().Length == 3);

    // The count is bound rather than inlined so every offset and limit shares one statement — and so
    // one compiled plan serves every page a client walks.
    static IQueryable ApplyPaging(IQueryable query, string method, int count) =>
        QueryComposition.Compose(
            query,
            QueryComposition.Call(method, [query.ElementType], query.Expression, Parameterization.Parameterize(count, typeof(int))));

    static IQueryable ApplyGroupBy(IQueryable query, LambdaExpression keySelector, Type elementType, Type keyType) =>
        QueryComposition.Compose(
            query,
            QueryComposition.Call("GroupBy", [elementType, keyType], query.Expression, Expression.Quote(keySelector)));

    static IQueryable<object?[]> ApplySelect(IQueryable query, LambdaExpression selector) =>
        (IQueryable<object?[]>)QueryComposition.Compose(
            query,
            QueryComposition.Call("Select", [query.ElementType, typeof(object[])], query.Expression, Expression.Quote(selector)));

    // Which projected leaf an ordering names. The validator has already established that the key names
    // one of them and that none of them is nested, so member position is leaf position.
    static int DistinctLeaf(Projection projection, Node key)
    {
        if (key is MemberNode { Path: [var name] })
        {
            for (var i = 0; i < projection.Members.Count; i++)
            {
                if (string.Equals(projection.Members[i].Name, name, StringComparison.Ordinal))
                {
                    return i;
                }
            }
        }

        throw new ScryValidationException("An ordering after Distinct must name a projected member.");
    }

    static IQueryable ApplySelectTyped(IQueryable query, LambdaExpression selector) =>
        QueryComposition.Compose(
            query,
            QueryComposition.Call("Select", [query.ElementType, selector.ReturnType], query.Expression, Expression.Quote(selector)));

    /// <summary>
    /// Deduplicates the projected rows. A relational provider turns this into <c>SELECT DISTINCT</c>
    /// over the projected columns. An in-memory POCO source runs the same operator under LINQ to
    /// Objects, where <c>object[]</c> compares by reference and nothing would ever match, so those
    /// compare the row values instead.
    /// </summary>
    static IQueryable<object?[]> ApplyDistinct(IQueryable<object?[]> query, SourceKind kind)
    {
        if (kind == SourceKind.Poco)
        {
            return query.Distinct(RowComparer.Instance);
        }

        return (IQueryable<object?[]>)QueryComposition.Compose(
            query,
            QueryComposition.Call("Distinct", [typeof(object[])], query.Expression));
    }

    sealed class RowComparer :
        IEqualityComparer<object?[]>
    {
        public static RowComparer Instance = new();

        public bool Equals(object?[]? x, object?[]? y) =>
            x is not null &&
            y is not null &&
            x.Length == y.Length &&
            x.Zip(y).All(_ => Equals(_.First, _.Second));

        public int GetHashCode(object?[] row)
        {
            var hash = new HashCode();
            foreach (var value in row)
            {
                hash.Add(value);
            }

            return hash.ToHashCode();
        }
    }

    PagePlan Page(
        ExpressionBuilder builder,
        IQueryable query,
        Type elementType,
        SelectOp? select,
        List<(Node Key, bool Descending)> orderings,
        IReadOnlyList<string> steps,
        bool seekEligible,
        PageOp page,
        ScrySource source,
        DbContext db,
        BinaryPartCollector? binary)
    {
        var size = Math.Min(page.Size ?? options.DefaultPageSize, options.MaxPageSize);

        var (seekSafe, keys) = PlanSeek(orderings, seekEligible, source, elementType, db);
        if (!seekSafe && page.Cursor is not null)
        {
            throw new ScryValidationException(
                "Cursor paging requires a seek-safe query: a source with a key, ordered by unmasked members of its own, with no Skip or Take, and no Where, OfType or Reverse after the ordering.")
            {
                InvalidCursor = true
            };
        }

        // Stamped once the tiebreaker is known, so it describes the order actually seeked rather than
        // only what the client wrote. The second is the same ordering read backward, which is what a
        // cursor for the page before is stamped with: made only where a cursor was sent, since a page
        // asked for without one is the first and has nothing before it.
        string? order = null;
        string? backward = null;
        var back = false;
        if (seekSafe)
        {
            // Append the primary key as a trailing ascending tiebreaker so the order — and the cursor
            // that resumes it — is total.
            foreach (var key in keys.Skip(orderings.Count))
            {
                // The server's own addition to the ordering, so nothing the query is recorded as
                // having read.
                query = ApplyOrder(query, builder.BuildKeySelector(key.Key, elementType, asked: false), descending: false, then: true);
            }

            order = CursorCodec.OrderStamp(source.Name, steps, keys, back: false);

            if (page.Cursor is not null)
            {
                var (values, cursorOrder) = CursorCodec.Decode(page.Cursor, SigningKey());

                // Which way the cursor goes is which of the two stamps it carries.
                backward = CursorCodec.OrderStamp(source.Name, steps, keys, back: true);
                back = cursorOrder == backward;

                // The whole guard: a cursor resumes the ordering it was issued for, or nothing. Without
                // this, an ordering of the same shape — a flipped direction, another column of the same
                // type — seeks happily against values that describe a different sequence and answers
                // with a plausible, silently wrong page. It also subsumes the key-count check, since a
                // different number of keys stamps differently.
                if (!back &&
                    cursorOrder != order)
                {
                    throw new ScryValidationException(
                        "Paging cursor does not match the query's ordering. A cursor resumes the ordering it was issued for; re-request the first page after changing the sort.")
                    {
                        InvalidCursor = true
                    };
                }

                LambdaExpression seek;
                try
                {
                    seek = builder.BuildSeekPredicate(keys, values, elementType, back);
                }
                catch (ScryValidationException exception)
                {
                    // The cursor opened, and a value in it does not fit the member it resumes: one
                    // issued under another model by a server sharing this one's key. It is refused
                    // in the words a constant would be, and as the cursor it is.
                    throw new ScryValidationException(exception.Message)
                    {
                        InvalidCursor = true
                    };
                }

                query = Apply(query, "Where", seek);

                // The rows nearest the cursor are the ones wanted, so they are read outwards from it
                // and turned around once they are here.
                if (back)
                {
                    query = Reverse(query);
                }
            }
        }

        var (selector, shape, binarySlots, keyCount, entities, leftOut, elements) = builder.BuildPageProjection(select?.Projection, keys, elementType);
        var projected = ApplySelect(query, selector);
        var plan = new ProjectionPlan(selector, shape, binarySlots, entities, leftOut, elements);

        // Fetch one extra row to detect a further page without issuing a second COUNT query. Composed
        // through ApplyPaging rather than Queryable.Take so the count is bound, not inlined.
        var fetch = (IQueryable<object?[]>)ApplyPaging(projected, "Take", size + 1);

        PageSet Finish(List<object?[]> rows)
        {
            // Read before the rows are turned around: the extra one is the furthest from the cursor,
            // and so the last read whichever way that was.
            var further = rows.Count > size;
            if (further)
            {
                rows.RemoveRange(size, rows.Count - size);
            }

            if (back)
            {
                rows.Reverse();
            }

            // The extra row answers for the way the page was read. The other way is known from how the
            // caller came to be here: the cursor it sent was made from a row on that side. That row may
            // have been deleted since, and then the page on that side comes back empty, which a second
            // query could rule out only until the next delete.
            var hasMore = back || further;
            var hasPrevious = back ? further : page.Cursor is not null;

            // A page is resumed after its last row and before its first, so an empty one leads nowhere:
            // going back to find nothing leaves the first page as the one that follows, and the first
            // page is what a null cursor asks for.
            if (!seekSafe ||
                rows.Count == 0)
            {
                return new(rows, plan, hasMore, Cursor: null, Previous: null, binary);
            }

            return new(
                rows,
                plan,
                hasMore,
                hasMore ? Seal(rows[^1], order!) : null,
                hasPrevious ? Seal(rows[0], backward!) : null,
                binary);
        }

        // A row's ordering-key tuple. Read off the row before it is shaped, since the key columns sit
        // past the projected ones.
        string Seal(object?[] row, string stamp)
        {
            var keyValues = new (string?, ClrTypeTag)[keyCount];
            for (var i = 0; i < keyCount; i++)
            {
                keyValues[i] = CursorCodec.TagValue(row[shape.Count + i]);
            }

            return CursorCodec.Encode(keyValues, stamp, SigningKey(), repeatable: !OrdersBySensitive(keys, elementType));
        }

        return new(fetch, Finish);
    }

    // Whether a cursor over these keys would hold the value of a member the model marks [Sensitive].
    // Every seek key is a single-segment member of the row, so the row's own type answers.
    bool OrdersBySensitive(IReadOnlyList<SeekKey> keys, Type elementType) =>
        schema.TryGetType(elementType, out var meta) &&
        (meta.Sensitive ||
         keys.Any(_ => _.Key is MemberNode {Path: [var name]} &&
                       meta.TryGetMember(name, out var member) &&
                       member.Sensitive));

    // Decides whether a page can be resumed by a keyset cursor and, if so, the total ordering to seek
    // over: the client's ordering keys plus the key appended as a tiebreaker. A cursor is only safe
    // over a source with a key, ordered by single-segment scalar members (so the seek is a true total
    // order): an entity, by its primary key and EF's nullability, or a POCO, by the key derived as an
    // attachment's is ([Key], Id, {Type}Id) and its CLR declarations. A member that may be null is a
    // key as well where it is known where the order puts one. Anything else — a view, a POCO with no
    // key, no ordering, a nav-path — falls back to offset paging with no cursor.
    (bool SeekSafe, IReadOnlyList<SeekKey> Keys) PlanSeek(
        List<(Node Key, bool Descending)> orderings,
        bool seekEligible,
        ScrySource source,
        Type elementType,
        DbContext db)
    {
        if (!seekEligible ||
            source.Kind is not (SourceKind.Entity or SourceKind.Poco) ||
            orderings.Count == 0 ||
            !schema.TryGetType(elementType, out var meta))
        {
            return (false, []);
        }

        var poco = source.Kind == SourceKind.Poco;
        var entity = poco ? null : db.Model.FindEntityType(elementType);
        IReadOnlyList<string>? primaryKey;
        if (poco)
        {
            primaryKey = Schema.DeriveKeys(meta) switch
            {
                {Count: > 0} derived when derived.All(_ => _.DeclaredNotNull) => [.. derived.Select(_ => _.Name)],
                _ => null
            };
        }
        else
        {
            primaryKey = entity?.FindPrimaryKey()?.Properties.Select(_ => _.Name).ToList();
        }

        if (primaryKey is null)
        {
            return (false, []);
        }

        // Every key, the tiebreaker included, has to be one the next page can seek past: a cursor
        // over a key the seek predicate cannot compare would be issued whole and fault on its return.
        var keys = new List<SeekKey>(orderings.Count + primaryKey.Count);
        foreach (var (key, descending) in orderings)
        {
            // A masked member reads as null where it is hidden, whatever its column says, and so
            // differently for two callers: no total order to seek over, nullable or not.
            if (key is not MemberNode { Path: [var single] } ||
                !meta.Members.TryGetValue(single, out var ordered) ||
                ordered.Kind != MemberKind.Scalar ||
                ordered.Masked ||
                !ExpressionBuilder.CanSeek(ordered.Type) ||
                MayBeNull(ordered, entity, single) is not { } nullable)
            {
                return (false, []);
            }

            if (!nullable)
            {
                keys.Add(new(key, descending));
                continue;
            }

            // Not guessed where it is not known: such a page keeps to offset, as it always has.
            if (NullPlacement.For(source.Kind, db, options) is not { } nulls)
            {
                return (false, []);
            }

            keys.Add(new(key, descending, nulls));
        }

        foreach (var property in primaryKey)
        {
            // The key must be an exposable scalar to build a member node for the tiebreaker/cursor.
            if (!meta.Members.TryGetValue(property, out var member) ||
                member.Kind != MemberKind.Scalar ||
                !ExpressionBuilder.CanSeek(member.Type))
            {
                return (false, []);
            }

            if (!orderings.Any(_ => _.Key is MemberNode { Path: [var name] } &&
                                    name == property))
            {
                keys.Add(new(new MemberNode([property]), Descending: false));
            }
        }

        return (true, keys);
    }

    // Whether a member can hold null: what EF's model says of an entity's, and what the CLR declaration
    // says of a POCO's. Null for one the model does not map, which no statement can order by.
    static bool? MayBeNull(Member member, IEntityType? entity, string name)
    {
        if (entity is null)
        {
            return !member.DeclaredNotNull;
        }

        return entity.FindProperty(name)?.IsNullable;
    }

    byte[] SigningKey() =>
        ServerKey.For(options);

    static Terminal Scalar(object? value) =>
        new(ResultKind.Scalar, value, Row: null, Plan: null, Binary: null);

    static Terminal Single(object?[]? row, ProjectionPlan plan, BinaryPartCollector? binary, bool multiple = false) =>
        new(ResultKind.Single, Value: null, row, plan, binary, multiple);

    /// <summary>
    /// A terminal's response the general way: the value through the serializer, or the row shaped into
    /// a dictionary and serialized. <c>ResponseWriter.WriteTerminal</c> writes the same bytes straight,
    /// and the golden tests hold the two together.
    /// </summary>
    /// <remarks>
    /// A scalar is serialized as <see cref="object"/> rather than the static type it was executed as,
    /// which the serializer answers by its runtime type — the same converter, and so the same bytes.
    /// </remarks>
    static QueryResponse Materialize(Terminal terminal)
    {
        if (terminal.Kind == ResultKind.Scalar)
        {
            return QueryResponse.Create(
                ResultKind.Scalar,
                JsonSerializer.SerializeToElement(terminal.Value, ScryJson.Options));
        }

        var payload = terminal.Row is { } row
            ? JsonSerializer.SerializeToElement(Shape(row, terminal.Plan!, terminal.Binary), ScryJson.Options)
            : JsonSerializer.SerializeToElement<object?>(null);
        return QueryResponse.Create(ResultKind.Single, payload) with
        {
            Multiple = terminal.Multiple ? true : null
        };
    }

    static Dictionary<string, object?> Shape(object?[] row, ProjectionPlan plan, BinaryPartCollector? binary)
    {
        var root = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var i = 0; i < plan.Shape.Count; i++)
        {
            var path = plan.Shape[i];
            var node = Owner(root, path);

            // A binary slot's value leaves as a part and a placeholder holds its position; serialized
            // through ScryJson the placeholder's bytes match the fast writer's hand-written form.
            if (binary is not null &&
                plan.BinarySlots?[i] == true &&
                row[i] is byte[] bytes)
            {
                node[path[^1]] = new BinaryPlaceholder(binary.Add(bytes));
                continue;
            }

            // A collection of rows holds one object array per element, shaped by the plan.
            if (plan.Elements?[i] is { } shape &&
                row[i] is IEnumerable<object?[]> elements)
            {
                node[path[^1]] = elements.Select(_ => Element(shape, _)).ToList();
                continue;
            }

            node[path[^1]] = row[i];
        }

        return root;
    }

    static Dictionary<string, object?> Element(ElementShape shape, object?[] values)
    {
        var element = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var i = 0; i < shape.Count; i++)
        {
            var path = shape[i];
            Owner(element, path)[path[^1]] = values[i];
        }

        return element;
    }

    // The object a value belongs to: the one it is rooted at, or the one nested inside it that the
    // value's path leads to, made where no value has led there yet.
    static Dictionary<string, object?> Owner(Dictionary<string, object?> root, IReadOnlyList<string> path)
    {
        var node = root;
        for (var segment = 0; segment < path.Count - 1; segment++)
        {
            if (node.TryGetValue(path[segment], out var existing) &&
                existing is Dictionary<string, object?> childExisting)
            {
                node = childExisting;
            }
            else
            {
                var child = new Dictionary<string, object?>(StringComparer.Ordinal);
                node[path[segment]] = child;
                node = child;
            }
        }

        return node;
    }
}
