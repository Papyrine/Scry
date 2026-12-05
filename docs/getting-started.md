# Getting started

A solution that uses Scry has three projects:

| Project | References | Role |
| --- | --- | --- |
| **Model** | `Scry.Annotations`, `Microsoft.EntityFrameworkCore` | The EF Core `DbContext` and entities, annotated with the allow-list attributes. |
| **Server** | `Scry.Server`, the model project | Hosts the `DbContext` and maps the query endpoint. |
| **Client** | `Scry.Client`, the model project *by path only* | Writes LINQ against the generated query models. |

The client does **not** reference the model. It points at the model's built DLL with an MSBuild property, and the source generator reads that file as metadata. Nothing from the model assembly is loaded, referenced, or executed on the client, and only the allow-listed surface reaches the generated code.


## 1. The model

<!-- snippet: queryableEntity -->
<a id='snippet-queryableEntity'></a>
```cs
[Queryable]
public class Employee
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public Status Status { get; set; }
    public bool Active { get; set; }
    public DateOnly Created { get; set; }

    public int? ManagerId { get; set; }
    public Employee? Manager { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    // A claim check rather than a value: no query reads it, and what a client gets back is a handle
    // carrying this row's key. A photo is the case the attribute exists for — bytes nothing wants on
    // every row of every query, fetched by the one thing that actually wants to draw them. The check
    // that authorizes the fetch is registered by the server; this project references the annotations
    // alone, so [AttachmentWith] has no policy type to name here.
    [Attachment(ContentType = "image/svg+xml")]
    public byte[]? Photo { get; set; }

    // Never exposed to clients.
    [QueryIgnore]
    public decimal Salary { get; set; }

    // The other half of that pair: queryable, but never in a URL and never in a cache. [QueryIgnore]
    // hides a member outright; [Sensitive] keeps it askable while refusing the two ways its value
    // escapes — a query comparing it against a constant travels as a body rather than a URL, where the
    // constant would land in every access log on the way, and a response projecting it is sent
    // no-store, where a cacheable one would be written to the caller's disk.
    [Sensitive]
    public string Password { get; set; } = "";
}
```
<sup><a href='/samples/Sample.Model/Entities/Employee.cs#L3-L39' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableEntity' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`[Queryable]` opts the type in; nothing is exposed without it. Every public readable property of the type is then exposed unless it is marked `[QueryIgnore]`. See [Annotations](annotations.md) for views, POCOs, and the exact member rules.

The `DbContext` is an ordinary EF Core context — Scry needs no changes to it:

<!-- snippet: dbContext -->
<a id='snippet-dbContext'></a>
```cs
public DbSet<Department> Departments => Set<Department>();
public DbSet<Employee> Employees => Set<Employee>();
public DbSet<Order> Orders => Set<Order>();
public DbSet<EmployeeSummary> EmployeeSummaries => Set<EmployeeSummary>();
public DbSet<Asset> Assets => Set<Asset>();

protected override void OnModelCreating(ModelBuilder builder)
{
    builder.Entity<EmployeeSummary>()
        .HasNoKey()
        .ToView("EmployeeSummary");

    // Table-per-hierarchy: the derived types share the base table and are told apart by a
    // discriminator, which is what OfType narrows on.
    builder.Entity<Vehicle>();
    builder.Entity<Building>();
}
```
<sup><a href='/samples/Sample.Model/SampleContext.cs#L6-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-dbContext' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The model project references `Scry.Annotations` alongside EF Core:

<!-- snippet: modelProjectReferences -->
<a id='snippet-modelProjectReferences'></a>
```csproj
<ItemGroup>
  <PackageReference Include="Microsoft.EntityFrameworkCore" />
  <PackageReference Include="Microsoft.EntityFrameworkCore.SqlServer" />
  <ProjectReference Include="..\..\src\Scry.Annotations\Scry.Annotations.csproj" />
</ItemGroup>
```
<sup><a href='/samples/Sample.Model/Sample.Model.csproj#L8-L14' title='Snippet source file'>snippet source</a> | <a href='#snippet-modelProjectReferences' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## 2. The server

Register the `DbContext` as usual, then register Scry against it:

<!-- snippet: serverRegistration -->
<a id='snippet-serverRegistration'></a>
```cs
services
    .AddScry<SampleContext>(_ =>
    {
        // Holiday is a [QueryablePoco]: it has no table, so the server supplies its rows. Every
        // [QueryablePoco] type must be registered here or AddScry throws at startup.
        _.AddPocoSource(_ => Holiday.Seed());
        // Department.Handbook and Employee.Photo are [Attachment]s, and one exposed without a
        // check is a startup failure. Registered here rather than by [AttachmentWith] because
        // the model project references the annotations alone and has no server type to name.
        _.AddAttachmentPolicy<Department, HandbookPolicy>();
        _.AddAttachmentPolicy<Employee, PhotoPolicy>();
        _.MaxPageSize = 200;

        // A row policy whose decision is too slow to run per row in SQL, so it runs in C# and
        // the server remembers what it answered. Revision is what tells it a row has changed
        // and needs deciding again — see /docs/policies.md and the /permissions page.
        _.AddCachedPolicy<Order, long, RegionAccessPolicy>(_ => _.Revision);

        // Repeat a query while nothing has been written and the answer is a 304 rather than a
        // re-execution. Optional, and off until a freshness source says how to tell — see
        // /docs/caching.md.
        _.UseDeltaFreshness<SampleContext>();

        // What a cached response belongs to. This server has sources whose answers depend on
        // who asked — the row policy above, and Department.Handbook's attachment check — and
        // MapScry refuses to start without this. The sample has no sign-in, so the caller
        // half is a constant; a real app returns its tenant or its principal, and a client
        // signing in as someone else is then never handed the previous one's rows.
        //
        // The grants version is the other half, and is the part worth copying. A response
        // varies by what the caller is allowed to see, and QueryFreshness only watches the
        // database — so a grant changing outside it would move nothing, and a cache holding
        // the old rows would go on answering with rows the caller has since lost.
        _.CacheScope = _ => $"sample-{_.RequestServices.GetRequiredService<RegionGrants>().Version}";

        // Live queries: the /live pages. Off until a server says how many it will hold open,
        // which is also what maps the route — see /docs/live-queries.md.
        _.MaxSubscriptions = 100;

        // The interceptor above reports this server's own saves, at once and by entity. This
        // watches the database's change marker for everything it cannot see: a bulk update,
        // another node, a script run by hand.
        _.UseDeltaChanges<SampleContext>();

        // Commands: the /commands page and the /live pages' Reprice. Off until a server says
        // how many it will have in flight, which is also what maps the routes — see
        // /docs/commands.md.
        _.UseSampleCommands();

        // An AI agent's way in: the schema, queries and commands over MCP, at /mcp. Off
        // until a server says what an agent may do — see /docs/mcp.md.
        _.Mcp = ScryMcpAccess.ReadWrite;
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L59-L119' title='Snippet source file'>snippet source</a> | <a href='#snippet-serverRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`AddScry<TContext>` scans the model assembly once at startup (`ScryOptions.ModelAssembly`, which defaults to the assembly that declares `TContext`), builds the allow-list schema, and registers it as a singleton along with the `ScryProcessor`.

`AddPocoSource` supplies the rows for a `[QueryablePoco]` type, which has no table for the server to read. See [POCO sources](server.md#poco-sources) for the fixed and per-request forms.

Then map the endpoint:

<!-- snippet: mapScry -->
<a id='snippet-mapScry'></a>
```cs
app.MapScry("/api/query");
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L140-L142' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapScry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This maps the query endpoint, which accepts a serialized query and returns the projected rows, along with the `/stream`, `/batch` and `/attachment` endpoints beside it. The query endpoint accepts `POST`, with the query as the body, and `GET`, with the query [in the URL](wire-format.md#the-url-form) so that the response can be cached and revalidated. See [Server](server.md) for all options, and [Row policies](policies.md) for row-level filtering.


## 3. The client

Point at the model DLL:

<!-- snippet: clientModelPath -->
<a id='snippet-clientModelPath'></a>
```csproj
<!-- The server model, pointed at by path. NOT referenced. -->
<ScryModelDll>$(MSBuildThisFileDirectory)..\Sample.Model\bin\$(Configuration)\net11.0\Sample.Model.dll</ScryModelDll>
```
<sup><a href='/samples/Sample.WebClient/Sample.WebClient.csproj#L7-L10' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientModelPath' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

and add a build-ordering-only project reference:

```xml
<ItemGroup>
  <PackageReference Include="Scry.Client" />
  <!-- Build ordering only — NOT a real reference. -->
  <ProjectReference Include="..\Sample.Model\Sample.Model.csproj" ReferenceOutputAssembly="false" />
</ItemGroup>
```

The `Scry.Client` package includes the generator and the MSBuild targets that pass it the path, so those two lines are the whole setup. [Source generator](source-generator.md) covers what a project needs when it references `Scry.SourceGenerator` directly instead of through the package. [The model as a package](model-package.md) covers what changes when the model ships as a NuGet package rather than a project.

Register the client and the generated entry point:

<!-- snippet: clientRegistration -->
<a id='snippet-clientRegistration'></a>
```cs
var services = builder.Services;
services.AddHttpClient(
    "scry",
    _ => _.BaseAddress = new(builder.HostEnvironment.BaseAddress));
services.AddScryClient(
    "/api/query",
    _ => _.GetRequiredService<IHttpClientFactory>().CreateClient("scry"));
services.AddScoped<ScryQuery>();
```
<sup><a href='/samples/Sample.WebClient/Program.cs#L14-L23' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`AddScryClient` registers a `ScryClient` that sends requests to the given endpoint, using the `HttpClient` that the delegate resolves. Here that is a **named** client, so Scry's base address, and any handlers later added to its pipeline, stay separate from every other call the app makes. `ScryQuery` is generated into the `Scry.Generated` namespace.

The app reaches the factory through that delegate, and `Scry.Client` does not depend on it. So an app that does not otherwise need `Microsoft.Extensions.Http` does not pick it up by referencing Scry.

A shorter overload uses whichever `HttpClient` is registered in the container:

<!-- snippet: clientWasmRegistration -->
<a id='snippet-clientWasmRegistration'></a>
```cs
services.AddScoped(
    _ => new HttpClient
    {
        BaseAddress = new("https://localhost")
    });
services.AddScryClient("/api/query");
services.AddScoped<ScryQuery>();
```
<sup><a href='/samples/Sample.Tests/ClientRegistrationTests.cs#L19-L27' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientWasmRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This shortcut is reasonable in WebAssembly. There the browser backs `HttpClient`, there is exactly one, and it already points at the app's own origin. So a name has nothing to tell apart, and the app avoids carrying a `Microsoft.Extensions.Http` reference into the browser. Anywhere else, prefer a named client. Registering a bare `HttpClient` is discouraged outside WASM anyway, and a shared one may belong to another API, which Scry would then silently post to. A desktop or console client also has a socket pool and a DNS lifetime for the factory to manage, which the browser does not; see [Client hosts](clients.md).

Either way, the client is registered as **scoped**, not transient. It records the schema stamp that each response reports, and raises [`SchemaStaleDetected`](schema-versioning.md) at most once. A new instance for each injection would reset that state and never report drift. For the same reason, a typed client (`AddHttpClient<ScryClient>`) does not fit here: the factory registers typed clients as transient.


## 4. Write a query

Declare whatever shape the UI wants:

<!-- snippet: clientProjectionTypes -->
<a id='snippet-clientProjectionTypes'></a>
```cs
record EmployeeRow(string Name, Status Status, string? Manager, string Department);

record RegionSummary(string Region, decimal Total, int Count);
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L5-L9' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientProjectionTypes' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

then write ordinary LINQ:

<!-- snippet: clientQuery -->
<a id='snippet-clientQuery'></a>
```cs
employees = await Query
    .Employee
    .Where(_ => _.Active)
    .OrderBy(_ => _.Name)
    .Select(_ => new EmployeeRow(_.Name, _.Status, _.Manager!.Name, _.Department!.Name))
    .ToListAsync();
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L82-L89' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The client captures that query without executing it, serializes it to the wire AST, and sends it. The server validates it against the allow-list, rebinds it to the real `Employee` type, runs it through EF Core, and returns exactly the four projected columns.

Adding a query means writing more LINQ. It needs no new endpoint, no new contract and no server change.


## What comes for free

- `Salary` is marked `[QueryIgnore]`, so it is missing from `EmployeeQueryModel`, and no LINQ can reference it. If a hand-crafted request names `Salary`, the server's independent validation pass rejects it with `400`.
- The generator emits the `Status` enum again on the client, so comparing against `Status.FullTime` needs no model reference.
- `Department.Employees` is a `[QueryableCollection]`: a client can count it, test it with a predicate, or return its elements as a list one level deep, but cannot reach through it in a member path.

Next: [Writing queries](querying.md) for the full supported surface, or [Security model](security.md) for what is enforced and where.
