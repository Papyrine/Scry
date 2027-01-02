# Getting started

A solution that uses Scry has three projects:

| Project | References | Role |
| --- | --- | --- |
| **Model** | `Scry.Annotations`, `Microsoft.EntityFrameworkCore` | The EF Core `DbContext` and entities, annotated with the allow-list attributes. |
| **Server** | `Scry.Server`, an EF Core database provider, the model project | Hosts the `DbContext` and maps the query endpoint. |
| **Client** | `Scry.Client`, the model's built DLL *by path only* | Writes LINQ against the generated query models. |

The client does **not** reference the model. It points at the model's built DLL with an MSBuild property, and the source generator reads that file as metadata. Nothing from the model assembly is loaded, referenced, or executed on the client, and only the allow-listed surface reaches the generated code.


## Prerequisites

- The .NET 11 SDK. The model and the server target `net11.0`.
- A database that EF Core supports, and its EF Core provider. The examples on this page use SQL Server.
- To run this repository's own [sample](sample.md): SQL Server LocalDB, which runs on Windows only.

The project files below leave out package versions, as a solution with [central package management](https://learn.microsoft.com/en-us/nuget/consume-packages/central-package-management) does: each version is set once, in `Directory.Packages.props`. Without it, add a `Version` to each `PackageReference`. Keep every Scry package on the same version.


## 1. The model

<!-- snippet: queryableEntity -->
<a id='snippet-queryableEntity'></a>
```cs
/// <summary>Someone who works here, or did.</summary>
[Queryable]
public class Employee
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public Status Status { get; set; }

    /// <summary>False once they have left.</summary>
    public bool Active { get; set; }

    /// <summary>The day they started.</summary>
    public DateOnly Created { get; set; }

    public int? ManagerId { get; set; }

    /// <summary>Who they report to, or <see langword="null"/> for someone who reports to nobody.</summary>
    public Employee? Manager { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    // Never returned by a query: a client fetches the bytes by row key, under a check the server registers.
    [Attachment(ContentType = "image/svg+xml")]
    public byte[]? Photo { get; set; }

    // Never exposed to clients.
    [QueryIgnore]
    public decimal Salary { get; set; }

    // Queryable, but its values never travel in a URL or sit in a cache.
    [Sensitive]
    public string Password { get; set; } = "";
}
```
<sup><a href='/samples/Sample.Model/Entities/Employee.cs#L3-L38' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableEntity' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`[Queryable]` opts the type in; nothing is exposed without it. Every public readable property of the type is then exposed unless it is marked `[QueryIgnore]`. `Photo` is an [attachment](attachments.md): no query returns it, and a client fetches it by row key. `Password` is [sensitive](annotations.md#sensitive): queryable, but its values are kept out of URLs and caches. See [Annotations](annotations.md) for views, POCOs, and the exact member rules.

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

The model project is a class library that references `Scry.Annotations` alongside EF Core:

```xml
<ItemGroup>
  <PackageReference Include="Microsoft.EntityFrameworkCore" />
  <PackageReference Include="Scry.Annotations" />
</ItemGroup>
```

`Scry.Annotations` targets `net11.0`, so the model does too.


## 2. The server

The server is an ASP.NET Core project (`Microsoft.NET.Sdk.Web`). It references `Scry.Server`, the database provider, and the model project as usual:

```xml
<ItemGroup>
  <PackageReference Include="Microsoft.EntityFrameworkCore.SqlServer" />
  <PackageReference Include="Scry.Server" />
  <ProjectReference Include="..\Model\Model.csproj" />
</ItemGroup>
```

Register the `DbContext` as usual, then register Scry against it:

<!-- snippet: minimalServerRegistration -->
<a id='snippet-minimalServerRegistration'></a>
```cs
var services = builder.Services;
services.AddDbContext<SampleContext>(_ => _.UseSqlServer(connectionString));
services.AddScry<SampleContext>(_ =>
{
    // Holiday is a [QueryablePoco]: it has no table, so the server is given its rows.
    _.AddPocoSource(Holiday.Seed());

    // Department.Handbook and Employee.Photo are [Attachment]s, and each needs a policy
    // saying who may fetch it.
    _.AddAttachmentPolicy<Department, HandbookPolicy>();
    _.AddAttachmentPolicy<Employee, PhotoPolicy>();
});
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L10-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-minimalServerRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`AddScry<TContext>` scans the model assembly once at startup (`ScryOptions.ModelAssembly`, which defaults to the assembly that declares `TContext`), builds the allow-list schema, and registers it as a singleton along with the `ScryProcessor`.

The two lines inside are what the sample model requires before the server will start:

- `AddPocoSource` supplies the rows for a `[QueryablePoco]` type, which has no table for the server to read. See [POCO sources](server.md#poco-sources) for the fixed and per-request forms.
- `AddAttachmentPolicy` names the check that decides who may fetch an [attachment](attachments.md). `HandbookPolicy` and `PhotoPolicy` are the sample's own `IAttachmentPolicy<T>` classes.

A model with neither passes an empty delegate: `AddScry<StoreContext>(_ => { })`. Each feature in the rest of these docs adds a line inside the delegate when it is wanted.

Then map the endpoint:

<!-- snippet: minimalMapScry -->
<a id='snippet-minimalMapScry'></a>
```cs
// Behind the app's own authentication: Scry adds none.
app.MapScry("/api/query").RequireAuthorization();
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L30-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-minimalMapScry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This maps the query endpoint, which accepts a serialized query and returns the projected rows, along with the `/stream`, `/batch` and `/attachment` endpoints beside it. The query endpoint accepts `POST`, with the query as the body, and `GET`, with the query [in the URL](wire-format.md#the-url-form) so that the response can be cached and revalidated. `/batch` accepts both as well. Turning on [live queries](live-queries.md) or [commands](commands.md) maps their routes as well, and a model that declares a [capability](capabilities.md) adds `/capabilities` ([Mapping the endpoint](server.md#mapping-the-endpoint) lists every route).

`RequireAuthorization()` puts every route behind the host's own authentication and authorization, registered as for any other ASP.NET Core endpoint (`AddAuthentication`, `AddAuthorization`). Scry adds none of its own. See [Server](server.md) for all options, and [Row policies](policies.md) for row-level filtering.


## 3. The client

The client references `Scry.Client`, and points at the model's built DLL instead of referencing it:

```xml
<PropertyGroup>
  <!-- The model's built DLL, read by the generator. The framework folder is the model's. -->
  <ScryModelDll>..\Model\bin\$(Configuration)\net11.0\Model.dll</ScryModelDll>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="Scry.Client" />
  <!-- Build ordering only: the model builds first, and nothing from it is referenced. -->
  <ProjectReference Include="..\Model\Model.csproj" ReferenceOutputAssembly="false" />
</ItemGroup>
```

- `ScryModelDll` is the path the generator reads. A relative path is resolved against the client project's folder. The framework folder in it is the model's, not the client's, so a `net11.0-windows` desktop client reads the same `net11.0` DLL as a Blazor client.
- The `ProjectReference` with `ReferenceOutputAssembly="false"` makes the model build before the client compiles, and adds no reference. Without it, a clean build reads a missing or stale DLL.

The `Scry.Client` package brings the generator and the MSBuild targets that hand it the path, so these lines are the whole setup. [Source generator](source-generator.md) covers what a project needs when it references `Scry.SourceGenerator` directly instead of through the package.

A client that does not build the model itself points `ScryModelDll` at a DLL that exists before the client compiles, and leaves out the `ProjectReference`:

- **A model shipped as a NuGet package**: reference the package with `ExcludeAssets="all"`, so that nothing from it is compiled against or shipped, and build the path from the folder restore puts it in. See [The model as a package](model-package.md).
- **A model built somewhere else**, such as another repository's build output: point `ScryModelDll` at the file. If it is missing, the build stops with an error that names the path. The generator reads the file again whenever its content changes.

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

`AddScryClient` registers a **scoped** `ScryClient` that sends requests to the given endpoint, the path the server passed to `MapScry`, over the `HttpClient` that the delegate resolves. Here that is a **named** client, so Scry's base address, and any handlers later added to its pipeline, stay separate from every other call the app makes. Blazor WebAssembly can use a shorter overload that takes the container's `HttpClient` instead, as long as the app adds no handler to Scry's requests. [Client hosts](clients.md) covers that overload, why the client is scoped, and what a desktop, console or service client does differently.

`ScryQuery` is generated into the `Scry.Generated` namespace, and takes the `ScryClient` in its constructor. A Razor component gets it by injection:

```razor
@inject ScryQuery Query
```

with the two namespaces imported once for every component, in `_Imports.razor`:

```razor
@using Scry
@using Scry.Generated
```

`Scry.Generated` holds `ScryQuery` and the query models, and `Scry` the client's own types, such as `ScryPage<T>`. A code-behind file (`Index.razor.cs`) is plain C#, so it needs the same two namespaces as `using` directives, or as `global using` lines in one file of the project. The async terminals need no `using` ([Namespaces](clients.md#namespaces)). Outside a Razor component, resolve `ScryQuery` from the container, or construct it over a `ScryClient` ([Without a container](clients.md#without-a-container)).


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

Next:

- [Writing queries](querying.md) for the full supported surface.
- [Client hosts](clients.md) for a WPF, Windows Forms, console or service client.
- [Live queries](live-queries.md) for a query whose answer is sent again when it changes.
- [Commands](commands.md) for writes.
- [Security model](security.md) for what is enforced and where.
