# Query filters

An EF Core [query filter](https://learn.microsoft.com/ef/core/querying/filters) hides rows from every query of its type: soft-deleted rows, archived ones. A Scry query applies the model's filters, as any EF query does. Where the host allows it, a query can ask to read what they hide with `IgnoreQueryFilters()`, as an EF query does, and a command that restores a row can find it past them.


## Reading what a filter hides

The filters are the model's:

<!-- snippet: queryFilters -->
<a id='snippet-queryFilters'></a>
```cs
builder.Entity<Notice>()
    .HasQueryFilter(_ => !_.Deleted);
builder.Entity<Board>()
    .HasQueryFilter("Archive", _ => !_.Archived)
    .HasQueryFilter("Privacy", _ => !_.Private);
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1353-L1359' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryFilters' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A query asks for what they hide as well as the rest:

<!-- snippet: ignoreQueryFiltersUsage -->
<a id='snippet-ignoreQueryFiltersUsage'></a>
```cs
var notices = await Notices(liftingAll, context)
    .IgnoreQueryFilters()
    .Where(_ => _.Deleted)
    .Select(_ => new {_.Title})
    .ToListAsync();
```
<sup><a href='/src/Scry.Tests/QueryFilterTests.cs#L79-L85' title='Snippet source file'>snippet source</a> | <a href='#snippet-ignoreQueryFiltersUsage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It applies to the whole query, wherever in the chain it is written, as EF Core's does. Every source the query reads is read past the filters: a navigation reaches a row its own filter hides, a collection counts its hidden elements, and the other side of a join, a set operation or a membership test is read past them too. So it is written once, on the query itself. Written on the inner side of a join, on a set operation's operand, or on the source of a membership test, it is refused when the query is translated.

On the wire it is the `ignoreQueryFilters` operator, which the client always sends first, so two spellings of one query are one request to a cache. The [TypeScript client](typescript.md) writes it with `.ignoreQueryFilters()`.


## Allowing it

A server lifts nothing until its host says so. A query asking a server that lifts nothing is refused, as a 400.

<!-- snippet: allowIgnoringQueryFilters -->
<a id='snippet-allowIgnoringQueryFilters'></a>
```cs
static ScryProcessor liftingAll = ScryProcessor.Create<TestContext>(
    options =>
    {
        options.AddPocoSource(Holiday.Seed());
        options.AllowIgnoringQueryFilters();
    });
```
<sup><a href='/src/Scry.Tests/QueryFilterTests.cs#L29-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-allowIgnoringQueryFilters' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

With names, only those filters are lifted, and the others stay. The type argument is the policy described below:

<!-- snippet: allowIgnoringNamedQueryFilters -->
<a id='snippet-allowIgnoringNamedQueryFilters'></a>
```cs
static ScryProcessor liftingArchive = ScryProcessor.Create<TestContext>(
    options =>
    {
        options.AddPocoSource(Holiday.Seed());
        options.AllowIgnoringQueryFilters<ArchivistPolicy>("Archive");
    });
```
<sup><a href='/src/Scry.Tests/QueryFilterTests.cs#L38-L45' title='Snippet source file'>snippet source</a> | <a href='#snippet-allowIgnoringNamedQueryFilters' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Naming none lifts every filter, the unnamed ones included, and an unnamed filter is lifted only that way. So name the filters to lift wherever the model has one that decides who may read a row, such as a filter scoping rows to a tenant. Naming none is only for a model whose filters are all about rows being deleted or archived.

A name that no entity type of the context declares is refused at startup. EF lifts a name that no filter has without complaint, so a misspelt name would lift nothing, and every query asking for the hidden rows would be answered without them.

A policy decides which callers may lift the filters:

<!-- snippet: queryFilterPolicyInterface -->
<a id='snippet-queryFilterPolicyInterface'></a>
```cs
public interface IQueryFilterPolicy
{
    bool Allow(ScryPolicyContext context);
}
```
<sup><a href='/src/Scry.Server/IQueryFilterPolicy.cs#L15-L20' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryFilterPolicyInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: queryFilterPolicy -->
<a id='snippet-queryFilterPolicy'></a>
```cs
public sealed class ArchivistPolicy :
    IQueryFilterPolicy
{
    public bool Allow(ScryPolicyContext context) =>
        context.Services.GetService<Archivist>()?.Allowed == true;
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L296-L303' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryFilterPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

How the policy is used:

- **It is asked on every query that lifts the filters**, and only on those. With no policy, every caller may lift them.
- **A caller it refuses has the query refused**, as a 403, rather than answered without the hidden rows, which the caller could not tell from there being none.
- **It is built as a [row policy](policies.md#instantiation) is**: taken from the request's services if it is registered there, and constructed otherwise.
- **It decides from the authenticated principal**, never from a header.
- **A [live query](live-queries.md) asks it on every run**, so a grant taken away ends the subscription on its next run.

The server decides a query that asks to lift the filters in this order:

```mermaid
flowchart TD
    Q["A query with ignoreQueryFilters"] --> A{"Does the host<br/>allow lifting?"}
    A -- No --> B[400]
    A -- Yes --> P{"Does a policy refuse<br/>this caller?"}
    P -- Yes --> F[403]
    P -- No --> L["The named filters are lifted,<br/>or every filter where none is named"]
    L --> R["Row policies and masks<br/>still apply"]
    R --> Rows[The rows]
```


## Row policies still apply

A query filter is the model's, and a [row policy](policies.md) is the host's. Lifting the filters lifts only the first: every row policy still narrows the source, every [masked member](masking.md) is still masked, and every command's policy still decides its capability. A query reading past a soft-delete filter reads the deleted rows the caller's policies would have shown it had they not been deleted, and no others.

So where a row must never be read by a client, deleted or not, the rule belongs in a row policy, which nothing a client sends can lift. A query filter is for what an admin screen may ask to see past.


## Restoring a row

A restore acts on a row the filter hides, so its command says to find its row past the filters:

<!-- snippet: restoreCommand -->
<a id='snippet-restoreCommand'></a>
```cs
[Command(typeof(Notice), IgnoreQueryFilters = true)]
public class RestoreNotice
{
    public int Id { get; set; }
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L279-L285' title='Snippet source file'>snippet source</a> | <a href='#snippet-restoreCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Its row is found past the filters the host lets queries lift, and only those: a host lifting `"Archive"` alone finds no row a different filter hides, and returns not found. It is still found through the target's row policies, and decided by the command's own [policy](command-policies.md). The query filter policy is not asked: the command's own policy decides who may send it.

A host serving commands that has such a command and lifts nothing refuses to start. A host with commands off starts normally, so a host that only reads can share the model with one that serves the commands. An untargeted command marked `IgnoreQueryFilters` refuses to start on every host, with commands on or off, since it reads no row for the filters to hide.

The handler's context applies the filters, as every context does, so the handler has to call EF's `IgnoreQueryFilters()` itself to load the row. Scry's method for client queries has the same name, so a file that imports both namespaces calls EF's by its class name:

<!-- snippet: restoreNoticeHandler -->
<a id='snippet-restoreNoticeHandler'></a>
```cs
// Named in full: Scry's IgnoreQueryFilters, for a query a client writes, has the same name.
EntityFrameworkQueryableExtensions
    .IgnoreQueryFilters(data.Notices)
    .Single(_ => _.Id == command.Id)
    .Deleted = false;
```
<sup><a href='/src/Scry.Tests/CommandHost.cs#L218-L224' title='Snippet source file'>snippet source</a> | <a href='#snippet-restoreNoticeHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A command without `IgnoreQueryFilters = true` cannot find a row a filter hides. A query that lifts the filters can still show that row with the command's `Can{Command}` true, and sending the command then returns not found. Where that matters, say which rows the command is for in its policy's `Rows`, as `_ => !_.Deleted`, so the capability reads false on the rows the command cannot reach.


## What lifting changes

- **Caching.** Where a policy decides who may lift the filters, whether a query is answered depends on who asked, and its URL does not say who that was. A server with `QueryFreshness` set needs [`CacheScope`](caching.md#when-cachescope-is-required), and refuses to start without it.
- **The statement.** A filter lifted is absent from the SQL. The [SQL preview](explorer.md) shows the statement as it runs.
- **The disclosure audit.** The [record](disclosure-audit.md) holds what was sent, so the rows a lifted query returned are recorded as any others are.
- **Agents.** An [MCP](mcp.md) agent sends the same operator, and is held to the same allowance and policy.
