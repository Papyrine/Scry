# Client usage

A model changes, and clients built against the old one are still deployed. Scry tells each of those clients at run time that it is [stale](schema-versioning.md). Client usage tells the team that changes the model, before the change ships:

- which client versions it breaks, and with what message;
- which of them it leaves working on an answer they may misread;
- which `[PreviousNames]` and `[Obsolete]` members nothing asks for any more, and so can go.

A server records what each client version sends, with every value taken out. A test then checks that record against the model as it now is, through the same validator a request goes through. Nothing is executed and no database is opened.

A client version is a [schema stamp](wire-format.md#schema-stamp). Every generated client sends one already, so nothing is added to a client or to the wire.


## From a test suite

An application's own tests send most of what its clients do, so their server is a good first source. This takes three steps.

**Record.** Each server the suite starts is given the same store, and the label of the release being built:

<!-- snippet: clientUsageTestServer -->
<a id='snippet-clientUsageTestServer'></a>
```cs
options.UseClientUsage(store, _ => _.Release = "2027.1");
```
<sup><a href='/IntegrationTests/ClientUsageTests.cs#L303-L305' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientUsageTestServer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**Export.** Once every test has run, the store is written to a file that is committed beside the code, such as `contracts/usage.json`:

<!-- snippet: usageStoreExport -->
<a id='snippet-usageStoreExport'></a>
```cs
/// <summary>
/// Writes what a test run sent into the file at <paramref name="path"/>. It takes the place of what
/// the file held for the same releases, and every other release in the file is left as it was.
/// </summary>
/// <remarks>
/// Days and counts are left out. They would say when the tests ran, and change the file each time
/// they did. For a run of the whole suite: a run of some of its tests would take the place of
/// everything the rest of them send.
/// </remarks>
public void Export(string path)
```
<sup><a href='/src/Scry.Server/ScryMemoryUsageStore.cs#L79-L90' title='Snippet source file'>snippet source</a> | <a href='#snippet-usageStoreExport' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**Check.** A test reads the file and compares the report with the one last reviewed. The processor comes from the server's services:

<!-- snippet: clientCheckTest -->
<a id='snippet-clientCheckTest'></a>
```cs
var report = processor.CheckClients(ScryClientUsage.Load(path));

await Verify(report.ToString());
```
<sup><a href='/src/Scry.Tests/ClientCheckTests.cs#L95-L99' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientCheckTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The file holds every release, each with the server's [description](introspection.md) of its model. `Release` decides which of them a run replaces, so raising it after shipping is what keeps the release before. A release is dropped by deleting its entry from the file, once its clients are out of support.

The same content is always the same bytes, with a line for each query, condition and member. So a change to what a client sends is a readable difference in a review, and no change is no difference.

This file says what clients were *seen* to send, and [trusted queries](trusted-queries.md#not-from-the-whole-suite-and-not-from-production) have a file of their own, which says what a server may be asked. They are not the same list, and neither is read in place of the other.


## The report

`ToString` gives the report as text. It is the same for the same file and model, and holds no days or counts:

<!-- snippet: ClientCheckTests.EveryClientStillWorks.verified.txt -->
<a id='snippet-ClientCheckTests.EveryClientStillWorks.verified.txt'></a>
```txt
clients
  2026.4
breaks
  2026.4
    Employee: Property 'Nickname' is not allow-listed on 'Employee'.
risks
in use
  2026.4
    Employee.FullName, a previous name of Name
not in use
  DepartmentHeadcount.Headcount, marked obsolete
  Issue, a previous name of Ticket
  RegionSummary, marked obsolete
  RenameShift, marked obsolete
  SalesRegion, a previous name of Region
  ShutShift, a previous name of CloseShift
  Status.Freelancer, a previous name of Contractor
```
<sup><a href='/src/Scry.Tests/ClientCheckTests.EveryClientStillWorks.verified.txt#L1-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-ClientCheckTests.EveryClientStillWorks.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Accepting a difference in this text is how a break is agreed to. A suite that should fail on any break can assert that `report.Breaks` is empty. Each break also carries what was sent, in `Sent`.

| Section | What it lists |
| --- | --- |
| `clients` | The client versions checked. One marked incomplete sent something that was not kept, because [a limit](#limits) had been reached. |
| `breaks` | What the server would refuse, with the message it would give. |
| `risks` | What the server would answer, and the client may misread. |
| `in use` | Previous names, and things marked `[Obsolete]`, that the client still asks for. |
| `not in use` | Those that no client was seen to ask for. Left empty where a client is incomplete, since it is then not known. |


### Breaks

Each query goes through the validator, and again with each of its filters put back. That finds a source or a member that is gone, and anything else this host or this version of Scry no longer takes, such as `IgnoreQueryFilters()` on a server that stopped allowing it. It also finds [a limit that was tightened](schema-versioning.md#tightening-a-limit), which no stamp shows: the most rows asked for, the longest `Contains` and the largest expression are kept as numbers, and held to `MaxPageSize`, `MaxInValues` and `MaxExpressionNodes`. It cannot find what [`MaxListRows`](server.md#rows-in-a-list) would refuse, since how many rows a query returns depends on the data.

A command breaks where its name or a property it sends is gone, where a property it does not send has become `required` (or is a file that can no longer be left out), or where the host no longer serves it. An attachment fetch breaks where its source or member is gone.


### Risks

A member that the client reads is looked up in the client's description and in today's:

| Change | Reported |
| --- | --- |
| Its type is different. | Always. This includes [the retypes that give no other signal](schema-versioning.md#changing-a-scalars-representation), such as an `int` that became a `string`. |
| It is [masked](masking.md), and the client was generated without knowing. | Where its type does not say it can be null: a string, a `byte[]`, or a row reached through a navigation. |
| It is an enum, and a value was removed or renumbered. | Always. An equality written in C# sends the enum's number, so a renumbered value filters for another one. |
| It is an enum, and a value was added. | Where the member is returned. A client cannot read a value it has no name for. |
| It is a property of a command's payload or result, and its type is different. | Always. |
| It is [a file](commands.md#files) a command carries, and may be less than it could: a smaller size, or fewer content types. | Always. No stamp shows it, and a client refuses a file by the limits it was generated with. |
| It is a property of a command's result, and it is gone. | Always. |

A risk is not graded further. Whether an `int` that became a `long` matters depends on the values, which the check does not know.


### What can be taken away

A previous name of a source, a member or a command is in use where a client asked by it. A query that reads the `Can…` or `WhyNot…` member of a command asks by the command's name too. Two kinds of name cannot be seen in what was sent, so each is taken to be in use where the client was generated with it:

- **An enum value**, since no value is kept. It counts only where the client also reads a member of that enum.
- **A capability**, since a client reads one document that lists them all.

Anything marked `[Obsolete]` is in use where a client asks for it under any name.


### Choosing a window

A record that is dated, as a running server's is, can be checked from a day on:

<!-- snippet: checkClients -->
<a id='snippet-checkClients'></a>
```cs
/// <summary>
/// Checks what client versions have sent against this server's model and options: what it would
/// refuse, what it would answer that a client may misread, and which previous names are still asked
/// for.
/// </summary>
/// <param name="usage">What they sent.</param>
/// <param name="since">
/// Leaves out what was last sent before this day. What has no day, such as what a test run
/// exported, is never left out. Null to check all of it.
/// </param>
/// <remarks>
/// Nothing is run and no database is opened: a query is put through the validator and no further.
/// </remarks>
public ScryClientReport CheckClients(ScryClientUsage usage, Date? since = null)
```
<sup><a href='/src/Scry.Server/ScryProcessor.ClientUsage.cs#L5-L20' title='Snippet source file'>snippet source</a> | <a href='#snippet-checkClients' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A web application that prompts for a reload might look back two weeks, and a desktop application a year.


## On a running server

Tests send what somebody thought to test. A running server is sent the rest, such as a combination of filters that no test has.

<!-- snippet: scryOptionsClientUsage -->
<a id='snippet-scryOptionsClientUsage'></a>
```cs
/// <summary>
/// Records what each client version sends: every query, command and attachment fetch answered, with
/// its values taken out. <see cref="ScryProcessor.CheckClients"/> then says which of those clients a
/// changed model would break. Kept in this process's memory: see the overloads for another store.
/// </summary>
/// <remarks>
/// <para>
/// A client version is a schema stamp, which every generated client sends already. What is kept of a
/// request is its names and its structure: never a value, and never who asked.
/// </para>
/// <para>
/// It refuses nothing, and a failure to record never fails a request.
/// </para>
/// </remarks>
public void UseClientUsage(Action<ScryClientUsageOptions>? configure = null) =>
    Usage(configure);

/// <summary>The same, kept in <paramref name="store"/>.</summary>
public void UseClientUsage(IScryUsageStore store, Action<ScryClientUsageOptions>? configure = null) =>
    Usage(configure).Store = store;

/// <summary>The same, for a store built from the host's services: a connection, a path from configuration.</summary>
public void UseClientUsage(Func<IServiceProvider, IScryUsageStore> factory, Action<ScryClientUsageOptions>? configure = null) =>
    Usage(configure).StoreFactory = factory;
```
<sup><a href='/src/Scry.Server/ScryOptions.cs#L524-L549' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsClientUsage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Recorded are the requests the server answered, over every transport: queries, each entry of a [batch](batching.md), [streams](querying.md#streaming-rows), [live queries](live-queries.md), [commands](commands.md) and [attachment](attachments.md) fetches. Each has the day it was first sent, the day it was last sent, and a count. Some things are left out or are not exact:

| | |
| --- | --- |
| A refused request | Not recorded. It is a mistake or a probe, and the [audit trail](observability.md#the-audit-hook) has it. |
| A request with no stamp | Not recorded. It was written by hand or by an agent, and is not a deployed client. |
| A stamp that no server writing to the store has served | Counted in [the metric](#who-is-still-out-there) as `(unknown)`, and nothing more. |
| A live query | Each run moves the last day, and not the count. |
| A `304` | Not seen, since it is answered before the query is read. A query is answered in full after each change to the data, so the last day falls behind only while nothing is written. |
| The [explorer](explorer.md) | Recorded as the current version, since its requests carry the server's own stamp. |

With no store given, the record is in the process's memory, and is lost when the process ends.


### In SQL Server

The `Scry.Server.Usage.SqlServer` package keeps the record in a database that every node of a deployment writes to:

<!-- snippet: clientUsageSqlServer -->
<a id='snippet-clientUsageSqlServer'></a>
```cs
options.UseSqlServerClientUsage(
    connectionString,
    _ => _.Schema = "usage",
    _ => _.Release = "2027.1");
```
<sup><a href='/IntegrationTests/ClientUsageTests.cs#L99-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientUsageSqlServer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

| Setting | Default | |
| --- | --- | --- |
| `Schema` | `scry` | The schema of its three tables, `UsageClients`, `UsageShapes` and `UsageConditions`. |
| `CreateTables` | `true` | Whether the server creates them when it first writes. With it off, a migration runs the statements in the store's `Script` property, or calls `EnsureCreatedAsync`. |
| `CommandTimeout` | One minute | How long one statement may take. No request waits on any of them. |

It is written to in the background, every `WriteInterval` and as the host stops. Nodes write one at a time, under an application lock, and in any order. A failure is counted in [a metric](observability.md#client-usage), and what was not written is kept for the next time. A process that is killed loses what it had not written, which is five minutes of requests by default.

The tables belong in a database of their own, or in one that no [freshness source](caching.md#the-freshness-source) watches. Delta reads the position of the whole database, so a write to the application's own would cost every client its next `304`. A server that nobody is asking anything of writes as it starts, and after that once a day, so a database that pauses when it is idle still does.

To remove a client version that is out of support, delete its row from `UsageClients`. Its queries go with it.


### Getting it out

<!-- snippet: mapClientUsage -->
<a id='snippet-mapClientUsage'></a>
```cs
/// <summary>
/// Maps a <c>GET</c> at <paramref name="pattern"/> that answers with everything the usage store
/// holds, as the file <see cref="ScryClientUsage.Load"/> reads: what client versions have sent a
/// running server, for a test to check a changed model against. Where
/// <see cref="ScryOptions.ClientUsage"/> is off it maps nothing.
/// </summary>
/// <remarks>
/// The file describes the model, and nothing here asks who is calling. So authorization goes on what
/// this returns. What this server has recorded is written to the store first. What another node has
/// is there from the last time it wrote.
/// </remarks>
public static IEndpointConventionBuilder MapScryClientUsage(this IEndpointRouteBuilder endpoints, [Syntax("Route")] string pattern)
```
<sup><a href='/src/Scry.Server/ScryServiceExtensions.ClientUsage.cs#L5-L18' title='Snippet source file'>snippet source</a> | <a href='#snippet-mapClientUsage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The file holds the server's model and what its clients ask for, so it goes behind a guard:

```cs
app.MapScryClientUsage("/ops/client-usage").RequireAuthorization("Operations");
```

It has the format of a test run's file, with the days and counts. A server whose record is in memory answers with what it was sent itself. `Save(path)` writes the same file from code, on what the store's `Read` returns.


### With a test run's file

The two sources see different things. Tests cover the screen that nobody opened this year, and a running server covers the filter that no test thought of. Each is a file of its own, because a test run replaces everything its file has for the release being built. Both are then checked as one:

<!-- snippet: clientUsageTwoFiles -->
<a id='snippet-clientUsageTwoFiles'></a>
```cs
var usage = ScryClientUsage.Load(fromTests, fromProduction);

var report = processor.CheckClients(usage, since: new(2026, 12, 1));
```
<sup><a href='/src/Scry.Tests/ClientUsageTests.cs#L863-L867' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientUsageTwoFiles' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Load` takes any number of files:

<!-- snippet: clientUsageLoad -->
<a id='snippet-clientUsageLoad'></a>
```cs
/// <summary>
/// Reads the file that <see cref="Save"/>, <see cref="ScryMemoryUsageStore.Export"/> or
/// <see cref="ScryServiceExtensions.MapScryClientUsage"/> wrote, and any others, as one: what a test
/// run exported, and what a running server did.
/// </summary>
/// <remarks>
/// A client version that is in several of them is one client, which sent what each of them says.
/// What one of them has no day for, such as anything a test sends, has none here either, so that no
/// window leaves it out.
/// </remarks>
/// <exception cref="InvalidDataException">
/// A file is not one, or a later version wrote it. A list of trusted queries is not one.
/// </exception>
public static ScryClientUsage Load(string path, params string[] others)
```
<sup><a href='/src/Scry.Server/ScryClientUsage.cs#L18-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientUsageLoad' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

So a window applies to what only the running server saw, and never leaves out what a test sends. A file from production changes each time it is fetched, because its days and counts do. So it is fetched and committed now and then, such as before a release, and not by every build.


### Who is still out there

`scry.server.usage.requests` counts requests by the release that sent them: the figure to watch for the last client of an old one. [Observability](observability.md#client-usage) has its tags.

It says that a release is still in use, and the record says what that release uses. An obsolete member can go before its release does, once the report no longer has it in use.


### Another store

<!-- snippet: usageStoreInterface -->
<a id='snippet-usageStoreInterface'></a>
```cs
public interface IScryUsageStore
{
    /// <summary>
    /// Keeps a server's description of itself under its stamp, with the label it was served under, and
    /// returns the stamp of every description kept with its label. A stamp already kept stays as it is.
    /// </summary>
    Task<IReadOnlyDictionary<string, string?>> SaveDescription(ScryIntrospection description, string? release, Cancel cancel);

    /// <summary>
    /// Adds to what is kept: the earliest first day, the latest last day, the largest numbers and the
    /// sum of the counts, so that nodes can write in any order. Then forgets what is older than
    /// <see cref="ScryUsageLimits.KeepFrom"/>. There is one entry to a stamp and one shape to a query,
    /// and an entry whose stamp is not kept is left out.
    /// </summary>
    Task Merge(IReadOnlyList<ScryUsageEntries> entries, ScryUsageLimits limits, Cancel cancel);

    /// <summary>Everything kept.</summary>
    Task<ScryClientUsage> Read(Cancel cancel);
}
```
<sup><a href='/src/Scry.Server/IScryUsageStore.cs#L12-L32' title='Snippet source file'>snippet source</a> | <a href='#snippet-usageStoreInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A store is given to `UseClientUsage`, and is called as the SQL Server one is: in the background, and never while a request waits.


### Limits

A client is hostile, and can send any query the allow-list permits. So what is kept of one client version is bounded, on `ScryClientUsageOptions`:

| Option | Default | |
| --- | --- | --- |
| `MaxShapes` | 2,000 | Queries, commands and attachments kept of one client version. |
| `MaxConditions` | 200 | Filters kept of one query. |
| `MaxEntryLength` | 16 KB | The longest one of either. |
| `MaxClientLength` | 8 MB | Everything kept of one client version. |
| `Retention` | 400 days | How long something is kept after it was last sent, so that a yearly report is still there a year later. |

Past any of the first four, what is new is dropped and the client version is marked incomplete. The report repeats the mark, so that a missing query is not read as an unused one.


## What is kept

A recorded query is a `QueryRequest` that has lost its values:

| In the request | What is kept |
| --- | --- |
| A constant | Its type. A `null` stays, since it holds nothing. |
| The values of a `Contains` | One, without its value, and how many there were. |
| `Take` and a page's size | That there was one, and the largest. |
| `Skip` | That there was one. |
| A paging cursor | Nothing. A later page is the same query as the first. |
| A `string.Join` separator | That there was one. |

Each `Where` is lifted out of the query and split at its `&&`. The query that is left is kept once, and each filter is kept beside it, with the place it came from. A page with ten optional filters is then one query with ten filters, and not the thousand queries its visitors can make of it. The predicate of a terminal, such as `FirstAsync(_ => _.Id == id)`, stays in the query.

A command is kept as its name and the names of the properties sent, a [file](commands.md#files) among them by its property's name alone. An attachment is kept as its source, its member and the names of its keys.


## What it does not say

- **That a query nobody sent does not exist.** It reports what was sent while it was recording.
- **That the answer is right.** A member with the same name and type and a new meaning looks the same. So does [a retired name that was reused](schema-versioning.md#reusing-a-retired-name-for-something-else).
- **That EF Core can translate the query.** The validator runs and the database does not. A test that replays whole requests finds more there, and the [showcase](../showcase/docs/contracts.md#the-gate) has both.
- **That several filters together are within a limit.** Each is put back by itself, so a limit on a whole query, such as `MaxCorrelatedSubqueries`, is held to one filter at a time.
- **That a command still passes validation.** A property that became `[Required]` is not in a description.
- **That a string can now be null.** A description does not say whether a string is nullable, apart from a masked one.


## Security

- **No values.** They are taken out before a record outlives its request, for every member and not only for those marked `[Sensitive]`.
- **No caller.** Nothing says who asked. The [disclosure audit](disclosure-audit.md) is the record for that.
- **Some names are the client's.** A projection names its own results, so text of a client's choosing can reach the file, within the limits. The report prints the model's names and not these, except that the message of a break quotes the name that was asked for. Anything that reads the file treats it as untrusted.
- **The stamp is a claim.** A caller can send any known stamp with any query the allow-list permits, and so make a name look used. That can hold up a removal. It cannot hide a break unless it fills a limit, and that marks the client incomplete. So the report is evidence for a person, and not a gate that decides alone.
- **The file describes the model.** It holds what [introspection](introspection.md) would answer, and belongs where the code is. `MapScryClientUsage` asks nothing of who is calling, so the host has to.
