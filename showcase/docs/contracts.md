# Contracts

The contract between Brindle's server and its clients is what a client may ask: which sources there are, which members each has, which values an enum takes, and the limits a request is held to. It is not an API written by hand. It is read off the model, `Brindle.Model`, by the annotations on it.

This page covers where the contract comes from, how a change to it is reviewed, how a release of it is kept, and how a released contract is changed without breaking the clients already deployed. That last part is ten scenarios, and Brindle has been through each: its contract is at its third release, and the first two are kept beside the code with a test that replays what their clients send.

| | |
| --- | --- |
| [Where it comes from](#where-it-comes-from) | The model, read twice |
| [The contract is approved](#the-contract-is-approved) | A change to it is a diff somebody reads |
| [Releases](#releases) | A folder for each, and what is in it |
| [The gate](#the-gate) | Every released client is still answered, and what one may misread |
| [Changing a released contract](#changing-a-released-contract) | The ten scenarios |
| [The order of a deployment](#the-order-of-a-deployment) | What is replaced first, and why |
| [What else moves with the contract](#what-else-moves-with-the-contract) | The rest of a change |


## Where it comes from

A type is in the contract when the model opts it in: `[Queryable]` on a class, `[QueryableView]` on a view's row, `[QueryablePoco]` on a type with no table. A scalar or a navigation of such a type is in unless `[QueryIgnore]` keeps it on the server, and a collection is in when `[QueryableCollection]` opts it in. Everything else about the model is invisible to a client: the `DbContext`, the migrations, a table with no annotation such as `SigningKeys`. [Annotations](../../docs/annotations.md) has the full rules.

Two readers take the contract from the same assembly:

- **The server**, at startup, by reflection. This is the allow-list every request is checked against, and the only one that counts.
- **The client's build**, from the built DLL on disk. Scry's source generator writes a query type for each source into `Brindle.Client`, which never references the model.

So the client is generated from the model and cannot see past the annotations, and the server does not trust that it was.

<!-- snippet: brindleModelPath -->
<a id='snippet-brindleModelPath'></a>
```csproj
<PropertyGroup>
  <ScryModelDll>$(MSBuildThisFileDirectory)..\Brindle.Model\bin\$(Configuration)\net11.0\Brindle.Model.dll</ScryModelDll>
</PropertyGroup>
```
<sup><a href='/showcase/Brindle.Client/Brindle.Client.csproj#L10-L14' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleModelPath' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Brindle.Client` holds the one copy of the generated types, and every query the application makes is a named method there. [Architecture](architecture.md#the-projects-and-what-may-reference-what) shows one.


## The contract is approved

The server can describe its contract, and a test snapshots the description:

<!-- snippet: brindleContractTest -->
<a id='snippet-brindleContractTest'></a>
```cs
[Test]
public async Task TheSurfaceAClientCanAskOf()
{
    var app = await SharedApp.Instance;
    var processor = app.Services.GetRequiredService<ScryProcessor>();

    await Verify(ContractText.Render(processor.Describe()));
}
```
<sup><a href='/showcase/Brindle.Tests/Api/ContractTests.cs#L8-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleContractTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The snapshot is [`ContractTests.TheSurfaceAClientCanAskOf.verified.txt`](../Brindle.Tests/Api/ContractTests.TheSurfaceAClientCanAskOf.verified.txt): about 260 lines of text, written to be read in a diff. A few of them:

```
limits
  wire version: 2
  endpoint: /api/query
  largest page: 200

sources
  Claim: entity of ClaimQueryModel
  RegionWorkload: view of RegionWorkloadQueryModel

type PolicyholderQueryModel
  Name: string
  NationalId: string, sensitive
  Policies: list of <PolicyQueryModel>

enum ClaimStatus : int
  Lodged = 0
  Assessing = 1
```

Any change to what a client may ask moves that file, and the test fails until the change is accepted. That makes a contract change something a reviewer is shown, in the pull request that makes it, as the lines it adds and removes:

- A line added is a member, a source or an enum value a client may now ask for. Clients already deployed are unaffected.
- A line removed or changed is something a deployed client may still be asking for.

Accept an intended change by moving the received file over the verified one.

The schema stamp is left out of the snapshot. It is a hash of the same content, so it would change in every diff and say nothing the diff does not.




## Releases

A release of the contract is a folder under [`showcase/contracts`](../contracts), written by tests and committed with the code:

| File | What it is | Written by |
| --- | --- | --- |
| `description.json` | What that release's server said of itself, stamp included. A client can be generated from it | `ReleaseTests.WhatThisReleaseSaysOfItself` |
| `requests.json` | Every request that release's .NET clients send: each named query and command, as the persona who sends it | `ReleaseTests.WhatThisReleasesClientsAsk` |
| `portal.json` | Every request that release's customer portal sends | `ReleaseTests.WhatThisReleasesPortalAsks`, from the portal's own snapshot |
| `tables.json` | The tables and columns that release's nodes read and write | `ReleaseTests.WhatThisReleaseNeedsOfTheDatabase` |
| `refused.json`, `portal-refused.json` | Requests of that release a later one refuses on purpose, each with its reason. Written by hand, and absent where there are none | A person |

The newest folder is the release being built, and the tests hold each of its files to what the code makes of it now: a query changed in `Brindle.Client` changes `requests.json`, and the test fails until the new file is moved over the old. Every older folder is as it was the day it shipped. Nothing writes to it but a person adding a line to `refused.json`.

<!-- snippet: brindleContractCurrent -->
<a id='snippet-brindleContractCurrent'></a>
```cs
/// <summary>
/// The release being built. Raised by one in the first change after a release ships, which is
/// what freezes the folder below it.
/// </summary>
public const int Current = 3;

/// <summary>
/// The oldest release whose clients are still answered. A client older than this is told to
/// update, and nothing holds the server to what it asked.
/// </summary>
public const int Oldest = 1;
```
<sup><a href='/showcase/Brindle.Tests/Contracts/Releases.cs#L14-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleContractCurrent' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

These files are not Verify snapshots, though they are accepted the same way. A Verify snapshot is scrubbed of schema stamps, and a release's stamp is the one thing these have to keep: it is how a request says which release wrote it.

The requests are recorded, not listed by hand. A server is started, every named read and command is run against it through the real client, and a handler under that client keeps what passed:

<!-- snippet: brindleCorpus -->
<a id='snippet-brindleCorpus'></a>
```cs
public static async Task<IReadOnlyList<Asked>> Record(BrindleApp app)
{
    var sent = new List<Asked>();
    var now = Seed.ReferenceTime;
    var roof = Stories.Roof(app);
    var kitchen = Stories.Kitchen(app);
    var burglary = Stories.Burglary(app);
    var archived = Stories.Archived(app);

    // An adjuster's day: the board, the dashboard, a claim's file, and what each page holds open.
    await As("priya", async (desk, step) =>
    {
        await step("What a caller may do", () => desk.Scry.RefreshCapabilitiesAsync());
        await step("Reference data: regions", () => desk.Query.Regions().ToListAsync());
        await step("Reference data: cover types", () => desk.Query.CoverTypes().ToListAsync());
        await step("Reference data: promises", () => desk.Query.Promises().ToListAsync());
        await step("The board", () => desk.Scry.StartBoard(desk.Query, new()));
        await step("The board, searched", () => desk.Scry.StartBoard(desk.Query, new("gale", Stage.All, LossType.Storm)));
        await step("The board, late claims", () => desk.Scry.StartBoard(desk.Query, new(DueBefore: now)));
        await step("The board, exported", () => desk.Query.Board(new()).ToAsyncEnumerable().Take(3).ToListAsync().AsTask());
        await step("The dashboard", () => desk.Scry.ReadDashboard(desk.Query, now));
        await step("A claim's file", () => desk.Scry.ReadClaimFile(desk.Query, roof, ClaimParts.All));
        await step("The adjusters to assign to", () => desk.Query.ReadAdjusters());
        await step("Held: the freeze", () => First(desk.Query.FreezeNow()));
        await step("Held: the board", () => First(desk.Query.BoardNow(new())));
        await step("Held: a claim", () => First(desk.Query.ClaimNow(roof)));
        await step("Held: the workload", () => First(desk.Query.WorkloadNow()));
        await step("Held: the latest", () => First(desk.Query.LatestNow()));
    });
```
<sup><a href='/showcase/Brindle.Tests/Contracts/Corpus.cs#L28-L58' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCorpus' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

### What has been released

| Release | What changed | Scenarios |
| --- | --- | --- |
| v1 | The contract as first shipped | |
| v2 | `Claim.Channel`, the `ServicePromise` source and the `RecordChannel` command added. `RepairJob.BookedFor` renamed `VisitOn`, the `DeskFreeze` source renamed `Freeze`, `DocumentKind.Report` renamed `AssessorReport`. `LodgeClaim` given an optional `Channel`. The `ReassignClaims` command's class renamed `MoveCaseload`. `CoverType.Availability` added beside `Retired`, and `Retired` and `DefaultExcess` marked obsolete | 1, 2, 3, 5, 6, 7 |
| v3 | `CoverType.Retired` and `CoverType.DefaultExcess` taken out | 4, 5, 7 |

### Cutting a release

When a release ships, the first change after it:

1. Raises `Releases.Current` by one. The folder below it is frozen from then on.
1. Raises `ClientReleases.Current` in `Brindle.Server` to match, which is the name this release's clients are listed under. `ContractScenarioTests.EveryReleaseIsKnownToTheServerByItsLabel` fails until this is done. A release that has shipped is known by its folder's `description.json`, which is built into the server.
1. Runs `Brindle.Tests` and accepts the four files of the new folder, which at that moment differ from the folder below only by their stamp, and the new section of `trusted.json`.
1. Runs the portal's tests with `UPDATE=1`, which adds the new release to `test/contract.json`.

A release stops being supported by raising `Releases.Oldest`. Its folder stays as history, and nothing replays it. Its section is taken out of `trusted.json`.


## The gate

Every request a supported release's clients send is sent again, to the server as it is now, and has to be answered.

<!-- snippet: brindleContractGate -->
<a id='snippet-brindleContractGate'></a>
```cs
[Test]
[MethodDataSource(nameof(Supported))]
public async Task EveryReleasedClientIsStillAnswered(int release)
{
    await using var app = await BrindleApp.Start($"Replay{release}");
    var meant = Refused(release, "refused.json");
    var desks = new Dictionary<string, Desk>();
    var broken = new List<string>();

    foreach (var asked in Corpus.Read(Releases.Read(release, "requests.json")))
    {
        if (!desks.TryGetValue(asked.As, out var desk))
        {
            desks[asked.As] = desk = await app.As(asked.As);
        }

        var name = $"{asked.As}: {asked.Name}";
        var refusal = await Corpus.Replay(desk, asked);
        if (refusal is null == meant.ContainsKey(name))
        {
            broken.Add(refusal is null ? $"{name}: listed as refused, and answered" : $"{name}: {refusal}");
        }
    }

    await Assert.That(string.Join(Environment.NewLine, broken)).IsEqualTo("");
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ReleaseTests.cs#L67-L94' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleContractGate' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A request is replayed as it was recorded, stamp and all, so the server takes it for what it is: a client of that release.

<!-- snippet: brindleReplay -->
<a id='snippet-brindleReplay'></a>
```cs
public static async Task<string?> Replay(Desk desk, Asked asked)
{
    var written = asked.Request?.DeepClone();
    if (asked.Kind == "command")
    {
        // The one thing not sent as it was recorded: a server takes a command's id once.
        written!["id"] = Guid.NewGuid().ToString("D");
    }

    var body = written?.ToJsonString();
    using var request = asked.Kind switch
    {
        "capabilities" => new(HttpMethod.Get, $"{ApiHost.QueryRoute}/capabilities"),

        // Asked as a URL, the request is the same JSON, encoded into the address.
        "url" => new(HttpMethod.Get, $"{ApiHost.QueryRoute}?{Address()}"),
        "batchUrl" => new(HttpMethod.Get, $"{ApiHost.QueryRoute}/batch?{Address()}"),

        // A held query is the query it would be asked once with. Asked once here: whether the
        // server still answers it is the question, and holding it open adds nothing to that.
        "query" or "live" => Post(ApiHost.QueryRoute),
        _ => Post($"{ApiHost.QueryRoute}/{asked.Kind}")
    };

    using var response = await desk.Http.SendAsync(request);
    var answer = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode)
    {
        return $"{(int)response.StatusCode}: {answer}";
    }

    return asked.Kind switch
    {
        // A batch is answered as a whole even where a query in it was refused.
        "batch" or "batchUrl" => Batch(answer)
            .Results
            .Select(_ => _.Error)
            .FirstOrDefault(_ => _ is not null),
        "command" => Outcome(answer),
        _ => null
    };

    string Address() =>
        $"{QueryUrl.Parameter}={QueryUrl.Encode(Encoding.UTF8.GetBytes(body!))}";

    HttpRequestMessage Post(string path) =>
        new(HttpMethod.Post, path)
        {
            Content = new StringContent(body!, Encoding.UTF8, "application/json")
        };
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/Corpus.cs#L183-L235' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleReplay' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A break is then one of two things. It is on that release's `refused.json`, with a reason a reviewer read:

```json
{
  "priya: Reference data: cover types": "Reads CoverType.DefaultExcess and CoverType.Retired, both marked obsolete in v2 and taken out in v3. ..."
}
```

Or it is a mistake, and the test fails with the request's name and the server's refusal. The list is held in both directions: a request listed as refused that the server answers fails too, so the list cannot go stale.

The portal's requests are replayed the same way by `EveryReleasedPortalIsStillAnswered`, as a customer.

The gate says a request is answered, not that the answer is the same. What each answer holds is the business of the tests of the feature it belongs to, and of the scenarios below.

It runs in `Brindle.Tests`, so it runs on every push and pull request that touches the showcase or the library under it ([`showcase.yml`](../../.github/workflows/showcase.yml)). That second trigger is the point of [scenario 10](#10-upgrading-scry).


### What an older client may misread

The gate finds a request that is refused. It does not find one that is answered and means something else to the client that reads it, and it does not say which old names are still asked for. Scry's [client usage check](../../docs/client-usage.md) does, from the same files:

<!-- snippet: brindleClientCheck -->
<a id='snippet-brindleClientCheck'></a>
```cs
[Test]
public async Task WhatThisReleaseMeansForTheClientsStillOut()
{
    var app = await SharedApp.Instance;
    var processor = app.Services.GetRequiredService<ScryProcessor>();

    var report = processor.CheckClients(Sent().Read());

    await Verify(report.ToString());
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ClientCheckTests.cs#L13-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClientCheck' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It is given each release's description and requests:

<!-- snippet: brindleClientUsage -->
<a id='snippet-brindleClientUsage'></a>
```cs
/// <summary>What every supported release's clients send, from the files kept of each.</summary>
static ScryMemoryUsageStore Sent()
{
    var usage = new ScryMemoryUsageStore();
    foreach (var release in Releases.Supported())
    {
        var description = ScryJson.DeserializeIntrospection(Releases.Read(release, "description.json"));
        usage.AddClient(description, $"v{release}");

        foreach (var asked in Corpus.Read(Releases.Read(release, "requests.json")))
        {
            // What a caller may do is asked with no body, so there is nothing in it to check.
            if (asked.Request?.ToJsonString() is not { } request)
            {
                continue;
            }

            switch (asked.Kind)
            {
                case "command":
                    usage.Add(ScryJson.DeserializeCommandRequest(request));
                    break;

                case "batch" or "batchUrl":
                    foreach (var query in ScryJson.DeserializeBatchRequest(request).Queries)
                    {
                        usage.Add(query);
                    }

                    break;

                default:
                    usage.Add(ScryJson.DeserializeRequest(request));
                    break;
            }
        }

        foreach (var (_, request) in JsonNode.Parse(Releases.Read(release, "portal.json"))!.AsObject())
        {
            // The portal's snapshot leaves its stamp out, and it was built from this release's.
            usage.Add(ScryJson.DeserializeRequest(request!.ToJsonString()) with {Stamp = description.SchemaStamp});
        }
    }

    return usage;
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ClientCheckTests.cs#L60-L107' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClientUsage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Nothing is sent and no database is opened. The report is a snapshot, so a change to the model that an older client would notice is a difference somebody reads:

<!-- snippet: ClientCheckTests.WhatThisReleaseMeansForTheClientsStillOut.verified.txt -->
<a id='snippet-ClientCheckTests.WhatThisReleaseMeansForTheClientsStillOut.verified.txt'></a>
```txt
clients
  v1
  v2
  v3
breaks
  v1
    CoverType: Property 'DefaultExcess' is not allow-listed on 'CoverType'.
    CoverType: Property 'Retired' is not allow-listed on 'CoverType'.
risks
  v1
    Policyholder.BankAccount: is masked, so can be null
    Policyholder.NationalId: is masked, so can be null
  v2
    Policyholder.BankAccount: is masked, so can be null
    Policyholder.NationalId: is masked, so can be null
in use
  v1
    DeskFreeze, a previous name of Freeze
    DocumentKind.Report, a previous name of AssessorReport
    RepairJob.BookedFor, a previous name of VisitOn
not in use
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ClientCheckTests.WhatThisReleaseMeansForTheClientsStillOut.verified.txt#L1-L21' title='Snippet source file'>snippet source</a> | <a href='#snippet-ClientCheckTests.WhatThisReleaseMeansForTheClientsStillOut.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Its breaks are the two members on v1's `refused.json`, found without the request being sent. The names in use are what [scenario 2](#2-renaming) renamed, so those `[PreviousNames]` entries stay while v1 is supported. The two risks are masked strings: the descriptions kept of v1 and v2 do not say that a mask can hand their clients a null.

The gate stays, since it finds what this cannot: a query the database will not run, and one a policy refuses the person who sent it.


### A server that answers nothing else

What every supported release asks is also everything a node has to answer. Scry can hold a server to that, as [trusted queries](../../docs/trusted-queries.md): a list of what its clients ask, looked up with the values taken out, and a refusal for anything that is not on it. The same files make the list:

<!-- snippet: brindleTrustedListTest -->
<a id='snippet-brindleTrustedListTest'></a>
```cs
[Test]
public async Task TheTrustedListIsWhatEveryReleaseAsks()
{
    var changed = Sent().ExportTrusted(Path.Combine(Releases.Folder(), "trusted.json"));

    await Assert.That(changed).IsEqualTo("");
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ClientCheckTests.cs#L50-L58' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTrustedListTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It is `showcase/contracts/trusted.json`, with a section for each release. A release that is no longer supported is taken out of it by hand. A node is given it by a setting, `Brindle:TrustedQueries`, which is a path:

<!-- snippet: brindleTrustedList -->
<a id='snippet-brindleTrustedList'></a>
```cs
public static void UseTrustedList(this ScryOptions options, IConfiguration configuration)
{
    if (configuration[Setting] is not {Length: > 0} path)
    {
        return;
    }

    options.UseTrustedQueries(_ => _.Load(path));

    // An agent writes queries of its own and none of them is on a list made from Brindle's clients,
    // so a host that answers only what is listed has nothing to offer one.
    options.Mcp = ScryMcpAccess.Off;
}
```
<sup><a href='/showcase/Brindle.Server/TrustedList.cs#L15-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTrustedList' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

No scenario but the tests sets it. Brindle has [an agent and a query explorer](agents-and-explorer.md) on the nodes that answer its pages, and both write queries of their own, which no list could hold. Scry has no way yet to say who may do that on a server that enforces a list, so a deployment of Brindle keeps the list off.

The browser tests are where the list is enforced. They drive the real application, so a page that asks for something nobody recorded is refused there first:

<!-- snippet: brindleListedTopology -->
<a id='snippet-brindleListedTopology'></a>
```cs
/// <summary>
/// The same topology with nodes that answer only the queries Brindle's clients were recorded asking.
/// What the browser tests drive: a page that asks for anything the list lacks is refused here, before
/// it is refused to somebody using it.
/// </summary>
public class ListedTopology :
    Topology
{
    public override Dictionary<string, string?> Settings(string name)
    {
        var settings = base.Settings(name);
        settings[Brindle.Server.TrustedList.Setting] = Path.Combine(Builds.Showcase, "contracts", "trusted.json");
        return settings;
    }
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Setup/Topology.cs#L338-L354' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleListedTopology' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Not every refusal is an error in a browser's console. One query of a batch is refused inside an answer that succeeded, and a live query is refused over the hub's socket. So each node writes what it was asked that is not on its list to its log, and a browser test fails on a line of it:

<!-- snippet: brindleUnlistedInABrowser -->
<a id='snippet-brindleUnlistedInABrowser'></a>
```cs
// What the nodes were asked since the test began that is not on their list. A query refused over
// HTTP is an error in the browser's console too. One held open over the hub's socket is not, and
// the page goes on without it, so the nodes are the only ones who can say. Tests that share a
// topology run at once: what one of them asked for may be said by another.
IReadOnlyList<string> Unlisted() =>
[
    .. Running
        .Nodes
        .SelectMany(_ => _.OutputSince(began).Split(Environment.NewLine))
        .Where(_ => _.Contains("is not a trusted query", StringComparison.Ordinal))
        .Select(_ => _.Trim())
        .Distinct()
];
```
<sup><a href='/showcase/Brindle.IntegrationTests/Setup/BrowserTests.cs#L342-L356' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleUnlistedInABrowser' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That suite would pass as well over nodes that kept no list. So [`TrustedListTests`](../Brindle.Tests/Contracts/TrustedListTests.cs) asks a server given the same file a question that no page asks, and is refused.

The first run with the list as the releases had left it failed 26 of the 102 browser tests. Behind them were six things the recordings lacked:

| Refused | Why it was not there |
| --- | --- |
| The archive, as a page, a count and a live query | Recorded for a claim's page, and not for the board |
| The board narrowed to a region | Nobody had given that filter a value |
| The late claims, held open | Recorded for the board's page, and a live query is another query |
| A search, held open | The same |
| A claim's page in the portal, and the counts it holds open | The portal's snapshot kept each query without how it ends, and both of these end in one row |
| A claim read by the agent in a test | The test's own way of ending it, which no page has. The test was changed |

A seventh was found by reading and not by a test: the closed claims, which no browser test opens. So each filter of the board is now given a value, for each way the board is asked:

<!-- snippet: brindleCorpusBoards -->
<a id='snippet-brindleCorpusBoards'></a>
```cs
await As("marcus", async (desk, step) =>
{
    // Every filter the board has, with a value. A list of trusted queries knows each by itself,
    // so these stand for every combination. Each way of asking for a board is another query: a
    // page and its count, a stream, and one held open.
    BoardFilter every = new("gale", Stage.Open, LossType.Storm, now, desk.Session.RegionId ?? 1, Channel.Phone);
    (string Name, BoardFilter Filter)[] boards =
    [
        ("every filter", every),
        ("closed claims", new(Stage: Stage.Closed)),
        ("the archive", every with {Stage = Stage.Archived})
    ];
    foreach (var (name, filter) in boards)
    {
        await step($"The board, {name}", () => desk.Scry.StartBoard(desk.Query, filter));
        await step($"The board, {name}, exported", () => desk.Query.Board(filter).ToAsyncEnumerable().Take(3).ToListAsync().AsTask());
        await step($"Held: the board, {name}", () => First(desk.Query.BoardNow(filter)));
    }

    await step("An archived claim's file", () => desk.Scry.ReadClaimFile(desk.Query, archived, ClaimParts.All, archive: true));
});
```
<sup><a href='/showcase/Brindle.Tests/Contracts/Corpus.cs#L63-L85' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCorpusBoards' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A released client's recording cannot be made again. What v1 and v2 left out is answered only because v3's clients ask the same, and the sections of a list count together. So the recording of a release is worth checking this way before it ships.


## Changing a released contract

Two facts decide every scenario here.

**A client carries the stamp of the contract it was generated from**, on every request. The server compares it with its own. Where they differ the request is still checked and answered on its merits, and the answer says the server has moved on.

**The server answers by the contract it has now.** Nothing versions a request: a member that is there is read and one that is not is refused. So a change is safe when everything an old client asks for is still there, under the name it uses.

Each scenario has a test in [`ContractScenarioTests`](../Brindle.Tests/Contracts/ContractScenarioTests.cs) that sends what an older client would.


### 1. Adding

A member, a source or a command added to the model changes nothing an existing client asks for. v2 added one of each: `Claim.Channel`, `ServicePromise` and `RecordChannel`. The v1 corpus replays unchanged.

What does change is the stamp, and a client is told:

<!-- snippet: brindleBehindTest -->
<a id='snippet-brindleBehindTest'></a>
```cs
[Test]
public async Task AClientOfTheFirstReleaseIsAnsweredAndLearnsItIsBehind()
{
    var app = await scenarios.Value;
    var desk = await app.As("priya");

    // What makes a client one release's or another's: the stamp its model was generated with.
    desk.Scry.SchemaStamp = Releases.Stamp(1);
    SchemaDrift? drift = null;
    desk.Scry.SchemaStaleDetected += _ => drift = _;

    var regions = await Scry.Linq.ScryQueryableExtensions.ToListAsync(desk.Query.Regions());

    // Answered, since nothing it asked for has gone. And told, on the same answer, that the
    // server has moved on, which is what the banner across the app is drawn from.
    await Assert.That(regions.Count).IsEqualTo(4);
    await Assert.That(desk.Scry.SchemaStale).IsTrue();
    await Assert.That(drift!.ClientStamp).IsEqualTo(Releases.Stamp(1));

    // What it asked was kept under its release: what says when the first release's clients
    // have gone, and until then which of what they read can go.
    var kept = await app.Services.GetRequiredService<IScryUsageStore>().Read(Cancel.None);
    var first = kept.Clients.Single(_ => _.Release == "v1");
    await Assert.That(first.Shapes.Any(_ => _.Shape.Contains("\"root\":\"Region\""))).IsTrue();
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ContractScenarioTests.cs#L15-L41' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBehindTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The staff app says so across the top of every page and offers a reload. It does not reload by itself: a person may be halfway through a form, and what is on screen still works.

<!-- snippet: brindleStaleBanner -->
<a id='snippet-brindleStaleBanner'></a>
```razor
protected override void OnInitialized()
{
    Client.SchemaStaleDetected += Detected;

    // The event is raised once for a client, and that may have been before this was listening.
    stale = Client.SchemaStale;
}

// Raised on whichever thread awaited the answer that showed it.
void Detected(SchemaDrift drift)
{
    stale = true;
    _ = InvokeAsync(StateHasChanged);
}
```
<sup><a href='/showcase/Brindle.Web/Layout/StaleBanner.razor#L20-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleStaleBanner' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

[The portal](portal.md#a-new-contract-under-an-open-page) does the same, and the operations tool writes one line to standard error after its answer.

An added enum value is additive for requests and not for answers: an old client can be sent a value its generated enum has no name for. `Channel` was a new enum on a new member, which no old client reads. A value added to an enum old clients already read needs those clients to tolerate a value they do not know, and the only place to make sure is the client release before.


### 2. Renaming

A source, a member and an enum value can each be renamed with the old name kept beside the new one. v2 did all three:

<!-- snippet: brindleRenamedMember -->
<a id='snippet-brindleRenamedMember'></a>
```cs
[PreviousNames("BookedFor")]
public DateOnly? VisitOn { get; set; }
```
<sup><a href='/showcase/Brindle.Model/Entities/RepairJob.cs#L35-L38' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRenamedMember' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleRenamedSource -->
<a id='snippet-brindleRenamedSource'></a>
```cs
[Queryable]
[PreviousNames("DeskFreeze")]
public class Freeze
```
<sup><a href='/showcase/Brindle.Model/Entities/Freeze.cs#L15-L19' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRenamedSource' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleRenamedValue -->
<a id='snippet-brindleRenamedValue'></a>
```cs
/// <summary>An assessor's report. <c>Report</c> until the second contract, when other reports arrived.</summary>
[PreviousNames("Report")]
AssessorReport,
```
<sup><a href='/showcase/Brindle.Model/Entities/ClaimDocument.cs#L9-L13' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRenamedValue' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`[PreviousNames]` is read by the server alone. The generated client has only the new name; the server takes either.

<!-- snippet: brindleRenameTest -->
<a id='snippet-brindleRenameTest'></a>
```cs
[Test]
public async Task WhatWasRenamedIsStillAnsweredToByItsOldName()
{
    var app = await scenarios.Value;
    var desk = await app.As("marcus");
    var kitchen = Stories.Kitchen(app);
    var roof = Stories.Roof(app);

    // Three requests as the first release's client wrote them: a source, a member and an enum
    // value, each by the name it had then.
    var freeze = Old(desk.Query.Freeze.Select(_ => new {_.Reason}), ("\"Freeze\"", "\"DeskFreeze\""));
    var jobs = Old(
        desk.Query.RepairJob.Where(_ => _.ClaimId == roof).OrderBy(_ => _.Id).Select(_ => new {_.Scope, _.VisitOn}),
        ("VisitOn", "BookedFor"));
    var reports = Old(
        desk.Query.ClaimDocument
            .Where(_ => _.ClaimId == kitchen && _.Kind == Scry.Generated.DocumentKind.AssessorReport)
            .Select(_ => new {_.FileName, _.Kind}),
        ("AssessorReport", "Report"));

    // Each is answered. The member comes back under the name it was asked by. The enum value
    // comes back under its new one, with a table beside the rows saying what it used to be
    // called, which the older client's reader looks an unknown name up in.
    await VerifyJson(
        $$"""
          {
            "freeze": {{await Answer(desk, freeze)}},
            "jobs": {{await Answer(desk, jobs)}},
            "reports": {{await Answer(desk, reports)}}
          }
          """);
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ContractScenarioTests.cs#L91-L124' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRenameTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

What comes back differs by kind, and [the snapshot](../Brindle.Tests/Contracts/ContractScenarioTests.WhatWasRenamedIsStillAnsweredToByItsOldName.verified.txt) shows each:

- **A member** comes back under the name it was asked by: the old client asked for `BookedFor` and reads `bookedFor`.
- **An enum value** comes back under its new name, with a table beside the rows that says what it used to be called. An older client's reader looks a name it does not know up in that table. The table is sent on every answer to a client whose stamp differs, whether or not the answer holds an enum.
- **A source** is a name in the request only.

A rename in the contract is not a rename in the database. `Freeze` is still the table `DeskFreezes` and `VisitOn` is still the column `BookedFor`, each said once in `ClaimsContext`. Renaming the column too would be [scenario 7](#7-the-database-under-a-rolling-deployment) for no gain.

`[PreviousNames]` comes off when the last release that used the old name is out of support, and taking it off is a removal: [scenario 4](#4-removing).


### 3. Changing a command

A command is bound into the server's class by name, and a property the class does not have is refused, not skipped. Two changes are safe.

**An optional member.** `LodgeClaim` gained a `Channel` that may be absent, and the handler decides what absent means.

<!-- snippet: brindleOptionalMemberTest -->
<a id='snippet-brindleOptionalMemberTest'></a>
```cs
[Test]
public async Task AClaimLodgedByTheFirstReleaseArrivedByPhone()
{
    var app = await scenarios.Value;
    var desk = await app.As("priya");

    // The request the first release's lodging form sent, as it was recorded: no channel in it.
    var lodge = Corpus
        .Read(Releases.Read(1, "requests.json"))
        .Single(_ => _.Name == "Lodge a claim");
    await Assert.That(lodge.Request!["payload"]!["channel"]).IsNull();

    await Assert.That(await Corpus.Replay(desk, lodge)).IsNull();

    await using var data = app.NewContext();
    var newest = await data.Claims.OrderByDescending(_ => _.Id).FirstAsync();
    await Assert.That(newest.Summary).IsEqualTo("Washing machine hose split and flooded the kitchen");
    await Assert.That(newest.Channel).IsEqualTo(Channel.Phone);
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ContractScenarioTests.cs#L126-L146' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleOptionalMemberTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**Renaming the class.** A command's name is what a client sends, what the mailbox keeps an outcome under and what the record lists. Renaming the class need not rename the command, and here it did not: the name is pinned and the class renamed behind it, which changes nothing a client was built with:

<!-- snippet: brindleRenamedCommand -->
<a id='snippet-brindleRenamedCommand'></a>
```cs
[Command(Name = "ReassignClaims", Result = typeof(ClaimsReassigned))]
public class MoveCaseload
```
<sup><a href='/showcase/Brindle.Model/Commands/ClaimCommands.cs#L130-L133' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRenamedCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The generated client's class is named for the command, so it is still `ReassignClaims` there and no client changes. Renaming the command as well is a `[PreviousNames("ReassignClaims")]` on the class: a released client's send, its capability and its row members are then all still answered, and the rename is a new release of the contract like any other. The class's name does reach one other place, the queue: see [scenario 6](#6-work-in-flight-across-a-deployment).

Not bridged: renaming a payload member, adding a required one, or changing a member's type. Each is a new command beside the old, with the old one kept until its clients are gone.


### 4. Removing

Removal is the one change that cannot be made safe, only made late. It takes three releases.

**Mark it.** In v2 the two members on their way out were marked, and nothing else about them changed:

```cs
[Obsolete("Read Availability. This leaves the contract in v3.")]
public bool Retired { get; set; }
```

`[Obsolete]` is advice. It is not in the stamp and the server still answers. The generator copies it onto the client's member, so every query that still reads it is a compiler warning in the client's own build, with the message, and `Brindle.Client` builds with warnings as errors. The description carries it too, which is how the portal's generated model marks it `@deprecated`.

**Wait until nobody asks.** Every node records what the clients of each release send it, with every value taken out ([client usage](../../docs/client-usage.md#on-a-running-server)). The record is in the database the queues are in. The migrator makes its tables, and names every release there has been:

<!-- snippet: brindleClientReleases -->
<a id='snippet-brindleClientReleases'></a>
```cs
public static void UseBrindleClientUsage(this ScryOptions options, IConfiguration configuration)
{
    if (BrindleMessaging.InMemory(configuration))
    {
        var store = new ScryMemoryUsageStore();
        foreach (var (release, description) in Released())
        {
            store.AddClient(description, release);
        }

        options.UseClientUsage(store, Labelled);
        return;
    }

    // Beside the mailbox and not the claims: it is written every few minutes, and a write to the
    // claims database costs every client its next 304. The migrator made the tables.
    options.UseSqlServerClientUsage(
        BrindleMessaging.Connection(configuration),
        _ => _.CreateTables = false,
        Labelled);
}

static void Labelled(ScryClientUsageOptions usage) =>
    usage.Release = Current;

/// <summary>
/// Makes the tables, and makes known every release there has been. A server describes its own as it
/// starts, so this is for a database that is newer than they are.
/// </summary>
public static async Task EnsureCreated(string connection, Cancel cancel = default)
{
    var store = new ScrySqlServerUsageStore(
        new()
        {
            ConnectionString = connection
        });
    await store.EnsureCreatedAsync(cancel);
    foreach (var (release, description) in Released())
    {
        await store.SaveDescription(description, release, cancel);
    }
}
```
<sup><a href='/showcase/Brindle.Server/ClientReleases.cs#L19-L62' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClientReleases' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Operations can fetch it as a file:

<!-- snippet: brindleUsageRoute -->
<a id='snippet-brindleUsageRoute'></a>
```cs
// What each release's clients have sent, as a file to check a changed model against. It
// describes the whole contract, so it is for whoever runs the desk.
app.MapScryClientUsage(UsageRoute).RequireAuthorization(_ => _.RequireAssertion(OpsAdmin));
```
<sup><a href='/showcase/Brindle.Api/ApiHost.cs#L86-L90' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleUsageRoute' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The check that reads the files kept of each release reads this one too, and says which releases still ask for what is marked obsolete:

<!-- snippet: brindleUsageFile -->
<a id='snippet-brindleUsageFile'></a>
```cs
[Test]
public async Task WhatADeploymentWasSentIsAFileForWhoeverRunsTheDesk()
{
    var app = await scenarios.Value;
    var desk = await app.As("priya");
    desk.Scry.SchemaStamp = Releases.Stamp(2);
    await Scry.Linq.ScryQueryableExtensions.ToListAsync(desk.Query.Regions());

    // Sam runs operations. An adjuster is refused it, and so is anybody not signed in.
    var operations = await app.As("sam");
    var path = Path.GetTempFileName();
    try
    {
        await File.WriteAllBytesAsync(path, await operations.Http.GetByteArrayAsync(ApiHost.UsageRoute));
        var usage = ScryClientUsage.Load(path);

        // The same check as the files kept of each release are put through, over what was sent.
        var report = app.Services.GetRequiredService<ScryProcessor>().CheckClients(usage);
        await Assert.That(report.Clients).Contains("v2");
    }
    finally
    {
        File.Delete(path);
    }

    using var refused = await desk.Http.GetAsync(ApiHost.UsageRoute);
    using var anonymous = app.Anonymous();
    using var unknown = await anonymous.GetAsync(ApiHost.UsageRoute);
    await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
    await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ContractScenarioTests.cs#L43-L75' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleUsageFile' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

So the member can go once no release has asked for it for longer than a browser tab stays open, which `CheckClients` takes as a day to look back to. That can be well before the release itself has gone. The files in `contracts/` cannot say it: they hold what a release is able to ask, and this holds what its clients did.

What one node was sent is in the file another gives:

<!-- snippet: brindleUsageAcrossNodes -->
<a id='snippet-brindleUsageAcrossNodes'></a>
```cs
[Test]
public async Task WhatOneNodeWasSentIsInTheFileTheOtherGives()
{
    // A page somebody has had open since the first release, on a node it went to directly.
    var old = await Topology.As("priya", Topology.Nodes[0].Url);
    old.Scry.SchemaStamp = Stamp("v1");
    await old.Query.Region.Where(_ => _.Name != "a place no region is called").CountAsync();

    // A node keeps what it was sent for a few minutes before writing it down, and writes it at
    // once when it is asked for the file.
    var first = await Topology.As("sam", Topology.Nodes[0].Url);
    await first.Http.GetByteArrayAsync("api/client-usage");

    // The other node was never asked that query, and gives it all the same.
    var second = await Topology.As("sam", Topology.Nodes[1].Url);
    var file = await second.Http.GetStringAsync("api/client-usage");
    await Assert.That(second.Answers.Nodes.Distinct()).IsEquivalentTo(["node-b"]);

    // Under the release that sent it, by the name the migrator gave that release's stamp.
    var released = Read(file).Clients.Single(_ => _.Release == "v1");
    var asked = released.Shapes.SelectMany(_ => _.Conditions).Select(_ => _.Condition);
    await Assert.That(asked.Any(_ => _.Contains("NotEqual"))).IsTrue();

    // The query, and not what it asked about: a value is not kept, whoever sent it.
    await Assert.That(file).DoesNotContain("a place no region is called");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/ClientUsageNodeTests.cs#L10-L37' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleUsageAcrossNodes' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Whether a release itself has gone is for the counter `scry.server.usage.requests` to say. It is tagged `scry.client` with the release, and is exported with the rest of the telemetry. Once its line for a release stays at nought, `Releases.Oldest` can be raised past it.

**Take it out.** In v3:

<!-- snippet: brindleRemovedMembers -->
<a id='snippet-brindleRemovedMembers'></a>
```cs
/// <summary>
/// What a quote started from. Marked obsolete in the second contract and out of the third:
/// no client can ask for it. The column stays for as long as a node of the second release
/// may still be running, since that node reads it.
/// </summary>
[QueryIgnore]
[Obsolete("Out of the contract since v3. The column goes once no v2 node is left.")]
public decimal DefaultExcess { get; set; }

/// <summary>
/// No longer sold. A yes or no, where there turned out to be three answers:
/// <see cref="Availability"/> replaced it in the second contract, and the third took it out.
/// </summary>
[QueryIgnore]
[Obsolete("Out of the contract since v3. The column goes once no v2 node is left.")]
public bool Retired { get; set; }

/// <summary>The member <see cref="Retired"/> became: the same fact, as one of three values.</summary>
public Availability Availability { get; set; }
```
<sup><a href='/showcase/Brindle.Model/Entities/CoverType.cs#L27-L47' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRemovedMembers' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`[QueryIgnore]` is the removal: the member is out of the contract and still in the model, because the database and the nodes of the release before still have it. The v1 request that read them goes on v1's `refused.json`, and the gate holds it to being refused.

What a client that still asks sees:

<!-- snippet: brindleRemovedTest -->
<a id='snippet-brindleRemovedTest'></a>
```cs
[Test]
public async Task AClientThatStillAsksForWhatWasRemovedIsToldItIsStale()
{
    // The first release's read of the cover types, as it was recorded: it selects the two
    // members the third release took out.
    var app = await scenarios.Value;
    var desk = await app.As("priya");
    var covers = Corpus
        .Read(Releases.Read(1, "requests.json"))
        .Single(_ => _.Name == "Reference data: cover types");

    using var response = await desk.Http.PostAsync(ApiHost.QueryRoute, Json(covers.Request!));
    var refusal = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    // Refused whole, as any request for a member that is not there. What makes it more than a
    // bad request is its stamp: the server sees the client was generated from another contract
    // and says so, which a generated client raises as ScryStaleClientException and the staff
    // app answers with its banner. Nothing says which member, to a client or to anyone.
    await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    await Assert.That(refusal["code"]!.GetValue<string>()).IsEqualTo(nameof(ScryErrorCode.StaleClient));
    await Assert.That(refusal.ToJsonString()).DoesNotContain("Retired");

    // The same request with today's stamp is a client that is simply wrong.
    covers.Request!["stamp"] = app.Services.GetRequiredService<ScryProcessor>().SchemaStamp;
    using var wrong = await desk.Http.PostAsync(ApiHost.QueryRoute, Json(covers.Request));
    var plain = JsonNode.Parse(await wrong.Content.ReadAsStringAsync())!;
    await Assert.That(plain["code"]!.GetValue<string>()).IsEqualTo(nameof(ScryErrorCode.Validation));
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ContractScenarioTests.cs#L171-L200' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRemovedTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A generated client raises that refusal as `ScryStaleClientException`, apart from an ordinary failed query, so a page can say "reload" where it would otherwise say "something went wrong".


### 5. Changing a type

Nothing bridges a change of type. A client's type for a member is compiled into it, and a server cannot answer one request with a `bool` and the next with an enum.

So a retype is an addition, a wait and a removal. `CoverType.Retired` was a yes or no where there turned out to be three answers:

| Release | Contract | Database |
| --- | --- | --- |
| v2 | `Availability` added beside `Retired`; `Retired` marked obsolete; clients move to the new one | The column added and filled from the old one |
| v3 | `Retired` taken out | Filled once more. Both columns still there |
| v4, not made | | The old column dropped |

For the release in the middle the server keeps both true. Brindle's seed writes both, and nothing else writes a cover type.

The same holds for a change that looks smaller: an `int` widened to a `long`, a member made nullable. Each changes the type the generator writes and so the stamp, and a client compiled against the old type reads the new value with the old reader.


### 6. Work in flight across a deployment

A deployment does not wait for the queues to empty. Three things written by the release before are read by the release after.

**A message on a queue.** A carried command travels as the server's own class, and Wolverine identifies a message by that class's full name. Renaming `ReassignClaims` to `MoveCaseload` left the wire name alone and changed that one, so a message queued by v1 and still waiting when the worker was replaced named a class that no longer existed. The new class is registered under the old name as well:

<!-- snippet: brindleMessageAlias -->
<a id='snippet-brindleMessageAlias'></a>
```cs
// A message on a queue is known by its class's name, and this class had another
// when the release before put its messages there. Still read under that one.
_.RegisterMessageType(typeof(MoveCaseload), "Brindle.Model.ReassignClaims");
```
<sup><a href='/showcase/Brindle.Server/Messaging/BrindleMessaging.cs#L100-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMessageAlias' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleQueuedMessageTest -->
<a id='snippet-brindleQueuedMessageTest'></a>
```cs
[Test]
public async Task AMessageQueuedUnderAClasssOldNameIsStillRead()
{
    // The class a carried command is bound into was renamed, and its name is how a message on
    // the queue says what it is. One put there by the release before, and still waiting when
    // the worker was replaced, names the old class: Wolverine has to find the new one by it.
    var app = await scenarios.Value;
    var runtime = app.Services.GetRequiredService<IWolverineRuntime>();

    // Wolverine keeps its table of names to itself, so it is asked the way it asks itself.
    var handlers = Internal(runtime.Options, "HandlerGraph")!;
    object?[] arguments = ["Brindle.Model.ReassignClaims", null];
    var found = (bool)handlers
        .GetType()
        .GetMethod("TryFindMessageType")!
        .Invoke(handlers, arguments)!;

    await Assert.That(found).IsTrue();
    await Assert.That(arguments[1]).IsEqualTo(typeof(MoveCaseload));
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ContractScenarioTests.cs#L148-L169' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleQueuedMessageTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Scry's `[Command(Name = ...)]` cannot do this part. The name on the queue is the bus's business, and the bus has to be told.

**A mailbox entry.** A stored command holds its name and its payload as bytes, never a CLR type, and is read back by whichever node is asked. So the rules for a stored command are the rules for a sent one: the name does not change, and the payload changes only by optional additions. An entry stored by v1 for `ReassignClaims` is one a v3 node still knows by that name.

**A queued payload.** A message put on the queue by an older node lacks any member added since. The same rule again: additions are optional, and the handler decides what absent means.


### 7. The database under a rolling deployment

Nodes are replaced one at a time, so for a while the release before runs on the database the new release's migrator made. A migration therefore has to leave the release before everything it maps, and add nothing it cannot insert a row without. That is expand, migrate, contract, across releases.

**Expand**, in v2. Columns added with defaults, and the new one filled from the old:

<!-- snippet: brindleExpandMigration -->
<a id='snippet-brindleExpandMigration'></a>
```cs
protected override void Up(MigrationBuilder migrationBuilder)
{
    migrationBuilder.AddColumn<int>(
        name: "Availability",
        table: "CoverTypes",
        type: "int",
        nullable: false,
        defaultValue: 0);

    // The new column says what the old one said, for every row there already is. Run again
    // by the release after, for a row a node of this one's predecessor wrote while the
    // deployment rolled: such a node fills Retired and has never heard of Availability.
    migrationBuilder.Sql("update CoverTypes set Availability = 2 where Retired = 1 and Availability = 0");

    migrationBuilder.AddColumn<int>(
        name: "Channel",
        table: "Claims",
        type: "int",
        nullable: false,
        defaultValue: 0);
}
```
<sup><a href='/showcase/Brindle.Database/Migrations/20261226001214_IntakeChannelsAndCoverAvailability.cs#L13-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleExpandMigration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleCoverBackfillTest -->
<a id='snippet-brindleCoverBackfillTest'></a>
```cs
[Test]
public async Task ACoverRetiredBeforeThereWereThreeAnswersIsStillRetired()
{
    // Back to the release before, where a cover was retired or it was not, and forward again:
    // the new column has to say for every row what the old one said.
    await using var database = await TestDatabase.Build("Availability");
    var options = new DbContextOptionsBuilder<ClaimsContext>();
    options.UseBrindle(database.ConnectionString);
    await using var context = new ClaimsContext(options.Options);
    var migrator = context.GetService<IMigrator>();

    await Back(context, migrator, "MonthEndFreeze");
    var retired = await Count(context, $"SELECT COUNT(*) AS [Value] FROM [CoverTypes] WHERE [Retired] = 1");

    await migrator.MigrateAsync();

    await Assert.That(retired).IsGreaterThan(0);
    await Assert.That(await Count(context, $"SELECT COUNT(*) AS [Value] FROM [CoverTypes] WHERE [Availability] = 2")).IsEqualTo(retired);
    await Assert.That(await Count(context, $"SELECT COUNT(*) AS [Value] FROM [CoverTypes] WHERE [Retired] = 0 AND [Availability] <> 0")).IsEqualTo(0);

    // And every claim there already was arrived by phone, which is how they all did.
    await Assert.That(await Count(context, $"SELECT COUNT(*) AS [Value] FROM [Claims] WHERE [Channel] <> 0")).IsEqualTo(0);
}
```
<sup><a href='/showcase/Brindle.Tests/Database/MigrationTests.cs#L90-L114' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCoverBackfillTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**Migrate**, in v3. While v2 rolled out, a v1 node could still write a row its own way. v3's migrator settles those, at a moment when no v1 node is left:

<!-- snippet: brindleMigrateStep -->
<a id='snippet-brindleMigrateStep'></a>
```cs
/// <inheritdoc />
protected override void Up(MigrationBuilder migrationBuilder) =>
    // While the release before rolled out, a node of the one before that could still write a
    // cover: Retired filled, Availability left at its default. No such node is left by the
    // time this runs, so this is the last time the two columns can disagree.
    migrationBuilder.Sql("update CoverTypes set Availability = 2 where Retired = 1 and Availability = 0");

// Retired and DefaultExcess are not dropped here. The nodes of the release before are still
// running when this does, and they read both. The drop is the next release's.
```
<sup><a href='/showcase/Brindle.Database/Migrations/20261226003500_CoverAvailabilitySettled.cs#L14-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMigrateStep' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`MigrationTests.ACoverRetiredByAnOlderNodeMidRollIsSettledByTheReleaseAfter` plays that out: back to the expand step, a row written the old way, forward again.

**Contract**, in the release after v3, which is not made: the old columns are dropped once no v2 node maps them.

Nobody has to remember the rule. `tables.json` is what a release's nodes map, and the release after is held to it:

<!-- snippet: brindleRollingGate -->
<a id='snippet-brindleRollingGate'></a>
```cs
[Test]
public async Task TheReleaseBeforeCanRunOnThisDatabase()
{
    var app = await SharedApp.Instance;
    await using var data = app.NewContext();

    // The first release has none before it, and is held to itself.
    var release = Math.Max(Releases.Current - 1, 1);
    var before = JsonSerializer.Deserialize<List<Table>>(Releases.Read(release, "tables.json"), Releases.Indented)!;
    var now = await Tables.InDatabase(data);
    var problems = new List<string>();

    foreach (var table in before)
    {
        if (!now.TryGetValue(table.Name, out var columns))
        {
            problems.Add($"{table.Name} is gone, and v{release} reads it");
            continue;
        }

        foreach (var column in table.Columns)
        {
            if (!columns.TryGetValue(column.Name, out var found))
            {
                problems.Add($"{table.Name}.{column.Name} is gone, and v{release} reads it");
            }
            else if (!table.View && found.Type != column.Type)
            {
                problems.Add($"{table.Name}.{column.Name} was {column.Type} and is {found.Type}");
            }
        }

        // A column the release before has never heard of is one it leaves out of every insert.
        var mapped = table.Columns.Select(_ => _.Name).ToHashSet();
        problems.AddRange(
            columns
                .Values
                .Where(_ => !table.View && !mapped.Contains(_.Name) && !_.Fills)
                .Select(_ => $"{table.Name}.{_.Name} is new, required and has no default: v{release} cannot insert"));
    }

    await Assert.That(string.Join(Environment.NewLine, problems)).IsEqualTo("");
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ReleaseTests.cs#L123-L167' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRollingGate' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Dropping `Retired` in v3 fails this test with `CoverTypes.Retired is gone, and v2 reads it`. So does adding a required column with no default.

[Database](database.md#changing-the-schema) has the mechanics of a migration, and of one that fills rows in.


### 8. A mixed fleet

Mid-deployment there are two releases of node behind one gateway, and a request lands on either. Which combinations work decides the order.

**An older client on a newer node** is every scenario above, and the gate holds it.

**A newer client on an older node** does not work:

<!-- snippet: brindleMixedFleetTest -->
<a id='snippet-brindleMixedFleetTest'></a>
```cs
[Test]
public async Task AClientNewerThanTheNodeItReachesIsRefused()
{
    // Mid-deployment, with the client published first: a request from the release after this
    // one, landing on a node that has not been replaced yet. It asks for a member this node has
    // never heard of, and carries a stamp this node does not know.
    var app = await scenarios.Value;
    var desk = await app.As("priya");
    var ahead = Old(desk.Query.Claim.Select(_ => new {_.Number, _.Channel}), ("\"Channel\"", "\"Urgency\""));
    ahead["stamp"] = "a-release-not-out-yet";

    using var response = await desk.Http.PostAsync(ApiHost.QueryRoute, Json(ahead));
    var refusal = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    // Refused, and coded as a stale client: all the node can tell is that the stamps differ,
    // so the person is offered a reload that changes nothing. Which is why the nodes are
    // replaced first and the client is published last.
    await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    await Assert.That(refusal["code"]!.GetValue<string>()).IsEqualTo(nameof(ScryErrorCode.StaleClient));

    // A command is the same: a property the node's class does not have is refused, not skipped.
    var lodge = Corpus
        .Read(Releases.Read(Releases.Current, "requests.json"))
        .Single(_ => _.Name == "Lodge a claim");
    lodge.Request!["payload"]!["urgency"] = "High";
    await Assert.That(await Corpus.Replay(desk, lodge)).IsNotNull();
}
```
<sup><a href='/showcase/Brindle.Tests/Contracts/ContractScenarioTests.cs#L202-L230' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMixedFleetTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The node cannot tell a client ahead of it from one behind. It sees a stamp that is not its own and a member it does not have, and says "stale client". The person is offered a reload that changes nothing.

So the client goes last: see [the order of a deployment](#the-order-of-a-deployment).

Two things nodes of different releases share need no care, because they are not the contract's: a paging cursor is sealed with a key every node is given ([Architecture](architecture.md)), and a sign-in cookie is read with keys kept in the database.


### 9. The portal

The customer portal is TypeScript, generated from a description file and not from the model's DLL, and a customer's browser may hold a copy of it for days. Three things follow.

**Its requests are in the gate.** `portal.json` is the portal's own snapshot of what it sends, copied into the release, and replayed with the rest.

**A removal is a type error.** The portal's model is generated again from the new description on every build, and a member that has gone is a property that does not exist. `npm run check` fails before anything is deployed.

**The same check runs backwards.** [`test/contract.test.ts`](../brindle-portal/test/contract.test.ts) generates a model from every release's `description.json` and type-checks the portal's source against each. The result is a snapshot, [`test/contract.json`](../brindle-portal/test/contract.json):

```json
{
  "v1": [
    "src/format.ts:145: Object literal may only specify known properties, and 'AssessorReport' does not exist in type ...",
    "src/queries.ts:113: Property 'visitOn' does not exist on type 'RepairJobQuery'."
  ],
  "v2": [],
  "v3": []
}
```

Read it as: today's portal could be served by a v2 or a v3 node, and not by a v1 node, for these two reasons. Both are the renames of [scenario 2](#2-renaming), seen from the other side: the server takes the old names, and a new client does not send them. An entry appearing under the release before the one being built is [scenario 8](#8-a-mixed-fleet) about to happen, said at build time.

[The customer portal](portal.md#the-contract-arrives-as-a-file) has how the description reaches its build.


### 10. Upgrading Scry

A new version of the library is a change to the contract's machinery, not to the model. Three things can move.

**The wire format.** Every request carries the format's version. A server takes every version up to its own and refuses a newer one whole, so servers are upgraded before clients, which is the order a deployment already has.

`ContractScenarioTests.ARequestInAWireFormatNewerThanTheServersIsRefusedWhole` sends one.

**What the server makes of an old request.** This is what the gate is for. The corpora in `contracts/` are requests as bytes, written by the library version of their day, and replaying them against a server built on the new version is the test that deployed clients are still answered. The showcase's workflow runs on a change under `src/` for that reason.

One thing about an old request the gate does not ask is how its address was written. A corpus holds the request and not the URL it was carried in, and a replay writes the URL as the library of today does. A version that reads addresses differently refuses an older client's with a `400`, and its release notes are where to look for that.

**The description and the stamp.** `description.json` is approved, so a library version that describes the same model differently shows as a diff to the release being built: a new field is a line added, and a change to how the stamp is made is a new `schemaStamp` with nothing else moved. The second means every deployed client reports itself stale once, after the upgrade, and is otherwise unaffected. It is better known beforehand than found from a banner.

The migrator makes the tables Scry's stores keep (the mailbox, the record), so it runs first here too. The TypeScript client and `scry-describe` are versioned with the library and move with it.


## The order of a deployment

1. **The migrator.** It changes the database in ways the running release can live with ([scenario 7](#7-the-database-under-a-rolling-deployment)), and makes anything the new release's stores need.
1. **The worker.** A new worker reads messages under their old names and their new ([scenario 6](#6-work-in-flight-across-a-deployment)); an old worker does not know a new name. So it is replaced before any node that could send one.
1. **The API nodes**, one at a time. Each new node answers old clients ([the gate](#the-gate)).
1. **The audit host.** It reads the record and answers no query, so its place matters least.
1. **The gateway**, which serves the staff app and the portal. Replacing it is publishing the new clients, and by now every node behind it is new ([scenario 8](#8-a-mixed-fleet)).

A page already open keeps the old client until it is reloaded, which is what the banner is for.

To take a deployment back, go in the reverse order, and only as far as the migrator: a migration that followed the rule above does not need undoing for the release before to run.


## What else moves with the contract

A change to the model is rarely the contract's alone. The same change usually needs:

| Also | Held by |
| --- | --- |
| A migration | `MigrationTests.EveryModelChangeHasAMigration`. See [Database](database.md#changing-the-schema) |
| The release's files | `ReleaseTests`, which fails until `contracts/v{n}` is accepted |
| A policy, where the new source is about a person or a claim | Nothing automatic: a source with no policy is open to everyone who has signed in. Add it to `RowPolicyTests`, whose snapshot counts each source as each persona |
| A decision about the record, for a new source | The host: a node refuses to start until the source is given a key, said to have none, or left out of the record. `ServicePromise` is left out |
| The named queries that read it | The compiler: `Brindle.Client` is generated again from the new model on the next build |
| The bus's name for a renamed command class | `ContractScenarioTests.AMessageQueuedUnderAClasssOldNameIsStillRead`, once somebody has written the alias. Nothing fails without it but a message in production |
| A name that now clashes | The compiler: a generated enum is in every file that imports `Scry.Generated`. `Channel` met `System.Threading.Channels.Channel` in the operations tool |
