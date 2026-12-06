# Source generator

The generator lives in `Scry.SourceGenerator`. It is not a standalone package. It is packed inside `Scry.Client` as an analyzer, so a client project that references `Scry.Client` already has it.


## Other languages

The generator is a Roslyn generator, so only a C# project can run it. A client written in another .NET language references a C# project whose only content is the generator's output. See [F#](fsharp.md) for the F# client in the sample. The TypeScript client has its own generator, which reads the server's introspection instead of the model DLL: see [TypeScript](typescript.md).


## The path-not-reference design

The generator reads the server model's **built DLL from disk** using `System.Reflection.Metadata`. The assembly is never referenced by the client project, never loaded into the compiler, and never executed. Only the allow-listed surface is extracted from its metadata tables.

This lets any .NET client (Blazor WebAssembly, WPF, Windows Forms, a console tool, a service) be strongly typed against a server-side EF Core model. EF Core, connection strings and the model's non-allow-listed members stay out of the client's dependency graph and its shipped output. The wiring below is the same for all of them; see [Client hosts](clients.md).


## Wiring

The client project needs two things. First, the path the generator reads:

<!-- snippet: clientModelPath -->
<a id='snippet-clientModelPath'></a>
```csproj
<!-- The server model, pointed at by path. NOT referenced. -->
<ScryModelDll>$(MSBuildThisFileDirectory)..\Sample.Model\bin\$(Configuration)\net11.0\Sample.Model.dll</ScryModelDll>
```
<sup><a href='/samples/Sample.WebClient/Sample.WebClient.csproj#L7-L10' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientModelPath' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A relative path is resolved against the project directory before the compiler sees it. The generator runs inside the compiler process, whose working directory is not the project's, so an unresolved relative path would point at a file that does not exist. If one does reach the generator, it reports `SCRY001` instead of generating nothing.

Second, a project reference that exists purely for **build ordering**:

```xml
<ProjectReference Include="..\Sample.Model\Sample.Model.csproj" ReferenceOutputAssembly="false" />
```

`ReferenceOutputAssembly="false"` adds only the ordering constraint, not an assembly reference. Without this project reference, the generator races the model build and reads a stale or missing DLL.

A model shipped as a NuGet package is pointed at the same way, with a path built from the folder restore put the package in. It needs no ordering reference: see [The model as a package](model-package.md).

Everything else is supplied by the `buildTransitive/Scry.Client.targets` file that ships in the `Scry.Client` package:

<!-- snippet: buildTransitiveProps -->
<a id='snippet-buildTransitiveProps'></a>
```targets
<!--
  Resolved against the project before the compiler sees it. The generator runs inside the compiler
  process, whose working directory is not the project's, so a relative path that passes the Exists
  checks below would reach it as a file that does not exist.
-->
<PropertyGroup Condition="'$(ScryModelDll)' != ''">
  <ScryModelDll>$([MSBuild]::NormalizePath('$(MSBuildProjectDirectory)', '$(ScryModelDll)'))</ScryModelDll>
</PropertyGroup>

<ItemGroup>
  <CompilerVisibleProperty Include="ScryModelDll" />
  <CompilerVisibleProperty Include="ScryModelStamp" />
</ItemGroup>

<Target Name="ComputeScryStamp"
        AfterTargets="ResolveProjectReferences"
        BeforeTargets="GenerateMSBuildEditorConfigFile;CoreCompile"
        Condition="'$(ScryModelDll)' != '' and Exists('$(ScryModelDll)')">
  <GetFileHash Files="$(ScryModelDll)" Algorithm="SHA256">
    <Output TaskParameter="Hash" PropertyName="ScryModelStamp" />
  </GetFileHash>
</Target>

<Target Name="EnsureScryModel"
        BeforeTargets="CoreCompile"
        Condition="'$(ScryModelDll)' != '' and !Exists('$(ScryModelDll)')">
  <Error Text="Scry: the model assembly '$(ScryModelDll)' was not found.
A model project: reference it with ReferenceOutputAssembly=&quot;false&quot; so it builds first.
A model package: reference it with GeneratePathProperty=&quot;true&quot;, and build the path from the
Pkg property that generates (see obj/*.nuget.g.props).
See https://github.com/Papyrine/Scry/blob/main/docs/model-package.md" />
</Target>
```
<sup><a href='/src/Scry.Client/buildTransitive/Scry.Client.targets#L13-L46' title='Snippet source file'>snippet source</a> | <a href='#snippet-buildTransitiveProps' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Why the stamp

Roslyn's incremental pipeline can only see inputs that are declared to it. The DLL is read out of band, so from Roslyn's point of view the input is only a *path string*, and the path does not change when the file's contents do. A build that changes the model but not its location would leave the generator's cached output in place.

`ComputeScryStamp` hashes the DLL and exposes the hash as a second compiler-visible property. The generator combines path and stamp into one pipeline input, so the model is re-read exactly when its contents change, and not otherwise.

The extracted model is then compared structurally (via `EquatableArray<T>`). A change to the model assembly that leaves the *queryable surface* untouched, such as an unrelated method or a private field, does not trigger regeneration downstream.

So there are two checks between a model build and a regenerated client: a content stamp and a structural comparison. Only a change that passes both re-emits code:

```mermaid
flowchart TD
    A[Model project builds first<br/>ReferenceOutputAssembly=false] --> B[ComputeScryStamp<br/>hashes the dll, SHA-256]
    B --> C[path + stamp<br/>= one Roslyn pipeline input]
    C --> D{Stamp changed<br/>since last build?}
    D -- No --> Z[Serve cached output<br/>generator does not re-run]
    D -- Yes --> E[Re-read metadata,<br/>extract queryable surface]
    E --> F{Queryable surface changed?<br/>EquatableArray compare}
    F -- No --> Z
    F -- Yes --> G[Regenerate client code]
```


### Project references instead of the package

A project that references the Scry projects directly (as the sample and integration tests do) does not import the targets file, so it writes the wiring out explicitly:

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
  <GetFileHash Files="$(ScryModelDll)" Algorithm="SHA256">
    <Output TaskParameter="Hash" PropertyName="ScryModelStamp" />
  </GetFileHash>
</Target>
```
<sup><a href='/samples/Sample.WebClient/Sample.WebClient.csproj#L29-L51' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientGeneratorWiring' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## What is emitted

Everything is emitted into the `Scry.Generated` namespace.


### One query model per source

`{TypeName}QueryModel.g.cs`:

<!-- snippet: GeneratorTests.EntitiesViewPocoAndEnum#EmployeeQueryModel.g.verified.cs -->
<a id='snippet-GeneratorTests.EntitiesViewPocoAndEnum#EmployeeQueryModel.g.verified.cs'></a>
```cs
//HintName: EmployeeQueryModel.g.cs
// <auto-generated/>
#nullable enable
#pragma warning disable CS0612, CS0618
namespace Scry.Generated;

/// <summary>Client query model for the 'Employee' entity source.</summary>
[global::Scry.ScryModel("Employee", "Id", "Name", "Status", "Active", "ManagerId", "Avatar")]
public class EmployeeQueryModel
{
    public int Id { get; init; }
    public string Name { get; init; } = null!;
    public Status Status { get; init; }
    public bool Active { get; init; }
    public int? ManagerId { get; init; }
    public EmployeeQueryModel? Manager { get; init; }
    public byte[] Avatar { get; init; } = null!;
}
```
<sup><a href='/src/Scry.SourceGenerator.Tests/GeneratorTests.EntitiesViewPocoAndEnum%23EmployeeQueryModel.g.verified.cs#L1-L18' title='Snippet source file'>snippet source</a> | <a href='#snippet-GeneratorTests.EntitiesViewPocoAndEnum#EmployeeQueryModel.g.verified.cs' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Note what is *absent*: `Salary` is `[QueryIgnore]`. A navigation appears only if the type it reaches is itself opted in.

Properties are `init`-only. A reference navigation is emitted as a nullable reference to the *other query model*, so `e.Manager!.Name` type-checks and traverses. A non-nullable `string` gets ` = null!;` to satisfy nullable analysis.


### Re-emitted enums

`ScryEnums.g.cs` contains every enum in the model that an exposed member can reach, with its members in declaration order. A [BCL enum](annotations.md#scalars) used as a member's type is left out, since every client already has it:

<!-- snippet: GeneratorTests.EntitiesViewPocoAndEnum#ScryEnums.g.verified.cs -->
<a id='snippet-GeneratorTests.EntitiesViewPocoAndEnum#ScryEnums.g.verified.cs'></a>
```cs
//HintName: ScryEnums.g.cs
// <auto-generated/>
#nullable enable
#pragma warning disable CS0612, CS0618
namespace Scry.Generated;

public enum Status
{
    FullTime = 0,
    PartTime = 1,
    Contractor = 2,
}
```
<sup><a href='/src/Scry.SourceGenerator.Tests/GeneratorTests.EntitiesViewPocoAndEnum%23ScryEnums.g.verified.cs#L1-L13' title='Snippet source file'>snippet source</a> | <a href='#snippet-GeneratorTests.EntitiesViewPocoAndEnum#ScryEnums.g.verified.cs' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This is why the client can write `e.Status == Status.FullTime` without referencing the model.


### The entry point

`ScryQuery.g.cs` exposes one `IQueryable<T>` per allow-listed source:

<!-- snippet: GeneratorTests.EntitiesViewPocoAndEnum#ScryQuery.g.verified.cs -->
<a id='snippet-GeneratorTests.EntitiesViewPocoAndEnum#ScryQuery.g.verified.cs'></a>
```cs
//HintName: ScryQuery.g.cs
// <auto-generated/>
#nullable enable
#pragma warning disable CS0612, CS0618
global using global::Scry.Linq;
namespace Scry.Generated;

/// <summary>Entry point for writing LINQ queries against the allow-listed sources.</summary>
public sealed class ScryQuery
{
    /// <summary>
    /// A hash of the queryable surface this client was generated against. Attached to each
    /// request so the server can identify a client generated against a different model.
    /// </summary>
    public const string SchemaStamp = "zzQQ3191-q-LlvCa";

    global::Scry.ScryClient client;

    public ScryQuery(global::Scry.ScryClient client)
    {
        this.client = client;
        client.SchemaStamp = SchemaStamp;
    }

    public global::System.Linq.IQueryable<EmployeeQueryModel> Employee =>
        client.Source<EmployeeQueryModel>("Employee", ["Id", "Name", "Status", "Active", "ManagerId", "Avatar"]);

    public global::System.Linq.IQueryable<EmployeeSummaryQueryModel> EmployeeSummary =>
        client.Source<EmployeeSummaryQueryModel>("EmployeeSummary", ["Department", "Headcount"]);

    public global::System.Linq.IQueryable<HolidayQueryModel> Holiday =>
        client.Source<HolidayQueryModel>("Holiday", ["Name", "Date"]);
}
```
<sup><a href='/src/Scry.SourceGenerator.Tests/GeneratorTests.EntitiesViewPocoAndEnum%23ScryQuery.g.verified.cs#L1-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-GeneratorTests.EntitiesViewPocoAndEnum#ScryQuery.g.verified.cs' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each source passes its **scalar member names** to `Source`. A query with no `Select` projects those members, so the client names its own response keys instead of leaving the server to choose them. This is what lets a member renamed on the server still round-trip to a client that is already deployed ([Renaming](annotations.md#renaming)). Navigations are excluded, which matches the server's own default projection.

Register it alongside the client:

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


## Type mapping

| Model member type | Generated |
| --- | --- |
| `bool`, `char`, `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double` | the C# keyword |
| `string` | `string` (with ` = null!;`) |
| `byte[]` | `byte[]` (with ` = null!;`) |
| `decimal` | `decimal` |
| `DateTime`, `DateOnly`, `TimeOnly`, `DateTimeOffset`, `TimeSpan`, `Guid` | `global::System.X` |
| an `enum` declared in the model | the enum name, its members with their values, its underlying type, and `[Flags]`, re-emitted into `ScryEnums.g.cs` |
| `DayOfWeek`, `DateTimeKind`, `HttpStatusCode` | `global::System.X` (`global::System.Net.HttpStatusCode`), not re-emitted: every client already has them ([BCL enums](annotations.md#scalars)) |
| another opted-in type | `{Type}QueryModel?` |
| a [`[QueryableCollection]`](annotations.md#collections) of an opted-in type, or of values | `global::System.Collections.Generic.IReadOnlyList<T>` (with ` = null!;`), where `T` is `{Type}QueryModel` or the value's type |
| a `byte[]` marked [`[Attachment]`](attachments.md) | `global::Scry.ScryAttachment` (with ` = null!;`) |
| a nullable value type | the above with `?` |
| a value type marked [`[Masked]`](masking.md) | the above with `?`, since a hidden value reads as null |
| anything else | omitted |


## Diagnostics

| ID | Severity | Meaning |
| --- | --- | --- |
| `SCRY001` | Error | Failed to read the Scry model assembly. The message carries the underlying reason. |
| `SCRY002` | Error | Two queryable types resolve to the same source name, or to the same query model name. |
| `SCRY003` | Error | A source name cannot be written as a C# property name. |
| `SCRY004` | Error | An [`[Attachment]`](annotations.md#attachment) is not a `byte[]` member. |
| `SCRY005` | Error | An [`[Attachment]`](annotations.md#attachment) is on a type that is not a `[Queryable]` entity. |
| `SCRY006` | Error | An [`[Attachment]`](annotations.md#attachment) is combined with `[BinaryTransfer]`. |
| `SCRY007` | Error | A type with an [`[Attachment]`](annotations.md#attachment) has no key the generator can derive. |
| `SCRY008` | Error | A type carries more than one opt-in attribute ([Annotations](annotations.md)). |
| `SCRY009` | Error | A targeted [command](commands.md#declaring-a-command) targets a type that is not a `[Queryable]` entity. |
| `SCRY010` | Error | A targeted [command](commands.md#declaring-a-command) does not carry its target's key: the target has no derivable key, or the command has no key property of the key's type, or it has two. |
| `SCRY011` | Error | A generated name is used twice: by two commands, two capabilities, a command and a capability, two result classes, or a command named `client`. |
| `SCRY012` | Error | A [command](commands.md#declaring-a-command) name cannot be written as a C# member name. |
| `SCRY013` | Error | A command property carries `[QueryIgnore]`. Use [`[CommandIgnore]`](annotations.md#commandignore) instead. |
| `SCRY014` | Error | A command property's type cannot be sent. A payload property is a scalar, a model enum, a `byte[]`, a nullable of those, or a list of them. |
| `SCRY015` | Error | A command's [result](annotations.md#command) is not declared in the model assembly, is generic, or has a property a result cannot carry. |
| `SCRY016` | Error | The `Can{Name}` or `WhyNot{Name}` member that a command or [capability](capabilities.md) adds to its target collides with a member the target already has. |
| `SCRY017` | Error | A `[Command]` class is abstract, generic, a struct, or has no public parameterless constructor. |
| `SCRY018` | Error | A generic type opts in. |
| `SCRY019` | Error | An enum or a result class is named with a reserved keyword. |
| `SCRY020` | Error | A targeted [capability](capabilities.md#declaring-a-capability) targets a type that is not a `[Queryable]` entity. |
| `SCRY021` | Error | A [capability](capabilities.md#declaring-a-capability) name cannot be written as a C# member name. |

`SCRY001` is reported when the DLL exists but cannot be parsed (because it is corrupt, truncated, or not a managed assembly), and when the path is relative. The shipped targets prevent the second case by resolving the path against the project. `SCRY001` also reports the problems the reader finds while walking the model. One is two enums reachable from the surface with the same type name. The other is a `new` member of a derived opted-in type that hides an inherited member of a different type: the derived model inherits the base's member, so the two sides would read one name as two types. The server rejects both at startup.

`SCRY018` rejects `[Queryable]`, `[QueryableView]`, `[QueryablePoco]` or `[QueryableComplex]` on an open generic type. Such a type has no members a client could name until its type parameters are filled in. Opt in the types that derive from it instead: a generic base declared in the model is read with the type arguments each derived type supplies ([Inheritance](annotations.md#inheritance)). The server rejects the same type at startup.

`SCRY002` catches two clashes that would otherwise emit a declaration twice, and show up as a `CS0102` in generated code the user cannot see. The message says which clash it found. Two types that resolve to one *source name* would emit duplicate properties on `ScryQuery`; give one of them a distinct [`Name`](annotations.md#naming-a-source). Two types with one *type name*, in two namespaces or nested in two types, would emit a single `{Type}QueryModel` class whatever each is named on the wire, because the query model is named after the type rather than the source. `Name` cannot tell them apart, so rename one of the types. The server rejects both clashes at startup.

`SCRY003` does the same for source names that are not valid identifiers. The entry point exposes each source as a property, and a name that cannot be written as a property name would emit a `ScryQuery` that does not parse. The server rejects the same names at startup, so the mistake is caught whichever side is built first. `SCRY003` also covers the names `ScryQuery` already uses for its own members (`SchemaStamp`, `client`, `Commands` where the model declares commands, and `ScryQuery` itself). Only the generator rejects those, since they clash with nothing on the server.

`SCRY019` applies the same rule to the types the generator emits under the model's own names: enums, and the result classes of commands. Each is declared in `Scry.Generated` with the name the model gives it, and a reserved keyword cannot be written as a type name. Like a source name, such a type is rejected rather than escaped with `@`. Escaping would not work: the server's description writes the enum's name without the `@`, so the generated name, and with it the schema stamp, would not match the server's. A member or an enum value named with a keyword is different: it is escaped ([Naming a source](annotations.md#naming-a-source)). A command named `client` is rejected as `SCRY011`, like a duplicate name. The `ScryCommands` facade sends every command through a field named `client`, and a method called `client` would shadow that field.

The `SCRY1xx` diagnostics come from the **LINQ analyzer**, which is packed in the same assembly and needs no separate reference. It reports queries that the closed operator set cannot express, at the call site instead of at translation time — see [LINQ coverage](linq-coverage.md#reported-at-compile-time).


## Troubleshooting

**Nothing is generated; `ScryQuery` does not exist.** The path in `ScryModelDll` is empty or does not resolve to an existing file, so the generator produces nothing at all instead of failing the build. Check the path against `$(Configuration)` and the model's target framework. The usual cause is a `Release` client pointing at a `Debug` model path. With the NuGet package, the `EnsureScryModel` target catches a path that is set but points at no file, and fails the build with:

```
Scry: the model assembly '...' was not found.
A model project: reference it with ReferenceOutputAssembly="false" so it builds first.
A model package: reference it with GeneratePathProperty="true", and build the path from the
Pkg property that generates (see obj/*.nuget.g.props).
See https://github.com/Papyrine/Scry/blob/main/docs/model-package.md
```

An empty `ScryModelDll` is not an error. A project can reference `Scry.Client` without generating anything, as an F# client does through its query models project ([F#](fsharp.md)).

**A source is missing from `ScryQuery`.** The type is not opted in. Add `[Queryable]`, `[QueryableView]`, or `[QueryablePoco]` — see [Annotations](annotations.md).

**A property is missing from a query model.** It is `[QueryIgnore]`d, has no public instance getter, or its type is neither a scalar nor another opted-in type. A collection navigation is omitted unless it is marked [`[QueryableCollection]`](annotations.md#collections).

**Generated code is stale after changing the model.** The stamp exists to prevent this, so first confirm that the model project actually rebuilt. In Rider or Visual Studio the analyzer host caches generator assemblies, and a restart clears the cache. The generator's `AssemblyVersion` follows the package version, so that an upgraded package gets a distinct identity instead of the host running a cached, outdated generator.

**Build order flakiness in CI.** Confirm the `ReferenceOutputAssembly="false"` project reference is present. Without it, nothing makes the model build before the client compiles. A [solution-level build dependency](https://learn.microsoft.com/en-us/visualstudio/ide/how-to-create-and-remove-project-dependencies) (`<BuildDependency>` in `.slnx`, `ProjectDependencies` in `.sln`) is not a substitute. It applies only when the build starts from that solution, so building the client project directly, or from another solution, loses the ordering.


## Reading generated code

Add this to the client project to write the generated files to disk:

```xml
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>$(BaseIntermediateOutputPath)Generated</CompilerGeneratedFilesOutputPath>
</PropertyGroup>
```
