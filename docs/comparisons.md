# Comparisons

Scry is built for a narrow case: a **single first-party client**, written in **C#** (or in [TypeScript](typescript.md)), that needs to shape its own **read** queries against a **server-owned EF Core model**, without the server having to hand-write an endpoint per screen.

Most alternatives are broader than that, because they solve a harder problem: many consumers, many languages, writes, and a contract that has to outlive the team that ships it. The price of that breadth is a second query language, a second type system, or a resolver layer. Where the breadth is needed, they are the right answer and Scry is not. This page helps tell the two situations apart.

Read [Intended use](../readme.md#intended-use) first. If those assumptions do not hold, most of what follows comes down to "use something else".

A UI that renders on the server, such as Blazor Server, MVC or Razor Pages, is outside those assumptions. Its code can query the `DbContext` with LINQ directly, because no query crosses a boundary, but the server then does all the rendering. See [No boundary at all](#no-boundary-at-all-blazor-server-mvc-razor-pages).


## By type

Ways for a client to query a server differ on two axes.

**Where the query is shaped:**

- **On the server.** Each use case is an endpoint or a method. The server decides the filter, the ordering and the shape of the data. The client names the use case and passes parameters. A new screen that needs a new shape needs a new endpoint, and changing a screen means changing its endpoint or adding optional parameters to it. Over time those parameters grow into an ad hoc query language.
- **On the client.** The client sends a description of the data it wants. The server checks that description against what it is willing to expose, then runs it. A new screen, or a change to one, needs no server change as long as it stays within the exposed surface.

**How many type systems describe the data:**

- **Two.** A contract or schema sits between the sides: a proto file, a schema definition language, published metadata, or a pair of DTOs. The server's types are mapped onto it and the client's types are generated from it. A change has to be carried through both mappings, and a mismatch shows up at run time.
- **One.** The client's types are derived from the server's, with nothing in between. A renamed member on the server is a compile error in the client. Scry's C# client works this way. Its TypeScript client is generated from a description of the model instead, but that description is produced from the model itself, so nothing between the two sides is written or mapped by hand.

| | Query shaped on the server | Query shaped on the client |
| --- | --- | --- |
| **Two type systems** — a contract or schema between the sides | An endpoint or method per use case, with DTOs written twice or generated from the contract | A query language of its own against a schema in its own definition language, or query options in a URL parsed onto the model |
| **One type system** — client types derived from the server's | A procedure per use case, with the client's types inferred from or shared with the server's code (tRPC) | **Scry** — and, for peers that trust each other, a serialized expression tree over a shared model assembly |

Scry is in the cell where the query is written on the client and checked by the compiler the UI already uses, while the client is still not trusted. This is how that compares with each type of approach:

| Approach | Examples | Query written in | Client types come from | A wrong query fails |
| --- | --- | --- | --- | --- |
| **Scry** | | the host language, in the UI's own files | the server model dll, read by path at build time (C#), or a description produced from it (TypeScript) | at compile time, in the UI |
| An endpoint per use case | Web API, minimal APIs, gRPC | nothing — the endpoint *is* the query | hand-written DTOs, or codegen from a contract | on the server; the client only names the endpoint |
| A query language of its own | GraphQL | a second language, sent as a document | codegen from the schema | at run time, unless tooling is taught the language |
| Query options in the URL | OData | URL text | codegen from published metadata, or untyped | at run time |
| Serialized expression trees | Serialize.Linq, Remote.Linq, Dynamic LINQ | the host language, against the server's own types, or a string (Dynamic LINQ) | referencing the server's assembly from the client | at compile time, or at run time for a string, and the wire carries type and method names that the server trusts |
| An API generated from the database | Hasura, PostgREST, Supabase | the tool's language, derived from the tables | codegen from the database schema | at run time |

Most of the Scry row follows from one fact: there is one type system, and it is the one the UI is written in. The remaining traits (exposure defaults, cost control, reads versus writes, and reach) are compared in [the at-a-glance table](#at-a-glance).

Two more approaches are not in the table:

- **A hand-rolled criteria object** (property names as strings, an operator enum, a value, a sort column) is the client-shaped cell built by hand. Structurally, it is a small serialized query AST. Its vocabulary ends where the reflection code that rebuilds expressions ends, its names are strings the compiler cannot check, and its allow-list has to be added afterwards. Scry is that design carried to completion.
- **No boundary at all**: Blazor Server, MVC, Razor Pages, and any other UI that renders on the server. Inject the context and write LINQ against it directly. Scry exists because an attacker controls any client that runs outside the server's process: a browser tab, a desktop app, a service.


## At a glance

| | Scry | GraphQL | OData | Hand-written endpoints | gRPC |
| --- | --- | --- | --- | --- | --- |
| Query language | C# LINQ, or the same operators in TypeScript | GraphQL documents against an SDL schema | `$filter`/`$select`/`$expand` in a URL | none — the endpoint *is* the query | none — the method *is* the query |
| Client types come from | the server model dll, read by path at build time (C#), or a description produced from it (TypeScript) | schema introspection + codegen (StrawberryShake, ZeroQL, GraphQL Code Generator) | `$metadata` + connected-service codegen, or untyped | hand-written DTOs, or OpenAPI codegen | `.proto` codegen |
| Type systems to keep in sync | one (C#), or two for a TypeScript client (C# ↔ TypeScript), with the TypeScript side generated | two (C# ↔ SDL) | two (C# ↔ EDM) | two (server DTO ↔ client DTO) | two (C# ↔ proto) |
| New query shape for a new screen | client-only | free if the fields exist, else a new field + resolver | free if the option is enabled | new endpoint + DTO + test + deploy | new method + messages |
| Exposure default | deny — opt in per type and member | the schema is the allow-list, by construction | the convention model builder exposes every property of a registered entity set | whatever the DTO carries | whatever the message carries |
| Reads / writes | queries, once or [live](live-queries.md); writes as [commands](commands.md) | queries, mutations, subscriptions | full CRUD | anything | anything |
| Non-.NET clients | TypeScript only ([TypeScript](typescript.md)) | yes | yes | yes | yes |
| Suits a public, multi-consumer contract | no | yes | yes | yes | yes |
| Per-field resolution | none — one translated EF query | resolver per field; needs DataLoader to avoid N+1 | none — one translated query | none | none |
| Cost control | fixed shape limits (page size, depth, pipeline length, `IN` values) | depth + complexity analysis, persisted queries | `[EnableQuery]` / `ODataQuerySettings` limits | inherent — the shape is fixed | inherent |

The most important row is **type systems to keep in sync**. Everything else on this page follows from Scry having only one, and from that one being the language the UI is already written in. A TypeScript client has a second one, but it is generated from the model, so nobody keeps the two in sync by hand.


## The same query, five ways

Active employees, ordered by name, with their status and the names of their manager and department.

Scry in C#, from the Blazor client in the [sample](sample.md). `Query` is the entry point the source generator writes for the model, and `EmployeeRow` is a record the page declares:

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

Scry in TypeScript, from the [TypeScript client](typescript.md). `scry` is the client that `createScry` makes from the generated model, and each row's type is inferred from the projection:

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

GraphQL, with Hot Chocolate's filtering and sorting conventions:

```graphql
query {
  employees(where: { active: { eq: true } }, order: [{ name: ASC }]) {
    name
    status
    manager { name }
    department { name }
  }
}
```

OData v4:

```
GET /odata/Employees
    ?$filter=Active eq true
    &$orderby=Name
    &$select=Name,Status
    &$expand=Manager($select=Name),Department($select=Name)
```

A hand-written endpoint. The query lives on the server, so the client only names it:

```
GET /api/employees/active?sort=name
```

gRPC works the same way, with a generated request message as well:

```protobuf
rpc ListActiveEmployees (ListActiveEmployeesRequest) returns (EmployeeList);
```

Scry, GraphQL and OData shape the query on the client. Only Scry's query is checked by the UI's own compiler, C# or TypeScript, before it can be sent, and only Scry's uses member names *generated* from the server rather than names the client typed out.


## GraphQL

GraphQL overlaps the most with Scry, and is the most common alternative. Both let a client request a shape instead of calling a fixed endpoint, and both re-check the request against a surface the server declares. Hot Chocolate's `[UseFiltering]`/`[UseSorting]`/`[UseProjection]` translate onto the same `IQueryable` that Scry does.

Where they differ:

- **One type system, not two.** GraphQL's SDL is a second type system that has to be mapped to and from C#, with a second codegen step on the client. Scry's client types are generated from the model dll itself, so a renamed property is a **compile error** in the UI rather than a "field not found" at runtime. See [Source generator](source-generator.md). A TypeScript client does have a second type system, but it is generated from the model too, so once the client is regenerated the rename is a compile error there as well. The [Vite plugin](typescript.md#with-vite) regenerates it on every build.
- **The query language is the host language.** The UI's queries are LINQ, written in the UI's own files, with IntelliSense and refactoring support at no extra cost. A TypeScript client writes the same operators in TypeScript, with comparisons as functions such as `eq` and `and`, and the TypeScript compiler checks them. GraphQL documents are strings that tooling has to be taught to understand.
- **Nothing to resolve.** Resolvers per field are what let GraphQL federate, and also what make DataLoader necessary. Scry's pipeline is one translated EF query, so there is no resolver layer to cause N+1 queries.
- **Commands, not mutations; one model.** A GraphQL mutation is a field that writes and then returns a selection. A Scry write is a [command](commands.md): a class the model declares, validated and authorized on the server, which returns an outcome and no selection. What it wrote reaches the screen through the queries that read it. GraphQL has federation and stitching across back ends, and Scry does not. A GraphQL subscription is an event stream the server defines, and Scry has no counterpart to it. What Scry has instead is a [live query](live-queries.md): any query the client can write, answered again when its answer changes.
- **Evolution.** GraphQL is built to be a long-lived contract for consumers that the publishing team does not deploy: deprecate, never break. Scry assumes client and server ship together. Instead, it sends a [schema stamp](schema-versioning.md) so that a *stale* client is detected rather than tolerated.

**Choose GraphQL when** there is more than one consumer, any consumer is neither .NET nor TypeScript, the same graph also needs writes, or services need to federate.


## OData

OData is the closest in mechanism: it is the other "LINQ over the wire" answer. The server parses `$filter`, `$orderby`, `$select`, `$top` and `$skip` into an expression tree over `IQueryable`, which is structurally what Scry does with its AST. Scry's [paging design](paging.md) borrows from it directly.

Where they differ:

- **A URL string versus a captured expression tree.** OData queries are written as text, by hand or by a query builder, and fail at runtime when they are wrong. A Scry query is compiled first, as C# or as TypeScript. OData's connected-service codegen does generate typed entities from `$metadata`, but the client library still assembles and translates the filter at run time.
- **Exposure runs the other way.** `ODataConventionModelBuilder.EntitySet<T>()` exposes every property of the registered type, and narrowing starts from there. Scry's model is default-deny: a type is invisible without `[Queryable]`, and a member is invisible with `[QueryIgnore]`. See [Annotations](annotations.md) and [Security](security.md).
- **Result shape.** `$select`/`$expand` produce dynamic property bags that are awkward to consume in typed C#. Scry projects into the type the client's `Select` named, and a TypeScript client infers the row's type from its projection.
- **Surface size.** OData is a large standard: `$apply`, `$compute`, `$batch`, functions and actions, delta links. Scry's vocabulary is deliberately small and closed, so that every node can be individually validated and rebound. [LINQ coverage](linq-coverage.md) is a short page on purpose.

**Choose OData when** clients are cross-language, the URL contract itself is a deliverable, the ecosystem tooling that consumes OData feeds matters (Power BI, Excel Power Query), or writes are in scope.


## Hand-written endpoints (Web API, minimal APIs, BFF)

Hand-written endpoints are what the ASP.NET Core Web API template creates, and for a public API they are usually the correct choice. The contract is explicit, readable in one file, and trivially auditable.

The cost is one endpoint, one DTO, one test and one deploy per screen, and it lands exactly where a UI changes fastest. The symptoms are familiar: over-fetching because the DTO serves three callers, under-fetching that turns into a second round trip, and a slow build-up of `?includeDepartment=true&sort=name&status=…` until the endpoint has grown a query language nobody designed.

With Scry the number of endpoints stops growing, but in exchange the surface has to be reasoned about as a whole rather than one endpoint at a time. Reviewing the allow-list replaces reading a controller, which is what the [review checklist](security.md#review-checklist) is for.

This comparison is **not** either/or. Scry's queries never write, and its [commands](commands.md) cover writes that are messages: a class with a handler, a policy and an outcome. Anything that does not fit that shape, such as a file upload, a webhook, or a workflow with its own protocol, stays an ordinary endpoint. The realistic end state is Scry for reads and most writes, with hand-written endpoints for the rest.


## gRPC and contract-first RPC

gRPC is not really the same category of tool. It is a transport plus a contract-first RPC model, with excellent codegen, efficient binary framing, streaming, and genuine cross-language support. But it shares the property that matters here with hand-written endpoints, **one method per use case**, so query shaping stays on the server, and so does the churn.

The two are not exclusive, because Scry is not tied to HTTP and JSON. `ScryProcessor.Execute` is the single choke point for validation and execution, so a gRPC or SignalR method can carry a `QueryRequest` as readily as the mapped endpoint does. For SignalR there is a ready-made package rather than an exercise: see [Over SignalR instead of HTTP](live-queries.md#over-signalr-instead-of-http). For anything else, see [Hosting without the HTTP endpoint](server.md#hosting-without-the-http-endpoint).


## Expression-tree serializers and dynamic LINQ

Libraries that serialize `System.Linq.Expressions` trees, or parse a client-supplied string into one, look like the same idea: send LINQ to the server. The difference is in what is actually sent over the wire.

A general expression serializer has to send **type names and method names**, because the receiving side rebuilds real `Type` and `MethodInfo` objects from them. A string-based dynamic LINQ parser ends up with the same property by another route. Scry's wire format deliberately lacks exactly that capability. It has no node for a type name and no node for an arbitrary method call, only a [closed operator set](wire-format.md#operators) and a [closed function enum](security.md#2-a-closed-ast). Unknown discriminators fail deserialization instead of being ignored.

The result is a trust boundary. These libraries are built for expressiveness between peers that trust each other. Where they offer hooks to restrict what is allowed, safety depends on configuring them correctly. Scry starts from the opposite assumption: the client is hostile, and the vocabulary is the control.

**Choose an expression serializer when** both ends are owned and mutually trusted — two services from the same team, an internal tool, a test harness. They are far more expressive and far less work than a closed AST.


## Hand-rolled filter DTOs

This is the other home-grown answer: a serializable criteria object, posted to an endpoint that rebuilds expressions from it by reflection. The object holds property names as strings, an operator enum, a value and a sort column. Structurally, the object *is* a serialized query AST, a very small one, which is why it works at all.

The costs are the vocabulary and the strings. Coverage ends where the hand-written expression builder ends, and each operator, type and nesting level is another case to write. Property names are strings the compiler cannot check, so a rename fails at runtime. And each name that arrives on the wire reaches into the model, with nothing limiting what it can reach until an allow-list is added by hand.

Scry is this design carried to completion. The criteria language is [generated, typed LINQ](querying.md), the vocabulary is closed but broad, and validation is default-deny. The case the DTO exists for, criteria assembled at runtime from a filter UI, needs no DTO at all; see [composing a query at runtime](querying.md#composing-a-query-at-runtime).


## Generated APIs over the database (Hasura, PostgREST, Supabase)

These tools derive an API directly from the database schema and express authorization in the database, through row-level security or the tool's own policy engine. There is nothing to write on the server at all.

The differences are structural. The source of truth is the database rather than the C# model, authorization lives outside the application and is versioned separately from it, and the client sends GraphQL or REST requests rather than C# or TypeScript queries. Scry keeps the allow-list ([annotations](annotations.md)) and the row filters ([`IReturnablePolicy<T>`](policies.md)) in the same codebase and the same commit as the model they protect.

**Choose them when** no back-end code is wanted at all, or authorization is already expressed as row-level security in the database.


## No boundary at all (Blazor Server, MVC, Razor Pages)

If the UI runs on the server, none of this is needed. Inject the `DbContext` and write LINQ directly. There is no capture, no serialization and no validation, because there is no hostile boundary to cross. In exchange, the server renders every page and handles every interaction. Blazor Server also holds a circuit for each open tab, with its memory and a SignalR connection, and every click waits on a round trip to the server.

Scry exists because an attacker controls any client that runs outside the server's process: a browser tab, a desktop app, a service. If Blazor Server is still an option, it is the cheaper answer to the query problem, and the comparison worth making is Blazor Server versus WASM, not Scry versus anything else.


## A note on tRPC

tRPC, from the TypeScript world, is the closest relative. It has one language on both sides, client types **derived** from the server rather than declared twice, and no schema language in between. Scry differs in what the client sends: a *query* that the server validates and translates, rather than a call to a named procedure. But the motivation is the same, and so is the constraint that makes it work: both ends are one team's code, shipped together.

For a TypeScript front end, the two are real alternatives, and the back end decides between them. tRPC needs a server written in TypeScript. Scry needs a .NET server with an EF Core model.


## Using Scry alongside other options

Scry does not have to be a server's only API. `MapScry` maps its routes next to whatever else the host serves, and Scry reads the same `DbContext` as the rest of the server, so these combinations work:

- **Hand-written endpoints** for what Scry does not cover, such as uploads, webhooks and workflows with their own protocol. See [Hand-written endpoints](#hand-written-endpoints-web-api-minimal-apis-bff).
- **GraphQL or OData for other consumers.** A public API for third parties can run beside Scry, which serves the team's own clients. The public API keeps its stable contract, and the team's clients keep compiled queries and the [schema stamp](schema-versioning.md).
- **gRPC or SignalR as the transport.** A gRPC or SignalR method can carry a Scry request in place of the HTTP endpoint. See [gRPC and contract-first RPC](#grpc-and-contract-first-rpc).
- **Pages rendered on the server.** MVC, Razor Pages or Blazor Server pages in the same host can query the `DbContext` directly, while a WebAssembly, desktop or TypeScript client queries through Scry.

Each of these is a separate way into the same data, and each needs its own authorization. Scry's [allow-list](annotations.md), [row policies](policies.md), [masks](masking.md) and [disclosure audit](disclosure-audit.md) apply only to requests that Scry handles. A GraphQL or OData endpoint over the same model has to be secured separately, and what it returns is not in Scry's disclosure record. EF Core's query filters (`HasQueryFilter`) apply to every query against the context, so they are the one guard all of them share, unless a host lets a query [lift them](query-filters.md). Two ways into the data means two surfaces to review instead of one.

Some options do not combine well with Scry. Hasura, PostgREST and Supabase query the database themselves, so authorization would live in two places that know nothing of each other. Expression serializers and hand-rolled filter DTOs are what Scry replaces. tRPC needs a server written in TypeScript.


## When Scry is the wrong choice

- **The API is a public contract**, or serves consumers on a release cycle the team does not control. A generated client is bound to the surface it was generated against. That coupling is deliberate, not an oversight.
- **A client is neither .NET nor TypeScript.** Those are the two generated clients. Writing wire requests by hand in another language does not count as a third.
- **Writes need more than a message.** Scry's writes are [commands](commands.md): a flat payload of scalars, `byte[]` values and lists of them, one handler, an outcome. Writes that need uploads, nested documents, or a transaction across several writes belong in ordinary endpoints. Use those alongside Scry.
- **The read model is not EF Core.** Non-EF data can be exposed as a [`[QueryablePoco]` source](server.md#poco-sources), but the pipeline then runs in memory over the supplied sequence. That is fine for lookup tables, but not for a primary data path.
- **The query shapes are few and stable.** Four endpoints that rarely change are not a problem worth a query engine.
- **The queries need operators Scry does not carry.** The vocabulary is closed. It covers most of what EF Core translates, including joins, set operations, grouping, subqueries and collection aggregates, but it is a fixed set rather than arbitrary LINQ, and it grows one audited addition at a time. Check [LINQ coverage](linq-coverage.md) against real queries before committing.
- **The UI runs on the server.** See above.


## Summary

Scry is not a smaller GraphQL or a typed OData. It is a narrower design and a deliberate trade. It gives up reach beyond .NET and TypeScript, writes other than [commands](commands.md), and public-contract stability. In return, for a C# client the query language, the client types and the server model collapse into a single C# type system, and a TypeScript client gets types generated from the same model. Either way, a default-deny allow-list is enforced at runtime.

The trade pays off for a .NET or TypeScript client talking to its own back end, built by one team and deployed together: a Blazor WASM or TypeScript front end, a WPF or Windows Forms app, a console tool, or another service. Outside that case, one of the alternatives above is the better tool.
