# Live queries

A live query returns its result now, and again whenever that result changes. The LINQ is the same as for `ToListAsync`. Calling `Live()` in place of `ToListAsync` makes the rows keep arriving.

<img src="../samples/Sample.Tests/UiScreenshotTests.SampleLive.verified.png" border="1" alt="The sample's live page: a table of orders and a live count, with buttons that write to the server and a switch between the SSE and SignalR transports">

The query itself is an ordinary one. Every time it runs, it is validated against the allow-list, run through the row policies and recorded by the auditors, exactly like a one-off query. The difference is when it runs: the server runs it again when the data it read changes, and sends the new answer only if it differs from the previous one.


## Turning it on

Three steps: the server says how many live queries it will hold, the contexts that write report their saves, and the client calls `Live()`.

**1. Turn it on at the server.** Live queries are off until the server sets how many it will hold open. `MaxSubscriptions` is zero by default, and at zero no route is mapped at all. A feature that is not mapped has no handler for anyone to reach.

<!-- snippet: liveQueryRegistration -->
<a id='snippet-liveQueryRegistration'></a>
```cs
// Live queries are off until a server says how many it will hold open, which also
// maps the route.
_.MaxSubscriptions = 100;

// The change interceptor reports this server's own saves. This watches the database's
// change marker for what it cannot see: a bulk update, another node, a script.
_.UseDeltaChanges<SampleContext>();
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L106-L114' title='Snippet source file'>snippet source</a> | <a href='#snippet-liveQueryRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The route is `POST {pattern}/subscribe`. `MapScry` maps it alongside the other routes, so the authorization convention that protects a query also protects the stream of its answers. The second line is optional: it is the [change probe](#what-tells-a-live-query-to-run-again), from `Scry.Server.Delta`. The other options are in [What it costs](#what-it-costs-and-what-bounds-it).

**2. Report the server's own saves.** `AddScry` registers `ScryChangeInterceptor`, and the host adds it to each context that writes. It reports what the context saves, by entity, so the live queries that read those entities run again:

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

**3. Call `Live()` on the client**, and consume what it returns. This page subscribes a callback to two live queries:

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

    // A count can be live too. This one is a second subscription of its own, and the server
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


## Consuming one

A live query is a description, not a connection. Nothing is sent to the server until the live query is consumed, and there are three ways to consume it: [as a stream](#as-a-stream), [with a callback](#with-a-callback) and [as an observable](#as-an-observable).

The C# client has six live terminals. Each returns a `ScryLiveQuery<TResult>`:

| Terminal | Each answer is |
| --- | --- |
| `Live()` | the query's rows, as an `IReadOnlyList<T>` |
| `LiveCount()`, `LiveCount(predicate)` | how many rows the query has, or how many match, as an `int` |
| `LiveLongCount()` | how many rows the query has, as a `long` |
| `LiveAny()`, `LiveAny(predicate)` | whether the query has any rows, or any that match |
| `LiveFirstOrDefault()`, `LiveFirstOrDefault(predicate)` | the first row, or the first that matches, or default where there is none. A different row becoming the first is a change. |
| `LiveSingleOrDefault()`, `LiveSingleOrDefault(predicate)` | the only row, or the only one that matches, or default: a detail view of one record, for as long as it is on screen |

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
                [
                    .. answer.Select(_ => new[]
                    {
                        _.Id.ToString(),
                        _.Region,
                        _.Amount.ToString("0.00")
                    })
                ]);
        }
    }
    catch (OperationCanceledException)
    {
        // Ctrl+C.
    }
}
```
<sup><a href='/samples/Sample.ConsoleClient/Program.cs#L86-L126' title='Snippet source file'>snippet source</a> | <a href='#snippet-consoleLive' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### With a callback

`Subscribe` passes each answer to a callback, one at a time and in order, and returns a `ScrySubscription`. Disposing the subscription ends the live query, and nothing is delivered after `Dispose` returns.

The example in [Turning it on](#turning-it-on) is one: it subscribes when the page starts, and disposes both subscriptions when the page stops.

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

`ScrySubscription.State` reports where a subscription is in its lifecycle: `Connecting`, `Live`, `Reconnecting`, `Closed` or `Faulted`. [When the connection ends](#when-the-connection-ends) shows what moves it from one to the next. `StateChanged` is raised when the state changes, so a "reconnecting…" banner can bind to it. `Completion` completes when the subscription ends, and never faults. A failure is available on `Error`, and has already been passed to the error callback.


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
    Note over Server,Db: a save or a Notify call reports a change to an entity the query read,<br/>or the change probe or the poll makes every query due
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

**The change interceptor.** `ScryChangeInterceptor`, added to the context in [step 2](#turning-it-on), reports what a `DbContext` saves, by entity, as soon as the saved data can be read: after the save if no transaction is open, and after the commit if one is. A save inside a transaction that rolls back reports nothing. A transaction passed to the context with `UseTransaction` is committed by its owner, and the context never learns of that commit, so a save inside such a transaction is reported at the save. The run that report causes may read the data as it was before the commit, and nothing reports the save again, so the live query can show the old data until the change probe or the poll runs it again.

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
        await orders.ExecuteUpdateAsync(_ => _.SetProperty(order => order.Amount, order => order.Amount + 1));
        changes.Notify<Order>();
        return Results.NoContent();
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L237-L250' title='Snippet source file'>snippet source</a> | <a href='#snippet-changesNotify' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Invalidating a [cached policy](policies.md) also reports a change. No row was written, but the set of rows a caller may see is part of a live query's result.

**A change probe.** While any live query is open, `ChangeProbe` is called on a timer. When the value it returns changes, every live query runs again. `UseDeltaChanges<TContext>()` from `Scry.Server.Delta`, in [step 1](#turning-it-on), supplies a probe that reads the database's own change marker, which changes for every writer: another node, another system, a script run by hand.

The marker cannot say what changed, so every live query runs again, not only those that read what was written. A run that finds its answer unchanged sends nothing, so the cost is queries rather than traffic, and it is paid only while a live query is open. The marker is asked every `ChangeProbeInterval` (one second by default), which is how far behind a write the probe alone can be, plus, on a SQL Server database with delayed durability, the tens of milliseconds the marker trails a commit by. The probe is meant to run beside the interceptor: the interceptor makes this node's own writes fast and precise, and the probe catches what the interceptor cannot see.

**The poll.** `SubscriptionPollInterval` runs a live query again once that long has passed since its last run, thirty seconds by default, whether or not anything reported a change. It catches what nothing else reports: a policy that decides by a claim or the clock, a view over a table the query never names, a transaction committed outside EF.

A reported change does not run every live query. Each live query listens for the entities its last run read. Those entities are taken from the query as it ran, so a table that only a row policy names counts as much as one the client named. A view, a POCO source, or anything else whose rows cannot be traced to a table listens for every change.

Changes that arrive within `SubscriptionThrottle` of a live query's last run are answered by one run when that time is up, and `MaxConcurrentSubscriptionRuns` turns the runs one write makes due at the same moment into a queue ([What it costs](#what-it-costs-and-what-bounds-it)).


## Writes made through commands

A [command](commands.md)'s handler saves through the host's own context, so the interceptor reports its save like any other, and a targeted command also reports its target as changed when it completes. The live query runs again because the rows it reads changed, not because anything told it about the command. How a screen combines the command's outcome with the live query's answers is in [Seeing what a command wrote](commands.md#seeing-what-a-command-wrote). The sample's Reprice button sends a command, over whichever transport the page's switch selects.


## More than one server

A single server sees its own writes and needs nothing else. With several servers, a write on one has to reach the live queries held open by the others.

A backplane carries a change from the server that saw it to the other servers. If the database can report when it was last written, the database can be the backplane: the [change probe](#what-tells-a-live-query-to-run-again) sees every write, whichever node or process made it. `UseDeltaChanges` does this on SQL Server or PostgreSQL, with no extra infrastructure to operate. On other databases, or when it is worth knowing which entities changed, a backplane package carries changes between nodes:

| Package | Carries changes over |
| --- | --- |
| [Scry.Server.Redis](https://nuget.org/packages/Scry.Server.Redis/) | Redis pub/sub |
| [Scry.Server.MessagePipe](https://nuget.org/packages/Scry.Server.MessagePipe/) | whichever distributed transport the host registered with MessagePipe: Redis, NATS, an interprocess pipe |
| [Scry.Server.NServiceBus](https://nuget.org/packages/Scry.Server.NServiceBus/) | a `ScryChanged` event on the host's NServiceBus endpoint ([Commands over NServiceBus](commands-nservicebus.md#changes-from-the-worker)) |

With a backplane, a change reported on one node makes the live queries on every node due. B's own writes travel to A by the same path. Each node's change probe and poll act on that node alone and are never carried over the backplane, since every node probes the database for itself. What a due live query does next is in the [earlier diagram](#what-tells-a-live-query-to-run-again):

```mermaid
flowchart TD
    subgraph NodeA["Node A"]
        Save["SaveChanges"] --> Interceptor["ScryChangeInterceptor<br/>collects in SavingChanges,<br/>reports after the save or the commit"]
        Other["Notify or NotifyAll,<br/>a cached policy's invalidation,<br/>a completed targeted command"]
        Interceptor --> ChangesA["ScryChanges"]
        Other --> ChangesA
        ChangesA -->|"first: those that read a named entity"| QueriesA["A's live queries are due"]
        ProbeA["change probe"] -->|"its value moved: all of them"| QueriesA
        PollA["SubscriptionPollInterval"] -->|"each on its own timer"| QueriesA
    end
    Plane["IScryChangeBackplane<br/>entity names and the sending node, never rows"]
    subgraph NodeB["Node B"]
        ChangesB["ScryChanges"] -->|"those that read a named entity"| QueriesB["B's live queries are due"]
        ProbeB["change probe"] -->|"its value moved: all of them"| QueriesB
        PollB["SubscriptionPollInterval"] -->|"each on its own timer"| QueriesB
    end
    ChangesA -->|"then published, never awaited"| Plane
    Plane -->|"heard while B holds a live query"| ChangesB
```

A node's own live queries are told before the backplane is, and the publish is not awaited, so a backplane that is down costs the writer nothing and its own node's live queries miss nothing. A node listens on the backplane only while it holds a live query, but it publishes what it writes whether or not it holds any. Every node hears its own messages back on most transports, and ignores them by the sending node's id (`ScryChange.Origin`).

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
        // The setup the backplane samples share: what the model needs, live queries and commands on,
        // and the poll off, so a change from the other node can only have come over the backplane.
        // A real deployment leaves the poll on, to cover a message the backplane drops.
        BackplaneHost.Configure(_);

        // What this node saves is published, and what the others publish re-asks the live queries
        // held here. Nothing else changes: the interceptor still reports, the queries still run
        // through their policies, and a node with no live queries of its own still says what it wrote.
        _.UseRedisBackplane();
    });
```
<sup><a href='/samples/Sample.RedisServer/Program.cs#L9-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleRedisBackplane' title='Start of snippet'>anchor</a></sup>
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
        // The setup the backplane samples share: what the model needs, live queries and commands on,
        // and the poll off, so a change from the other node can only have come over the backplane.
        // A real deployment leaves the poll on, to cover a message the backplane drops.
        BackplaneHost.Configure(_);
        _.UseMessagePipeBackplane();
    });
```
<sup><a href='/samples/Sample.MessagePipeServer/Program.cs#L9-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleMessagePipeBackplane' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`BackplaneHost.Configure` is setup the sample's backplane hosts share: the model's sources and policies, live queries and commands turned on, and the poll turned off (`SubscriptionPollInterval = null`), so that what reaches the other node can only have come over the backplane. A real deployment leaves the poll on, since it is what covers a message the backplane dropped.

The Redis and MessagePipe backplanes both publish on `scry:changes` by default (`ScryRedisOptions.Channel`, `ScryMessagePipeOptions.Topic`), so two applications that share a Redis server hear each other's changes unless one of them names another.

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

Register the implementation with `options.UseBackplane<TBackplane>()`, which resolves it from the container or else constructs it, or with `options.UseBackplane(factory)`, which builds it from the host's services. A third overload also takes an `Action<IServiceCollection>`, run by `AddScry`, for services the backplane needs registered beside it. `ScryChange.Serialize()` and `ScryChange.TryParse` give every backplane the same text format, so an implementation only has to choose a transport.

In a process with no `AddScry` to configure, `AddScryRedisBackplane()` and `AddScryMessagePipeBackplane()` register the other two backplanes. They do not register change reporting themselves, so such a process also calls `AddScryChanges()`.


### Writes made by another process

A worker is a separate process whose message handlers save to the database, and no interceptor on a server can see its writes. On a database the change probe can read, `UseDeltaChanges` catches them like any other write. The NServiceBus package can also carry them: the worker registers change reporting without the rest of Scry, and publishes what each message's handlers saved as a `ScryChanged` event that every server hears. [Changes from the worker](commands-nservicebus.md#changes-from-the-worker) shows the worker, the server and how the event travels with the outbox.


## Over SignalR instead of HTTP

Over HTTP, each live query is a request held open. HTTP/2 shares one connection between them. Over HTTP/1.1, a browser opens at most six connections per origin, a limit that a development server on plain `http://` will hit. `Scry.Server.SignalR` and `Scry.Client.SignalR` serve the same queries over a hub, where all of a page's live queries share one socket.

The server registers SignalR and maps the hub:

<!-- snippet: addSignalRSample -->
<a id='snippet-addSignalRSample'></a>
```cs
// For MapScryHub. Scry.Server.SignalR needs nothing registered beyond SignalR itself.
services.AddSignalR();
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L142-L145' title='Snippet source file'>snippet source</a> | <a href='#snippet-addSignalRSample' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: mapScryHubSample -->
<a id='snippet-mapScryHubSample'></a>
```cs
app.MapScryHub("/api/query-hub");
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L186-L188' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapScryHubSample' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`MapScryHub` needs `AddScry` and `AddSignalR`, and may be mapped beside `MapScry` or instead of it. Authorization goes on what it returns, or on a hub derived from `ScryHub` and mapped with `MapScryHub<THub>(pattern)`. The client creates its `ScryClient` over the hub connection:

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

A hub connection is authenticated once, when it opens, and every live query on it is a call over that connection. So the hub ends a live query at `SubscriptionLifetime` as the HTTP endpoint does, and the client asks again over the same connection, with a new scope; asking again does not authenticate the caller again. What does is the ticket's expiry: `MapScryHub` maps the hub to close a connection when the ticket that opened it expires, and the client connects afresh, authenticated as any new connection is. A ticket with no expiry is never asked for again over a hub. Heartbeats are the HTTP endpoint's own: a hub relies on SignalR's keep-alive instead.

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

### Writes over a hub

Where [commands](commands.md) are on, the hub carries writes as well as queries, and a write over a hub is not protected the way one over HTTP is. Over HTTP a command needs a JSON content type, which a cross-site form cannot declare. A hub call has no such content type, and a WebSocket handshake is not subject to CORS. So a hub that authenticates by cookie needs that cookie at `SameSite=Lax` or `Strict`, or the host to check the handshake's `Origin`. A hub that authenticates by bearer token is not exposed, since a browser never attaches one on another site's behalf.

A hub call has no HTTP request of its own, either. So a policy that needs the caller reads it from a scoped service that a hub filter fills, not from `IHttpContextAccessor`.


## When the connection ends

When a connection ends, the client reconnects, and the consumer sees only a pause. The client sends the identifier of the last answer it received. If the server's first answer matches it, the server says so instead of sending the rows again.

The client reconnects after a connection that was cut or failed to open, a server that failed or was at its limit (or a proxy in front of it answering `408`, `429` or a `5xx`), and a stream the server ended on purpose with an `end` event. A live query ends for good only on a failure that reconnecting would not fix: a rejection, a denial, or the server reporting the client as stale. `ScryClient.Reconnect` sets the policy, an `IScryRetryPolicy` whose `NextDelay` returns the wait before the next attempt, or `null` to give up. `NextDelay` is handed a `ScryRetryContext`: `PreviousRetryCount`, how many attempts in a row ended without an answer (zero after a connection that delivered one), `ElapsedTime` since the last answer, and `RetryReason`, what ended the last attempt (null where the server ended it). By default the client retries at once, then after a second, doubling up to thirty seconds, for as long as it takes. Every delay but the first is scattered by a fifth either way, so the live queries a restarting server drops together do not all come back in the same instant. A live query that gave up would leave a page showing stale data without saying so.

A subscription's `State` moves through these endings as drawn below. A live query read as a stream or an observable takes the same steps, but only `ScrySubscription` reports them as a state:

```mermaid
stateDiagram-v2
    state Ending <<choice>>
    [*] --> Connecting : Subscribe
    Connecting --> Live : the first answer arrives
    Reconnecting --> Live : an answer, or unchanged, arrives
    Connecting --> Ending : the attempt ends
    Live --> Ending : the connection ends
    Reconnecting --> Ending : the attempt ends
    Ending --> Reconnecting : worth retrying, and NextDelay returns a wait
    Ending --> Faulted : not worth retrying, or NextDelay returns null
    Ending --> Closed : an end event that says not to reconnect
    Live --> Faulted : the callback throws
    Closed --> [*]
    Faulted --> [*]
    note right of Closed : also reached from any state when the subscription is disposed or its token cancelled
```

Every `end` event the server sends (`lifetime`, `expired`, `shutdown`) says to reconnect, so a live query against a Scry server closes only when the app ends it. `Error` holds what faulted it: the failure that was not worth retrying, the one the policy gave up on, or the exception the callback threw.

Over HTTP, the server ends every stream after `SubscriptionLifetime` (thirty minutes by default), or when the authentication ticket that opened it expires if that is sooner. Authorization is decided once per request, and a live query is one request, so ending the stream makes the caller authenticate again. Two things follow from that:

- A stream requested with a ticket that has already expired ends with `expired` before the query runs. No answer was delivered, so the client's reconnect delay keeps growing instead of starting again at zero.
- Each reconnect is a new request, carrying whatever credentials the client's `HttpClient` adds at that moment. So a bearer token belongs in a `DelegatingHandler` that reads the current token for each request ([Through IHttpClientFactory](clients.md#through-ihttpclientfactory)). A token fixed in the default headers is refused once it expires, and that `401` is a failure reconnecting cannot fix, so the live query faults.

All of this is meant to be invisible to the consumer, which also makes it hard to see when it misbehaves. Use the [debug sidecar](sidecar.md#live-queries) to investigate. It shows a live query as one row, however many connections it took to keep it open. Under that row it lists every connection and every event: the answers with their identifiers and sizes, the heartbeats, and how each connection ended.

What the client itself knows about its live queries, the sidecar reads from `ScryClient.LiveActivity` ([`Observe`](sidecar.md#live-queries-the-sidecar-cannot-see)), an event an app can also handle, to log its live queries for example. It is raised as each of the client's live queries connects, answers, reconnects and ends, over every transport and however the live query is consumed. It is raised off the thread that started the live query, and a handler that throws is ignored, so watching a live query cannot end it. Each `ScryLiveActivity` carries:

| Member | Holds |
| --- | --- |
| `Session` | The live query's identifier, the same on every report from every connection it makes |
| `Request` | The `QueryRequest` being held open |
| `State` | The `ScrySubscriptionState` it has reached |
| `Answer` | The answer, on the report that delivers one; null otherwise |
| `Failure` | What ended the connection, on a `Reconnecting` or `Faulted` report; null where the server ended the stream |
| `Attempt` | Which connection this is, counting from one |


## What it costs, and what bounds it

A live query holds a connection open and runs a query whenever other callers write, so every dimension of it has a limit. These are its options, with their defaults:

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
```
<sup><a href='/src/Scry.Server/ScryOptions.cs#L151-L250' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsSubscriptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The processor enforces these limits, not the endpoint, so they also apply over a hub or any other transport. SignalR itself does not limit how many streams one client starts. `SubscriptionHeartbeat` is the exception: the HTTP endpoint sends heartbeats on its own connections, and a hub relies on SignalR's keep-alive. `SubscriptionLifetime` is applied by the HTTP endpoint and the hub alike ([Over SignalR instead of HTTP](#over-signalr-instead-of-http)).

ASP.NET rate limiting counts a live query as one request, however many runs follow. At most, the database receives about `MaxSubscriptions` divided by `SubscriptionThrottle` queries a second, driven by other callers' writes rather than by the caller's own.


## Security

Every answer comes from running the query again through its row policies. It is never a cached result, and never shared between two subscriptions. So a change the caller may not see produces no answer. The time at which an answer arrives reveals nothing that sending the query again would not: the answer is compared before it is sent, and heartbeats are sent on a fixed clock that a run cannot delay.

When the [disclosure audit](disclosure-audit.md) is on, each answer sent is recorded as a separate answer. A run whose answer has not changed sends nothing, so it records nothing.

Two kinds of change take longer to affect a live query than a one-off query, and both delays are bounded. A change to a policy input the query does not show (a claim, the clock, a list loaded in C#) takes effect within `SubscriptionPollInterval`. A revoked authentication takes effect at the ticket's expiry, and over HTTP within `SubscriptionLifetime` too, since each reconnect is a new request. Over a hub, asking again at `SubscriptionLifetime` goes over the same connection, which is not authenticated again. Scoped services, including a policy's own, live as long as the subscription.

See [Security model](security.md#live-queries).


## On the wire

The request is an ordinary [`QueryRequest`](wire-format.md). The response is `text/event-stream`:

| Event | `id` | `data` | Meaning |
| --- | --- | --- | --- |
| `result` | a fingerprint of the answer | a `QueryResponse`, byte for byte the same as the query endpoint returns | the first answer, then each one that differs |
| `unchanged` | | empty | the first answer matches the one named by `Last-Event-ID` |
| `ping` | | empty | keeps an idle connection open |
| `error` | | a `ScryError` | closes the stream after a failure |
| `end` | | `{"reconnect":true,"reason":"lifetime"}` | closes the stream for a reason of the server's own: `lifetime` (`SubscriptionLifetime` has passed), `expired` (the authentication ticket has expired) or `shutdown` (the server is stopping) |

The server produces the first answer before it commits the response, so any refusal is still an ordinary status code with an ordinary body. A stream that stops with neither `error` nor `end` was cut. See [Wire format](wire-format.md#live-queries).


## What it does not do

- **Differences.** An answer is the whole result. A consumer that needs to know what changed compares two answers, as the Rx sample does.
- **Shared runs.** Two subscriptions to the same query run it twice. Row policies forbid sharing a run across callers, so runs are not shared even between callers who happen to be alike.
- **Attachments over a hub.** A client from `ScrySignalRClient.Create` cannot open attachments: a handle it returns throws `NotSupportedException` when opened. Send a query whose attachments are needed through a client from `ScryClient.ForHttp`.
- **Exactly-once.** An answer can be missed across a reconnect only if a newer one replaces it: what arrives after the reconnect is the current state.
