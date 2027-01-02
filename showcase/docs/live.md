# Live queries

How a page stays current: a note written at one desk appearing on the claim open at another, the freeze reaching every window, and what carries a change from the node that wrote it to the node holding the query.

Nothing in Brindle pushes rows at a browser, and no page polls. A page that wants to be kept current asks the query it would have asked anyway and ends it in `Live` in place of `ToListAsync`. The server answers at once, keeps the query, runs it again when something it read is written, and sends the answer only where it is no longer the answer it sent before. Every run goes through the row policies and the masks afresh, as the caller who is holding it.

[Queries](queries.md) covers what each page asks once. [Commands](commands.md) covers the writes that make a held query run again.


## What is held open

Five queries, all in `Brindle.Client/Queries/Live.cs`. Each is a named query the app already had, or a small one made for the purpose.

The freeze is one row or none, and every window holds it for as long as it is open:

<!-- snippet: brindleLiveFreeze -->
<a id='snippet-brindleLiveFreeze'></a>
```cs
public static ScryLiveQuery<FreezeNotice?> FreezeNow(this ScryQuery query) =>
    query
        .Freeze
        .Select(_ => new FreezeNotice(_.Reason, _.StartedBy, _.StartedAt))
        .LiveFirstOrDefault();
```
<sup><a href='/showcase/Brindle.Client/Queries/Live.cs#L31-L37' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveFreeze' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`DeskFreeze` is a readable source for this. It has no row policy, like the reference data: that the books are closed is told to everyone, and the banner already said so.

A claim's page does not hold its whole file open. The page is one batch of up to eleven queries, and sending all of it again for one new note would be a large answer to a small change. What is held is a row of counts, a few bytes, which changes when anything on the file does:

<!-- snippet: brindleLiveClaim -->
<a id='snippet-brindleLiveClaim'></a>
```cs
public static ScryLiveQuery<ClaimPulse?> ClaimNow(this ScryQuery query, int id) =>
    query
        .Claim
        .Where(_ => _.Id == id)
        .Select(_ => new ClaimPulse(
            _.Status,
            _.Reserve,
            _.Adjuster!.Name,
            _.Notes.Count,
            _.Payments.Count,
            _.Payments.Count(payment => payment.Status == PaymentStatus.Proposed),
            _.Payments.Count(payment => payment.Status == PaymentStatus.Approved),
            _.Payments.Count(payment => payment.Status == PaymentStatus.Issued),
            _.Jobs.Count))
        .LiveFirstOrDefault();
```
<sup><a href='/showcase/Brindle.Client/Queries/Live.cs#L52-L68' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveClaim' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The counts are counted by the server over the rows this caller may read. A note marked as legal advice does not move the count of an adjuster who may not read it, so the adjuster is sent nothing: not the note, and not that there was one.

The workboard is read a page at a time by cursor, which a live query is not. What it holds open is the top of the board as filtered:

<!-- snippet: brindleLiveBoard -->
<a id='snippet-brindleLiveBoard'></a>
```cs
public static ScryLiveQuery<IReadOnlyList<WorkboardRow>> BoardNow(this ScryQuery query, BoardFilter filter) =>
    query
        .Board(filter)
        .Take(Watched)
        .Live();
```
<sup><a href='/showcase/Brindle.Client/Queries/Live.cs#L43-L49' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveBoard' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The dashboard holds two of its ten queries, the same named queries its batch asks: the workload by region, which is a database view, and the feed of the newest notes and payments, which is a set operation over two sources.


## What the server is told

Live queries are off in Scry until a server says how many it will hold, and the route is not mapped until then:

<!-- snippet: brindleLiveOptions -->
<a id='snippet-brindleLiveOptions'></a>
```cs
// Live queries are off until a server says how many it will hold open. A page holds two or
// three: the freeze, and what it is showing. The per-caller figure is far above Scry's
// twenty because Brindle's callers are eight personas that everyone trying it shares.
options.MaxSubscriptions = 2000;
options.MaxSubscriptionsPerCaller = 500;

// A node's own saves are reported by the change interceptor, by entity and at once. This
// watches the database's change marker for every write that node did not make: the other
// node's, the worker's, a script's. So the database is what carries a change between nodes,
// and nothing else has to be run for it.
options.UseDeltaChanges<ClaimsContext>();
```
<sup><a href='/showcase/Brindle.Server/BrindleScry.cs#L63-L75' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Three things make a held query run again, and Brindle uses the first two:

| Signal | From | Reaches |
| --- | --- | --- |
| The change interceptor | A save through `ClaimsContext` on this node | Queries on this node that read an entity the save wrote, at once |
| The change probe | The database's own change marker, read once a second while any query is held | Queries on every node, for a write made anywhere: the other node, the worker, a script |
| The poll floor | A timer, every thirty seconds | Whatever the first two missed |

The first two, for a command handled on node-a and for work the worker does:

```mermaid
flowchart LR
    subgraph one["node-a"]
        save["A command saves"]
        interceptor["The change interceptor"]
        probeA["The change probe"]
        heldA["Queries held on node-a"]
    end
    worker["The worker,<br/>or a script"]
    db[("Claims database<br/>and its change marker")]
    subgraph two["node-b"]
        probeB["The change probe"]
        heldB["Queries held on node-b"]
    end

    save --> interceptor
    interceptor -- "at once: those that read<br/>what the save wrote" --> heldA
    save --> db
    worker --> db
    db -. "read once a second" .-> probeA
    db -. "read once a second" .-> probeB
    probeA -- "all of them" --> heldA
    probeB -- "all of them" --> heldB
```

The interceptor was already there: `AddBrindle` puts Scry's `ScryChangeInterceptor` on the context. It collects the entity types a save touches and reports them when the transaction commits, so a rolled-back command wakes nothing.

The probe is the part that makes two nodes work, and it is one line. `UseDeltaChanges` reads the same marker `UseDeltaFreshness` reads to answer a `304`: the log sequence number of the database's last write, or the change tracking version for a host that may not read the log ([Database](database.md#from-localdb-to-sql-server)). A node that sees it move runs its held queries again. Nothing connects the nodes to each other, and no broker, cache or backplane is deployed for this. The marker says that something was written and not what, so a query woken by it runs whether or not it read what changed; one whose answer is the same sends nothing.

That is also why the queues are in [a database of their own](messaging.md#the-messages-database). A queue is written to whether or not there is work, and in the claims database every one of those writes would wake every held query on every node.

A held query is run again at most once a second however often it is woken, and an answer larger than a megabyte ends the query: both are Scry's defaults and Brindle leaves them.


## In the staff app

A page does not talk to a subscription. It hands a query and a callback to `LiveDesk`, and disposes what it is given when it goes:

<!-- snippet: brindleWatch -->
<a id='snippet-brindleWatch'></a>
```cs
public IDisposable Watch<T>(ScryLiveQuery<T> query, Func<T, Task> answered)
{
    // A failure that ends a subscription is one the server will not change its mind about: the
    // caller may not ask this, or signed out. The page goes on showing what it last read.
    var subscription = query.Subscribe(
        answered,
        _ =>
        {
            Failure = _;
            Told();
        });
    subscription.StateChanged += _ => Told();
    lock (held)
    {
        held.Add(subscription);
    }

    Told();
    return new Watching(this, subscription);
}
```
<sup><a href='/showcase/Brindle.Web/Live/LiveDesk.cs#L142-L163' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWatch' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A page reads itself first and holds its queries open once it has been answered. By then the person may have gone somewhere else, and a page that is gone has been disposed already: whatever it held open from there on would stay open until the app closed, and read the whole page again at every change for nobody to see. So each page looks at whether it is still there before it asks for one.

The layout holds the freeze. An answer that agrees with what the window already shows is every answer but a change, and a change is answered by asking again what this caller may do, which is where the banner and every button's reason come from. It asks until the answer agrees with what it was told, for up to three seconds: a node keeps what it last read of the freeze for a second, and the gateway may send the question to a node that has not noticed yet. The claim's page reads its buttons again the same way.

<!-- snippet: brindleLiveBanner -->
<a id='snippet-brindleLiveBanner'></a>
```razor
Task Frozen(FreezeNotice? notice)
{
    // Told what this window already shows, which is every answer but a change: nothing to ask.
    if (notice is null == Client.ReadOnly is null)
    {
        return Task.CompletedTask;
    }

    // Asked until the answer agrees: the node that gives it may not have noticed yet.
    return Settling.Until(
        async () =>
        {
            await Client.RefreshCapabilitiesAsync();
            return disposed || notice is null == Client.ReadOnly is null;
        });
}
```
<sup><a href='/showcase/Brindle.Web/Layout/MainLayout.razor#L75-L92' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveBanner' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A claim's page holds its pulse. The first answer is the file as it was read a moment before, and a pulse that agrees with what is on screen is the page's own write coming back to it. Anything else is somebody else, and the page reads its batch again:

<!-- snippet: brindleLiveClaimPage -->
<a id='snippet-brindleLiveClaimPage'></a>
```cs
// The page is read once, as a batch, and a live query is not asked to carry it all again each
// time a note is added. What is held open is a row of counts: small, and enough to say that
// the file is no longer what is on screen. The page then reads its batch again.
void Watch()
{
    watching?.Dispose();
    watching = null;
    pulse = null;
    heard = false;

    // Nothing to hold open for a claim that was not found, nor for a page left before it was
    // answered: nobody would be left to let go of it.
    if (disposed ||
        file is null)
    {
        return;
    }

    var claim = Id;
    watching = Live.Watch(
        Live.Query.ClaimNow(claim),
        now => InvokeAsync(
            async () =>
            {
                var first = !heard;
                var before = pulse;
                heard = true;
                pulse = now;

                // What this page wrote itself it reads itself, and is then told of. So the
                // telling waits for the reading, and is then nothing new.
                while (writing)
                {
                    await Task.Delay(25);
                }

                if (before == now ||
                    now == OnScreen ||
                    claim != Id)
                {
                    return;
                }

                // The first answer is nearly always the file as it was just read, and is then
                // what is on screen. Where it is not, something was written between the page
                // reading and this query being held, and nothing else will ever say so. A page
                // showing part of the file has nothing to compare with, and takes it as read.
                if (first &&
                    OnScreen is null)
                {
                    return;
                }

                await Read();
                StateHasChanged();
            }));
}
```
<sup><a href='/showcase/Brindle.Web/Pages/ClaimPage.razor.cs#L187-L245' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveClaimPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The workboard has a harder case, since a list somebody is part way down cannot be swapped for another under them. A board still on its first page is read again where it stands. One that has been scrolled further says it has changed and waits to be asked:

<!-- snippet: brindleLiveBoardPage -->
<a id='snippet-brindleLiveBoardPage'></a>
```cs
// The board is read by cursor, a page at a time, which a live query is not. So what is held
// open is its top, as filtered: when that is no longer the rows on screen, a board still on its
// first page is read again where it stands, and one scrolled further says so and waits to be asked.
void Watch(BoardFilter filter)
{
    watching?.Dispose();
    watching = Live.Watch(
        Live.Query.BoardNow(filter),
        top => InvokeAsync(
            async () =>
            {
                if (listing is not { } board ||
                    board.Filter != filter ||
                    board.Rows.Take(top.Count).SequenceEqual(top.Take(board.Rows.Count)))
                {
                    return;
                }

                if (board.Rows.Count > PageSize)
                {
                    moved = true;
                }
                else
                {
                    await Show(filter);
                }

                StateHasChanged();
            }));
}
```
<sup><a href='/showcase/Brindle.Web/Pages/Workboard.razor.cs#L270-L301' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveBoardPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The dashboard compares each answer with what it shows and asks its one batch again when they differ, since every figure on the page is the same claims counted another way:

<!-- snippet: brindleLiveDashboard -->
<a id='snippet-brindleLiveDashboard'></a>
```cs
// Told what the page already shows: nothing to do. Told anything else: every figure on the
// page is the same claims counted another way, so all ten are asked again, as the one batch.
Task Moved<T>(IReadOnlyList<T> now, IReadOnlyList<T>? shown) =>
    InvokeAsync(
        async () =>
        {
            if (shown is null ||
                shown.SequenceEqual(now))
            {
                return;
            }

            try
            {
                dashboard = await Client.ReadDashboard(Query, Clock.GetUtcNow());
                StateHasChanged();
            }
            catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
            {
                // What is on screen stays, and the next change asks again.
            }
        });
```
<sup><a href='/showcase/Brindle.Web/Pages/DashboardPage.razor.cs#L121-L144' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveDashboard' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<img src="/showcase/Brindle.IntegrationTests/Browser/LiveJourneyTests.ANoteWrittenAtOneDeskAppearsOnTheClaimOpenAtAnother.verified.png" border="1" alt="A claim open at an adjuster's desk, with a note at the top of its file written a moment before by a supervisor in another browser, and a chip in the top bar that reads Live, socket">

The chip in the top bar says whether what is on screen is being kept current: connecting, live, or reconnecting. The client asks again by itself for as long as it takes when a connection is lost, so a node restarted under an open page costs that page nothing but the wait.


## One socket, or a response each

A live query over HTTP is a response held open, as server-sent events. That needs nothing a proxy or a firewall does not already allow, and it is what a client gets by default. It has one cost in a browser: over HTTP/1.1 a browser opens six connections to an origin and no more, across every tab. A Brindle page holds two or three queries, and the pending-work panel a stream of its own, so two tabs would use all six and a third would never load.

So the staff app's default is the other transport Scry has: a SignalR hub, over which every held query shares one web socket. The server maps it beside the HTTP endpoint and holds it to the same sign-in:

<!-- snippet: brindleApiHost -->
<a id='snippet-brindleApiHost'></a>
```cs
public static void Configure(WebApplicationBuilder builder)
{
    builder.AddBrindle();

    // Sends the commands the worker handles, and hears how each ended.
    builder.AddBrindleMessaging(MessagingRole.Api);
    builder.AddBrindleHealth();
    builder.AddBrindleTelemetry("brindle-api");
    builder.Services.AddProblemDetails();

    // Answers are sent compressed to a client that says it can read them so.
    builder.AddBrindleCompression();

    // The same queries over one socket, for a page that holds several open at once.
    builder.Services.AddBrindleHub();

    // And once more for an agent, as tools.
    builder.Services.AddScryMcp();
}

public static void Map(WebApplication app)
{
    app.UseNodeName();
    app.UseResponseCompression();
    app.UseHandOver(ExplorerRoute);
    app.UseAuthentication();
    app.UseAuthorization();

    // Holds a command for as long as its sender asked, where this host does that: see the Lens.
    app.UseDelayedCommands(QueryRoute);

    app.MapBrindleHealth();
    app.MapBrindleSession();

    // Nobody reads anything without signing in. The row policies would answer an anonymous caller
    // with no rows anyway; this answers them 401, which a client can act on.
    app.MapScry(QueryRoute).RequireAuthorization();

    // And the same again over a hub, held to the same sign-in. A browser attaches the cookie to
    // the socket's handshake as it does to a request, and the cookie is SameSite=Strict, so a
    // page on another site cannot open one in a visitor's name.
    app.MapScryHub(HubRoute).RequireAuthorization();

    // An agent's door: the same sign-in, by the key it was issued, and the same policies, masks
    // and record as the person it asks for.
    app.MapScryMcp(McpRoute).RequireAuthorization();

    // Somewhere to write a query and see what it is sent as and what comes back. For staff, on
    // a developer's machine or where the host is told to serve it. What it asks goes through
    // the endpoint above as anybody's does.
    app.MapScryExplorer(
        _ =>
        {
            _.Route = ExplorerRoute;
            _.QueryEndpoint = QueryRoute;
            _.EnableGuard = ExplorerOffered;
            _.EnableSqlPreview = ExplorerOffered;
        });

    // What each release's clients have sent, as a file to check a changed model against. It
    // describes the whole contract, so it is for whoever runs the desk.
    app.MapScryClientUsage(UsageRoute).RequireAuthorization(_ => _.RequireAssertion(OpsAdmin));

    // What a query would run, for the Lens. A demonstration's endpoint, mapped only where
    // the host's configuration asks for it.
    app.MapBrindleLens();
}
```
<sup><a href='/showcase/Brindle.Api/ApiHost.cs#L24-L96' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleApiHost' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A call over a hub has no request of its own, so the policies cannot find their caller where they find it for HTTP. A hub filter tells each call's services who the connection belongs to, and from there on a policy cannot tell which way a query came:

<!-- snippet: brindleHubCaller -->
<a id='snippet-brindleHubCaller'></a>
```cs
sealed class CallerHubFilter :
    IHubFilter
{
    public ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocation,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        invocation.ServiceProvider.GetRequiredService<CurrentCaller>().Use(invocation.Context.User);
        return next(invocation);
    }
}
```
<sup><a href='/showcase/Brindle.Server/Callers/CallerHubFilter.cs#L8-L20' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleHubCaller' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The client builds the connection and hands it to Scry. What comes back is a `ScryClient` like any other, and the generated query types are constructed over it, so a live query is written exactly as it is for HTTP:

<!-- snippet: brindleHubClient -->
<a id='snippet-brindleHubClient'></a>
```cs
void Open()
{
    // Straight to a web socket, with no negotiation first. Negotiating is a request of its own,
    // and behind a gateway that shares requests out it may be answered by one node and the
    // socket opened on another, which knows nothing of it. The sign-in cookies ride along on
    // the socket's opening request, as on any request to the same origin. Whose tab this is
    // goes in the address, since a browser gives a socket no headers.
    connection = new HubConnectionBuilder()
        .WithUrl(
            navigation.ToAbsoluteUri(tab.Address(Routes.Hub)),
            _ =>
            {
                _.SkipNegotiation = true;
                _.Transports = HttpTransportType.WebSockets;
            })
        .WithAutomaticReconnect()
        .Build();
    var client = ScrySignalRClient.Create(connection);
    hub = new(client);

    // What is held over the socket passes no HTTP handler, which is where the sidecar listens, so
    // it is told of this client directly.
    sidecar.Observe(client);
    _ = Start(connection);
}

// The connection is this app's to start. Until it is up a live query fails and asks again, as
// it does whenever a connection is lost, so nothing waits on this.
static async Task Start(HubConnection connection)
{
    while (connection.State == HubConnectionState.Disconnected)
    {
        try
        {
            await connection.StartAsync();
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        catch (Exception)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}
```
<sup><a href='/showcase/Brindle.Web/Live/LiveDesk.cs#L89-L136' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleHubClient' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The socket is opened without negotiating first. Negotiation is a request of its own, and the gateway shares requests out between the nodes: one node would be asked for a connection and another handed the socket for it. A web socket opened directly needs no agreement between nodes, since the node that takes it keeps it.

Only held queries go over the socket. Everything a page asks once is still an HTTP request, which is what lets it be answered `304` and lets the Lens show it.

Pressing the chip swaps the transport, keeps the choice in the browser, and reloads the page. With held responses the same pages work the same way, one tab at a time.


## Tests

In one process, a live query is read as a stream, one answer at a time, so that a test can say which write produced which answer:

<!-- snippet: brindleLiveTest -->
<a id='snippet-brindleLiveTest'></a>
```cs
[Test]
public async Task AClaimHeldOpenIsToldOfANoteAddedByAnotherDesk()
{
    var app = await live.Value;
    var claim = Stories.Kitchen(app);

    // Priya has the claim open. The first answer is what a query asked once would have got.
    var reading = await app.As("priya");
    await using var answers = reading.Query.ClaimNow(claim).GetAsyncEnumerator();
    var first = await Next(answers);

    // Somebody else writes on the file.
    var writing = await app.As("marcus");
    await writing.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Customer rang about the kitchen units."});

    // Nothing asked again: the server ran her query for her, found the answer had changed,
    // and sent it.
    var second = await Next(answers);
    await Assert.That(second!.Notes).IsEqualTo(first!.Notes + 1);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/LiveTests.cs#L13-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That a held query tells its caller nothing they may not read is tested by holding the same query as two people:

<!-- snippet: brindleLivePolicyTest -->
<a id='snippet-brindleLivePolicyTest'></a>
```cs
[Test]
public async Task ALiveQuerySaysNothingOfWhatItsCallerMayNotRead()
{
    var app = await live.Value;
    var claim = Stories.Roof(app);

    // The same query, held open by an adjuster and by a fraud analyst, who may read legal advice.
    var adjuster = await app.As("priya");
    var analyst = await app.As("dana");
    await using var hers = adjuster.Query.ClaimNow(claim).GetAsyncEnumerator();
    await using var theirs = analyst.Query.ClaimNow(claim).GetAsyncEnumerator();
    var before = await Next(hers);
    var seen = await Next(theirs);

    var supervisor = await app.As("marcus");
    await supervisor.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Counsel advises settling.", Privileged = true});

    // The analyst is told there is one more note.
    var told = await Next(theirs);
    await Assert.That(told!.Notes).IsEqualTo(seen!.Notes + 1);

    // The adjuster's query ran again too, through her row policies, and came to the answer
    // she already had. So she was sent nothing: not the note, and not that there was one.
    var next = hers.MoveNextAsync().AsTask();
    await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(3)));
    await Assert.That(next.IsCompleted).IsFalse();

    // The next thing she is sent is the next thing she may read.
    await supervisor.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Roofer booked for Thursday."});
    await next.WaitAsync(patience);
    await Assert.That(hers.Current!.Notes).IsEqualTo(before!.Notes + 1);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/LiveTests.cs#L36-L69' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLivePolicyTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A page is rendered against the real API and then somebody else writes:

<!-- snippet: brindleLivePageTest -->
<a id='snippet-brindleLivePageTest'></a>
```cs
[Test]
public async Task AClaimOnScreenShowsANoteAddedAtAnotherDesk()
{
    var app = await live.Value;
    var claim = Stories.Car(app);
    await using var context = await PageHost.SignedIn("priya", app: app);
    var traffic = context.Services.GetRequiredService<Traffic>();

    var page = context.Render<ClaimPage>(_ => _.Add(_ => _.Id, claim));
    await page.WaitForStateAsync(() => page.FindAll("[data-testid='claim']").Count == 1, patience);

    // The page has been read, and one query is held open, which has been answered once.
    await Wait(() => traffic.Held.Count == 1);

    var supervisor = await app.As("marcus");
    await supervisor.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Garage confirms the parts are in."});

    // Nobody touched the page. It was told its file had changed, and read it again.
    await page.WaitForStateAsync(
        () => page.Find("[data-testid='notes']").TextContent.Contains("Garage confirms the parts are in."),
        patience);

    await Assert.That(traffic.Held).IsEquivalentTo(["Claim"]);
    await Assert.That(traffic.Requests.Select(_ => _.Path)).IsEquivalentTo(
        [
            ApiHost.QueryRoute,
            $"{ApiHost.QueryRoute}/batch",
            ApiHost.QueryRoute,
            $"{ApiHost.QueryRoute}/batch"
        ]);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/LivePageTests.cs#L12-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLivePageTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleLiveBoardTest -->
<a id='snippet-brindleLiveBoardTest'></a>
```cs
[Test]
public async Task ABoardOnItsFirstPageIsReadAgainWhenItsTopChanges()
{
    var app = await live.Value;
    await using var context = await PageHost.SignedIn("priya", app: app);
    var traffic = context.Services.GetRequiredService<Traffic>();

    var page = context.Render<Workboard>();
    await page.WaitForStateAsync(() => Rows(page).Count > 0, patience);
    await Wait(() => traffic.Held.Count == 1);
    var top = Rows(page)[0];

    // The customer rings a supervisor and withdraws the claim at the top of her board.
    await Withdraw(app, top);

    // Still on its first page, so it was swapped for the board as it now is, unasked.
    await page.WaitForStateAsync(() => !Rows(page).Contains(top), patience);
    await Assert.That(page.FindAll("[data-testid='board-moved']")).IsEmpty();
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/LivePageTests.cs#L46-L66' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveBoardTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A page left before it was answered holds nothing open. The answer is kept back until the page has gone, and what the next page holds is then all there is:

<!-- snippet: brindleLiveLeftEarly -->
<a id='snippet-brindleLiveLeftEarly'></a>
```cs
[Test]
public Task ABoardLeftBeforeItIsAnsweredHoldsNothingOpen() =>
    Leave<DashboardPage>(
        (context, _) => context.Render<Workboard>(),
        holds: ["RegionWorkload", "ClaimNote"]);

[Test]
public Task AClaimLeftBeforeItIsAnsweredHoldsNothingOpen() =>
    Leave<DashboardPage>(
        (context, app) => context.Render<ClaimPage>(_ => _.Add(_ => _.Id, Stories.Car(app))),
        holds: ["RegionWorkload", "ClaimNote"]);

[Test]
public Task ADashboardLeftBeforeItIsAnsweredHoldsNothingOpen() =>
    Leave<Workboard>(
        (context, _) => context.Render<DashboardPage>(),
        holds: ["Claim"]);

// Goes from one page to another before the first has been answered. Only the second is on screen
// from then on, so what it holds open is all that should be.
static async Task Leave<TNext>(Action<BunitContext, BrindleApp> open, string[] holds)
    where TNext : IComponent
{
    var app = await live.Value;
    await using var context = await PageHost.SignedIn("marcus", app: app);
    var traffic = context.Services.GetRequiredService<Traffic>();

    // The server has answered, and the answer is on its way until the page that asked has gone.
    var arrives = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    traffic.Answering = () => arrives.Task;
    open(context, app);
    await Wait(() => traffic.Statuses.Count > 0);
    await context.DisposeComponentsAsync();
    traffic.Answering = null;
    arrives.SetResult();

    // Asked and answered after the first page's answer came, so whatever that did it has done.
    context.Render<TNext>();
    await Wait(() => holds.All(traffic.Held.Contains));
    await Assert.That(traffic.Held).IsEquivalentTo(holds);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/LivePageTests.cs#L127-L169' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveLeftEarly' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Over real processes, a query is held on one node by going to it directly, and the write is made on the other:

<!-- snippet: brindleLiveAcrossNodes -->
<a id='snippet-brindleLiveAcrossNodes'></a>
```cs
[Test]
public async Task AWriteOnOneNodeReachesAQueryHeldOnTheOther()
{
    // Held on node B, by going to it directly: through the gateway there is no saying which
    // node a request lands on.
    var reading = await Topology.As("priya", Topology.Nodes[1].Url);
    var claim = await Claim(reading, "Burst pipe in loft flooded two bedrooms", 6_200);
    await using var answers = reading.Query.ClaimNow(claim).GetAsyncEnumerator();
    var first = await Next(answers);

    // Written on node A. Node B was not told: nothing connects the two but the database, whose
    // change marker each node with a query held open reads once a second.
    var writing = await Topology.As("marcus", Topology.Nodes[0].Url);
    await writing.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Plumber has isolated the supply."});

    var second = await Next(answers);
    await Assert.That(second!.Notes).IsEqualTo(first!.Notes + 1);
    await Assert.That(reading.Answers.Nodes.Distinct()).IsEquivalentTo(["node-b"]);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/LiveNodeTests.cs#L15-L35' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveAcrossNodes' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The worker has no query held and no caller, and what it saves reaches a held query all the same:

<!-- snippet: brindleLiveWorker -->
<a id='snippet-brindleLiveWorker'></a>
```cs
[Test]
public async Task WorkDoneByTheWorkerReachesAQueryHeldOnANode()
{
    var reading = await Topology.As("priya", Topology.Nodes[0].Url);
    var claim = await Claim(reading, "Kitchen fire from chip pan", 18_500);
    await using var answers = reading.Query.ClaimNow(claim).GetAsyncEnumerator();
    var first = await Next(answers);
    await Assert.That(first!.Issued).IsEqualTo(0);

    // Approved on one node by a supervisor, which the held query hears of as any write.
    var supervisor = await Topology.As("marcus", Topology.Nodes[1].Url);
    var payment = await supervisor.Query
        .Payment
        .Where(_ => _.ClaimId == claim && _.Status == PaymentStatus.Proposed)
        .Select(_ => new Found(_.Id))
        .FirstAsync();
    await supervisor.Query.Commands.ApprovePayment(new() {Id = payment!.Id});
    var approved = await Next(answers);
    await Assert.That(approved!.Approved).IsEqualTo(1);

    // Sent to the bank by finance. The node only queues that; the worker, a third process
    // with no query held and no caller, does it and saves.
    var finance = await Topology.As("felix", Topology.Nodes[1].Url);
    await finance.Query.Commands.IssuePayment(new() {Id = payment.Id});

    var issued = await Next(answers);
    await Assert.That(issued!.Issued).IsEqualTo(1);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/LiveNodeTests.cs#L37-L66' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveWorker' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A node is stopped and started under a held query:

<!-- snippet: brindleLiveRestart -->
<a id='snippet-brindleLiveRestart'></a>
```cs
[Test]
public async Task AQueryHeldOnANodeThatRestartsIsAskedAgainAndGoesOn()
{
    var node = Topology.Nodes[1];
    var reading = await Topology.As("priya", node.Url);
    var claim = await Claim(reading, "Roof tiles lifted in overnight gale", 4_800);
    var live = reading.Query.ClaimNow(claim);
    await using var answers = live.GetAsyncEnumerator();
    var first = await Next(answers);

    // The node goes, as in a deployment, and comes back. Nothing here asks again: the client
    // does, for as long as it takes, and is signed in to the new process by the same cookie.
    await node.Stop();
    await node.Start();

    // Asked again, the query came to the answer its caller already had, so nothing was sent.
    // A write, on the other node, is the next thing heard.
    var writing = await Topology.As("marcus", Topology.Nodes[0].Url);
    await writing.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Scaffolding booked for Thursday."});

    var second = await Next(answers);
    await Assert.That(second!.Notes).IsEqualTo(first!.Notes + 1);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/LiveNodeTests.cs#L119-L143' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveRestart' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The hub is reached through the gateway with the cookie a browser would hold:

<!-- snippet: brindleLiveHub -->
<a id='snippet-brindleLiveHub'></a>
```cs
[Test]
public async Task AQueryIsHeldOverTheHubBehindTheGateway()
{
    // Signed in over HTTP, as a browser is. The cookie is then the socket's too.
    var desk = await Topology.As("priya");
    await using var connection = new HubConnectionBuilder()
        .WithUrl(
            $"{Topology.Url}{Routes.Hub}",
            _ =>
            {
                _.Cookies = desk.Answers.Cookies;

                // No negotiation: the gateway shares requests out between the nodes, and a
                // socket opened on one node knows nothing of what was negotiated with another.
                _.SkipNegotiation = true;
                _.Transports = HttpTransportType.WebSockets;
            })
        .Build();
    await connection.StartAsync();
    var hub = new ScryQuery(ScrySignalRClient.Create(connection));

    var claim = await Claim(desk, "Roof tiles lifted in overnight gale", 4_800);
    await using var answers = hub.ClaimNow(claim).GetAsyncEnumerator();
    var first = await Next(answers);

    var supervisor = await Topology.As("marcus");
    await supervisor.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Roofer's quote received."});

    // The same query, the same policies, the same answer: only the way it travelled differs.
    var second = await Next(answers);
    await Assert.That(second!.Notes).IsEqualTo(first!.Notes + 1);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/LiveNodeTests.cs#L68-L101' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveHub' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

And in a browser, with two people signed in at once:

<!-- snippet: brindleLiveInTheBrowser -->
<a id='snippet-brindleLiveInTheBrowser'></a>
```cs
[Test]
public async Task ANoteWrittenAtOneDeskAppearsOnTheClaimOpenAtAnother()
{
    var adjuster = await SignedIn("priya");
    await OpenClaim(adjuster, "Roof tiles lifted in overnight gale");
    await Live(adjuster);
    var notes = adjuster.Locator("[data-testid='notes'] .note");
    var before = await notes.CountAsync();

    // A supervisor, in a browser of their own, writes on the same file.
    var supervisor = await SignedIn("marcus");
    await OpenClaim(supervisor, "Roof tiles lifted in overnight gale");
    await supervisor.Locator("[data-testid='note-text']").FillAsync("Roofer can start on Thursday.");
    await supervisor.Locator("[data-testid='form-note'] button[type='submit']").ClickAsync();

    // The adjuster's page was told its file had changed, read it again, and shows the note.
    await Assertions.Expect(notes).ToHaveCountAsync(before + 1, timeout: slow);
    await Assertions.Expect(adjuster.Locator("[data-testid='notes']")).ToContainTextAsync("Roofer can start on Thursday.");

    await Verify(await Capture(adjuster, whole: true), "png");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/LiveJourneyTests.cs#L16-L38' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveInTheBrowser' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleLiveFreezeInTheBrowser -->
<a id='snippet-brindleLiveFreezeInTheBrowser'></a>
```cs
[Test]
public async Task TheFreezeReachesAPageThatWasAlreadyOpen()
{
    var adjuster = await SignedIn("priya");
    await OpenClaim(adjuster, "Kitchen fire from chip pan");
    await Live(adjuster);
    var reserve = adjuster.Locator("[data-testid='do-reserve']");
    await Assertions.Expect(reserve).ToBeEnabledAsync();

    var finance = await SignedIn("felix");
    await finance.Locator("[data-testid='nav-desk']").ClickAsync();
    await finance.Locator("[data-testid='freeze-reason']").FillAsync("May's books are closing.");
    await finance.Locator("[data-testid='start-freeze']").ClickAsync();

    try
    {
        // Nothing was pressed on the adjuster's page. The banner is across it, and the button
        // that was on a moment ago is off, with the reason.
        await Assertions.Expect(adjuster.Locator("[data-testid='freeze-banner']")).ToContainTextAsync("May's books are closing.", timeout: slow);
        await Assertions.Expect(reserve).ToBeDisabledAsync();
    }
    finally
    {
        await finance.Locator("[data-testid='end-freeze']").ClickAsync();
    }

    await Assertions.Expect(adjuster.Locator("[data-testid='freeze-banner']")).ToHaveCountAsync(0, timeout: slow);
    await Assertions.Expect(reserve).ToBeEnabledAsync();
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/LiveJourneyTests.cs#L40-L70' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLiveFreezeInTheBrowser' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleSocketInTheBrowser -->
<a id='snippet-brindleSocketInTheBrowser'></a>
```cs
[Test]
public async Task EveryQueryAWindowHoldsOpenSharesOneWebSocket()
{
    var adjuster = await Open();
    var held = new ConcurrentQueue<string>();
    var sockets = new ConcurrentQueue<string>();
    adjuster.Request += (_, request) =>
    {
        if (request.Url.EndsWith("/subscribe", StringComparison.Ordinal))
        {
            held.Enqueue(request.Url);
        }
    };
    adjuster.WebSocket += (_, socket) => sockets.Enqueue(new Uri(socket.Url).AbsolutePath);

    // The freeze, then the board, then a claim: three queries held open, one after another.
    await adjuster.Locator("[data-persona='priya']").ClickAsync();
    await Loaded(adjuster);
    await Live(adjuster);
    await OpenClaim(adjuster, "Burst pipe in loft flooded two bedrooms");
    await Live(adjuster);

    await Assert.That(sockets).IsEquivalentTo([Routes.Hub]);
    await Assert.That(held).IsEmpty();
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/LiveJourneyTests.cs#L72-L98' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSocketInTheBrowser' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

In the one-process tests a page holds its queries as held responses, there being no socket to open to a server in the same process. Those tests count a page's requests through `Traffic`, which lists held queries apart (`Held`): when a held query is answered is not in step with what the page asks and is answered at once. A browser test counts requests with Playwright, which reports a web socket apart from requests too.


## What it does not do

A live query answers with its whole answer each time. Scry does not send differences, which is the reason a claim's page holds a pulse and not its file.

A caller's sign-in is checked when a connection is made. Over HTTP a held response is ended after half an hour and asked for again as a new request, so a sign-in that has been withdrawn is noticed within that. A socket is authenticated once, when it opens, and is closed when the ticket it opened with expires, which is eight hours here. Signing out in the staff app reloads the page, and that closes its socket. A deployment that has to cut a caller off sooner than a ticket lasts shortens the ticket.

A change made in the database by hand is heard by the probe like any other. A change to something that is not in the database, the catastrophe feed for one, is not heard at all, and nothing in Brindle holds a query over it.
