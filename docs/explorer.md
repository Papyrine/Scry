# Query explorer

`Scry.Server.Explorer` is an opt-in, GraphiQL-style query explorer. It serves a self-contained Blazor WebAssembly page that runs **Roslyn in the browser**. In it, write strongly-typed C# LINQ against the allow-listed sources with real IntelliSense and diagnostics, see the wire request the query translates to, run it, and inspect the rows that come back.

It is off unless mapped, and Development-only by default.

<img src="../samples/Sample.Tests/UiScreenshotTests.ExplorerRun.verified.png" border="1" alt="The explorer after running a query: the schema pane, the LINQ, the wire request it translated to, and the rows the server returned">


One screen shows the whole pipeline: the LINQ as written, the wire request it translated to, and the rows the server returned.


## Setting it up

```cs
app.MapScry("/api/query");
app.MapScryExplorer("/scry");
```

Then browse to `/scry`. The explorer requires `AddScry`, because it asks the `ScryProcessor` to describe the schema. The other overload takes the options:

| Option | Default | Meaning |
| --- | --- | --- |
| `Route` | `/scry` | The path the page is served under. |
| `QueryEndpoint` | `/api/query` | The `MapScry` endpoint the explorer sends queries to. Must match the mapped route. A path from the application's root is called under the prefix the host is reached by (`PathBase`), as the page itself is served; an absolute URL is called as it is. |
| `EnableGuard` | Development only | Decides, per request, whether the explorer is reachable. |
| `EnableSqlPreview` | Development only | Decides, per request, whether the [SQL preview](#sql-preview) is offered. Separate from `EnableGuard` on purpose. |

When the guard returns false, every explorer route returns **404**, not 403, so a disabled explorer cannot be told apart from one that was never mapped.

To expose it outside Development, replace the guard with a check of the host's own. The disclosure sample opens the explorer to any signed-in user:

<!-- snippet: mapExplorerGuard -->
<a id='snippet-mapExplorerGuard'></a>
```cs
// Something to ask with. Open to anybody with a name, since what it asks goes through the
// same endpoint, policies and record as any other client's.
app.MapScryExplorer(_ =>
{
    _.Route = "/scry";
    _.EnableGuard = context => context.User.Identity?.IsAuthenticated == true;
});
```
<sup><a href='/samples/Sample.DisclosureServer/Program.cs#L112-L120' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapExplorerGuard' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`MapScryExplorer` returns the route group it maps, so `.RequireAuthorization()` and other endpoint conventions can be added to it too.

### What the guard covers

The guard covers the explorer's own routes: the page and its files, `{Route}/introspect` and `{Route}/sql`. It does not cover the query endpoint, or the attachment endpoint beside it. Those belong to `MapScry`, and are authorized however `MapScry` is. The server validates every request the explorer sends, as it does any other client's, and applies the caller's row policies, masks and limits. The explorer is a convenience over the same endpoint, not a way around it.

The diagram shows what runs in the browser, what each request goes to, and which guard each route sits behind:

```mermaid
flowchart TD
    subgraph browser ["Browser: the explorer page, Blazor WebAssembly"]
        snippet["LINQ in the editor"] --> roslyn["Roslyn compiles it against<br/>query models rebuilt<br/>from introspection"]
        roslyn --> request["the wire request a<br/>generated client would send"]
        rows["result table,<br/>a fetch link per attachment"]
    end
    subgraph explorer ["MapScryExplorer: EnableGuard, else 404"]
        page["GET {Route}<br/>the page and its files"]
        introspect["GET {Route}/introspect"]
        sql["POST {Route}/sql<br/>EnableSqlPreview too, else 404"]
    end
    subgraph scry ["MapScry: the host's own authorization"]
        query["QueryEndpoint<br/>GET or POST"]
        attachment["POST {QueryEndpoint}/attachment"]
    end
    page -- "loads" --> snippet
    introspect -- "the schema" --> roslyn
    request -- "Run" --> query
    request -- "Show SQL" --> sql
    query -- "rows" --> rows
    rows -- "fetch: the row's key" --> attachment
    query --> pipeline["the checks any<br/>other client's request gets"]
    sql --> pipeline
    attachment --> pipeline
```

The explorer has no sign-in of its own and adds no token to its requests. They carry what the browser sends to the page's own origin anyway, which is its cookies. So the explorer works against a `MapScry` that authenticates by cookie, and a `MapScry` that requires a bearer token refuses every query it sends. A `QueryEndpoint` on another origin needs a CORS policy on that endpoint that allows the explorer's origin, and is sent no cookies at all, because the explorer does not ask the browser to send credentials to another origin.

Where the [disclosure audit](disclosure-audit.md) is on, the schema the page loads and every SQL preview are recorded against the caller, as query answers are.


## Using it

### Layout

The explorer fills the window instead of scrolling as one long page, and each region scrolls on its own.

**The rail** runs down the left edge and opens one pane at a time: the [schema](#schema-pane), the [history](#working-with-a-query), and the [query builder](#query-builder). Below those buttons are re-fetch (which reads the schema from the server again), the theme toggle, the shortcut list, and settings.

Each **tab** holds one query. A tab is named after the source its query reads (`Query.Employee` becomes *Employee*) until it is renamed by double-clicking it. Tabs, the open pane, the theme and every pane size survive a reload. A response does not: it describes the data at one moment, and restoring it later could show something that is no longer true. All the tabs share one editor, so switching tabs clears the output, and the editor's undo history does not survive the switch.

**The query** is on the left, with its commands in a strip beside it and the **wire request** in a strip below it. The wire request is built from the query, not returned by the server, so it sits with the query rather than with the results. Clicking the strip's *Wire request* title collapses it to its header, and clicking again opens it.

**The output** has tabs for the rows, the response envelope, and the SQL where the server offers it. A tab appears only when it has something to show, so a rejected run leaves the column empty instead of showing three empty panes. The wire request, the response and the SQL each have a copy button. Below the output, a status line shows the HTTP status, the method the request was sent with, how many rows came back, and how long the request took:

```
200 · GET · 3 rows · 34 ms
```

A query goes [in the URL](wire-format.md) as a `GET`, unless it is longer than the limit the server publishes or compares a [sensitive](annotations.md#sensitive) member against a constant. Then it goes in a body as a `POST`. This is the same choice a generated client makes, and the status line is the only place that shows which one a query used.

Every divider between panes can be dragged, and double-clicking a divider restores its default position. Dragging the side pane almost shut closes it, and dragging the wire strip almost shut collapses it to its header, instead of leaving a sliver too narrow to read or to grab.

### Schema pane

The schema pane shows the queryable surface as the server publishes it: the sources grouped by kind, every model they reach, the enums they use, the commands, and facts about the contract itself (the page-size cap, the query endpoint, the URL limit, whether SQL preview is available, and the schema stamp). The search box at the top finds models and members whose name contains the text typed, with matches in the model being read listed first.

A model's page lists its members with their declared types. Each type is a link, so a projection can be followed from `Employee` to `Department` and back, and a back button returns to the page before. A model that inherits names its base model, and a base model lists the models that inherit from it. Badges show what else the [introspection document](introspection.md) says about a member:

| Badge | Meaning |
| --- | --- |
| `key` | Part of the key an [attachment](attachments.md) is fetched by. Shown only on a model that has an attachment. |
| `nav` | A navigation to another model, which a query projects into. |
| `many` | A collection, which a query asks about through a subquery. |
| `attachment` | An [attachment](attachments.md), with its content type. |
| `sensitive` | A [sensitive](annotations.md#sensitive) member. |
| `command`, `capability` | A `Can…` or `WhyNot…` member that a [command](commands.md) or a [capability](capabilities.md) adds to its target. |
| `inherited` | Declared by a base model. |
| `obsolete` | Marked `[Obsolete]`, with its message. Sources, models and commands carry the badge too. |

A [masked](masking.md) member has no badge, although the document marks it.

Where the server [sends the model's comments](server.md#describing-the-models-comments), a model's page has its comment under its name, and a source, a member, an enum or a command has its own as a tooltip. It is off by default, and a server that leaves it off sends names, types and flags alone. The pane is a schema *browser* either way: a comment under every member would push most of the members off the screen.

Each source has a button that opens a query selecting all of its scalar members. The query opens in the current tab if that tab is blank, and in a new tab otherwise. Each navigation becomes a nested object holding that model's scalar members:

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

A navigation is projected *into* rather than named as a leaf, because that is the only way a query can return one. The suggested query stops after one level, so a self-navigation does not recurse forever. A query can go further, and the [query builder](#query-builder) can take it there. Scalar members come first, so the row's own columns are not buried between nested objects.

The suggested query leaves some members out:

- A collection and an attachment, because a projection cannot return them.
- A sensitive member: it can be projected, and the response is then marked `no-store`, but a suggested query should not put a password on screen by default.
- A `byte[]`, which is bulk data however it is sent. It is detected by its declared type, since introspection has no flag for [`[BinaryTransfer]`](wire-format.md#binary-transfer).
- A capability pair such as `CanDeleteEmployee` and `WhyNotDeleteEmployee`. The server computes it from a policy for every row, and a query should take on that cost only by naming the member.

A query can still name any of these itself, except an attachment: no query reads one, and the server rejects a query that names it.

The root page lists the model's commands, each with its payload's properties, the source it targets (if any) and its result class (if any). A model's page lists the commands that target it. The explorer only runs queries: an application sends a command through `Query.Commands`, so the list is there for reading.

### Writing a query

Completion, diagnostics and hover come from the C# compiler, run against the same query models the generator would emit for this server. That is why this is real IntelliSense and not a word list:

<img src="../samples/Sample.Tests/UiScreenshotTests.ExplorerIntelliSense.verified.png" border="1" alt="Monaco's completion dropdown listing the allow-listed Employee members">

Where the server [sends the model's comments](server.md#describing-the-models-comments), each is shown under the full name of its member when that is hovered, and beside the dropdown for the suggestion that is selected, once its details are open (`Ctrl+Space` again, or the arrow at the end of the row). A comment is shown as the text it is: markdown or HTML in one is not drawn.

The dropdown opens after `Query.Employee.Where(_ => _.`. Its first rows are `Active`, the three `Can…` capability members, `Created`, `Department`, `DepartmentId`, the `Equals`, `GetHashCode` and `GetType` that every object has, `Id` and `Manager`, and the other members follow below them. `Salary` is never in the list, because it is marked `[QueryIgnore]` and so never reaches the introspection document.

The editor takes a query expression, preceded by declarations of the variables the query reads:

```cs
var since = new DateOnly(2026, 1, 1);
var wanted = new[] { "Aaron", "Carol" };

Query.Employee
    .Where(_ => _.Created >= since && wanted.Contains(_.Name))
    .Select(_ => new { _.Name, _.Created })
```

A variable is [captured state](querying.md#constants-and-captured-values), as it is in a compiled client. No variable is sent under its own name: whatever the query reads from a variable is folded into a constant before the request is built. The request for the query above is the same as if both values had been written inline, with `since` as a [dated constant](wire-format.md#temporal-spellings) and `wanted` as the values of a SQL `IN`. So variables are a convenience for writing the query, not a feature of the wire: a value used in three places can be named once, a long list of ids can have a line of its own, and the expression that produces a value can be written where it is readable instead of in the middle of a predicate.

Only declarations may come before the query. Anything else, such as a loop, a call or an assignment, would run in the browser without changing the request. The editor underlines such a statement and *Run* refuses it, the same way both report a query that does not compile. A declaration's initializer is ordinary code, evaluated in the browser as a compiled client would evaluate it, so an initializer that never returns hangs the page. Reloading the page stops it.

The query can end in a terminal, the call that sends a query and returns its answer: `.ToListAsync()`, `.FirstAsync()`, `.CountAsync()`, `.ToPageAsync()` or a plain `.ToList()`, for example. A query with no terminal returns its rows as a list. A terminal the client expands into other operators is expanded the same way: `.MaxByAsync(…)` becomes the ordering and a `First`, `.ElementAtAsync(…)` a `Skip` and a `First`, and `.ToAsyncEnumerable()` the same request as a list. The explorer answers each query once, so it has no [live](live-queries.md) terminals. A snippet that does not parse is refused, rather than running the part of it that did parse.

### Query builder

<img src="../samples/Sample.Tests/UiScreenshotTests.ExplorerQueryBuilder.verified.png" border="1" alt="The query builder beside the query it reads: the Employee source, checked columns with Department projected into, a filter on Active and one on the department's name, a sort, and a Take">

The query builder shows the query in the editor as a set of rows: its source, the columns it projects, its conditions, its sort keys, its paging, and its result. The pane keeps no query of its own. Every change it makes is an edit to the editor's text, so typing in the editor shows up in the pane, and each change made in the pane is one step in the editor's undo history.

- **Columns** lists the source's members as check boxes. A navigation is projected *into*: checking it adds a nested object holding the scalar members the [schema pane](#schema-pane)'s suggested query would pick, and checking or unchecking its members then adds them to or removes them from that object. A navigation opens on the navigations of its own model too, so an object can be added inside an object in the same way. Collections and attachments are not offered, since a projection can return neither. With nothing checked there is no `Select`, and the server returns every scalar member.
- **Filters** each combine a member, a comparison and a value, and are joined with `&&`. The member is one of the source's own or one reached through a navigation. The comparisons offered depend on the member's type: `contains`, `starts with` and `ends with` for text, `is true` and `is false` for a `bool`, and `is null` for anything nullable. The value input suits the type: a list for an enum, a picker for a date or a time. A value that is not valid for its type, such as letters in a number or the thirty-first of February, is rejected rather than written. A date is written as a constructor call, `new DateOnly(2026, 1, 31)`, which the translator folds into a constant.
- **Sort** keys are each a member and a direction. The first becomes an `OrderBy` and the rest become `ThenBy`.
- **Paging** sets `Skip` and `Take`, and **Result** picks the terminal: rows, `CountAsync`, `AnyAsync`, or `FirstOrDefaultAsync`.

Each change rewrites the whole query, in the layout the [format button](#working-with-a-query) uses, and leaves the declarations before it as written. Some parts the builder can read but cannot show as a row: a condition joined with `||`, a column computed from two members, or a comparison against a variable from the declarations. The builder keeps these as code, shows them as code, and writes them back unchanged around the parts that are edited.

If a rewrite would *lose* something, the builder does not read the query at all. That happens with a comment inside the query, lambdas that name their parameter differently, an operator the builder does not write (`GroupBy`, a join), or operators in an order the builder would not write them in. The pane then says which of these it found, and offers to start a new query in a tab of its own instead of overwriting that one.

### Working with a query

Besides running the query in the editor, the explorer can do the following with it.

**Remember it.** Every query that runs successfully is recorded in the history pane, newest first, with favorites listed above the rest. Running the same text again moves its entry to the top instead of adding another. A query the server rejected is not recorded. The pane keeps twenty queries, but favorites do not count toward that limit and are never evicted, so star a query to keep it. An entry can be named, and the search box matches both the name and the query text. Picking an entry replaces the query in the current tab, and that replacement cannot be undone from the editor. The history belongs to this browser alone and is never sent to the server. *Clear* removes everything except the favorites, because a lost favorite is the one thing that cannot be recovered.

**Keep it.** The tabs, the pane sizes, the theme and the history are stored in this browser. They are saved as they change and once more when the page closes, so an edit made a moment before a reload survives it. A result is not kept, as [Layout](#layout) explains. Two explorer windows on the same origin share the storage, and before a window saves, it adds any tabs another window has saved since, so neither overwrites the other's tabs. *Clear data*, in the settings, deletes all of it and resets the shell to its defaults.

**Share a link.** *Share* puts the query in the URL and copies the link. The query goes in the **fragment** (`/scry/#q=…`), which browsers never send to the server, so a shared query cannot end up in an access log, a proxy trace or a referrer header. Opening the link shows the query in a tab of its own, in front of the tabs the browser restored, and takes the fragment off the address so a reload does not open it again. A fragment that does not decode is ignored, and the restored tabs open as they were.

**Export the results.** The *Export:* line under the result table, shown once the table has rows, saves the rows the table is showing, in the same order, as `csv`, `xml` or `json`. `csv` writes the rows as displayed, with RFC 4180 quoting and a UTF-8 BOM so that Excel reads non-ASCII values correctly. A cell that a spreadsheet would read as a formula, one that begins with `=`, `+`, `-`, `@`, a tab or a carriage return, gets an apostrophe in front, which the spreadsheet does not display. The rows are database content, and a spreadsheet should not execute a value that an end user typed. A number is left as it is, so a negative number keeps its sign. `csv` is offered only for a **flat** result, since a grid cannot hold a nested object without losing the shape. `xml` (one `row` element per row, with a child element per member) and `json` (the rows exactly as the server sent them) keep the nesting, so they are offered for every result the table can show.

**Fetch an attachment.** An [`[Attachment]`](attachments.md) has no value in a result, so the explorer adds a column of its own, named after the member, with a *fetch* link on each row. Clicking the link sends the row's key to the attachment endpoint and hands the bytes that come back to the browser as a file. This is what a generated client's `ScryAttachment.OpenAsync` does, except that the explorer builds the request from the key column rather than from a materialized handle. A row whose value is null shows *empty* beside the link, and a row whose content the server will not return shows *unavailable*. A refused row, a hidden row and a missing row all get that same answer.

The column appears only where each row can be identified: the source has to declare an attachment, and the result has to include the key the attachment is fetched by. A query that projected the key away gets no column. Neither does a query that used `Distinct`, `GroupBy`, `SelectMany`, a join or a set operator, since each of these changes what a row *is*. This matches the queries a generated client refuses to bind an attachment for. The fetch is authorized separately by the member's [`IAttachmentPolicy`](attachments.md#security) and the source's [row policies](policies.md), so the link saves writing the request, not the permission to make it.

**Read a binary member.** A [`[BinaryTransfer]`](annotations.md) `byte[]` is sent as a raw multipart part, with a `{"$bin":n}` placeholder where the value was ([Binary transfer](wire-format.md#binary-transfer)). The explorer puts the parts back in as base64, so the member shows in the table, exports and copies exactly as the same `byte[]` would without the attribute. A part over 64 KiB shows as `[binary: n bytes]` instead, so the browser does not hold several copies of it to render text nobody can read. The *Response* pane shows the reassembled envelope, not the multipart body that arrived.

**Format it.** *Format* rewrites the query with one operator per line, then the projection with one member per line. A predicate stays on one line, since it reads as one:

```cs
Query.Employee
    .Where(_ => _.Created >= since && wanted.Contains(_.Name))
```

The declarations before the query are left as written, comments included. Text that does not parse is reported, not rewritten. *Format*, the schema pane's suggested query and the [query builder](#query-builder) all use the same printer, so their layouts cannot drift apart.

**See the SQL.** See [SQL preview](#sql-preview).

### Shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+Enter` | Run the query |
| `Shift+Ctrl+Q` | Show the SQL the query would run, where the server offers the [SQL preview](#sql-preview) |
| `Shift+Ctrl+P` | Format the query |
| `Shift+Ctrl+C` | Copy the query |
| `Ctrl+Alt+S` | Schema pane |
| `Ctrl+Alt+K` | Search the schema |
| `Ctrl+Alt+H` | History pane |
| `Ctrl+Alt+B` | Query builder |
| `Ctrl+,` | Settings |

The keyboard button on the rail lists these in the app as well. The first four belong to the editor, so they work while it has focus, and use `Cmd` in place of `Ctrl` on macOS. The `Ctrl+Alt` ones are `Ctrl+Option` on macOS. Where the modifiers change the character a letter types (Option+S types "ß", and AltGr does the same on some keyboard layouts), they answer to the letter's key instead. The editor is Monaco, so its own shortcuts work too: `Ctrl+F` to find, `F1` for the command palette, and multi-cursor editing, folding and comment toggling as in VS Code.


## SQL preview

*Show SQL* asks the server for the SQL the current query would run, **without running it**:

```sql
SELECT [e].[Name], [e].[Status]
FROM [Employees] AS [e]
WHERE [e].[Active] = CAST(1 AS bit)
```

The explorer sends the same wire request *Run* would send, to `{Route}/sql`, and the server puts it through the same pipeline: validation, the allow-list, [row policies](policies.md), and the rebind onto EF. It then reads back the SQL instead of executing it. So only a query that could run can be previewed, and the SQL shown is the SQL that *would* run, policy predicates included.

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

When it is off, the endpoint returns 404 like every other disabled route, and the page shows neither the button nor the shortcut. The introspection document says whether the preview is available, so the explorer offers only what would work.

The same preview is available in code, on any host with a `ScryProcessor`:

```cs
var sql = processor.ToQueryString(request, services);
```


## Introspection

The page reads the schema from `{Route}/introspect` when it loads, behind the same guard. That document, what else reads it, and every field in it are described in [Introspection](introspection.md). The same document can be produced in code with `processor.Describe()`.


## How it works

Compiling and translating happen in the browser. The page fetches the introspection document once, rebuilds from it the same C# the source generator would emit for this server (the enums, one query model per type, and the `ScryQuery` entry point), and compiles that with Roslyn. Each snippet is compiled against those models, run against a capturing client, and translated by the same `ToScryRequest` a generated client calls, so the wire request on screen is exactly what a real client would send. A run sends one request: that wire request, to `QueryEndpoint`, as a URL or a body by the same rule a client uses. *Show SQL* sends it to `{Route}/sql` instead, and a *fetch* link calls the attachment endpoint. Contributor notes on the page's internals are in [`src/Scry.Explorer.Ui/readme.md`](../src/Scry.Explorer.Ui/readme.md).


## Deployment notes

The page is published and embedded as manifest resources inside the `Scry.Server.Explorer` assembly, so the package is self-contained: no static web assets manifest, no extra files to deploy, and nothing to configure beyond the route.

Every asset is served with an `ETag` from its content hash and `Cache-Control: no-cache`, so a browser revalidates it on each visit. An unchanged asset gets a 304, so the Roslyn bundle is not downloaded again. After an upgrade the browser gets the new bytes, instead of a cached copy that fails the boot manifest's integrity check.

**Assets are embedded compressed with Brotli.** They come to 20 MB, and to 69 MB decompressed. A browser that accepts Brotli is sent them as they are embedded, and any other client is sent them decompressed. Browsers accept Brotli over HTTPS, and most accept it from `localhost`. Over plain HTTP from another machine they do not, so the first visit to an explorer opened that way downloads the larger size. To avoid that, serve it over HTTPS, or add ASP.NET Core's response compression to the host: it compresses the decompressed assets for a browser that accepts gzip, and leaves the Brotli ones as they are.

**[NodaTime](nodatime.md) is downloaded only where it is used.** A query over a model with a NodaTime member is compiled against NodaTime, which is 166 KB more. The page asks for it once the server has described such a member, and never otherwise.

An explorer that cannot start says why on its loading screen, with a link that opens a new issue on Scry's GitHub repository. The issue is filled in with the error, the explorer's version and the browser, and leaves out the server's address. Nothing is sent to GitHub until the link is followed, and nothing is filed until the issue is submitted.

The page is served with a `Content-Security-Policy`. Only the page carries it, and it also covers the assets the page loads. Every source it allows is the explorer's own origin, plus only what the page cannot run without:

- `'wasm-unsafe-eval'` for the .NET runtime.
- Inline styles and `blob:` workers for Monaco.
- The page's own two inline scripts, allowed by hash. The page is built once per mapping, so the hashes match the page as served and every revalidation can still be a 304.
- `connect-src` is the origin alone, unless `QueryEndpoint` names another origin, which is then added.
- `frame-ancestors 'self'` stops another origin from showing the page in a frame.

The explorer sets the header rather than appending to it, so it replaces a policy set earlier in the app's own pipeline. A policy added *after* it, by a reverse proxy for example, is a second `Content-Security-Policy` header, and a browser enforces both. The effective policy is their intersection, so a second policy that does not list the page's script hashes stops the explorer from booting, however permissive the explorer's own policy is.

The explorer reveals the complete queryable schema, so leaving it mapped in production publishes that schema to anyone who passes the guard. The Development-only default is deliberate. On a server that enforces a list of [trusted queries](trusted-queries.md#where-it-is-checked), the explorer opens and every query written in it is refused, since nothing in a request says it came from the explorer. The [SQL preview](#sql-preview) reveals more than the schema does, and keeps a Development-only default of its own even when the explorer itself is opened up.
