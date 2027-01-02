# The model as a package

A model is often shipped as a NuGet package. One team owns the entities and their `DbContext`, and the web app that serves them and the clients that query it each reference a version of the package. Scry needs nothing extra for this. The server references the package like any other. The client points the [source generator](source-generator.md) at the DLL inside the package, by path, exactly as it would point at a model project's build output. The only differences are how that path is found, and how the package itself is kept out of the client.

```mermaid
flowchart LR
    M[Model project] -- pack --> P[Model package]
    P -- "ordinary reference" --> S["Server<br/>compiles against the model<br/>and runs it"]
    P -- "restore<br/>ExcludeAssets=all" --> F["Package folder in the NuGet cache<br/>$(PkgSample_Model)"]
    F -- "ScryModelDll" --> G["Source generator<br/>reads the DLL by path"]
    G -- "Scry.Generated" --> C["Client<br/>compiles against the<br/>generated types only"]
```

The samples include a working example. `Sample.ModelPackageClient` is generated from `Sample.Model` packed into a local folder, and its build fails if the model or EF Core reaches it ([Sample](sample.md)).


## The client

<!-- snippet: modelPackageReference -->
<a id='snippet-modelPackageReference'></a>
```csproj
<ItemGroup>
  <!-- Downloaded for the generator to read. Nothing from it is compiled against or shipped. -->
  <PackageReference Include="Sample.Model"
                    ExcludeAssets="all"
                    PrivateAssets="all"
                    GeneratePathProperty="true" />
</ItemGroup>
<PropertyGroup>
  <!-- The model's own target framework, not this project's. -->
  <ScryModelDll>$(PkgSample_Model)\lib\net11.0\Sample.Model.dll</ScryModelDll>
</PropertyGroup>
```
<sup><a href='/samples/Sample.ModelPackageClient/Sample.ModelPackageClient.csproj#L19-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-modelPackageReference' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each part of the reference does one job:

- **`ExcludeAssets="all"`**: the package is downloaded for the generator to read, and nothing from it is compiled against or shipped. NuGet applies this to everything the package brings with it, so EF Core and its database provider stay out too. It draws the same boundary that `ReferenceOutputAssembly="false"` draws for a model project ([The path-not-reference design](source-generator.md#the-path-not-reference-design)). A plain `PackageReference` would make the model a real reference of the client: compiled against, shipped, and, for a Blazor WebAssembly client, downloaded by every browser along with EF Core.
- **`PrivateAssets="all"`**: no project that references the client inherits the package. That includes the server that hosts a WebAssembly client, and anything that consumes a client that is itself packed.
- **`GeneratePathProperty="true"`**: restore defines `$(Pkg…)` as the package's folder in the NuGet cache. The property is named after the package, with each `.` replaced by `_`. Restore writes it to `obj/*.nuget.g.props`, which loads before the project body, so `ScryModelDll` can be built from it.
- **`lib\net11.0`** is the framework the *model* targets (the build the server runs), not the client's framework.

No project reference for build ordering is needed, because restore puts the DLL in place before anything builds. The generator reads the model again whenever the DLL's content changes ([Why the DLL is hashed](source-generator.md#why-the-dll-is-hashed)), and a package's content changes only with its version.

With the `Scry.Client` package, that is the whole client setup. The sample also writes out the generator wiring, but only because it references `Scry.Client` as a project ([Project references instead of the package](source-generator.md#project-references-instead-of-the-package)).


## One version on both sides

The server and every client must read the same model, or each client reports itself stale. With [central package management](https://learn.microsoft.com/en-us/nuget/consume-packages/central-package-management), the model's version is written once, in `Directory.Packages.props`, so the server and the clients built in the same repository always use the same version. A client built anywhere else, such as a desktop app or another repository, has to update its own reference to the new version. Until that client ships, a deployed client generated against the earlier version keeps working through additive changes, and the schema stamp tells it that it is behind ([Detecting a stale client](schema-versioning.md#detecting-a-stale-client)).

Keep Scry's own packages on one version too. The model package is compiled against `Scry.Annotations`, the server reads it with `Scry.Server`, and the client reads it with the generator inside `Scry.Client`. All three read the same attributes, so they should all be on the same Scry version.


## The server

The server references the model package as an ordinary dependency. Scry reads the annotated types from the model assembly, which is the `DbContext`'s own assembly unless `ScryOptions.ModelAssembly` names another. If the package ships the entities and the host declares the context, or the host derives its own context from one the package declares, set `ModelAssembly` to the package's assembly:

```cs
builder.Services.AddScry<StoreContext>(_ =>
    _.ModelAssembly = typeof(Customer).Assembly);
```

If the assembly has nothing opted in, the server refuses to start and names the assembly it read, rather than serving a model with no sources ([Server](server.md#registration)).


## Comments

The model's [comments](source-generator.md#comments) travel in the package, where the model's project has `GenerateDocumentationFile` on: `dotnet pack` puts `Model.xml` beside `Model.dll`, in `lib/{framework}`, which is where the generator looks. A package made from a `.nuspec` has to list the file itself. The client needs nothing, since `ExcludeAssets="all"` leaves the file in the package's folder along with the DLL.

Where the client is built with `NUGET_XMLDOC_MODE` set to `skip`, as the .NET SDK's container images set it, restore leaves XML files out of every package, and the client is generated without comments. Set it to `none` for that build.

A server that [sends comments](server.md#describing-the-models-comments) reads them beside the assembly it runs, and a build does not copy a package's XML files there unless it is told to:

```xml
<PropertyGroup>
  <CopyDocumentationFilesFromPackages>true</CopyDocumentationFilesFromPackages>
</PropertyGroup>
```


## What the package has to hold

A client is generated from one assembly, the DLL that `ScryModelDll` names. At startup, the server refuses anything that a client generated from that assembly alone could never see ([Not exposed](annotations.md#not-exposed)). So the package's own assembly must contain:

- **Every opted-in type, and the bases its members come from.** A base class the model declares is read whether or not it opted in, including generic ones: `Order : Entity<int>` exposes `Entity`'s `Id` as an `int`. A base class in another package is not read, so a member inherited from one is refused until it is hidden or declared in the model ([Inheritance](annotations.md#inheritance)).
- **Every enum an exposed member uses, and every class a command returns as its result.**
- **Every attribute an override needs.** A member that overrides one declared in another assembly must repeat each attribute that declaration carries from the list in [Inheritance](annotations.md#inheritance).

`Scry.Annotations` targets `net11.0`, so a package that references it does too.

**Keep `Scry.Server` out of the package.** A policy named by `[ReturnableWith]`, `[AttachmentWith]`, `[Masked<TPolicy>]`, or a command's or capability's `Policy` lives in the model, which makes the model depend on `Scry.Server`, and through it on the ASP.NET Core shared framework. `ExcludeAssets` keeps the server's assemblies out of a client, but not that framework reference, which NuGet passes on regardless. A Blazor WebAssembly client then fails to build, because there is no ASP.NET Core runtime for the browser. A policy registered in code instead, with `options.AddPolicy<TEntity, TPolicy>()`, `AddAttachmentPolicy`, `AddMaskPolicy`, `AddCommandPolicy` or `AddCapabilityPolicy`, lives in the server, and the package depends on nothing but `Scry.Annotations` and EF Core.


## Troubleshooting

**`Scry: the model assembly 'C:\lib\net11.0\…' was not found`, with the path starting at the root of a drive.** `$(Pkg…)` was empty: either the reference lacks `GeneratePathProperty="true"`, or the property name is spelled differently from the one restore generated. `obj/*.nuget.g.props` lists the names restore wrote.

**The client compiles against the model's types, or ships EF Core.** The reference lacks `ExcludeAssets="all"`.

**`NETSDK1082: There was no runtime pack for Microsoft.AspNetCore.App available for the specified RuntimeIdentifier 'browser-wasm'`.** The model package depends on `Scry.Server`, whose framework reference reaches a WebAssembly client through any reference to the package. Move the policies the model names into the server ([What the package has to hold](#what-the-package-has-to-hold)).

**The server starts with nothing to query.** It does not: it refuses to start, and names the assembly it read. Set `ScryOptions.ModelAssembly` to the package's assembly.
