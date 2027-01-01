# Performance

What Brindle does to be quick, how each of those is held in place, and how to measure it.

Three kinds of statement are made here, and they are kept apart. A **count** is the same on every machine: how many requests a page sends, how many commands the database is sent to answer them, how many bytes a first visit downloads. Counts are tests, and a change that moves one is a failed test. A **timing** belongs to one machine on one day, so timings are benchmarks, run on purpose and written down with the machine they came from. A **setting** is a choice with a reason, and the reason is beside it in the code.


## What a page costs

Every page of the staff app is one round trip, and some hold a query open after it. That is the largest single thing done for speed here, and it was done by writing each page's queries as one batch ([Queries](queries.md)). Come back to, a page that nothing has changed is one `304`. What stops it drifting is a test that counts:

<!-- snippet: brindleBudgets -->
<a id='snippet-brindleBudgets'></a>
```cs
[Test]
public async Task WhatEachPageCosts()
{
    // A server of its own: the commands are counted by database, and nobody else is to be
    // asking this one anything. It keeps what it reads of the freeze throughout, and not for a
    // second: whether that ran out between two questions is the machine's doing and not a page's.
    await using var app = Stories.Remember(
        await BrindleApp.Start("Budgets", _ => _["Brindle:FreezeKeptFor"] = "01:00:00"));
    var lines = new List<string>();
    foreach (var login in new[] {"priya", "marcus"})
    {
        // The same person at two browsers. The first asks everything before it is counted: the
        // first time a server is asked anything it also reads what it then keeps.
        var before = await app.As(login, new());
        var desk = await app.As(login, new());
        var claim = Stories.Kitchen(app);
        var start = await before.Scry.StartBoard(before.Query, new());

        lines.Add($"As {login}");
        await Page("The workboard's top", _ => _.Scry.StartBoard(_.Query, new()));
        await Page("The workboard's next page", _ => _.Query.MoreOfBoard(new(), start.Page.Cursor!));
        await Page("A claim's file, every part", _ => _.Scry.ReadClaimFile(_.Query, claim, ClaimParts.All));
        await Page("The dashboard", _ => _.Scry.ReadDashboard(_.Query, Seed.ReferenceTime));
        await Page("The regions", _ => new ReferenceData(_.Query).Regions());
        await Cost("A note added", _ => _.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Called the customer back."}));

        async Task Page(string what, Func<Desk, Task> ask)
        {
            await ask(before);
            await Cost(what, ask);
            await Cost("  come back to, with nothing changed", ask);
        }

        async Task Cost(string what, Func<Desk, Task> ask)
        {
            desk.Traffic.Clear();
            var sent = app.Statements().Count;
            await ask(desk);
            var requests = desk.Traffic.Requests;
            var queries = requests.Sum(_ => _.Batch.Count == 0 ? 1 : _.Batch.Count);
            var statuses = string.Join(" and ", desk.Traffic.Statuses.Order());
            lines.Add($"  {what}: {statuses} for {queries} asked, {app.Statements().Count - sent} to the database");
        }
    }

    await Verify(string.Join('\n', lines));
}
```
<sup><a href='/showcase/Brindle.Tests/Api/BudgetTests.cs#L10-L58' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBudgets' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Its snapshot is the budget. For each page: the status each request was answered with, the queries in them, and the commands the database was sent, the first time it is opened and the next.

<!-- snippet: BudgetTests.WhatEachPageCosts.verified.txt -->
<a id='snippet-BudgetTests.WhatEachPageCosts.verified.txt'></a>
```txt
As priya
  The workboard's top: 200 for 2 asked, 3 to the database
    come back to, with nothing changed: 304 for 2 asked, 1 to the database
  The workboard's next page: 200 for 1 asked, 2 to the database
    come back to, with nothing changed: 304 for 1 asked, 1 to the database
  A claim's file, every part: 200 and 200 for 12 asked, 14 to the database
    come back to, with nothing changed: 200 and 304 for 12 asked, 3 to the database
  The dashboard: 200 for 10 asked, 10 to the database
    come back to, with nothing changed: 304 for 10 asked, 1 to the database
  The regions: 200 for 1 asked, 2 to the database
    come back to, with nothing changed: 304 for 1 asked, 1 to the database
  A note added: 200 for 1 asked, 3 to the database
As marcus
  The workboard's top: 200 for 2 asked, 3 to the database
    come back to, with nothing changed: 304 for 2 asked, 1 to the database
  The workboard's next page: 200 for 1 asked, 2 to the database
    come back to, with nothing changed: 304 for 1 asked, 1 to the database
  A claim's file, every part: 200 and 200 for 12 asked, 14 to the database
    come back to, with nothing changed: 200 and 304 for 12 asked, 3 to the database
  The dashboard: 200 for 10 asked, 10 to the database
    come back to, with nothing changed: 304 for 10 asked, 1 to the database
  The regions: 200 for 1 asked, 2 to the database
    come back to, with nothing changed: 304 for 1 asked, 1 to the database
  A note added: 200 for 1 asked, 3 to the database
```
<sup><a href='/showcase/Brindle.Tests/Api/BudgetTests.WhatEachPageCosts.verified.txt#L1-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-BudgetTests.WhatEachPageCosts.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Read down it:

- **A batch costs the database one command for each query in it**, and the browser one request. Without the batch the workboard's top would be two requests, and the dashboard ten.
- **What is asked costs one command more than its rows**: the read of where the database's log ends, which is what lets the next asking be answered `304`.
- **Asked again with nothing changed, that read is the whole cost.** One command, no rows, and a response with no body, whether what was asked was one query or ten.
- **The dashboard is ten queries and nine commands**, and the one more. The tenth query reads the catastrophe feed, which is in no table.
- **A claim is two requests.** Eleven queries go as one and can be kept. The twelfth reads the value [no cache may keep](queries.md#one-value-asked-for-apart), so it is two commands each time, for everyone who opens a claim.
- **A command is three**: one asking whether the row it is aimed at is a row its caller may read, a savepoint, and the write. The transaction around them begins and commits without a command of its own.
- **One read is left out**: whether the desk is [frozen](commands.md), which a node reads at most once a second whoever is asking. The test has its server keep that answer for an hour (`Brindle:FreezeKeptFor`), since otherwise a page would be charged for it or not by how busy the machine was.

The commands are counted by listening to the SQL client itself, so the count includes whatever anything in the process sent to that server's database, and not only what EF Core was asked for:

<!-- snippet: brindleStatements -->
<a id='snippet-brindleStatements'></a>
```cs
public sealed class Statements :
    IObserver<DiagnosticListener>,
    IObserver<KeyValuePair<string, object?>>
{
    static readonly ConcurrentDictionary<string, ConcurrentQueue<string>> sent = new(StringComparer.OrdinalIgnoreCase);

    static readonly Statements listening = new();

    static int started;

    /// <summary>Starts listening, once, however often it is asked.</summary>
    public static void Listen()
    {
        if (Interlocked.Exchange(ref started, 1) == 0)
        {
            DiagnosticListener.AllListeners.Subscribe(listening);
        }
    }

    /// <summary>The text of each command sent to that database so far, in order.</summary>
    public static IReadOnlyList<string> To(string database) =>
        sent.TryGetValue(database, out var commands) ? [.. commands] : [];

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "SqlClientDiagnosticListener")
        {
            listener.Subscribe(this);
        }
    }

    public void OnNext(KeyValuePair<string, object?> written)
    {
        if (written.Key != "Microsoft.Data.SqlClient.WriteCommandBefore" ||
            written.Value?.GetType().GetProperty("Command")?.GetValue(written.Value) is not SqlCommand {Connection: { } connection} command)
        {
            return;
        }

        sent.GetOrAdd(connection.Database, _ => new()).Enqueue(command.CommandText);
    }
```
<sup><a href='/showcase/Brindle.Tests/Setup/Statements.cs#L10-L52' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleStatements' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## In the database

**An index for every order a list is paged in, and for every predicate a row policy adds.** A keyset page is a seek to the row the last page ended on, which is only a seek where an index has that order. An adjuster's row policy adds `RegionId = @region` to every query of the claims, so the board's index for them leads with the region. `Brindle.Model/ClaimsContext.cs` has each index with the list it is for.

| Index | What reads it |
|---|---|
| `Claims (DueAt, Id)` with `Archived` and `Status` | The workboard for staff who read every region: its order and its cursor |
| `Claims (RegionId, Status, DueAt, Id)` with `Archived` | An adjuster's workboard |
| `Claims (Status, RegionId)` with what the figures add up | The dashboard's counts and sums over the open claims, and the workload view |
| `Claims (Id)` with `Archived` and `RegionId` | A note, a payment or a document asking whether its claim is one its caller may read |
| `Claims (AdjusterId, Status)` | An adjuster's own list |
| `Claims (LodgedAt, Id)` descending | History, newest first |
| `ClaimNotes`, `ClaimDocuments`, `Payments (ClaimId, …)` | Each part of a claim's file, in the order it is listed |
| `ClaimNotes (WrittenAt)`, `Payments (ProposedAt)` | The dashboard's feed of the newest of each, over every claim |
| `RepairJobs (SupplierId, Status)` | A repair firm's row policy, which is a test for a job of theirs on the claim |

**An index can hold what a figure reads, so that the figure never opens a claim.** Four of these were added, and the two for the board widened, after [the first timing](#what-the-first-run-found) showed where the time went. Most of them carry columns beside their key: a count of the open claims by type of loss reads the status, the region and the type of loss, and a claim's whole row is several times that. The second `Claims` index is the table's own key again with two columns beside it, which looks like a mistake and is not: every query of a note or a payment joins to its claim for the archive filter and the row policy, and that join now reads a tenth of the pages.

**A paged order is never null and never masked.** The server will not resume from a cursor over a member that can be either, and falls back to counting rows off from the top. `Claim.DueAt` is required for that reason ([Database](database.md#a-change-that-needs-the-rows-filled-in)).

**Contexts are pooled.** A request is handed a context another request has finished with:

<!-- snippet: brindleUseBrindle -->
<a id='snippet-brindleUseBrindle'></a>
```cs
public static DbContextOptionsBuilder UseBrindle(this DbContextOptionsBuilder builder, string connectionString) =>
    builder.UseSqlServer(
        connectionString,
        _ => _.MigrationsAssembly(typeof(BrindleDatabase).Assembly.GetName().Name));
```
<sup><a href='/showcase/Brindle.Database/BrindleDatabase.cs#L35-L40' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleUseBrindle' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`AddDbContextPool` in `BrindleServer.AddBrindle` is the whole of it. It is safe here because the context holds nothing but its options: who is asking is in the request's own scope, never in the context.

**No compiled model.** EF Core can write a model out as code so that a host does not build it at startup. It refuses a model with a query filter, and Brindle's archive is one ([Queries](queries.md)). The filter is worth more than the startup time, which is paid once for each process.

**Statistics are made before anything is asked.** A database seeded after its tables were created has statistics that describe empty tables, and plans chosen for empty tables. The tests' template and the benchmarks' database both run `sp_createstats` and `sp_updatestats` after seeding; a production database does the same for itself in its first minutes. [Tests](scenario-tests.md#the-database) has what it cost before this was done.


## On the wire

**Answers are compressed.** Rows are JSON with the same member names on every one:

<!-- snippet: brindleCompression -->
<a id='snippet-brindleCompression'></a>
```cs
public static IHostApplicationBuilder AddBrindleCompression(this IHostApplicationBuilder builder)
{
    builder.Services.AddResponseCompression(
        _ =>
        {
            // The node is reached over TLS in some deployments and behind a gateway that ends it
            // in others, and compresses in both. What makes that safe is in the sign-in: the
            // cookie is SameSite=Strict, so a page on another site cannot have a visitor's
            // browser ask in their name, which the attack on compressed secrets needs.
            _.EnableForHttps = true;
            _.Providers.Add<BrotliCompressionProvider>();
            _.Providers.Add<GzipCompressionProvider>();

            // An answer with a picture in it, and an export's rows as they are written. An event
            // stream is in neither list: Scry marks each one as not to be encoded, since an
            // event held back to be compressed with the next is an event that arrives late.
            _.MimeTypes = [.. ResponseCompressionDefaults.MimeTypes, ScryBinary.ContentType, ScryStream.ContentType];
        });

    // The quick setting of each. An answer is made once and read once, so the time spent
    // making it smaller is paid on every request and the best setting never earns it back.
    builder.Services.Configure<BrotliCompressionProviderOptions>(_ => _.Level = CompressionLevel.Fastest);
    builder.Services.Configure<GzipCompressionProviderOptions>(_ => _.Level = CompressionLevel.Fastest);
    return builder;
}
```
<sup><a href='/showcase/Brindle.Server/Compression.cs#L9-L35' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCompression' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Three choices in it:

- **Brotli at its quickest setting.** An answer is made once and read once, so a slower, smaller setting is paid for on every request and never earns it back.
- **Event streams are left alone.** Scry marks a held query's response as not to be encoded, because an event kept back to be compressed with the next one arrives late.
- **It is on over HTTPS**, which ASP.NET Core leaves off by default. Compressing a response that holds a secret beside text an attacker chose lets the size of the response leak the secret, a byte at a time, to anyone who can make the victim's browser send requests. The sign-in cookie is `SameSite=Strict`, so a page on another site cannot make a visitor's browser ask Brindle anything in their name. A deployment that relaxed the cookie would have to turn this off.

<!-- snippet: brindleCompressedAnswer -->
<a id='snippet-brindleCompressedAnswer'></a>
```cs
[Test]
public async Task AnAnswerIsSentCompressedToAClientThatCanReadItSo()
{
    // Asked twice, as a browser asks and as a client that names no encoding does. The handler
    // under these clients decompresses nothing, so what is counted is what crossed the wire.
    var cookies = new CookieContainer();
    var desk = await Topology.As("marcus", Topology.Url, cookies);
    var asked = desk.Query.OpenClaims().Take(100).ToScryRequest();
    using var client = Topology.Client(Topology.Url, cookies);

    using var plain = await Ask(client, Routes.Query, asked, encoding: null);
    using var smaller = await Ask(client, Routes.Query, asked, encoding: "br");
    var whole = (await plain.Content.ReadAsByteArrayAsync()).Length;
    var sent = (await smaller.Content.ReadAsByteArrayAsync()).Length;

    await Assert.That(plain.Content.Headers.ContentEncoding).IsEmpty();
    await Assert.That(smaller.Content.Headers.ContentEncoding).IsEquivalentTo(["br"]);
    await Assert.That(sent * 3).IsLessThan(whole);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/GatewayTests.cs#L50-L70' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCompressedAnswer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**What is asked again is answered `304`.** `UseDeltaFreshness` gives every answer to a query, or to a page's batch of them, a tag made from where the database's log ends. A page come back to is confirmed and not sent, and reference data is asked for once for each visit to the app and confirmed after that ([Queries](queries.md#once-changed)). The cost of being wrong is nil: any write at all moves the tag.

**The staff app's files are sent once.** The build gives each file a name with a hash of its contents in it, and a compressed copy. The gateway serves them as the build described them:

<!-- snippet: brindleStaticAssets -->
<a id='snippet-brindleStaticAssets'></a>
```cs
[Test]
public async Task AFileNamedForItsContentsIsKeptForGoodAndAnyOtherIsCheckedByItsTag()
{
    using var client = Topology.Client(Topology.Url, new());

    // The app's own assembly, under the name the build gave this version of it.
    var named = Builds
        .Assets("Brindle.Gateway")
        .First(_ => Regex.IsMatch(_, @"^_framework/Brindle\.Web\.[a-z0-9]+\.wasm$"));
    using var request = new HttpRequestMessage(HttpMethod.Get, named);
    request.Headers.AcceptEncoding.ParseAdd("gzip");
    using var assembly = await client.SendAsync(request);

    await Assert.That(assembly.StatusCode).IsEqualTo(HttpStatusCode.OK);
    await Assert.That(assembly.Headers.CacheControl!.ToString()).Contains("immutable");
    await Assert.That(assembly.Content.Headers.ContentEncoding).IsEquivalentTo(["gzip"]);

    // The stylesheet keeps its name from one version to the next, so a browser asks each time
    // and is told, by the tag it was given, that the copy it holds is the one.
    using var first = await client.GetAsync("css/app.css");
    using var again = new HttpRequestMessage(HttpMethod.Get, "css/app.css");
    again.Headers.IfNoneMatch.Add(first.Headers.ETag!);
    using var second = await client.SendAsync(again);

    await Assert.That(first.Headers.CacheControl!.NoCache).IsTrue();
    await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/GatewayTests.cs#L100-L128' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleStaticAssets' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A file named for its contents is `immutable` for a year. One that keeps its name (`index.html`, the stylesheet) is asked for every time and answered `304` by its tag. None is compressed while a browser waits: the Brotli copy was made by the publish. The customer portal's files get the same treatment from Vite's hashed names ([The customer portal](portal.md)).

**Previews travel as bytes.** A thumbnail in a list of documents is a `[BinaryTransfer]` member, sent in a part of its own beside the JSON and not as base64 inside it, which would be a third larger and would have to be parsed as text ([Queries](queries.md)).

**An export is streamed.** Rows are written as they are read and the client reads them as they arrive, so neither side holds the whole export ([The operations tool](cli.md)).


## What a first visit downloads

The staff app is WebAssembly, so the first visit downloads the .NET runtime and the app. `download-size.ps1` publishes the gateway as a deployment does and adds up what a browser is sent, each file in its Brotli form:

```powershell
pwsh showcase/download-size.ps1
```

A first visit is 88 files and 2,954 KiB, of 8,681 KiB before compression. The limit is 3,150. The largest of them:

| File | KiB sent | KiB whole |
|---|---:|---:|
| `System.Private.CoreLib.wasm` | 620 | 2,073 |
| `dotnet.native.wasm`, the runtime | 425 | 1,264 |
| `Scry.Wire.wasm` | 286 | 617 |
| `Scry.Client.wasm` | 207 | 462 |
| `System.Text.Json.wasm` | 152 | 473 |
| `System.Linq.Expressions.wasm` | 112 | 355 |
| `Microsoft.AspNetCore.Components.wasm` | 104 | 295 |
| `Brindle.Web.wasm`, the app | 82 | 281 |
| `System.Net.Http.wasm` | 67 | 179 |
| `Brindle.Client.wasm`, the generated types and the queries | 53 | 188 |

The app and its queries are 135 KiB of it. Scry's two assemblies are 493 KiB. Both are marked trimmable, so the publish leaves out what Brindle never calls: that took 34 KiB off them, more than half of it from the client. The wire assembly gives up little, because its serialization is generated code that names every operator and node, and a trimmer keeps what is named. Another 20 KiB is what compresses a page's batch into an address, `System.IO.Compression` and the part of zlib that deflates: paid once, for a page that is [a `304`](queries.md#once-changed) when it is come back to.

The app says as much itself, at the foot of its rail: its version, the memory it holds and the size of its download. The browser adds up the last from what it fetched, so it is the size of the app being looked at, and a gateway run from a build says five times as much, since nothing there is trimmed. The memory is read again every two seconds. Its first figure is what .NET holds now, and its second is the most WebAssembly has taken from the browser, which is never handed back: about 5 MB and 70 MB once the workboard is open.

What trimming removes, a build never shows: the tests of a build run the assemblies whole. So the integration suite can be pointed at the gateway this script published, and then drives the staff app as a deployment serves it:

```powershell
$env:BRINDLE_GATEWAY = "$PWD/showcase/artifacts/gateway/Brindle.Gateway.dll"
dotnet test --project showcase/Brindle.IntegrationTests
```

CI does both, one after the other, in a job of their own beside the one that runs the suites over the build.

It fails past a limit written at its top. Raise the limit in the commit that needs the bytes, and say there what they bought. Four things keep the figure where it is:

- **Trimming**, which the publish does by default: the framework code nothing reaches is left out.
- **No language data and no time zones.** `InvariantGlobalization` and `InvariantTimezone` leave both out, and link the runtime again without the code that reads them, which is most of what they come to: 645 KiB for the first and 56 for the second. The app needs neither, since it writes every number and date one way whoever is reading, and every time in UTC. The cost is that the relink needs the `wasm-tools` workload, and that the debug sidecar's times are UTC too.
- **Icons are inline SVG, written into the app at build time.** `IconifyBundle` is referenced for its build alone (`IncludeAssets="build;buildtransitive"`), so its generator writes the forty-odd icons the code names into `Brindle.Web` and no icon assembly is downloaded. Referenced the ordinary way, the pack's assembly came too, with every icon of the set in it: 136 KiB of a first visit. The cost is that the `<Iconify>` component is not there, and an icon is written `@Lucide.Flame.Draw(16)`, a method of the app's own that marks it as decoration for a screen reader.
- **No JavaScript framework.** `wwwroot/js/brindle.js` is one small file, which saves a download and reads the figures at the foot of the rail. What [starts the app](#when-a-download-fails) is the one script of any size, and came to 21 KiB with all that goes with it.

The app's assemblies are not loaded lazily. Every page uses the same generated query types and the same Scry client, which is most of what is not the runtime, so there is no large part of the download that only a rarely opened page needs.


## Before the downloads start

Before any of those files is asked for, a browser has scripts to fetch, and each is asked for by the one before: `dotnet.js`, which names the files, and then BlazorBoot's module, which the runtime waits for. The two halves of the runtime itself are asked for only then, beside the files. So the page comes with a `Link` header that names all four, and a browser fetches them while it fetches the page's own scripts. They are named as modules (`modulepreload`), since each is imported: Firefox does not give an import what it preloaded as a plain script, and asks for the file a second time. In Chromium the first `.wasm` file is then asked for in the third round trip: one for the page, one for every script, and then the app.

<!-- snippet: brindlePreloads -->
<a id='snippet-brindlePreloads'></a>
```cs
/// <summary>
/// Answers every address left over with the app, which then shows the page the address is for.
/// </summary>
public static void MapStaffApp(this WebApplication app)
{
    // Made at the first request, by when every endpoint has been mapped, and then kept: the files
    // are this build's for as long as the gateway runs.
    var preloads = new Lazy<string>(() => Preloads(app));

    app.MapFallbackToFile(
        "index.html",
        new StaticFileOptions
        {
            OnPrepareResponse = _ =>
            {
                var headers = _.Context.Response.Headers;
                headers.Link = preloads.Value;

                // Asked about every time, since the header names this build's files: a page kept
                // from the last one would fetch files the app no longer imports.
                headers.CacheControl = "no-cache";
            }
        });
}

/// <summary>
/// The scripts of the runtime that every start imports, as a <c>Link</c> header. Each is otherwise
/// asked for only once the one before it has arrived and run.
/// </summary>
static string Preloads(IEndpointRouteBuilder app)
{
    // The build says which they are, in what it wrote about each file: the SDK marks the first,
    // and BlazorBoot the rest.
    var links = app.DataSources
        .SelectMany(_ => _.Endpoints)
        .Select(_ => _.Metadata.GetMetadata<StaticAssetDescriptor>())
        .OfType<StaticAssetDescriptor>()
        // A file has an endpoint for each form it is compressed in.
        .DistinctBy(_ => _.Route)
        .Select(_ => (_.Route, Properties: _.Properties.ToDictionary(property => property.Name, property => property.Value)))
        .Where(_ => _.Properties.GetValueOrDefault("PreloadGroup") == "webassembly")
        .OrderBy(_ => int.Parse(_.Properties["PreloadOrder"]))
        // As modules, which every one of them is imported as. The build writes them down as plain
        // scripts, and Firefox keeps the two apart: it fetches one of those, does not give it to
        // the import, and asks for the file again.
        .Select(_ => $"</{_.Route}>; rel=modulepreload");
    return string.Join(", ", links);
}
```
<sup><a href='/showcase/Brindle.Gateway/StaffApp.cs#L11-L60' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePreloads' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The names are read from what the build wrote about its own files, since three of the four have a hash of their contents in them. The .NET SDK marks `dotnet.js` there to be preloaded, and [BlazorBoot](https://github.com/SimonCropp/BlazorBoot#preloading) marks the other three. The same build can write them into a page as links, beside an import map, which is how an app with no server of its own has them. The gateway's [content policy](security.md) refuses the import map, since it is a script with no file.

The `.wasm` files are not in the header. BlazorBoot downloads those itself, which is how it can try one again and say how far they have got.

`GatewayTests.ThePageSaysWhatTheAppIsAboutToImport` holds the gateway to the header, and `StartTests.TheRuntimeIsAskedForBeforeTheAppIsStarted` a browser to using it: each script is asked for before anything has started the app, and once.


## When a download fails

Eighty files is eighty chances for a connection to drop, or for a deployment to be half done. The runtime tries a file three times in a tenth of a second and then stops, with the page still saying that it is opening. So the app is started by [BlazorBoot](https://github.com/SimonCropp/BlazorBoot), which tries again after a quarter of a second, a second and three seconds. Where an app still cannot start, the loading screen says why, with a link that opens an issue. Where the downloads take longer than a second, it says how far they have got. It also says which version it is opening, from a file the build writes, before any .NET is there to ask: a browser that kept the page from an earlier deployment is then plain to see.

BlazorBoot's own instructions start it from a script in the page. The gateway's [content policy](security.md) refuses one, so the start is a file here, `wwwroot/js/start.js`.

<!-- snippet: brindleStartTests -->
<a id='snippet-brindleStartTests'></a>
```cs
[Test]
public async Task ADownloadThatFailsIsTriedAgain()
{
    await using var context = await Browsers.Browser.NewContextAsync();
    var page = await context.NewPageAsync();

    // The runtime tries a file three times itself, within a tenth of a second, which a dropped
    // connection or a deployment half done outlasts.
    var attempts = 0;
    await page.RouteAsync(
        assembly,
        route => Interlocked.Increment(ref attempts) <= 3 ? route.AbortAsync() : route.ContinueAsync());

    await page.GotoAsync(Running.Url);

    await Assertions.Expect(page.Locator(".signin")).ToBeVisibleAsync(timeout: slow);
    await Assert.That(attempts).IsEqualTo(4);
}

[Test]
public async Task AnAppThatCannotStartSaysWhy()
{
    await using var context = await Browsers.Browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var refused = new ConcurrentQueue<string>();
    page.Console += (_, message) =>
    {
        if (message.Text.Contains("Content Security Policy", StringComparison.Ordinal))
        {
            refused.Enqueue(message.Text);
        }
    };
    await page.RouteAsync(assembly, route => route.AbortAsync());

    await page.GotoAsync($"{Running.Url}/claims/4321");

    // On the screen that was waiting, in place of a wait with no end.
    await Assertions.Expect(page.Locator(".blazor-boot-message")).ToHaveTextAsync("Brindle Claims could not start", timeout: slow);
    await Assertions.Expect(page.Locator(".blazor-boot-error")).ToContainTextAsync("Brindle.Web");
    await Assertions.Expect(page.Locator(".blazor-boot-spinner")).ToBeHiddenAsync();

    // And which version could not, which only the page can say with no app to ask.
    await Assertions.Expect(page.Locator(".blazor-boot-version")).ToHaveTextAsync(new Regex(@"^v\d+\.\d+\.\d+"));

    // An issue is public, so it names neither the server nor the claim that was being opened.
    var report = await page.Locator(".blazor-boot-report").GetAttributeAsync("href");
    await Assert.That(report!).StartsWith("https://github.com/WebScry/Scry/issues/new?title=Brindle+Claims+could+not+start");
    await Assert.That(report!).DoesNotContain(new Uri(Running.Url).Port.ToString());
    await Assert.That(report!).DoesNotContain("4321");

    // And all of it within the page's content policy.
    await Assert.That(refused).IsEmpty();
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/StartTests.cs#L16-L70' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleStartTests' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Timings

`Brindle.Benchmarks` measures the API as every host runs it, on a test server in the benchmark's process, over a LocalDB database seeded with two hundred thousand claims:

<!-- snippet: brindleBenchApp -->
<a id='snippet-brindleBenchApp'></a>
```cs
public static async Task<BenchApp> Start()
{
    // A database per size, on the machine's own LocalDB instance, kept between runs: seeding
    // the large one is minutes of work and is done once.
    var connection = $@"Server=(LocalDB)\MSSQLLocalDB;Database=BrindleBenchmarks{Size};Integrated Security=true;TrustServerCertificate=true";
    await Prepare(connection);

    var builder = WebApplication.CreateBuilder(
        new WebApplicationOptions
        {
            EnvironmentName = "Development"
        });
    builder.WebHost.UseTestServer();

    // Nothing is written while something is timed.
    builder.Logging.ClearProviders();
    builder.Configuration[$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = connection;
    builder.Configuration[Brindle.Server.BrindleRecord.StoreSetting] = nameof(Brindle.Server.RecordStore.Off);

    // The seed's moment, so that what is overdue is what the seed made overdue.
    builder.Configuration["Brindle:Clock"] = Seed.ReferenceTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    ApiHost.Configure(builder);

    var app = builder.Build();
    ApiHost.Map(app);
    await app.StartAsync();
    return new(app);
}
```
<sup><a href='/showcase/Brindle.Benchmarks/BenchApp.cs#L25-L54' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBenchApp' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

```powershell
dotnet run -c Release --project showcase/Brindle.Benchmarks -p:GeneratePackageOnBuild=false -- --seed
dotnet run -c Release --project showcase/Brindle.Benchmarks -p:GeneratePackageOnBuild=false -- --filter '*'
dotnet run -c Release --project showcase/Brindle.Benchmarks -p:GeneratePackageOnBuild=false -- --check
```

`--seed` makes the database, which is minutes of work the first time and nothing after. `--check` runs every benchmark once at the smallest seed and times nothing: it says whether each still runs, before an hour is given to measuring them.

<!-- snippet: brindleBenchCheck -->
<a id='snippet-brindleBenchCheck'></a>
```cs
// --check runs every benchmark once, at the smallest seed, and times nothing: it says whether each
// still runs, which is worth knowing before an hour is given to measuring them.
if (args.Contains("--check"))
{
    BenchApp.Size = SeedSize.Tests;
    foreach (var type in typeof(BenchApp).Assembly.GetTypes().Where(_ => _.GetMethods().Any(Measured)).OrderBy(_ => _.Name, StringComparer.Ordinal))
    {
        var benchmarks = Activator.CreateInstance(type)!;

        // The first value of each parameter: enough to run the method.
        foreach (var property in type.GetProperties())
        {
            if (property.GetCustomAttribute<ParamsAttribute>() is { } values)
            {
                property.SetValue(benchmarks, values.Values[0]);
            }
        }

        await Call(type.GetMethods().Single(_ => _.GetCustomAttribute<GlobalSetupAttribute>() is not null));
        foreach (var method in type.GetMethods().Where(Measured))
        {
            await Call(method);
            Console.WriteLine($"ran {type.Name}.{method.Name}");
        }

        await Call(type.GetMethods().Single(_ => _.GetCustomAttribute<GlobalCleanupAttribute>() is not null));

        async Task Call(MethodInfo method)
        {
            switch (method.Invoke(benchmarks, null))
            {
                case Task task:
                    await task;
                    break;
                case ValueTask task:
                    await task;
                    break;
            }
        }
    }

    return;

    static bool Measured(MethodInfo method) =>
        method.GetCustomAttribute<BenchmarkAttribute>() is not null;
}
```
<sup><a href='/showcase/Brindle.Benchmarks/Program.cs#L1-L48' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBenchCheck' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A test server has no socket. A figure here is the client writing a request, the server answering it, SQL Server doing what it was asked and the client reading the answer, and none of it is a network. The record of what is sent is off, because kept in memory it would grow with every answer of a run; what recording adds to an answer is measured by Scry's own `DisclosureBenchmarks` ([Performance](../../docs/performance.md) in the library's docs).

| Class | What it compares |
|---|---|
| `WorkboardBenchmarks` | The board's top; then a page 1, 40 and 400 pages down, reached by cursor and by skipping rows |
| `ClaimFileBenchmarks` | A claim's twelve queries as its page sends them, and one at a time |
| `DashboardBenchmarks` | The dashboard's batch for a supervisor, who reads every claim, and an adjuster, who reads a region's |
| `MaskBenchmarks` | One query of a masked member, by someone shown it and someone not |
| `FreshnessBenchmarks` | A query answered in full, and answered `304` |
| `CommandBenchmarks` | A command from send to outcome, in one transaction |

The one written out here is the board's, since it is the comparison an index and a cursor exist for:

<!-- snippet: brindleBenchBoard -->
<a id='snippet-brindleBenchBoard'></a>
```cs
[Config(typeof(BrindleConfig))]
public class WorkboardBenchmarks
{
    static readonly BoardFilter everything = new(Stage: Stage.All);

    BenchApp app = null!;
    BenchDesk desk = null!;
    string cursor = null!;

    /// <summary>How many pages down the board the two deep pages are.</summary>
    [Params(1, 40, 400)]
    public int PagesDown { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        app = await BenchApp.Start();
        desk = await app.As("marcus");

        // Walked once, a hundred rows at a time, to find where the page to be timed starts.
        var page = (await desk.Scry.StartBoard(desk.Query, everything, size: 100)).Page;
        var down = 100;
        while (down < PagesDown * WorkboardQueries.PageSize && page.HasMore)
        {
            page = await desk.Query.MoreOfBoard(everything, page.Cursor!, size: 100);
            down += 100;
        }

        cursor = page.Cursor!;
    }

    [GlobalCleanup]
    public ValueTask Cleanup() =>
        app.DisposeAsync();

    /// <summary>The first page and the count of the whole board, as one request.</summary>
    [Benchmark]
    public Task<BoardStart> Top() =>
        desk.Scry.StartBoard(desk.Query, everything);

    /// <summary>The page after a cursor.</summary>
    [Benchmark]
    public Task<ScryPage<WorkboardRow>> ByCursor() =>
        desk.Query.MoreOfBoard(everything, cursor);

    /// <summary>The same page, asked for by how many rows come before it.</summary>
    [Benchmark]
    public Task<List<WorkboardRow>> BySkipping() =>
        desk.Query
            .Board(everything)
            .Skip(PagesDown * WorkboardQueries.PageSize)
            .Take(WorkboardQueries.PageSize)
            .ToListAsync();
}
```
<sup><a href='/showcase/Brindle.Benchmarks/WorkboardBenchmarks.cs#L6-L61' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBenchBoard' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Figures

Taken on 26 December 2026 with nothing else running, on Windows 11 with an AMD Ryzen 9 5900X (12 cores), .NET 11.0.1 (x64, RyuJIT) and BenchmarkDotNet 0.16.0-preview.2, over the two hundred thousand claims. The database is LocalDB on the same machine. Each figure is the mean of fifteen iterations after five warm-up ones, and the whole run takes about six minutes.

| What is asked | Mean | Allocated |
|---|--:|--:|
| The board: its first page and the count of the whole board, as one request | 17.18 ms | 166 KB |
| The board: the page after a cursor, 1 page down | 5.11 ms | 178 KB |
| The board: the page after a cursor, 40 pages down | 5.21 ms | 178 KB |
| The board: the page after a cursor, 400 pages down | 6.02 ms | 178 KB |
| The board: the same page by skipping, 1 page down | 4.24 ms | 185 KB |
| The board: the same page by skipping, 40 pages down | 4.97 ms | 185 KB |
| The board: the same page by skipping, 400 pages down | 11.27 ms | 185 KB |
| A claim's file as one request | 3.34 ms | 765 KB |
| A claim's file as a request for each part | 5.40 ms | 1,228 KB |
| The dashboard, as a supervisor (every region) | 107.9 ms | 527 KB |
| The dashboard, as an adjuster (one region) | 52.8 ms | 552 KB |
| A hundred open claims, answered in full | 11.65 ms | 338 KB |
| The same hundred, told nothing changed | 0.34 ms | 188 KB |
| A hundred fraud scores, to someone shown them | 4.17 ms | 147 KB |
| A hundred fraud scores, to someone they are masked from | 4.14 ms | 146 KB |
| A note added to a claim | 0.59 ms | 77 KB |

The two for a claim's file were taken when the customer's national identifier was still one of the batch's eleven queries. It is now [asked for apart](queries.md#one-value-asked-for-apart), one short query more in each of the two.

What they say:

- **A cursor hardly cares how far down it is, and skipping does.** Four hundred pages down a cursor's page costs a millisecond more than one page down. Skipping is as quick near the top, costs twice the cursor's page at four hundred pages, and goes on growing with every row passed over.
- **The top of the board costs three pages,** because it also counts the whole board for the scrollbar: twelve of its seventeen milliseconds are the count.
- **One request for a claim's file is three fifths of the time of five,** in a process with no network. Over a real connection each request saved is also a round trip saved.
- **A `304` is over thirty times cheaper than the answer it stands for,** and the server's whole cost for it is reading the database's change marker.
- **A mask costs nothing that can be measured.** It is a `CASE` in a statement that was going to run anyway.
- **The dashboard is still the slow page,** at a tenth of a second for someone who reads every region. A third of that is the payments added up by stage, which joins every payment to its claim to ask whether the claim is archived.

These are one machine's figures and a developer's machine at that. Read them for their size and for how they compare with one another.


### What the first run found

The table above is the second one taken. The first, an hour before it on the same machine, had the dashboard at 554.8 ms for a supervisor and 312.9 ms for an adjuster, the top of the board at 61.0 ms, a hundred open claims at 108.5 ms and a hundred fraud scores at 45.8 ms. Nothing in the tests had said so, because at the tests' seed every one of those is a few milliseconds.

SQL Server keeps each statement's time and the pages it read in Query Store, which is on for a new database, so the run itself said where the time had gone. For the supervisor's dashboard:

| Statement | Time | Pages read | What it was doing |
|---|--:|--:|---|
| The newest notes and payments | 283 ms | 15,338 | Sorting every note and every payment to keep six of each |
| Payments by stage | 69 ms | 6,993 | Reading every claim's whole row to ask whether it is archived |
| The workload view | 49 ms | 5,210 | Reading every claim to count the open third of them |
| Six counts and sums over the open claims | 140 ms | about 5,200 each | The same, six times |

And for the board, 201,035 pages read to answer fifty rows. The board's index is in the order of its dates and held nothing else, the oldest dates belong to claims that are closed or archived, and the statement opened each of those claims in turn to find that it was not wanted. A page after a cursor never showed it, since a cursor starts past them.

Seven indexes answer all of it, in two migrations ([In the database](#in-the-database)): four of them new, and three that existed given the columns their readers ask for first. After them the newest notes and payments take under a millisecond for the supervisor, each count three or four, and the board's first page reads 519 pages.

One thing the second run could not make quick, and one it corrected:

- **Payments by stage is a join of every payment to its claim** and is as cheap as an index can make it. Making it cheaper means keeping the totals, which nothing here does.
- **The benchmark for a command left its notes behind.** The database is kept between runs, so each run added twenty-three thousand notes to one claim, every one of them newer than any the seed made. An adjuster of another region then read past all of them to find the six newest of their own, which was most of that adjuster's dashboard. The benchmark now takes its notes away when it ends, and a feed of the newest of anything is worth timing against a database where the newest are somebody else's.


## Under load

`brindle soak` signs in several callers and has each read the board, the dashboard and a claim, over and over, against a running deployment. It is the one measurement here that crosses real sockets, the gateway and two nodes ([The operations tool](cli.md#soak)). Run it against the whole app started locally ([Running locally](scenario-run-locally.md)):

```powershell
dotnet run --project showcase/Brindle.Cli -- soak --clients 16 --seconds 60 --as priya,marcus,dana,felix
```

Its test runs two rounds and reads no timing: it holds that the soak still works, and nothing about how fast.


## What is not done

- **No second-level cache of rows.** What a caller may read is decided for each caller in the database, and a cache of rows in front of that would have to repeat the decision or leak past it. The `304` does the same job from the other end: the answer is kept by the client that was entitled to it.
- **No cached row policy.** Scry can remember which rows a policy allowed. Every policy here is a comparison with a value carried in the sign-in (a region, a firm, a customer), which the database answers from an index. There is nothing slow to remember.
- **No read replica.** The change marker that says whether an answer still stands is read from the database that was written to, and a replica is behind it by design.
