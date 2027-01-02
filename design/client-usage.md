# Client usage

**Status: stages 1 and 2 are built, 2 January 2027.** The first is the recorded form, recording, the in-memory store, the file, the check and a benchmark, with the check running in Brindle's tests. The second is recording in production: the SQL Server store, the endpoint that gives its file, and the metric by client version, with Brindle moved onto all three. [Client usage](../docs/client-usage.md) documents it for users. [Stage 3](#stages) is still a proposal.

Where building it showed the design to be wrong or short, the page now says what was built, and [What building it changed](#what-building-it-changed) lists the differences.


## The problem

Scry tells a stale client that it is stale. It does not tell the team, before a release, which clients that release would break:

- **An installed app can stay behind for months.** That a change broke one is learned when its query is refused.
- **Old names are kept or dropped by guesswork.** `[PreviousNames]` entries and `[Obsolete]` members are meant to go [once clients have been updated](../docs/annotations.md#renaming). Nothing says when that is.
- **Some changes give no signal at all.** An equality filter against a member retyped to `string` is answered, with the wrong rows. [Schema versioning](../docs/schema-versioning.md#what-is-not-handled) lists this and others like it.

Brindle answers the first two for itself, with [a folder per release, a replay test and a counter](../showcase/docs/contracts.md). That works, and it is some seven hundred lines that every application would write again. It also replays only what its tests thought to send.

Nitro's answer is a client registry: each client's operations are uploaded when it is published. Scry cannot copy that, because a LINQ query is put together at run time. No build step can list the queries an application will send.


## The design in short

| Topic | Decision |
| --- | --- |
| Source of truth | What servers were sent. Recorded on the server, per client version, where every client and transport meets. |
| Client version | The schema stamp every generated client's request already carries. No wire change, and nothing to add to a client. |
| What is kept | The query with its values removed, and its filters kept apart from the rest. Never a value, and never who asked. |
| The check | A test in the application's own suite, against the real validator. No service, and no access to production from CI. |
| Between the two | A JSON file, written by a test run and committed beside the code. A second from a running server, in the same format, and both are read as one. |
| Standing | Evidence for a person. It refuses nothing at run time, and a failure to record never fails a request. |
| Default | Off. |


## What is kept of a query

A recorded query is still a `QueryRequest`, so the server's own validator can read it. Before it is kept, these are taken out:

| In the request | What is kept |
| --- | --- |
| A constant | Its tag, without its value. `null` stays, since it holds nothing. |
| The values of a `Contains` | One, without its value. |
| `Take`, a page's size, `Skip` | That there was one. |
| A paging cursor | Nothing: a later page is the same query as the first. |
| A `string.Join` separator | An empty one, since the validator refuses a join with none. |
| The stamp | Kept beside the query, not in it. |

Three numbers are kept beside it, each the largest seen: the rows asked for, the values in a `Contains`, and the expression nodes. They are what `MaxPageSize`, `MaxInValues` and `MaxExpressionNodes` are measured against, and `RequestBudget.Measure` already counts the last two.


### Filters are kept apart

A screen with optional filters sends a different query for each combination of them. Brindle's board has four stages and five optional filters, which is 128 queries where a person would say there is one.

So each `Where` is lifted out and split at its top-level `&&`. What is left is the **shape**. Each piece is a **condition**, kept under its shape with the position it was lifted from:

| Brindle's board | Entries |
| --- | --- |
| Whole queries | 128 |
| Shapes, with their conditions | 2 shapes (the archive reads past a query filter), 13 conditions |

Ten optional filters then cost ten entries and not a thousand. A terminal's own predicate, such as `FirstAsync(_ => _.Id == id)`, stays in the shape. So does an `||`, which cannot be split.


### Tried against the corpus

A throwaway test ran this over the 171 requests of `WireShapeTests`, one of which the server refuses:

- All 170 accepted requests were still accepted with their values gone, and each of their 44 conditions was accepted when put back alone.
- One shape needed a rule: a join whose inner side held nothing but a filter is left with an empty `innerOps`, which the validator refuses. The empty list has to be left out. A set operation's other side is the same, though the corpus has no case of it.
- The refused request was still refused, for the same reason.


### Commands and attachments

A command is kept as its name and the names of the properties sent, at the top level of its payload. An attachment is kept as its source, its member and the names of its keys. A fetch carries its keys by position, so their names are those of the server that answered it. Neither keeps a value.


## Recording

```cs
options.UseClientUsage(_ => _.Release = "2027.1");
```

`Release` is a label for people. Several builds can share one stamp, and a stamp keeps the first label it was served under.

- **Where.** In an `IScryAuditor` that Scry registers itself. An auditor is called once per query, with the whole request, on every transport, and once per entry of a batch.
- **Which queries.** Those the server answered: a `Success`, and a stream its reader stopped early, which is `Canceled` with a row count. A refused query is a mistake or a probe, and the audit trail has it already.
- **Which clients.** Those whose stamp the store knows. A server saves its own [description](../docs/introspection.md) under its stamp when it starts, so every version served since this was turned on is known. A request with no stamp, from an agent or written by hand, is not a deployed client. An unknown stamp is counted and nothing more.
- **When it is written.** Entries gather in memory and are merged into the store every few minutes, and when the host stops. A crash loses those minutes. A server with nothing to merge leaves the store alone, but for once a day to forget what is too old, so that a database that pauses when it is idle can. The in-memory store is the exception: it is written to as each request is answered, so that a test can read it at once.
- **Never in the way.** An auditor that throws fails the request. This one does not throw: a failure is counted in a metric.

Each entry has the day it was first seen, the day it was last seen, and a count. Days are enough, and a finer time would say more about people than about clients.

Two kinds of request make those dates and counts inexact. Neither hides a query:

- **A live query** is audited each time it runs. A run moves the last day and not the count. A command answered pending is audited twice, and is counted when it has finished.
- **A `304`** is answered before the query is decoded, so nothing records it. A query is still answered in full after each change to the data, so the last day falls behind only while nothing is written.


### Limits

A client is hostile, and can send any query the allow-list permits. Each limit below is a starting point:

| Limit | Default |
| --- | --- |
| Shapes per stamp | 2,000 |
| Conditions per shape | 200 |
| Size of one entry | 16 KB |
| Everything kept of one stamp | 8 MB |
| Kept after it was last seen | 400 days, so that a yearly report is still there a year later |

The fourth is there because the first three together allow some 6 GB for each stamp, and the stamp is the caller's to choose.

Past a limit an entry is dropped, and the client is marked incomplete in the store. The check repeats that mark, so a missing entry is never read as an unused one.


### Stores

`IScryUsageStore` has three members: save a description, merge entries, and read everything. Merging keeps the earliest first day, the latest last day, the largest numbers and the sum of the counts, so nodes can write in any order. Saving a description answers with every stamp the store knows and its label, so that telling a known client from an unknown one, and naming it in a metric, never needs a read of everything.

- **In memory**, in `Scry.Server`. For a test run, and for one node that exports.
- **SQL Server**, in `Scry.Server.Usage.SqlServer`. Three tables: descriptions, shapes, conditions. One node writes at a time, under an application lock.

The SQL Server store belongs in a database of its own, or one that no [freshness source](../docs/caching.md#the-freshness-source) watches. Delta reads the whole database's position, so each merge into the application's database would cost every client its next `304`.


### Getting it out

The file is written in one of two ways:

- **By a test run.** The suite's server uses the in-memory store, and `store.Export(path)` writes what the tests sent.
- **From a running server.** `app.MapScryClientUsage("/ops/usage").RequireAuthorization("Ops")` answers with the same file. It is not mapped unless asked for, and maps nothing on a host that records nothing.

A test run's export leaves out days and counts. They would say when the tests ran, and change the committed file each time they did. An entry with no day is never left out for being old. An export after running some of a suite takes the place of what the rest of it sends, so it is for a whole run.

Tests cover the screen nobody opened this year, and production covers the filter no test thought of, so the check wants both. They stay two files, and `ScryClientUsage.Load(fromTests, fromProduction)` reads them as one. In one file a test run would have to replace its release whole and leave alone what production added to it, and nothing says which entry came from where. What a test sends has no day, and still has none once the two are read together, so a window never leaves it out. Each file carries every client's description, about 50 KB for Brindle.

A test run replaces what the file has for its own `Release` and leaves every other release alone. So the release being built follows the code, a model change in progress leaves no trail of stamps behind, and raising `Release` after shipping is what freezes the one before. That is how Brindle's release folders work now.


## The check

```cs
[Test]
public Task EveryClientInUseIsStillAnswered()
{
    var processor = app.Services.GetRequiredService<ScryProcessor>();
    var usage = ScryClientUsage.Load("contracts/usage.json");

    return Verify(processor.CheckClients(usage).ToString());
}
```

Nothing is executed and no database is opened. The report is text, and the same for the same file and model, so a snapshot suits it: accepting the difference in a review is how a break is agreed to. Counts and days are left out of the text, or it would change with every export.

An invented example, in Brindle's terms:

```
clients
  2026.11
breaks
  2026.11
    CoverType: Property 'DefaultExcess' is not allow-listed on 'CoverType'.
risks
  2026.11
    Claim.Reserve: was decimal, is string
    ClaimStatus: gained Reopened, and Claim.Status is returned
in use
  2026.11
    RepairJob.BookedFor, a previous name of VisitOn
not in use
  DeskFreeze, a previous name of Freeze
```


### What each part means

**Breaks: the server would refuse it.** Each shape, and each shape with one condition put back, goes through `QueryValidator`. The message is the one the client would be given. The three numbers are held to today's limits, which catches [a tightened limit](../docs/schema-versioning.md#tightening-a-limit), a break the stamp cannot show. A command breaks where its name is gone, or a property it sends is, or where it lacks one that has become `required`.

The validator stops at the first thing it refuses. So a query that is refused is put through again once for each member it returns, and a query that reads two removed members reports both.

**Risks: the server would answer, and the client may misread it.** Each member the shape reads is looked up in the client's saved description and compared with today's:

| Change to a member the client reads | Reported |
| --- | --- |
| Its type is different | Always. This covers the retypes that give no signal today. |
| It is masked, and the client's description does not say so | Where its type does not say it can be null: a string, a `byte[]`, or a row reached through a navigation |
| It is an enum, and a value was removed or renumbered | Always. An equality written in C# carries the enum's number and not its name, so a renumbered value filters for something else. |
| It is an enum, and a value was added | Where the member is returned, since a client cannot read a value it has no name for |

The properties of a command's payload and of its result are compared the same way, and one that the result no longer has is a risk too.

A risk is not graded further. Whether `int` to `long` matters depends on the values, which a person knows and the check does not.

**In use, and not in use: what may be taken away.** An old name of a source, a member or a command is in use where a shape was resolved through it. An old name of an enum value cannot be seen that way, since no value is kept: it is in use while a client whose description still has it reads a member of that enum. An old name of a capability is treated alike, since a client reads one document that lists them all. Anything marked `[Obsolete]`, a source or a command as much as a member, is in use where it is asked for. Every `[PreviousNames]` entry and every `[Obsolete]` that no client needed is listed as not in use, unless a client is incomplete.


### How members are found

Every member path in a query is resolved in one method, `QueryValidator.ResolvePath`, which is told the type a path is read off, whatever join, group or flatten came before it. The check passes the validator a collector. That method reports each member it resolves with the name it was asked for, and the five places that look up a source do the same. Answering a query passes no collector, and pays a null check.

The alternative is a walk of its own, as `SensitiveWalk` is. That one answers conservatively where it loses track of the row, which suits a safety rule and would fill a report with noise.


### Choosing a window

`CheckClients(usage, since)` leaves out what was last seen before a day. A web application that prompts for a reload might use two weeks, and a desktop application a year. With no day, everything in the file counts.


## What it cannot say

- **That a query never seen does not exist.** It reports what was sent while it was on.
- **That the answer is right.** A member with the same name and type and a new meaning looks the same. [Reusing a retired name](../docs/schema-versioning.md#reusing-a-retired-name-for-something-else) is still undetectable.
- **That EF Core can translate it.** The validator runs and the database does not. A replay with real values, as Brindle has, still finds more there.
- **That a new client works on an old server.** That is the other direction, and [the order of a deployment](../showcase/docs/contracts.md#the-order-of-a-deployment) answers it.
- **That a command's new `[Required]` property is a break.** Validation attributes are not in the description. The `required` keyword is another matter, and is reported.
- **That a string can now be null.** A description says the same of both, so only a mask shows.
- **That several filters together pass a limit on the whole query.** Each condition is put back by itself, so `MaxCorrelatedSubqueries` is held to one at a time.


## Security

- **No values.** Constants are removed before an entry reaches memory that outlives the request, for every member and not only those marked `[Sensitive]`.
- **No caller.** Nothing here says who asked. The disclosure audit does that, and is a different thing with different readers.
- **Names are the client's.** The names a projection gives its results are chosen by the client, so text of its choosing can reach the store, within the size limit. The report prints the model's names and not these, except that a break carries the validator's message, and that quotes the name asked for. Anything that reads the file treats it as untrusted.
- **The stamp is a claim.** A caller can send any known stamp with any permitted query, and so make a member look used. That can hold up a cleanup, and never cause a break to be missed unless it fills a limit, which marks the client incomplete. This is why the report is evidence and not a gate that decides alone.
- **The export describes the model.** It goes behind a guard, as the explorer does. The guard is the host's: nothing here knows who runs its operations.


## Cost

Off, it is one null check as the server starts: no auditor is registered. On, each answered query costs a walk, a copy without values, a serialization and a dictionary update.

`Benchmarks/ClientUsageBenchmarks.cs` measures it. A short run, and so a preliminary one, put recording a query with two filters at about 2.5 µs and 4.2 KB. A whole request on the same machine took some 725 µs over an in-memory provider, and the difference with recording on was less than the noise. So every query is recorded, and nothing is skipped.


## Stages

Each stage is useful without the next.

1. **The check, fed by tests. Built.** The shape format, recording with its limits, the in-memory store, the file, `CheckClients`, and the benchmark. Brindle runs it beside its own replay, over the same files: [it finds what the replay finds](#what-brindle-showed), and what the replay cannot.
2. **Recording in production. Built.** The SQL Server store, the export endpoint and how its file is read with a test run's, and a metric of requests by client version, which replaced Brindle's own counter.
3. **Trusted queries**, as [a design of its own](trusted-queries.md), whose first stage is built. A server that answers only known shapes needs this format: a known shape, with any of its known conditions. That is what makes a trusted list workable for a screen with optional filters.


## What Brindle showed

Brindle keeps three releases of its contract, and replays what each one's clients send. The check was given the same files:

| | The replay | The check |
| --- | --- | --- |
| `CoverType.DefaultExcess` and `CoverType.Retired`, which v3 removed | Refused, one request of v1's | Two breaks, each naming its member |
| `DeskFreeze`, `RepairJob.BookedFor` and `DocumentKind.Report`, which v2 renamed | Answered, which says nothing | In use by v1, and by no later release |
| `Policyholder.NationalId` and `Policyholder.BankAccount`, masked strings | Answered | A risk for v1 and v2, whose descriptions do not say that either can be null |
| A query the database cannot run, or a policy refuses | Found | Not looked for |

So neither takes the place of the other. The check needs no sign-in, no database and no list of what is meant to be refused.


## What building it changed

- **A test run's export has no days or counts**, and the days a running server keeps are written by `Save`.
- **A fourth limit**, on everything kept of one stamp.
- **`SaveDescription` answers with the known stamps.**
- **"Can now be null" is a mask and nothing else**, since a description does not say whether a string is nullable. A member whose type could hold a null already is no risk.
- **The report opens with the clients it checked**, or an empty one would read the same whether it had checked ten or none. It is verified as its text, so the text and not the object is what a snapshot holds.
- **A refused query is asked again by each member it returns**, to report more than the first.
- **Capabilities are never seen in use**, only known to a client or not. Recording the capabilities request would not help, since it names none.
- **A break's message quotes the client.** The design said the report prints the model's names alone.

And the second stage:

- **Two files, and not one merged file**, for the reason [above](#getting-it-out).
- **`SaveDescription` answers with labels too**, so that the metric can name a client by its release.
- **The metric counts what was refused.** The record leaves a refusal out, and the metric is asked another question: whether a release's clients are still there.
- **An unknown stamp is a value of that metric's tag**, in place of a counter of its own.
- **The limits are decided in SQL over narrow rows.** Carrying each entry's text through the statement that decides what fits took three client versions at their limits past the minute a statement is given. Deciding on keys and sizes alone, and fetching the text of what fits, writes the same three in about nine seconds the first time and in under two after that.
- **Past a size limit the SQL Server store stops at the first new entry that does not fit**, and the in-memory one goes on to look for a smaller one. Both mark the client incomplete.
- **Known releases can be given to a store.** Brindle's migrator saves the description of every release it has kept, so that a database newer than they are still knows their clients.


## Alternatives

| Alternative | Why not |
| --- | --- |
| Upload each client's queries when it is published | A query composed at run time is not known then. |
| Keep whole queries, values removed | Optional filters multiply them, and the limit would fill with one screen. |
| Keep only which members were read, with no shape | Smaller, and enough for a removed member. It cannot use the validator, says nothing when Scry itself or a limit changes, and would be thrown away for trusted queries. |
| Keep enum values, since the model declares them | It would say exactly which removed value is still asked for. It also ends the rule that no value is kept. Revisit if "a value was removed" proves too vague. |
| Compare two descriptions, with no recording | Worth having, and `scry-describe` could do it. It reports every change, used or not, which is the noise this is meant to end. |
| A hosted registry | A service to run, for clients the same team ships. |
| A PostgreSQL store | Nobody has asked for one. The interface is three methods, and the tests both stores are held to are written once. |


## Decided

- **A break changes a snapshot.** A host that wants a failure asserts that `Breaks` is empty.
- **The explorer's queries count.** They carry the server's own stamp, so a person exploring looks like a current client. They can only add to what the current version is seen to use.
- **The first stage was not enough on its own.** It covers what a team's tests cover. Installed apps, and taking old names away, need what production was sent.
