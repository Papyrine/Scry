namespace Scry;

/// <summary>
/// Configures the server-side query executor: which model to expose, in-memory POCO sources,
/// row-level policies, and resource limits enforced during validation.
/// </summary>
public sealed class ScryOptions(Type contextType)
{
    /// <summary>Maximum number of rows a single query may request via <c>Take</c>. Default 1000.</summary>
    public int MaxPageSize { get; set; } = 1000;

    /// <summary>
    /// Page size applied to a paged query (<c>ToPageAsync</c>) that does not request one. Bounds an
    /// otherwise-unbounded page; the effective size is always capped by <see cref="MaxPageSize"/>. Default 100.
    /// </summary>
    public int DefaultPageSize { get; set; } = 100;

    /// <summary>Maximum navigation-path length allowed in a member expression. Default 4.</summary>
    public int MaxNavigationDepth { get; set; } = 4;

    /// <summary>
    /// Maximum number of operators in a query pipeline. The pipeline a join's inner side or a set
    /// operand carries is bounded by the same number. Default 32.
    /// </summary>
    public int MaxPipelineLength { get; set; } = 32;

    /// <summary>Maximum expression nesting depth in a predicate. Default 32.</summary>
    public int MaxExpressionDepth { get; set; } = 32;

    /// <summary>
    /// Maximum number of expression nodes one request may carry, counted across every predicate,
    /// key, selector, and projection in it — the pipeline's own, a join's or set operand's, and
    /// what a subquery or aggregate reads. Default 4096.
    /// </summary>
    /// <remarks>
    /// Depth bounds how deeply an expression nests and width how many members a projection names;
    /// neither bounds a flat chain of thousands of comparisons in one predicate, which is one
    /// statement the provider has to compile. The count is shape exactly as the pipeline length is.
    /// </remarks>
    public int MaxExpressionNodes { get; set; } = 4096;

    /// <summary>
    /// Maximum number of correlated subqueries one request may carry: every question about a
    /// collection and every membership test against another source, wherever it appears. Default 64.
    /// </summary>
    /// <remarks>
    /// Each is a query the database runs per row. Nesting one inside another is refused outright;
    /// this bounds how many may sit side by side.
    /// </remarks>
    public int MaxCorrelatedSubqueries { get; set; } = 64;

    /// <summary>
    /// Maximum number of members a projection may name, nested members included, and the same for
    /// the members a join projects. Default 256.
    /// </summary>
    /// <remarks>
    /// Every member is an expression the provider compiles and a column the query returns, so the
    /// width of a projection is work a request asks for, exactly as the length of its pipeline is. A
    /// query writing no <c>Select</c> is unaffected: its projection is the model's own members.
    /// </remarks>
    public int MaxProjectionMembers { get; set; } = 256;

    /// <summary>
    /// Maximum number of values a client may supply to a set-membership test (<c>Contains</c>, which
    /// becomes a SQL <c>IN</c>). Default 1000.
    /// </summary>
    public int MaxInValues { get; set; } = 1000;

    /// <summary>
    /// Maximum number of queries one batch request may carry. Default 20.
    /// </summary>
    /// <remarks>
    /// A batch is a single request that costs more than one query, so this is the bound that keeps it
    /// from being an amplifier: every other limit here is per query and would otherwise apply to an
    /// arbitrary number of them. A batch over the limit is rejected whole, before any entry runs. The
    /// other such request is a live query, which has bounds of its own —
    /// <see cref="MaxSubscriptions"/> and the options beside it.
    /// </remarks>
    public int MaxBatchSize { get; set; } = 20;

    /// <summary>
    /// Maximum number of rows a query answered with a list may return, or null — the default — for no
    /// limit. A query with more is refused rather than cut to fit, since a shortened list reads as a
    /// complete one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="MaxPageSize"/> bounds what a query asks for, and one that asks for no count — no
    /// <c>Take</c>, no page — passes it and returns every row its policies allow. This bounds what
    /// comes back. The database is asked for one row past the limit and no more, and that row arriving
    /// is what refuses the query. A query whose own <c>Take</c> already keeps it inside is sent as it
    /// always was.
    /// </para>
    /// <para>
    /// It counts the rows of the list, over every transport and in each run of a live query: the groups
    /// of a grouped query, the pairs of a join, and not the elements of a collection a row projects. It
    /// does not apply to a page, which <see cref="MaxPageSize"/> bounds, or to an answer of one value or
    /// one row. Nor does it apply to a stream: set <see cref="MaxStreamRows"/> as well, or what this
    /// refuses as a list is still there to be streamed.
    /// </para>
    /// <para>
    /// Refused is a <c>400</c> saying so, or a batch entry's own result. A list already past
    /// <see cref="ResponseSpillThreshold"/> has committed its status, so it is truncated, exactly as
    /// one reaching <see cref="MaxResponseBytes"/> is.
    /// </para>
    /// </remarks>
    public int? MaxListRows { get; set; }

    /// <summary>
    /// Maximum number of rows a streamed query may return, or null — the default — for no limit.
    /// </summary>
    /// <remarks>
    /// The same bound <see cref="MaxListRows"/> is on a list, and apart from it: a host that sets one has
    /// left the other way of asking for the same rows open. Neither form holds its rows here — a list
    /// that outgrows <see cref="ResponseSpillThreshold"/> is written out as it is read — but both hold a
    /// connection and a response open for as long as the client reads, which is the reason to offer a
    /// bound at all. The database is asked for one row past the limit and no more, as it is for a list.
    /// A stream that has that row ends with an error marker rather than a short result, so a client
    /// cannot mistake truncation for the end of the data.
    /// </remarks>
    public int? MaxStreamRows { get; set; }

    /// <summary>
    /// The longest encoded query, or batch of them, this deployment wants asked as a URL. Default 4096;
    /// zero maps no GET route at all, so every query travels as a body.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Unlike the limits above this one rejects nothing — it is advertised rather than enforced,
    /// because the ceiling it describes is not this server's. What actually truncates or refuses a long
    /// URL is whichever hop is strictest: 8 KB on a whole request line is the common default for a
    /// server or a proxy, and the number here is the budget a client is asked to stay inside of so it
    /// never finds out where the real edge is. A request that arrives is answered whatever its length,
    /// up to what one may inflate to, which is <see cref="QueryUrl.MaxRequestLength"/> and not set here.
    /// </para>
    /// <para>
    /// It is a deployment setting rather than something the model declares, since the ingress in front
    /// of a server is a property of where it runs — one model can be hosted behind two of them.
    /// Clients learn it from <see cref="WireFormat.UrlLimitHeader"/>, carried on every response.
    /// </para>
    /// <para>
    /// Zero is the exception, and is enforced: it says a query may never appear in a URL here, which is
    /// a statement about this deployment rather than a guess about a length. <c>MapScry</c> honours it
    /// by not mapping the GET routes, so routing answers such a request with a 405 naming POST and Scry
    /// never sees it. Setting it means giving up conditional requests — see /docs/caching.md.
    /// </para>
    /// </remarks>
    public int QueryUrlLimit { get; set; } = QueryUrl.MaxLength;

    // begin-snippet: scryOptionsDescribeComments
    /// <summary>
    /// Whether the description of the model carries its documentation comments: the summary the model's
    /// source has on each type and member a client can see. Off by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// They are read from the documentation file the compiler writes beside the model's assembly, which
    /// the model's project asks for with <c>GenerateDocumentationFile</c>. With no such file there is
    /// nothing to carry, and nothing fails.
    /// </para>
    /// <para>
    /// Off because a description is served to whoever the host lets read it, and a comment is written for
    /// whoever can read the source. What the model hides is never described, and a comment's reference to
    /// it is written as an ellipsis, but what the comment says in words is sent as it is.
    /// </para>
    /// </remarks>
    public bool DescribeComments { get; set; }
    // end-snippet

    /// <summary>
    /// Reports a query that used at least this fraction of a limit — <c>0.8</c> for eight tenths —
    /// to every registered <see cref="IScryAuditor"/>, as
    /// <see cref="ScryAuditEntry.ApproachedLimits"/>. Rejects nothing. Null, the default, reports
    /// nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A limit can only be tightened once it is known how close real traffic runs to it, and a limit
    /// that does nothing but reject never says: the queries that stayed inside it are exactly the
    /// ones it leaves no trace of. Set this, watch for a while, then tighten on what came back.
    /// </para>
    /// <para>
    /// It covers <see cref="MaxPipelineLength" />, <see cref="MaxExpressionNodes" />,
    /// <see cref="MaxCorrelatedSubqueries" />, <see cref="MaxPageSize" />,
    /// <see cref="MaxNavigationDepth" />, <see cref="MaxProjectionMembers" /> and
    /// <see cref="MaxInValues" />, and <see cref="MaxListRows" /> by the rows a list came back with.
    /// Two are left out. <see cref="MaxBatchSize" />, because a batch that
    /// stays inside it is audited per entry rather than as a batch, so there is no entry of its own to
    /// report it on. And <see cref="MaxExpressionDepth" />, because what the validator compares is how
    /// many times it recursed rather than how deeply the request nests — a number this could only
    /// mirror by repeating the shape of that walk, and would then misreport the day the two drifted.
    /// </para>
    /// <para>
    /// It costs one extra walk of the request, paid only where it is set, only once an auditor is
    /// registered to read the result, and only for a query that was not rejected — a refused request
    /// is never measured, so this cannot be used to make refusing cost more than it does.
    /// </para>
    /// </remarks>
    public double? LimitWatchFraction { get; set; }

    // begin-snippet: scryOptionsSubscriptions
    /// <summary>
    /// How many live queries this server holds open at once. Default zero, which maps no subscribe
    /// route at all: a live query is a connection held and a query re-run on other people's writes, so
    /// a deployment has one because it asked for one.
    /// </summary>
    /// <remarks>
    /// One past the limit is answered <c>503</c> with a <c>Retry-After</c>, and nothing about it runs.
    /// </remarks>
    public int MaxSubscriptions { get; set; }

    /// <summary>
    /// How many of those one caller may hold, where <see cref="Caller"/> can say who is asking.
    /// Default 20. One past it is answered <c>429</c>.
    /// </summary>
    public int MaxSubscriptionsPerCaller { get; set; } = 20;

    /// <summary>
    /// Who is asking: what a live query and a pending command are counted against, what a command is
    /// handed as its caller and audited under, and whose a pending command's outcome is. The
    /// authenticated name by default; null — an anonymous caller — is counted against nobody, so only
    /// the server-wide limits bound it.
    /// </summary>
    /// <remarks>
    /// Read from the authenticated principal or something derived from it, never from a header: a
    /// caller that names itself names somebody new each time, is bounded by nothing, and could claim
    /// somebody else's command.
    /// </remarks>
    public Func<HttpContext, string?> Caller { get; set; } = _ => _.User.Identity?.Name;

    /// <summary>
    /// The largest answer a live query may hold, in bytes. Default 1,048,576 (1 MB). An answer is
    /// written whole before it is compared with the one before it, so this is what a subscription can
    /// cost in memory — and one that outgrows it ends with a rejection saying so.
    /// </summary>
    public int MaxSubscriptionBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// How many live queries may be running against the database at once, across every subscription.
    /// Default 8. One write can make thousands of them due in the same instant; this is what turns
    /// that into a queue.
    /// </summary>
    public int MaxConcurrentSubscriptionRuns { get; set; } = 8;

    /// <summary>
    /// The least time between two runs of one live query. Default one second. Changes arriving inside
    /// it are not lost and not queued: the query runs once when the time is up and answers for all of
    /// them.
    /// </summary>
    public TimeSpan SubscriptionThrottle { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How often a live query is run whether or not anything reported a change. Default thirty
    /// seconds; null runs it only when told.
    /// </summary>
    /// <remarks>
    /// Reports make a live query fast; this makes it correct. It is what catches everything nothing
    /// reports — a bulk update nobody called <c>Notify</c> for, a write from another system, a policy
    /// that answers by a claim or the clock, a row a view derives from a table this query never names.
    /// A run that finds the answer unchanged sends nothing, so an idle poll costs a query and no
    /// bandwidth.
    /// </remarks>
    public TimeSpan? SubscriptionPollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often an idle live query over HTTP is sent a heartbeat. Default fifteen seconds. A hub
    /// relies on SignalR's keep-alive instead.
    /// </summary>
    public TimeSpan SubscriptionHeartbeat { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long one live query may run before the server ends it and the client asks again. Default
    /// thirty minutes; null ends it only when the authentication ticket expires.
    /// </summary>
    /// <remarks>
    /// Authorization is decided once per request, and a live query over HTTP is one request. Ending it
    /// is what makes a caller prove who they are again — so this, or the ticket's expiry where that is
    /// sooner, bounds how long a revoked caller keeps receiving answers. A hub ends a live query here
    /// too, but asks again over the same connection, which is not authenticated again: over a hub,
    /// the ticket's expiry alone is that bound.
    /// </remarks>
    public TimeSpan? SubscriptionLifetime { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Something that moves whenever the database is written — a change marker, a log position. Asked
    /// every <see cref="ChangeProbeInterval"/> while any live query is open, from a service scope of
    /// its own; when the answer differs from the last one, every live query is run again. Null, the
    /// default, asks nothing.
    /// </summary>
    /// <remarks>
    /// This sees every writer there is — another node, another system, raw SQL — without any of them
    /// knowing Scry exists, which makes the database the backplane. What it cannot say is which
    /// entities changed, so it re-runs everything; a run that finds nothing new still sends nothing.
    /// Returning null skips one probe. Scry.Server.Delta supplies one for a <c>DbContext</c> in a line.
    /// </remarks>
    public Func<IServiceProvider, Cancel, ValueTask<string?>>? ChangeProbe { get; set; }

    /// <summary>How often <see cref="ChangeProbe"/> is asked. Default one second.</summary>
    public TimeSpan ChangeProbeInterval { get; set; } = TimeSpan.FromSeconds(1);
    // end-snippet

    // begin-snippet: scryOptionsCommands
    /// <summary>
    /// How many commands may be in flight at once — accepted and not yet finished. Default zero, which
    /// maps no command route at all: a server serves writes because it said it would, and one that has
    /// not says nothing about the commands its model declares — every capability reads false.
    /// </summary>
    /// <remarks>
    /// One past the limit is answered <c>503</c> with a <c>Retry-After</c>, and nothing about it runs.
    /// When this is set, every command the model declares has to be handled — by a handler in the
    /// container or a dispatcher that claims it — or the server refuses to start.
    /// </remarks>
    public int MaxPendingCommands { get; set; }

    /// <summary>
    /// How many of those one caller may have in flight, where <see cref="Caller"/> can say who is
    /// asking. Default 20. One past it is answered <c>429</c>.
    /// </summary>
    public int MaxPendingCommandsPerCaller { get; set; } = 20;

    /// <summary>
    /// What a refusal reads as where the policy that refused gave no reason: a plain
    /// <see cref="ICommandPolicy{TCommand}"/>, a command that is not available, or one a query reads
    /// with no policy context to ask. It is the message of the 403 a plain policy's caller-wide
    /// refusal answers with, too. Default "Not permitted.".
    /// </summary>
    /// <remarks>
    /// Keeps <c>WhyNot{Command}</c> null exactly where <c>Can{Command}</c> is true, whichever kind of
    /// policy decided. A policy that says why, <see cref="ICommandReasons{TCommand}"/>, is shown as it
    /// says.
    /// </remarks>
    public string DefaultRefusal { get; set; } = "Not permitted.";

    /// <summary>
    /// How long a command a dispatcher carries is waited for before it is answered as pending. Default
    /// one second. A command finishing inside it is answered with its outcome in one response; one that
    /// does not is answered with a stream: pending at once, then the outcome when it lands.
    /// </summary>
    /// <remarks>
    /// A command with an in-process handler is handled in its request and answered with its outcome
    /// once the handler returns, however long that takes: it is never pending, and this does not apply.
    /// </remarks>
    public TimeSpan CommandSyncWindow { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a finished command's outcome is kept for a client asking for it again by its id.
    /// Default five minutes. A command still pending after twelve times this is failed as having
    /// received no completion — a handler that never answers must not hold its place for ever.
    /// </summary>
    public TimeSpan CommandRetention { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The largest command body read, in bytes. Default 65,536 (64 KiB). One declaring more is refused
    /// with a <c>413</c> before it is read, and one sending more is refused once it passes the limit.
    /// </summary>
    public int MaxCommandBytes { get; set; } = 64 * 1024;

    /// <summary>
    /// The most one command's files may come to together, in bytes, apart from the command itself, which
    /// <see cref="MaxCommandBytes"/> bounds. Default 30,000,000, which is what a web server takes in one
    /// request unless told otherwise. Each file is held to its own <see cref="CommandFileAttribute"/>, and
    /// a model whose files could come to more than this is refused at startup.
    /// </summary>
    public long MaxCommandFileBytes { get; set; } = 30_000_000;
    // end-snippet

    /// <summary>
    /// What an AI agent may do over MCP, where Scry.Server.Mcp is mapped. Default
    /// <see cref="ScryMcpAccess.Off"/>, which maps no MCP route at all.
    /// </summary>
    /// <remarks>
    /// <see cref="ScryMcpAccess.Read"/> serves the schema and queries;
    /// <see cref="ScryMcpAccess.ReadWrite"/> adds commands, and so needs
    /// <see cref="MaxPendingCommands"/> set, or the server refuses to start. Either way an agent is
    /// held to exactly what any other client is: the allow-list, validation, row and command policies,
    /// the limits and the audit.
    /// </remarks>
    public ScryMcpAccess Mcp { get; set; }

    /// <summary>
    /// The disclosure audit's settings, or null — the default — where it is off. Set by
    /// <see cref="UseDisclosureAudit(IScryDisclosureSink, Action{ScryDisclosureOptions}?)"/>.
    /// </summary>
    public ScryDisclosureOptions? Disclosure { get; private set; }

    /// <summary>
    /// Turns the disclosure audit on: every answer handed to a caller is recorded with
    /// <paramref name="sink"/> before it is sent, and an answer the sink does not accept is not sent.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Off, nothing is recorded and nothing is paid. On, a recorded response is sent
    /// <c>Cache-Control: no-store</c> unless the caller can ask whether it is still current: a query
    /// asked by URL on a server with <see cref="QueryFreshness"/> set may be kept by the caller's own
    /// cache, has to be asked about before each reuse, and the <c>304</c> that answers is recorded
    /// before it is sent.
    /// </para>
    /// <para>
    /// Every answer is recorded under a caller. <see cref="Caller"/> names them over HTTP, the hub
    /// and MCP; see <see cref="ScryDisclosureOptions.Caller"/> for any other transport.
    /// </para>
    /// </remarks>
    public void UseDisclosureAudit(IScryDisclosureSink sink, Action<ScryDisclosureOptions>? configure = null) =>
        Disclose(configure).Sink = sink;

    /// <summary>The same, for a sink built from the host's services — a connection, a path from configuration.</summary>
    public void UseDisclosureAudit(Func<IServiceProvider, IScryDisclosureSink> factory, Action<ScryDisclosureOptions>? configure = null) =>
        Disclose(configure).SinkFactory = factory;

    /// <summary>
    /// The same, for a sink that needs services of its own beside it. <paramref name="services"/> is
    /// run by <c>AddScry</c>.
    /// </summary>
    public void UseDisclosureAudit(
        Func<IServiceProvider, IScryDisclosureSink> factory,
        Action<IServiceCollection> services,
        Action<ScryDisclosureOptions>? configure = null)
    {
        var disclosure = Disclose(configure);
        disclosure.SinkFactory = factory;
        disclosure.Services = services;
    }

    ScryDisclosureOptions Disclose(Action<ScryDisclosureOptions>? configure)
    {
        var disclosure = new ScryDisclosureOptions();
        configure?.Invoke(disclosure);
        Disclosure = disclosure;
        return disclosure;
    }

    // Who to record an answer under, where the audit is on. Null where it is off, so a host that never
    // asked for the record pays nothing to name its callers.
    internal string? DisclosureCaller(HttpContext context)
    {
        if (Disclosure is null)
        {
            return null;
        }

        return Caller(context);
    }

    internal List<Type> Dispatchers { get; } = [];

    /// <summary>
    /// Adds a dispatcher: something that carries commands elsewhere — a message bus, a queue — and
    /// reports their outcome back. Resolved from the container, and asked in the order added which
    /// commands it claims; a command no dispatcher claims is handled in-process, in the request that
    /// sent it, by the <see cref="ICommandHandler{TCommand}"/> the container supplies, and one two
    /// dispatchers claim is refused at startup.
    /// </summary>
    public void AddDispatcher<TDispatcher>()
        where TDispatcher : class, ICommandDispatcher
    {
        if (!Dispatchers.Contains(typeof(TDispatcher)))
        {
            Dispatchers.Add(typeof(TDispatcher));
        }
    }

    /// <summary>
    /// The same, for a dispatcher built by <paramref name="factory"/> — which <c>AddScry</c> registers
    /// as a singleton, so a bus adapter can bring its dispatcher along with its configuration.
    /// </summary>
    public void AddDispatcher<TDispatcher>(Func<IServiceProvider, TDispatcher> factory)
        where TDispatcher : class, ICommandDispatcher
    {
        AddDispatcher<TDispatcher>();
        DispatcherServices.Add(_ => _.TryAddSingleton(factory));
    }

    internal List<Action<IServiceCollection>> DispatcherServices { get; } = [];

    /// <summary>
    /// The command mailbox's settings, or null where the server keeps none: a command's outcome is then
    /// held by the node that accepted it, in memory, for the client that sent it.
    /// </summary>
    public ScryCommandMailboxOptions? CommandMailbox { get; private set; }

    // begin-snippet: scryOptionsCommandMailbox
    /// <summary>
    /// Keeps each command a dispatcher carries for the caller that sent it, with how it ended, until
    /// one of that caller's clients acknowledges the outcome or
    /// <see cref="ScryCommandMailboxOptions.Retention"/> passes. Kept in this process's memory: see the
    /// overloads for a store every node shares.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Off, a command's outcome is held by the node that accepted it, for the client that sent it, and
    /// a restart or another device loses it. On, the outcome is the caller's: any node answers for it,
    /// and any client of that caller that reads the mailbox is given it, at least once.
    /// </para>
    /// <para>
    /// A mailbox is addressed by <see cref="Caller"/>, so that has to name one person, and the same
    /// person on every device. A command sent by nobody Scry can name is not kept.
    /// </para>
    /// <para>
    /// A command that cannot be written to the store is refused before it is handed on, so nothing
    /// finishes without its outcome having somewhere to go.
    /// </para>
    /// </remarks>
    public void UseCommandMailbox(Action<ScryCommandMailboxOptions>? configure = null) =>
        Mailbox(configure);

    /// <summary>The same, kept in <paramref name="store"/>.</summary>
    public void UseCommandMailbox(IScryCommandStore store, Action<ScryCommandMailboxOptions>? configure = null) =>
        Mailbox(configure).Store = store;

    /// <summary>The same, for a store built from the host's services — a connection, a path from configuration.</summary>
    public void UseCommandMailbox(Func<IServiceProvider, IScryCommandStore> factory, Action<ScryCommandMailboxOptions>? configure = null) =>
        Mailbox(configure).StoreFactory = factory;

    /// <summary>
    /// The same, for a store that needs services of its own beside it. <paramref name="services"/> is
    /// run by <c>AddScry</c>.
    /// </summary>
    public void UseCommandMailbox(
        Func<IServiceProvider, IScryCommandStore> factory,
        Action<IServiceCollection> services,
        Action<ScryCommandMailboxOptions>? configure = null)
    {
        var mailbox = Mailbox(configure);
        mailbox.StoreFactory = factory;
        mailbox.Services = services;
    }
    // end-snippet

    ScryCommandMailboxOptions Mailbox(Action<ScryCommandMailboxOptions>? configure)
    {
        var mailbox = new ScryCommandMailboxOptions();
        configure?.Invoke(mailbox);
        mailbox.Validate();
        CommandMailbox = mailbox;
        return mailbox;
    }

    /// <summary>
    /// Client usage's settings, or null where the server does not record what its clients send. Set by
    /// <see cref="UseClientUsage(Action{ScryClientUsageOptions}?)"/>.
    /// </summary>
    public ScryClientUsageOptions? ClientUsage { get; private set; }

    // begin-snippet: scryOptionsClientUsage
    /// <summary>
    /// Records what each client version sends: every query, command and attachment fetch answered, with
    /// its values taken out. <see cref="ScryProcessor.CheckClients"/> then says which of those clients a
    /// changed model would break. Kept in this process's memory: see the overloads for another store.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A client version is a schema stamp, which every generated client sends already. What is kept of a
    /// request is its names and its structure: never a value, and never who asked.
    /// </para>
    /// <para>
    /// It refuses nothing, and a failure to record never fails a request.
    /// </para>
    /// </remarks>
    public void UseClientUsage(Action<ScryClientUsageOptions>? configure = null) =>
        Usage(configure);

    /// <summary>The same, kept in <paramref name="store"/>.</summary>
    public void UseClientUsage(IScryUsageStore store, Action<ScryClientUsageOptions>? configure = null) =>
        Usage(configure).Store = store;

    /// <summary>The same, for a store built from the host's services: a connection, a path from configuration.</summary>
    public void UseClientUsage(Func<IServiceProvider, IScryUsageStore> factory, Action<ScryClientUsageOptions>? configure = null) =>
        Usage(configure).StoreFactory = factory;
    // end-snippet

    ScryClientUsageOptions Usage(Action<ScryClientUsageOptions>? configure)
    {
        var usage = new ScryClientUsageOptions();
        configure?.Invoke(usage);
        usage.Validate();
        ClientUsage = usage;
        return usage;
    }

    /// <summary>
    /// The settings for trusted queries, or null where the server answers any query the model and the
    /// limits allow. Set by <see cref="UseTrustedQueries"/>.
    /// </summary>
    public ScryTrustedQueryOptions? TrustedQueries { get; private set; }

    // begin-snippet: scryOptionsTrustedQueries
    /// <summary>
    /// Answers only the queries this server's own clients were built to ask, as the lists
    /// <see cref="ScryTrustedQueryOptions.Load"/> names say, and refuses every other as
    /// <see cref="ScryErrorCode.UnlistedQuery"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A query is looked up by what it asks, with its values taken out: the source, the members it
    /// filters, orders and returns by, and the filters themselves, each by itself. So a listed query may
    /// be sent with any value, and with any of its filters left out. Which rows a caller may have is a
    /// row policy's to say, before and after this alike.
    /// </para>
    /// <para>
    /// It narrows what may be asked and widens nothing. A listed query still meets the allow-list, the
    /// limits, the policies and the masks.
    /// </para>
    /// <para>
    /// Commands and attachments are not looked up. Each is one of a fixed set already, with a policy of
    /// its own.
    /// </para>
    /// </remarks>
    public void UseTrustedQueries(Action<ScryTrustedQueryOptions> configure)
        // end-snippet
    {
        var trusted = new ScryTrustedQueryOptions();
        configure(trusted);
        trusted.Validate();
        TrustedQueries = trusted;
    }

    internal Type? CommandTransaction { get; private set; }

    /// <summary>
    /// Runs every command sent inside a <typeparamref name="TTransaction"/>: begun before the request's
    /// context is first resolved, committed once the handler has returned and its changes are saved, and
    /// rolled back where anything failed, all before the command is answered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A handler runs in the request that sent its command, through the request's context, so without
    /// this each save is its own: a handler that saved and then failed, or whose caller left, has
    /// saved. With it, a command answered as completed is one whose changes are kept, and any other
    /// kept nothing.
    /// </para>
    /// <para>
    /// A command that is refused rolls it back too. A commit that fails fails the command, with the
    /// fixed message the client is shown for any failure it may not read the reason for. A command a
    /// dispatcher claims is committed once it has been handed on. Calling this again replaces what an
    /// earlier call set.
    /// </para>
    /// </remarks>
    public void UseCommandTransaction<TTransaction>()
        where TTransaction : ICommandTransaction =>
        CommandTransaction = typeof(TTransaction);

    /// <summary>
    /// What the rows a query would return are current as of — a database change marker, typically.
    /// Null, the default, writes no <c>ETag</c> and answers nothing conditionally.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When set, a query asked as a URL is answered with an <c>ETag</c> over the schema stamp, this
    /// token, the query, and <see cref="CacheScope"/>; a client sending that value back as
    /// <c>If-None-Match</c> is answered <c>304</c> rather than re-executed. Returning null skips one
    /// request rather than turning the whole thing off, so a source that cannot answer right now
    /// degrades to a full response.
    /// </para>
    /// <para>
    /// A delegate rather than a built-in reader because "has anything changed" has no one answer: a
    /// transaction log position, a change-tracking version, a counter in Redis. Scry.Server.Delta
    /// supplies one for a <c>DbContext</c> in a line.
    /// </para>
    /// <para>
    /// The token invalidates every query at once — anything written moves it, so one write empties the
    /// whole cache. That is why this suits a read-heavy database and not a write-heavy one.
    /// </para>
    /// </remarks>
    public Func<HttpContext, Cancel, ValueTask<string?>>? QueryFreshness { get; set; }

    /// <summary>
    /// Who a cached response belongs to. Anything a response varies by that its query does not
    /// describe: the tenant a row policy scopes rows to, the principal an attachment check answers
    /// for, a build id where a response shape can change without the queryable surface changing.
    /// </summary>
    /// <remarks>
    /// Without it, two callers asking the same question share an <c>ETag</c> — and a cache that holds
    /// one caller's rows will hand them to the next. A server whose answers can depend on the caller
    /// therefore has to set this before <see cref="QueryFreshness"/> is honoured: one with a row,
    /// attachment or mask policy, a policy-decided capability member, a POCO source supplied by a
    /// factory, or a policy deciding who may lift query filters (the full list is in
    /// /docs/caching.md). <c>MapScry</c> refuses to start otherwise, since the alternative is a leak
    /// that only shows up in production.
    /// </remarks>
    public Func<HttpContext, string?>? CacheScope { get; set; }

    /// <summary>
    /// The size in bytes past which a response stops being held whole and is sent as it is written.
    /// Default 65,536 (64 KB); zero holds every response whole, as every response once was.
    /// </summary>
    /// <remarks>
    /// This is not one of the limits above: crossing it rejects nothing and bounds nothing a client may
    /// ask for. It is the point at which an unbounded result stops being resident, and what it pays is
    /// the response's <c>Content-Length</c> — one that fits is sent whole and declares its length, and a
    /// failure part-way through one is still answered as a 400 or a 500 with a body. Past the threshold
    /// the status is long since committed, so a failure can only truncate the response; a truncated one
    /// is never mistakable for a complete one, because the host closes the connection without a
    /// terminating chunk rather than synthesising a valid end. A result that carries
    /// <c>[BinaryTransfer]</c> values is held whole whatever this says, since its raw parts have to
    /// precede the JSON document that references them.
    /// </remarks>
    public int ResponseSpillThreshold { get; set; } = 64 * 1024;

    /// <summary>
    /// The most a query's response may carry, in bytes — its JSON and its raw
    /// <c>[BinaryTransfer]</c> parts together — or null, the default, for no limit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="MaxPageSize"/> and <see cref="MaxProjectionMembers"/> bound how many rows and members
    /// a query asks for, never how large each value is, so a thousand rows of <c>varbinary(max)</c>
    /// pass both. This bounds what they add up to.
    /// </para>
    /// <para>
    /// How a response that reaches it ends depends on what has already gone out. One still held whole
    /// — which every result carrying binary parts is — is refused as a <c>400</c> saying so. One already
    /// past <see cref="ResponseSpillThreshold"/> has committed its status, so it is truncated, exactly
    /// as any failure part-way through it is. A stream ends with an error marker, as one reaching
    /// <see cref="MaxStreamRows"/> does. A batch counts what its entries carry, not the envelope around
    /// them, and refuses the entry that would cross it as its own result, answering the rest. However it
    /// ends, the query is cancelled, so the database sends little more than had been read by then.
    /// </para>
    /// <para>
    /// It bounds what accumulates, not the size of one value: the database hands a column over whole,
    /// so a single value is in memory before it can be measured. It applies to the HTTP endpoints, the
    /// SignalR hub and MCP. A live query's answer is bounded by <see cref="MaxSubscriptionBytes"/>
    /// instead, and the overloads of <see cref="ScryProcessor"/> that return a result as objects leave
    /// serializing it to their caller.
    /// </para>
    /// </remarks>
    public int? MaxResponseBytes { get; set; }

    /// <summary>
    /// The collation applied when a client asks for a case-sensitive string comparison. Null — the
    /// default — rejects such a request instead, so the feature is opt-in per deployment.
    /// </summary>
    /// <remarks>
    /// This is deliberately a server setting rather than something a request carries. A collation
    /// cannot be a query parameter: it is emitted into the SQL text, so accepting one from a client
    /// would be the one place an attacker-supplied string reached SQL as anything but a parameter.
    /// Naming it here keeps the request to an intent — case-sensitive or not — and the SQL-affecting
    /// string under the server's control. Set it to a collation the database actually has, e.g.
    /// <c>Latin1_General_CS_AS</c> on SQL Server.
    /// </remarks>
    public string? CaseSensitiveCollation { get; set; }

    /// <summary>
    /// The collation applied when a client asks for a case-insensitive string comparison. Null — the
    /// default — rejects such a request. See <see cref="CaseSensitiveCollation"/> for why this is
    /// configured rather than requested; e.g. <c>Latin1_General_CI_AS</c> on SQL Server.
    /// </summary>
    public string? CaseInsensitiveCollation { get; set; }

    /// <summary>
    /// Key used to seal keyset paging cursors (authenticated encryption, so a cursor is opaque as well
    /// as tamper-proof). When null a random per-process key is used, so cursors do not survive a
    /// restart or work across multiple instances — set a stable key for a scaled-out or
    /// restart-tolerant deployment. Sealing enforces the opaque-cursor contract and keeps the ordering
    /// keys it carries out of URLs and logs; it is not an authorization control (a decoded cursor is
    /// always re-validated and policy-filtered). A page asked for twice carries the same cursor, so
    /// that the page after it is one URL a cache can hold, except where the ordering is over a
    /// <c>[Sensitive]</c> member. The <c>ETag</c>s of
    /// <see cref="QueryFreshness"/> are signed with it too, so instances share their tags only where
    /// they share this key.
    /// </summary>
    public byte[]? CursorKey { get; set; }

    /// <summary>
    /// Where the database puts null in an ascending order, for a page ordered by a nullable member to
    /// be resumed by cursor. Null — the default — goes by the context's provider: SQL Server, SQLite,
    /// MySQL and EF's in-memory provider put it first, PostgreSQL and Oracle last, and under any other
    /// provider such a page carries no cursor and is paged by offset.
    /// </summary>
    /// <remarks>
    /// This describes the database and changes no statement. Set it for a provider that is not one of
    /// those, or for a database that differs from what its provider is for, as CockroachDB behind
    /// Npgsql does. A wrong value does not fail: a page's seek then loses rows where the nulls begin.
    /// Leave it null for a database that puts null at the same end of an ascending and a descending
    /// order, which neither value describes. A <c>[QueryablePoco]</c> source is ordered in memory, where
    /// null comes first whatever this says.
    /// </remarks>
    public ScryNullOrder? NullOrder { get; set; }

    /// <summary>
    /// Whether startup translates each navigation that steps into a row-policied source, to prove the
    /// policy composes where it is applied. On by default: the alternative to failing here is failing
    /// as a generic 500 on the first client to name such a member.
    /// </summary>
    /// <remarks>
    /// Probing resolves and runs every such policy once, outside a request — with no principal, and
    /// with empty headers. Clear this where a policy cannot answer under those conditions; the policy
    /// still applies per request either way, and only the startup proof is given up.
    /// </remarks>
    public bool ProbePoliciedNavigations { get; set; } = true;

    /// <summary>
    /// Whether <c>MapScry</c> may start with an opted-in entity or view type the context does not
    /// map. Off by default: such a source is advertised by introspection and answers nothing, so it
    /// is refused at startup naming the type. Set this where one model assembly serves several
    /// contexts and each opts in types the others map; a query naming a source this context lacks is
    /// then rejected as an unknown source, never faulted.
    /// </summary>
    public bool AllowUnmappedSources { get; set; }

    /// <summary>
    /// Whether <c>MapScry</c> may start with a type carrying a row policy that a source it derives from
    /// does not. Off by default: a policy inherits downwards only, so the base source returns and
    /// counts the rows that policy hides, and a filter over the base's members asks about them. Such
    /// a type is refused at startup naming both. This allows every one, those added later included;
    /// <see cref="AllowUnpolicedBaseSourcesOf{T}"/> allows one type and keeps the check for the rest.
    /// </summary>
    public bool AllowUnpolicedBaseSources { get; set; }

    internal HashSet<Type> UnpolicedBaseSourcesOf { get; } = [];

    /// <summary>
    /// Lets <c>MapScry</c> start although the row policy <typeparamref name="T"/> declares is on no
    /// source it derives from. For where reading those rows through the base is intended, and for
    /// where the base hides them by a policy of its own, which startup cannot tell.
    /// </summary>
    /// <remarks>
    /// Named for the type that declares the policy, which startup names when it refuses, and covers the
    /// types that inherit it. A policy one of those declares for itself is still checked.
    /// </remarks>
    public void AllowUnpolicedBaseSourcesOf<T>()
        where T : class =>
        UnpolicedBaseSourcesOf.Add(typeof(T));

    /// <summary>
    /// The assembly read for opted-in types and commands — the one a client's <c>ScryModelDll</c>
    /// names. Defaults to the context's own assembly. Set it where the annotated types ship apart
    /// from the context: a model package whose context the host declares, or derives from one the
    /// package declares.
    /// </summary>
    /// <remarks>
    /// Only this assembly is read, as only it is read by the generator: a member, enum, or result
    /// type declared anywhere else is refused at startup rather than exposed to a client that could
    /// never see it.
    /// </remarks>
    public Assembly ModelAssembly { get; set; } = contextType.Assembly;

    internal Type ContextType { get; private set; } = contextType;

    internal Dictionary<Type, Func<IServiceProvider, IQueryable>> PocoSources { get; } = [];

    // The POCO sources supplied by a factory, which is given the request's services and so may
    // answer by who asked.
    internal HashSet<Type> FactoryPocoSources { get; } = [];

    internal Dictionary<Type, (Type Policy, DeniedRowHandling Handling)> Policies { get; } = [];

    /// <summary>Registers the data for a <c>[QueryablePoco]</c> source, resolved per request.</summary>
    /// <remarks>
    /// The factory is given the request's services and may answer by who asked, so a source
    /// registered this way counts as one whose rows depend on the caller: with
    /// <see cref="QueryFreshness"/> set, <c>MapScry</c> refuses to start until <see cref="CacheScope"/>
    /// says what a cached response belongs to. Data that is the same for every caller is registered
    /// as the collection itself, which asks nothing of the caller.
    /// </remarks>
    public void AddPocoSource<T>(Func<IServiceProvider, IEnumerable<T>> factory)
        where T : class
    {
        PocoSources[typeof(T)] = services => factory(services).AsQueryable();
        FactoryPocoSources.Add(typeof(T));
    }

    /// <summary>Registers a fixed in-memory <c>[QueryablePoco]</c> source.</summary>
    public void AddPocoSource<T>(IEnumerable<T> items)
        where T : class
    {
        PocoSources[typeof(T)] = _ => items.AsQueryable();
        FactoryPocoSources.Remove(typeof(T));
    }

    /// <summary>
    /// Attaches a row/instance policy to an entity, replacing any <c>[ReturnableWith]</c> on that same
    /// type. Like the attribute it also covers every opted-in type deriving from that one, whose own
    /// policies narrow further rather than replace this one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The policy is composed once at startup as well as per request. <c>EnsureReady</c> — what
    /// <c>MapScry</c> and <c>MapScryHub</c> run — constructs every policy from a scope made of the
    /// host's root services, and, unless <see cref="ProbePoliciedNavigations"/> is cleared, calls
    /// <c>Filter</c> on each once to prove it translates where it is applied: with no HTTP request, no
    /// principal, and empty headers. A policy, or a service it depends on such as the current user,
    /// has to tolerate that — answer for an anonymous caller, or defer reading the request until the
    /// query runs — or the host clears <see cref="ProbePoliciedNavigations"/> and gives up only the
    /// startup proof.
    /// </para>
    /// <para>
    /// A <c>[QueryableCollection]</c> of <typeparamref name="TEntity"/> is read through the policy, as
    /// a navigation into it is (<see cref="DeniedRowHandling.CollectionNavigation"/> is
    /// <see cref="DeniedCollectionMode.Hide"/> by default).
    /// </para>
    /// </remarks>
    public void AddPolicy<TEntity, TPolicy>()
        where TPolicy : IReturnablePolicy<TEntity> =>
        AddPolicy<TEntity, TPolicy>(DeniedRowHandling.Default);

    /// <summary>
    /// The same, saying what the policy's denied rows produce rather than taking the hide-everywhere
    /// default. The handling travels with this registration only: a base's policy keeps its own.
    /// </summary>
    /// <remarks>
    /// Composed once at startup with no request, as <see cref="AddPolicy{TEntity,TPolicy}()"/>
    /// describes.
    /// </remarks>
    public void AddPolicy<TEntity, TPolicy>(DeniedRowHandling handling)
        where TPolicy : IReturnablePolicy<TEntity> =>
        Policies[typeof(TEntity)] = (typeof(TPolicy), handling);

    internal Dictionary<Type, (Type Policy, LambdaExpression Version, DeniedRowHandling Handling)> CachedPolicies { get; } = [];

    /// <summary>
    /// Where cached row policies keep their answers. In this process by default, which is enough for a
    /// single server; a deployment running several, or one that would rather not decide every row again
    /// after a restart, sets a store of its own.
    /// </summary>
    public ICachedPolicyStore CachedPolicyStore { get; set; } = new MemoryCachedPolicyStore();

    /// <summary>
    /// The most rows one caller may be allowed by a cached policy before a query is refused rather than
    /// run. Null for no limit. Every allowed key travels to the database with each query, so this is
    /// what turns an allow-list that quietly grew unbounded into a failed query rather than a slow one.
    /// The caller gets the ordinary 500; the message naming the policy and the count is the server's.
    /// </summary>
    public int? MaxCachedPolicyKeys { get; set; }

    /// <summary>
    /// The most undecided rows one refresh of a cached policy may read and decide — on a scope
    /// nothing has been decided for yet, every row of the table. Null for no limit. A refresh under
    /// the bound counts before it reads, so a table past it costs one COUNT and a refusal naming this
    /// option rather than a materialization. The cold cost is paid per scope key — on a per-user
    /// scope, once by every new caller — and this is what keeps it from being the size of the table.
    /// </summary>
    public int? MaxCachedPolicyRows { get; set; }

    /// <summary>
    /// How long a cached policy waits after first reading a version before its watermark passes it.
    /// A writer can take a version and commit after another writer's higher one has been read; until
    /// the watermark passes a version, the rows past the last one it passed are read again on every
    /// refresh (and decided again only where their version moved), so a row committed late within
    /// this window is still decided. Set it longer than the longest transaction that writes the
    /// version column. <see cref="TimeSpan.Zero"/> passes every version as soon as it is read.
    /// Thirty seconds by default.
    /// </summary>
    public TimeSpan CachedPolicySettle { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Attaches a row policy whose decision is too expensive to make in SQL. The policy answers one row
    /// at a time in C#; the server remembers the answers and composes a membership test over the keys
    /// this caller may see, wherever a row policy applies.
    /// </summary>
    /// <param name="version">
    /// A column that goes up whenever the row changes — a <c>ulong</c>-mapped <c>rowversion</c>, a
    /// counter, a last-modified stamp. It is what lets a new or changed row be decided on its first
    /// read without every other row being decided again, so index it.
    /// </param>
    /// <param name="handling">What a denied row produces; hidden everywhere by default.</param>
    /// <remarks>
    /// Registered in code rather than by attribute: the version column is an expression, and which
    /// store the answers live in is a property of the deployment rather than of the model. The rows
    /// are remembered by their primary key, derived the same way an attachment's is and checked
    /// against the real one at startup.
    /// </remarks>
    public void AddCachedPolicy<TEntity, TVersion, TPolicy>(
        Expression<Func<TEntity, TVersion>> version,
        DeniedRowHandling? handling = null)
        where TEntity : class
        where TVersion : struct
        where TPolicy : ICachedRowPolicy<TEntity> =>
        CachedPolicies[typeof(TEntity)] = (typeof(TPolicy), version, handling ?? DeniedRowHandling.Default);

    internal Func<IServiceProvider, IScryChangeBackplane>? Backplane { get; private set; }

    /// <summary>
    /// Carries this node's changes to the deployment's other nodes, and theirs to this one, so a write
    /// on any of them re-asks the live queries held by all. Unset — the default — a node hears only
    /// its own writes, which is everything a single server needs.
    /// </summary>
    /// <remarks>
    /// The backplane is built from the host's services, so it may take whatever it needs from them —
    /// a connection multiplexer, a message session. A deployment whose database can say when it was
    /// last written needs none: see <c>ChangeProbe</c>.
    /// </remarks>
    public void UseBackplane<TBackplane>()
        where TBackplane : class, IScryChangeBackplane =>
        Backplane = ActivatorUtilities.GetServiceOrCreateInstance<TBackplane>;

    /// <summary>The same, built by <paramref name="factory"/> rather than by its constructor.</summary>
    public void UseBackplane(Func<IServiceProvider, IScryChangeBackplane> factory) =>
        Backplane = factory;

    /// <summary>
    /// The same, for a backplane that needs services of its own beside it — something its transport
    /// resolves from the container and the backplane has to share, as a message handler and the
    /// backplane it hands its messages to do. <paramref name="services"/> is run by <c>AddScry</c>.
    /// </summary>
    public void UseBackplane(Func<IServiceProvider, IScryChangeBackplane> factory, Action<IServiceCollection> services)
    {
        Backplane = factory;
        BackplaneServices = services;
    }

    internal Action<IServiceCollection>? BackplaneServices { get; private set; }

    internal Dictionary<Type, Type> AttachmentPolicies { get; } = [];

    /// <summary>
    /// Attaches the authorization check for an entity's <c>[Attachment]</c> members, replacing any
    /// <c>[AttachmentWith]</c> on that same type. A type exposing an attachment must have one, here or
    /// as the attribute, or the server refuses to start.
    /// </summary>
    public void AddAttachmentPolicy<TEntity, TPolicy>()
        where TPolicy : IAttachmentPolicy<TEntity> =>
        AttachmentPolicies[typeof(TEntity)] = typeof(TPolicy);

    internal HashSet<Type> BaseAttachmentPolicyFor { get; } = [];

    /// <summary>
    /// Lets <c>MapScry</c> start although an attachment of <typeparamref name="T"/> can be fetched
    /// through a source it derives from, whose attachment policy is another. For where that is
    /// intended, and for where the base's policy already decides for these rows, which startup cannot
    /// tell. Refused otherwise, since the policy <typeparamref name="T"/> declares is never asked there.
    /// </summary>
    /// <remarks>
    /// Named for the type that declares the policy, which startup names when it refuses, and covers the
    /// types that inherit it. Says nothing of a row policy, which
    /// <see cref="AllowUnpolicedBaseSourcesOf{T}"/> is for.
    /// </remarks>
    public void AllowBaseAttachmentPolicyFor<T>()
        where T : class =>
        BaseAttachmentPolicyFor.Add(typeof(T));

    internal Dictionary<(Type Entity, string Member), Type> MaskPolicies { get; } = [];

    /// <summary>
    /// Attaches the mask policy deciding where each named <c>[Masked]</c> member of
    /// <typeparamref name="TEntity"/> is shown, replacing any policy its attribute names. For a host
    /// whose model does not reference the policy, which reads the caller. Naming a member the model does
    /// not mark <c>[Masked]</c> is refused at startup: the marking is what generates a client with room
    /// for the null a masked member reads as.
    /// </summary>
    public void AddMaskPolicy<TEntity, TPolicy>(params Expression<Func<TEntity, object?>>[] members)
        where TPolicy : IMaskPolicy<TEntity>
    {
        if (members.Length == 0)
        {
            throw new ArgumentException($"A mask policy for '{typeof(TEntity).Name}' names at least one member it decides, as _ => _.Salary.");
        }

        foreach (var member in members)
        {
            MaskPolicies[(typeof(TEntity), ScryDisclosureOptions.Member(member, "A masked member").Name)] = typeof(TPolicy);
        }
    }

    internal QueryFilterAllowance? QueryFilters { get; private set; }

    /// <summary>
    /// Lets a query lift the model's query filters with <c>IgnoreQueryFilters()</c>, for every caller,
    /// so it reads the rows they hide — the soft-deleted ones, typically — beside the rest. Without
    /// this a query asking to is refused.
    /// </summary>
    /// <param name="filters">
    /// The keys of the filters lifted, as the model declares them with <c>HasQueryFilter("SoftDelete", ...)</c>;
    /// the others stay. Name none to lift every filter, unnamed ones too — only for a model whose filters
    /// decide nothing about who may read a row, since row policies are what still apply.
    /// </param>
    /// <remarks>
    /// The same filters are lifted to find the row of a command marked
    /// <c>[Command(IgnoreQueryFilters = true)]</c>. Calling this again replaces what an earlier call allowed.
    /// </remarks>
    public void AllowIgnoringQueryFilters(params string[] filters) =>
        QueryFilters = QueryFilterAllowance.Of(filters, policy: null);

    /// <summary>
    /// Lets a query lift the model's query filters with <c>IgnoreQueryFilters()</c>, for the callers
    /// <typeparamref name="TPolicy"/> allows: a query from any other caller asking to is refused, as a 403.
    /// </summary>
    /// <param name="filters">
    /// The keys of the filters lifted, as the model declares them with <c>HasQueryFilter("SoftDelete", ...)</c>;
    /// the others stay. Name none to lift every filter, unnamed ones too.
    /// </param>
    /// <remarks>
    /// Whether a query is answered then depends on who asked, so a host answering conditionally
    /// (<see cref="QueryFreshness"/>) has to set <see cref="CacheScope"/>. Calling this again replaces
    /// what an earlier call allowed.
    /// </remarks>
    public void AllowIgnoringQueryFilters<TPolicy>(params string[] filters)
        where TPolicy : IQueryFilterPolicy =>
        QueryFilters = QueryFilterAllowance.Of(filters, typeof(TPolicy));

    internal Type? ReadOnlyPolicy { get; private set; }

    /// <summary>
    /// Puts every command behind <typeparamref name="TPolicy"/>, which says whether the server takes
    /// commands right now: while it answers a reason, a command is refused with it, as a 409 coded
    /// <see cref="ScryErrorCode.ReadOnly"/>, and reads as refused with it in the capabilities a caller
    /// is told and on every row's <c>Can{Command}</c> and <c>WhyNot{Command}</c>. A command marked
    /// <c>[Command(WhileReadOnly = true)]</c> is decided as at any other time.
    /// </summary>
    /// <remarks>
    /// Queries are answered as at any other time: a command is the only way to write through Scry. A
    /// command already accepted runs to its end. Calling this again replaces the earlier policy.
    /// </remarks>
    public void UseReadOnlyPolicy<TPolicy>()
        where TPolicy : IReadOnlyPolicy =>
        ReadOnlyPolicy = typeof(TPolicy);

    internal Dictionary<Type, Type> CommandPolicies { get; } = [];

    /// <summary>
    /// Attaches the policy deciding who may send a command — and, where it also implements
    /// <see cref="ICommandPolicy{TCommand, TEntity}"/>, against which rows — replacing any
    /// <c>[Command(Policy = ...)]</c> on the command. A command with no policy may be sent by anyone
    /// its endpoint admits.
    /// </summary>
    public void AddCommandPolicy<TCommand, TPolicy>()
        where TPolicy : ICommandPolicy<TCommand> =>
        CommandPolicies[typeof(TCommand)] = typeof(TPolicy);

    /// <summary>
    /// Attaches a policy that decides from what the command carries
    /// (<see cref="ICommandPayloadPolicy{TCommand}"/>) and from nothing else, replacing any
    /// <c>[Command(Policy = ...)]</c> on the command. A policy implementing both interfaces may be
    /// attached with either method; a command has one policy.
    /// </summary>
    public void AddCommandPayloadPolicy<TCommand, TPolicy>()
        where TPolicy : ICommandPayloadPolicy<TCommand> =>
        CommandPolicies[typeof(TCommand)] = typeof(TPolicy);

    internal Dictionary<Type, List<Type>> CommandValidators { get; } = [];

    /// <summary>
    /// Adds a validator saying what is wrong with a command's payload, member by member, before anything
    /// runs. A command may have several, asked in the order added, and the sender is told every error any
    /// of them found. Adding one already added changes nothing.
    /// </summary>
    public void AddCommandValidator<TCommand, TValidator>()
        where TValidator : ICommandValidator<TCommand>
    {
        if (!CommandValidators.TryGetValue(typeof(TCommand), out var validators))
        {
            validators = [];
            CommandValidators[typeof(TCommand)] = validators;
        }

        if (!validators.Contains(typeof(TValidator)))
        {
            validators.Add(typeof(TValidator));
        }
    }

    internal Dictionary<Type, Type> CapabilityPolicies { get; } = [];

    /// <summary>
    /// Attaches the policy deciding a capability — and, where it also implements
    /// <see cref="ICapabilityPolicy{TCapability, TEntity}"/>, for which rows — replacing any
    /// <c>[Capability(Policy = ...)]</c> on it. A capability with no policy refuses to start.
    /// </summary>
    public void AddCapabilityPolicy<TCapability, TPolicy>()
        where TPolicy : ICapabilityPolicy<TCapability> =>
        CapabilityPolicies[typeof(TCapability)] = typeof(TPolicy);
}
