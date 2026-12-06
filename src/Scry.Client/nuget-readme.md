# Scry.Client

Client-side LINQ provider for [Scry](https://github.com/Papyrine/Scry). Write ordinary LINQ against the source-generated query models; Scry captures it, serializes it to the query AST, and sends it to the server. The package has no EF dependency, so it stays small in a trimmed Blazor WebAssembly app and light in a WPF, Windows Forms, or console client.

This package also contains the Scry source generator. A client project points it at the server model's built DLL with a `<ScryModelDll>` path, never a reference:

<!-- snippet: clientModelPath -->
<a id='snippet-clientModelPath'></a>
```csproj
<!-- The server model, pointed at by path. NOT referenced. -->
<ScryModelDll>$(MSBuildThisFileDirectory)..\Sample.Model\bin\$(Configuration)\net11.0\Sample.Model.dll</ScryModelDll>
```
<sup><a href='/samples/Sample.WebClient/Sample.WebClient.csproj#L7-L10' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientModelPath' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The model has to be built before the client compiles. Where the model is a project, add a reference to it that orders the build and adds no assembly:

```xml
<ProjectReference Include="..\Model\Model.csproj" ReferenceOutputAssembly="false" />
```

Without it, a clean build reads a missing or stale DLL. If the model ships as a NuGet package, `<ScryModelDll>` points at the DLL inside the package instead, and no ordering reference is needed. The package is downloaded but never referenced. See [The model as a package](https://github.com/Papyrine/Scry/blob/main/docs/model-package.md).

Register the client over a **named** `HttpClient`, so that its base address, and any handlers later added to its pipeline, stay separate from every other call the application makes:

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

Blazor WebAssembly is the exception. It has a single `HttpClient`, which the browser backs and which already points at the app's own origin, so there is nothing to keep separate. The shorter overload also avoids pulling `Microsoft.Extensions.Http` into the app's download. It suits only an app that adds no handler to Scry's requests, since the container's `HttpClient` has no handler pipeline: the debug sidecar and the 304 handler both need the named client above.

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

Docs: [Getting started](https://github.com/Papyrine/Scry/blob/main/docs/getting-started.md) · [Writing queries](https://github.com/Papyrine/Scry/blob/main/docs/querying.md) · [Source generator](https://github.com/Papyrine/Scry/blob/main/docs/source-generator.md) · [The model as a package](https://github.com/Papyrine/Scry/blob/main/docs/model-package.md)
