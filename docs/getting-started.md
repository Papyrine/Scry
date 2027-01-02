# Getting started

A solution that uses Scry has three projects:

| Project | References | Role |
| --- | --- | --- |
| **Model** | `Scry.Annotations`, `Microsoft.EntityFrameworkCore` | The EF Core `DbContext` and entities, annotated with the allow-list attributes. |
| **Server** | `Scry.Server`, an EF Core database provider, the model project | Hosts the `DbContext` and maps the query endpoint. |
| **Client** | `Scry.Client`, the model's built DLL *by path only* | Writes LINQ against the generated query models. |

The client does **not** reference the model. An MSBuild property points at the model's built DLL, and a source generator reads that file to write the query types. Nothing in the model is loaded or run on the client.


## Prerequisites

- The .NET 11 SDK. The model and the server target `net11.0`.
- A database with an EF Core provider. This page uses SQL Server.

The project files below leave out package versions, as [central package management](https://learn.microsoft.com/en-us/nuget/consume-packages/central-package-management) does. Without it, add a `Version` to each `PackageReference`. Keep every Scry package on the same version.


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
<sup><a href='/samples/Sample.Model/Entities/Employee.cs#L3-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableEntity' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`[Queryable]` opts the type in. Nothing is exposed without it. Every public readable property is then exposed, unless it is marked `[QueryIgnore]`.

The other two attributes here are optional. `Photo` is an [attachment](attachments.md), fetched on its own and never returned by a query. `Password` is [sensitive](annotations.md#sensitive), so its values are kept out of URLs and caches. [Annotations](annotations.md) covers every attribute.

The `DbContext` is an ordinary EF Core context. Scry needs no changes to it:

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

The model project is a class library that references `Scry.Annotations` and EF Core:

```xml
<ItemGroup>
  <PackageReference Include="Microsoft.EntityFrameworkCore" />
  <PackageReference Include="Scry.Annotations" />
</ItemGroup>
```


## 2. The server

The server is an ASP.NET Core project that references `Scry.Server`, the database provider and the model:

```xml
<ItemGroup>
  <PackageReference Include="Microsoft.EntityFrameworkCore.SqlServer" />
  <PackageReference Include="Scry.Server" />
  <ProjectReference Include="..\Model\Model.csproj" />
</ItemGroup>
```

Register the `DbContext`, then register Scry against it. Most models start with no options at all:

```cs
services.AddScry<StoreContext>(_ => { });
```

The sample model uses two features that need one line each:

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

- `AddPocoSource` supplies the rows of a `[QueryablePoco]`, a type with no table. See [POCO sources](server.md#poco-sources).
- `AddAttachmentPolicy` names the check that decides who may fetch an [attachment](attachments.md#the-policy). `HandbookPolicy` and `PhotoPolicy` are classes in the sample.

`AddScry` reads the model assembly once, at startup, to build the allow-list.

Then map the endpoint:

<!-- snippet: minimalMapScry -->
<a id='snippet-minimalMapScry'></a>
```cs
// Behind the app's own authentication: Scry adds none.
app.MapScry("/api/query").RequireAuthorization();
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L30-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-minimalMapScry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This maps the query endpoint and the routes beside it. [Mapping the endpoint](server.md#mapping-the-endpoint) lists them.

Scry has no authentication of its own. `RequireAuthorization()` puts every route behind the host's. To limit which rows each caller sees, add a [row policy](policies.md).


## 3. The client

The client references `Scry.Client`, and points at the model's DLL:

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

- `ScryModelDll` is the path the generator reads, relative to the client project. The framework folder in it is the model's, not the client's.
- The `ProjectReference` makes the model build first. `ReferenceOutputAssembly="false"` keeps it from becoming a real reference.

These lines are the whole setup. If the model comes from a NuGet package or another repository, leave out the `ProjectReference` and point `ScryModelDll` at the DLL. [The model as a package](model-package.md) shows how.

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

The first argument is the path the server passed to `MapScry`. The second gives Scry an `HttpClient`, here a named one that the rest of the app does not share. [Client hosts](clients.md) covers a shorter form for Blazor, and desktop, console and service clients.

`ScryQuery` is the generated entry point. A Razor component gets it by injection:

```razor
@inject ScryQuery Query
```

Import the two namespaces once, in `_Imports.razor`:

```razor
@using Scry
@using Scry.Generated
```

A code-behind file (`Index.razor.cs`) is plain C#, so it needs the same two as `using` directives.


## 4. Write a query

Declare the shape the UI wants:

<!-- snippet: clientProjectionTypes -->
<a id='snippet-clientProjectionTypes'></a>
```cs
record EmployeeRow(string Name, Status Status, string? Manager, string Department);

record RegionSummary(string Region, decimal Total, int Count);
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L5-L9' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientProjectionTypes' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Then write LINQ:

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

The client captures the query without running it and sends it to the server. The server checks it against the allow-list, runs it through EF Core, and returns the four projected columns.

Another query is more LINQ. It needs no new endpoint, contract or server change.


## What comes for free

- No client query can name `Salary`, because `[QueryIgnore]` leaves it out of the generated type. A hand-made request that names it is refused with a `400`.
- The `Status` enum is generated on the client too, so comparing against `Status.FullTime` needs no model reference.

Next:

- [Writing queries](querying.md): the LINQ a client can send.
- [Client hosts](clients.md): WPF, Windows Forms, console and service clients.
- [Live queries](live-queries.md): results that update when the data changes.
- [Commands](commands.md): writes.
- [Security model](security.md): what is enforced, and where.
