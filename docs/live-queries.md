# Live queries

A live query returns its result now, and again whenever that result changes. The LINQ is the same as for `ToListAsync`. Calling `Live()` in place of `ToListAsync` makes the rows keep arriving.

<img src="../samples/Sample.Tests/UiScreenshotTests.SampleLive.verified.png" border="1" alt="The sample's live page: a table of orders and a live count, with buttons that write to the server and a switch between the SSE and SignalR transports">

The query itself is an ordinary one. Every time it runs, it is validated against the allow-list, run through the row policies and recorded by the auditors, exactly like a one-off query. The difference is when it runs: the server runs it again when the data it read changes, and sends the new answer only if it differs from the previous one.


## Consuming one

A live query is a description, not a connection. Nothing is sent to the server until the live query is consumed, and there are three ways to consume it.

<!-- snippet: liveTerminals -->
<a id='snippet-liveTerminals'></a>
```cs
/// <summary>
/// The query's rows, now and again whenever they change. Each answer is the whole current result.
/// </summary>
public static ScryLiveQuery<IReadOnlyList<T>> Live<T>(this IQueryable<T> source)
{
    var client = Client(Scry(source));
    var (plan, pipeline) = Plan(source);
    return Open<T, IReadOnlyList<T>>(
        source,
        terminal: null,
        pipeline,
        response =>
        {
            EnsureKind(response, ResultKind.List);
            return AttachmentBinder.Bind(Materialize<List<T>>(source, response), plan, client) ?? [];
        });
}

/// <summary>How many rows the query has, now and again whenever that changes.</summary>
public static ScryLiveQuery<int> LiveCount<T>(this IQueryable<T> source) =>
    LiveScalar<T, int>(source, new CountOp());

/// <summary>How many rows match <paramref name="predicate"/>, now and again whenever that changes.</summary>
public static ScryLiveQuery<int> LiveCount<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate) =>
    LiveScalar<T, int>(source, new CountOp(Predicate(predicate)));

/// <summary>How many rows the query has as a 64-bit integer, now and again whenever that changes.</summary>
public static ScryLiveQuery<long> LiveLongCount<T>(this IQueryable<T> source) =>
    LiveScalar<T, long>(source, new LongCountOp());

/// <summary>Whether the query has any rows, now and again whenever that changes.</summary>
public static ScryLiveQuery<bool> LiveAny<T>(this IQueryable<T> source) =>
    LiveScalar<T, bool>(source, new AnyOp(Predicate: null));

/// <summary>Whether any row matches <paramref name="predicate"/>, now and again whenever that changes.</summary>
public static ScryLiveQuery<bool> LiveAny<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate) =>
    LiveScalar<T, bool>(source, new AnyOp(Predicate(predicate)));

/// <summary>
/// The query's first row, or default where it has none, now and again whenever that changes —
/// which includes a different row becoming the first.
/// </summary>
public static ScryLiveQuery<T?> LiveFirstOrDefault<T>(this IQueryable<T> source) =>
    LiveSingle(source, new FirstOp(OrDefault: true, Predicate: null));

/// <summary>The first row matching <paramref name="predicate"/>, or default, now and again whenever that changes.</summary>
public static ScryLiveQuery<T?> LiveFirstOrDefault<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate) =>
    LiveSingle(source, new FirstOp(OrDefault: true, Predicate(predicate)));

/// <summary>
/// The query's only row, or default where it has none, now and again whenever that changes. What a
/// detail view of one record wants: the record as it is, for as long as it is on screen.
/// </summary>
public static ScryLiveQuery<T?> LiveSingleOrDefault<T>(this IQueryable<T> source) =>
    LiveSingle(source, new SingleOp(OrDefault: true, Predicate: null));

/// <summary>The only row matching <paramref name="predicate"/>, or default, now and again whenever that changes.</summary>
public static ScryLiveQuery<T?> LiveSingleOrDefault<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate) =>
    LiveSingle(source, new SingleOp(OrDefault: true, Predicate(predicate)));
```
<sup><a href='/src/Scry.Client/ScryQueryableExtensions.Live.cs#L8-L68' title='Snippet source file'>snippet source</a> | <a href='#snippet-liveTerminals' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Every answer is the query's whole current result (a list's rows, a count's number), never a difference from the previous answer. The values a query closes over are read once, when `Live()` is called. A live query over `_.Region == region` keeps querying the region that the variable held at that moment.


### As a stream

A live query is an `IAsyncEnumerable`, so it is read like any other. The next answer is not read until the loop asks for it, so a slow consumer gets the latest state when it is ready, rather than a backlog. Cancelling the token ends the live query and tells the server.

<!-- snippet: consoleLive -->
<a id='snippet-consoleLive'></a>
```cs
static async Task WatchOrders(ScryQuery query)
{
    using var leaving = new CancelSource();
    Console.CancelKeyPress += (_, pressed) =>
    {
        pressed.Cancel = true;
        leaving.Cancel();
    };

    Console.WriteLine("Watching orders. Ctrl+C to stop.");
    Console.WriteLine();
    var orders = query
        .Order
        .OrderBy(_ => _.Id)
        .Select(_ => new OrderRow(_.Id, _.Region, _.Amount))
        .Live();

    try
    {
        await foreach (var answer in orders.WithCancellation(leaving.Token))
        {
            Console.WriteLine($"{DateTime.Now:T}");
            WriteTable(
                ["Id", "Region", "Amount"],
                [.. answer.Select(_ => new[] {_.Id.ToString(), _.Region, _.Amount.ToString("0.00")})]);
        }
    }
    catch (OperationCanceledException)
    {
        // Ctrl+C.
    }
}
```
<sup><a href='/samples/Sample.ConsoleClient/Program.cs#L70-L103' title='Snippet source file'>snippet source</a> | <a href='#snippet-consoleLive' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### With a callback

`Subscribe` passes each answer to a callback, one at a time and in order, and returns a `ScrySubscription`. Disposing the subscription ends the live query, and nothing is delivered after `Dispose` returns.

<!-- snippet: liveCallback -->
<a id='snippet-liveCallback'></a>
```cs
protected override void Start()
{
    // The LINQ is what it would be for ToListAsync. Live() in its place means the answer keeps
    // arriving: now, and again whenever the rows it reads change.
    rows = Query
        .Order
        .OrderBy(_ => _.Id)
        .Select(_ => new OrderRow(_.Id, _.Region, _.Amount))
        .Live()
        .Subscribe(
            answer =>
            {
                orders = answer;
                InvokeAsync(StateHasChanged);
            },
            Failed);

    // Any terminal can be live. This one is a second subscription of its own, and the server
    // sends it a number rather than the rows.
    counting = Query
        .Order
        .LiveCount()
        .Subscribe(
            answer =>
            {
                count = answer;
                InvokeAsync(StateHasChanged);
            },
            Failed);
}

// A subscription outlives nothing: leaving the page ends it, and the server is told.
protected override async ValueTask Stop()
{
    if (rows is not null)
    {
        await rows.DisposeAsync();
    }

    if (counting is not null)
    {
        await counting.DisposeAsync();
    }
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Live/LiveCallback.razor.cs#L25-L70' title='Snippet source file'>snippet source</a> | <a href='#snippet-liveCallback' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A subscription created on a `SynchronizationContext` (a WPF or Windows Forms UI thread, or a Blazor Server circuit) delivers its answers on that context. So a callback can update what the context owns without marshalling. Reading and deserializing happen off that context.

<!-- snippet: winFormsLive -->
<a id='snippet-winFormsLive'></a>
```cs
void OnLiveChanged()
{
    subscription?.Dispose();
    subscription = null;
    refresh.Enabled = !live.Checked;
    if (!live.Checked)
    {
        return;
    }

    status.Text = "Connecting...";
    subscription = query
        .Employee
        .Where(_ => _.Active)
        .OrderBy(_ => _.Name)
        .Select(_ => new EmployeeRow(_.Id, _.Name, _.Status, _.Manager!.Name, _.Department!.Name))
        .Live()
        .Subscribe(
            rows =>
            {
                binding.DataSource = rows;
                status.Text = $"{rows.Count} active employees, live as of {DateTime.Now:T}";
            },
            exception => status.Text = $"The live query ended: {exception.Message}");
}
```
<sup><a href='/samples/Sample.WinFormsClient/MainForm.cs#L153-L179' title='Snippet source file'>snippet source</a> | <a href='#snippet-winFormsLive' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An asynchronous callback has its own overload, `Subscribe(Func<T, Task>)`, so that `async rows => …` is awaited before the next answer is read. Bound to the `Action` overload, it would be an `async void` whose failures are lost.

`ScrySubscription.State` reports where a subscription is in its lifecycle: `Connecting`, `Live`, `Reconnecting`, `Closed` or `Faulted`. `StateChanged` is raised when the state changes, so a "reconnecting…" banner can bind to it. `Completion` completes when the subscription ends, and never faults. A failure is available on `Error`, and has already been passed to the error callback.


### As an observable

`AsObservable()` returns a plain `IObservable<T>`. That interface ships with .NET, and it is all that System.Reactive, R3 or any other reactive library needs. Scry references none of these libraries.

<!-- snippet: liveReactive -->
<a id='snippet-liveReactive'></a>
```cs
protected override void Start() =>
    subscription = Query
        .Order
        .Select(_ => new OrderRow(_.Id, _.Region, _.Amount))
        .Live()
        // From here down it is Rx. Each answer is the whole result, so an operator that wants
        // the difference between two of them folds them together itself.
        .AsObservable()
        .Select(_ =>
            new Totals(
                _.Count,
                _.Sum(_ => _.Amount),
                Change: 0))
        .Scan((previous, next) => next with
        {
            Change = next.Total - previous.Total
        })
        .DistinctUntilChanged()
        .Subscribe(
            next =>
            {
                totals = next;
                InvokeAsync(StateHasChanged);
            },
            exception =>
            {
                error = exception.Message;
                InvokeAsync(StateHasChanged);
            });

// Disposing the Rx subscription disposes the one under it, which ends the live query.
protected override ValueTask Stop()
{
    subscription?.Dispose();
    return ValueTask.CompletedTask;
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Live/LiveReactive.razor.cs#L17-L54' title='Snippet source file'>snippet source</a> | <a href='#snippet-liveReactive' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Calls to an observer never overlap. At most one of `OnError` and `OnCompleted` is called, and nothing is called after it. Nothing at all is called after the subscription's `Dispose` returns. No synchronization context is captured, because a reactive pipeline decides for itself where its observer is called:

<!-- snippet: wpfLive -->
<a id='snippet-wpfLive'></a>
```cs
void OnLiveChanged(object sender, RoutedEventArgs args)
{
    live?.Dispose();
    live = null;
    RefreshButton.IsEnabled = LiveCheckBox.IsChecked != true;
    if (LiveCheckBox.IsChecked != true)
    {
        return;
    }

    StatusText.Text = "Connecting...";
    live = query
        .Employee
        .Where(_ => _.Active)
        .OrderBy(_ => _.Name)
        .Select(_ => new EmployeeRow(_.Id, _.Name, _.Status, _.Manager!.Name, _.Department!.Name))
        .Live()
        .AsObservable()
        .ObserveOn(SynchronizationContext.Current!)
        .Subscribe(
            rows =>
            {
                EmployeeGrid.ItemsSource = rows;
                StatusText.Text = $"{rows.Count} active employees, live as of {DateTime.Now:T}";
            },
            exception => StatusText.Text = $"The live query ended: {exception.Message}");
}
```
<sup><a href='/samples/Sample.WpfClient/MainWindow.xaml.cs#L78-L106' title='Snippet source file'>snippet source</a> | <a href='#snippet-wpfLive' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

F# needs no extra package. `FSharp.Core` has its own `Observable` module over the same interface:

<!-- snippet: fsharpLiveObservable -->
<a id='snippet-fsharpLiveObservable'></a>
```fs
/// A live query as an observable, composed with FSharp.Core's own Observable module. There is no
/// reactive package here: Scry hands over the IObservable that ships with .NET, and F# already
/// knows what to do with one. Each answer is the whole current result.
let activeNames (query: ScryQuery) : IObservable<string list> =
    (Queries.activeEmployees query).Live().AsObservable()
    |> Observable.map (fun rows -> rows |> Seq.map _.Name |> List.ofSeq)
```
<sup><a href='/samples/Sample.FSharp/Live.fs#L11-L18' title='Snippet source file'>snippet source</a> | <a href='#snippet-fsharpLiveObservable' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Sharing one between several consumers

Each enumeration, each `Subscribe` call and each observer opens its own subscription on the server. When several parts of a page need the same answers, let the page own one subscription and publish what arrives. With Rx, use `Publish().RefCount()`. With an in-process bus such as [MessagePipe](https://github.com/Cysharp/MessagePipe), make the callback a publisher's `Publish`:

<!-- snippet: liveMessagePipe -->
<a id='snippet-liveMessagePipe'></a>
```cs
// The whole of the integration: a live query's callback is a publisher's Publish. Buffered, so a
// component that subscribes after an answer arrived is handed that answer rather than nothing.
protected override void Start() =>
    subscription = Query
        .Order
        .OrderBy(_ => _.Id)
        .Select(_ => new OrderRow(_.Id, _.Region, _.Amount))
        .Live()
        .Subscribe(
            answer => Publisher.Publish(new(answer)),
            exception =>
            {
                error = exception.Message;
                InvokeAsync(StateHasChanged);
            });
```
<sup><a href='/samples/Sample.WebClient/Pages/Live/LiveMessagePipe.razor.cs#L8-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-liveMessagePipe' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Turning it on

Live queries are off until the server sets how many it will hold open. `MaxSubscriptions` is zero by default, and at zero no route is mapped at all. A feature that is not mapped has no handler for anyone to reach.

<!-- snippet: liveQueryRegistration -->
<a id='snippet-liveQueryRegistration'></a>
```cs
// Live queries: the /live pages. Off until a server says how many it will hold open,
// which is also what maps the route — see /docs/live-queries.md.
_.MaxSubscriptions = 100;

// The interceptor above reports this server's own saves, at once and by entity. This
// watches the database's change marker for everything it cannot see: a bulk update,
// another node, a script run by hand.
_.UseDeltaChanges<SampleContext>();
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L99-L108' title='Snippet source file'>snippet source</a> | <a href='#snippet-liveQueryRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The route is `POST {pattern}/subscribe`. `MapScry` maps it alongside the other routes, so the authorization convention that protects a query also protects the stream of its answers.

<!-- snippet: scryOptionsSubscriptions -->
<a id='snippet-scryOptionsSubscriptions'></a>
```cs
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

/// <summary>How often an idle live query is sent a heartbeat. Default fifteen seconds.</summary>
public TimeSpan SubscriptionHeartbeat { get; set; } = TimeSpan.FromSeconds(15);

/// <summary>
/// How long one live query's connection may last before the server ends it and the client asks
/// again. Default thirty minutes; null ends it only when the authentication ticket expires.
/// </summary>
/// <remarks>
/// Authorization is decided once per request, and a live query is one request. Ending it is what
/// makes a caller prove who they are again — so this, or the ticket's expiry where that is sooner,
/// bounds how long a revoked caller keeps receiving answers.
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
```
<sup><a href='/src/Scry.Server/ScryOptions.cs#L153-L247' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsSubscriptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## What tells a live query to run again

The server runs a live query once before the response starts, and again each time something reports a change to data the query read. It sends an answer only when the answer differs from the last one sent:

```mermaid
sequenceDiagram
    participant Client
    participant Server
    participant Db as Database

    Client->>Server: POST {pattern}/subscribe with a QueryRequest
    Server->>Db: runs the query through its row policies
    Db-->>Server: rows
    Note over Server: the first run comes before the response starts,<br/>so a refusal is an ordinary status code
    Server-->>Client: 200, then a result event with the first answer
    Note over Server,Db: a save, a Notify call, the change probe or the poll<br/>reports a change to an entity the query read
    Note over Server: waits until SubscriptionThrottle has passed<br/>since the last run
    Server->>Db: runs the query again
    Db-->>Server: rows
    Note over Server: compares the answer's fingerprint<br/>with the one last sent
    alt the answer changed
        Server-->>Client: a result event with the new answer
    else the answer is the same
        Note over Server: sends nothing
    end
    Note over Client,Server: a ping event on a fixed clock while idle,<br/>and an end event at SubscriptionLifetime
```

Three mechanisms report a change, and a fourth catches what none of them can see.

**The change interceptor.** `ScryChangeInterceptor` reports what a `DbContext` saves, by entity, as soon as the saved data can be read: after the save if no transaction is open, and after the commit if one is. A save inside a transaction that rolls back reports nothing. A transaction passed to the context with `UseTransaction` is committed by its owner, and the context never learns of that commit. So a save inside such a transaction is reported at the save. It is reported early rather than never, at the cost of a run that may read the data as it was before. `AddScry` registers the interceptor, and the host adds it to the contexts that write:

<!-- snippet: changeInterceptor -->
<a id='snippet-changeInterceptor'></a>
```cs
var services = builder.Services;
services
    .AddDbContext<SampleContext>((services, options) => options
        .UseSqlServer(database.ConnectionString)
        .AddInterceptors(services.GetRequiredService<ScryChangeInterceptor>()));
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L40-L46' title='Snippet source file'>snippet source</a> | <a href='#snippet-changeInterceptor' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**The host.** No interceptor can see a write that never passes through `SaveChanges`, such as `ExecuteUpdate`, raw SQL or an import. The host reports these writes through `ScryChanges`:

<!-- snippet: changesNotify -->
<a id='snippet-changesNotify'></a>
```cs
// A bulk update never passes through SaveChanges, so no interceptor can see it. The host
// says what it wrote instead. Without that line the change marker would still catch it a
// moment later, and the poll after that — but this is at once, and names the entity.
app.MapPost(
    "/api/orders/reprice-bulk",
    async (SampleContext data, ScryChanges changes) =>
    {
        var orders = data.Orders;
        await orders.ExecuteUpdateAsync(_ => _.SetProperty(_ => _.Amount, _ => _.Amount + 1));
        changes.Notify<Order>();
        return Results.NoContent();
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L209-L222' title='Snippet source file'>snippet source</a> | <a href='#snippet-changesNotify' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Invalidating a [cached policy](policies.md) also reports a change. No row was written, but the set of rows a caller may see is part of a live query's result.

**A change probe.** While any live query is open, `ChangeProbe` is called on a timer. When the value it returns changes, every live query runs again. `Scry.Server.Delta` supplies a probe that reads the database's own change marker, which changes for every writer: another node, another system, a script run by hand.

<!-- snippet: useDeltaChanges -->
<a id='snippet-useDeltaChanges'></a>
```cs
/// <summary>
/// Runs every live query again when anything is written to <typeparamref name="TContext"/>'s
/// database, by watching the same change marker <see cref="UseDeltaFreshness{TContext}"/> reads.
/// </summary>
/// <remarks>
/// <para>
/// The marker moves for every writer there is — another node, another system, a bulk update, raw
/// SQL — none of which has to know Scry exists. That makes the database the backplane: a
/// deployment of several nodes needs nothing else for a write on one to reach the live queries
/// held by the others.
/// </para>
/// <para>
/// What it cannot say is what changed, so every live query is run again rather than the ones that
/// read what was written. A run that finds its answer unchanged sends nothing, so the cost is
/// queries and not traffic — and it is paid only while a live query is open, since nothing probes
/// otherwise. Use it beside <see cref="ScryChangeInterceptor"/>, which does know what changed and
/// reports it at once: the interceptor makes this node's own writes fast and precise, and this
/// catches everything the interceptor cannot see.
/// </para>
/// <para>
/// The marker is asked every <see cref="ScryOptions.ChangeProbeInterval"/>, so that is how far
/// behind a write this alone can be — and, on a SQL Server database with delayed durability, the
/// tens of milliseconds the marker itself trails a commit by.
/// </para>
/// </remarks>
public ScryOptions UseDeltaChanges<TContext>()
    where TContext : DbContext
{
    options.ChangeProbe = async (services, cancel) =>
    {
        var data = services.GetRequiredService<TContext>();
        var timeStamp = await data.GetLastTimeStamp(cancel);

        // A marker that says nothing is not one to compare against: the probe is skipped this
        // once rather than read as the database having moved.
        if (timeStamp.Length == 0)
        {
            return null;
        }

        return timeStamp;
    };

    return options;
}
```
<sup><a href='/src/Scry.Server.Delta/ScryDeltaExtensions.cs#L60-L106' title='Snippet source file'>snippet source</a> | <a href='#snippet-useDeltaChanges' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**The poll.** `SubscriptionPollInterval` runs every live query on a timer, thirty seconds by default, whether or not anything reported a change. The poll catches everything that nothing else reports: a policy that decides by a claim or the clock, a view over a table the query never names, a transaction committed outside EF. Reports make a live query fast, and the poll makes it correct. A run that finds the answer unchanged sends nothing, so an idle poll costs one query and no bandwidth.

A reported change does not run every live query. Each live query listens for the entities its last run read. Those entities are taken from the query as it ran, so a table that only a row policy names counts as much as one the client named. A view, a POCO source, or anything else whose rows cannot be traced to a table listens for every change.

`SubscriptionThrottle` is the minimum time between two runs of one live query. Changes that arrive within that time are not queued. When it is up, the query runs once, and that run covers all of them. `MaxConcurrentSubscriptionRuns` limits how many live queries run against the database at once. When one write makes thousands of live queries due at the same moment, this limit turns them into a queue.


## Writes made through commands

A [command](commands.md)'s handler saves through the host's own context, so the interceptor reports its save like any other. The live query runs again because the rows it reads changed, not because anything told it about the command. A targeted command also reports its target as changed when it completes. That covers a handler that writes in bulk and a worker that reports nothing. If both report, the live query runs once. The sample's Reprice button sends a command, over whichever transport the page's switch selects.

The command's outcome and the live query's next answer can arrive in either order. A screen should take its status from the outcome and its rows from the live query.


## More than one server

A single server sees its own writes and needs nothing else. With several servers, a write on one has to reach the live queries held open by the others.

A backplane carries a change from the server that saw it to the other servers. If the database can report when it was last written, the database can be the backplane. `UseDeltaChanges` does this on SQL Server or PostgreSQL, with no extra infrastructure to operate. On other databases, or when it is worth knowing which entities changed, a backplane package carries changes between nodes:

| Package | Carries changes over |
| --- | --- |
| [Scry.Server.Redis](https://nuget.org/packages/Scry.Server.Redis/) | Redis pub/sub |
| [Scry.Server.MessagePipe](https://nuget.org/packages/Scry.Server.MessagePipe/) | whichever distributed transport the host registered with MessagePipe: Redis, NATS, an interprocess pipe |
| [Scry.Server.NServiceBus](https://nuget.org/packages/Scry.Server.NServiceBus/) | a `ScryChanged` event on the host's NServiceBus endpoint |

<!-- snippet: sampleRedisBackplane -->
<a id='snippet-sampleRedisBackplane'></a>
```cs
// The connection is the host's own, registered the way it would be for anything else that uses Redis.
services
    .AddSingleton<IConnectionMultiplexer>(
        _ => ConnectionMultiplexer.Connect(builder.Configuration["Redis"] ?? "localhost:6379"));

services
    .AddScry<SampleContext>(
    _ =>
    {
        BackplaneHost.Configure(_);

        // What this node saves is published, and what the others publish re-asks the live queries
        // held here. Nothing else changes: the interceptor still reports, the queries still run
        // through their policies, and a node with no live queries of its own still says what it wrote.
        _.UseRedisBackplane();
    });
```
<sup><a href='/samples/Sample.RedisServer/Program.cs#L9-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleRedisBackplane' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: sampleMessagePipeBackplane -->
<a id='snippet-sampleMessagePipeBackplane'></a>
```cs
// MessagePipe and a distributed transport for it, registered as a host that uses MessagePipe for
// anything else already has them. Scry asks for neither by name: it resolves MessagePipe's
// distributed publisher and subscriber, and whichever transport backs them is the one used.
services
    .AddMessagePipe(_ => _.EnableAutoRegistration = false)
    .AddRedis(ConnectionMultiplexer.Connect(builder.Configuration["Redis"] ?? "localhost:6379"));

services.AddScry<SampleContext>(
    _ =>
    {
        BackplaneHost.Configure(_);
        _.UseMessagePipeBackplane();
    });
```
<sup><a href='/samples/Sample.MessagePipeServer/Program.cs#L9-L23' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleMessagePipeBackplane' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A backplane message names entities, never rows. Anyone who can write to a backplane can make live queries run again, at a cost the throttle limits, and can do nothing else: every answer still comes from running the query through its policies. Delivery can be at-most-once. If a node misses a message, the worst outcome is that a live query waits for its next poll.

Any other transport needs an implementation of two methods:

<!-- snippet: changeBackplaneInterface -->
<a id='snippet-changeBackplaneInterface'></a>
```cs
public interface IScryChangeBackplane
{
    /// <summary>Tells every other node what this one wrote.</summary>
    ValueTask PublishAsync(ScryChange change, Cancel cancel);

    /// <summary>
    /// Starts handing <paramref name="handler"/> what other nodes publish, until the result is
    /// disposed.
    /// </summary>
    ValueTask<IAsyncDisposable> SubscribeAsync(Func<ScryChange, Cancel, ValueTask> handler, Cancel cancel);
}
```
<sup><a href='/src/Scry.Server/IScryChangeBackplane.cs#L22-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-changeBackplaneInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Register the implementation with `options.UseBackplane<TBackplane>()`. `ScryChange.Serialize()` and `ScryChange.TryParse` give every backplane the same text format, so an implementation only has to choose a transport.


### Writes made by another process

The NServiceBus package also covers writes made by a worker: a separate process whose message handlers save to the database. The worker serves no queries, and no interceptor on the server can see its writes. The worker registers only change reporting, without the rest of Scry, and adds one line to its endpoint:

<!-- snippet: sampleNServiceBusWorker -->
<a id='snippet-sampleNServiceBusWorker'></a>
```cs
// Change reporting on its own, and NServiceBus as what carries it to the servers.
services.AddScryNServiceBusBackplane();

// The interceptor is what knows which entities a save touched. It reports to the registration
// above, which is why it is resolved rather than constructed.
services.AddDbContext<SampleContext>(
    (services, options) => options
        .UseSqlServer(database)
        .AddInterceptors(services.GetRequiredService<ScryChangeInterceptor>()));

// What each message's handlers saved is published once they are done, through that message's
// own context — so it leaves only if the handler's work was kept. A message a Scry server sent
// as a command is replied to the same way, which is what finishes the command there.
var endpoint = NServiceBusEndpoint.Create("Sample.Worker", args);
endpoint.UseScryChanges();
endpoint.UseScryCommands();
services.AddNServiceBusEndpoint(endpoint);
```
<sup><a href='/samples/Sample.NServiceBusWorker/NServiceBusWorkerHost.cs#L13-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleNServiceBusWorker' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The handler is an ordinary one, and nothing in it mentions Scry. It saves, and the interceptor reports the save.

<!-- snippet: sampleNServiceBusHandler -->
<a id='snippet-sampleNServiceBusHandler'></a>
```cs
public sealed class RepriceOrderHandler(SampleContext data) :
    IHandleMessages<RepriceOrder>
{
    public async Task Handle(RepriceOrder message, IMessageHandlerContext context)
    {
        var order = await data
            .Orders
            .FindAsync([message.Id], context.CancellationToken);
        if (order is null)
        {
            return;
        }

        order.Amount += 1;
        await data.SaveChangesAsync(context.CancellationToken);
    }
}
```
<sup><a href='/samples/Sample.NServiceBusWorker/RepriceOrderHandler.cs#L2-L20' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleNServiceBusHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

For each incoming message, what its handlers saved is published once, after they finish, through that message's own context. So the event is sent with the rest of the handler's outgoing messages, and only if the handler's work was kept. With the outbox, the event is sent after the transaction commits. This also holds for a save inside the outbox's own transaction, passed to the context with `UseTransaction`. The interceptor reports that save when it happens, the report is held with the message's other outgoing operations, and the outbox dispatches them all together once the transaction has committed. A handler that throws publishes nothing, and a handler that is retried publishes once.

The server receives the event through its own endpoint:

<!-- snippet: sampleNServiceBusBackplane -->
<a id='snippet-sampleNServiceBusBackplane'></a>
```cs
services.AddScry<SampleContext>(
    _ =>
    {
        BackplaneHost.Configure(_);

        // Hears the ScryChanged events other endpoints publish, and publishes this node's own
        // saves as one. The endpoint below is what it hears them through.
        _.UseNServiceBusBackplane();

        // RepriceOrder goes to the worker rather than to the in-process handler BackplaneHost
        // registered: a dispatcher's claim comes first. The endpoint's routing says where it goes,
        // and the worker's reply to this endpoint is what finishes it.
        _.UseNServiceBusCommands(_ => _.For<RepriceOrder>());
    });

// An endpoint of its own for each node. NServiceBus hands an event to one instance of each
// endpoint, so nodes sharing a name would share the changes out between them rather than
// each hearing all of them — and a worker's reply comes back to the node that sent the
// command. A full endpoint rather than a send-only one, which could send commands and would
// hear nothing back.
var endpoint = NServiceBusEndpoint.Create($"Sample.Web.{Port(args)}", args);
services.AddNServiceBusEndpoint(endpoint);
```
<sup><a href='/samples/Sample.NServiceBusServer/NServiceBusServerHost.cs#L16-L41' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleNServiceBusBackplane' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The same endpoint carries [commands](commands.md). `UseNServiceBusCommands` claims `RepriceOrder` and sends it to the worker, and the worker's `UseScryCommands` replies with how it ended. [Commands over NServiceBus](commands-nservicebus.md) describes how to set up the server, the worker and the handler for commands.

In the sample, a client sends `RepriceOrder` to one server, the server sends it on to the worker, and the worker's reply and its change event come back like this:<!-- include: nservicebus-worker-flow. path: /docs/includes/nservicebus-worker-flow.include.md -->

```mermaid
sequenceDiagram
    participant Client
    participant A as Server A
    participant Bus as NServiceBus
    participant Worker
    participant B as Server B

    Client->>A: sends RepriceOrder
    A->>Bus: RepriceOrder, routed to the worker
    Bus->>Worker: RepriceOrder
    Note over Worker: the handler saves,<br/>and the interceptor reports the save
    Worker->>Bus: the reply and a ScryChanged event,<br/>sent together once the handler's work is kept
    Bus->>A: the reply
    A-->>Client: the command's outcome
    Bus->>A: ScryChanged
    Bus->>B: ScryChanged
    Note over A,B: each server runs its live queries over Order again
```

The reply goes only to the server that sent the command. The event goes to every server, and it can arrive before or after the reply.<!-- endInclude -->

NServiceBus delivers an event to one instance of each logical endpoint, because the instances compete for the endpoint's queue. So a worker's changes reach every server only if each server is its own endpoint, which is why the sample names its endpoint after its port. Scaled-out web nodes that share an endpoint name can rely on `UseDeltaChanges` to spread changes between themselves, and use this package for the worker's writes. A send-only endpoint receives nothing, so a server that needs to receive changes cannot use one.

In a process with no `AddScry` to configure, `AddScryRedisBackplane()` and `AddScryMessagePipeBackplane()` register the other two backplanes, alongside `AddScryChanges()`.


## Over SignalR instead of HTTP

Over HTTP, each live query is a request held open. HTTP/2 shares one connection between them. Over HTTP/1.1, a browser opens at most six connections per origin, a limit that a development server on plain `http://` will hit. `Scry.Server.SignalR` and `Scry.Client.SignalR` serve the same queries over a hub, where all of a page's live queries share one socket.

<!-- snippet: mapScryHub -->
<a id='snippet-mapScryHub'></a>
```cs
/// <summary>
/// Maps <see cref="ScryHub"/> at <paramref name="pattern"/>. Needs <c>AddScry</c> and
/// <c>AddSignalR</c>, and may be mapped beside <c>MapScry</c> or instead of it.
/// </summary>
/// <remarks>
/// <para>
/// Runs the same startup checks <c>MapScry</c> does, so a host that serves queries over a hub
/// alone is held to what one serving them over HTTP is. Authorization goes on what this returns,
/// or on a hub derived from <see cref="ScryHub"/> mapped with the generic overload.
/// </para>
/// <para>
/// Where commands are on, the hub carries writes, and a write over a hub is not guarded the way
/// one over HTTP is: there is no JSON content type for a cross-site form to be unable to declare,
/// and a WebSocket handshake is not subject to CORS. A hub that authenticates by cookie therefore
/// needs that cookie at <c>SameSite=Lax</c> or <c>Strict</c>, or the host to check the handshake's
/// <c>Origin</c>. One that authenticates by bearer token is not exposed, since a browser never
/// attaches one on another site's behalf.
/// </para>
/// </remarks>
public HubEndpointConventionBuilder MapScryHub(string pattern) =>
    endpoints.MapScryHub<ScryHub>(pattern);

/// <summary>The same, for a hub derived from <see cref="ScryHub"/>.</summary>
public HubEndpointConventionBuilder MapScryHub<THub>(string pattern)
    where THub : ScryHub
{
    endpoints.ServiceProvider
        .GetRequiredService<ScryProcessor>()
        .EnsureReady(endpoints.ServiceProvider);
    return endpoints.MapHub<THub>(pattern);
}
}
```
<sup><a href='/src/Scry.Server.SignalR/ScrySignalRExtensions.cs#L8-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapScryHub' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: signalRTransport -->
<a id='snippet-signalRTransport'></a>
```cs
connection = new HubConnectionBuilder()
    .WithUrl(navigation.ToAbsoluteUri("/api/query-hub"))
    .WithAutomaticReconnect()
    .Build();
await connection.StartAsync();
var client = ScrySignalRClient.Create(connection);
hub = new(client);
```
<sup><a href='/samples/Sample.WebClient/Pages/Live/LiveTransport.cs#L74-L82' title='Snippet source file'>snippet source</a> | <a href='#snippet-signalRTransport' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Everything written against a `ScryClient` works unchanged: the terminals, streaming, batching and live queries. A failure throws the same exception over the hub as over HTTP. Requests and answers cross the hub as strings, holding the same JSON the HTTP endpoints use, read and written by `ScryJson`. Otherwise the hub would bind its arguments with its own serializer, whose options know nothing of the rules that make the wire format fail closed. `MapScryHub` runs the same startup checks as `MapScry`, so a host that serves queries only over a hub is held to the same checks.

A SignalR client stops a server stream when the token passed to it is cancelled, not when its enumerator is disposed. The adapter cancels its own token whenever a stream is abandoned, so a consumer that leaves an `await foreach` early does not leave the server running the query.

Any other transport plugs in the same way as the hub. `ScryProcessor.Subscribe` returns an `IAsyncEnumerable<QueryResponse>` that a server-streaming call can return directly, and a `ScryClient` accepts a `subscribeTransport` delegate alongside its other transports:

<!-- snippet: inProcessLiveClient -->
<a id='snippet-inProcessLiveClient'></a>
```cs
static ScryClient ClientFor(ScryProcessor processor, TestContext context) =>
    new(
        (request, _) => Task.FromResult(processor.Execute(request, context)),
        subscribeTransport: (request, cancel) => processor.Subscribe(request, context, cancel));
```
<sup><a href='/src/Scry.Tests/LiveQueryRoundTripTests.cs#L90-L95' title='Snippet source file'>snippet source</a> | <a href='#snippet-inProcessLiveClient' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## When the connection ends

When a connection ends, the client reconnects, and the consumer sees only a pause. The client sends the identifier of the last answer it received. If the server's first answer matches it, the server says so instead of sending the rows again.

The client reconnects after a connection that was cut or failed to open, a server that failed or was at its limit, and a stream the server ended on purpose. A live query ends for good only on a failure that reconnecting would not fix: a rejection, a denial, or the server reporting the client as stale. `ScryClient.Reconnect` sets the policy. By default the client retries at once, then after a second, doubling up to thirty seconds, for as long as it takes. A live query that gave up would leave a page showing stale data without saying so.

The server ends every stream after `SubscriptionLifetime` (thirty minutes by default), or when the authentication ticket that opened it expires, if that is sooner. Authorization is decided once per request, and a live query is one request, so ending the stream forces the caller to authenticate again. If the ticket has already expired when the stream is requested, the server ends the stream before the query runs. The client receives no answer, so its reconnect delay grows. If the server sent an answer first, the client would reconnect at once each time, and the query would run on every attempt. That would go on until the authentication scheme stopped accepting the expired ticket, which can take as long as the clock skew the scheme allows.

All of this is meant to be invisible to the consumer, which also makes it hard to see when it misbehaves. Use the [debug sidecar](sidecar.md#live-queries) to investigate. It shows a live query as one row, however many connections it took to keep it open. Under that row it lists every connection and every event: the answers with their identifiers and sizes, the heartbeats, and how each connection ended.


## What it costs, and what bounds it

A live query holds a connection open and runs a query whenever other callers write, so every dimension of it has a limit:

| Option | Limits |
| --- | --- |
| `MaxSubscriptions` | how many the server holds open; one more is refused with a `503` |
| `MaxSubscriptionsPerCaller` | how many one caller holds, identified by `ScryOptions.Caller`; one more is refused with a `429` |
| `MaxSubscriptionBytes` | the largest answer one can hold, since an answer is written in full before it is compared |
| `MaxConcurrentSubscriptionRuns` | how many run against the database at once |
| `SubscriptionThrottle` | how often one runs |
| `SubscriptionLifetime` | how long one connection lasts |

The processor enforces these limits, not the endpoint, so they also apply over a hub or any other transport. SignalR itself does not limit how many streams one client starts.

ASP.NET rate limiting counts a live query as one request, however many runs follow. At most, the database receives about `MaxSubscriptions` divided by `SubscriptionThrottle` queries a second, driven by other callers' writes rather than by the caller's own.


## Security

Every answer comes from running the query again through its row policies. It is never a cached result, and never shared between two subscriptions. So a change the caller may not see produces no answer. The time at which an answer arrives reveals nothing that sending the query again would not: the answer is compared before it is sent, and heartbeats are sent on a fixed clock that a run cannot delay.

When the [disclosure audit](disclosure-audit.md) is on, each answer sent is recorded as a separate answer. A run whose answer has not changed sends nothing, so it records nothing.

Two kinds of change take longer to affect a live query than a one-off query, and both delays are bounded. A change to a policy input the query does not show (a claim, the clock, a list loaded in C#) takes effect within `SubscriptionPollInterval`. A revoked authentication takes effect within `SubscriptionLifetime`, or at the ticket's expiry. Scoped services, including a policy's own, live as long as the subscription.

See [Security model](security.md#live-queries).


## On the wire

The request is an ordinary [`QueryRequest`](wire-format.md). The response is `text/event-stream`:

| Event | `id` | `data` | Meaning |
| --- | --- | --- | --- |
| `result` | a fingerprint of the answer | a `QueryResponse`, byte for byte the same as the query endpoint returns | the first answer, then each one that differs |
| `unchanged` | | empty | the first answer matches the one named by `Last-Event-ID` |
| `ping` | | empty | keeps an idle connection open |
| `error` | | a `ScryError` | closes the stream after a failure |
| `end` | | `{"reconnect":true,"reason":"lifetime"}` | closes the stream for a reason of the server's own, such as the lifetime |

The server produces the first answer before it commits the response, so any refusal is still an ordinary status code with an ordinary body. A stream that stops with neither `error` nor `end` was cut. See [Wire format](wire-format.md#live-queries).


## What it does not do

- **Differences.** An answer is the whole result. A consumer that needs to know what changed compares two answers, as the Rx sample does.
- **Shared runs.** Two subscriptions to the same query run it twice. Row policies forbid sharing a run across callers, so runs are not shared even between callers who happen to be alike.
- **Attachments over a hub.** Attachments are always fetched over HTTP.
- **Exactly-once.** An answer can be missed across a reconnect only if a newer one replaces it: what arrives after the reconnect is the current state.
