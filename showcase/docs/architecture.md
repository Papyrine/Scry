# Architecture

Brindle is several processes over one database of claims. A browser talks to one address, the gateway, which serves the staff app and the customer portal and shares the API's requests between however many API nodes there are. A node keeps nothing of its own, which is what makes "however many" true.

```mermaid
flowchart LR
    browser["Browser<br/>the staff app, Blazor WebAssembly<br/>the customer portal, TypeScript"]
    gateway["Brindle.Gateway<br/>static files, and /api shared in turn"]
    a["Brindle.Api<br/>node-a"]
    b["Brindle.Api<br/>node-b"]
    worker["Brindle.Worker<br/>the work that outlasts a request"]
    audit["Brindle.Audit<br/>the record, read back"]
    migrator["Brindle.Migrator<br/>runs first, then exits"]
    db[("SQL Server<br/>claims database")]
    messages[("SQL Server<br/>queues, the mailbox<br/>and client usage")]
    record[("SQL Server<br/>the record of what was sent")]

    browser --> gateway
    gateway -- "/api" --> a
    gateway -- "/api" --> b
    gateway -- "/audit" --> audit
    a --> db
    b --> db
    a -- "work" --> messages
    b -- "work" --> messages
    messages --> worker
    worker --> db
    a -- "each answer" --> record
    b -- "each answer" --> record
    audit --> record
    migrator --> db
    migrator --> messages
    migrator --> record
```

A command that takes longer than a request is put on a queue by the node that accepted it and done by the worker, and the queues are tables in a second database: [Messaging](messaging.md) says why they are not in the first.

A page kept current holds queries open on whichever node took them, and nothing connects the nodes to each other. A node hears of a write it did not make by reading the database's change marker, which is the whole of what a second node needs: [Live queries](live.md) has it, and the web socket the staff app holds them over.

Every answer a node sends is written to a third database before it leaves, and read back by the privacy officer through a host that does nothing else: [The record](audit.md) has what is kept and why it is kept apart. An agent reaches the nodes through the same gateway, with a key in place of a cookie: [Agents and the explorer](agents-and-explorer.md).

The same shape runs in all three scenarios. The [integration tests](scenario-integration-tests.md) start it as processes on free ports, and [the AppHost](scenario-run-locally.md) starts it on fixed ones.


## The projects, and what may reference what

```mermaid
flowchart TD
    model["Brindle.Model<br/>entities, annotations, DbContext"]
    database["Brindle.Database<br/>migrations, seed"]
    server["Brindle.Server<br/>callers, policies, Scry setup"]
    api["Brindle.Api"]
    migrator["Brindle.Migrator"]
    client["Brindle.Client<br/>generated types, named queries"]
    web["Brindle.Web<br/>staff app"]
    cli["Brindle.Cli<br/>operations tool"]
    portal["brindle-portal<br/>customer portal, TypeScript"]
    gateway["Brindle.Gateway"]

    database --> model
    server --> database
    api --> server
    migrator --> server
    client -. "reads the built DLL by path" .-> model
    web --> client
    cli --> client
    api -. "its build writes a description of the model" .-> portal
    gateway -- "serves its files" --> web
    gateway -- "serves its files" --> portal
```

The dotted line is the one that matters. `Brindle.Client` does not reference the model. Scry's source generator reads `Brindle.Model.dll` from disk and writes query types for the part of it the annotations allow, so nothing else in that assembly can reach a browser: not a member marked `[QueryIgnore]`, not the `DbContext`, not EF Core.

`Brindle.Client` holds the only copy of the generated types, and every query the application makes is written there as a named method. This is the workboard's:

<!-- snippet: brindleBoard -->
<a id='snippet-brindleBoard'></a>
```cs
public static IQueryable<WorkboardRow> Board(this ScryQuery query, BoardFilter filter) =>
    query
        .Matching(filter)
        .OrderBy(_ => _.DueAt)
        .ThenBy(_ => _.Id)
        .Select(_ => new WorkboardRow(
            _.Id,
            _.Number,
            _.Summary,
            _.LossType,
            _.Status,
            _.Policy!.Policyholder!.Name,
            _.Adjuster!.Name,
            _.Region!.Name,
            _.LodgedAt,
            _.DueAt,
            _.ClaimedAmount));
```
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L139-L157' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoard' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A page calls the method and adds nothing to the question. [Queries](queries.md) follows each page's from the screen to the server.

So the list of what Brindle asks a server is one that can be read in one folder, called by a test, and later replayed against a new version of the contract.


## What every host shares

`Brindle.Server` is referenced by every process that opens the database. It holds who the caller is, the row policies, and Scry's options, so that two hosts cannot come to differ on who may read what.

<!-- snippet: brindleScryOptions -->
<a id='snippet-brindleScryOptions'></a>
```cs
public static void Configure(ScryOptions options)
{
    // The catastrophe feed has no table, so its rows come from here.
    options.AddPocoSource(CatastropheFeed.Events);

    // Nor has the desk's promise for each stage, which is a rule in this code.
    options.AddPocoSource(Promise.Rows);

    // Who may read what. Every source that holds anything about a person or a claim has a policy,
    // and a policy answers a kind of caller it was not written for with no rows. Region and
    // CoverType have none: they are reference data, the same for everyone who has signed in.
    options.AddPolicy<Claim, ClaimPolicy>();
    options.AddPolicy<ClaimNote, ClaimNotePolicy>();
    options.AddPolicy<ClaimDocument, ClaimDocumentPolicy>();
    options.AddPolicy<Payment, PaymentPolicy>();
    options.AddPolicy<RepairJob, RepairJobPolicy>();
    options.AddPolicy<Party, PartyPolicy>();
    options.AddPolicy<Policyholder, PolicyholderPolicy>();
    options.AddPolicy<Policy, PolicyPolicy>();
    options.AddPolicy<StaffMember, StaffMemberPolicy>();
    options.AddPolicy<Supplier, SupplierPolicy>();
    options.AddPolicy<Delegation, DelegationPolicy>();
    options.AddPolicy<RegionWorkload, RegionWorkloadPolicy>();

    // Which values a caller may read on a row they may read. The model marks each of these
    // members [Masked]; a marked member with no policy here is refused at startup, so none is
    // shown or hidden by default.
    options.AddMaskPolicy<Claim, StaffOnly<Claim>>(_ => _.Reserve);
    options.AddMaskPolicy<Claim, FraudScoreMask>(_ => _.FraudScore);
    options.AddMaskPolicy<Claim, ClaimedAmountMask>(_ => _.ClaimedAmount);
    options.AddMaskPolicy<Policy, PolicySumsMask>(_ => _.SumInsured, _ => _.Excess);
    options.AddMaskPolicy<Policyholder, BankDetailsMask>(_ => _.BankAccount);
    options.AddMaskPolicy<Policyholder, BirthDateMask>(_ => _.DateOfBirth);
    options.AddMaskPolicy<Policyholder, NationalIdMask>(_ => _.NationalId);
    options.AddMaskPolicy<StaffMember, StaffOnly<StaffMember>>(_ => _.Login, _ => _.AuthorityLimit);

    // A document's file is fetched by its row's key and not by a query, so no row policy is
    // asked whether it may be handed over. This is, on every fetch; a source with a file and no
    // such check is refused at startup.
    options.AddAttachmentPolicy<ClaimDocument, DocumentFetchPolicy>();

    // Archived claims are hidden by the model's own query filter. A query may ask to read past it,
    // that filter and no other, and the policy decides who is answered. The same policy decides the
    // capability a screen reads to know whether to offer the archive.
    options.AllowIgnoringQueryFilters<ArchivePolicy>(ClaimsContext.ArchivedFilter);
    options.AddCapabilityPolicy<ReadArchive, ArchivePolicy>();

    // The most the app asks for at once is a hundred rows, of one part of a claim's file. Twice
    // that leaves room, and stops one request from asking for a table.
    options.MaxPageSize = 200;

    // A query asked again while nothing has been written is answered 304, with no rows: the
    // database's own change marker says whether anything has, in one cheap read.
    options.UseDeltaFreshness<ClaimsContext>();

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

    // An agent may ask what the person it works for may ask, over MCP, and may change nothing:
    // every change at Brindle is a decision somebody is answerable for.
    options.Mcp = ScryMcpAccess.Read;

    // What a cached answer belongs to: the caller. Most of what this server answers depends on who
    // asked, and an answer cached for one person must never be handed to the next to sign in.
    //
    // And whether the desk is frozen, as this node has it. Every row that says what its caller
    // may do says so from that, and a node goes on for up to a second with what it last read. An
    // answer made in that second is the old one under a marker that has already moved, and
    // without this the next to ask would be told it is still current.
    options.CacheScope = _ =>
    {
        var services = _.RequestServices;
        var frozen = services.GetRequiredService<FreezeState>().Reason(services.GetRequiredService<ClaimsContext>());
        return $"{_.User.Identity?.Name}\n{frozen}";
    };
}
```
<sup><a href='/showcase/Brindle.Server/BrindleScry.cs#L7-L97' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleScryOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A host's own startup is then only what is its own. This is the whole of the API's:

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

It is a class and not a `Program.cs` so that [the tests](scenario-tests.md) host the same startup on a test server, with nothing about it restated.


## The gateway

One origin for the app and its API means no CORS, and sign-in cookies that are `SameSite=Strict` and still sent with every request.

The gateway is YARP. Its routing is `/api/{**rest}` to one cluster whose destinations come from one setting, `Gateway:Api`: the nodes' addresses separated by semicolons. Where `Gateway:Audit` names an audit host, `/audit/{**rest}` goes to it.

<!-- snippet: brindleGatewayCluster -->
<a id='snippet-brindleGatewayCluster'></a>
```cs
List<ClusterConfig> clusters =
[
    new()
    {
        ClusterId = api,
        Destinations = destinations,

        // In turn, and not by load: the API is stateless, and taking turns is what shows it. A
        // request answered by the second node proves nothing was left behind on the first.
        LoadBalancingPolicy = LoadBalancingPolicies.RoundRobin,

        // A node that stops answering /health/ready is left out until it answers again, so a
        // node restarting costs the requests in flight on it and no others.
        HealthCheck = new()
        {
            Active = new()
            {
                Enabled = interval > TimeSpan.Zero,
                Interval = interval > TimeSpan.Zero ? interval : null,
                Timeout = TimeSpan.FromSeconds(3),
                Policy = "ConsecutiveFailures",
                Path = "/health/ready"
            }
        }
    }
];
```
<sup><a href='/showcase/Brindle.Gateway/Routing.cs#L77-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleGatewayCluster' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Under `/portal` it serves [the customer portal](portal.md), where it was given one. Every other address is answered with the staff app, so a deep link opens the app and the app then shows the page. Whatever the gateway serves itself carries a [content security policy](security.md#what-a-browser-is-told).


## What a node may keep

Nothing that another node would need. Each of these is a way a second node gets caught out, and each has a test in `Brindle.IntegrationTests/Topology`:

| Kept where | What | Test |
| --- | --- | --- |
| The caller's cookie | Who they are, and what a policy needs to decide what they read. Deciding costs no query. | `ASignInOnOneNodeIsReadByTheOther` |
| The database | The keys that cookie is protected with. See [Security](security.md#signing-keys). | `NodesAskedAtOnceForTheirFirstSignInShareOneKey` |
| The database | Every row. A node holds no copy of one, so there is nothing to go stale between two of them. | `EachNodeAnswersTheSameQuestionTheSame` |
| Every node's configuration | One key, the same on each. See [below](#the-key-the-nodes-share). | `APageBegunOnOneNodeIsCarriedOnByTheOther` |
| Nowhere | A session. There is none beyond the cookie. | `ANodeThatStopsIsLeftOutAndOneThatReturnsIsUsedAgain` |

Every response from a node carries a `Brindle-Node` header naming it. That is how the tests know which node answered, and it is visible in a browser's network tab.


### The key the nodes share

A long list is read a page at a time, and each page comes with [a cursor](/docs/paging.md) that says where the next one starts. Scry [seals the cursor](/docs/paging.md#why-the-cursor-is-sealed) so that a client cannot read or alter it, with a key that by default each process makes for itself. That default is right for one process and wrong for two: the gateway sends the request for page two to whichever node is next, and a node holding another key refuses the cursor. The same key signs the tag on an answer a browser may cache.

So every node is given the same 32 bytes, in `Brindle:CursorKey`, and a node outside Development that is given none does not start:

<!-- snippet: brindleSharedKey -->
<a id='snippet-brindleSharedKey'></a>
```cs
public static byte[]? Read(IConfiguration configuration, IHostEnvironment environment)
{
    if (configuration[Setting] is not {Length: > 0} text)
    {
        // One node on a developer's machine. Null leaves Scry to make a key for the process,
        // which is right for a process that is the whole deployment.
        if (environment.IsDevelopment())
        {
            return null;
        }

        throw new InvalidOperationException(
            $"{Setting} is not set. Every node needs the same {length} random bytes there, in base64: " +
            "a page's cursor is sealed with them, and a node holding other bytes refuses it.");
    }

    var key = new byte[length];
    if (!Convert.TryFromBase64String(text, key, out var written) ||
        written != length)
    {
        throw new InvalidOperationException($"{Setting} must be {length} bytes in base64. It is not.");
    }

    return key;
}
```
<sup><a href='/showcase/Brindle.Server/SharedKey.cs#L14-L40' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSharedKey' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A node that started with a key of its own would work until the first person scrolled, and then fail for about half of them. Refusing to start is the cheaper way to find out, and `StartupTests` holds it:

<!-- snippet: brindleKeyRequired -->
<a id='snippet-brindleKeyRequired'></a>
```cs
[Test]
public async Task OutsideDevelopmentANodeWillNotStartWithoutTheSharedKey()
{
    var builder = Builder("Production");

    var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Configure(builder));

    await Assert.That(refused!.Message).Contains("Brindle:CursorKey is not set");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/StartupTests.cs#L7-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleKeyRequired' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The integration tests make one key for each launch and hand it to both nodes, then read a board's first page from one node and its second from the other:

<!-- snippet: brindleCursorAcrossNodes -->
<a id='snippet-brindleCursorAcrossNodes'></a>
```cs
[Test]
public async Task APageBegunOnOneNodeIsCarriedOnByTheOther()
{
    // The gateway sends a caller's next request wherever it likes, so the node asked for a second
    // page is as likely as not a different one from the node that sealed the cursor to it. Both
    // were given the same key, which is all that lets the second open what the first sealed.
    var cookies = new CookieContainer();
    var onFirst = await Topology.As("marcus", Topology.Nodes[0].Url, cookies);
    var onSecond = await Topology.As("marcus", Topology.Nodes[1].Url, cookies);
    var everything = new BoardFilter(Stage: Stage.All);

    var start = await onFirst.Scry.StartBoard(onFirst.Query, everything, size: 10);
    var next = await onSecond.Query.MoreOfBoard(everything, start.Page.Cursor!, size: 10);

    var whole = await onFirst.Query.Board(everything).Take(20).ToListAsync();
    var paged = start.Page.Items.Concat(next.Items).Select(_ => _.Id);
    await Assert.That(paged).IsEquivalentTo(whole.Select(_ => _.Id), CollectionOrdering.Matching);
    await Assert.That(onFirst.Answers.Nodes.Distinct()).IsEquivalentTo(["node-a"]);
    await Assert.That(onSecond.Answers.Nodes.Distinct()).IsEquivalentTo(["node-b"]);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/NodeTests.cs#L56-L77' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCursorAcrossNodes' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Changing the key is safe at any time. A cursor sealed with the old one is refused, and the staff app answers that by reading the list again from its top: see [Queries](queries.md#a-cursor-the-server-no-longer-takes).


## Health

Each API node answers two addresses. `/health/live` runs no check: the process is up, so it is worth keeping. `/health/ready` opens a connection to the database: the node is worth sending a request to. The gateway asks every node for the second on an interval and leaves out one that fails; a database that is down is a reason to stop sending a node requests and no reason to restart it.

The gateway's own `/health/live` says only that the gateway is up.


## Telemetry

A host given somewhere to send it reports traces, metrics and its log over OTLP. The standard setting, `OTEL_EXPORTER_OTLP_ENDPOINT`, is the switch: Aspire sets it on everything it starts, so under [the AppHost](scenario-run-locally.md) the dashboard shows each query as a span inside the request that carried it, with its source, its outcome and its row count, beside Scry's counters and durations. A host run on its own has no such setting and collects nothing.

<!-- snippet: brindleTelemetry -->
<a id='snippet-brindleTelemetry'></a>
```cs
public static IHostApplicationBuilder AddBrindleTelemetry(this IHostApplicationBuilder builder, string service)
{
    // Scry's spans and instruments cost nothing until something listens, and nothing listens
    // unless there is somewhere to send what it hears: a host run on its own collects nothing.
    if (builder.Configuration[Endpoint] is not {Length: > 0})
    {
        return builder;
    }

    builder.Logging.AddOpenTelemetry(
        _ =>
        {
            _.IncludeFormattedMessage = true;
            _.IncludeScopes = true;
        });

    builder.Services
        .AddOpenTelemetry()
        .ConfigureResource(_ => _.AddService(service, serviceInstanceId: Node.Name(builder.Configuration)))
        .WithTracing(
            _ => _
                // A query's span, with its source, its outcome and its rows, and a command's.
                .AddSource(ScryInstrumentation.ActivitySourceName)

                // The request each of those was part of, and what the worker was handed.
                .AddSource("Microsoft.AspNetCore")
                .AddSource("Wolverine"))
        .WithMetrics(
            _ => _
                .AddMeter(ScryInstrumentation.MeterName)
                .AddMeter("Microsoft.AspNetCore.Hosting")
                .AddMeter("Microsoft.AspNetCore.Server.Kestrel")
                .AddMeter("Wolverine:" + service))
        .UseOtlpExporter();
    return builder;
}
```
<sup><a href='/showcase/Brindle.Server/Telemetry.cs#L11-L48' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTelemetry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Scry's spans and instruments are named in [its observability page](/docs/observability.md). The log carries two kinds of line from Scry's auditors: every failure with the database's own message, which the client is never sent, and at Information a line for everything asked. Neither holds a request's content. What was sent is [the record's](audit.md) to keep.


## Configuration

Every setting is read through .NET configuration, so each can be an environment variable with `__` in place of `:`.

| Setting | Read by | Default |
| --- | --- | --- |
| `ConnectionStrings:Brindle` | API, migrator | LocalDB, a database named `Brindle` |
| `ConnectionStrings:messages` | API, worker, migrator | None. The queues, the mailbox and [what each release's clients send](contracts.md#4-removing), with `Messaging:Transport` set to `SqlServer` |
| `ConnectionStrings:BrindleRecord` | API, audit host, migrator | None. The record's database, which the migrator creates with its tables. Outside Development a node refuses to start without it |
| `Record:Store` | API | `SqlServer` where the connection string above is set. `Memory` for a test |
| `Record:Journal` | API | None. A folder for a journal in front of the record's store |
| `Brindle:RecordKey` | API, audit host | None. 32 random bytes in base64, the same everywhere: the key the record's addresses are made under |
| `Brindle:Agents:0:Name`, `:Key`, `:As` | API | None. An agent's name, the key it presents and the login it asks as |
| `Brindle:Explorer` | API | `false`. Serves the query explorer to staff outside Development |
| `Brindle:Lens:Explain` | API | `true` in Development, otherwise `false`. Says what SQL a query would run. See [The Lens](lens.md#what-the-server-ran) |
| `Brindle:Lens:Delay` | API, worker | `true` in Development, otherwise `false`. Holds a command that asks to be held. See [The Lens](lens.md#holding-commands) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | API, worker, audit host | None. Where telemetry is sent, and whether any is collected |
| `Brindle:Node` | API | The machine's name. What the `Brindle-Node` header says |
| `Brindle:CursorKey` | API | None, and outside Development a node refuses to start without it. 32 random bytes in base64, the same on every node |
| `Brindle:Seed` | Migrator | `Demo`. Also `Tests`, `Benchmarks`, `None` |
| `Brindle:Reset` | Migrator | `false`. See [Database](database.md#starting-again) |
| `Gateway:Api` | Gateway | `http://localhost:5410` |
| `Gateway:Audit` | Gateway | None. The audit host's address, and whether `/audit` is forwarded |
| `Gateway:HealthSeconds` | Gateway | `5` |
