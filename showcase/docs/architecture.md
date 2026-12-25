# Architecture

Brindle is several processes over one database. A browser talks to one address, the gateway, which serves the staff app and shares the API's requests between however many API nodes there are. A node keeps nothing of its own, which is what makes "however many" true.

```mermaid
flowchart LR
    browser["Browser<br/>the staff app, Blazor WebAssembly"]
    gateway["Brindle.Gateway<br/>static files, and /api shared in turn"]
    a["Brindle.Api<br/>node-a"]
    b["Brindle.Api<br/>node-b"]
    migrator["Brindle.Migrator<br/>runs first, then exits"]
    db[("SQL Server<br/>claims database")]

    browser --> gateway
    gateway -- "/api" --> a
    gateway -- "/api" --> b
    a --> db
    b --> db
    migrator --> db
```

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
    gateway["Brindle.Gateway"]

    database --> model
    server --> database
    api --> server
    migrator --> server
    client -. "reads the built DLL by path" .-> model
    web --> client
    gateway -- "serves its files" --> web
```

The dotted line is the one that matters. `Brindle.Client` does not reference the model. Scry's source generator reads `Brindle.Model.dll` from disk and writes query types for the part of it the annotations allow, so nothing else in that assembly can reach a browser: not a member marked `[QueryIgnore]`, not the `DbContext`, not EF Core.

`Brindle.Client` holds the only copy of the generated types, and every query the application makes is written there as a named method:

<!-- snippet: brindleOpenClaims -->
<a id='snippet-brindleOpenClaims'></a>
```cs
public static IQueryable<WorkboardRow> OpenClaims(this ScryQuery query) =>
    query
        .Claim
        .Where(_ => _.Status == ClaimStatus.Lodged || _.Status == ClaimStatus.Assessing || _.Status == ClaimStatus.Approved)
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
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L30-L49' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleOpenClaims' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A page asks through it and adds only what is the page's own, here the size of the list:

<!-- snippet: brindleWorkboardPage -->
<a id='snippet-brindleWorkboardPage'></a>
```cs
protected override async Task OnInitializedAsync()
{
    now = Clock.GetUtcNow();
    try
    {
        rows = await Query
            .OpenClaims()
            .Take(100)
            .ToListAsync();
    }
    catch (ScryRequestException exception)
    {
        error = exception.Message;
    }
}
```
<sup><a href='/showcase/Brindle.Web/Pages/Workboard.razor.cs#L48-L64' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWorkboardPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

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

    // The longest list in the app is a virtualized page of 100. Twice that leaves room, and stops
    // one request from asking for a table.
    options.MaxPageSize = 200;

    // What a cached answer belongs to: the caller. Most of what this server answers depends on who
    // asked, and an answer cached for one person must never be handed to the next to sign in.
    options.CacheScope = _ => _.User.Identity?.Name;
}
```
<sup><a href='/showcase/Brindle.Server/BrindleScry.cs#L7-L49' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleScryOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A host's own startup is then only what is its own. This is the whole of the API's:

<!-- snippet: brindleApiHost -->
<a id='snippet-brindleApiHost'></a>
```cs
public static void Configure(WebApplicationBuilder builder)
{
    builder.AddBrindle();
    builder.AddBrindleHealth();
    builder.Services.AddProblemDetails();
}

public static void Map(WebApplication app)
{
    app.UseNodeName();
    app.UseAuthentication();
    app.UseAuthorization();

    app.MapBrindleHealth();
    app.MapBrindleSession();

    // Nobody reads anything without signing in. The row policies would answer an anonymous caller
    // with no rows anyway; this answers them 401, which a client can act on.
    app.MapScry(QueryRoute).RequireAuthorization();
}
```
<sup><a href='/showcase/Brindle.Api/ApiHost.cs#L15-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleApiHost' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It is a class and not a `Program.cs` so that [the tests](scenario-tests.md) host the same startup on a test server, with nothing about it restated.


## The gateway

One origin for the app and its API means no CORS, and a sign-in cookie that is `SameSite=Strict` and still sent with every request.

The gateway is YARP. Its routing is one route, `/api/{**rest}`, to one cluster whose destinations come from one setting, `Gateway:Api`: the nodes' addresses separated by semicolons.

<!-- snippet: brindleGatewayCluster -->
<a id='snippet-brindleGatewayCluster'></a>
```cs
return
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
                Enabled = true,
                Interval = interval,
                Timeout = TimeSpan.FromSeconds(3),
                Policy = "ConsecutiveFailures",
                Path = "/health/ready"
            }
        }
    }
];
```
<sup><a href='/showcase/Brindle.Gateway/Routing.cs#L46-L73' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleGatewayCluster' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Every other address is answered with the staff app, so a deep link opens the app and the app then shows the page.


## What a node may keep

Nothing that another node would need. Each of these is a way a second node gets caught out, and each has a test in `Brindle.IntegrationTests/Topology`:

| Kept where | What | Test |
| --- | --- | --- |
| The caller's cookie | Who they are, and what a policy needs to decide what they read. Deciding costs no query. | `ASignInOnOneNodeIsReadByTheOther` |
| The database | The keys that cookie is protected with. See [Security](security.md#signing-keys). | `NodesAskedAtOnceForTheirFirstSignInShareOneKey` |
| The database | Every row. A node holds no copy of one, so there is nothing to go stale between two of them. | `EachNodeAnswersTheSameQuestionTheSame` |
| Nowhere | A session. There is none beyond the cookie. | `ANodeThatStopsIsLeftOutAndOneThatReturnsIsUsedAgain` |

Every response from a node carries a `Brindle-Node` header naming it. That is how the tests know which node answered, and it is visible in a browser's network tab.


## Health

Each API node answers two addresses. `/health/live` runs no check: the process is up, so it is worth keeping. `/health/ready` opens a connection to the database: the node is worth sending a request to. The gateway asks every node for the second on an interval and leaves out one that fails; a database that is down is a reason to stop sending a node requests and no reason to restart it.

The gateway's own `/health/live` says only that the gateway is up.


## Configuration

Every setting is read through .NET configuration, so each can be an environment variable with `__` in place of `:`.

| Setting | Read by | Default |
| --- | --- | --- |
| `ConnectionStrings:Brindle` | API, migrator | LocalDB, a database named `Brindle` |
| `ConnectionStrings:BrindleRecord` | Migrator | None. Where it is set, the migrator creates that database empty |
| `Brindle:Node` | API | The machine's name. What the `Brindle-Node` header says |
| `Brindle:Seed` | Migrator | `Demo`. Also `Tests`, `Benchmarks`, `None` |
| `Brindle:Reset` | Migrator | `false`. See [Database](database.md#starting-again) |
| `Gateway:Api` | Gateway | `http://localhost:5410` |
| `Gateway:HealthSeconds` | Gateway | `5` |
