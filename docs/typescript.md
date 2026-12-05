# TypeScript

The C# client is generated from the model DLL, which only a .NET project can read. The TypeScript client is generated from the server's [introspection](explorer.md) description instead, the same document the query explorer uses. The generator reads it from a running server or from a saved file. Like the C# client, it never references the model assembly.

For any query, the TypeScript client sends the same request bytes as the C# client. This matters because the cache, the URL form and the audit all key off those bytes. The tests write every query in the `WireShapeTests` corpus with both clients and compare the bytes. All of them match except three queries that C# writes in a way TypeScript cannot; `test/corpus-cases.ts` lists them and explains why. Every answer in the corpus is read back as well.

Answers come back typed as the query asked for them. A `long` arrives as a `bigint` and a `decimal` as its exact text, so no value passes through a JavaScript number that is too small to hold it.

The client is published to npm as `scry-client`, at the same version as the NuGet packages. Over HTTP it supports queries, streams, batches, live queries, commands, binary parts and attachments. There is no TypeScript equivalent of the SignalR transport, the Blazor components or the [debug sidecar](sidecar.md).


## Installing

```bash
npm install scry-client
```

The package holds the client compiled to JavaScript, with type declarations, and has no dependencies. It runs on Node 22 or later, and in any browser a bundler targets. The declarations use only the fetch API's types (`Headers`, `Response`, `AbortSignal`, `ReadableStream`, `Blob`, `URL`), which either the DOM library or Node's types provide, so a browser app needs no extra type packages. The package has three entry points:

| Entry point | What it is |
| --- | --- |
| `import ... from "scry-client"` | The client: `createScry`, `httpTransport`, batches, live queries, commands, and the operators and functions used to write queries. |
| `import { scry } from "scry-client/vite"` | The [Vite plugin](#with-vite), which generates the model when a build starts. `vite` is an optional peer dependency, needed only by apps that import the plugin. |
| `npx scry-codegen` | The [generator](#running-the-generator), as a command. |

The generated model is a TypeScript file in the app, imported like any other module. It is compiled with the rest of the app's code, by `tsc`, a bundler, or Node 23.6 or later, which runs TypeScript directly. Because the package shares the NuGet packages' version, the client from a release always matches the wire format of the server from that release.


## The samples

There are two TypeScript samples, both clients of `Sample.WebServer`. One runs on Node, and the other runs in a browser and is built with Vite. Both reference the client by path (`file:../../clients/typescript`) instead of installing the published package, so they always run against the source next to them. Building the server writes its description into both sample folders, from the model DLL, so both clients can be generated before the server has ever started. The server only has to be running for the queries themselves.

### On Node

`samples/Sample.TypeScriptClient` is a console app that runs the same queries as `Sample.ConsoleClient` does in C#. Build the server and generate the client:

```bash
dotnet build samples/Sample.WebServer
cd samples/Sample.TypeScriptClient
npm install
npm run generate
```

Start the server:

```bash
dotnet run --project samples/Sample.WebServer
```

Then run the client:

```bash
cd samples/Sample.TypeScriptClient
npm start
```

| Command | Does |
| --- | --- |
| `npm start` | Prints the active employees, the order totals per region, and the number of active employees. |
| `npm start -- --live` | Watches the orders until Ctrl+C, printing the whole table each time it changes. |
| `npm start -- --live --loop` | The same, but reads the answers with `for await` instead of a callback. |
| `npm start -- --pages` | Lists every employee two at a time, first by offset, then by cursor. |
| `npm start -- --reprice <id>` | Sends the `RepriceOrder` command and prints the outcome. Run it in one terminal while another runs `--live` to see the change arrive. |
| `npm start -- --photos` | Fetches each employee's photo. Photos are attachments, so they are fetched separately rather than returned by the query. |
| `npm start -- --server <url>` | Uses a server other than `Sample.WebServer`. |

`npm run generate` writes `src/scry.generated.ts` from the description, the way an app's build would. Neither file is committed. CI generates the model from the sample model's committed description instead (`npm run generate:snapshot`) and type-checks the sample against it. Every TypeScript example on this page comes from one of the samples or from the client's own tests, so CI compiles each of them.

CI also runs `integration.ps1`, next to the sample, against a real server. The script generates the client three times: from the description the build writes, from the one the server writes on startup, and from the server's introspection endpoint. All three must match, apart from the `// From:` line that names their source. It then runs the samples and the client's server tests against that server.

### In a browser

`samples/Sample.TypeScriptWeb` has the Blazor sample's pages written in TypeScript, one HTML page each:

| Page | Shows |
| --- | --- |
| Queries | The active employees, a filter on values held by the page, a nested projection, the order totals per region, and each employee's photo, loaded through the attachment handle that came back with its row. |
| Paging | `page()` after `skip()`, with Previous and Next buttons. |
| Keyset | `page(size, cursor)`, resuming after the last row, and starting over. |
| Cached policy | A row policy whose decisions the server caches per row. The count of decisions stays the same when a query is repeated, rises by one when an order is revised, and rises by one per row when a grant changes. |
| Live | A live query of the orders, read either with `subscribe` or with `for await`. Each row has a Reprice command, and a bulk reprice updates every order through an ordinary endpoint rather than a command. |
| Commands | Hire, rename, deactivate and delete, against a live table of employees. Each button is enabled only if the server says the caller may send that command, and a slow rename stays in the pending-work panel until it completes. |

If a response shows that the server is running a different model from the one the page was built against, every page offers to reload. With the server running:

```bash
cd samples/Sample.TypeScriptWeb
npm install
npm run dev
```

The [Vite plugin](#with-vite) generates the model from the description the server's build wrote, and generates it again whenever a build writes a new one. The page sends its requests to `/api` on its own origin, and Vite's dev server forwards them to the server. Since the page and the API share an origin, the server needs no cross-origin policy. Live queries and pending commands stream through the forward too:

<!-- snippet: typescriptWebViteConfig -->
<a id='snippet-typescriptWebViteConfig'></a>
```ts
export default defineConfig({
  plugins: [
    scry({ input: process.env["SCRY_DESCRIPTION"] ?? "scry.description.json", output: "src/scry.generated.ts" })
  ],
  server: {
    proxy: {
      "/api": process.env["SCRY_SERVER"] ?? "http://localhost:5000"
    }
  },
  // A page per sample, as the Blazor sample has.
  build: {
    rolldownOptions: {
      input: ["index.html", "paging.html", "keyset.html", "permissions.html", "live.html", "commands.html"]
    }
  }
});
```
<sup><a href='/samples/Sample.TypeScriptWeb/vite.config.ts#L12-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptWebViteConfig' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`SCRY_SERVER` points the forward at a different server from the one `Sample.WebServer`'s launch profile starts. A deployed build has no forward: [Hosting a browser app](#hosting-a-browser-app) covers what takes its place. All the pages share one client, created with a path rather than a full URL, and with an `onSchemaStale` callback for when the server's model has changed:

<!-- snippet: typescriptWebSetup -->
<a id='snippet-typescriptWebSetup'></a>
```ts
export const scry = createScry<Sources>(schema, {
  transport: httpTransport({ endpoint: "/api/query" }),
  onSchemaStale: offerReload
});
export const commands = createCommands<Commands>(scry);
```
<sup><a href='/samples/Sample.TypeScriptWeb/src/client.ts#L10-L16' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptWebSetup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Queries keep working after the model changes, so the page offers a reload rather than forcing one:

<!-- snippet: typescriptWebStale -->
<a id='snippet-typescriptWebStale'></a>
```ts
function offerReload(): void {
  const banner = document.createElement("div");
  banner.id = "stale";
  banner.className = "stale";
  banner.setAttribute("role", "alert");
  banner.textContent = "The server has been updated since this page was built. ";
  const reload = document.createElement("button");
  reload.textContent = "Reload";
  reload.addEventListener("click", () => location.reload());
  banner.append(reload);
  document.body.prepend(banner);
}
```
<sup><a href='/samples/Sample.TypeScriptWeb/src/client.ts#L21-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptWebStale' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An attachment's content can be read as a blob, which an image element can display:

<!-- snippet: typescriptWebPhotos -->
<a id='snippet-typescriptWebPhotos'></a>
```ts
async function showPhotos(): Promise<void> {
  const employees = await scry.employee
    .orderBy(_ => _.id)
    .select(_ => ({ id: _.id, name: _.name, photo: _.photo }))
    .toList();

  const photos = document.getElementById("photos")!;
  for (const employee of employees) {
    const figure = document.createElement("figure");
    const content = await employee.photo.open();
    if (content === null) {
      const none = document.createElement("div");
      none.className = "none";
      none.textContent = "no photo";
      figure.append(none);
    } else {
      const image = document.createElement("img");
      image.src = URL.createObjectURL(await content.blob());
      image.alt = employee.name;
      figure.append(image);
    }

    const caption = document.createElement("figcaption");
    caption.textContent = employee.name;
    figure.append(caption);
    photos.append(figure);
  }
}
```
<sup><a href='/samples/Sample.TypeScriptWeb/src/index.ts#L50-L79' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptWebPhotos' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The cached-policy page sends its orders query with a `Cache-Control: no-cache` header, so the server runs the query again rather than answering 304 for the copy the browser already has ([Headers](#headers)):

<!-- snippet: typescriptWebNoCache -->
<a id='snippet-typescriptWebNoCache'></a>
```ts
async function showOrders(): Promise<void> {
  const orders = await scry.order
    .withHeader("Cache-Control", "no-cache")
    .orderBy(_ => _.region)
    .thenBy(_ => _.amount)
    .select(_ => ({ id: _.id, region: _.region, amount: _.amount }))
    .toList();

  first = orders[0]?.id;
  fill("orders", orders.map(_ => [_.region, _.amount]));
}
```
<sup><a href='/samples/Sample.TypeScriptWeb/src/permissions.ts#L19-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptWebNoCache' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The sample's test serves the pages with Vite's dev server and drives each one with `playwright-core`, in Edge or Chrome, whichever is installed (`playwright-core` downloads no browser of its own). This mirrors how the Blazor sample's tests drive its pages. A console error fails the test for the page that logged it, and the tests leave the data as they found it. The test runs in `integration.ps1`, against the server that script starts, after Vite's production build. CI's TypeScript job builds the sample from the committed description and type-checks it.


## Generating the model

The generator works from a description of the server's surface: the [introspection](explorer.md#introspection) document the explorer reads. That surface depends only on the model, read from its attributes the same way the C# generator reads them. So the description can be written from the model DLL during a build, without starting a server. A server can also write it on startup, and a running server serves it at a URL. A saved or committed copy works as well as the original. The generator needs one description, from any of these sources:

```mermaid
flowchart LR
    subgraph build ["At build time: no server"]
        dll["Model.dll"] --> describe["Scry.Describe,<br/>in the server's build"]
    end
    subgraph startup ["At startup: the server starts once"]
        starting["the server starting,<br/>in Development"] --> write["app.WriteScryDescription"]
    end
    subgraph saved ["A saved copy: no server"]
        copy["a description saved or<br/>committed beside the app"]
    end
    subgraph url ["From a URL: the server running"]
        running["a running server"] --> introspect["its introspect endpoint"]
    end
    describe --> description{{"one description,<br/>from any of these"}}
    write --> description
    copy --> description
    introspect --> description
    description --> generator["scry-codegen,<br/>or the Vite plugin"] --> generated["scry.generated.ts"]
```

| Written by | When | Needs a server | Limits |
| --- | --- | --- | --- |
| `Scry.Describe`, from the model DLL | After the server's build, or in any build step after the model compiles | No | The ones passed as options, otherwise the server's defaults |
| `app.WriteScryDescription(path)` | When the host starts, in Development | Started once | The host's configuration |
| The explorer's `{route}/introspect` | On every request | Running, during generation | The host's configuration |

The limits are the two values in a description that come from the server's configuration rather than from the model: the largest page the server returns (`maxPageSize`) and the longest query it accepts as a URL (`queryUrlLimit`). The client uses the URL limit only until the first response reports the server's own limit, and ignores the page size.

### At build time

`Scry.Describe` is a .NET tool, published to NuGet with the other Scry packages and at their version. Install it in the server's repository as a local tool:

```bash
dotnet new tool-manifest
dotnet tool install Scry.Describe
```

Then run it after the model compiles, from a target in the server's project:

```xml
<Target Name="WriteScryDescription" AfterTargets="Build">
  <Exec Command="dotnet scry-describe --model &quot;$(TargetDir)Model.dll&quot; --output &quot;$(MSBuildProjectDirectory)\..\client\scry.description.json&quot;" />
</Target>
```

A fresh clone, or a CI job, runs `dotnet tool restore` before it builds. `Sample.WebServer`, in this repository, builds and runs the tool's project instead of an installed tool, and writes both samples' descriptions:

<!-- snippet: describeAtBuildTime -->
<a id='snippet-describeAtBuildTime'></a>
```csproj
<Target Name="WriteScryDescription" AfterTargets="Build">
  <MSBuild Projects="..\..\src\Scry.Describe\Scry.Describe.csproj" Targets="GetTargetPath">
    <Output TaskParameter="TargetOutputs" PropertyName="ScryDescribe" />
  </MSBuild>
  <PropertyGroup>
    <ScryModel>$(TargetDir)Sample.Model.dll</ScryModel>
    <ScryDescribeCommand>dotnet &quot;$(ScryDescribe)&quot; --model &quot;$(ScryModel)&quot; --max-page-size 200</ScryDescribeCommand>
  </PropertyGroup>
  <ItemGroup>
    <ScryDescription Include="..\Sample.TypeScriptClient\scry.description.json" />
    <ScryDescription Include="..\Sample.TypeScriptWeb\scry.description.json" />
  </ItemGroup>
  <Exec Command="$(ScryDescribeCommand) --output &quot;%(ScryDescription.FullPath)&quot;" />
</Target>
```
<sup><a href='/samples/Sample.WebServer/Sample.WebServer.csproj#L28-L43' title='Snippet source file'>snippet source</a> | <a href='#snippet-describeAtBuildTime' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Scry.Describe` reads the model DLL with the source generator's reader, without loading it, and stamps it the way the generator does. The result is the same description the server gives of the same model, which `ModelDescriptionTests` checks byte for byte. It writes the file only when the description has changed, to a temporary file that is then moved into place, so a file watcher fires only on a real change and never sees a half-written file. The step fails with an explanation if the model is missing, exposes nothing a client could use, or would be rejected by the generator.

| Option | |
| --- | --- |
| `--model` | The model assembly that declares the `[Queryable]` types. |
| `--output` | Where to write the description. |
| `--max-page-size` | The server's `ScryOptions.MaxPageSize`, if it sets one. |
| `--query-url-limit` | The server's `ScryOptions.QueryUrlLimit`, if it sets one. |

The tool's version has to match the server's Scry packages, because the description carries the schema stamp the server compares every request with.

### At startup

A host calls `WriteScryDescription` once the app is built:

<!-- snippet: describeAtStartup -->
<a id='snippet-describeAtStartup'></a>
```cs
app.WriteScryDescription("client/scry.description.json");
```
<sup><a href='/src/Scry.Tests/DescriptionFileTests.cs#L16-L18' title='Snippet source file'>snippet source</a> | <a href='#snippet-describeAtStartup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`WriteScryDescription` writes the document that `{explorer route}/introspect` serves, minus the settings only the explorer uses (whether it offers SQL), to a path relative to the content root. It includes the limits the host configured, whereas a description written at build time has to be given them as options. The description exposes the whole allow-listed surface, so it is written only in Development unless `always: true` is passed. Like the build step, it writes only when the contents have changed.

### Running the generator

```bash
npx scry-codegen --input ../Server/scry.description.json --output src/scry.generated.ts
```

| Option | |
| --- | --- |
| `--input` | The description: a file written by either method above, a saved copy of one, or the explorer's introspection URL (`{explorer route}/introspect`, mapped in Development by default). |
| `--output` | Where to write the generated TypeScript. The file is left untouched if it already matches. |
| `--runtime` | The module the generated code imports the client's types from. Defaults to `scry-client`. |

The generator rejects a description from a different introspection version, and any type display it does not recognize, so generating against a newer server fails loudly instead of guessing. The generated file records the description's schema stamp. Every request sends the stamp and every response is checked against it, so a client generated for one model and talking to a server on another is told, once, through `onSchemaStale`.

### With Vite

In a Vite app the build can generate the model, the way a C# client's build regenerates its model on every compile. Import the plugin from `scry-client/vite`:

<!-- snippet: typescriptVitePlugin -->
<a id='snippet-typescriptVitePlugin'></a>
```ts
export default defineConfig({
  plugins: [
    scry({ input: "scry.description.json", output: "src/scry.generated.ts" })
  ]
});
```
<sup><a href='/clients/typescript/test/vite/vite.config.ts#L8-L14' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptVitePlugin' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The plugin generates the model when a build or the dev server starts. In the dev server it generates the model again whenever the description changes, which happens when the server's build or startup writes a changed surface. So a change to the model reaches a running dev server's types without restarting anything:

```mermaid
sequenceDiagram
    participant Build as dotnet build
    participant Describe as Scry.Describe
    participant File as scry.description.json
    participant Vite as Vite dev server
    participant Generated as scry.generated.ts

    Build->>Describe: model compiled
    Describe->>File: written, if the surface changed
    File-->>Vite: watcher sees the change
    Vite->>Generated: generated again, if different
    Generated-->>Vite: importing modules reload
```

The plugin writes a real file rather than a virtual module, because the type checker and the editor read files. If the description does not exist yet, on a machine where the server has not been built, the plugin keeps the existing generated file and logs a warning. The build fails only if there is no generated file either. `input` can also be a running server's introspection URL, read once when the build starts. Paths are relative to Vite's root.

The plugin is optional. `vite` is an optional peer dependency, and the client's main entry point does not import it, so an app without Vite runs `scry-codegen` instead.

### What is generated

Each model type gets two interfaces:

- `{Type}Query` describes what a query can read. Each member is an `Expr` of its value's type. A navigation is `Optional`, since any value read through it may be null. A collection is a `Collection`, queried through a subquery. An attachment is an `AttachmentMember`, which a query can return but not filter or sort on.
- `{Type}Row` is the row returned by a query with no projection. It holds the model's scalar members, with a base type's members first, and an `Attachment` handle for each attachment.

The file also contains every enum the model uses (a `[Flags]` enum as `Flags`), a payload interface for each command and the class of its result, and `Sources` and `Commands`, which map each name to its types. Finally, `schema` holds what the types cannot express at run time: the name each member is sent under, the type of each value, and what a query with no projection returns.

| Server type | TypeScript |
| --- | --- |
| `bool` | `boolean` |
| `string`, `char` | `string` |
| `int` and the smaller integers, `uint`, `float`, `double` | `number` |
| `long`, `ulong` | `bigint` |
| `decimal` | `Decimal`, as invariant text |
| `Guid` | `Guid`, as text |
| `DateTime`, `DateOnly`, `TimeOnly`, `TimeSpan`, `DateTimeOffset` | Each as its round-trip text. A `DateTime` is a wall-clock time rather than an instant, so it is not a JavaScript `Date`. |
| `byte[]` | `Uint8Array` |
| `[Attachment] byte[]` | `AttachmentMember` in a query, `Attachment` in a row |
| An enum | A union of its names |
| `T?` | `T \| null` |

Introspection does not say whether a `string` or `byte[]` member can be null, so neither is typed as nullable. The C# client's generated models do not mark them either. A nullable value in a command payload can be omitted.


## Connecting

<!-- snippet: typescriptClientSetup -->
<a id='snippet-typescriptClientSetup'></a>
```ts
const scry = createScry<Sources>(schema, {
  transport: httpTransport({ endpoint: `${server}/api/query` }),
  onSchemaStale: _ =>
      console.warn(`Generated against ${_.client}, and the server is on ${_.server}: run npm run generate.`)
});
const commands = createCommands<Commands>(scry);
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L21-L28' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptClientSetup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`httpTransport` sends requests over `fetch` to the endpoint passed to `MapScry`, and to the routes next to it for streams, batches, live queries, commands and attachments. Headers for every request, such as an authorization header, can be given as an object, or as a function that is called for each request:

<!-- snippet: typescriptTransport -->
<a id='snippet-typescriptTransport'></a>
```ts
const scry = createScry<Sources>(schema, {
  transport: httpTransport({
    endpoint: "https://example.test/api/query",
    headers: () => ({ Authorization: `Bearer ${token()}` })
  })
});
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L11-L18' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptTransport' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A request is sent as a URL when it fits within the server's URL budget and reads nothing sensitive, so that a cache between the client and the server can keep the answer. Otherwise it is sent as a body. The client learns the budget from every response (`Scry-Url-Limit`). If a URL is rejected before it reaches the server (a 400, 404, 414 or 431 without that header), the client resends the request as a body, and never again sends one that long as a URL. A 405 turns URLs off altogether. If the server says a request must be sent as a body, the client resends it as one. The C# client behaves the same way, and [Which transport a query gets](caching.md#which-transport-a-query-gets) shows these choices as a diagram.

`createScry` takes three more options:

- `defaultProjection: "server"` leaves the projection of a query with no `select` to the server, as a C# source written by hand does. By default the client lists the model's members.
- `stamp: false` leaves the schema stamp off every request.
- `retry` decides when a live query reconnects ([Live queries](#live-queries)).


## Hosting a browser app

`vite build` writes the app as static files into its `dist/` folder. The `/api` forward in `vite.config.ts` belongs to Vite's dev server (and to `vite preview`, which serves a build locally), so nothing forwards anything once the files are deployed. The page sends every request to the endpoint given to `httpTransport`, and there are three ways to host it.

**On the same host as the API.** Copy the build into the server's `wwwroot`, or point Vite's `build.outDir` there, and serve it beside `MapScry`. The page and the API share an origin, the endpoint stays a path such as `/api/query`, and the server needs no cross-origin policy:

```cs
app.UseStaticFiles();
app.MapScry("/api/query");
app.MapFallbackToFile("index.html");
```

`MapFallbackToFile` serves a single-page app's `index.html` for any other path. A build of several pages, such as the browser sample, serves each page under its own name and needs no fallback.

**Behind a reverse proxy.** A proxy that serves the files and forwards `/api` to the server also keeps one origin. Live queries and pending commands are event streams written as they happen, so the proxy must pass them through without buffering them. The server marks its event streams `X-Accel-Buffering: no` and `Cache-Control: no-store` and sends them uncompressed, which nginx honours; for other proxies, turn off response buffering for the API routes, and `stream()` needs the same for its rows to arrive as they are written. An idle live query is sent a ping every `SubscriptionHeartbeat` (15 seconds by default), so the proxy's idle timeout must be longer than that. A live query's connection ends after `SubscriptionLifetime` (30 minutes by default), and the client then reconnects, as it does after any break ([Live queries](#live-queries)).

**On another origin.** When the page and the API are on different origins, the endpoint is an absolute URL, and the server needs a CORS policy on the Scry endpoints. Besides the page's origin, the policy has to allow `GET` and `POST`, the `Content-Type` header (requests are `application/json`), `Last-Event-ID` (sent when a live query reconnects), and any header the app adds, such as an `Authorization` or one from `withHeader`. It also has to expose the two response headers the client reads:

```cs
builder.Services.AddCors(_ => _.AddPolicy("client", policy => policy
    .WithOrigins("https://app.example.test")
    .WithMethods("GET", "POST")
    .WithHeaders("Content-Type", "Authorization", "Last-Event-ID")
    .WithExposedHeaders("Scry-Url-Limit", "Scry-Schema-Stamp")));

app.UseCors();
app.MapScry("/api/query").RequireCors("client");
```

A browser hides every response header a policy does not expose. Without `Scry-Url-Limit` the client cannot learn the URL budget, and it takes every `400` a URL query gets for a refusal by something in front of the server: it sends the query again as a body, and never sends one that long as a URL again. Without `Scry-Schema-Stamp` it cannot tell from a refusal which model the server is on, because an error response carries the stamp in that header alone. `onResponseHeaders` sees only the exposed headers too.

A cookie crosses origins only when the request asks for it and the policy allows it. Add `AllowCredentials()` to the policy, which then has to name its origins rather than allow any, and give `httpTransport` a `fetch` that sends credentials:

<!-- snippet: typescriptCrossOrigin -->
<a id='snippet-typescriptCrossOrigin'></a>
```ts
const scry = createScry<Sources>(schema, {
  transport: httpTransport({
    endpoint: "https://api.example.test/api/query",
    fetch: (input, init) => fetch(input, { ...init, credentials: "include" })
  })
});
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L23-L30' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptCrossOrigin' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Wherever the page is hosted, its model is generated when it is built, from the description the build reads. A page built against one model keeps working after the server moves to another, and is told so through `onSchemaStale`, as the browser sample's reload banner shows. If the app is served from a path below the site's root, set Vite's `base` to that path, so the built pages find their scripts.


## Writing queries

<!-- snippet: typescriptQuery -->
<a id='snippet-typescriptQuery'></a>
```ts
async function showActiveEmployees(): Promise<void> {
  const rows = await scry.employee
      .where(_ => _.active)
      .orderBy(_ => _.name)
      .select(_ =>
          ({
            name: _.name,
            status: _.status,
            manager: _.manager.name,
            department: _.department.name
          }))
      .toList();

  writeTable(
      ["Name", "Status", "Manager", "Department"],
      rows.map(_ => [_.name, _.status, _.manager ?? "", _.department ?? ""]));
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L82-L100' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Members are read as paths, so `_.manager.name` is the server's `Manager.Name`, and any value read through a navigation can be null. Comparison, logic and arithmetic are written as functions (`eq`, `gt`, `and`, `not`, `add`, `coalesce`, `cond`, `concat`, `isIn` and others), as is every function the wire supports (`startsWith`, `year`, `addDays`, `round`, `toDouble` and others):

<!-- snippet: typescriptWhere -->
<a id='snippet-typescriptWhere'></a>
```ts
const rows = await scry.employee
    .where(_ => and(_.active, eq(_.status, "FullTime"), startsWith(_.manager.name, "A")))
    .orderBy(_ => _.name)
    .select(_ => (
        {
          name: _.name,
          manager: _.manager.name,
          department: {
            name: _.department.name
          }
        }))
    .toList();
// { name: string; manager: string | null; department: { name: string | null } }[]
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L34-L48' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptWhere' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Collections are queried through their own methods, such as `_.lines.any(l => gt(l.quantity, 1))` and `_.tags.contains("urgent")`. Grouping, joins and set operations work as they do in LINQ:

<!-- snippet: typescriptGroupBy -->
<a id='snippet-typescriptGroupBy'></a>
```ts
async function showRegions(): Promise<void> {
  const rows = await scry.order
      .groupBy(_ => _.region)
      .select(group =>
          ({
            region: group.key,
            total: group.sum(_ => _.amount),
            count: group.count()
          }))
      .toList();

  writeTable(
      ["Region", "Total", "Orders"],
      rows.map(_ => [_.region, _.total, String(_.count)]));
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L104-L120' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptGroupBy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Terminals that take a condition take it as they do in LINQ:

<!-- snippet: typescriptCount -->
<a id='snippet-typescriptCount'></a>
```ts
async function showActiveCount(): Promise<void> {
  const active = await scry.employee.count(_ => _.active);
  console.log(`${active} active employees`);
  console.log();
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L123-L129' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptCount' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The types follow the server's rules for a pipeline, so a query the server would reject does not compile: `thenBy` must follow an ordering, a grouped query must project, nothing can filter after a projection, and a terminal's condition must come before any projection. A row's type is inferred from the projection.

A constant takes its type from what it is compared with, as it would in C#, so the client sends the same bytes as the equivalent C# query. In `gt(_.amount, 90)`, `90` is sent as a `Decimal` because `Amount` is one. A projected key is sent with its first letter capitalized, like a C# member name, and rows come back under the key as written.

JavaScript's own operators do not work in a query, because a member is an expression rather than a value. Using `>`, `+` or a template literal on a member throws. `&&`, `||`, `!` and `? :` cannot be detected at run time, so `where(_ => a && b)` would send only `b`. Turn on `@typescript-eslint/strict-boolean-expressions` for code that writes queries.

### Paging

`page(size)` returns one page of an ordered query: its `items`, `hasMore`, and a `cursor` if there are more rows. After `skip()` it pages by offset:

<!-- snippet: typescriptPaging -->
<a id='snippet-typescriptPaging'></a>
```ts
async function showPagesByOffset(): Promise<void> {
  const size = 2;
  for (let index = 0; ; index++) {
    const page = await scry.employee
      .orderBy(_ => _.name)
      .skip(index * size)
      .select(_ => ({ name: _.name, status: _.status }))
      .page(size);

    console.log(`Page ${index + 1}, by offset`);
    writeTable(
        ["Name", "Status"],
        page.items.map(_ => [_.name, _.status]));
    if (!page.hasMore) {
      return;
    }
  }
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L193-L212' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptPaging' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Passing the cursor back resumes after the last row. The server seeks to it instead of counting the rows before it, and a row added or removed earlier on does not shift the pages after it ([Paging](paging.md)):

<!-- snippet: typescriptKeyset -->
<a id='snippet-typescriptKeyset'></a>
```ts
async function showPagesByCursor(): Promise<void> {
  let cursor: string | undefined;
  for (let number = 1; ; number++) {
    const page = await scry.employee
      .orderBy(_ => _.name)
      .select(_ => ({ name: _.name, status: _.status }))
      .page(2, cursor);

    console.log(`Page ${number}, by cursor`);
    writeTable(
        ["Name", "Status"],
        page.items.map(_ => [_.name, _.status]));
    if (!page.hasMore) {
      return;
    }

    cursor = page.cursor;
  }
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L216-L236' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptKeyset' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`page()` with no size uses the server's default page size.

### Query filters

`ignoreQueryFilters()` matches the C# client's `IgnoreQueryFilters()`: the query reads the rows the model's query filters hide as well as the rest, where the server's host allows it.

<!-- snippet: typescriptIgnoreQueryFilters -->
<a id='snippet-typescriptIgnoreQueryFilters'></a>
```ts
const deleted = await scry.notice
  .ignoreQueryFilters()
  .where(_ => _.deleted)
  .select(_ => ({ title: _.title }))
  .toList();
```
<sup><a href='/clients/typescript/test/query.test.ts#L107-L113' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptIgnoreQueryFilters' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It applies to the whole query, so the request carries it first wherever in the chain it is written, and it is refused on a query used as a join's inner side, a set operation's operand or a membership test's source. See [Query filters](query-filters.md).

### Headers

`withHeader`, `withHeaders` and `onResponseHeaders` match the C# client's `WithHeader`, `WithHeaders` and `OnResponseHeaders`. They add headers to a single query's request, on top of the transport's, and read the headers of its response:

<!-- snippet: typescriptHeaders -->
<a id='snippet-typescriptHeaders'></a>
```ts
const rows = await scry.order
  .withHeader("X-Correlation", correlationId)
  .onResponseHeaders(_ => trace = _.get("X-Trace"))
  .where(_ => gt(_.amount, 100))
  .select(_ => ({ id: _.id, amount: _.amount }))
  .toList();
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L100-L107' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptHeaders' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Headers belong to the transport, not the query. They are not part of the request the query writes, so a query's bytes are the same with or without them, and it makes no difference where in the chain they are added. `withHeaders` takes a function that writes the headers, and that function runs once per query, so if the query is resent as a body, the body carries the same headers as the first attempt. A live query runs it again for each connection. `onResponseHeaders` also sees the headers of a rejected response, before the error is thrown, and a stream's headers before its first row. A query in a batch cannot have headers of its own, because the batch is a single request, so adding one to a batch throws. A query's header replaces a transport header with the same name.

> [!WARNING]
> The server cannot trust anything a client sends. Use these headers for hints, such as a correlation id or a client build number, never as input to authorization.


## Reading answers

Each query builds a reader alongside its projection, so every value comes back as the type it declares:

- a `long` as a `bigint` and a `decimal` as its exact text, read from the number's text rather than through a JavaScript number;
- bytes as a `Uint8Array`, decoded from base64 or, for a `[BinaryTransfer]` member, read from the raw multipart part its placeholder names;
- an enum checked against the model: a value renamed since the client was generated is mapped back through the aliases the response carries, and a value the model does not have fails as a stale client;
- each row keyed by the names the query used.

A rejected request throws `ScryRequestError` with the server's status, `code` and message. A denial throws its subclass `ScryPermissionError`, and a stale client throws `ScryStaleClientError`. A body cut off partway, an answer of a different kind than the terminal expected, or a placeholder naming a part the response does not contain throws `ScryWireError`, instead of returning a partial answer. `schemaStatus(scry)` reports which stamps the client and the server are on.


## Streams and batches

<!-- snippet: typescriptStream -->
<a id='snippet-typescriptStream'></a>
```ts
let stream = scry
    .order
    .orderBy(_ => _.id)
    .select(_ => ({id: _.id, amount: _.amount}))
    .stream();
for await (const order of stream) {
  show(`${order.id}: ${order.amount}`);
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L71-L80' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptStream' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`stream()` reads rows a line at a time as the server writes them. A failure after the first row throws the same error its status code would have, and a stream that ends before the server's closing marker throws `ScryWireError`, so a truncated stream is never mistaken for a complete answer. Leaving the loop early closes the connection. A projection with `[BinaryTransfer]` members streams as multipart, with each row's parts arriving immediately before the row, and is read like any other stream.

<!-- snippet: typescriptBatch -->
<a id='snippet-typescriptBatch'></a>
```ts
const batch = createBatch(scry);
const count = batch.add(_ => _.employee.count());
const names =
    batch
        .add(_ => _.employee.orderBy(_ => _.name)
            .select(_ => ({ name: _.name }))
            .toList());
await batch.send();

show(`${await count} employees, the first ${(await names)[0]?.name}`);
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L84-L95' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptBatch' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A batch sends all its queries in one request ([Batching](batching.md)). Each entry is answered as it would have been on its own, so if one entry is rejected, its promise rejects and the others still resolve. A batch can be sent only once, and each entry is a single query ending in a terminal.


## Cancelling

Every terminal that returns a single answer, `stream()`, and every live terminal take `{ signal }` as their last argument, as each C# terminal takes a `CancellationToken`:

<!-- snippet: typescriptCancel -->
<a id='snippet-typescriptCancel'></a>
```ts
const signal = AbortSignal.timeout(5_000);
const active =
    await scry
        .employee
        .count(_ => _.active, { signal });
const first =
    await scry
        .employee
        .orderBy(_ => _.name)
        .select(_ => ({ name: _.name }))
        .page(20, { signal });
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L113-L125' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptCancel' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Aborting the signal abandons the request: the fetch stops, the server sees the connection close, and the terminal rejects with the signal's reason (a `TimeoutError` for `AbortSignal.timeout`). If the signal has already been aborted, nothing is sent. On a terminal that takes a condition, the options go after it, or in its place when there is no condition, so `count({ signal })` counts every row. `page` takes them in place of the size or the cursor: `page({ signal })`, `page(20, { signal })` or `page(20, cursor, { signal })`. A signal never changes the request: the query sends the same bytes with or without one.

When a stream's signal aborts, the stream ends with the signal's reason, whether it was waiting for a row or the loop was handling one. It does not look like a stream the server cut off.

A query in a batch is sent with the batch, so the signal passed to `send` is the one that counts: aborting it rejects every entry with the reason. A signal passed to an entry's own terminal is ignored.

A live query's signal ends it for good and closes every connection it holds. A loop over it ends with the reason, whether it was waiting for an answer or for a reconnect. A subscription stops as if its stop function had been called, without calling `onError`. Leaving the loop, or calling the stop function, also ends a live query.

A command's send function takes `{ signal }` too, as in `send.repriceOrder(payload, { signal })`. Aborting it stops the client waiting, but once the server has answered, it does not stop the command: the command carries on and is tracked as pending work ([Commands](#commands)). An attachment's `open({ signal })` abandons the fetch.


## Live queries

A [live query](live-queries.md) is a single request that the server answers again whenever the answer changes. `live()` returns rows, and `liveCount`, `liveLongCount`, `liveAny`, `liveFirstOrDefault` and `liveSingleOrDefault` return a single value. `subscribe` calls back with each new answer:

<!-- snippet: typescriptLive -->
<a id='snippet-typescriptLive'></a>
```ts
async function watchOrders(): Promise<void> {
  console.log("Watching orders. Ctrl+C to stop.");
  console.log();
  const orders = scry.order
    .orderBy(_ => _.id)
    .select(_ => ({ id: _.id, region: _.region, amount: _.amount }))
    .live();

  await new Promise<void>(resolve => {
    const stop = orders.subscribe(
      answer => {
        console.log(new Date().toLocaleTimeString());
        writeTable(
            ["Id", "Region", "Amount"],
            answer.map(_ => [String(_.id), _.region, _.amount]));
      },
      error => {
        console.error(`The live query ended: ${(error as Error).message}`);
        resolve();
      });
    process.once("SIGINT", () => {
      stop();
      resolve();
    });
  });
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L134-L161' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptLive' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A live query can also be read with `for await`. The next answer is not read until the loop asks for it, so a slow reader never builds up a queue of answers. Leaving the loop ends the live query, and so does aborting a signal passed to `live`, which ends the loop with the signal's reason wherever it is waiting ([Cancelling](#cancelling)):

<!-- snippet: typescriptLiveLoop -->
<a id='snippet-typescriptLiveLoop'></a>
```ts
async function readOrders(): Promise<void> {
  console.log("Watching orders. Ctrl+C to stop.");
  console.log();
  const stopping = new AbortController();
  process.once("SIGINT", () => stopping.abort());
  const orders = scry.order
    .orderBy(_ => _.id)
    .select(_ => ({ id: _.id, region: _.region, amount: _.amount }))
    .live({ signal: stopping.signal });

  try {
    for await (const answer of orders) {
      console.log(new Date().toLocaleTimeString());
      writeTable(
          ["Id", "Region", "Amount"],
          answer.map(_ => [String(_.id), _.region, _.amount]));
    }
  } catch (error) {
    if (!stopping.signal.aborted) {
      throw error;
    }
  }
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L166-L190' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptLiveLoop' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The terminals that return a single value work the same way:

<!-- snippet: typescriptLiveCount -->
<a id='snippet-typescriptLiveCount'></a>
```ts
const stop = scry.employee
  .liveCount(_ => _.active)
  .subscribe(
    active => show(`${active} active`),
    error => show(`The live query ended: ${(error as Error).message}`));
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L130-L136' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptLiveCount' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A live query is an `AsyncIterable` that runs until the loop leaves or its signal aborts, and `subscribe` keeps calling back until the function it returns is called or the signal aborts. When a connection ends, the client reconnects and names the last answer it has, so an unchanged answer is not sent again, and the code reading it sees a pause rather than an end. The client reconnects after a temporary server failure, a server-side limit on open subscriptions, a 5xx, 408 or 429 from anything in between, or a failed connection. A rejection, a denial, or the server saying the client is stale ends the live query with that error, because reconnecting would not change the answer. The C# client follows the same rules.

The `retry` option of `createScry` decides how long to wait before reconnecting. It is given the number of failed attempts since the last answer, how long ago that answer was, and why the last attempt failed. It returns a delay in milliseconds, or `undefined` to give up. The default, `backoff`, reconnects immediately, then after one second, doubling each time up to thirty seconds. Each delay is varied at random by up to a fifth, so that clients cut off at the same moment do not all reconnect at the same moment.


## Commands

<!-- snippet: typescriptCommand -->
<a id='snippet-typescriptCommand'></a>
```ts
async function repriceOrder(id: number): Promise<number> {
  const sent = await commands.send.repriceOrder({ id });
  if (sent.status === "Pending") {
    console.log(`Order ${id} is being repriced…`);
  }

  const outcome = await sent.completion;
  switch (outcome.status) {
    case "Completed":
      console.log(`Order ${id} repriced.`);
      return 0;
    case "Failed":
      console.error(`Order ${id} was not repriced: ${outcome.error}`);
      return 1;
    case "Unknown":
      console.error(`Whether order ${id} was repriced is unknown: ${outcome.error}`);
      return 1;
  }
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L242-L262' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`createCommands` takes the object `createScry` returned. Its `send` has one function for each [command](commands.md) in the model, typed by the command's payload and result. Payload values are written the same way as query constants, so a date can be a `Date` or its text, and a `[Flags]` value can be its names. The payload is sent with camel-cased names, and each value in the JSON type the server expects: `long` and `decimal` as numbers, and enums by name. A member the command does not have, or a null for a member that cannot hold one, is rejected before anything is sent.

| `status` | Means |
| --- | --- |
| `Completed` | The command was handled. `result` holds the handler's result, read according to the model. |
| `Failed` | The command was accepted but not carried out: the handler refused or failed, or the target was gone by the time the command arrived. `error` is the reason the server gave. |
| `Pending` | The command was still being handled when the client stopped waiting. `completion` settles with the final outcome, and until then the command is listed in `commands.pending`. |
| `Unknown` | The connection carrying the answer ended, and the server no longer has the outcome or would not report it when asked again. The command may have run. |

A rejection is not an outcome. A command the server refuses to accept (malformed, denied, or over a limit) never ran, so sending it throws, as a rejected query does. Every outcome has a `completion`, which never rejects; for an outcome that is already final it is the outcome itself. `resultOf` returns the result of a completed command and throws `ScryCommandFailedError` for any other outcome:

<!-- snippet: typescriptCommandResult -->
<a id='snippet-typescriptCommandResult'></a>
```ts
const commands = createCommands<Commands>(scry);
await commands.ready;
if (!commands.can("createEmployee")) {
  return;
}

const hired =
    await commands
        .send
        .createEmployee({name: "Ann", departmentId: 1, status: "FullTime"});
const {id} = resultOf(await hired.completion);
const deletable =
    await scry.employee
        .where(_ => eq(_.id, id))
        .select(_ => ({name: _.name, deletable: _.canDeleteEmployee}))
        .single();
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L141-L158' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptCommandResult' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

If the server finishes a command within its sync window, it returns the outcome straight away. Otherwise it returns a pending receipt, and streams the outcome on the same response ([A command that takes longer](commands.md#a-command-that-takes-longer)). `createCommands` takes options as a second argument. Its `wait` sets how many milliseconds the client waits before returning `Pending` (three seconds by default; `Infinity` waits for the outcome). If a pending command's connection ends before the outcome arrives, the client reconnects using the command's id, with the same `retry` policy as live queries unless the options set a `retry` of their own.

`commands.pending` lists each command from the moment it goes pending until its outcome has been seen. A completed command leaves the list after the number of milliseconds the `completedLinger` option sets (eight seconds by default). A failed or unknown command stays until `clearFinished()` is called, since someone should see it. `onPendingChanged` fires when the list changes. `close()` stops tracking, and any command still tracked ends as `Unknown`; the server still finishes every command it accepted.

`commands.can("createEmployee")` says whether this caller may send the command at all. It is `false` until the server has answered. The first call sends the request, `ready` settles when the answer arrives, and `onCapabilitiesChanged` fires when it changes. A denied command makes the client ask again. Each targeted command also adds a `can{Command}` member to its target type, which the server evaluates from the command's policy and a query reads like any other member, as `deletable` does above. Both are advisory: the server checks again on every command.

Each has a partner that says why not: `commands.whyNot("createEmployee")` and a `whyNot{Command}` member. Each is `undefined` or `null` where the caller may send the command, and otherwise holds the reason the policy gave or the server's default.

A [capability](capabilities.md) that is not a command is read the same way, through `commands.can("viewArchive")` and `commands.whyNot("viewArchive")`. A targeted capability adds the same two members to its target. A capability has nothing to send, so `commands.send` has no function for it.

Some refusals arrive as a `Failed` outcome rather than as a thrown error:

| Refusal | Status and code | The outcome carries |
| --- | --- | --- |
| The payload breaks the command's DataAnnotations or a validator | `400`, `InvalidPayload` | `errors`, one entry per problem |
| An `ICommandReasons` policy refuses the row with a reason | `409`, `Refused` | The reason, in `error` |
| The target row is gone, or hidden from this caller | `404`, `NotFound` | The server's message, in `error` |
| The server is [read-only](commands.md#a-server-that-takes-no-commands) | `409`, `ReadOnly` | The reason, in `error`. The client then asks again what the caller may send. |

Each entry in `errors` has a `message`. Where the error is about one value, it also has the payload `member`, named by the key it is written with (`name`), and the `index` of a list element. See [Saying what was wrong](commands.md#saying-what-was-wrong). `commands.readOnly` says why the server takes no commands, for a banner, and is `undefined` while it takes them.


## Binary members and attachments

A `[BinaryTransfer]` member's values are sent as raw multipart parts alongside the JSON, and read back as the same `Uint8Array` a base64 value gives, whether the answer is a list, a batch or a stream. The query itself does not change.

An [attachment](attachments.md)'s content is never part of a query's answer. It is fetched separately:

<!-- snippet: typescriptAttachment -->
<a id='snippet-typescriptAttachment'></a>
```ts
async function showPhotos(): Promise<void> {
  const employees = await scry.employee
    .orderBy(_ => _.id)
    .select(_ => ({ id: _.id, name: _.name, photo: _.photo }))
    .toList();

  const rows: string[][] = [];
  for (const employee of employees) {
    const photo = await employee.photo.open();
    if (photo === null) {
      rows.push([employee.name, "none"]);
      continue;
    }

    const bytes = await photo.bytes();
    rows.push([employee.name, `${bytes.length} bytes of ${photo.contentType}`]);
  }

  writeTable(["Name", "Photo"], rows);
}
```
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L266-L287' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptAttachment' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each row comes back with a handle built from its key. `open()` fetches the content from the attachment endpoint in a request of its own, which the server authorizes again. It returns `null` when the stored value is null, and throws `ScryRequestError` with status 404 when the server will not return the content: a missing row, a row hidden by a policy, and a row the check refuses all get the same answer. The opened content has the content type the member declares, an advisory `length`, the `body` as a stream, and `bytes()` and `blob()`. The content can be read only once, through any one of these.

A projection can return an attachment alongside its row's key, as in the example above, or one navigation away, as in `{ id: _.department.id, handbook: _.department.handbook }`. The handle uses the key to find its row, so leaving the key out throws when the query is written. So does filtering, ordering or grouping by an attachment, or passing one through `distinct()`, a set operation or `selectMany()`. A handle holds only the source, the member and the key, so it stays usable after the response it came from is gone.


## Developing the client

In this repository the client is TypeScript source, which Node 23.6 or later runs directly, so the tests and the samples need no build step.

```bash
cd clients/typescript
npm ci
npm run check
```

`check` type-checks the code, including the type-level assertions in `test/types.ts`, and runs the tests. None of them need a server. They read fixtures that the .NET side keeps as Verify snapshots in `src/Scry.Tests/TypeScript`: the wire vocabulary, the test model's description, the request corpus, and each endpoint's HTTP exchanges. So a change on the .NET side shows up as a failing client test. Accept a changed snapshot as with any other, then update the client to match.

`test/server.test.ts` is the one deliberate exception: an end-to-end test against a running `Sample.WebServer`. It generates the model from the server's introspection URL, which checks the generator against what a real server serves, then sends real queries, streams, batches, live queries, commands and attachment fetches through it. It is skipped unless `SCRY_SERVER` points at the server:

```bash
SCRY_SERVER=http://localhost:5249 node --test test/server.test.ts
```

It writes to the sample's database, including commands and a bulk reprice, so anything that reads the seeded rows afterwards finds them changed. `Sample.WebServer` creates a fresh database each time it starts.

`samples/Sample.TypeScriptClient/integration.ps1` runs everything end to end, as CI's Windows job does after the test suites. It builds `Sample.WebServer`, whose build writes the description, and starts it. It then generates the client three times: from the build's description, from the description the server writes on startup, and from the introspection endpoint. It fails unless all three match. Finally it runs the console sample, drives the browser sample headless in Edge or Chrome, and runs the server tests, all against that server. Like the .NET suites, it needs LocalDB.

```powershell
./samples/Sample.TypeScriptClient/integration.ps1
```

The models generated from the two fixture descriptions are committed under `clients/typescript/test/generated`. After changing the generator, or after the .NET side accepts a new description, generate them again and review the diff as part of the generator change:

```bash
npm run fixtures
```

### The published package

npm gets a compiled build, not the source. Node does not strip types from files under `node_modules`, so a TypeScript package would not run once installed. Neither would its Vite plugin, since Vite leaves a config's imports from `node_modules` for Node to load. `npm run build` compiles the client and its declarations into `dist/`. It also copies in the two modules the client imports from `src/Scry.Tests/TypeScript` (the wire vocabulary and the .NET base class library's enums), and writes the package's own `package.json` and readme. The version is the one `src/Directory.Build.props` sets for the NuGet packages, unless `--version` is passed. The source folder's `package.json` is marked private, so the source cannot be published by mistake.

```bash
npm run build
npm run verify-package
```

`verify-package` packs `dist/` and installs the tarball into a new project in a temporary folder, where nothing can resolve to this repository. It then checks four things: the installed `scry-codegen` writes the same model as the source generator; code written against the package type-checks without Node's types; Node runs that code, and it sends the same request as the C# client; and a Vite build generates a model through the installed plugin. It installs Vite from the registry, so it is not part of `check`.

CI's TypeScript job builds, packs and verifies the package on every run, and keeps the tarball. On a version tag, once the .NET suites, the end-to-end run and that job have passed, the `publish-npm` job publishes the tarball at the tag's version. Like the NuGet job, it uses trusted publishing: npm checks GitHub's token against the publisher configured for the package, so no token is stored, and the package carries provenance. A version that is already published is skipped, and a prerelease is published under the `next` tag. The trusted publisher is set up on npmjs.com, for this repository, the `build.yml` workflow and the `npm` environment.
