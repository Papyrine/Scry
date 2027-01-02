# Sample

`/samples` contains a complete, runnable solution: `Scry.Samples.slnx`.

Each project here shows one thing in isolation. For the features working together in one application, with tests, several hosts and a deployment, see [Brindle Claims](/showcase/readme.md) under `/showcase`.

| Project | Role |
| --- | --- |
| `Sample.Model` | The EF Core model, with the allow-list attributes. The server references it, and the client points at it by path. |
| `Sample.WebServer` | The ASP.NET Core host: the `DbContext`, `MapScry` at `/api/query`, the SignalR hub at `/api/query-hub` (`MapScryHub`), MCP at `/mcp` (`MapScryMcp`), the query explorer at `/scry` (`MapScryExplorer`), and the Blazor host page. Every client below talks to this one back end, except the F# client, whose tests host a server of their own. |
| `Sample.CommandHandlers` | The handlers and policies for the model's [commands](commands.md), and the single registration that every host with commands turned on uses. |
| `Sample.WebClient` | A Blazor WebAssembly UI that writes LINQ against the generated models. Its pages show queries and photos, offset and keyset paging (`/paging`, `/keyset`), the cached row policy (`/permissions`), live queries (`/live`), commands (`/commands`) and the command mailbox (`/mailbox`). |
| `Sample.ConsoleClient` | A console client that uses an `HttpClient`, `ScryClient.ForHttp` and the generated entry point, with no dependency injection container. |
| `Sample.WpfClient` | A WPF client that binds the same queries to a `DataGrid`, with the client registered through `IHttpClientFactory`. |
| `Sample.WinFormsClient` | A Windows Forms client with the same registration, which binds the queries to a `DataGridView`. |
| `Sample.Tests` | Snapshot tests of the rendered UI, the wire traffic, and the explorer endpoint. |
| `Sample.QueryModels` | A C# class library that contains the generator's output for the sample model, for use by clients in other languages. |
| `Sample.FSharp` | An F# client that writes queries through `Sample.QueryModels`. See [F#](fsharp.md). |
| `Sample.FSharp.Tests` | Runs the F# queries against a server it hosts in-process, registered from F# with the sample model and command handlers, and snapshots the requests and rows. |
| `Sample.TypeScriptClient` | The console client's queries written in TypeScript, against a model generated from the server's introspection. It also fetches each employee's photo. It is a Node project, outside the solution. See [TypeScript](typescript.md). |
| `Sample.TypeScriptWeb` | `Sample.WebClient`'s pages written in TypeScript and built with Vite: queries and photos, offset and keyset paging, the cached row policy, a live orders table read through a callback or a loop, and the commands page with its pending work. The Vite plugin generates the model. It is outside the solution. See [TypeScript](typescript.md#in-a-browser). |
| `Sample.RedisServer`, `Sample.MessagePipeServer` | Each is a minimal server, meant to be run twice, with a [backplane](#live-queries-across-more-than-one-process) carrying changes from one node to the other. |
| `Sample.NServiceBusServer`, `Sample.NServiceBusWorker` | The same over NServiceBus, plus a worker whose handler writes to the database from another process. |
| `Sample.DisclosureServer` | A host with the [disclosure audit](#a-record-of-what-was-sent) turned on. It keeps a record of everything it sends in SQL Server, and serves the explorer over that record. |
| `Sample.ModelPackageClient` | The console client's first query, generated from `Sample.Model` packed as a NuGet package. It is outside the solution; see [The model as a package](#the-model-as-a-package). |

The three desktop and console clients show that the client half is not tied to a browser. [Client hosts](clients.md) covers what each host needs and how they differ.

How the projects are built is not in the diagram below:

- Every server references `Sample.Model`, and so does the NServiceBus worker.
- Every client is generated from it and never references it. The .NET clients read its DLL by path, or from the package for `Sample.ModelPackageClient`. `Sample.QueryModels` holds the generator's output for the F# client. The TypeScript clients read the description of the model that `Sample.WebServer`'s build writes.
- `Sample.CommandHandlers` is referenced by every host with commands turned on: the web server, the Redis and MessagePipe servers, the NServiceBus server and the F# tests.

The diagram shows which process calls which when the samples run. `Sample.Tests` is left out:

```mermaid
flowchart LR
    subgraph clients ["Clients"]
        webclient["Sample.WebClient<br/>Blazor WebAssembly,<br/>served by Sample.WebServer"]
        console["Sample.ConsoleClient"]
        desktop["Sample.WpfClient,<br/>Sample.WinFormsClient"]
        typescript["Sample.TypeScriptClient,<br/>Sample.TypeScriptWeb"]
        packaged["Sample.ModelPackageClient"]
        browser["A browser on<br/>an explorer page"]
    end
    subgraph servers ["Servers"]
        webserver["Sample.WebServer<br/>the one back end,<br/>a new database per launch"]
        backplane["Sample.RedisServer or<br/>Sample.MessagePipeServer:<br/>two instances, one database,<br/>changes over Redis"]
        nsb["Sample.NServiceBusServer"]
        disclosure["Sample.DisclosureServer<br/>disclosure audit on"]
    end
    worker["Sample.NServiceBusWorker<br/>no Scry endpoint,<br/>the server's database"]
    subgraph fstests ["Sample.FSharp.Tests"]
        fsharp["Sample.FSharp<br/>F# client"]
        fsserver["a server hosted<br/>in-process"]
    end
    webclient -->|"HTTP or SignalR"| webserver
    console & desktop & typescript & packaged -->|"HTTP"| webserver
    console -->|"HTTP, given --server"| backplane & nsb
    browser -->|"the query explorer"| webserver
    browser -->|"the disclosure explorer"| disclosure
    nsb -->|"RepriceOrder and its reply,<br/>over NServiceBus"| worker
    fsharp -->|"HTTP, in memory"| fsserver
```


## Running it

Prerequisites:

- The .NET 11 SDK.
- SQL Server LocalDB. Every server sample, the F# tests and the integration tests build their database on LocalDB, which runs on Windows only, so none of them runs on another operating system.
- Redis on `localhost:6379`, for the Redis and MessagePipe [backplane samples](#live-queries-across-more-than-one-process) only.
- Node 23.6 or later, for the two TypeScript samples only.

`Sample.WebServer` creates and seeds a fresh database each time it starts:

```bash
dotnet run --project samples/Sample.WebServer
```

Then browse to the URL it prints. The query explorer is at `/scry`.

The other clients talk to the same server over HTTP, so start it first and leave it running. If the server is not running, each client prints the command above instead of throwing an unhandled exception.

```bash
dotnet run --project samples/Sample.ConsoleClient
```

```bash
dotnet run --project samples/Sample.ConsoleClient -- --reprice 1
```

```bash
dotnet run --project samples/Sample.WpfClient
```

```bash
dotnet run --project samples/Sample.WinFormsClient
```

The WPF and Windows Forms clients build only on Windows. On other operating systems they build as an empty assembly, so the samples solution still builds there.


## The model

The model has eight sources: six entities, a view, and a POCO. [Getting started](getting-started.md#1-the-model) shows the `DbContext` and `Employee`, an entity with navigations, a photo [attachment](attachments.md), an ignored `Salary` and a sensitive `Password`. Three more show an entity with a collection of values, the view, and the POCO:

<!-- snippet: queryableOrder -->
<a id='snippet-queryableOrder'></a>
```cs
/// <summary>Something a customer bought.</summary>
[Queryable]
public class Order
{
    public int Id { get; set; }

    /// <summary>Where it was sold.</summary>
    public string Region { get; set; } = "";

    /// <summary>What the customer paid, tax included.</summary>
    public decimal Amount { get; set; }

    // A collection of values, which EF stores as a JSON column. Present in the sample so the round-trip
    // tests cover one end to end: the generator spells its element from the model DLL and the server
    // spells it from reflection, and the two stamps only agree if they agree about this member.
    [QueryableCollection]
    public List<string> Tags { get; set; } = [];

    // What the cached row policy on this type reads to know a row needs deciding again. Server-side
    // machinery rather than query surface, so it is hidden from clients like anything else Scry was
    // not told to expose — a version column need not be one a client can see. A real deployment more
    // often maps a rowversion as ulong and lets the database move it; this one writes it, so the
    // sample can show a row being re-decided on demand.
    [QueryIgnore]
    public long Revision { get; set; }
}
```
<sup><a href='/samples/Sample.Model/Entities/Order.cs#L3-L30' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableOrder' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: queryableView -->
<a id='snippet-queryableView'></a>
```cs
/// <summary>How many people work in each department.</summary>
/// <remarks>A keyless EF Core entity mapped to a database view.</remarks>
[QueryableView]
public class EmployeeSummary
{
    public string Department { get; set; } = "";
    public int Headcount { get; set; }
}
```
<sup><a href='/samples/Sample.Model/Entities/EmployeeSummary.cs#L3-L12' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableView' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: queryablePoco -->
<a id='snippet-queryablePoco'></a>
```cs
/// <summary>A day the offices are closed.</summary>
/// <remarks>A POCO that is not part of the persisted model.</remarks>
[QueryablePoco]
public class Holiday
{
    public string Name { get; set; } = "";
    public DateOnly Date { get; set; }

    public static IEnumerable<Holiday> Seed() =>
    [
        new()
        {
            Name = "New Year",
            Date = new(2026, 1, 1)
        },
        new()
        {
            Name = "Workers Day",
            Date = new(2026, 5, 1)
        },
        new()
        {
            Name = "Christmas",
            Date = new(2026, 12, 25)
        }
    ];
}
```
<sup><a href='/samples/Sample.Model/Entities/Holiday.cs#L3-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryablePoco' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`EmployeeSummary` is a keyless entity over a database view that the seed routine creates, mapped with `HasNoKey().ToView(...)` in the `DbContext`. Of the other entities, `Vehicle` and `Building` derive from `Asset` and share its table, told apart by a discriminator, which is what `OfType` narrows on.

## The server

<!-- snippet: serverRegistration -->
<a id='snippet-serverRegistration'></a>
```cs
services
    .AddScry<SampleContext>(_ =>
    {
        // Holiday is a [QueryablePoco]: it has no table, so the server supplies its rows. Every
        // [QueryablePoco] type must be registered here or AddScry throws at startup.
        _.AddPocoSource(Holiday.Seed());
        // Department.Handbook and Employee.Photo are [Attachment]s, and one exposed without a
        // check is a startup failure. Registered here rather than by [AttachmentWith] because
        // the model project references the annotations alone and has no server type to name.
        _.AddAttachmentPolicy<Department, HandbookPolicy>();
        _.AddAttachmentPolicy<Employee, PhotoPolicy>();
        _.MaxPageSize = 200;

        // What the model's comments say, in the explorer and in the TypeScript samples. Off
        // unless asked for, since whoever may read the description then reads them too.
        _.DescribeComments = true;

        // A row policy too slow to run per row in SQL: it runs in C#, and the server remembers
        // what it answered. Revision tells it which rows changed and need deciding again.
        _.AddCachedPolicy<Order, long, RegionAccessPolicy>(_ => _.Revision);

        // Repeating a query while nothing has been written is answered 304 rather than run again.
        _.UseDeltaFreshness<SampleContext>();

        // What a cached response belongs to. This server has sources whose answers depend on
        // who asked — the row policy above, and Department.Handbook's attachment check — and
        // MapScry refuses to start without this. Every caller here is granted the same rows,
        // whoever the /mailbox page's demo sign-in says they are, so the caller half is a
        // constant; a real app returns its tenant or its principal, and a client signing in as
        // someone else is then never handed the previous one's rows.
        //
        // The grants version is the other half, and is the part worth copying. A response
        // varies by what the caller is allowed to see, and QueryFreshness only watches the
        // database — so a grant changing outside it would move nothing, and a cache holding
        // the old rows would go on answering with rows the caller has since lost.
        _.CacheScope = context => $"sample-{context.RequestServices.GetRequiredService<RegionGrants>().Version}";

        // Live queries are off until a server says how many it will hold open, which also
        // maps the route.
        _.MaxSubscriptions = 100;

        // The change interceptor reports this server's own saves. This watches the database's
        // change marker for what it cannot see: a bulk update, another node, a script.
        _.UseDeltaChanges<SampleContext>();

        // Commands: the /commands page and the /live pages' Reprice. Off until a server says
        // how many it will have in flight, which is also what maps the routes — see
        // /docs/commands.md.
        _.UseSampleCommands();

        // SetEmployeeStatus goes to payroll rather than being handled in the request. The server
        // reports it as pending, and payroll reports how it ended a few seconds later.
        _.AddDispatcher<Payroll>();

        // What became of each command payroll carries, kept for the caller who sent it: every tab
        // and browser they sign in from is told, and reloading the page loses nothing. Kept in
        // this process's memory, which is enough for one node. A restart loses it, as it loses
        // payroll's queue. The caller is the signed-in user, which is ScryOptions.Caller's
        // default, so nothing here names one: see DemoSignIn.
        _.UseCommandMailbox();

        // An AI agent's way in: the schema, queries and commands over MCP. Off until a server
        // says what an agent may do.
        _.Mcp = ScryMcpAccess.ReadWrite;
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L66-L144' title='Snippet source file'>snippet source</a> | <a href='#snippet-serverRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This is the full registration, with every feature the sample shows turned on. [Getting started](getting-started.md#2-the-server) shows the least a host of this model registers, and [POCO sources](server.md#poco-sources) covers `AddPocoSource`. `MaxPageSize` is lowered from the default of 1000 to 200.

<!-- snippet: mapScry -->
<a id='snippet-mapScry'></a>
```cs
app.MapScry("/api/query");
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L174-L176' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapScry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: mapExplorer -->
<a id='snippet-mapExplorer'></a>
```cs
app.MapScryExplorer(_ =>
{
    _.Route = "/scry";
    // This sample always exposes the explorer. The default guard is Development-only — in a real
    // app, run in Development or set EnableGuard to your own check (e.g. an admin authorization).
    _.EnableGuard = _ => true;
});
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L256-L264' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapExplorer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The sample always exposes the explorer, so it can be browsed in any environment. A real app should leave the default Development-only guard in place, or replace it with an authorization check; see [Query explorer](explorer.md).

The server also returns `304 Not Modified` for a repeated query, using [Delta](https://github.com/SimonCropp/Delta) as the freshness source behind the ETag. `UseDeltaFreshness` and `CacheScope`, in the registration above, turn it on.

The client half is a `DelegatingHandler` in `Sample.WebClient`. When the app repeats a query, the handler adds `If-None-Match` with the ETag it kept, and on a 304 rebuilds the response from what it kept last time. Delta is a separate library, and the handler is sample code rather than part of Scry. [Caching and 304](caching.md) explains both halves.


## The client

`Sample.WebClient` points at the model and registers its client as [Getting started](getting-started.md#3-the-client) shows. It references the Scry projects rather than the NuGet package, so it also writes out the generator wiring that `Scry.Client`'s `buildTransitive` targets would otherwise supply:

<!-- snippet: clientGeneratorWiring -->
<a id='snippet-clientGeneratorWiring'></a>
```csproj
<ItemGroup>
  <ProjectReference Include="..\..\src\Scry.SourceGenerator\Scry.SourceGenerator.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
  <ProjectReference Include="..\Sample.Model\Sample.Model.csproj" ReferenceOutputAssembly="false" />
  <CompilerVisibleProperty Include="ScryModelDll" />
  <CompilerVisibleProperty Include="ScryModelStamp" />
</ItemGroup>

<!-- Resolved against the project before the compiler sees it, as the shipped targets do. -->
<PropertyGroup Condition="'$(ScryModelDll)' != ''">
  <ScryModelDll>$([MSBuild]::NormalizePath('$(MSBuildProjectDirectory)', '$(ScryModelDll)'))</ScryModelDll>
</PropertyGroup>

<Target Name="ComputeScryStamp"
        AfterTargets="ResolveProjectReferences"
        BeforeTargets="GenerateMSBuildEditorConfigFile;CoreCompile"
        Condition="Exists('$(ScryModelDll)')">
  <!-- The model's comments are in a file beside it, where it has any: hashed too, since an edit to one
       can leave the DLL as it was. -->
  <PropertyGroup>
    <ScryModelDocumentation>$([System.IO.Path]::ChangeExtension('$(ScryModelDll)', '.xml'))</ScryModelDocumentation>
  </PropertyGroup>
  <ItemGroup>
    <ScryModelFile Include="$(ScryModelDll)" />
    <ScryModelFile Include="$(ScryModelDocumentation)" Condition="Exists('$(ScryModelDocumentation)')" />
  </ItemGroup>
  <GetFileHash Files="@(ScryModelFile)" Algorithm="SHA256">
    <Output TaskParameter="Items" ItemName="ScryModelHash" />
  </GetFileHash>
  <PropertyGroup>
    <ScryModelStamp>@(ScryModelHash->'%(FileHash)', '-')</ScryModelStamp>
  </PropertyGroup>
</Target>
```
<sup><a href='/samples/Sample.WebClient/Sample.WebClient.csproj#L29-L63' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientGeneratorWiring' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

See [Project references instead of the package](source-generator.md#project-references-instead-of-the-package).


### The model as a package

`Sample.ModelPackageClient` is generated from `Sample.Model` consumed as a NuGet package rather than as a project. This is the layout for a model that one team publishes and other teams consume ([The model as a package](model-package.md)). The project is outside `Scry.Samples.slnx`, because the package has to exist before the project can restore. `pack-model.ps1` packs the model into the project's `feed` folder, at a version derived from the package's content, so the NuGet cache never serves a stale copy:

```bash
pwsh samples/Sample.ModelPackageClient/pack-model.ps1
```

```bash
dotnet run --project samples/Sample.ModelPackageClient
```

Its build fails if the model, or the EF Core it depends on, ends up in the project's references or output. Keeping them out is the point of the package reference the project demonstrates.


## The queries

The home page's first query is the one in [Getting started](getting-started.md#4-write-a-query): a filter, an ordering, and a projection that reaches through two navigations, into the page's `EmployeeRow` record. A group-by with aggregates, into a `RegionSummary` record the page also declares:

<!-- snippet: clientGroupBy -->
<a id='snippet-clientGroupBy'></a>
```cs
regions = await Query
    .Order
    .GroupBy(_ => _.Region)
    .Select(_ => new RegionSummary(_.Key, _.Sum(_ => _.Amount), _.Count()))
    .ToListAsync();
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L91-L97' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientGroupBy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

And a query parameterized by captured local variables. The client evaluates the values and sends them as constants, which is how an app builds a filtered query at runtime:

<!-- snippet: clientClosureCapture -->
<a id='snippet-clientClosureCapture'></a>
```cs
fullTimers = await Query
    .Employee
    .Where(_ => _.Status == status)
    .OrderBy(_ => _.Name)
    .Take(top)
    .Select(_ => new EmployeeRow(_.Name, _.Status, _.Manager!.Name, _.Department!.Name))
    .ToListAsync();
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L99-L107' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientClosureCapture' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Photos as attachments

`Employee.Photo` is an [`[Attachment]`](attachments.md). No query reads it. Instead, each row comes back with a handle that carries the row's key. So the projection has to include `Id` next to the photo, because that is the key used to fetch the bytes. Leaving it out is a build error, not a runtime error.

<!-- snippet: clientAttachmentType -->
<a id='snippet-clientAttachmentType'></a>
```cs
// The photo is not a value this row carries: the query brings back a handle, and Id has to be
// projected beside it because that is the key the bytes are fetched by.
record EmployeePhoto(int Id, string Name, ScryAttachment Photo);
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L11-L15' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientAttachmentType' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: clientAttachmentQuery -->
<a id='snippet-clientAttachmentQuery'></a>
```cs
// No bytes travel with this. Every row comes back holding a handle to its photo and the
// key that handle is redeemed by; the response is the same size whether the photos are
// eight bytes or eight megabytes.
photos = await Query
    .Employee
    .OrderBy(_ => _.Name)
    .Select(_ => new EmployeePhoto(_.Id, _.Name, _.Photo))
    .ToListAsync();
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L122-L131' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientAttachmentQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The page renders the names from that response, and only then fetches the bytes: one request per face, each authorized separately by the server's `IAttachmentPolicy`:

<!-- snippet: clientAttachmentFetch -->
<a id='snippet-clientAttachmentFetch'></a>
```cs
// One request per face, each authorized on its own terms by the server's IAttachmentPolicy.
foreach (var photo in photos)
{
    if (await FaceAsync(photo.Photo) is { } face)
    {
        faces[photo.Id] = face;
    }
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L137-L146' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientAttachmentFetch' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: clientAttachmentOpen -->
<a id='snippet-clientAttachmentOpen'></a>
```cs
/// <summary>
/// Redeems one handle for its bytes, or null when the row holds no photo — a readable row with an
/// empty column, which the server answers with a 204 rather than by refusing. The caller owns the
/// stream and disposes it; a real photo would stream rather than land in memory whole, which this
/// one does only because it ends up in an <c>img</c> tag. The media type below is the one
/// <c>Employee.Photo</c> declares, and the one the fetch was served as.
/// </summary>
static async Task<string?> FaceAsync(ScryAttachment photo)
{
    await using var bytes = await photo.OpenAsync();
    if (bytes is null)
    {
        return null;
    }

    var buffer = new MemoryStream();
    await bytes.CopyToAsync(buffer);
    return $"data:image/svg+xml;base64,{Convert.ToBase64String(buffer.ToArray())}";
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L166-L186' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientAttachmentOpen' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Employee.Photo` declares `ContentType = "image/svg+xml"`, so the fetch is served with that content type rather than as generic bytes. This lets the [explorer](explorer.md) and the [sidecar](sidecar.md) offer the download as an `.svg` file. `Department.Handbook` declares `text/plain` and downloads as `.txt`. See [Content type](attachments.md#content-type).

Three of the four employees have a photo. Carol has none, and the page draws an empty circle for her rather than an error. A readable row with nothing in the column returns `204`, which is different from the `404` returned for a refusal. Open the [sidecar](sidecar.md) on the running sample to see the four fetches listed as `ATTACHMENT` next to the queries: three `200`s and a `204`.


## A policy too expensive to run per row

`Order` is scoped by a [cached row policy](policies.md#when-the-decision-is-too-expensive-for-sql). Deciding which regions a caller may see takes a lookup against another system. In the sample that system is `RegionGrants`, which stands in for a permissions service and sleeps for 25ms to show that a query cannot afford the lookup for every row.

<!-- snippet: cachedRowPolicy -->
<a id='snippet-cachedRowPolicy'></a>
```cs
/// <summary>
/// Scopes <see cref="Order"/> to the regions the caller is granted. Written as a cached policy rather
/// than an ordinary <c>IReturnablePolicy</c> because the decision is a lookup against another system —
/// far too slow to run per row inside every query, and unchanging often enough to be worth remembering.
/// </summary>
public sealed class RegionAccessPolicy(RegionGrants grants) :
    ICachedRowPolicy<Order>
{
    /// <summary>
    /// Which set of answers this call belongs to. The sample has no sign-in, so there is one caller and
    /// one scope, exactly as <c>CacheScope</c> has one; a real app returns the tenant or the principal
    /// resolved from <c>context.Services</c>. Never from a request header — decisions are remembered
    /// per scope, so a caller choosing its own scope key is a caller choosing its own permissions.
    /// </summary>
    public string ScopeKey(ScryPolicyContext context) => "sample";

    /// <summary>
    /// The expensive part. It runs off the query path — for a row that is new, one whose
    /// <see cref="Order.Revision"/> has moved, and every row the first time a scope is read — and never
    /// again just because a query ran.
    /// </summary>
    public bool Allow(Order row, string scopeKey, ScryPolicyContext context) =>
        grants.Allows(scopeKey, row.Region);
}
```
<sup><a href='/samples/Sample.WebServer/RegionAccessPolicy.cs#L1-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-cachedRowPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

So the policy runs in C# rather than in SQL, and the server caches its decisions. The server adds a membership test over the keys this caller is allowed to see to the query it runs. The LINQ on the page is the same as it would be for any other source, and nothing in it shows that the policy is cached.

The `/permissions` page makes the caching visible, since a cache that works looks exactly like no cache at all. It shows how many times the expensive decision has actually run, and has three buttons:

| Action | Decisions | Why |
| --- | --- | --- |
| Run the query again | unchanged | Every row already has a decision. An ordinary policy would have filtered them all again. |
| Revise an order | **+1** | The order's `Revision` rises past the watermark, the highest revision already decided for this caller, so that one row is decided again, without anything telling the cache to do so. An inserted row is decided correctly on its first read in the same way. |
| Revoke a region | **+3** | The grant changed, and no column records that, so the server tells the cache. The caller's cached decisions are discarded and made again. |

The second and third rows are the two cases worth understanding. Revising an order calls nothing on the cache:

<!-- snippet: cachedPolicyReadThrough -->
<a id='snippet-cachedPolicyReadThrough'></a>
```cs
// A row changed. Nobody tells the cache anything here: the next query sees a revision past the
// watermark this scope was decided up to, and decides that one row on the spot. An insert by
// any writer at all is correct on its first read for the same reason.
app.MapPost(
    "/api/orders/{id:int}/touch",
    async (int id, SampleContext data) =>
    {
        var order = await data.Orders.FindAsync(id);
        if (order is null)
        {
            return Results.NotFound();
        }

        order.Revision = await data.Orders.MaxAsync(_ => _.Revision) + 1;
        await data.SaveChangesAsync();
        return Results.NoContent();
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L219-L237' title='Snippet source file'>snippet source</a> | <a href='#snippet-cachedPolicyReadThrough' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Revoking a region has to tell the cache, or the change never reaches a query at all:

<!-- snippet: invalidateCachedPolicy -->
<a id='snippet-invalidateCachedPolicy'></a>
```cs
// A grant moved. Nothing about any order changed, so no version column could notice and no
// query would ever decide those rows again — the cache has to be told, and telling it is part
// of the authorization path rather than a cache optimization.
app.MapPost(
    "/api/grants/{region}",
    (string region, bool allowed, RegionGrants grants, ScryPolicyCache cache) =>
    {
        grants.Set("sample", region, allowed);
        cache.InvalidateScope<Order>("sample");
        return Results.NoContent();
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L205-L217' title='Snippet source file'>snippet source</a> | <a href='#snippet-invalidateCachedPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Order.Revision` is marked `[QueryIgnore]`: a version column is server machinery, not part of the query surface, so clients never see it. `Sample.Tests\CachedPolicyPageTests.cs` drives the page and asserts those three counts, so a test checks the table above.

### Cached policies and 304 responses

This sample also has [304s](caching.md) turned on, and the two features conflict unless the host accounts for it. Revoking a grant writes nothing to the database, so Delta's freshness token cannot change. A caller holding an `ETag` gets a `304`, the query never runs, and the caller keeps showing rows it no longer has access to, however promptly `InvalidateScope` was called. So the grants version is part of the cache scope:

<!-- snippet: grantsCacheScope -->
<a id='snippet-grantsCacheScope'></a>
```cs
_.CacheScope = context => $"sample-{context.RequestServices.GetRequiredService<RegionGrants>().Version}";
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L106-L108' title='Snippet source file'>snippet source</a> | <a href='#snippet-grantsCacheScope' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`ConditionalQueryTests.RevokingAGrantInvalidatesTheEtagWithoutAWrite` tests this, and fails without that version. The page also requests its own rows with `Cache-Control: no-cache`, because on a 304 the server decides *nothing*, so the counter would never change.


## Live queries

The **Live** link opens four pages over one query (the orders, and a count of them). Each page consumes a [live query](live-queries.md) in a different way: a callback, an `await foreach`, an `IObservable<T>` with System.Reactive, and one subscription shared by two components through MessagePipe. `Scry.Client` references none of those libraries; the sample does.

<img src="/samples/Sample.Tests/UiScreenshotTests.SampleLive.verified.png" alt="The sample's live page: the orders, a count, the transport toggle and the two reprice buttons">

Open a page in two tabs and press a button in one. Both tabs update, and neither reloads.

| Control | What it shows |
| --- | --- |
| **Reprice an order** | The `RepriceOrder` [command](commands.md), sent over whichever transport the switch selects. `ScryChangeInterceptor` reports its handler's `SaveChanges`, with no code written for it. |
| **Reprice in bulk** | An `ExecuteUpdate`, which no interceptor sees, followed by a call to `ScryChanges.Notify<Order>()` to report the change. |
| **SSE / SignalR** | The same pages over [a hub](live-queries.md#over-signalr-instead-of-http). The transport belongs to the `ScryClient`, so no page changes. |
| The region grants on the **Permissions** page | A [policy-cache invalidation](#a-policy-too-expensive-to-run-per-row): rows appear and disappear without any write to them. |

The server also sets `UseDeltaChanges`, so a write from anywhere else, such as SQL Server Management Studio, also shows up within a second.

The other clients run the same query from a **Live** checkbox (WPF, Windows Forms) or a command-line argument:

```bash
dotnet run --project samples/Sample.ConsoleClient -- --live
```


### Live queries across more than one process

A backplane connects several processes that share one database. `Sample.WebServer` cannot run that way, because it builds a new database on each launch. So each backplane has a minimal server whose `Program.cs` contains the registration and little else. The first process started builds the database and prints the command that starts the second process against it.

NServiceBus needs nothing installed, since the sample runs on the learning transport:

```bash
dotnet run --project samples/Sample.NServiceBusServer -- --urls http://localhost:5101
```

Start the worker with the command the server prints. Then watch the server from the console client, and from a second terminal send the command that the worker handles:

```bash
dotnet run --project samples/Sample.ConsoleClient -- --live --server http://localhost:5101
```

```bash
dotnet run --project samples/Sample.ConsoleClient -- --reprice 1 --server http://localhost:5101
```

The server also keeps [a command mailbox](command-mailbox.md) in the same database, for a caller who says who they are. The sample takes a header's word for that, which is a demonstration and nothing to copy. Follow the mailbox as `alice` in one terminal, and send the command as `alice` from another, through either node:

```bash
dotnet run --project samples/Sample.ConsoleClient -- --mailbox --as alice --server http://localhost:5102
```

```bash
dotnet run --project samples/Sample.ConsoleClient -- --reprice 1 --as alice --server http://localhost:5101
```

The first prints the command as it goes pending and as it ends, though it did not send it. Stop the worker before sending, and the outcome waits: start the worker again, or restart the node, and whichever console follows the mailbox next is told. `NServiceBusSampleTests` runs both, across two nodes and across a restart.

The server forwards `RepriceOrder` to the worker instead of handling it, and the worker's reply completes it. The first console prints the table again, for a row written by a process that hosts no Scry endpoint, and the second prints the outcome. `NServiceBusSampleTests` runs the same exchange in-process. [Changes from the worker](commands-nservicebus.md#changes-from-the-worker) explains how the worker's write reaches the live query.

`Sample.RedisServer` and `Sample.MessagePipeServer` need Redis running on `localhost:6379`. Start one instance on `:5101`, and a second on `:5102` with the printed command. Watch the first, and send `--reprice 1 --server http://localhost:5102` to the second. These servers turn the poll off, so any change that arrives must have come over the backplane. A real deployment leaves the poll on.


## Commands

The **Commands** link opens a live table of employees, with a button for each [command](commands.md) and a form to hire someone. None of the buttons refreshes the table. The table is a live query, so whatever a command writes arrives as the query's next answer.

<img src="/samples/Sample.Tests/CommandUiTests.SampleCommands.verified.png" alt="The sample's commands page: a live table of employees, each row with Deactivate, Rename and Delete buttons, only the inactive row's Delete enabled, and a form to hire">

| Try | What it shows |
| --- | --- |
| **Deactivate** a row | `SetEmployeeActive`. The row's Delete button becomes enabled when the next answer arrives. The button follows the row's `CanDeleteEmployee`, which is the delete policy's condition evaluated in the database. |
| **Delete** an inactive row | `DeleteEmployee`. The row is gone from the table in the next answer. |
| **Delete** Alice, once deactivated | The handler refuses, because Alice manages other employees. The result is a `Failed` outcome that carries the handler's own message. |
| **Rename** to a name containing "slow" | The handler takes five seconds, longer than the client's wait, so the pending-work panel opens and tracks the command until the server answers. |
| **Hire** | `CreateEmployee`, which returns the new row's id through the typed outcome. |

Each of the other clients shows a different aspect:

| Client | What it shows |
| --- | --- |
| Console | `--reprice` prints the outcome, and awaits `Completion` when the outcome is `Pending`. |
| Windows Forms | Renames the selected row and lists `PendingWork`, whose change notifications arrive on the UI thread. |
| WPF | Binds its Rename button to an `ICommand`. `CanExecute` combines the facade's `CanRenameEmployee` with whether a row is selected, and the window raises `CanExecuteChanged` again on `CapabilitiesChanged`. |
| F# | Renames an employee, and hires one through the typed outcome. |

<!-- snippet: winFormsCommand -->
<a id='snippet-winFormsCommand'></a>
```cs
async Task RenameSelected()
{
    if (grid.CurrentRow?.DataBoundItem is not EmployeeRow row)
    {
        status.Text = "Select an employee to rename.";
        return;
    }

    try
    {
        var outcome = await query.Commands
            .RenameEmployee(
                new()
                {
                    Id = row.Id,
                    Name = renameTo.Text
                });
        status.Text = outcome.Status switch
        {
            ScryCommandStatus.Completed => $"Renamed {row.Name} to {renameTo.Text}.",
            ScryCommandStatus.Pending => "Still renaming. It is listed under pending work.",
            _ => outcome.Error
        };
    }
    catch (Exception exception)
        when (exception is
                  HttpRequestException or
                  ScryRequestException or
                  ScryPermissionException)
    {
        status.Text = exception.Message;
    }
}

// The store says it changed on the context the command was sent from — the UI thread, since
// RenameSelected runs there — so the list is redrawn with no Invoke.
void ShowPendingWork() =>
    pending.DataSource = work.Items.Select(Describe).ToList();

static string Describe(ScryPendingCommand item)
{
    var line = $"{item.Command} {string.Join(", ", item.Keys)}: {item.Status}, {item.Elapsed.TotalSeconds:0.0}s";
    if (item.Error is { } error)
    {
        return $"{line} — {error}";
    }

    return line;
}
```
<sup><a href='/samples/Sample.WinFormsClient/MainForm.cs#L183-L233' title='Snippet source file'>snippet source</a> | <a href='#snippet-winFormsCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: wpfCommand -->
<a id='snippet-wpfCommand'></a>
```cs
// The XAML shape of a capability: an ICommand whose CanExecute is what the server last said this
// caller may send, and whether there is a row to send it against. WPF re-reads it whenever
// CanExecuteChanged is raised, which the window does as either of those moves.
sealed class RenameEmployeeCommand(
    ScryQuery query,
    Func<EmployeeRow?> selected,
    Func<string> name,
    Action<string?> report) :
    ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) =>
        query.Commands.CanRenameEmployee &&
        selected() is not null;

    public async void Execute(object? parameter)
    {
        if (selected() is not { } row)
        {
            return;
        }

        try
        {
            var outcome = await query.Commands
                .RenameEmployee(
                    new()
                    {
                        Id = row.Id,
                        Name = name()
                    });
            report(
                outcome.Status switch
                {
                    ScryCommandStatus.Completed => $"Renamed {row.Name}.",
                    ScryCommandStatus.Pending => "Still renaming.",
                    _ => outcome.Error
                });
        }
        catch (Exception exception)
        {
            report(exception.Message);
        }
    }

    public void Raise() =>
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
```
<sup><a href='/samples/Sample.WpfClient/MainWindow.xaml.cs#L114-L164' title='Snippet source file'>snippet source</a> | <a href='#snippet-wpfCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

### The command mailbox

The **Mailbox** link opens a live table of employees with their status, and a button on each row that moves the employee to the next status. The button sends `SetEmployeeStatus`, which `Sample.WebServer` does not handle in the request. It hands the command to `Payroll`, a queue and a worker in the same process that stand in for a message bus and another process. Payroll waits five seconds, then makes the change and reports the outcome. The server reports the command as `Pending` after its one-second window, and the outcome arrives later.

The server keeps [a command mailbox](command-mailbox.md) in memory for each caller with a name. The page has a demo sign-in that gives the visitor a name: the server accepts any name typed and sets a cookie, with no password. This is a demonstration and nothing to copy. A real app's callers have names from its authentication, and `ScryOptions.Caller` reads them from the signed-in user by default.

<!-- snippet: sampleWebCommandMailbox -->
<a id='snippet-sampleWebCommandMailbox'></a>
```cs
// SetEmployeeStatus goes to payroll rather than being handled in the request. The server
// reports it as pending, and payroll reports how it ended a few seconds later.
_.AddDispatcher<Payroll>();

// What became of each command payroll carries, kept for the caller who sent it: every tab
// and browser they sign in from is told, and reloading the page loses nothing. Kept in
// this process's memory, which is enough for one node. A restart loses it, as it loses
// payroll's queue. The caller is the signed-in user, which is ScryOptions.Caller's
// default, so nothing here names one: see DemoSignIn.
_.UseCommandMailbox();
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L125-L136' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleWebCommandMailbox' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

| Try | What it shows |
| --- | --- |
| Sign in, open the page in a second tab, and press a button in the first | The second tab's pending-work panel lists the change at once, marked "sent elsewhere", and marks it done when payroll finishes. Both tabs call it by the client's label, such as "Set 'Employee 3' status to part-time". |
| Sign in, press a button, and reload the page while payroll is busy | The reloaded page lists the change as sent elsewhere, and shows how it ended. |
| Sign in under the same name in another browser | The same as a second tab. The mailbox belongs to the name, not to the browser. |
| Press a button without signing in | The change still goes to payroll, and the page that sent it follows it to the end. No other tab lists it. |

The console client can follow the same mailbox. It sends the caller's name in a header, which the demo sign-in also accepts:

```bash
dotnet run --project samples/Sample.ConsoleClient -- --mailbox --as alice
```

It prints each change made in the browser by a visitor signed in as `alice`, once when the change goes pending and again when it ends.

The Blazor client gives the change its label in `Program.cs`. Without one, the panel would call it `SetEmployeeStatus · Employee 3`. See [Labelling a command](commands.md#labelling-a-command).


## What the traffic looks like

`Sample.Tests` snapshots the actual HTTP exchange for the home page's first query, the active employees:

<!-- snippet: WireFormatTests.EmployeeQueryWireFormat.verified.txt -->
<a id='snippet-WireFormatTests.EmployeeQueryWireFormat.verified.txt'></a>
```txt
[
  {
    RequestUri: {
      Path: http://localhost/api/query,
      Query: {
        q: {"version":1,"root":"Employee","pipeline":[{"$type":"where","predicate":{"$type":"member","path":"Active"}},{"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},{"$type":"select","projection":{"members":["Name","Status",{"name":"Manager","value":{"$type":"node","node":{"$type":"member","path":["Manager","Name"]}}},{"name":"Department","value":{"$type":"node","node":{"$type":"member","path":["Department","Name"]}}}]}}],"stamp":"{scrubbed stamp}"}
      }
    },
    RequestMethod: GET,
    ResponseStatus: OK 200,
    ResponseHeaders: {
      Cache-Control: no-cache, private,
      Scry-Schema-Stamp: {Scrubbed},
      Scry-Url-Limit: 4096,
      Scry-Wire-Version: 1
    },
    ResponseContent: {"version":1,"kind":"List","payload":[{"name":"Aaron","status":"FullTime","manager":"Alice","department":"Engineering"},{"name":"Alice","status":"FullTime","manager":null,"department":"Engineering"},{"name":"Carol","status":"Contractor","manager":null,"department":"Sales"}],"stamp":"{scrubbed stamp}"}
  }
]
```
<sup><a href='/samples/Sample.Tests/WireFormatTests.EmployeeQueryWireFormat.verified.txt#L1-L19' title='Snippet source file'>snippet source</a> | <a href='#snippet-WireFormatTests.EmployeeQueryWireFormat.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Four projected columns are requested, and four are returned. `Salary` is neither requested nor returnable.

A command takes one request and gets one receipt, once its handler has returned:

```
POST /api/query/command
{"version":1,"command":"SetEmployeeActive","id":"0b9d4f7e-3a51-4c2e-8f60-6d1a2e9c7b14","payload":{"id":4,"active":true},"stamp":"…"}

200 application/json
{"version":1,"id":"0b9d4f7e-3a51-4c2e-8f60-6d1a2e9c7b14","status":"Completed","stamp":"…"}
```

A slow rename sends the same request and gets the same response, five seconds later, since its handler runs in the request. The page does not wait that long: after the client's `CommandWait` it shows the command as pending work, and reads the receipt when it arrives.

Only a command a [bus](commands.md#over-a-message-bus) carries is answered with a stream, as `RepriceOrder` is on `Sample.NServiceBusServer`: the pending receipt once the server's sync window has passed, then the outcome when the worker reports it.

```
200 text/event-stream
event: result
data: {"version":1,"id":"6e0f…","status":"Pending","stamp":"…"}

event: result
data: {"version":1,"id":"6e0f…","status":"Completed","stamp":"…"}
```


## A record of what was sent

`Sample.DisclosureServer` is a separate host with the [disclosure audit](disclosure-audit.md) turned on. Every answer is committed as a row in the application's own database before it is sent. If the database does not accept the row, the answer is not sent:

<!-- snippet: sampleDisclosureAudit -->
<a id='snippet-sampleDisclosureAudit'></a>
```cs
services
    .AddScry<SampleContext>(_ =>
    {
        // What the model needs before any server will start: the POCO's rows, and a check
        // for each attachment.
        _.AddPocoSource(Holiday.Seed());
        _.AddAttachmentPolicy<Department, SignedIn<Department>>();
        _.AddAttachmentPolicy<Employee, SignedIn<Employee>>();

        // Every answer is a committed row in this database before it is sent, and an answer
        // the database does not take is not given. The application's own database, so that
        // recording adds nothing that can be down to the path of an answer.
        _.UseSqlServerDisclosureAudit(
            database.ConnectionString,
            store =>
            {
                // The record is kept as a log is: a new segment of it each month, and
                // two years of them. The oldest is then dropped, and what it held can no
                // longer be asked. Set Retire to write it somewhere else first.
                store.RollAfter = TimeSpan.FromDays(30);
                store.Keep = 24;
                store.Clock = clock;
            },
            audit =>
            {
                audit.Node = "sample";
                audit.Clock = clock;

                // A row is recorded by its key, and a source with none has to be given one or
                // owned up to: a view by what its rows are grouped on.
                audit.Key<EmployeeSummary>(_ => _.Department);

                // Left out of the record: a calendar is nobody's to ask after, and neither is
                // the logo or the handbook a department publishes. An answer of nothing but
                // these is sent as it would be with the audit off. One that reads anything
                // else is recorded, with a marker where a holiday, a logo or a handbook was.
                audit.Exclude<Holiday>();
                audit.Exclude<Department>(_ => _.Logo, _ => _.Handbook);
            });

        // A query asked by URL may be kept by the caller's own cache, which has to ask before
        // using its copy again. Being told the copy still stands is a 304, and is recorded
        // before it is said. Nothing writes to this sample's rows once it has started, so an
        // answer stands for as long as the server does. A real host reads a change marker
        // here, such as Delta's, and then keeps the record in a database of its own: Delta
        // reads the database's log position, which every answer recorded beside the rows
        // would move, so no recorded answer would ever be found unchanged.
        _.QueryFreshness = (_, _) => new(started);

        // Whose cache an answer belongs in: the caller's, since what is sent depends on who asks.
        _.CacheScope = _ => _.User.Identity?.Name;
    });
```
<sup><a href='/samples/Sample.DisclosureServer/Program.cs#L52-L105' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleDisclosureAudit' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

```bash
dotnet run --project samples/Sample.DisclosureServer
```

The audit records everything under a caller's name, so the host has a stand-in for signing in. Sign in as `alice` and run a few queries in the query explorer at `/scry`, then sign in as `auditor` and open `/scry-disclosures` to see who was sent what. The stand-in signs the visitor in as whatever name a link gives, with no password. It lets the sample show the audit without also being an authentication sample, and is not a pattern to copy.

<!-- snippet: mapDisclosureExplorer -->
<a id='snippet-mapDisclosureExplorer'></a>
```cs
// The record, read back. Shut to everybody but the one person whose job it is — a real host
// puts its own authorization here, and RequireAuthorization on what this returns.
app.MapScryDisclosureExplorer(_ =>
{
    _.EnableGuard = DemoSignIn.IsReviewer;
    _.EnableExport = DemoSignIn.IsReviewer;

    // Off unless a host turns it on, and it cannot be taken back: on here so there is
    // something to try it against.
    _.EnableErase = DemoSignIn.IsReviewer;
});
```
<sup><a href='/samples/Sample.DisclosureServer/Program.cs#L122-L134' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapDisclosureExplorer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It is separate from `Sample.WebServer` so that the record contains only what was requested from this host, and so that the larger sample runs without recording anything.

Its front page links to two queries sent by URL. The first, a count of the orders, is recorded as sent. Reloading it returns `304`, which is recorded as a confirmation. The second reads the holidays. The sample excludes holidays from the record, along with a department's logo and handbook, so requesting them records nothing and needs nobody signed in.


## Integration tests

`/IntegrationTests` hosts the same model in a real ASP.NET Core test server against LocalDB, and tests the full round trip through the typed client. That includes checking that a hand-crafted request naming an ignored property is rejected:

<!-- snippet: rawRequestRejected -->
<a id='snippet-rawRequestRejected'></a>
```cs
[Test]
public async Task DisallowedPropertyRejectedWith400()
{
    const string json = """
        {
          "version": 1,
          "root": "Employee",
          "pipeline": [
            {
              "$type": "where",
              "predicate": {
                "$type": "binary",
                "op": "GreaterThan",
                "left": { "$type": "member", "path": "Salary" },
                "right": { "$type": "const", "value": "100", "tag": "Decimal" }
              }
            }
          ]
        }
        """;

    using var content = new StringContent(json, Encoding.UTF8, "application/json");
    using var response = await http.PostAsync("/api/query", content);

    await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
}
```
<sup><a href='/IntegrationTests/HttpRoundTripTests.cs#L397-L424' title='Snippet source file'>snippet source</a> | <a href='#snippet-rawRequestRejected' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`CommandRoundTripTests` does the same for commands. It sends every generated command over HTTP to a host running the sample's own handlers, and checks the typed result, the enum payload sent by name, a slow rename's streamed receipt, and a delete arriving as a live query's next answer. `CommandHttpTests` and `CommandHubTests` test the command routes and hub methods themselves, against their own model.
