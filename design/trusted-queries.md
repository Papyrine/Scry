# Trusted queries

**Status: the first of [three stages](#stages) is built, 2 January 2027.** [Trusted queries](../docs/trusted-queries.md) documents it. Stages 2 and 3 are not built: a policy for people and agents, and the marks in the sidecar and the explorer. The [four decisions](#decided) at the foot of the page were taken as recommended and can still be changed. Where building it departed from this page, the page was changed, and [what building it changed](#what-building-it-changed) lists each.

It is the third stage of [client usage](client-usage.md), and uses the form that page defines for a recorded query.


## The problem

Scry answers any query the allow-list and the limits permit, whoever wrote it. Row policies and masks decide what the answer holds. What may be *asked* is as wide as the model:

- **Every allow-listed member can be read and filtered on**, whether or not a screen ever shows it. That covers every row the caller's policies leave them, and every source reached from one.
- **Every permitted shape can be sent**, the expensive ones included. The limits bound a query's size and not its cost, as [the security model](../docs/security.md#left-to-the-host) says.
- **A member opened by mistake is open at once.** Nothing stands between an annotation and a caller who finds it.

An application asks a few dozen things. A server that answers only those closes all three. Hot Chocolate has this as trusted documents, where the client sends the id of an operation stored when it was built. Scry cannot copy that, because a LINQ query is put together at run time.


## The design in short

| Topic | Decision |
| --- | --- |
| What the client sends | Its whole query, as now. No id, no wire change, and nothing to change in a released client. |
| What the server does | Takes the values out, and looks up what is left. The **shape** has to be on the list, and so does each of its **conditions**. |
| The list | A file, committed beside the code. A test writes it, by asking everything the client can ask through the real client. |
| What is never a source | A running server. What a hostile caller sent is not evidence of what a client sends. |
| Releases | The list is every release's entries together. A release is dropped by deleting its section. The stamp never narrows anything. |
| Where it is checked | One place in `QueryExecutor`, which every transport goes through, before the validator reads a member. |
| People and agents | A policy of the host's, asked where a query is not on the list. With none, nobody passes. Stage 2: until then nobody passes. |
| Turning it on | Report-only first: the query is answered, and the audit entry and the metric say it was not on the list. |
| A refusal | `400`, a new code `UnlistedQuery`, and a message that names nothing. |
| Default | Off. |


## What it protects

It decides which questions can be asked. It does not decide who may ask them, or of which rows.

| On the list | Left to the caller |
| --- | --- |
| The source, and every source it is joined or combined with | Every value, a literal in the client's code included |
| The members each filter, ordering and projection reads | Which of the known conditions are sent, in what order, and how often |
| The names and order of what is returned | How many rows, up to the server's limits |
| The terminal: a list, a page, a count, one row | How many values a `Contains` holds, up to the server's limit |
| Whether the query filters are lifted | The cursor, which is [sealed already](../docs/paging.md) |

Three things follow from the right-hand column.

**A filter in the client is not authorization.** `Where(_ => _.TenantId == tenant)` can be left out, or sent with another tenant. This was true before the list and is true after it. Rows belong to a [row policy](../docs/policies.md).

**A free value is still a guess.** Where the client filters on a member, a caller can work out its values by asking again and again, even if no listed query returns it. A member that no client reads or filters on is out of reach.

**A known query can still be sent too often**, or with the value that makes it slowest. Rate limiting and a command timeout stay the host's.

The list stands beside the validator and never in place of it. A listed query is validated, bound and policed exactly as before. A fault in the list's code can therefore refuse too much or too little, and can never let through a query that is refused today.


### No required conditions

A condition that every recording carries could be marked required, so that leaving it out is refused. It is not worth having:

- **It protects nothing.** The value stays free, so `TenantId == tenant` is satisfied by any tenant, and a caller can ask once for each.
- **It would be read as protection**, which is worse than not having it.
- **It refuses real clients.** A test that only ever opens the board with open claims would mark that filter required, and the first person to choose "all" would be refused.

A filter that has to be there belongs in a row policy, or in the model's own [query filter](../docs/query-filters.md), where a caller cannot leave it out.


## Where the list comes from

**An entry is trusted because a test sent it and a person read the change to the file. It is never trusted because a server was sent it.**

A server that answers anything records anything. A production recording holds whatever a hostile caller sent in the week it was made, and a list built from it would answer that caller for good. So there is no learning mode.


### One test asks everything

The client already has its queries somewhere. The test calls each of them once, through the real client, with every optional filter given a value:

```cs
[Test]
public async Task TheListIsWhatTheClientSends()
{
    var store = new ScryMemoryUsageStore();
    await using var app = await TestApp.Start(
        _ => _.UseClientUsage(store, usage => usage.Release = "2027.1"));

    var query = app.Query;
    BoardFilter filter = new(Text: "gale", Region: 1, Loss: LossType.Storm);
    await query.Board(filter).ToPageAsync(25);
    await query.Matching(filter).CountAsync();
    await query.Board(new(Stage: Stage.Archived)).ToPageAsync(25);
    await query.Customer(7).FirstOrDefaultAsync();

    await Assert.That(store.ExportTrusted("contracts/staff.json")).IsEmpty();
}
```

`ExportTrusted` writes the file and returns what changed, as text. The first run after a query changes fails and says what was added and what was taken away. The second passes. What is left is a change to a committed file, which is reviewed with the code that caused it. On a build server the first run is the only one, so a forgotten file fails the build. `UseClientUsage`, the store and `Release` are client usage's, and the rest is new.

Each optional filter needs one value once, and each ordering needs using once. Combinations need nothing, because conditions are looked up one at a time.


### Not the whole suite

Client usage wants as much coverage as it can get, so its file is best fed by every test. This list wants the opposite. Brindle's in-process suite was run with every answered query written down, and compared with [the queries recorded for its current release](../showcase/docs/contracts.md):

| | Shapes | Conditions |
| --- | --- | --- |
| Recorded for the release, which is what its clients ask | 48 | 46 |
| Recorded from the whole suite, 374 tests | 97 | 68 |
| In the suite's and not in the release's | 57 | |

Most of the 57 were written by a test for its own purposes. One counts the customers whose bank account starts with given letters, to prove that a mask holds. Trusted, it would answer anyone that mask lets through, a letter at a time.

So the two files are kept apart, each query and filter in them written the one way:

| File | Fed by | Read by |
| --- | --- | --- |
| Client usage | The whole suite, and exports from production | `CheckClients` |
| The trusted list | One test that asks what the client asks | The server, at startup |


### Making the mistake hard

- **The file says that it is a trusted list, and only `ExportTrusted` writes that.** It is a member of the in-memory store. The endpoint that exports from a running server, and the SQL Server store, have no such thing.
- **What either of them holds cannot be carried through the in-memory store.** Read out of a database and merged into that store, a production recording would have lost every mark of where it came from. So the store remembers that something was merged into it, and `ExportTrusted` then refuses.
- **Loading anything else refuses to start**, so a production export renamed into place does not pass. Merging one into a trusted file is refused too.
- **A client marked incomplete refuses to start.** A list that lost entries to a limit would refuse real clients. `ExportTrusted` refuses to write one in the first place, and refuses a store that recorded no query.
- **Nothing adds to the list at run time**, in report-only mode or any other.

Two ways are left, and each is code that somebody writes and somebody else reviews. A test can add requests one at a time with `Add`, which is how recorded requests are put on a list at all, and nothing says where it had them from. And a server that keeps its usage in memory has a store that its own code could ask to write a list.

Production still has a use. It shows, through [the metric and the audit entry](#turning-it-on), which real queries the list lacks. Each one then gets a line in the test. That step is a person deciding, and is the point.


## Released clients

The file has a section for each release, as client usage's has. The test writes the section named by `Release` and leaves the others alone.

- **Every section counts, together.** A shape is known if any release has it, and so is a condition of it. Conditions of one shape are pooled across releases.
- **Keeping a release** is raising `Release` once it has shipped. The next change then goes into a new section.
- **Dropping a release** is deleting its section, in a reviewed change. Client usage says when that is safe, since it has the last day each release was seen.
- **One file for each client.** A staff app in C# and a portal in TypeScript can be generated from one model and share a stamp, and each has tests of its own. `Load` is called once for each file. The portal's is made the same way: its requests are sent to a server that records, by its own tests or by a .NET test that replays what they saved.

Brindle's three recorded releases show why the older sections matter. A list made from the newest release alone refuses 11 of the 72 queries recorded for the first. All three together are 55 shapes and 51 conditions, where the newest alone is 48 and 46. Those are the recordings as they stood when this was designed; [the newest was extended](#what-brindles-list-turned-up) when its list was first enforced.

The sharp edge is forgetting to raise `Release`. The next run then replaces entries a shipped client still needs. The text `ExportTrusted` returns lists what was taken away, and a removal is the line to question in a review.


### The stamp narrows nothing

The stamp could pick the section to look in. It is [a claim by the caller](../docs/security.md#3-server-side-revalidation), who can send any stamp, so narrowing by it keeps nobody out. It would refuse a real client where a stamp is unknown or missing. The lookup ignores it, and the stamp goes on deciding only how a refusal is worded.


### The order of a deployment

A list has to reach every node before the client that needs it, which is the order [a deployment already has](../showcase/docs/contracts.md#the-order-of-a-deployment). One thing is new. Today a client whose queries changed and whose model did not can be served by a node from the day before. With a list it cannot, unless what it asks was already asked.


## Matching

One rule decides each case below: **two requests written by one line of the client's code are one query, whatever data it ran with.** What breaks that rule refuses a real client on the day its data is unusual.

| In the request | How it is matched |
| --- | --- |
| Order of the conditions | Ignored. |
| A condition sent more than once | Allowed. A search box that splits its text sends one condition for each word. |
| A condition's place among the operators | Kept, since a filter after a `Take` is a different question. Orderings are not counted in it. |
| A constant's type | Ignored. |
| `null` | A place recorded with a value takes a null. A place recorded with a null takes only a null. |
| The values of a `Contains` | Ignored, and so is how many. An empty set and a full one are one query. |
| `Take`, `Skip` | That there was one. |
| A page's size | Ignored, and so is whether one was given. |
| A cursor | Ignored: a later page is the same query as the first, and so is an earlier one. |
| The separator of a `string.Join` | Ignored. It is a value, kept apart from the rest by the wire. |
| The terminal | Kept. `FirstOrDefaultAsync` and `SingleOrDefaultAsync` are two queries. |
| Names given to results | Kept. They are in the client's code, and they reach the answer. |
| Two shapes that differ only in their orderings | Each has to be on the list. Their conditions are pooled. |
| The largest numbers recorded | Not enforced. |
| The wire version and the stamp | Ignored. The version was checked already. |

The shape and its conditions are compared as text, whole. A short fingerprint is enough to tell queries apart in a metric, and not enough for a decision a caller is trying to get round.


### Why a constant's type is ignored

C# compiles `_.Status != Status.FullTime` to a comparison with a number, and it is sent as an `Int32`. The same value held in a variable is sent by name, as an `Enum`, and so is everything the TypeScript client sends. They are one question. The type is not a safety matter, because the server parses a value into the member's own type and refuses one that does not parse.


### Why null is one-way

A nullable filter is sent as a `null` on the day it is empty, so a recorded value has to take one. So is the second half of `filter == null || _.Region == filter`, where C# works out the first half before it sends anything. The reverse is different. `_.Reserve != null` asks whether there is a reserve. With a value put in its place it asks whether the reserve is that value, which is a new question. Brindle's suite has twelve places that only ever held a null.

The cost falls on the test: a filter recorded only while it was empty is refused once it is used. That is why the test gives each optional filter a value.


### Why orderings are pooled

A grid with five sortable columns and eight filters is thirteen entries this way, and forty-five without. The test can then ask once with every filter, and once for each ordering. Otherwise each ordering has to be asked with every filter on, and a pair that was forgotten is a refusal. What is sorted by is still on the list, and so is every filter. Only the pair is new.

Conditions are not pooled any further. The board's page and the board's count are two shapes, and each filter has to be recorded under both. Pooling by source would let a filter meant for one screen be counted on another.


### Why recorded numbers are not enforced

A test database has thirty claims, and a test asks for two rows where a page asks for two hundred. The recorded numbers say what the test needed. The server's own limits are what bound a request.


### Both clients make one shape

The corpus of `WireShapeTests` was put through the matching rules above, in a throwaway script, before any of this was built. `TrustedQueryTests` now puts it through the real thing:

- The 171 requests are 167 different ones. With their values gone they are 165. What became one is a page with no size given, a first page and a later page, as intended. Nothing that asks something different did.
- The TypeScript client writes 168 of them byte for byte. Matched by these rules it is 169, the enum literal being the one gained. The last two are a source given its own member list, and a condition the server refuses. Neither is written in TypeScript.
- Reading the C# translator found three values that change the shape of what it writes: a null, the size of a `Contains`, and a `StringComparison` held in a variable. The third is rare, and each value of it has to be recorded.

A query with no `Select` is sent with the members its model has, so adding a member to the model changes its shape. That arrives with a new build of the client, whose test run records it.


## Every way in

Every query reaches `QueryExecutor.Walk`, whose first act is the one call to the validator in the server. The check is made there. One rule is applied to a query before it gets that far, about a [`[Sensitive]`](../docs/annotations.md#sensitive) member it names, and the list is asked ahead of that too:

| Way in | Goes through it |
| --- | --- |
| `GET`, `POST` and `QUERY` | Yes |
| Each entry of a batch | Yes. An entry is refused alone, and the others are answered. |
| A stream | Yes, before its first row |
| A live query | Yes, on every run and not only the first |
| The SignalR hub | Yes: queries, batches, streams and live queries |
| MCP | Yes, where the list is report-only. Enforced, it is not mapped. |
| The SQL preview | Yes. It is never a way to learn about a query that would be refused. |
| Host code that calls `ScryProcessor` | Yes |
| A `304` | **No** |

A `304` is answered from the request's address and its tag, before the query is decoded. It is only given to a caller who holds the tag, and so was answered once. A query taken off the list could still go on being confirmed: nodes that share a `CursorKey` go on issuing the same tag for as long as nothing is written. So a hash of the list goes into the tag with [what is already there](../docs/caching.md#what-identifies-a-response). Changing the list, or turning it on, then costs each client one full answer. Under `ReportOnly` nothing is refused, so the hash is left out and no tag moves.

**Commands need nothing.** They are a closed set of names, each bound to its own class, and each refused by its own [policy](../docs/command-policies.md). That is a list of trusted operations already.

**Attachments need nothing.** A fetch names a source, a member and a key. The members are the ones the model marks, and [a policy is required](../docs/attachments.md#security) for each.


## People and agents

*Stage 2, and not built.*

The query explorer and an agent over [MCP](../docs/mcp.md) write queries nobody recorded. So does a person with an analyst's access. A host says who may:

```cs
sealed class AnalystsMayExplore(ICurrentUser user) :
    IUnlistedQueryPolicy
{
    public bool Allow(ScryPolicyContext context) =>
        user.IsInRole("Analyst");
}
```

It is asked only where a query is not on the list, and its answer changes nothing else: the query still meets the validator, the policies and the masks. It copies `IQueryFilterPolicy`, and its rules come with it:

- **With no policy, nobody passes.** An anonymous caller is answered only by a policy that says so.
- **Identity comes from the sign-in.** A header, an origin or a user agent is the caller's to choose. The explorer sends its queries to the ordinary endpoint, and nothing marks them as the explorer's, so "came from the explorer" is not something a server can know.
- **It has to be constructible at startup**, or the server does not start.
- **With `QueryFreshness` set, `CacheScope` is required**, as a policy on the query filters requires it. A cached answer does not say who was allowed it.

MCP cannot do without it: mapping it while the list is enforced and no policy is set refuses to start, since an agent's every query would be refused. That refusal is built, and until there is a policy to set it is the only answer. The explorer is mapped in Development only, unless a host says otherwise, and there the list is normally report-only. Where the list is enforced and the policy refuses, the explorer shows the refusal as it shows any other.


## Turning it on

```cs
options.UseTrustedQueries(_ =>
{
    _.Load("contracts/staff.json");
    _.Load("contracts/portal.json");
    _.ReportOnly = builder.Environment.IsDevelopment();
    // Stage 2.
    _.AllowUnlisted<AnalystsMayExplore>();
});
```

The list is read once, at startup. A missing file, an unreadable one, or an empty list refuses to start. To enforce is what the method does, and report-only has to be asked for, so a setting left out is a refusal and not a hole.

In report-only mode a query that is not on the list is answered as it is today. Once there is a policy it is asked all the same, so that an analyst's queries are told apart from a screen that was forgotten. Either way, a query that was not on the list leaves the same trail:

| Where | What is added |
| --- | --- |
| The [audit entry](../docs/observability.md#the-audit-hook) | `Unlisted`: `Refused` or `Reported`, and with stage 2 `Allowed` by the policy. `UnlistedReason`: that the shape is unknown, or which conditions are, each spelled as the list's file spells it. |
| The [duration metric](../docs/observability.md#metrics) and the trace | `scry.unlisted`, with the same values. Absent for a query on the list, so a host's existing series do not change. |

The steps are the same for a new application and an old one:

1. Write the test, and commit the file.
2. Deploy with `ReportOnly` on. Watch for `scry.unlisted` = `reported`.
3. Add what is missing to the test, and release again.
4. Turn `ReportOnly` off once nothing real has been reported for long enough to cover the screens that are seldom opened.

The second step finds things. Brindle's page and command line tests asked for two shapes and five conditions that the release's recording lacks: the archive, the board by region, and a search on a board that is exported or watched. Each would have been a refusal.

A `304` is not reported, since its query is never decoded. The full answer before it was.


### Writing a new query locally

With `ReportOnly` on in Development, a new query is answered the first time it is run. The audit entry says it was not on the list and why. Scry keeps no log of its own, so the docs carry the few lines of `IScryAuditor` that write a warning.

What stops a forgotten query from shipping is a suite that drives the real application with the list enforced. Brindle's browser tests are such a suite. Tests that write queries of their own run with the list off.


## The refusal

| | |
| --- | --- |
| Status | `400` |
| Code | `UnlistedQuery`, new |
| Message | "This server answers only the queries its clients were built with, and this is not one of them." |
| Where the client's stamp differs from the server's | The code is `StaleClient`, and the message gains the note it has today |

The message is the same in every environment. Saying which part was unknown would let a caller find the list a piece at a time. The list is no secret, being in the client's code, but there is no reason to read it out. The audit entry has the reason.

The `StaleClient` row costs nothing to build, because a refusal from a client with another stamp is reworded that way now. It is the right answer there: a client whose release was dropped is told to reload.

| Client | What it does |
| --- | --- |
| C# | Throws `ScryRequestException` with the code. A batch fails that entry alone. |
| TypeScript | Throws `ScryRequestError` with the code. A batch fails that entry alone. |
| A live query, either client | Ends as faulted, and is not asked again. |
| An agent | Is given the message, as it is for any refusal. |


### Clients released before the code

An older client reads a code it does not know as `Unknown` and goes by the status. Over HTTP that is a `400`, and nothing is asked again. There is one case to accept.

A failure over the SignalR hub, or in a stream that has already begun, has no status. Both clients then take `Unknown` for a server in trouble, and a live query is asked again for as long as it is held, at most every 30 seconds. Each attempt costs the server one lookup. It happens only where the stamp is the server's own and a held query is not on the list, which is a mistake in the list. Those clients recover by themselves when it is put right.

Answering with the existing code `Validation` avoids the loop. It also leaves no client able to tell this refusal from a query that is wrong, for good.


## Cost

Off, it is one null check. On, a query is checked in this order, and each step bounds the next:

1. The wire version, the pipeline's length, and the counts `RequestBudget` makes. These are today's checks, and need nothing from the model.
2. The values are taken out, in one walk.
3. The shape is looked up, then each condition.
4. Where one is missing, the policy is asked, once there is one.
5. The source is looked up, and the validator runs as now.

**Before the validator, for two reasons.** A refused query learns nothing from the validator's messages, which name members. And a hostile request is turned away before its members are resolved.

The work on a hostile request is bounded by what was already read. Its size is bounded by the host's body limit or the address's, its depth by the JSON reader, and its conditions by `MaxExpressionNodes`. It means the walk in step 2 has to take anything the wire reader accepts, and not only what the validator would.

`Benchmarks/TrustedQueryBenchmarks.cs` measures it beside client usage's benchmark of the same walk: a known query with no list and with one, and an unknown one of the largest size allowed. It has only been run briefly, so no figure is given here.


## What it needed of client usage

The form itself needed no change. Its rule that a `null` is kept apart from a value is relied on here, and has to stay. Its walk over a request moved into a class of its own, `QueryStrip`, which both use. Of the additions this page asked for, client usage was finished with one of them, and each of the rest went where it is needed:

| Asked for | Needed for | Where it is |
| --- | --- | --- |
| **A mark at the top of the file** that says it is a trusted list. A merge into such a file from anything but `ExportTrusted` is refused. | Keeping a production export out | `"trusted": true`, and a file that holds nothing client usage reads. `Save`, `Export` and `ScryClientUsage.Load` refuse a marked file by name. The in-memory store also remembers that something was merged into it, which `ExportTrusted` alone asks about. Nothing else of client usage changed. |
| **Days, counts and the client's description may be absent.** | A file that changes only when a query does | Client usage's `Export` left out days and counts already. `ExportTrusted` leaves out the description as well, and the stamp, the commands and the attachment fetches. |
| **A fixed order** for releases, shapes and conditions. | The same, and a change that can be reviewed | Client usage had it. |
| **The stripped request before it is written as JSON**, from a method that records nothing. | Answering a request without writing and reading text | `TrustedForm`, over `QueryStrip`. It writes its own text, for the matching rules, and reads none. |
| **That method takes an unvalidated request.** | The lookup, which comes before the validator | `QueryStrip` takes whatever the wire reader accepts. |

Three things needed no change, and are noted so that nobody depends on them differently. An empty `Contains` is kept apart from a full one, and a page with a size from one without. A constant keeps its type. The lookup ignores each of these itself, over what the form holds, so there is one form and not two.


## What it cannot say

- **That a refused caller is hostile.** It may be a screen no test opened. That is what report-only is for.
- **That a listed query is cheap.** A reviewer sees what was added to the list, and not its plan.
- **That the list is small.** An entry stays until its release is dropped, used or not.
- **That the client is the one asking.** Anyone can send a listed query. Who they are is the sign-in's to say.


## Stages

Each stage is useful without the next.

1. **The list, for an application's own clients.** *Built.* `ExportTrusted`, `Load`, the matching, enforcing and report-only, the refusal in both clients, the audit entry, the metric, the tag, and the benchmark. Brindle's browser tests run with its list enforced. MCP with the list enforced refuses to start.
2. **People and agents.** `AllowUnlisted`, with its checks on caching and MCP. An application with an explorer or an agent in production waits for this one.
3. **Less to do by hand.** The [debug sidecar](../docs/sidecar.md) and the explorer mark a query that is not on the list, and the TypeScript package gets a helper that records from its own tests.


## Alternatives

| Alternative | Why not |
| --- | --- |
| Send an id in place of the query, as Hot Chocolate does | It needs the whole list when the client is built, and a LINQ query is not known then. It is also a wire change, a change to every client, and a step that uploads. What it saves is bytes, and a query [asked by its address](../docs/caching.md#why-a-query-is-a-url) is already cached. |
| Have the client sign its queries | The key would be in the client, which is hostile. |
| A hash of each whole query | Optional filters multiply them. Brindle's board alone is 128. |
| Trust what production recorded | It trusts whoever was asking. |
| Trust what production recorded from signed-in callers | A hostile caller may be signed in, and so may a stolen session. |
| Keep literals, and free only variables | On the wire they are the same. |
| Narrow the list by stamp | The caller chooses the stamp. |
| Let a header or a route past | The caller chooses those too. |
| Check after the validator | It works, and tells a refused caller more. |
| Generate the list from the client's source | The queries would have to be found in code and run without their data. A test runs them for nothing. |


## What building it changed

- **The list is asked ahead of the `[Sensitive]` rules.** A query that filters a sensitive member by address is refused with a message that says the member is sensitive, and one that returns such a member is answered `no-store`, refusals included. Both would have told a refused caller something about the model. So a query either applies to is looked up first.
- **The counts that bound a request are made twice** where a list is kept: once ahead of the lookup, and again in the validator, which was left as it was.
- **The reason spells what was unknown.** It was to say "the shape is unknown, or which condition is". The first run of Brindle's browser tests showed that "its shape is not on the list" sends somebody back to the page to guess which query it was. So the audit entry has the shape as the file spells it, with its values out, cut at the length every refusal is cut at. It also says where a filter is listed only with a `null`, which is otherwise the hardest case to see.
- **A query that is off the list and wrong as well** is refused as unlisted where the list is enforced. Under `ReportOnly` it is reported, and then refused by the validator as it was before. So `Unlisted` says what the list made of a query, and `Outcome` says how the query ended.
- **The file leaves out the stamp.** A list changes only when a query does, and a stamp changes whenever the model does.
- **Nothing in the matching depends on a page going forward.** Neither the cursor nor the size is in the text, so a page asked for backwards is the query it always was.


### What Brindle's list turned up

Brindle's browser tests drive its two applications, over two API nodes, with the list its released recordings make. The first run failed 26 of 102. Most of those were one test reporting what another had asked at the same moment. Behind them were six gaps:

| Refused | Why it was not there |
| --- | --- |
| The archive, as a page, a count and a live query | Recorded for a claim's page, and not for the board |
| The board narrowed to a region | Nobody had given that filter a value |
| The late claims, as a live query | Recorded as a page alone |
| A search, as a live query | The same |
| The header of a claim's page in the customer portal, and the counts that page holds open | The portal's snapshot kept each query without how it ends. Both end in one row, so every customer's page would have been refused |
| A claim, as an agent's test asked for it | The test's own way of ending the query. The test was changed |

A seventh, the closed claims, was found by reading the recorder and not by a test. All but the agent's are now recorded, in the newest release's section. Three things follow.

- **The recording was thought complete.** It had been reviewed, replayed on every build and used by client usage's check, and none of those can see what is missing. Only an enforced list and a suite that drives the real application can.
- **A released recording cannot be made again.** What the two older releases left out is answered because the newest asks the same and the sections count together. Had it not, those clients would have been refused with no way to record them but to check their code out again.
- **A refusal can be silent in a browser.** One entry of a batch is refused inside an answer that succeeded, and a live query over the hub has no status. Neither is an error in the console, which is what the tests watched. So each node now logs what is not on its list, and a browser test fails on a line of it.

The list is enforced in the browser tests and nowhere else. Brindle has an agent and an explorer on the nodes that answer its pages, and that is what stage 2 is for.


## Decided

These were put to the reader of this page as open. Each was then taken **by recommendation** and built that way, so each can still be changed.

1. **A new code, or `Validation`?** Taken: the new code. The [loop in older hub clients](#clients-released-before-the-code) is slow, follows only from a mistake in the list, and ends when it is put right. A code cannot be added later without the same question.
2. **Two files, or one shared with client usage?** Taken: two. They want different tests behind them, and a file that grants access should change for no other reason.
3. **Should report-only write to the log?** Taken: no, and the docs show the auditor that does. Scry has three channels today and a log is not one of them. The case for it is a developer who sets up none of the three, and is told nothing.
4. **The names:** `UseTrustedQueries`, `ExportTrusted`, `UnlistedQuery`, and for stage 2 `IUnlistedQueryPolicy`. Taken: these. "Trusted" is the word people will search for, and "unlisted" says what is known of a query without calling its sender hostile.
