# Source generator

The generator lives in `Scry.SourceGenerator`. It is not a standalone package. It is packed inside `Scry.Client` as an analyzer, so a client project that references `Scry.Client` already has it. It runs only in a C# project ([Other languages](#other-languages)).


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

<Target Name="EnsureScryModel"
        BeforeTargets="CoreCompile"
        Condition="'$(ScryModelDll)' != '' and !Exists('$(ScryModelDll)')">
  <Error Text="Scry: the model assembly '$(ScryModelDll)' was not found.
A model project: reference it with ReferenceOutputAssembly=&quot;false&quot; so it builds first.
A model package: reference it with GeneratePathProperty=&quot;true&quot;, and build the path from the
Pkg property that generates (see obj/*.nuget.g.props).
See https://github.com/WebScry/Scry/blob/main/docs/model-package.md" />
</Target>
```
<sup><a href='/src/Scry.Client/buildTransitive/Scry.Client.targets#L13-L58' title='Snippet source file'>snippet source</a> | <a href='#snippet-buildTransitiveProps' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Why the DLL is hashed

Two different hashes appear on this page, and they answer different questions:

- The **DLL hash** is the SHA-256 of the model DLL's bytes, followed by that of the [XML file](#comments) beside it where there is one. The `ComputeScryStamp` target computes it on every build and passes it to the generator as the `ScryModelStamp` property. It decides whether the generator reads the model again.
- The **schema stamp** is a hash of the queryable surface: the sources, members, enums, commands and capabilities a client can name. The generator writes it into the generated code as `ScryQuery.SchemaStamp`, and the client sends it with every request so the server can tell a client generated against another model ([Schema versioning](schema-versioning.md)).

A rebuild of the model that changes nothing a client can name changes the DLL hash and leaves the schema stamp as it was.

The DLL hash exists because Roslyn's incremental pipeline can only see inputs that are declared to it. The DLL is read out of band, so from Roslyn's point of view the input is only a *path string*, and the path does not change when the file's contents do. A build that changes the model but not its location would leave the generator's cached output in place.

So the hash is exposed as a second compiler-visible property, and the generator combines the path and the DLL hash into one pipeline input. The model is re-read when the DLL's contents or its path change, and not otherwise.

The model's comments are in a file of their own, and an edit to one need not change the DLL: it does only through the checksum of the PDB, where the build makes one. So that file is hashed as well.

The extracted model is then compared structurally (via `EquatableArray<T>`). A change to the model assembly that leaves the *queryable surface* and its comments untouched, such as an unrelated method, a private field or a comment on a hidden member, does not trigger regeneration downstream.

So there are two checks between a model build and a regenerated client: the DLL hash and a structural comparison. Only a change that passes both re-emits code:

```mermaid
flowchart TD
    A[Model project builds first<br/>ReferenceOutputAssembly=false] --> B[ComputeScryStamp<br/>hashes the DLL, and the XML<br/>beside it, SHA-256]
    B --> C[path + DLL hash<br/>= one Roslyn pipeline input]
    C --> D{Path or DLL hash changed<br/>since the generator last ran?}
    D -- No --> Z[Keep the generated code<br/>the DLL is not read]
    D -- Yes --> E[Re-read metadata,<br/>extract queryable surface]
    E --> F{Queryable surface, or a<br/>comment on it, changed?<br/>EquatableArray compare}
    F -- No --> Y[Keep the generated code<br/>the DLL was read,<br/>nothing is emitted]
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

The model this was generated from also gives `Employee` a `decimal Salary` marked `[QueryIgnore]`, which is absent. A navigation appears only if the type it reaches is itself opted in.

Properties are `init`-only. A reference navigation is emitted as a nullable reference to the *other query model*, so `e.Manager!.Name` type-checks and traverses. A `string` gets ` = null!;` to satisfy nullable analysis. So does a `string?`: a query model does not say whether a reference-typed member can be null, since its types are the ones the server's description and the schema stamp use, which carry no nullable annotation. There are two exceptions, neither of them in the stamp. A `string` or `byte[]` marked [`[Masked]`](masking.md) is emitted as `string?` or `byte[]?`, however the model declares it, since a hidden value reads as null. A command or result property declared `string?` is emitted as `string?`, so a sender can leave it unset.

A query model for a derived type inherits its base's query model, so `OfType` can narrow to it on the client ([Inheritance](annotations.md#inheritance)). A [`[QueryableComplex]`](annotations.md#queryablecomplex) type gets a query model too, reached through the navigations that use it, but no entry point.

Two attributes on a query model tell the client how to write requests from it:

- `[ScryModel]` names the source the model stands for and lists its scalar members. A query that changes which row it reads, by narrowing with `OfType` or flattening with `SelectMany`, takes the new source's name and default projection from it. A complex type's model has none.
- `[ScrySensitive]` is on a type or member the model marks [`[Sensitive]`](annotations.md#sensitive), so the client sends a query comparing it with a constant as a body rather than a URL.

The server trusts neither: on every request it resolves the source name against its allow-list, and works out sensitivity from its own model.


### Re-emitted enums

`ScryEnums.g.cs` contains every enum in the model that an exposed member, a command's payload or a command's result can reach, with its members in declaration order. A [BCL enum](annotations.md#scalars) used as a member's type is left out, since every client already has it:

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

`SchemaStamp` is the schema stamp described in [Why the DLL is hashed](#why-the-dll-is-hashed). Setting it on the client is what makes every request carry it.


### Commands and capabilities

A model that declares a [command](commands.md) or a [capability](capabilities.md) also gets `ScryCommands.g.cs`. It holds one class per command, named as the command and carrying its payload's properties, one class per result, and the `ScryCommands` facade, which `ScryQuery` exposes as `Query.Commands`. The facade has a method per command, which sends it and answers with its outcome, and a `Can{Name}` and `WhyNot{Name}` property per command and capability, which say whether this caller may send it, or has it, at all.

Each targeted command or capability also adds a `bool Can{Name}` and a `string? WhyNot{Name}` member to its target's query model. A query reads them like any other member, and the server computes them for each row from the policy.


## Comments

A documentation comment in the model is written on what is generated from it, so an editor shows a client's author what the model's author wrote. It needs one setting, in the model's project:

<!-- snippet: modelDocumentationFile -->
<a id='snippet-modelDocumentationFile'></a>
```csproj
<PropertyGroup>
  <!-- Writes the model's comments beside its DLL, where the generator and the server read them. -->
  <GenerateDocumentationFile>true</GenerateDocumentationFile>
  <!-- Without this, every public member that has no comment is a warning. -->
  <NoWarn>$(NoWarn);CS1591</NoWarn>
</PropertyGroup>
```
<sup><a href='/samples/Sample.Model/Sample.Model.csproj#L8-L15' title='Snippet source file'>snippet source</a> | <a href='#snippet-modelDocumentationFile' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`GenerateDocumentationFile` has the compiler write `Model.xml` beside `Model.dll`, and that is the file the generator reads. Nothing is needed in the client. With no such file, what is generated is exactly what it would be without this feature.

Given this in the model:

```cs
/// <summary>Something a customer bought.</summary>
[Queryable]
public class Order
{
    public int Id { get; set; }

    /// <summary>What the customer paid, tax included.</summary>
    public decimal Amount { get; set; }
}
```

the client gets this:

```cs
/// <summary>Something a customer bought.</summary>
/// <remarks>Client query model for the 'Order' entity source.</remarks>
[global::Scry.ScryModel("Order", "Id", "Amount")]
public class OrderQueryModel
{
    public int Id { get; init; }
    /// <summary>What the customer paid, tax included.</summary>
    public decimal Amount { get; init; }
}
```

A comment is carried from each opted-in type and each member of it a client can see, from an enum and its values, and from a [command](commands.md) or a [capability](capabilities.md), its properties and its result:

| In the model, a comment on | In the client, it is the summary of |
| --- | --- |
| A `[Queryable]`, `[QueryableView]` or `[QueryablePoco]` type | Its query model, and its entry point on `ScryQuery` |
| A `[QueryableComplex]` type | Its query model |
| A member | The same member. One declared on a base that did not opt in is on every query model that shows it. |
| An enum, and its values | The same enum, and its values |
| A command or its result, and their properties | The same class and properties, and the command's send method |
| A command or a capability | Nothing: it is in the *remarks* of `Can{Name}` and `WhyNot{Name}`, whose own summaries say what they answer |

Where the generator has a summary of its own to write, the model's comes first and the generator's moves to the remarks.

The same comments reach the [explorer](explorer.md) and the [TypeScript client](typescript.md) only from a server that is told to send them, with [`DescribeComments`](server.md#describing-the-models-comments).


### What is carried

Only `<summary>`, as plain text. `<remarks>` is left where it is, since that is where a model's author explains a type to the people who maintain it. Within a summary:

| In the comment | In the client |
| --- | --- |
| Text, `<c>`, `<code>`, and any element not listed here | Its text, with each run of whitespace one space |
| `<para>`, `<br/>` | A new paragraph |
| `<list>` | A paragraph for each item, starting `- ` |
| `<see langword="null"/>` | `null` |
| `<see href="…">label</see>` | The label, or the address where there is none |
| `<see cref="…"/>`, `<paramref name="…"/>` | The name of what it refers to, or `…` where a client cannot see that |
| `<inheritdoc/>` | The comment of the member it overrides, or of the interface member it implements |

A member that overrides another, or implements an interface's, and has no comment of its own takes that one's too, as an editor does. A type with no comment takes nobody's, unless it has an `<inheritdoc/>` and derives from a type a client can also see.

**A reference to something hidden loses its name.** `<see cref="Employee.Salary"/>`, where `Salary` is `[QueryIgnore]`, is written as `…`, and so is one to a type that is not opted in and one the compiler could not resolve. A name a client can see is written as the client knows it. Words are not checked: a comment that says in so many words what a hidden column holds tells the client that. Comments are written into the client's source, so read them as something published ([Security](security.md#1-default-deny-allow-list)).

A comment is never in the schema stamp. Correcting one reaches a client at its next build, and no deployed client is told that it is stale.


### When no comment shows

Nothing warns when comments are missing, since a client works as well without them. Check, in this order:

1. **Is `Model.xml` beside the DLL that `ScryModelDll` names?** It has the DLL's name, in the DLL's folder. Without it, `GenerateDocumentationFile` is off in the model's project, or only the DLL was copied from where it was built.
2. **Is the comment in that file?** The compiler leaves out a comment that is not well-formed XML, such as one with a bare `<` or `&`, and says so with warning `CS1570` in the model's build.
3. **Is it a `<summary>`?** Nothing else is carried.
4. **Did the model come from a package?** Restoring with `NUGET_XMLDOC_MODE=skip`, which the .NET SDK's container images set, leaves every package's XML files out. See [The model as a package](model-package.md#comments).
5. **Is it on the explorer, or on a TypeScript model?** Those are told by the server, which sends no comments until it is [asked to](server.md#describing-the-models-comments).

A file that cannot be read as XML is taken as no file at all.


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
| NodaTime's `Instant`, `LocalDate`, `LocalTime`, `LocalDateTime`, `OffsetDateTime` | `global::NodaTime.X`, so the client's project references the `NodaTime` package ([NodaTime](nodatime.md)) |
| another opted-in type | `{Type}QueryModel?` |
| a [`[QueryableCollection]`](annotations.md#collections) of an opted-in type, or of values | `global::System.Collections.Generic.IReadOnlyList<T>` (with ` = null!;`), where `T` is `{Type}QueryModel` or the value's type |
| a `byte[]` marked [`[Attachment]`](attachments.md) | `global::Scry.ScryAttachment` (with ` = null!;`) |
| a nullable value type | the above with `?` |
| a value type, `string` or `byte[]` marked [`[Masked]`](masking.md) | the above with `?` and no initializer, since a hidden value reads as null |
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
| `SCRY008` | Error | A type carries more than one of `[Queryable]`, `[QueryableView]`, `[QueryablePoco]`, `[QueryableComplex]`, `[Command]` and `[Capability]` ([Annotations](annotations.md)). |
| `SCRY009` | Error | A targeted [command](commands.md#declaring-a-command) targets a type that is not a `[Queryable]` entity. |
| `SCRY010` | Error | A targeted [command](commands.md#declaring-a-command) does not carry its target's key: the target has no derivable key, or the command has no key property of the key's type, or it has two. |
| `SCRY011` | Error | In a model with commands or capabilities, a name would be generated twice: a command, a result class or an enum is named like another of these, like a query model, or like `ScryQuery` or `ScryCommands`; two facade members share a name (a command and a capability share one set of names); or a command is named `client`. |
| `SCRY012` | Error | A [command](commands.md#declaring-a-command) name cannot be written as a C# member name. |
| `SCRY013` | Error | A command property carries `[QueryIgnore]`. Use [`[CommandIgnore]`](annotations.md#commandignore) instead. |
| `SCRY014` | Error | A command property's type cannot be sent. A payload property is a scalar, a model enum, a `byte[]`, a nullable of those, a list of them, or one [`ScryFile`](commands.md#files). |
| `SCRY015` | Error | A command's [result](annotations.md#command) is not declared in the model assembly, is generic, or has a property a result cannot carry. |
| `SCRY016` | Error | The `Can{Name}` or `WhyNot{Name}` member that a command or [capability](capabilities.md) adds to its target collides with a member the target already has. |
| `SCRY017` | Error | A `[Command]` class is abstract, generic, a struct, or has no public parameterless constructor. |
| `SCRY018` | Error | A generic type opts in. |
| `SCRY019` | Error | An enum or a result class is named with a reserved keyword. |
| `SCRY020` | Error | A targeted [capability](capabilities.md#declaring-a-capability) targets a type that is not a `[Queryable]` entity. |
| `SCRY021` | Error | A [capability](capabilities.md#declaring-a-capability) name cannot be written as a C# member name. |
| `SCRY022` | Error | A command's [file](commands.md#files) does not say what it takes: a `ScryFile` has no `[CommandFile]`, a `[CommandFile]` is on a property of another type, its size is not above zero, or one of its content types is not one. |

`SCRY001` is reported when the DLL exists but cannot be parsed (because it is corrupt, truncated, or not a managed assembly), and when the path is relative. The shipped targets prevent the second case by resolving the path against the project. `SCRY001` also reports the problems the reader finds while walking the model. One is two enums reachable from the surface with the same type name. The other is a `new` member of a derived opted-in type that hides an inherited member of a different type: the derived model inherits the base's member, so the two sides would read one name as two types. The server rejects both at startup.

`SCRY002` catches two clashes that would otherwise emit a declaration twice, and show up as a `CS0102` in generated code the user cannot see. The message says which clash it found. Two types that resolve to one *source name* would emit duplicate properties on `ScryQuery`; give one of them a distinct [`Name`](annotations.md#naming-a-source). Two types with one *type name*, in two namespaces or nested in two types, would emit a single `{Type}QueryModel` class whatever each is named on the wire, because the query model is named after the type rather than the source. `Name` cannot tell them apart, so rename one of the types. The server rejects both clashes at startup.

`SCRY003` does the same for source names that are not valid identifiers. The entry point exposes each source as a property, and a name that cannot be written as a property name would emit a `ScryQuery` that does not parse. The server rejects the same names at startup, so the mistake is caught whichever side is built first. `SCRY003` also covers the names `ScryQuery` already uses for its own members (`SchemaStamp`, `client`, `Commands` where the model declares commands or capabilities, and `ScryQuery` itself). Only the generator rejects those, since they clash with nothing on the server.

`SCRY018` rejects `[Queryable]`, `[QueryableView]`, `[QueryablePoco]` or `[QueryableComplex]` on an open generic type. Such a type has no members a client could name until its type parameters are filled in. Opt in the types that derive from it instead: a generic base declared in the model is read with the type arguments each derived type supplies ([Inheritance](annotations.md#inheritance)). The server rejects the same type at startup.

`SCRY019` applies the same rule to the types the generator emits under the model's own names: enums, and the result classes of commands. Each is declared in `Scry.Generated` with the name the model gives it, and a reserved keyword cannot be written as a type name. Like a source name, such a type is rejected rather than escaped with `@`. Escaping would not work: the server's description writes the enum's name without the `@`, so the generated name, and with it the schema stamp, would not match the server's. A member or an enum value named with a keyword is different: it is escaped ([Naming a source](annotations.md#naming-a-source)). A command named `client` is rejected as `SCRY011`, like a duplicate name. The `ScryCommands` facade sends every command through a field named `client`, and a method called `client` would shadow that field.

The `SCRY1xx` diagnostics come from the **LINQ analyzer**, which is packed in the same assembly and needs no separate reference. It reports queries that the closed operator set cannot express, at the call site instead of at translation time — see [LINQ coverage](linq-coverage.md#reported-at-compile-time).


## Troubleshooting

**Nothing is generated; `ScryQuery` does not exist.** The path in `ScryModelDll` is empty or does not resolve to an existing file, so the generator produces nothing at all instead of failing the build. Check the path against `$(Configuration)` and the model's target framework. The usual cause is a `Release` client pointing at a `Debug` model path. With the NuGet package, the `EnsureScryModel` target catches a path that is set but points at no file, and fails the build with:

```
Scry: the model assembly '...' was not found.
A model project: reference it with ReferenceOutputAssembly="false" so it builds first.
A model package: reference it with GeneratePathProperty="true", and build the path from the
Pkg property that generates (see obj/*.nuget.g.props).
See https://github.com/WebScry/Scry/blob/main/docs/model-package.md
```

An empty `ScryModelDll` is not an error. A project can reference `Scry.Client` without generating anything, as an F# client does through its query models project ([F#](fsharp.md)).

**A source is missing from `ScryQuery`.** The type is not opted in. Add `[Queryable]`, `[QueryableView]`, or `[QueryablePoco]` — see [Annotations](annotations.md).

**A property is missing from a query model.** It is `[QueryIgnore]`d, has no public instance getter, or its type is neither a scalar nor another opted-in type. A collection navigation is omitted unless it is marked [`[QueryableCollection]`](annotations.md#collections). [Which members are exposed](annotations.md#which-members-are-exposed) has the full rule.

**The build fails with `CS0400` on `NodaTime`.** The model has a member of a [NodaTime](nodatime.md) type, and the client's project has no reference to the `NodaTime` package.

**`Scry.Generated` does not exist, and the build warns `CS9057`.** The compiler is older than the generator, so it skipped the generator rather than failing. The package carries a build of the generator for the Roslyn 5.0 compiler, which the first .NET 10 SDK ships, and one for 5.3. Update the SDK, or the IDE that hosts the compiler.

**Generated code is stale after changing the model.** The [DLL hash](#why-the-dll-is-hashed) exists to prevent this, so first confirm that the model project actually rebuilt. In Rider or Visual Studio the analyzer host caches generator assemblies, and a restart clears the cache. The generator's `AssemblyVersion` follows the package version, so that an upgraded package gets a distinct identity instead of the host running a cached, outdated generator. An assembly version has no prerelease part, so two prereleases of one version, such as `1.0.0-beta.1` and `1.0.0-beta.2`, share an identity, and moving between them can still need a restart.

**Build order flakiness in CI.** Confirm the `ReferenceOutputAssembly="false"` project reference is present. Without it, nothing makes the model build before the client compiles. A [solution-level build dependency](https://learn.microsoft.com/en-us/visualstudio/ide/how-to-create-and-remove-project-dependencies) (`<BuildDependency>` in `.slnx`, `ProjectDependencies` in `.sln`) is not a substitute. It applies only when the build starts from that solution, so building the client project directly, or from another solution, loses the ordering.


## Reading generated code

Add this to the client project to write the generated files to disk:

```xml
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>$(BaseIntermediateOutputPath)Generated</CompilerGeneratedFilesOutputPath>
</PropertyGroup>
```


## Other languages

The generator is a Roslyn generator, so only a C# project can run it. A client written in another .NET language references a C# project whose only content is the generator's output. See [F#](fsharp.md) for the F# client in the sample. The TypeScript client has its own generator, which reads the server's [introspection](introspection.md) document instead of the model DLL: see [TypeScript](typescript.md).
