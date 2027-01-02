# Introspection

The introspection document describes a server's allow-listed surface as JSON: its sources, the members of each query model with the exact C# type the source generator would emit, the enums those members use, the commands and capabilities a client can name, and a few settings a client needs before it sends anything. It carries no policies, resolvers, connection details or CLR internals. Anything the model hides with `[QueryIgnore]`, or does not opt in, is absent. It carries the model's documentation comments only from a server that is [told to send them](server.md#describing-the-models-comments).


## What reads it

- **The [query explorer](explorer.md)** fetches it when the page loads. It rebuilds the generated query models from it, compiles them with Roslyn in the browser, and offers completion and diagnostics against the real allow-listed surface.
- **The [TypeScript generator](typescript.md#generating-the-model)** (`scry-codegen`, and the Vite plugin) writes a TypeScript model from it, the way the C# generator writes one from the model DLL.
- **The [MCP server](mcp.md)**'s `describe_schema` tool returns it to an agent, always without comments.

`Scry.Describe` (the `scry-describe` .NET tool) writes the same document from the model DLL at build time, without starting a server. `ModelDescriptionTests` compares what it writes with what the server describes, byte for byte.


## Getting it

| Source | When | What differs |
| --- | --- | --- |
| `GET {Route}/introspect`, mapped by [`MapScryExplorer`](explorer.md#setting-it-up) | On every request, behind the explorer's `EnableGuard` (a 404 when the guard refuses) | `queryEndpoint` is the explorer's `QueryEndpoint`, and `sqlPreview` is `EnableSqlPreview`'s answer for this caller |
| `app.WriteScryDescription(path)` | Once, when the host starts, in Development unless `always: true` is passed | `queryEndpoint` is `/api/query` and `sqlPreview` is `false` |
| `scry-describe --model … --output …` | At build time, from the model DLL | As `WriteScryDescription`, with the two limits taken from `--max-page-size` and `--query-url-limit`, and comments only with `--comments` |
| `processor.Describe()` | In code, on any host with a `ScryProcessor` | As `WriteScryDescription` |

With the explorer at its default route, the URL is `/scry/introspect`. The page, the TypeScript generator and anything else that asks there is held to the same guard as the explorer itself, which is Development-only by default ([Setting it up](explorer.md#setting-it-up)).

Where the [disclosure audit](disclosure-audit.md) is on, the endpoint, MCP's `describe_schema` and `processor.Describe(services, caller)` record that the caller was sent the schema. `processor.Describe()` with no arguments records nothing: it is for a host reading its own surface.


## An excerpt

The sample's endpoint returns this, trimmed to one of each and indented. The full response is one line, and is kept as a test baseline in `samples/Sample.Tests/UiSnapshotTests.ExplorerIntrospectionEndpoint.verified.txt`. The stamp is left out here.

```json
{
  "version": 2,
  "maxPageSize": 200,
  "sources": [
    { "name": "Employee", "kind": "Entity", "model": "EmployeeQueryModel" }
  ],
  "types": [
    {
      "model": "EmployeeQueryModel",
      "members": [
        { "name": "CanDeleteEmployee", "typeDisplay": "bool", "needsNullDefault": false, "isNavigation": false,
          "isCollection": false, "isCapability": true, "command": "DeleteEmployee" },
        { "name": "Department", "typeDisplay": "DepartmentQueryModel?", "needsNullDefault": false, "isNavigation": true,
          "isCollection": false },
        { "name": "Created", "typeDisplay": "global::System.DateOnly", "needsNullDefault": false, "isNavigation": false,
          "isCollection": false, "summary": "The day they started." },
        { "name": "Id", "typeDisplay": "int", "needsNullDefault": false, "isNavigation": false, "isCollection": false },
        { "name": "Name", "typeDisplay": "string", "needsNullDefault": true, "isNavigation": false, "isCollection": false },
        { "name": "Password", "typeDisplay": "string", "needsNullDefault": true, "isNavigation": false,
          "isCollection": false, "isSensitive": true },
        { "name": "Photo", "typeDisplay": "global::Scry.ScryAttachment", "needsNullDefault": true, "isNavigation": false,
          "isCollection": false, "isAttachment": true, "contentType": "image/svg\u002Bxml" },
        { "name": "Status", "typeDisplay": "Status", "needsNullDefault": false, "isNavigation": false, "isCollection": false }
      ],
      "keys": ["Id"],
      "declared": ["Id", "Name", "Status", "Created", "Department", "Photo", "Password", "CanDeleteEmployee"],
      "summary": "Someone who works here, or did."
    }
  ],
  "enums": [
    { "name": "Status", "values": ["FullTime", "PartTime", "Contractor"], "constants": ["0", "1", "2"], "underlying": "int",
      "summary": "How someone is employed.", "summaries": ["", "", "Paid by invoice, and not on the payroll."] }
  ],
  "commands": [
    {
      "name": "DeleteEmployee",
      "properties": [
        { "name": "Id", "typeDisplay": "int", "needsNullDefault": false, "isNavigation": false, "isCollection": false }
      ],
      "target": "Employee",
      "keys": ["Id"]
    }
  ],
  "queryEndpoint": "/api/query",
  "queryUrlLimit": 4096,
  "sqlPreview": true,
  "schemaStamp": "..."
}
```

The document is written with the wire's serializer settings (`ScryJson.Options`), so:

- Names are camelCase.
- A field that is null is left out, and so are the flags marked *written only when true* in the tables below. A server that sends no comments therefore has no `summary` anywhere in its document. The three flags every member carries (`needsNullDefault`, `isNavigation`, `isCollection`) are always written.
- Every list is ordered by name with ordinal comparison, with three exceptions. Types are ordered by the name of the class they describe, which is `model` without its `QueryModel` suffix, so `OrderQueryModel` comes before `OrderLineQueryModel`. An enum's `values` and `constants` are ordered by value. A type's `declared` list keeps the model's declaration order.
- The encoder escapes characters such as `+` and `<`, so `image/svg+xml` arrives as `image/svg\u002Bxml`. Any JSON reader decodes them.


## Comments

`summary` and `summaries` are the `<summary>` of the model's own documentation comments, as plain text with a line break between paragraphs ([What is carried](source-generator.md#what-is-carried)). They are written only where the server sets [`DescribeComments`](server.md#describing-the-models-comments), or `scry-describe` is given `--comments`, and only on what has one.

A comment changes nothing else. It is not in the schema stamp, so two servers of one model, one sending comments and one not, describe it under the same stamp. A `Can{Name}` or `WhyNot{Name}` member has none of its own: what there is to say is on the command or capability it names.


## Fields

### Document

| Field | Type | Meaning |
| --- | --- | --- |
| `version` | number | The version of this document's format. `2` since commands were added. The TypeScript generator refuses any other. |
| `maxPageSize` | number | `ScryOptions.MaxPageSize`: the largest `Take` or page size the server accepts. A larger one is refused. |
| `sources` | array | The sources a query can start from. |
| `types` | array | Every query model a source yields or a member reaches. |
| `enums` | array | The enums the model declares that a member, a command or a result uses. A BCL enum such as `DayOfWeek` is not listed. |
| `commands` | array | The commands a client may send. Empty for a model that declares none. |
| `capabilities` | array | The [capabilities](capabilities.md) a client reads but never sends. Left out for a model that declares none. |
| `queryEndpoint` | string | Where the explorer sends queries. Set by the explorer endpoint, `/api/query` everywhere else. |
| `queryUrlLimit` | number | `ScryOptions.QueryUrlLimit`: the longest encoded query the server wants sent as a URL, or `0` where it maps no GET route. Advertised, not enforced ([Caching](caching.md)). |
| `sqlPreview` | boolean | Whether the explorer offers this caller the [SQL preview](explorer.md#sql-preview). `false` from every source but the explorer endpoint. |
| `schemaStamp` | string | The [schema stamp](schema-versioning.md#the-two-version-axes): a 16-character hash of the surface. It equals a generated client's `ScryQuery.SchemaStamp` exactly when both were built from the same surface. |

### Source

| Field | Meaning |
| --- | --- |
| `name` | The name a query starts from: `Query.Employee` in C#, `scry.employee` in TypeScript, and the request's root source on the wire. |
| `kind` | `Entity` (a table-backed entity), `View` (a keyless entity mapped to a view) or `Poco` (rows supplied by `AddPocoSource`). |
| `model` | The query model the source yields, named in `types`. |
| `obsolete` | Present where the source's type carries `[Obsolete]`: its message, or an empty string where it has none. |

### Type

| Field | Meaning |
| --- | --- |
| `model` | The generated query model's name, `{Type}QueryModel`. |
| `members` | The members the type declares itself. A type with a `base` inherits the base's members as well. |
| `base` | The query model this one derives from, where its CLR type derives from another opted-in type ([Inheritance](annotations.md#inheritance)). |
| `obsolete` | As on a source. |
| `keys` | The members that make up the row's primary key. Set only on a type with an [attachment](attachments.md), since an attachment is the only thing fetched by key. |
| `declared` | The member names in declaration order: the order a generated client lists them in, and so projects them in, when a query has no `Select`. |
| `isSensitive` | `true` where the type itself carries `[Sensitive]`, which makes every member read off it sensitive. Written only when true. |
| `summary` | The type's [comment](#comments). A source has none of its own, since it is this type's. |

### Member

| Field | Meaning |
| --- | --- |
| `name` | The member's name. |
| `typeDisplay` | The exact C# type the source generator declares the property with: `int`, `string`, `global::System.DateOnly`, `Status?`, `EmployeeQueryModel?`, `global::System.Collections.Generic.IReadOnlyList<T>` or `global::Scry.ScryAttachment`. A `string` or `byte[]` the generator declares with a `?` is displayed without it: a masked one (see `isMasked`), and a command's or a result's property the model declares nullable. The explorer and the TypeScript generator both parse it, and a display the TypeScript generator does not know fails generation. |
| `needsNullDefault` | `true` for a `string`, a `byte[]`, a collection or an attachment: the generated property is initialized with `= null!`, unless it is declared with a `?`. |
| `isNavigation` | `true` for a reference to another query model. A query can read through it, and can project into it, but cannot return it as a value. |
| `isCollection` | `true` for a [`[QueryableCollection]`](annotations.md#collections): asked about through a subquery (`Any`, `Count`, `Sum`, …), never read as a path. |
| `obsolete` | As on a source. Not part of the schema stamp: an obsolete member is still allowed. |
| `summary` | The member's [comment](#comments). Not part of the schema stamp, here or on anything below. |
| `isAttachment` | `true` for an [`[Attachment]`](attachments.md), which no query reads and which is fetched by its row's key. Written only when true. |
| `contentType` | The media type an attachment declares. Left out where it declares none, and such an attachment is served as `application/octet-stream`. Not part of the schema stamp. |
| `isSensitive` | `true` for a [`[Sensitive]`](annotations.md#sensitive) member. A query comparing it against a constant is sent as a body, and a response projecting it is not stored. Written only when true. |
| `isMasked` | `true` for a [`[Masked]`](masking.md) member, which reads as null, or for a collection as empty, on each row its mask policy hides it on. The TypeScript generator and the explorer declare a masked `string` or `byte[]` nullable from it, as the source generator does from the model. It says that there is a policy, and nothing about what the policy decides. Written only when true. Not part of the schema stamp, although marking a value type changes its `typeDisplay`, which is. |
| `isCapability` | `true` for a `Can{Name}` or `WhyNot{Name}` member, which a targeted command or capability adds to its target, and which the server computes from the policy for each row. Written only when true. |
| `command` | The command or capability a capability member answers for. |
| `file` | On a command's property that is a [file](commands.md#files), what it takes: `maxBytes`, `contentTypes` where any are named, and `isOptional` where the command may be sent without it. Its `typeDisplay` is `global::Scry.ScryUpload`. Not part of the schema stamp. |

### Enum

| Field | Meaning |
| --- | --- |
| `name` | The enum's name, as the generator re-emits it. |
| `values` | The member names, ordered by value as .NET's `Enum.GetNames` orders them, not by declaration: each value is read as unsigned, so a negative one comes last, and members sharing a value are ordered by name. |
| `constants` | Each member's value as invariant decimal text, matching `values` by position. |
| `isFlags` | `true` for a `[Flags]` enum. Written only when true. |
| `underlying` | The C# keyword of the underlying integral type, `int` unless the enum declares another. |
| `summary` | The enum's [comment](#comments). |
| `summaries` | Each member's comment, matching `values` by position, and an empty string for one without. Left out where no member has one. |

### Command

| Field | Meaning |
| --- | --- |
| `name` | The command's name, which is also the generated command class's name. |
| `properties` | The payload's properties, each written as a member, with `typeDisplay` the type on the generated command class. |
| `target` | The source a targeted command acts on. Left out for an untargeted command. |
| `keys` | The payload properties that carry the target's key, in the target's key order. Left out for an untargeted command. |
| `result` | What the handler answers with, as `{ "name": …, "properties": [ … ] }`, with a `summary` where its class has one. Left out where the command declares no result. |
| `obsolete` | As on a source. |
| `summary` | The command's [comment](#comments). |

Policies and handlers are not described. Whether a caller may send a command is decided on the server each time, and published per caller by the capabilities endpoint ([Commands](commands.md)).

### Capability

| Field | Meaning |
| --- | --- |
| `name` | The capability's name. |
| `target` | The source whose rows carry its `Can{Name}` and `WhyNot{Name}` members. Left out for an untargeted capability. |
| `obsolete` | As on a source. |
| `summary` | The capability's [comment](#comments). |
