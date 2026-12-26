# Client hosts

The Scry client sends LINQ queries over an `HttpClient`, using query types generated from the server's model. Any .NET app that can make HTTP requests can use it, so the same query runs in a Blazor WebAssembly page, a WPF or Windows Forms window, a console tool, or a background service.

Every client project needs the same things, covered in [Getting started](getting-started.md#3-the-client) and [Source generator](source-generator.md):

- a `<ScryModelDll>` property pointing at the server model's built DLL
- a `ProjectReference` to the model project with `ReferenceOutputAssembly="false"`, used only for build ordering. For a model shipped as a NuGet package, use a `PackageReference` that downloads the package without referencing it instead ([The model as a package](model-package.md))
- a reference to `Scry.Client`, which brings in the generator and the MSBuild targets that pass it the path

The client's target framework is independent of the model's. A `net11.0-windows` WPF project reads the same `net11.0` model DLL as a Blazor project. The framework folder in the `<ScryModelDll>` path is the **model's**, not the client's.

The rest of this page covers what differs between hosts.


## Namespaces

Every Scry package puts its public types in the single `Scry` namespace, so one `using Scry;` covers all of them. There are two exceptions:

- **Everything the generator writes**, the query models, the `ScryQuery` entry point, the re-emitted enums and the command classes, is in `Scry.Generated`. That keeps names derived from the server's model out of Scry's own API.
- **The async terminals** (`ToListAsync`, `FirstOrDefaultAsync`, `CountAsync`, the `Live` terminals and the rest) are in `Scry.Linq`, because EF Core's own terminals have the same names.

The generated `ScryQuery.g.cs` contains a `global using` for `Scry.Linq`, so a project that generates a client needs no `using` for the terminals. A project that writes queries against a client generated in another project, such as a test project over a client's models or an F# project over `Sample.QueryModels`, imports `Scry.Linq` itself.

A project that references both `Scry.Client` and EF Core without generating a client, such as a server that hosts its Blazor client, sees only EF Core's terminals unless it imports `Scry.Linq`. So neither set of names is ambiguous there.


## Getting a ScryClient

How a host gets its client depends on how it reaches the server, whether it uses a container, and whether a handler sits on Scry's requests. Each way of constructing it has a section below, and the scope question is answered under [Lifetime](#lifetime):

```mermaid
flowchart TD
    Start["A host needs a ScryClient"] --> Reach{"How does it reach the server?"}
    Reach -->|"in the same process,<br/>or a transport of its own"| Delegates["new ScryClient(transport, …)<br/>with a delegate per transport"]
    Reach -->|"over a SignalR hub"| Hub["ScrySignalRClient.Create(connection)<br/>plus a ForHttp client for attachments"]
    Reach -->|"over HTTP"| Container{"Does it use a container?"}
    Container -->|"no"| ForHttp["ScryClient.ForHttp(http, endpoint)<br/>one instance for the life of the app"]
    Container -->|"yes"| Ambient{"Blazor WebAssembly, with no handler<br/>on Scry's requests?"}
    Ambient -->|"yes"| AddAmbient["AddScryClient(endpoint)<br/>over the container's HttpClient"]
    Ambient -->|"no: the sidecar, the 304 handler,<br/>a desktop app, a console tool, a service"| AddNamed["AddHttpClient(#quot;scry#quot;)<br/>and AddScryClient(endpoint, factory)"]
    AddAmbient --> Scope{"Does the host make scopes?"}
    AddNamed --> Scope
    Scope -->|"yes: a web request, a Blazor app"| Inject["Inject ScryQuery"]
    Scope -->|"no: a desktop app, a console tool, a service"| OneScope["Create one scope at startup<br/>and keep it"]
    OneScope --> Inject
```


### Without a container

`ScryClient.ForHttp` takes an `HttpClient` and an endpoint. The endpoint is the path the server passed to [`MapScry`](server.md#mapping-the-endpoint). The sample server calls `app.MapScry("/api/query")`, so the sample clients use `"/api/query"`. The `HttpClient` resolves that path against its `BaseAddress`, and the client builds its other routes from it, such as `/api/query/batch` for a [batch](batching.md) and `/api/query/subscribe` for a [live query](live-queries.md). `AddScryClient`, below, takes the same endpoint. A console tool needs nothing else:

<!-- snippet: consoleClientSetup -->
<a id='snippet-consoleClientSetup'></a>
```cs
using var http = new HttpClient
{
    BaseAddress = new(server)
};
var query = new ScryQuery(ScryClient.ForHttp(http, "/api/query"));
```
<sup><a href='/samples/Sample.ConsoleClient/Program.cs#L23-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-consoleClientSetup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The generated `ScryQuery` takes a `ScryClient` in its constructor, so no container is needed.


### Through IHttpClientFactory

An app that uses a container should register a named `HttpClient` for Scry. This keeps Scry's base address and any handlers added to it (an auth `DelegatingHandler`, a retry policy, the [304 cache handler](caching.md)) separate from every other call the app makes:

<!-- snippet: desktopClientRegistration -->
<a id='snippet-desktopClientRegistration'></a>
```cs
services.AddHttpClient(
    "scry",
    _ => _.BaseAddress = new(ServerAddress));
services.AddScryClient(
    "/api/query",
    _ => _.GetRequiredService<IHttpClientFactory>().CreateClient("scry"));
services.AddScoped<ScryQuery>();
```
<sup><a href='/samples/Sample.WpfClient/App.xaml.cs#L17-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-desktopClientRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Scry.Client` reaches the factory through a delegate instead of depending on it. So referencing Scry does not add `Microsoft.Extensions.Http` to an app that does not otherwise use it.


### The ambient overload

`AddScryClient(endpoint)` uses whichever `HttpClient` is registered in the container:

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

That suits Blazor WebAssembly, where there is exactly one `HttpClient`, backed by the browser and already pointing at the app's own origin. A name has nothing to tell apart there, and the app avoids carrying a `Microsoft.Extensions.Http` reference into the browser. In other hosts, registering a bare `HttpClient` is discouraged anyway, and the registered one may belong to another API, which Scry would then post to. A desktop or console client also has a socket pool and a DNS lifetime for the factory to manage, which the browser does not.

The container's `HttpClient` has no handler pipeline, so the ambient overload suits WebAssembly only while the app adds no handler to Scry's requests. The [debug sidecar](sidecar.md) and the [304 handler](caching.md) are both handlers: an app that uses either registers a named client, as `Sample.WebClient` does.


### Over a SignalR hub

`ScrySignalRClient.Create`, from `Scry.Client.SignalR`, makes a `ScryClient` over a SignalR hub connection that the app builds, starts and disposes:

```cs
var query = new ScryQuery(ScrySignalRClient.Create(connection));
```

Every live query and pending command then shares the one connection. A hub client cannot open attachments, so a query whose attachments are needed goes through a client from `ScryClient.ForHttp`. See [Over SignalR instead of HTTP](live-queries.md#over-signalr-instead-of-http).


### Without HTTP

The public `ScryClient` constructor takes transport delegates, so a client can run against an in-process processor with no HTTP at all. See [hosting without HTTP](server.md#hosting-without-the-http-endpoint). Besides the query delegates, it takes three for [commands](commands.md): `commandTransport` (sends a command and returns its receipts), `receiptTransport` (requests a command's receipts again by its id) and `capabilitiesTransport` (returns which commands the caller may send and which [capabilities](capabilities.md) it has). Without them, sending a command throws a `NotSupportedException` that says what to supply, and `Can` returns `false`.


## Lifetime

`AddScryClient` registers the client as **scoped**. The client records the schema stamp each response reports and raises [`SchemaStaleDetected`](schema-versioning.md) at most once. A new instance per injection would reset that state and never report drift. For the same reason, a typed client (`AddHttpClient<ScryClient>`) does not fit: the factory registers typed clients as transient.

A web request provides a scope automatically. So does a Blazor WebAssembly app: its host makes one scope for the app's whole life and injects components from it, so a scoped client there lives as long as a singleton would. A desktop app has none, so it creates one at startup and keeps it for as long as the app runs:

<!-- snippet: desktopClientScope -->
<a id='snippet-desktopClientScope'></a>
```cs
scope = provider.CreateScope();
var query = scope.ServiceProvider.GetRequiredService<ScryQuery>();
```
<sup><a href='/samples/Sample.WpfClient/App.xaml.cs#L33-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-desktopClientScope' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Resolving from the root provider instead would throw once scope validation is on, and a scope per window would lose drift detection. A client built by hand with `ScryClient.ForHttp` meets the same requirement by keeping a single instance.

`AddScryClient` also registers the client's [pending-work store](commands.md#a-command-that-takes-longer) with the same lifetime, so the store a component injects lists the commands of the same client that component would receive. The client is disposable. Disposing it stops tracking its pending commands, and each of them ends as `Unknown`. It does not stop any command on the server.


## What differs by host

| | Blazor WebAssembly | WPF / Windows Forms | Console / service |
| --- | --- | --- | --- |
| `HttpClient` | browser-backed; ambient, or named once a handler is added | named, through `IHttpClientFactory` | either, or constructed by hand |
| Scope | one for the life of the app, made by the Blazor host; a reload starts a new one | one for the life of the app, made at startup | one for the life of the process |
| HTTP cache | the browser's | none; the [304 handler](caching.md) supplies it | none; same handler |
| [Debug sidecar](sidecar.md) | available | not available | not available |
| [Trimming](#trimming) | on at publish; `Scry.Client` and `Scry.Wire` are trimmed | optional | optional |
| A [live query](live-queries.md)'s callback | on the only thread; call `InvokeAsync(StateHasChanged)` | on the UI thread; no `Invoke` needed | on a thread-pool thread |
| [`PendingWork.Changed`](commands.md#a-command-that-takes-longer) | on the context the command was sent from; the `ScryPendingWork` component redraws | on the UI thread; no `Invoke` needed | on whichever thread received the outcome |

Everything else is identical: the generated models, the LINQ surface, [paging](paging.md), [batching](batching.md), [attachments](attachments.md), [row policies](policies.md), and every server-side guarantee. The server sees the same wire request whichever host sent it.

The live-query row follows from `Subscribe` capturing the `SynchronizationContext` it was called on, as `await` does. The stream and `AsObservable()` capture nothing: an `await foreach` resumes wherever its own awaits resume, and an observable is scheduled by its consumer.


## Trimming

`Scry.Client` and `Scry.Wire` are marked trimmable, so a publish that trims drops from them what the application never calls. A Blazor WebAssembly publish trims by default, and only assemblies that carry the mark: without it the two were downloaded whole.

Nothing has to be configured for the default. Blazor trims framework and library assemblies and leaves the application's own alone, and the types Scry reads by reflection are the application's: the generated query models, a named type a query projects into, a command and its result. They are all still whole.

An application that also trims its own assemblies (`TrimMode=full`, or `IsTrimmable` on the project the generator writes into) has to keep those types, as it would for any serializer that reads them by reflection. The wire's own types need nothing: their serialization is generated at compile time ([The vocabulary is source-generated](wire-format.md#the-vocabulary-is-source-generated)). An anonymous projection needs nothing either, since the code that writes it also constructs it. A named type whose members are only ever set by the reader is the one to keep, in the application's project file:

```xml
<ItemGroup>
  <TrimmerRootAssembly Include="MyApp.Client" />
</ItemGroup>
```

Neither assembly is annotated for ahead-of-time compilation: capturing a query walks an expression tree and evaluates the values it closes over, which needs the interpreter.


## The sidecar is the exception

One part of `Scry.Client` is tied to a host: the [debug sidecar](sidecar.md) is a Razor component, so it renders only in a Blazor app. As a result, referencing `Scry.Client` from a desktop or console project brings in a few Blazor assemblies that go unused. Nothing needs to be disabled because of that.


## Clients that are not C\#

The generator is a Roslyn source generator, so only a C# project can run it. A client in another .NET language references a C# project that contains only the generated output. See [F#](fsharp.md).

A TypeScript client is generated from the server's introspection rather than from the model DLL. For the same query, it sends the same request as the C# client. See [TypeScript](typescript.md).


## The samples

`/samples` contains the seven clients below. Each client runs the same query, and each consumes it [live](live-queries.md#consuming-one) in the way that suits its host:

| Project | Shape | Live | Commands |
| --- | --- | --- | --- |
| `Sample.WebClient` | Blazor WebAssembly, a named `HttpClient` carrying the sidecar and 304 handlers | a page per shape under `/live`, over HTTP or SignalR | `/commands`: every command against a live table, and the pending-work panel |
| `Sample.ConsoleClient` | no container, `ScryClient.ForHttp`, rows written to stdout | `--live`: an `await foreach` until Ctrl+C | `--reprice`: prints the outcome, and awaits `Completion` if it is pending |
| `Sample.WpfClient` | `IHttpClientFactory`, one scope for the app's lifetime, bound to a `DataGrid` | `AsObservable()` into System.Reactive | an `ICommand` whose `CanExecute` reads a capability |
| `Sample.WinFormsClient` | the same registration, bound to a `DataGridView` | the callback, on the UI thread | a rename of the selected row, and a list bound to `PendingWork` |
| `Sample.FSharp` | queries over `Sample.QueryModels`, run by `Sample.FSharp.Tests` | `AsObservable()` into FSharp.Core's `Observable` | a rename, and a hire that reads the typed outcome |
| `Sample.TypeScriptClient` | Node, `httpTransport`, a model generated from the server's introspection, rows written to stdout | `--live`: `subscribe` until Ctrl+C | `--reprice`: prints the outcome and awaits its `completion` |
| `Sample.TypeScriptWeb` | a page per `Sample.WebClient` page, built with Vite, the model generated by its plugin, `/api` forwarded by the dev server | `subscribe`, or `for await`, into a table | hire, rename, deactivate and delete, each enabled by `can` or the row's capability, and pending work |

See [Sample](sample.md) for how to run them.
