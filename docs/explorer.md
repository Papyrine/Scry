# Query explorer

`Scry.Server.Explorer` is an opt-in, GraphiQL-style query explorer. It serves a self-contained Blazor WebAssembly UI that runs **Roslyn in the browser**. In it, write strongly-typed C# LINQ against the allow-listed sources with real IntelliSense and diagnostics, see the serialized wire request, run it, and inspect the results.

It is off unless mapped, and Development-only by default.

<img src="../samples/Sample.Tests/UiScreenshotTests.ExplorerRun.verified.png" border="1" alt="The explorer after running a query: the schema pane, the LINQ, the wire request it translated to, and the rows the server returned">


One screen shows the whole pipeline: the LINQ as written, the wire request it translated to, and the rows the server returned.


## Layout

The explorer fills the window instead of scrolling as one long page, and each region scrolls on its own.

**The rail** runs down the left edge and opens one pane at a time: the [schema](#schema-pane), the
[history](#working-with-a-query), and the [query builder](#query-builder). Below those buttons are
re-fetch (which reads the schema from the server again), the theme toggle, the shortcut list, and
settings.

Each **tab** holds one query. A tab is named after the source its query reads (`Query.Employee`
becomes *Employee*) until it is renamed by double-clicking it. Tabs, the open pane, the theme and
every pane size survive a reload. A response does not: it describes the data at one moment, and
restoring it later could show something that is no longer true.

**The query** is on the left, with its commands in a strip beside it and the **wire request** in a
strip below it. The wire request is built from the query, not returned by the server, so it sits
with the query rather than with the results.

**The output** has tabs for the rows, the response envelope, and the SQL where the server offers it.
A tab appears only when it has something to show, so a rejected run leaves the column empty instead
of showing three empty panes. Below the output, a status line shows the HTTP status, the method the
request was sent with, how many rows came back, and how long the request took:

```
200 · GET · 3 rows · 34 ms
```

The method shows how the query was sent. A query goes [in the URL](wire-format.md) as a `GET`,
unless it is longer than the limit the server publishes or compares a [sensitive](annotations.md)
member against a constant. Then it goes in a body as a `POST`. Nothing else on screen shows which of
the two a query used.

Every divider between panes can be dragged, and double-clicking a divider restores its default
position. Dragging the side pane (schema, history or builder) or the wire strip almost shut closes it,
instead of leaving a sliver too narrow to read or to grab.


## Schema pane

The schema pane shows the queryable surface as the server publishes it: the sources grouped by kind,
every model they reach, the enums they use, and facts about the contract itself (the page-size
cap, the URL limit, whether SQL preview is available, and the schema stamp).

A model's page lists its members with their declared types. Badges show anything else the
[introspection contract](#introspection) says about a member: that it is a key column, a navigation,
a collection, an [attachment](attachments.md) (with its content type), [sensitive](annotations.md),
or inherited from a base model. Each type is a link, so a projection can be followed from `Employee`
to `Department` and back.

The pane is a schema *browser*, not a documentation explorer, because there is no documentation to
show: the contract carries only a member's name, its type, and those flags. The server sends no
descriptions, and the explorer does not make any up.

Each source has a button that opens a query selecting all of its scalar members. The query opens in
the current tab if that tab is blank, and in a new tab otherwise. Each navigation becomes a nested
object holding that model's scalar members:

```cs
Query.Employee
    .Select(_ =>
        new
        {
            _.Id,
            _.Name,
            _.Status,
            Department =
                new
                {
                    _.Department!.Id,
                    _.Department!.Name
                }
        })
```

A navigation is projected *into* rather than named as a leaf, because that is the only way a query
can return one. The nesting stops after one level, so a self-navigation does not recurse forever.
Scalar members come first: a nested object is several lines tall, and the row's own columns, the
shorter part, would be harder to read if they were buried between two nested objects.

Two kinds of member never appear, because a projection cannot return them. A collection can be
aggregated but neither traversed nor projected, and an [attachment](attachments.md) has no value in a
result at all.

Two more kinds are left out by choice. A [sensitive](annotations.md) member can be projected, and the
response is then marked `no-store`, but a suggested query should not put a password on screen by
default. A `byte[]` is bulk data however it is sent, which makes a poor start for a query. It is
detected by its declared type, because introspection has no flag for
[`[BinaryTransfer]`](wire-format.md#binary-transfer): the attribute changes how a value is sent, not
what a query can read.

A query can still name a collection, a sensitive member or a `byte[]` itself; only the suggested
query leaves them out. An attachment is different: no query reads one, and the server rejects a query
that names it.

A [command](commands.md)'s capability member, such as `CanDeleteEmployee` on `Employee`, is listed with a `command` badge naming its command, and can be projected like any `bool`. A [capability](capabilities.md)'s is listed the same way with a `capability` badge. The suggested query leaves it out too: the server computes it from a policy for every row, and a query should take on that cost only by naming the member.

The root page lists the model's commands under **Commands**, each with its payload's properties, the source it targets (if any) and its result class (if any). A model's page lists the commands that target it. The explorer only runs queries: an application sends a command through `Query.Commands`, so the list is there for reading.


## Query builder

<img src="../samples/Sample.Tests/UiScreenshotTests.ExplorerQueryBuilder.verified.png" border="1" alt="The query builder beside the query it reads: the Employee source, checked columns with Department projected into, a filter on Active and one on the department's name, a sort, and a Take">

The query builder shows the query in the editor as a set of rows: its source, the columns it
projects, its conditions, its sort keys, its paging, and its result. The pane keeps no query of its
own. Every change it makes is an edit to the editor's text, so typing in the editor shows up in the
pane, and each change made in the pane is one step in the editor's undo history.

- **Columns** lists the source's members as check boxes. A navigation is projected *into*: checking
  it adds a nested object holding the scalar members the [schema pane](#schema-pane)'s starter query
  would pick, and checking or unchecking its members then adds them to or removes them from that
  object. Nesting goes one level deep, which is as far as the translator handles a nested
  projection. Collections and attachments are not offered, since a projection can return neither.
  With nothing checked there is no `Select`, and the server returns every scalar member.
- **Filters** each combine a member, a comparison and a value, and are joined with `&&`. The member
  is one of the source's own or one reached through a navigation. The comparisons offered depend on
  the member's type: `contains`, `starts with` and `ends with` for text, `is true` and `is false` for
  a `bool`, and `is null` for anything nullable. The value input suits the type: a list for an enum,
  a picker for a date or a time. A value that is not valid for its type, such as letters in a number
  or the thirty-first of February, is rejected rather than written. A date is written as a
  constructor call, `new DateOnly(2026, 1, 31)`, which the translator folds into a constant.
- **Sort** keys are each a member and a direction. The first becomes an `OrderBy` and the rest
  become `ThenBy`.
- **Paging** sets `Skip` and `Take`, and **Result** picks the terminal: rows, `CountAsync`,
  `AnyAsync`, or `FirstOrDefaultAsync`.

Each change rewrites the whole query, in the layout the [format button](#working-with-a-query) uses,
and leaves the declarations before it as written. Some parts the builder can read but cannot show as
a row: a condition joined with `||`, a column computed from two members, or a comparison against a
variable from the declarations. The builder keeps these as code, shows them as code, and writes them
back unchanged around the parts that are edited. If a rewrite would *lose* something, the builder
does not read the query at all. That happens with a comment inside the query, lambdas that name their
parameter differently, an operator the builder does not write (`GroupBy`, a join), or operators in an
order the builder would not write them in. The pane then says which of these it found, and offers to
start a new query in a tab of its own instead of overwriting that one.

Everything the builder writes compiles in the editor's workspace and translates into a wire request.
A test runs every comparison against a member of every type to keep it that way.


## Mapping it

```cs
app.MapScry("/api/query");
app.MapScryExplorer("/scry");
```

Then browse to `/scry`.

The explorer requires `AddScry`, because it uses the `ScryProcessor` to describe the schema.


## Options

<!-- snippet: explorerOptions -->
<a id='snippet-explorerOptions'></a>
```cs
/// <summary>Sub-path the explorer UI is served under. Default <c>/scry</c>.</summary>
public string Route { get; set; } = "/scry";

/// <summary>The existing <c>MapScry</c> query endpoint the explorer sends validated requests to.
/// Default <c>/api/query</c>.</summary>
public string QueryEndpoint { get; set; } = "/api/query";

/// <summary>
/// Decides, per request, whether the explorer is reachable. Defaults to Development-only:
/// the explorer reveals the full queryable schema, so it stays off in production unless a host
/// opts in explicitly (e.g. behind an admin authorization check).
/// </summary>
public Func<HttpContext, bool> EnableGuard { get; set; } = DevelopmentOnly;

/// <summary>
/// Decides, per request, whether the explorer will show the SQL a query would run. Also
/// Development-only by default, and deliberately separate from <see cref="EnableGuard"/>: SQL
/// reveals more than the schema does — real table and column names, and the shape of any row
/// policy that narrowed the query — so opening the explorer to someone does not open this too.
/// </summary>
public Func<HttpContext, bool> EnableSqlPreview { get; set; } = DevelopmentOnly;
```
<sup><a href='/src/Scry.Server.Explorer/ScryExplorerOptions.cs#L6-L28' title='Snippet source file'>snippet source</a> | <a href='#snippet-explorerOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: mapExplorer -->
<a id='snippet-mapExplorer'></a>
```cs
app.MapScryExplorer(_ =>
{
    _.Route = "/scry";
    // This sample always exposes the explorer. The default guard is Development-only — in a real
    // app, run in Development or set EnableGuard to your own check (e.g. an admin authorization).
    _.EnableGuard = _ => true;
});
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L224-L232' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapExplorer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

| Option | Default | Meaning |
| --- | --- | --- |
| `Route` | `/scry` | Sub-path the UI is served under. |
| `QueryEndpoint` | `/api/query` | The `MapScry` endpoint the explorer sends queries to. Must match the mapped route. |
| `EnableGuard` | `DevelopmentOnly` | Decides, per request, whether the explorer is reachable. |
| `EnableSqlPreview` | `DevelopmentOnly` | Decides, per request, whether the [SQL preview](#sql-preview) is available. Separate from `EnableGuard` on purpose. |

To expose it outside Development, replace the guard with a custom check. The disclosure sample opens the explorer to any signed-in user:

<!-- snippet: mapExplorerGuard -->
<a id='snippet-mapExplorerGuard'></a>
```cs
// Something to ask with. Open to anybody with a name, since what it asks goes through the
// same endpoint, policies and record as any other client's.
app.MapScryExplorer(_ =>
{
    _.Route = "/scry";
    _.EnableGuard = _ => _.User.Identity?.IsAuthenticated == true;
});
```
<sup><a href='/samples/Sample.DisclosureServer/Program.cs#L111-L119' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapExplorerGuard' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

When the guard returns false, every explorer route returns **404**, not 403, so a disabled explorer cannot be told apart from one that was never mapped.


## Variables

The editor takes a query expression, preceded by declarations of the variables the query reads:

```cs
var since = new DateOnly(2026, 1, 1);
var wanted = new[] { "Aaron", "Carol" };

Query.Employee
    .Where(_ => _.Created >= since && wanted.Contains(_.Name))
    .Select(_ => new { _.Name, _.Created })
```

A variable is [captured state](querying.md#constants-and-captured-values), as it is in a compiled client. No variable is sent under its own name: whatever the query reads from a variable is folded into a constant before the request is built. The request for the query above is the same as if both values had been written inline, with `since` as a [dated constant](wire-format.md#temporal-spellings) and `wanted` as the values of a SQL `IN`.

So variables are a convenience for writing the query, not a feature of the wire. A value used in three places can be named once, a long list of ids can have a line of its own, and the expression that produces a value can be written where it is readable instead of in the middle of a predicate.

Only declarations may come before the query. Anything else, such as a loop, a call or an assignment, would run in the browser without changing the request, and the snippet would no longer read as two parts: the values, then the query that reads them. The editor underlines such a statement and *Run* refuses it, the same way both report a query that does not compile.

This rule is about the shape of the snippet, not a limit on what the browser runs. A declaration's initializer is ordinary code, evaluated in the browser as a compiled client would evaluate it. An initializer that never returns hangs the page, as any code does on a single-threaded runtime. Reloading the page stops it.


## Working with a query

Besides running the query in the editor, the explorer can do the following with it.

**Remember it.** Every query that runs is recorded in the history pane, newest first, with repeats of
the same text recorded once. The pane keeps twenty queries, but favorites do not count toward that
limit and are never evicted, so star a query to keep it. An entry can be named, and the search box
matches both the name and the query text. The history belongs to this browser alone and is never sent
to the server. *Clear* removes everything except the favorites, because a lost favorite is the one
thing that cannot be recovered.

**Keep it.** The tabs, the pane sizes, the theme and the history are stored in this browser. They are saved as they change and once more when the page closes, so an edit made a moment before a reload survives it. A result is not kept, as [Layout](#layout) explains. Two explorer windows on the same origin share the storage. Before a window saves, it adds any tabs another window has saved since, so neither window overwrites the other's tabs. *Clear data*, in the settings, deletes all of it and resets the shell to its defaults.

**Share a link.** *Share* puts the query in the URL and copies the link. The query goes in the **fragment** (`/scry/#q=…`), which browsers never send to the server, so a shared query cannot end up in an access log, a proxy trace or a referrer header. Opening the link loads the query into the editor. A fragment that does not decode is ignored, and the explorer opens with its sample query instead of an error.

**Export the results.** The *Export:* line under the result table saves the rows the table is showing, in the same order, as `csv`, `xml` or `json`.

`csv` writes the rows as displayed, with RFC 4180 quoting and a UTF-8 BOM so that Excel reads non-ASCII values correctly. A cell that a spreadsheet would read as a formula, one that begins with `=`, `+`, `-`, `@`, a tab or a carriage return, gets an apostrophe in front. The spreadsheet treats such a cell as text and does not display the apostrophe. The rows are database content, and a spreadsheet should not execute a value that an end user typed. A number is left as it is, so a negative number keeps its sign. `csv` is offered only for a **flat** result: [projecting into a navigation](wire-format.md) nests an object inside each row, and a grid cannot hold that without losing the shape. `xml` (one `row` element per row, with a child element per member) and `json` (the rows exactly as the server sent them) keep the nesting, so they are offered for every result the table can show.

**Fetch an attachment.** An [`[Attachment]`](attachments.md) has no value in a result, because no query reads one. So the explorer adds a column of its own, named after the member, with a *fetch* link on each row. Clicking the link sends the row's key to the attachment endpoint and hands the bytes that come back to the browser as a file. This is exactly what a generated client's `ScryAttachment.OpenAsync` does, except that the explorer builds the request from the key column rather than from a materialized handle. A row whose value is null shows *empty* beside the link, and a row whose content the server will not return shows *unavailable*. A refused row, a hidden row and a missing row all get that same answer.

The column appears only where each row can be identified: the source has to declare an attachment, and the result has to include the key the attachment is fetched by. A query that projected the key away gets no column. Neither does a query that used `Distinct`, `GroupBy`, `SelectMany`, a join or a set operator, since each of these changes what a row *is*. This matches the queries a generated client refuses to bind an attachment for. The fetch is authorized separately, whatever the query did, by the member's [`IAttachmentPolicy`](attachments.md#security) and the source's [row policies](policies.md). So the link grants no extra access: it saves writing the request, not the permission to make it.

**Read a binary member.** A [`[BinaryTransfer]`](annotations.md) `byte[]` is not sent inside the JSON payload. The server sends it as a raw multipart part and leaves a `{"$bin":n}` placeholder where the value was ([Binary transfer](wire-format.md#binary-transfer)). The explorer reassembles the response and puts the parts back in as base64. So a `[BinaryTransfer]` member shows in the table, exports and copies exactly as the same `byte[]` would without the attribute. A part over 64 KiB is the exception: it shows as `[binary: n bytes]` rather than as base64, since otherwise the browser would hold several copies of it to render text nobody can read. The *Response* pane shows the reassembled envelope, not the multipart body that arrived.

**Format it.** *Format* rewrites the query in the style shown above: one operator per line, then the
projection with one member per line. A line is broken only where the break means something. The chain
is broken because each operator is a step, and a projection because each member is a column. A
predicate stays on one line, since it reads as one:

```cs
Query.Employee
    .Where(_ => _.Created >= since && wanted.Contains(_.Name))
```

The declarations before the query are left as written, comments included, because the button is not
meant to reindent the user's own code. Text that does not parse is reported, not rewritten, since a
formatter that guesses at a half-typed query only produces a differently half-typed one.

*Format*, the schema pane's starter query and the [query builder](#query-builder) all use the same
printer, so what the pane and the builder write is already formatted, and the layouts cannot drift
apart.

**See the SQL.** Covered in the next section.


### Shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+Enter` | Run the query |
| `Shift+Ctrl+Q` | Show the SQL the query would run |
| `Shift+Ctrl+P` | Format the query |
| `Shift+Ctrl+C` | Copy the query |
| `Ctrl+Alt+S` | Schema pane |
| `Ctrl+Alt+K` | Search the schema |
| `Ctrl+Alt+H` | History pane |
| `Ctrl+Alt+B` | Query builder |
| `Ctrl+,` | Settings |

The keyboard button on the rail lists these in the app as well. The editor is Monaco, so its own
shortcuts work too: `Ctrl+F` to find, `F1` for the command palette, and multi-cursor editing, folding
and comment toggling as in VS Code.


## SQL preview

*Show SQL* asks the server for the SQL the current query would run, **without running it**:

```sql
SELECT [e].[Name], [e].[Status]
FROM [Employees] AS [e]
WHERE [e].[Active] = CAST(1 AS bit)
```

The explorer sends the same wire request *Run* would send, and the server puts it through the same pipeline: validation, the allow-list, [row policies](policies.md), and the rebind onto EF. It then reads back the SQL instead of executing it. So only a query that could run can be previewed, and the SQL shown is the SQL that *would* run, policy predicates included.

This has two consequences:

- **Only a query that returns rows has SQL to show.** The server can only answer a terminal (`CountAsync`, `FirstAsync`, `ToPageAsync`, …) by executing it, so it refuses a query that ends in one rather than running it behind a button labelled *preview*. Remove the terminal to see the SQL underneath. A [`[QueryablePoco]`](annotations.md) source has no SQL at all, because its rows are supplied in memory.
- **It has its own guard, which defaults to Development-only.** SQL reveals more than the schema does: real table and column names, and the *shape* of any row policy that narrowed the query. A tenant filter or soft-delete rule is plain to see in the `WHERE` clause. So opening the explorer to someone does not open the SQL preview to them; `EnableSqlPreview` decides that separately:

```cs
app.MapScryExplorer(options =>
{
    options.EnableGuard = _ => _.User.IsInRole("admin");
    // Still off for those admins unless this says otherwise.
    options.EnableSqlPreview = _ => _.User.IsInRole("dba");
});
```

When it is off, the endpoint returns 404 like every other disabled route, and the UI does not show the button. The introspection contract says whether the preview is available, so the explorer shows only what would work.

The same preview is available programmatically, on any host with a `ScryProcessor`:

```cs
var sql = processor.ToQueryString(request, services);
```


## Introspection

The UI reads the schema from `{Route}/introspect` on load. The same guard applies.

<!-- snippet: IntrospectionTests.Describe.verified.txt -->
<a id='snippet-IntrospectionTests.Describe.verified.txt'></a>
```txt
{
  Version: 2,
  MaxPageSize: 1000,
  Sources: [
    {
      Name: Announcement,
      Kind: Entity,
      Model: AnnouncementQueryModel
    },
    {
      Name: Asset,
      Kind: Entity,
      Model: AssetQueryModel
    },
    {
      Name: Board,
      Kind: Entity,
      Model: BoardQueryModel
    },
    {
      Name: Building,
      Kind: Entity,
      Model: BuildingQueryModel
    },
    {
      Name: Callback,
      Kind: Entity,
      Model: CallbackQueryModel
    },
    {
      Name: Contract,
      Kind: Entity,
      Model: ContractQueryModel
    },
    {
      Name: Department,
      Kind: Entity,
      Model: DepartmentQueryModel
    },
    {
      Name: DepartmentHeadcount,
      Kind: View,
      Model: DepartmentHeadcountQueryModel
    },
    {
      Name: Employee,
      Kind: Entity,
      Model: EmployeeQueryModel
    },
    {
      Name: Engagement,
      Kind: Entity,
      Model: EngagementQueryModel
    },
    {
      Name: Fleet,
      Kind: Entity,
      Model: FleetQueryModel
    },
    {
      Name: HeavyPress,
      Kind: Entity,
      Model: HeavyPressQueryModel
    },
    {
      Name: Holiday,
      Kind: Poco,
      Model: HolidayQueryModel
    },
    {
      Name: Invoice,
      Kind: Entity,
      Model: InvoiceQueryModel
    },
    {
      Name: Machine,
      Kind: Entity,
      Model: MachineQueryModel
    },
    {
      Name: Notice,
      Kind: Entity,
      Model: NoticeQueryModel
    },
    {
      Name: Order,
      Kind: Entity,
      Model: OrderQueryModel
    },
    {
      Name: OrderLine,
      Kind: Entity,
      Model: OrderLineQueryModel
    },
    {
      Name: Post,
      Kind: Entity,
      Model: PostQueryModel
    },
    {
      Name: Press,
      Kind: Entity,
      Model: PressQueryModel
    },
    {
      Name: PublicHoliday,
      Kind: Poco,
      Model: PublicHolidayQueryModel
    },
    {
      Name: Region,
      Kind: Entity,
      Model: SalesRegionQueryModel
    },
    {
      Name: RegionSummary,
      Kind: View,
      Model: RegionSummaryQueryModel,
      Obsolete: 
    },
    {
      Name: Report,
      Kind: Entity,
      Model: ReportQueryModel
    },
    {
      Name: Shift,
      Kind: Entity,
      Model: ShiftQueryModel
    },
    {
      Name: SignedContract,
      Kind: Entity,
      Model: SignedContractQueryModel
    },
    {
      Name: Sitting,
      Kind: Entity,
      Model: SittingQueryModel
    },
    {
      Name: Ticket,
      Kind: Entity,
      Model: TicketQueryModel
    },
    {
      Name: Timesheet,
      Kind: Entity,
      Model: TimesheetQueryModel
    },
    {
      Name: Vehicle,
      Kind: Entity,
      Model: VehicleQueryModel
    },
    {
      Name: Yard,
      Kind: Entity,
      Model: YardQueryModel
    }
  ],
  Types: [
    {
      Model: AddressQueryModel,
      Members: [
        {
          Name: City,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Country,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        City,
        Country
      ],
      IsSensitive: true
    },
    {
      Model: AnnouncementQueryModel,
      Members: [
        {
          Name: Pinned,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Base: PostQueryModel,
      Declared: [
        Pinned
      ],
      IsSensitive: false
    },
    {
      Model: AssetQueryModel,
      Members: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name
      ],
      IsSensitive: false
    },
    {
      Model: BoardQueryModel,
      Members: [
        {
          Name: Archived,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: CanPin,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: Pin
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Notices,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<NoticeQueryModel>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Private,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: WhyNotPin,
          TypeDisplay: string?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: Pin
        }
      ],
      Declared: [
        Id,
        Name,
        Archived,
        Private,
        Notices,
        CanPin,
        WhyNotPin
      ],
      IsSensitive: false
    },
    {
      Model: BuildingQueryModel,
      Members: [
        {
          Name: Floors,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Base: AssetQueryModel,
      Declared: [
        Floors
      ],
      IsSensitive: false
    },
    {
      Model: CallbackQueryModel,
      Members: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Retry,
          TypeDisplay: global::System.Net.HttpStatusCode?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Status,
          TypeDisplay: global::System.Net.HttpStatusCode,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Url,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Url,
        Status,
        Retry
      ],
      IsSensitive: false
    },
    {
      Model: ContractQueryModel,
      Members: [
        {
          Name: CanSealContract,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: SealContract
        },
        {
          Name: Document,
          TypeDisplay: global::Scry.ScryAttachment,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: true,
          ContentType: application/pdf,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: WhyNotSealContract,
          TypeDisplay: string?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: SealContract
        }
      ],
      Keys: [
        Id
      ],
      Declared: [
        Id,
        Name,
        Document,
        CanSealContract,
        WhyNotSealContract
      ],
      IsSensitive: false
    },
    {
      Model: DepartmentQueryModel,
      Members: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name
      ],
      IsSensitive: false
    },
    {
      Model: DepartmentHeadcountQueryModel,
      Members: [
        {
          Name: Department,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Headcount,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          Obsolete: Counts open roles too; use the Region rollup.,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Department,
        Headcount
      ],
      IsSensitive: false
    },
    {
      Model: EmployeeQueryModel,
      Members: [
        {
          Name: Active,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Address,
          TypeDisplay: AddressQueryModel?,
          NeedsNullDefault: false,
          IsNavigation: true,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Avatar,
          TypeDisplay: byte[],
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: true,
          IsCapability: false
        },
        {
          Name: Department,
          TypeDisplay: DepartmentQueryModel?,
          NeedsNullDefault: false,
          IsNavigation: true,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: DepartmentId,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Manager,
          TypeDisplay: EmployeeQueryModel?,
          NeedsNullDefault: false,
          IsNavigation: true,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: ManagerId,
          TypeDisplay: int?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Perks,
          TypeDisplay: Perks,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: PreviousAddresses,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<AddressQueryModel>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Status,
          TypeDisplay: Status,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Workstation,
          TypeDisplay: WorkstationQueryModel?,
          NeedsNullDefault: false,
          IsNavigation: true,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name,
        Status,
        Perks,
        Active,
        ManagerId,
        Manager,
        DepartmentId,
        Department,
        Avatar,
        Address,
        PreviousAddresses,
        Workstation
      ],
      IsSensitive: false
    },
    {
      Model: EngagementQueryModel,
      Members: [
        {
          Name: Agency,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Allowances,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<string>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: BankAccount,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Department,
          TypeDisplay: DepartmentQueryModel?,
          NeedsNullDefault: false,
          IsNavigation: true,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: DepartmentId,
          TypeDisplay: int?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Grade,
          TypeDisplay: int?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Rate,
          TypeDisplay: decimal?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Timesheets,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<TimesheetQueryModel>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name,
        Agency,
        Rate,
        BankAccount,
        DepartmentId,
        Department,
        Timesheets,
        Allowances,
        Grade
      ],
      IsSensitive: false
    },
    {
      Model: FleetQueryModel,
      Members: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Machines,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<MachineQueryModel>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name,
        Machines
      ],
      IsSensitive: false
    },
    {
      Model: HeavyPressQueryModel,
      Members: [
        {
          Name: Certified,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Base: PressQueryModel,
      Declared: [
        Certified
      ],
      IsSensitive: false
    },
    {
      Model: HolidayQueryModel,
      Members: [
        {
          Name: Date,
          TypeDisplay: global::System.DateOnly,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Name,
        Date
      ],
      IsSensitive: false
    },
    {
      Model: InvoiceQueryModel,
      Members: [
        {
          Name: CreatedBy,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Notes,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Number,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Reviewer,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: true,
          IsCapability: false
        },
        {
          Name: Tags,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<string>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Weights,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<int>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        CreatedBy,
        Id,
        Number,
        Notes,
        Reviewer,
        Tags,
        Weights
      ],
      IsSensitive: false
    },
    {
      Model: MachineQueryModel,
      Members: [
        {
          Name: FleetId,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name,
        FleetId
      ],
      IsSensitive: false
    },
    {
      Model: NoticeQueryModel,
      Members: [
        {
          Name: Board,
          TypeDisplay: BoardQueryModel?,
          NeedsNullDefault: false,
          IsNavigation: true,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: BoardId,
          TypeDisplay: int?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: CanRestoreNotice,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: RestoreNotice
        },
        {
          Name: Deleted,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Title,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: WhyNotRestoreNotice,
          TypeDisplay: string?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: RestoreNotice
        }
      ],
      Declared: [
        Id,
        Title,
        Deleted,
        BoardId,
        Board,
        CanRestoreNotice,
        WhyNotRestoreNotice
      ],
      IsSensitive: false
    },
    {
      Model: OrderQueryModel,
      Members: [
        {
          Name: Amount,
          TypeDisplay: decimal,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Audited,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Code,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Discount,
          TypeDisplay: decimal?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Grade,
          TypeDisplay: char,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Lines,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<OrderLineQueryModel>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Placed,
          TypeDisplay: global::System.DateTime,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Priorities,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<Priority>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Quantity,
          TypeDisplay: uint,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Region,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Scores,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<int>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Sku,
          TypeDisplay: ulong,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Tags,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<string>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Region,
        Amount,
        Quantity,
        Sku,
        Placed,
        Discount,
        Grade,
        Code,
        Audited,
        Lines,
        Tags,
        Scores,
        Priorities
      ],
      IsSensitive: false
    },
    {
      Model: OrderLineQueryModel,
      Members: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Order,
          TypeDisplay: OrderQueryModel?,
          NeedsNullDefault: false,
          IsNavigation: true,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: OrderId,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Price,
          TypeDisplay: decimal,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Quantity,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Sku,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Units,
          TypeDisplay: short,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Sku,
        Quantity,
        Price,
        Units,
        OrderId,
        Order
      ],
      IsSensitive: false
    },
    {
      Model: PostQueryModel,
      Members: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Published,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name,
        Published
      ],
      IsSensitive: false
    },
    {
      Model: PressQueryModel,
      Members: [
        {
          Name: Tonnage,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Base: MachineQueryModel,
      Declared: [
        Tonnage
      ],
      IsSensitive: false
    },
    {
      Model: PublicHolidayQueryModel,
      Members: [
        {
          Name: Region,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Base: HolidayQueryModel,
      Declared: [
        Region
      ],
      IsSensitive: false
    },
    {
      Model: RegionSummaryQueryModel,
      Members: [
        {
          Name: Region,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Total,
          TypeDisplay: decimal,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Obsolete: ,
      Declared: [
        Region,
        Total
      ],
      IsSensitive: false
    },
    {
      Model: ReportQueryModel,
      Members: [
        {
          Name: CanSubmitReport,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: SubmitReport
        },
        {
          Name: CurrentState,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Outlook,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Reviewer,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Scope,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Submitted,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Title,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: WhyNotSubmitReport,
          TypeDisplay: string?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: SubmitReport
        }
      ],
      Declared: [
        Id,
        Title,
        Scope,
        CurrentState,
        Outlook,
        Submitted,
        Reviewer,
        CanSubmitReport,
        WhyNotSubmitReport
      ],
      IsSensitive: false
    },
    {
      Model: SalesRegionQueryModel,
      Members: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name
      ],
      IsSensitive: false
    },
    {
      Model: ShiftQueryModel,
      Members: [
        {
          Name: CanCloseShift,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: CloseShift
        },
        {
          Name: CanRenameShift,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: RenameShift
        },
        {
          Name: Day,
          TypeDisplay: global::System.DateOnly,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Duration,
          TypeDisplay: global::System.TimeSpan,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Signature,
          TypeDisplay: byte[],
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Stamped,
          TypeDisplay: global::System.DateTimeOffset,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Start,
          TypeDisplay: global::System.TimeOnly,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: WhyNotCloseShift,
          TypeDisplay: string?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: CloseShift
        },
        {
          Name: WhyNotRenameShift,
          TypeDisplay: string?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: true,
          Command: RenameShift
        }
      ],
      Declared: [
        Id,
        Name,
        Duration,
        Day,
        Start,
        Stamped,
        Signature,
        CanCloseShift,
        WhyNotCloseShift,
        CanRenameShift,
        WhyNotRenameShift
      ],
      IsSensitive: false
    },
    {
      Model: SignedContractQueryModel,
      Members: [
        {
          Name: Signer,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Base: ContractQueryModel,
      Keys: [
        Id
      ],
      Declared: [
        Signer
      ],
      IsSensitive: false
    },
    {
      Model: SittingQueryModel,
      Members: [
        {
          Name: Alternates,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<global::System.DayOfWeek>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: true,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Clock,
          TypeDisplay: global::System.DateTimeKind,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: DayOfWeek,
          TypeDisplay: global::System.DayOfWeek,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Recess,
          TypeDisplay: global::System.DayOfWeek?,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name,
        DayOfWeek,
        Recess,
        Clock,
        Alternates
      ],
      IsSensitive: false
    },
    {
      Model: TicketQueryModel,
      Members: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: IsOpen,
          TypeDisplay: bool,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Token,
          TypeDisplay: global::System.Guid,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        Name,
        IsOpen,
        Token
      ],
      IsSensitive: false
    },
    {
      Model: TimesheetQueryModel,
      Members: [
        {
          Name: EngagementId,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Hours,
          TypeDisplay: decimal,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Id,
        EngagementId,
        Hours
      ],
      IsSensitive: false
    },
    {
      Model: VehicleQueryModel,
      Members: [
        {
          Name: Wheels,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Base: AssetQueryModel,
      Declared: [
        Wheels
      ],
      IsSensitive: false
    },
    {
      Model: WorkstationQueryModel,
      Members: [
        {
          Name: Badge,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: true,
          IsCapability: false
        },
        {
          Name: Extension,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: true,
          IsCapability: false
        },
        {
          Name: Room,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Declared: [
        Room,
        Extension,
        Badge
      ],
      IsSensitive: false
    },
    {
      Model: YardQueryModel,
      Members: [
        {
          Name: Site,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Base: FleetQueryModel,
      Declared: [
        Site
      ],
      IsSensitive: false
    }
  ],
  Enums: [
    {
      Name: Perks,
      Values: [
        None,
        Parking,
        Gym,
        Remote
      ],
      Constants: [
        0,
        1,
        2,
        4
      ],
      IsFlags: true,
      Underlying: int
    },
    {
      Name: Priority,
      Values: [
        Low,
        High
      ],
      Constants: [
        0,
        1
      ],
      IsFlags: false,
      Underlying: int
    },
    {
      Name: Status,
      Values: [
        FullTime,
        PartTime,
        Contractor
      ],
      Constants: [
        0,
        1,
        2
      ],
      IsFlags: false,
      Underlying: int
    }
  ],
  Commands: [
    {
      Name: CloseShift,
      Properties: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Target: Shift,
      Keys: [
        Id
      ]
    },
    {
      Name: CreateShift,
      Properties: [
        {
          Name: Day,
          TypeDisplay: global::System.DateOnly,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Perks,
          TypeDisplay: global::System.Collections.Generic.IReadOnlyList<Perks>,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Result: {
        Name: ShiftCreated,
        Properties: [
          {
            Name: Id,
            TypeDisplay: int,
            NeedsNullDefault: false,
            IsNavigation: false,
            IsCollection: false,
            IsAttachment: false,
            IsSensitive: false,
            IsCapability: false
          }
        ]
      }
    },
    {
      Name: RenameShift,
      Properties: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        },
        {
          Name: Name,
          TypeDisplay: string,
          NeedsNullDefault: true,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Target: Shift,
      Keys: [
        Id
      ],
      Obsolete: Shifts are renamed through the rota.
    },
    {
      Name: RestoreNotice,
      Properties: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Target: Notice,
      Keys: [
        Id
      ]
    },
    {
      Name: SealContract,
      Properties: [
        {
          Name: ContractId,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Target: Contract,
      Keys: [
        ContractId
      ]
    },
    {
      Name: SubmitReport,
      Properties: [
        {
          Name: Id,
          TypeDisplay: int,
          NeedsNullDefault: false,
          IsNavigation: false,
          IsCollection: false,
          IsAttachment: false,
          IsSensitive: false,
          IsCapability: false
        }
      ],
      Target: Report,
      Keys: [
        Id
      ]
    },
    {
      Name: ThawRota
    }
  ],
  Capabilities: [
    {
      Name: Pin,
      Target: Board
    },
    {
      Name: ViewArchive
    }
  ],
  QueryEndpoint: /api/query,
  QueryUrlLimit: 4096,
  SqlPreview: false,
  SchemaStamp: kzvmbIHB4sMmmIMC
}
```
<sup><a href='/src/Scry.Tests/IntrospectionTests.Describe.verified.txt#L1-L2229' title='Snippet source file'>snippet source</a> | <a href='#snippet-IntrospectionTests.Describe.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The contract carries only what tooling needs: source names and kinds, the generated model names, member names with the exact C# type spelling the source generator would emit, and the re-emitted enums. It carries **no** policies, resolvers, connection details, or CLR internals.

Because `TypeDisplay` matches what the generator emits exactly, the explorer can synthesize an identical set of query models in the browser, compile them with Roslyn, and offer completion against the real allow-listed surface. That is why this is real IntelliSense and not a word list:

<img src="../samples/Sample.Tests/UiScreenshotTests.ExplorerIntelliSense.verified.png" border="1" alt="Monaco's completion dropdown listing the allow-listed Employee members">


The dropdown opens after `Query.Employee.Where(_ => _.`. Its first rows are `Active`, the three `Can…` capability members, `Created`, `Department`, `DepartmentId`, the `Equals`, `GetHashCode` and `GetType` that every object has, `Id` and `Manager`, and the other members follow below them. `Salary` is never in the list, because it is marked `[QueryIgnore]` and so never reaches the introspection contract.

The same contract can be produced programmatically:

```cs
var introspection = processor.Describe();
```


## How it works

Compiling and translating happen **in the browser**. The explorer fetches the schema once, then synthesizes the model and compiles it with Roslyn locally. A run sends one request: the wire request, already translated, to the same endpoint any client sends to, as a URL or a body by the same rule a client uses. *Show SQL* sends the same wire request to `{Route}/sql` instead, and a *fetch* link calls the attachment endpoint.

```mermaid
sequenceDiagram
    box Browser (Blazor WASM)
        participant UI as Explorer UI
        participant Synth as ModelSynthesizer
        participant Roslyn as RoslynWorkspace
        participant Exec as SnippetExecutor
    end
    participant Server

    UI->>Server: GET {Route}/introspect
    Server-->>UI: schema contract
    UI->>Synth: build query models from contract
    Synth->>Roslyn: same C# the generator emits
    Note over Roslyn: compiles in-browser —<br/>real IntelliSense + diagnostics
    UI->>Exec: user's LINQ snippet
    Note over Exec: compile, run against a capturing client,<br/>ToScryRequest (production translation)
    Exec-->>UI: serialized wire request
    UI->>Server: GET {QueryEndpoint}?q= (POST when too long or sensitive)
    Note over Server: validated like any other request
    Server-->>UI: rows + raw response
```

1. On load the UI fetches `{Route}/introspect`.
2. `ModelSynthesizer` turns that contract into the same C# the design-time generator would emit: the enums, one query model per type, and a `ScryQuery` facade.
3. `RoslynWorkspace` compiles that source in the browser, once. It wraps the user's snippet in a method body, with the variable declarations first and the query as the return value. So the C# completion service offers members, and the diagnostics are real compiler diagnostics. Every completion, diagnostic pass and hover is an edit to that one compilation, not a separate build.
4. `SnippetExecutor` compiles the same snippet against the models. The models are compiled once per schema, so each run compiles only the snippet. It runs the snippet against a capturing client to build the LINQ expression tree, and calls the production `ToScryRequest`. So the wire request shown comes from exactly the same translation the real client performs.
5. The request is sent to `QueryEndpoint` [as a URL](wire-format.md#the-url-form) if it fits in one and compares no sensitive member against a constant, and as a body otherwise, the same choice `ScryClient` makes. The server validates it like any other request.

A trailing terminal (`.ToListAsync()`, `.FirstAsync()`, `.CountAsync()`, `.ToPageAsync()`, or a plain `.ToList()`) is recognised and becomes the wire request's terminal operator. A terminal that the client expands into other operators is expanded the same way: `.MaxByAsync(…)` becomes the ordering and a `First`, `.ElementAtAsync(…)` a `Skip` and a `First`, and `.ToAsyncEnumerable()` the same request as a list. A snippet that does not parse is refused, rather than running the part of it that did parse.

The server validates every request the explorer sends, as it does any other client's. The explorer is a convenience over the same endpoint, not a way around it: it cannot query anything a normal client could not.


## Deployment notes

The UI is published and embedded as manifest resources inside the `Scry.Server.Explorer` assembly, so the package is fully self-contained: no static web assets manifest, no extra files to deploy, and nothing to configure beyond the route.

Every asset is served with an `ETag` from its content hash and `Cache-Control: no-cache`, so a browser revalidates it on each visit. An unchanged asset gets a 304, so the Roslyn bundle is not downloaded again. After an upgrade the browser gets the new bytes, instead of a cached copy that fails the boot manifest's integrity check.

The host page is served with a `Content-Security-Policy`. Only the page carries it, and it also covers the assets the page loads. Every source it allows is the explorer's own origin, plus only what the page cannot run without:

- `'wasm-unsafe-eval'` for the .NET runtime.
- Inline styles and `blob:` workers for Monaco.
- The page's own two inline scripts, allowed by hash. The page is built once per mapping: the base href is written in, the scripts are hashed from that same text, and the bytes get their `ETag`, so the hashes match the page as served. A nonce would have to be generated into the page for every response, and every revalidation would then be a full download.
- `connect-src` is the origin alone, unless `QueryEndpoint` names another origin, which is then added.
- `frame-ancestors 'self'` stops another origin from showing the page in a frame.

The explorer sets the header rather than appending to it, so it replaces a policy set earlier in the app's own pipeline. A policy added *after* it, by a reverse proxy for example, is a second `Content-Security-Policy` header, and a browser enforces both. The effective policy is their intersection, so a second policy that does not list the page's script hashes stops the explorer from booting, however permissive the explorer's own policy is.

The explorer reveals the complete queryable schema, so leaving it mapped in production publishes that schema to anyone who passes the guard. The Development-only default is deliberate. The [SQL preview](#sql-preview) reveals more than the schema does, and keeps a Development-only default of its own even when the explorer itself is opened up.


## The screenshots

The screenshots on this page are not files kept beside the docs. They are **Verify baselines**, and the markdown's `<img>` tags point straight at them. `ExplorerRun`, `ExplorerQueryBuilder` and `ExplorerIntelliSense` in `samples/Sample.Tests/UiScreenshotTests.cs` drive the live explorer with Playwright and capture them, so a change to the UI fails a test instead of leaving a stale picture in the docs:

```bash
dotnet test --solution samples/Scry.Samples.slnx --treenode-filter "/*/*/UiScreenshotTests/*"
```

Accepting the received file republishes the image: move `*.received.png` over `*.verified.png`, or accept it from the Verify diff tool. The fixture is `[Category("Browser")]` so that a run can leave it out. Pixel output depends on the environment, so expect a first run on a new OS or CI image to need its baselines seeded again.

These three use their own widths instead of the fixture's default. A shell divided into a rail, a schema pane, an editor and an output column needs a minimum width. Below it, the capture shows the shell squeezed to fit rather than the layout itself. So the run and query builder captures are **1400** wide, at the cost of some softening when a doc renderer scales them down. The IntelliSense capture is **1200** wide, and first moves the schema pane and most of the output column out of the way, through the same stored pane sizes the shell restores from. Otherwise, once those panes took their share, the editor would be narrower than the suggest widget, and neither pane is what that image is about. The run capture's query is broken across lines so it can be read in full without a horizontal scrollbar over it.

Two things in Monaco change on their own and would make two identical runs differ by a column of pixels, so both are settled before the capture: the caret is pinned solid, and the test removes the fade from Monaco's scrollbars, so every scrollbar is already in its final state.

The shell fills the viewport and scrolls inside its panes, so these are viewport captures, not full-page ones: there is nothing below the fold to stitch on.

The frame around each image comes from an `<img border="1">` in the markdown rather than from the pixels. Note that a `style` attribute would not work here: GitHub's markdown sanitizer strips `style`, while `border` is on its allowed-attribute list.
