# TypeScript

The C# client is generated from the model DLL, which only a .NET project can read. The TypeScript client is generated from the server's [introspection](introspection.md) document instead, the same description of the allow-listed surface the query explorer reads. The generator reads it from a running server or from a saved file. Like the C# client, it never references the model assembly.

For any query, the TypeScript client sends the same request bytes as the C# client. This matters because the cache, the URL form and the audit all key off those bytes. The client's tests write every query in the .NET test corpus and compare the bytes with the C# client's ([Developing the client](#developing-the-client)).

Answers come back typed as the query asked for them. A `long` arrives as a `bigint` and a `decimal` as its exact text, so no value passes through a JavaScript number that is too small to hold it.

The client is published to npm as `scry-client`, at the same version as the NuGet packages. Over HTTP it supports queries, streams, batches, live queries, commands, binary parts and attachments. There is no TypeScript equivalent of the SignalR transport, the Blazor components or the [debug sidecar](sidecar.md).


## Installing

```bash
npm install scry-client
```

The package holds the client compiled to JavaScript, with type declarations, and has no dependencies. It runs on Node 22.18 or later, and in any browser a bundler targets. The declarations use only the fetch API's types (`Headers`, `Response`, `AbortSignal`, `ReadableStream`, `Blob`, `URL`), which either the DOM library or Node's types provide, so a browser app needs no extra type packages. The package has four entry points:

| Entry point | What it is |
| --- | --- |
| `import ... from "scry-client"` | The client: `createScry`, `httpTransport`, batches, live queries, commands, and the operators and functions used to write queries. |
| `import { scryQuery } from "scry-client/tanstack"` | The [TanStack Query adapter](#with-tanstack-query), which gives a query to TanStack's hooks for React, Vue, Solid, Svelte or Angular. |
| `import { scry } from "scry-client/vite"` | The [Vite plugin](#with-vite), which generates the model when a build starts. `vite` 8 or later is an optional peer dependency, needed only by apps that import the plugin. |
| `npx scry-codegen` | The [generator](#running-the-generator), as a command. |

The generated model is a TypeScript file in the app, imported like any other module. It is compiled with the rest of the app's code, by `tsc`, a bundler, or Node 23.6 or later, which runs TypeScript directly. Because the package shares the NuGet packages' version, the client from a release always matches the wire format of the server from that release.


## Quick start

**Generate the model.** The generator reads the server's description of its surface. A running server serves it at `{explorer route}/introspect`, which is `/scry/introspect` for a server that calls `MapScryExplorer()` with its default route. The route answers only where the explorer's guard lets the request through, which by default means in Development ([Query explorer](explorer.md#setting-it-up)). Against the sample server:

```bash
npx scry-codegen --input http://localhost:5000/scry/introspect --output src/scry.generated.ts
```

A saved description works as well, and needs neither the explorer nor a running server: `--input scry.description.json`. [Generating the model](#generating-the-model) shows how the server's build, or the server itself, writes one.

**Make the client.** `createScry` takes the generated `schema` and a transport pointed at the endpoint passed to `MapScry`. The generated file also exports the `Sources` and `Commands` types:

```ts
import { createCommands, createScry, httpTransport } from "scry-client";
import { schema, type Commands, type Sources } from "./scry.generated.ts";
```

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

`onSchemaStale` reports a server that has moved to another model ([Schema stamps](#schema-stamps)). `createCommands` is needed only to send [commands](#commands).

**Run a query.** Each source is a property of the client, under its name camel-cased (`Employee` is `scry.employee`):

<!-- snippet: typescriptClientQuery -->
<a id='snippet-typescriptClientQuery'></a>
```ts
const employees = await scry.employee
    .where(_ => _.active)
    .orderBy(_ => _.name)
    .select(_ => (
        {
          name: _.name,
          status: _.status,
          manager: _.manager.name,
          department: _.department.name
        }))
    .toList();
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L54-L66' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptClientQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Every call before `toList()` only describes the query, and nothing is sent until then. `toList()` is a **terminal**: a call that sends the query and returns a promise of its answer. [Writing queries](#writing-queries) lists every operator and terminal.


## Generating the model

The generator works from a description of the server's surface: the [introspection](introspection.md) document the explorer reads. That surface depends only on the model, read from its attributes the same way the C# generator reads them. So the description can be written from the model DLL during a build, without starting a server. A server can also write it on startup, and a running server serves it at a URL. A saved or committed copy works as well as the original. The generator needs one description, from any of these sources:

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

A fresh clone, or a CI job, runs `dotnet tool restore` before it builds. `Sample.WebServer`, in this repository, runs the tool's project instead of an installed tool, and writes one description into each TypeScript sample's folder, passing `--max-page-size 200` and `--comments` because its `Program.cs` sets `MaxPageSize` to 200 and turns `DescribeComments` on ([`Sample.WebServer.csproj`](../samples/Sample.WebServer/Sample.WebServer.csproj)).

`Scry.Describe` reads the model DLL with the source generator's reader, without loading it, and stamps it the way the generator does. The result is the same description the server gives of the same model, which `ModelDescriptionTests` checks byte for byte. It writes the file only when the description has changed, to a temporary file that is then moved into place, so a file watcher fires only on a real change and never sees a half-written file. The step fails with an explanation if the model is missing, exposes nothing a client could use, or would be rejected by the generator.

| Option | |
| --- | --- |
| `--model` | The model assembly that declares the `[Queryable]` types. |
| `--output` | Where to write the description. |
| `--max-page-size` | The server's `ScryOptions.MaxPageSize`, if it sets one. |
| `--query-url-limit` | The server's `ScryOptions.QueryUrlLimit`, if it sets one. |
| `--comments` | Write the model's [comments](#comments) too, from the XML file beside the model assembly: what the server does with `ScryOptions.DescribeComments`. |

The tool's version has to match the server's Scry packages, because the description carries the schema stamp the server compares every request with.

### At startup

A host calls `WriteScryDescription` once the app is built:

<!-- snippet: describeAtStartup -->
<a id='snippet-describeAtStartup'></a>
```cs
app.WriteScryDescription("client/scry.description.json");
```
<sup><a href='/src/Scry.Tests/DescriptionFileTests.cs#L14-L16' title='Snippet source file'>snippet source</a> | <a href='#snippet-describeAtStartup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`WriteScryDescription` writes the document that `{explorer route}/introspect` serves, minus the settings only the explorer uses (where it sends queries, and whether it offers SQL), to a path relative to the content root. It includes the limits the host configured, whereas a description written at build time has to be given them as options. The description exposes the whole allow-listed surface, so it is written only in Development unless `always: true` is passed. Like the build step, it writes only when the contents have changed.

### Running the generator

```bash
npx scry-codegen --input ../Server/scry.description.json --output src/scry.generated.ts
```

| Option | |
| --- | --- |
| `--input` | The description: a file written by either method above, a saved copy of one, or the explorer's introspection URL (`{explorer route}/introspect`, by default `/scry/introspect`, mapped by `MapScryExplorer` and served in Development by default). The generator's request carries no cookie or token. |
| `--output` | Where to write the generated TypeScript. The file is left untouched if it already matches. |
| `--runtime` | The module the generated code imports the client's types from. Defaults to `scry-client`. |

The generator rejects a description from a different introspection version, and any type display it does not recognize, so generating against a newer server fails loudly instead of guessing. The generated file records the description's schema stamp, which every request sends ([Schema stamps](#schema-stamps)).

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

The plugin writes a real file rather than a virtual module, because the type checker and the editor read files. If the description does not exist yet, on a machine where the server has not been built, the plugin keeps the existing generated file and logs a warning. The build fails only if there is no generated file either. `input` can also be a running server's introspection URL, read once when the build starts. Paths are relative to Vite's root. The plugin's third option, `runtime`, is the generator's `--runtime`: the module the generated code imports the client's types from, `scry-client` by default.

The plugin is optional. `vite` is an optional peer dependency, at version 8 or later, and the client's main entry point does not import it, so an app without Vite runs `scry-codegen` instead.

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
| [NodaTime](nodatime.md)'s `Instant`, `LocalDate`, `LocalTime`, `LocalDateTime`, `OffsetDateTime` | Each as its ISO 8601 text, to the nanosecond. A constant for an `Instant` can also be a `Date`. |
| `byte[]` | `Uint8Array` |
| `[Attachment] byte[]` | `AttachmentMember` in a query, `Attachment` in a row |
| `ScryFile`, on a command | `Upload`: the browser's `File`, or `{ name, content }` with a `Blob` ([Files](#files)) |
| An enum | A union of its names |
| `T?` | `T \| null` |
| A [masked](masking.md) `string` or `byte[]` | `string \| null` or `Uint8Array \| null`, since it reads as null where it is hidden |

Introspection does not say whether any other `string` or `byte[]` member can be null, so none is typed as nullable. The C# client's generated models follow the same rule. A nullable value in a command payload can be omitted.

### Comments

Where the description carries the model's documentation comments, they are written as JSDoc on what is generated, so an editor shows them on hover and in completion: on each interface and its members, on each source, and on each command, capability and result. An enum's values are listed in the enum's own comment, since an editor shows nothing for one element of an array. A `can…` or `whyNot…` member says what its command or capability is for.

A description carries them only where it was asked to: from a server with [`DescribeComments`](server.md#describing-the-models-comments) on, or from `scry-describe --comments`. They are in the types alone. The `schema` object, which is what reaches a browser, never has them.


## Connecting

`createScry` takes the generated `schema` and these options:

| Option | Meaning |
| --- | --- |
| `transport` | How requests are sent. `httpTransport` is the one the package provides. A client without one can still write a query's request with `toRequest()`, and every terminal throws. |
| `onSchemaStale` | Called once, with the client's and the server's stamp and the server's wire version, the first time a response shows the server is on another model or a newer wire format ([Schema stamps](#schema-stamps)). |
| `defaultProjection` | `"server"` leaves the projection of a query with no `select` to the server, as a C# source written by hand does. By default (`"model"`) the client lists the model's members, as a generated C# client does. |
| `stamp` | `false` leaves the schema stamp off every request. |
| `retry` | When a live query or a pending command reconnects ([Live queries](#live-queries)). |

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

A request is sent as a URL when it fits within the server's URL budget and reads nothing sensitive, so that a cache between the client and the server can keep the answer. Otherwise it is sent as a body.

- A URL holds the request [compressed](wire-format.md#the-url-form), which takes `CompressionStream` with the `deflate-raw` format: every current browser has it, and so has Node. Where it is missing, every request is sent as a body, and nothing else changes.
- A batch is one request, so it is a URL or a body as a whole. One query in it that reads something sensitive makes all of it a body.
- The URL budget is the longest encoded query the server wants sent as a URL: `ScryOptions.QueryUrlLimit`, 4,096 characters by default. The server advertises it on every response in the `Scry-Url-Limit` header, rather than enforcing it.
- A URL rejected before it reaches the server (a `400`, `404`, `414` or `431` without that header) is resent as a body, and the client never again sends one that long as a URL.
- A `405` turns URLs off altogether.
- A request the server says must be sent as a body is resent as one.

The C# client behaves the same way, and [Which transport a query gets](caching.md#which-transport-a-query-gets) shows these choices as a diagram.

### Schema stamps

The generated file records the schema stamp of the description it was generated from: a hash of the server's queryable surface. Every request sends it (unless `stamp: false`), and every response, a refusal included, carries the server's. When the two differ, the client calls `onSchemaStale` once. Queries keep working after the model changes, so a deployed app should offer a reload rather than force one, as the [browser sample](#in-a-browser)'s banner does. `schemaStatus(scry)` reports which stamps the client and the server are on. See [Schema versioning](schema-versioning.md).

A server on a newer [wire format](wire-format.md#versioning) than the client reads is reported the same way, from the `Scry-Wire-Version` header every response carries, even where the two stamps are the same. An answer written in a newer format is refused with a `ScryWireError`.


## Writing queries

A query starts at a source, adds operators, and ends in a terminal, as the [quick start](#quick-start)'s query does. Members are read as paths, so `_.manager.name` is the server's `Manager.Name`, and any value read through a navigation can be null.

### Operators and terminals

The client has the operators and terminals below. Each means what its C# counterpart does; [Writing queries](querying.md) explains them, and [Terminals](querying.md#terminals) lists what each returns.

| Operators | |
| --- | --- |
| Filtering and ordering | `where`, `orderBy`, `orderByDescending`, `thenBy`, `thenByDescending`, `reverse`, `skip`, `take` |
| Shaping | `select`, `distinct`, `groupBy` (followed by a `where` over the groups, and a `select`), `selectMany`, `ofType` |
| Combining sources | `join`, `leftJoin`, `rightJoin`, `groupJoin`, `union`, `concat`, `intersect`, `except` |
| The whole query | `ignoreQueryFilters` ([Query filters](#query-filters)), `withHeader`, `withHeaders`, `onResponseHeaders` ([Headers](#headers)) |

| Terminals | |
| --- | --- |
| Rows | `toList`, `page` ([Paging](#paging)), `stream` ([Streams and batches](#streams-and-batches)) |
| One row | `first`, `firstOrDefault`, `single`, `singleOrDefault`, `last`, `lastOrDefault`, `elementAt`, `minBy`, `maxBy` |
| A value | `count`, `longCount`, `any`, `all`, `sum`, `average`, `min`, `max` |
| Live | `live`, `liveCount`, `liveLongCount`, `liveAny`, `liveFirstOrDefault`, `liveSingleOrDefault` ([Live queries](#live-queries)) |

A one-row terminal without `OrDefault` rejects with an `Error` where no row matched, and `single` and `singleOrDefault` where more than one did, as their C# counterparts throw. The `OrDefault` forms resolve to `null` where no row matched.

`toRequest()` returns the wire request a list of the rows would send, without sending it.

Inside a lambda, comparison, logic and arithmetic are written as functions: `eq`, `ne`, `lt`, `le`, `gt`, `ge`, `isNull`, `hasValue`, `and`, `or`, `not`, `add`, `sub`, `mul`, `div`, `mod`, `neg`, `coalesce`, `cond`, `concat` and `isIn`. `ignoringCase` and `matchingCase` wrap a string to compare it without or with regard to case, as `StringComparison.OrdinalIgnoreCase` and `StringComparison.Ordinal` do in C#. Every function the wire supports is a function too (`startsWith`, `year`, `addDays`, `round`, `toDouble` and others):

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

Collections are queried through their own methods, such as `_.lines.any(line => gt(line.quantity, 1))` and `_.tags.contains("urgent")`. Grouping, joins and set operations work as they do in LINQ:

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
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L102-L118' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptGroupBy' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L121-L127' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptCount' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The types follow the server's rules for a pipeline, so a query the server would reject does not compile: `thenBy` must follow an ordering, a grouped query must project, nothing can filter after a projection, and a terminal's condition must come before any projection. A row's type is inferred from the projection.

A constant takes its type from what it is compared with, as it would in C#, so the client sends the same bytes as the equivalent C# query. In `gt(_.amount, 90)`, `90` is sent as a `Decimal` because `Amount` is one. The keys of a `select` object are sent with their first letter in upper case, as a C# anonymous type's member names would be (`name` is sent as `Name`), and each row comes back under the key as the query wrote it.

JavaScript's own operators do not work in a query, because a member is an expression rather than a value. Using `>`, `+` or a template literal on a member throws. `&&`, `||`, `!` and `? :` cannot be detected at run time, so `where(_ => a && b)` would send only `b`. Turn on `@typescript-eslint/strict-boolean-expressions` for code that writes queries.

### Paging

`page(size)` returns one page of an ordered query: its `items`, `hasMore`, a `cursor` if there are more rows, and a `previous` if it is not the first page. After `skip()` it pages by offset, and has neither:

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
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L191-L210' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptPaging' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L214-L234' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptKeyset' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`page()` with no size uses the server's default page size.

`previous` goes where `cursor` goes, and asks for the page before. The browser sample's table keeps both, for its two buttons:

<!-- snippet: typescriptWebKeyset -->
<a id='snippet-typescriptWebKeyset'></a>
```ts
let after: string | undefined;
let before: string | undefined;

async function load(from: string | undefined): Promise<void> {
  const page = await scry.employee
    .orderBy(_ => _.name)
    .select(_ => ({ name: _.name, status: _.status, department: _.department.name }))
    .page(pageSize, from);

  after = page.cursor;
  before = page.previous;
  fill("employees", page.items.map(_ => [_.name, _.status, _.department ?? ""]));
  next.disabled = !page.hasMore;
  previous.disabled = before === undefined;
}
```
<sup><a href='/samples/Sample.TypeScriptWeb/src/keyset.ts#L8-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptWebKeyset' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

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
<sup><a href='/clients/typescript/test/query.test.ts#L115-L121' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptIgnoreQueryFilters' title='Start of snippet'>anchor</a></sup>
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

- Headers belong to the transport, not the query. They are not part of the request the query writes, so a query's bytes are the same with or without them, and it makes no difference where in the chain they are added.
- A query's header replaces a transport header with the same name.
- `withHeaders` takes a function that writes the headers. It runs once per query, so a query resent as a body carries the same headers as the first attempt. A live query runs it again for each connection.
- `onResponseHeaders` also sees the headers of a rejected response, before the error is thrown, and a stream's headers before its first row.
- A query in a batch cannot have headers of its own, because the batch is a single request, so adding one to a batch throws.

> [!WARNING]
> The server cannot trust anything a client sends. Use these headers for hints, such as a correlation id or a client build number, never as input to authorization.


## Reading answers

Each query builds a reader alongside its projection, so every value comes back as the type it declares:

- a `long` as a `bigint` and a `decimal` as its exact text, read from the number's text rather than through a JavaScript number;
- bytes as a `Uint8Array`, decoded from base64 or, for a `[BinaryTransfer]` member, read from the raw multipart part its placeholder names;
- an enum checked against the model: a value renamed since the client was generated is mapped back through the aliases the response carries, and a value the model does not have fails as a stale client;
- each row keyed by the names the query used.

| Error | Thrown when |
| --- | --- |
| `ScryRequestError` | The server rejected the request. It carries the `status`, the `code` and the server's message, and the server's schema stamp as `serverStamp`. `requiresBody` is `true` for a request refused for travelling as a URL, and `errors` lists what was wrong with a command's payload. |
| `ScryPermissionError` | A subclass of `ScryRequestError`, for a denial. |
| `ScryStaleClientError` | The server or the reader attributes the failure to a client generated against another model. |
| `ScryWireError` | A body was cut off partway, an answer was of a different kind than the terminal expected, or a placeholder named a part the response does not contain. The client never returns a partial answer. |
| `ScryNotServedError` | The server maps no route for what was asked: it does not serve live queries, or does not take commands. |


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

A batch sends all its queries in one request ([Batching](batching.md)), as a URL where it fits, so that a browser can keep the answer and be told `304` the next time. Each entry is answered as it would have been on its own, so if one entry is rejected, its promise rejects and the others still resolve. A batch can be sent only once, and each entry is a single query ending in a terminal.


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

A command's send function takes `{ signal }` too, as in `send.repriceOrder(payload, { signal })`. Aborting it stops the client waiting, never the command, and the send rejects with the signal's reason. The client goes on reading the answer, so the request goes on and the server finishes the command, and a command whose outcome has not arrived is tracked as pending work ([Commands](#commands)), whether or not the server had answered yet. One the server turns out to have refused ends there `Failed`, with the server's reason. One whose connection ends before any answer ends `Unknown`, since whether it was accepted cannot be known. A signal that was already aborted sends nothing. An attachment's `open({ signal })` abandons the fetch.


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
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L132-L159' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptLive' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L164-L188' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptLiveLoop' title='Start of snippet'>anchor</a></sup>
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

Each live query is a request held open. HTTP/2 shares one connection between them all. Over HTTP/1.1, which is what a development server on plain `http://` uses, a browser opens at most six connections to an origin, and every tab of the app counts toward them: past that, nothing else loads until one closes. The C# client can put them all on one socket with SignalR, and this client has no such transport, so serve the app over HTTP/2 and have components share a live query where they can, which [TanStack Query](#with-tanstack-query) does for them.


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
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L240-L260' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`createCommands` takes the object `createScry` returned. Its `send` has one function for each [command](commands.md) in the model, typed by the command's payload and result. Payload values are written the same way as query constants, so a date can be a `Date` or its text, and a `[Flags]` value can be its names. The payload is sent with camel-cased names, and each value in the JSON type the server expects: `long` and `decimal` as numbers, and enums by name. A member the command does not have, or a null for a member that cannot hold one, is rejected before anything is sent.

| `status` | Means |
| --- | --- |
| `Completed` | The command was handled. `result` holds the handler's result, read according to the model. |
| `Failed` | The command was not carried out: the handler refused or failed, or the server refused the command before accepting it for a reason a person can act on, such as a target that was gone by the time the command arrived (see below). `error` is the reason the server gave. |
| `Pending` | The command was still being handled when the client stopped waiting. `completion` settles with the final outcome, and until then the command is listed in `commands.pending`. |
| `Unknown` | The connection carrying the answer ended, and the client could not learn the outcome: the server no longer had it, the server would not report it when asked again, or the client stopped asking (`retry` gave up, or `close()` was called). The command may have run. |

Where the server gave no reason of its own, `error` holds one of the fixed texts listed under [Outcomes](commands.md#outcomes).

A rejection is not an outcome. A command the server refuses to accept (malformed, denied, or over a limit) never ran, so sending it throws, as a rejected query does. Every outcome has a `completion`, which never rejects; for an outcome that is already final it is the outcome itself. `resultOf` returns the result of a completed command, throws `ScryCommandFailedError` for a failed or unknown one, and throws an `Error` for a pending one, whose `completion` has to be awaited first:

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

A command the server handles in the request is answered with its outcome once its handler has returned. One the server hands to a message bus is answered with its outcome if that arrives within the server's sync window, and otherwise with a pending receipt, with the outcome streamed on the same response ([A command that takes longer](commands.md#a-command-that-takes-longer)). `createCommands` takes options as a second argument. Its `wait` sets how many milliseconds the client waits, counted from the send, before returning `Pending` (three seconds by default; `Infinity` waits for the outcome), whichever way the server handles the command. If the connection of a command the server answered as pending ends before the outcome arrives, the client reconnects using the command's id, with the same `retry` policy as live queries unless the options set a `retry` of their own.

The diagram shows every way a `send` function can end, and how a `Pending` outcome ends on its `completion`:

```mermaid
stateDiagram-v2
    direction TB
    state "Throws" as Thrown
    [*] --> Sending: commands.send.createEmployee(payload)
    Sending --> Thrown: refused for the request or the caller, the connection ended before an answer, or aborted
    Sending --> Failed: 404, 409 or 400 InvalidPayload, or the handler failed
    Sending --> Completed: handled within wait
    Sending --> Pending: still running when wait ran out
    Sending --> Unknown: the connection was lost and the command with it, within wait
    Pending --> Completed: handled, on completion
    Pending --> Failed: the handler failed, on completion
    Pending --> Unknown: asking again by id found nothing or was refused, retry gave up, or close() was called
    Thrown --> [*]
    Failed --> [*]
    Completed --> [*]
    Unknown --> [*]
```

`commands.pending` lists each command from the moment it goes pending until its outcome has been seen. A completed command leaves the list after the number of milliseconds the `completedLinger` option sets (eight seconds by default). A failed or unknown command stays until `clearFinished()` is called, since someone should see it. `onPendingChanged` fires when the list changes. `close()` stops tracking and ends every connection, and any command still tracked ends as `Unknown`. A command a bus carries is still finished by its worker. One the server was handling in its request is stopped, since its connection ended.

`commands.can("createEmployee")` says whether this caller may send the command at all. It is `false` until the server has answered. The first call sends the request, `ready` settles when the answer arrives, and `onCapabilitiesChanged` fires when it changes. A denied command makes the client ask again, and `commands.refreshCapabilities()` asks again at any time. Each targeted command also adds a `can{Command}` member to its target type, which the server evaluates from the command's policy and a query reads like any other member, as `deletable` does above. Both are advisory: the server checks again on every command.

Each has a partner that says why not: `commands.whyNot("createEmployee")` and a `whyNot{Command}` member. Each is `undefined` or `null` where the caller may send the command, and otherwise holds the reason the policy gave or the server's default.

A [capability](capabilities.md) that is not a command is read the same way, through `commands.can("viewArchive")` and `commands.whyNot("viewArchive")`. A targeted capability adds the same two members to its target. A capability has nothing to send, so `commands.send` has no function for it.

Some refusals arrive as a `Failed` outcome rather than as a thrown error:

| Refusal | Status and code | The outcome carries |
| --- | --- | --- |
| The payload breaks the command's DataAnnotations or a validator | `400`, `InvalidPayload` | `errors`, one entry per problem |
| An `ICommandReasons` policy refuses the row with a reason | `409`, `Refused` | The reason, in `error` |
| The target row is gone, or hidden from this caller | `404`, `NotFound` | The server's message, in `error` |
| The server is [read-only](command-policies.md#a-server-that-takes-no-commands) | `409`, `ReadOnly` | The reason, in `error`. The client then asks again what the caller may send. |

Each entry in `errors` has a `message`. Where the error is about one value, it also has the payload `member`, named by the key it is written with (`name`), and the `index` of a list element. See [Saying what was wrong](command-policies.md#saying-what-was-wrong). `commands.readOnly` says why the server takes no commands, for a banner, and is `undefined` while it takes them.


### Files

A command's [file](commands.md#files) is set to the `File` a file box gives:

<!-- snippet: typescriptCommandFile -->
<a id='snippet-typescriptCommandFile'></a>
```ts
// The file box's own File is what is sent: the browser reads it from the disk as it goes.
async function setPhoto(): Promise<void> {
  const id = document.querySelector<HTMLInputElement>("#photo-id")!.valueAsNumber;
  const [photo] = document.querySelector<HTMLInputElement>("#photo-file")!.files!;
  if (photo === undefined) {
    status("Choose a file first.");
    return;
  }

  await send(() => commands.send.setEmployeePhoto({ id, photo }), `Employee ${id} has a new photo.`);
}
```
<sup><a href='/samples/Sample.TypeScriptWeb/src/commands.ts#L157-L169' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptCommandFile' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A file from anywhere else is an object of a `name` and a `Blob`, as in `{ name: "ann.svg", content: new Blob([drawing], { type: "image/svg+xml" }) }`. The blob's `type` is sent as the content type, without any parameters, and `application/octet-stream` where it has none.

The file goes after the command in the same request, and the browser reads it from where it is as it sends it. A file that is larger than the command takes, or of another type, is refused before anything is sent: the outcome is `Failed`, with an entry in `errors` naming the property. `wait` is counted from the start, so a long upload can be reported as `Pending` while it is still being sent. Aborting stops the waiting and not the sending, as for any command.

A transport of the application's own adds `upload(json, files, signal)` to carry them. `httpTransport` has it.


### The command mailbox

Where the server keeps [a command mailbox](command-mailbox.md), the commands follow it with one call:

<!-- snippet: typescriptMailbox -->
<a id='snippet-typescriptMailbox'></a>
```ts
const commands = createCommands<Commands>(scry, {
  labels: {
    setEmployeeStatus: _ => `Set 'Employee ${_.id}' status to ${_.status}`
  }
});
commands.onPendingChanged(() => {
  for (const command of commands.pending) {
    if (command.sentElsewhere) {
      show(`${command.label}: ${command.status}`);
    }
  }
});
await commands.followMailbox();
```
<sup><a href='/samples/Sample.TypeScriptClient/src/examples.ts#L163-L177' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptMailbox' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`followMailbox()` opens one connection, kept open and opened again under the `retry` policy until `close()`, and settles once the mailbox has been read for the first time. It rejects with `ScryNotServedError` where the server keeps no mailbox and with `ScryPermissionError` where the caller has no name, and can then be called again.

Each pending command has a `label`, for a person to read. By default the label is the command's name and the row it acts on, such as `SetEmployeeStatus · Employee 3`. The `labels` option gives each command type a label of its own, made from its payload, as the example above does. The payload is read as the model says. For a command sent from somewhere else, it is the payload the mailbox kept, so every tab shows the same label. A label that throws, or a payload the client cannot read, falls back to the default.

What the mailbox lists is in `commands.pending`, beside what these commands sent. A command the same caller sent from somewhere else (another tab, another machine, this page before it was reloaded) has `sentElsewhere` set, and its `completion` settles when the mailbox says how it ended. Its `keys` are the wire's values. Its result is read as the model says where the model has the command, and is handed over as the server wrote it otherwise. One that leaves the mailbox before its outcome was heard here, because another client acknowledged it, leaves the list and ends `Unknown`.

The commands acknowledge each outcome they surfaced by themselves, which is what stops the server telling it again. `createCommands(scry, { acknowledgeOutcomes: false })` leaves that to the application, which calls `commands.acknowledge(ids)` once a person has seen the outcome. A command whose connection ended before the server's first answer is asked for once by its id where the server is known to keep a mailbox, and otherwise throws as before.

A transport of the application's own adds `mailbox(signal)` and `acknowledge(json, signal)` to carry these. `httpTransport` has both.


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
<sup><a href='/samples/Sample.TypeScriptClient/src/main.ts#L264-L285' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptAttachment' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each row comes back with a handle built from its key. `open()` fetches the content from the attachment endpoint in a request of its own, which the server authorizes again. It returns `null` when the stored value is null, and throws `ScryRequestError` with status 404 when the server will not return the content: a missing row, a row hidden by a policy, and a row the check refuses all get the same answer. The opened content has the content type the member declares, an advisory `length`, the `body` as a stream, and `bytes()` and `blob()`. The content can be read only once, through any one of these. In a browser, `URL.createObjectURL(await content.blob())` gives an image element something to show, as the browser sample's queries page does.

A projection can return an attachment alongside its row's key, as in the example above, or one navigation away, as in `{ id: _.department.id, handbook: _.department.handbook }`. The handle uses the key to find its row, so leaving the key out throws when the query is written. So does filtering, ordering or grouping by an attachment, or passing one through `distinct()`, a join, a set operation or `selectMany()`. A handle holds only the source, the member and the key, so it stays usable after the response it came from is gone.


## With TanStack Query

[TanStack Query](https://tanstack.com/query) keeps the answers an app has fetched, for React, Vue, Solid, Svelte and Angular. Components that ask for the same thing share one request and one answer, and it decides when to ask again. `scry-client/tanstack` has one function, `scryQuery`, which turns a query into the options TanStack's own hooks take. It needs TanStack Query 5.66 or later, and works with whichever framework's package the app already has, since it imports nothing from TanStack itself.

<!-- snippet: typescriptReactQueries -->
<a id='snippet-typescriptReactQueries'></a>
```tsx
const regions = () => scryQuery(scry, _ => _.order
  .groupBy(order => order.region)
  .select(group => ({ name: group.key, orders: group.count() }))
  .toList());

const ordersIn = (region: string) => scryQuery(scry, _ => _.order
  .where(order => eq(order.region, region))
  .orderBy(order => order.id)
  .select(order => ({ id: order.id, amount: order.amount, repriceable: order.canRepriceOrder }))
  .live());
```
<sup><a href='/samples/Sample.TypeScriptWeb/src/react.tsx#L14-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptReactQueries' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The callback ends one query with its terminal, as a batch entry does. Every terminal works except `stream()`. One that returns a promise, such as `toList()`, `first()` or `count()`, is asked once and kept. A live one is held open, and each answer replaces the one before it. `useQuery` takes either, and the type of `data` is what the query returns:

<!-- snippet: typescriptReactUse -->
<a id='snippet-typescriptReactUse'></a>
```tsx
function Orders({ region }: { region: string }) {
  const { data, error, isPending } = useQuery(ordersIn(region));
  if (isPending) {
    return <p>Loading…</p>;
  }

  if (error !== null) {
    return <p role="alert">The live query ended: {error.message}</p>;
  }

  return (
    <table id="orders">
      <thead><tr><th>Id</th><th>Amount</th><th></th></tr></thead>
      <tbody>
        {data.map(order => (
          <tr key={order.id} data-id={order.id}>
            <td>{order.id}</td>
            <td>{order.amount}</td>
            <td><Reprice id={order.id} disabled={!order.repriceable} /></td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

// The same query, so the same connection and the same answer, of which this component takes a part.
function Largest({ region }: { region: string }) {
  const { data } = useQuery({
    ...ordersIn(region),
    select: orders => Math.max(...orders.map(order => Number(order.amount)))
  });
  return <p>Largest order: <span id="largest">{data?.toFixed(2)}</span></p>;
}
```
<sup><a href='/samples/Sample.TypeScriptWeb/src/react.tsx#L27-L62' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptReactUse' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The two components above ask the same question, so they share one connection. To add any other TanStack option, spread the result and write it after, as `Largest` does with `select`.

| | Asked once | Held live |
| --- | --- | --- |
| Asked for | When a component needs it, and again when TanStack decides to: after an invalidation, or when the window regains focus, for example. | When the first component needs it. It then stays open for as long as an enabled component uses it. |
| When the last component goes | A request still under way is aborted. | The connection closes. The last answer stays in the cache, so a component that comes back shows it at once while the query is opened again. |
| When it fails | It is asked up to three more times, but only where that could help: a server that is busy or restarting, or a connection that failed. A refusal is reported at once. | The client reconnects by itself, as the `retry` option of `createScry` says ([Live queries](#live-queries)). `error` is set only once the live query has ended for good, and `data` still holds the last answer. |
| `isFetching` | While a request is under way. | Until the first answer, and while an invalidated query is asked again. It is `false` while the query is held. |

Leave `staleTime` and `refetchOnMount` as `scryQuery` sets them on a live query, since they are what opens it again for a component that comes back.

Suspense and prefetching work with both. Prefetching a live query asks for its first answer and closes the connection, and the component that then uses it opens its own.

### Keys

The key is `["scry", source, "once" or "live", request]`, where the request is the exact text that is sent. So two queries share an answer only if they are the same request, and a value the query is given is part of its key without being listed anywhere. `invalidateQueries({ queryKey: ["scry", "Order"] })` asks again for every query that starts from orders, and `["scry"]` for all of them. The source is the one the query starts from, by the server's name for it: a query of customers that reads their orders is not matched by `"Order"`.

Some things follow from that:

- **A moment that is different on every render is a different query on every render.** A condition on `new Date()` is asked again without end. Keep the moment in the component's state, or cut it to the minute.
- **What is not in the request is not in the key.** That is any header added with `withHeader`, and who is signed in. Call `queryClient.clear()` when someone signs in or out, or the next person is shown the last one's answers.
- **Two servers need two prefixes.** Where one `QueryClient` holds the answers of both, give one a key of its own: `{ ...options, queryKey: ["europe", ...options.queryKey] }`.
- **A key holds the values of the query's conditions.** So does anything that stores the cache, such as a persister writing it to local storage.

### Commands as mutations

A command's send function is what `useMutation` needs. `resultOf` turns a command that failed into an error, which is how a mutation reports one:

<!-- snippet: typescriptReactCommand -->
<a id='snippet-typescriptReactCommand'></a>
```tsx
function Reprice({ id, disabled }: { id: number; disabled: boolean }) {
  const reprice = useMutation({
    mutationFn: async () => {
      const sent = await commands.send.repriceOrder({ id });
      return resultOf(await sent.completion);
    }
  });
  return (
    <>
      <button disabled={disabled || reprice.isPending} onClick={() => reprice.mutate()}>Reprice</button>
      {reprice.isSuccess && " Repriced."}
      {reprice.error !== null && ` ${messageOf(reprice.error)}`}
    </>
  );
}
```
<sup><a href='/samples/Sample.TypeScriptWeb/src/react.tsx#L64-L80' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptReactCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A live query shows what the command wrote without being told of it. Queries asked once are invalidated in the mutation's `onSuccess`, as with any other.

### Other frameworks

The options are the same for each. In Vue, pass `useQuery` a `computed` that calls `scryQuery`, so that the key follows the refs the query reads. Solid, Svelte and Angular take a function: `() => scryQuery(...)`.

`useInfiniteQuery` makes a request of its own for each page, so it takes a query function rather than `scryQuery`. End the query with `page(size, pageParam, { signal })`, and return the page's `cursor` from `getNextPageParam`.


## The samples

There are two TypeScript samples, both clients of `Sample.WebServer`. One runs on Node, and the other runs in a browser and is built with Vite. Both reference the client by path (`file:../../clients/typescript`) instead of installing the published package, so they always run against the source next to them. Building the server writes its description into both sample folders, from the model DLL, so both clients can be generated before the server has ever started. The server only has to be running for the queries themselves. Every TypeScript example on this page comes from one of the samples or from the client's own tests, so CI compiles each of them.

### On Node

`samples/Sample.TypeScriptClient` is a console app that runs the same queries as `Sample.ConsoleClient` does in C#. From the repository root, build the server and generate the client:

```bash
dotnet build samples/Sample.WebServer
cd samples/Sample.TypeScriptClient
npm install
npm run generate
```

Start the server in a second terminal, also from the repository root:

```bash
dotnet run --project samples/Sample.WebServer
```

Then, back in `samples/Sample.TypeScriptClient`, run the client:

```bash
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
| `npm start -- --server <url>` | Uses a server other than `Sample.WebServer` at `http://localhost:5000`. |

`npm run generate` writes `src/scry.generated.ts` from the description, the way an app's build would. Neither file is committed.

### In a browser

`samples/Sample.TypeScriptWeb` has the Blazor sample's pages written in TypeScript, one HTML page each, and one written in React:

| Page | Shows |
| --- | --- |
| Queries | The active employees, a filter on values held by the page, a nested projection, the order totals per region, and each employee's photo, loaded through the attachment handle that came back with its row. |
| Paging | `page()` after `skip()`, with Previous and Next buttons. |
| Keyset | `page(size, cursor)`, resuming after the last row, going back with `previous`, and starting over. |
| Cached policy | A row policy whose decisions the server caches per row. The count of decisions stays the same when a query is repeated, rises by one when an order is revised, and rises by one per row when a grant changes. The orders query sends `Cache-Control: no-cache` with `withHeader`, so the server runs it again rather than answering 304. |
| Live | A live query of the orders, read either with `subscribe` or with `for await`. Each row has a Reprice command, and a bulk reprice updates every order through an ordinary endpoint rather than a command. |
| Commands | Hire, rename, deactivate and delete, against a live table of employees. Each button is enabled only if the server says the caller may send that command, and a slow rename stays in the pending-work panel until it completes. |
| React | The orders of a region in React, through [TanStack Query](#with-tanstack-query): two components over one live query, and the Reprice command as a mutation. |

With the server running, from the repository root:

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
      input: ["index.html", "paging.html", "keyset.html", "permissions.html", "live.html", "commands.html", "react.html"],
      // TanStack Query marks its modules for React's server components, which a browser bundle has none of.
      checks: { moduleLevelDirective: false }
    }
  }
});
```
<sup><a href='/samples/Sample.TypeScriptWeb/vite.config.ts#L12-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-typescriptWebViteConfig' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`SCRY_SERVER` points the forward at a different server from the one `Sample.WebServer`'s launch profile starts. A deployed build has no forward: [Hosting a browser app](#hosting-a-browser-app) covers what takes its place. All the pages share one client, created with a path rather than a full URL:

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

`offerReload`, in the same file, puts a banner with a Reload button at the top of the page, so a page built against an older model offers a reload rather than forcing one.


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

**On another origin.** When the page and the API are on different origins, the endpoint is an absolute URL, and the server needs a CORS policy on the Scry endpoints. Besides the page's origin, the policy has to allow `GET` and `POST`, the `Content-Type` header (requests are `application/json`), `Last-Event-ID` (sent when a live query reconnects), and any header the app adds, such as an `Authorization` or one from `withHeader`. It also has to expose the three response headers the client reads:

```cs
builder.Services.AddCors(_ => _.AddPolicy("client", policy => policy
    .WithOrigins("https://app.example.test")
    .WithMethods("GET", "POST")
    .WithHeaders("Content-Type", "Authorization", "Last-Event-ID")
    .WithExposedHeaders("Scry-Url-Limit", "Scry-Schema-Stamp", "Scry-Wire-Version")));

app.UseCors();
app.MapScry("/api/query").RequireCors("client");
```

A browser hides every response header a policy does not expose. Without `Scry-Url-Limit` the client cannot learn the URL budget, and it takes every `400` a URL query gets for a refusal by something in front of the server: it sends the query again as a body, and never sends one that long as a URL again. Without `Scry-Schema-Stamp` it cannot tell from a refusal which model the server is on, because an error response carries the stamp in that header alone. Without `Scry-Wire-Version` it learns that the server has moved to a newer wire format only from an answer it has to refuse. `onResponseHeaders` sees only the exposed headers too.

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

Wherever the page is hosted, its model is generated when it is built, from the description the build reads. A page built against one model keeps working after the server moves to another, and is told so through `onSchemaStale`. If the app is served from a path below the site's root, set Vite's `base` to that path, so the built pages find their scripts.


## Developing the client

The client's tests, the fixtures the .NET side keeps for them, the end-to-end run against a real server, and how the npm package is built, verified and published are described in [`clients/typescript/readme.md`](../clients/typescript/readme.md).
