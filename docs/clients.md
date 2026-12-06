# Client hosts

The Scry client sends LINQ queries over an `HttpClient`, using query types generated from the server's model. Any .NET app
that can make HTTP requests can use it, so the same query runs in a Blazor WebAssembly page, a WPF or Windows Forms window, a
console tool, or a background service.

Every client project needs the same things, covered in [Getting started](getting-started.md) and
[Source generator](source-generator.md):

- a `<ScryModelDll>` property pointing at the server model's built DLL
- a `ProjectReference` to the model project with `ReferenceOutputAssembly="false"`, used only for build ordering. For a
  model shipped as a NuGet package, use a `PackageReference` that downloads the package without referencing it instead
  ([The model as a package](model-package.md))
- a reference to `Scry.Client`, which brings in the generator and the MSBuild targets that pass it the path

The async terminals (`ToListAsync`, `FirstOrDefaultAsync`, `CountAsync` and the rest) are in the `Scry.Linq` namespace
rather than `Scry`, because EF Core's own terminals have the same names. The generated `ScryQuery.g.cs` contains a
`global using` for it, so a project that generates a client needs no `using` of its own. A project that writes queries
against a client generated elsewhere, such as a test project over a client's models or an F# project over
`Sample.QueryModels`, imports `Scry.Linq` itself. A project that references both `Scry.Client` and EF Core, such as a server
that hosts its Blazor client, never imports it, so neither set of names is ambiguous there.

The client's target framework is independent of the model's. A `net11.0-windows` WPF project reads the same `net11.0` model
DLL as a Blazor project. The framework folder in the `<ScryModelDll>` path is the **model's**, not the client's.

The rest of this page covers what differs between hosts.


## Getting a ScryClient


### Without a container

`ScryClient.ForHttp` takes an `HttpClient` and an endpoint. The endpoint is the path the server passed to
[`MapScry`](server.md#mapping-the-endpoint). The sample server calls `app.MapScry("/api/query")`, so the sample clients use
`"/api/query"`. The `HttpClient` resolves that path against its `BaseAddress`, and the client builds its other routes from
it, such as `/api/query/batch` for a [batch](batching.md) and `/api/query/subscribe` for a [live query](live-queries.md).
`AddScryClient`, below, takes the same endpoint. A console tool needs nothing else:

<!-- snippet: consoleClientSetup -->
<a id='snippet-consoleClientSetup'></a>
```cs
using var http = new HttpClient
{
    BaseAddress = new(server)
};
var query = new ScryQuery(ScryClient.ForHttp(http, "/api/query"));
```
<sup><a href='/samples/Sample.ConsoleClient/Program.cs#L19-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-consoleClientSetup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The generated `ScryQuery` takes a `ScryClient` in its constructor, so no container is needed.


### Through IHttpClientFactory

An app that uses a container should register a named `HttpClient` for Scry. This keeps Scry's base address and any
handlers added to it (an auth `DelegatingHandler`, a retry policy, the [304 cache handler](caching.md)) separate from every
other call the app makes:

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

`Scry.Client` reaches the factory through a delegate instead of depending on it. So referencing Scry does not add
`Microsoft.Extensions.Http` to an app that does not otherwise use it.


### The ambient overload

`AddScryClient(endpoint)` uses whichever `HttpClient` is registered in the container. That suits Blazor WebAssembly, where
there is exactly one, backed by the browser and already pointing at the app's own origin. In other hosts, registering a bare
`HttpClient` is discouraged anyway, and the registered one may belong to another API. See
[Getting started](getting-started.md).


### Without HTTP

The public `ScryClient` constructor takes transport delegates, so a client can run against an in-process processor with no
HTTP at all. See [hosting without HTTP](server.md). Besides the query delegates, it takes three for
[commands](commands.md): `commandTransport` (sends a command and returns its receipts), `receiptTransport` (requests a
command's receipts again by its id) and `capabilitiesTransport` (returns which commands the caller may send and which
[capabilities](capabilities.md) it has). Without them, sending a command throws a `NotSupportedException` that says what to supply, and `Can` returns `false`.


## Lifetime

`AddScryClient` registers the client as **scoped**. The client records the schema stamp each response reports and raises
[`SchemaStaleDetected`](schema-versioning.md) at most once. A new instance per injection would reset that state and never
report drift.

A web request provides a scope automatically. A desktop app has none, so it creates one at startup and keeps it for as long
as the app runs:

<!-- snippet: desktopClientScope -->
<a id='snippet-desktopClientScope'></a>
```cs
scope = provider.CreateScope();
var query = scope.ServiceProvider.GetRequiredService<ScryQuery>();
```
<sup><a href='/samples/Sample.WpfClient/App.xaml.cs#L33-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-desktopClientScope' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Resolving from the root provider instead would throw once scope validation is on, and a scope per window would lose drift
detection. A client built by hand with `ScryClient.ForHttp` meets the same requirement by keeping a single instance.

`AddScryClient` also registers the client's [pending-work store](commands.md#a-command-that-takes-longer) with the same
lifetime, so the store a component injects lists the commands of the same client that component would receive. The client is
disposable. Disposing it stops tracking its pending commands, and each of them ends as `Unknown`. It does not stop any command
on the server.


## What differs by host

| | Blazor WebAssembly | WPF / Windows Forms | Console / service |
| --- | --- | --- | --- |
| `HttpClient` | ambient, browser-backed | named, through `IHttpClientFactory` | either, or constructed by hand |
| Scope | per request | one for the life of the app | one for the life of the process |
| HTTP cache | the browser's | none; the [304 handler](caching.md) supplies it | none; same handler |
| [Debug sidecar](sidecar.md) | available | not available | not available |
| Trimming | the reason the client has no EF dependency | optional | optional |
| A [live query](live-queries.md)'s callback | on the only thread; call `InvokeAsync(StateHasChanged)` | on the UI thread; no `Invoke` needed | on a thread-pool thread |
| [`PendingWork.Changed`](commands.md#a-command-that-takes-longer) | on the context the command was sent from; the `ScryPendingWork` component redraws | on the UI thread; no `Invoke` needed | on whichever thread received the outcome |

Everything else is identical: the generated models, the LINQ surface, [paging](paging.md), [batching](batching.md),
[attachments](attachments.md), [row policies](policies.md), and every server-side guarantee. The server sees the same wire
request whichever host sent it.

The live-query row follows from `Subscribe` capturing the `SynchronizationContext` it was called on, as `await` does. The
stream and `AsObservable()` capture nothing: an `await foreach` resumes wherever its own awaits resume, and an observable is
scheduled by its consumer.


## The sidecar is the exception

One part of `Scry.Client` is tied to a host: the [debug sidecar](sidecar.md) is a Razor component, so it renders only in a
Blazor app. As a result, referencing `Scry.Client` from a desktop or console project brings in a few Blazor assemblies that go
unused. Nothing needs to be disabled because of that.


## Clients that are not C\#

The generator is a Roslyn source generator, so only a C# project can run it. A client in another .NET language references a
C# project that contains only the generated output. See [F#](fsharp.md).

A TypeScript client is generated from the server's introspection rather than from the model DLL. For the same query, it sends
the same request as the C# client. See [TypeScript](typescript.md).


## The samples

`/samples` contains the seven clients below. Each client runs the same query, and each consumes it
[live](live-queries.md#consuming-one) in the way that suits its host:

| Project | Shape | Live | Commands |
| --- | --- | --- | --- |
| `Sample.WebClient` | Blazor WebAssembly, ambient `HttpClient`, sidecar and 304 handler set up | a page per shape under `/live`, over HTTP or SignalR | `/commands`: every command against a live table, and the pending-work panel |
| `Sample.ConsoleClient` | no container, `ScryClient.ForHttp`, rows written to stdout | `--live`: an `await foreach` until Ctrl+C | `--reprice`: prints the outcome, and awaits `Completion` if it is pending |
| `Sample.WpfClient` | `IHttpClientFactory`, one scope for the app's lifetime, bound to a `DataGrid` | `AsObservable()` into System.Reactive | an `ICommand` whose `CanExecute` reads a capability |
| `Sample.WinFormsClient` | the same registration, bound to a `DataGridView` | the callback, on the UI thread | a rename of the selected row, and a list bound to `PendingWork` |
| `Sample.FSharp` | queries over `Sample.QueryModels`, run by `Sample.FSharp.Tests` | `AsObservable()` into FSharp.Core's `Observable` | a rename, and a hire that reads the typed outcome |
| `Sample.TypeScriptClient` | Node, `httpTransport`, a model generated from the server's introspection, rows written to stdout | `--live`: `subscribe` until Ctrl+C | `--reprice`: prints the outcome and awaits its `completion` |
| `Sample.TypeScriptWeb` | a page per `Sample.WebClient` page, built with Vite, the model generated by its plugin, `/api` forwarded by the dev server | `subscribe`, or `for await`, into a table | hire, rename, deactivate and delete, each enabled by `can` or the row's capability, and pending work |

See [Sample](sample.md) for how to run them.
