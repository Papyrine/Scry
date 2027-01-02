# Trusted queries

A Scry server answers any query the [allow-list](annotations.md) and the [limits](server.md#limits) permit, whoever wrote it. An application asks a few dozen. With trusted queries on, the server answers those and refuses every other.

It is off by default. Turning it on changes nothing in a client and nothing on the wire: a client sends its whole query, as it always has, and the server looks up what is left of it once its values are taken out.

It narrows what may be *asked*. It does not decide who may ask, or which rows they are sent: [what it protects](#what-it-protects-and-what-it-does-not) says where that ends.


## Making the list

The list is a file, committed beside the code. A test writes it, by asking everything the client asks of a server that [records what it is sent](client-usage.md):

<!-- snippet: trustedQueriesExport -->
<a id='snippet-trustedQueriesExport'></a>
```cs
// Asks everything the client asks, through the client itself, of a server that refuses nothing and
// records into a store of this test's own. A query that was added or changed fails it once, and
// leaves the list to be reviewed and committed.
[Test]
public async Task TheListIsWhatTheClientAsks()
{
    var store = new ScryMemoryUsageStore();
    await using var server = await Start(_ => _.UseClientUsage(store, usage => usage.Release = "2027.1"));

    await AskEverything(server.Client);

    var changes = store.ExportTrusted(List());
    await Assert.That(changes).IsEmpty();
}
```
<sup><a href='/IntegrationTests/TrustedQueryTests.cs#L29-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-trustedQueriesExport' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`ExportTrusted` returns what changed, and nothing where the file already said the same. So the first run after a query changes fails, says what was added and what was taken away, and leaves the new file in place. The next run passes. What remains is a change to a committed file, which is reviewed with the code that caused it. A build server has only the first run, so a file nobody committed fails the build.

The test asks by calling the client's own queries:

<!-- snippet: trustedQueriesAsked -->
<a id='snippet-trustedQueriesAsked'></a>
```cs
// Each query the client has, asked once, with every filter of it that is optional. The queries are
// the client's own: one written here for the test would be let in with them.
static async Task AskEverything(ScryClient client)
{
    await Queries.Names(client, search: "a").ToListAsync();
    await Queries.Departments(client).CountAsync();
    await foreach (var _ in Queries.Holidays(client).ToAsyncEnumerable())
    {
    }

    await foreach (var _ in Queries.Orders(client, region: "North").LiveCount())
    {
        break;
    }
}
```
<sup><a href='/IntegrationTests/TrustedQueryTests.cs#L46-L62' title='Snippet source file'>snippet source</a> | <a href='#snippet-trustedQueriesAsked' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

- **Each optional filter needs a value, once.** Filters are looked up one at a time, so combinations of them need nothing. A filter recorded only while it was empty is [refused once it is used](#null).
- **Each ordering needs using, once**, and with none of the filters. A grid with five sortable columns and eight filters is thirteen calls, and not forty-five.
- **Each way of ending a query is its own.** A page, a count, a list and a single row are four queries, and so are `FirstOrDefaultAsync` and `SingleOrDefaultAsync`.


### Not from the whole suite, and not from production

A query is on the list because a test sent it and a person read the change. It is never there because a server was sent it.

- **A whole suite asks too much.** Tests write queries of their own, such as one that counts the customers whose bank account starts with given letters, to prove that a mask holds. On the list, it would be answered to anybody that mask lets through, a letter at a time.
- **A running server was asked by everybody.** What a hostile caller sent in the week it was recorded would be answered to that caller for good.

So the list and [client usage's file](client-usage.md#from-a-test-suite) are two files. This one says at its top that it is a list of trusted queries, and only `ExportTrusted` writes that. Anything else is refused at startup, a production export renamed into place included. What a [database](client-usage.md#in-sql-server) recorded does not pass through a `ScryMemoryUsageStore` either: `ExportTrusted` refuses a store that was given what another one holds.


### A client in TypeScript

The list is of requests, and the [TypeScript client](typescript.md) writes the same request for the same query. Its queries reach a list in one of two ways: its tests are run against a server that records, or the requests its tests snapshot are added to a `ScryMemoryUsageStore` by a .NET test. The showcase's portal takes [the second](../showcase/docs/contracts.md#a-server-that-answers-nothing-else).


## Turning it on

<!-- snippet: trustedQueriesSetUp -->
<a id='snippet-trustedQueriesSetUp'></a>
```cs
options.UseTrustedQueries(
    _ =>
    {
        _.Load(Path.Combine(builder.Environment.ContentRootPath, "trusted-queries.json"));
        _.ReportOnly = builder.Environment.IsDevelopment();
    });
```
<sup><a href='/IntegrationTests/TrustedQueryTests.cs#L396-L403' title='Snippet source file'>snippet source</a> | <a href='#snippet-trustedQueriesSetUp' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Load` is called once for each client that has a file of its own, and a query on any of them is answered. The file has to be deployed with the server. A path that is not a full one is taken from the process's working folder, so the example starts at the application's own.

Enforcing is what the method does, and `ReportOnly` is what has to be asked for. A setting left out is then a refusal, and not a hole.

The list is read once, as the server starts. The server does not start where the file is missing, cannot be read, holds no query, is not a list of trusted queries, or holds a release that was recorded with something left out. Each would otherwise refuse a real client.


### Reporting before refusing

With `ReportOnly` set, a query that is not on the list is answered as before, and is reported in three places:

| Where | What |
| --- | --- |
| The [audit entry](observability.md#the-audit-hook) | `Unlisted` is `Reported`, or `Refused` once the list is enforced. `UnlistedReason` says whether it is the query's shape that is unknown or some of its filters, and which. |
| The [duration metric](observability.md#metrics) | `scry.unlisted`, `reported` or `refused`. Absent for a query on the list, so existing series do not change. |
| The [activity](observability.md#traces) | The same tag. |

Scry keeps no log of its own. An auditor of the host's that writes one is a few lines:

<!-- snippet: brindleUnlistedLog -->
<a id='snippet-brindleUnlistedLog'></a>
```cs
sealed partial class UnlistedLog(ILogger<UnlistedLog> log) :
    IScryAuditor
{
    public void Record(ScryAuditEntry entry)
    {
        if (entry.Unlisted is not { } unlisted)
        {
            return;
        }

        Unlisted(log, entry.Request?.Root, unlisted, entry.UnlistedReason);
    }

    [LoggerMessage(LogLevel.Warning, "A query on {Root} is not a trusted query ({Outcome}): {Reason}")]
    static partial void Unlisted(ILogger log, string? root, ScryUnlistedOutcome outcome, string? reason);
}
```
<sup><a href='/showcase/Brindle.Server/UnlistedLog.cs#L10-L27' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleUnlistedLog' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An application already deployed is moved over in four steps:

1. Write the test, and commit the file.
2. Deploy with `ReportOnly` set, and watch for `scry.unlisted`.
3. Add what was missing to the test, and release again.
4. Take `ReportOnly` off, once nothing has been reported for long enough to cover the screens that are seldom opened.

A reported query may be a screen that no test opened, or somebody writing queries of their own. Who asked, and how often, is what tells them apart, and the audit entry has both.

Set in Development, `ReportOnly` also has a new query answered the first time it is run. What then stops a forgotten one from shipping is a suite that drives the application with the list enforced. The showcase runs [its browser tests](../showcase/docs/contracts.md#a-server-that-answers-nothing-else) that way.


## What is the same query

One rule decides it: two requests written by one line of the client's code are one query, whatever data it ran with.

A query is looked up in two parts. Its **shape** is the request with its values gone and each `Where` lifted out. Its **conditions** are those filters, split at their `&&`. The shape has to be on the list, and so does each condition, under that shape.

| In the request | How it is matched |
| --- | --- |
| The order of the filters, and how many of them there are | Ignored. A listed query may be sent with any of its filters left out, or with one of them several times, as a search box that splits its text sends it. |
| Where a filter stands among the operators | Kept. A filter after a `Take` asks something else. Orderings are not counted. |
| A value | Ignored, and so is its type. |
| `null` | [One way](#null). |
| The values of a `Contains` | Ignored, and so is how many. An empty set and a full one are one query. |
| `Take`, `Skip` | That there was one, and not of how many. |
| A page's size, and its cursor | Ignored. A later page is the same query as the first, whichever way it goes. |
| The separator of a `string.Join` | Ignored. |
| The members returned, and the names they are given | Kept. |
| The ordering | Kept. Queries that differ only in how they are ordered share their filters, so a filter recorded under one ordering is known under the rest. |
| The terminal | Kept. |
| The [stamp](wire-format.md#schema-stamp) | Ignored. It is the caller's to write, so narrowing by it would keep nobody out. |

Each row is a case of [a test](/src/Scry.Tests/TrustedQueryTests.cs), both ways.

A `Select` left out is sent as the members the model has, so a member added to the model changes the query. That arrives with the client's next build, whose test records it.


### Null

A filter recorded with a value is also known with a `null`, which is what an optional value sends on the day it is empty. The reverse is not so. `_.Reserve != null` asks whether there is a reserve, and with a value in place of the `null` it asks whether the reserve is that value.


## Releases

The file has a section for each release, named by client usage's `Release`. A test run writes its own section and leaves the others as they are, and every section counts together: a server answers each release its list has.

- **Keeping a release** is raising `Release` once it has shipped, so that the next change goes into a section of its own. Left as it was, the next run takes away what a deployed client still asks. What `ExportTrusted` returns lists everything taken away, and that is the line to question in a review.
- **Dropping a release** is deleting its section. [Client usage](client-usage.md#who-is-still-out-there) on the running server says when nobody is sending it any more. Once the section is gone the release's queries are refused, so what is left of it shows in the count of requests and no longer in the file.

A list has to reach every node before the client that needs it does, which is the order a change to the model is deployed in already.


## The refusal

| | |
| --- | --- |
| Status | `400` |
| [Code](wire-format.md#the-error-body) | `UnlistedQuery` |
| Message | `This server answers only the queries its clients were built with, and this is not one of them.` |

The message is the same in every environment. Which part of a query was unknown would let a caller find the list a piece at a time, so only the audit entry says.

Where the client was generated against another model, the code is `StaleClient` and the message says so, [as for any refusal](schema-versioning.md). A client whose release was dropped from the list is then told what to do about it.

Both clients throw their request exception with the code. In a [batch](batching.md) only that entry fails. A [live query](live-queries.md) ends, and is not asked again. A client released before the code existed reads it as `Unknown` and goes by the status, with one exception: over the [SignalR hub](live-queries.md#over-signalr-instead-of-http) there is no status to go by, so a live query held by such a client is asked again, at most every 30 seconds, until the list has it.


## Where it is checked

Every query is looked up in one place, whatever brought it: each `GET`, `POST` and `QUERY`, each entry of a batch, a [stream](querying.md#streaming-rows) before its first row, each run of a live query and not only its first, everything over the hub, the [explorer's](explorer.md) SQL preview, and the host's own code calling `ScryProcessor`. It comes after the counts that bound a request's size, and before the validator, so a refused query learns nothing from the validator's messages.

| With | What changes |
| --- | --- |
| [Caching](caching.md) | A `304` is given before a query is read. So the list is [part of the tag](caching.md#what-identifies-a-response), and changing it, or enforcing it for the first time, costs each client one full answer. |
| [Commands](commands.md) | Nothing. Each is one of a fixed set of names, with a policy of its own. |
| [Attachments](attachments.md) | Nothing. A fetch names a member the model marks, and a policy is required for each. |
| [MCP](mcp.md) | An agent writes its own queries, and none of them is on a list. So `MapScryMcp` refuses to start while the list is enforced. With `ReportOnly` set, agents are answered and reported. |
| The [explorer](explorer.md) | The same is true of a person in the explorer, which is mapped in Development only unless the host says otherwise. Where the list is enforced, a query written there is refused and the explorer shows why. |
| [Client usage](client-usage.md) | Nothing. A refused query is [counted](observability.md#client-usage) under the release that sent it, and only what was answered is kept. |

An application that wants agents, or analysts in the explorer, on the server its own clients use cannot enforce the list there yet. A policy that says who may ask what is not on the list is [designed and not built](../design/trusted-queries.md#people-and-agents).


## What it protects, and what it does not

| On the list | Left to the caller |
| --- | --- |
| The source, and every source it is joined or combined with | Every value, a literal in the client's code included |
| The members each filter, ordering and projection reads | Which of the known filters are sent, in what order, and how often |
| The names and order of what is returned | How many rows, up to the server's limits |
| The terminal | How many values a `Contains` holds, up to the server's limit |
| Whether the model's [query filters](query-filters.md) are lifted | The cursor, which is [sealed already](paging.md) |

**A filter in the client is not authorization.** `Where(_ => _.TenantId == tenant)` can be left out, or sent with another tenant. That was true before the list and is true after it. Which rows a caller may have is a [row policy's](policies.md) to say, or the model's own query filter.

**A value can still be guessed.** Where the client filters on a member, a caller can work out its values by asking again and again, even if no listed query returns it. A member that no client reads or filters on is out of reach.

**A listed query can still be sent too often**, or with the value that makes it slowest. Rate limits and a command timeout stay [the host's](security.md#left-to-the-host).

**A listed query is not one that is allowed.** It meets the allow-list, the limits, the policies and the masks as it did before. The list can refuse what they would have answered, and never the reverse.
