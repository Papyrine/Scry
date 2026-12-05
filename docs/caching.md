# Caching and 304 Not Modified

Scry caches nothing. Every query is executed, and every response is written in full. That is the right default, but it is wasteful whenever a client sends the same query twice and the database has not changed in between.

[304 Not Modified](https://www.keycdn.com/support/304-not-modified) is the standard solution. The server sends an `ETag` with a response, and the client sends it back as `If-None-Match` the next time. If the server can cheaply prove that nothing has changed, it replies with a status and no body. The hard part is the proof. [Delta](https://github.com/SimonCropp/Delta) is a small library that provides it: an `ETag` derived from the database's own change tracking, so checking whether anything has changed takes one cheap read instead of running the query again.

Scry supports all of this. A query short enough to fit in a URL is sent with `GET`, so existing caches can identify the response. `Scry.Server` writes the `ETag` and returns the `304`. The one thing the server cannot know, whether anything has changed, comes from a delegate the host provides, and [`Scry.Server.Delta`](#the-freshness-source) provides one in a single line. None of it is active until that delegate is set.

This page covers a client that sends the same query again. A client that wants to be notified instead, such as a screen that should update when the data changes, needs a [live query](live-queries.md), which uses the same proof the other way round. `UseDeltaChanges` uses the database's change marker to tell the server when to run a query again, while `UseDeltaFreshness` uses it to tell the server that a query does not need to run. A host can use both.


## Why a query is a URL

A cache (the browser's, a proxy's, a CDN's) decides what it can store from the method and the URL, before it looks at anything else. None of them cache a `POST`, and a request body is not part of any cache key, so a query sent as a `POST` is invisible to every cache between the client and the server, whatever headers it carries.

So a query that fits is sent as `GET {endpoint}?q={encoded}`, where `q` is the same serialized `QueryRequest`, base64url-encoded ([`QueryUrl`](wire-format.md#the-url-form)). The URL identifies the response, which is what a cache needs, and `304` works the way it does everywhere else on the web, instead of being something both ends have to implement by hand.

This has three consequences:

**The request is sent in the URL, not as content on the GET.** A body could hold any query at any size, but it cannot be used. A browser refuses to send one: the Fetch standard forbids content on `GET`, which rules it out for a WASM client and for the explorer. A desktop or console client is not bound by that rule, but the next reason applies everywhere. An intermediary is allowed to drop the content of a `GET`. The server then still receives a well-formed request, with the same method and URL, but nothing to execute, so it returns 400. The client sent a complete request and cannot tell that 400 from a rejection it caused itself. The failure is silent, depends on infrastructure the client cannot see, and does not reproduce locally. A URL, by design, survives every hop.

**A URL has a length limit, so `POST` stays mapped.** The usual server and proxy limit on a whole request line is 8 KB. A longer request is rejected by whichever hop is strictest, as a 414 or a 400 depending on the deployment, or as a 404 from IIS, whose request filtering refuses a query string longer than 2,048 characters by default. `QueryUrl.MaxLength` is set well below the usual limit. A query longer than that is sent as a body, exactly as before, and no cache is involved. An `IN` list is the easiest way to reach the limit: a few hundred ids is enough.

**A URL is logged.** Everything in the request, including the constants a filter compares against, ends up in the access log of every hop and in the `Referer` of the page's next request. Keep a query on `POST`, whatever its length, if its constants are sensitive on their own, such as an account number or a person's id.


## Which transport a query gets

The client chooses, per query, before it sends anything. The client has no setting for this. A host sets the budget on the server, through `QueryUrlLimit`. Each branch below depends on a fact about the query or about what the server reported. Apart from the kinds of request that have no URL form at all, a query goes to `POST` for one of the two things a URL cannot carry safely: a comparison against a `[Sensitive]` member, whose value would otherwise reach access logs, and a query longer than the server's budget.

```mermaid
flowchart TD
    Q[A query to send] --> T{"Streamed, live, batched,<br/>or an attachment fetch?"}
    T -- Yes --> P["POST<br/>no URL to identify it,<br/>so never cached, never conditional"]
    T -- No --> S{"Compares a Sensitive member<br/>against a constant?"}
    S -- Yes --> P
    S -- No --> L{"Encoded query within<br/>the server budget?"}
    L -- "No, or the budget is 0" --> P
    L -- Yes --> G["GET endpoint?q=encoded"]
    G --> R{What came back}
    R -- "405 Method Not Allowed" --> Z[Budget set to 0<br/>for the life of the client]
    R -- "400, 404, 414 or 431<br/>without Scry-Url-Limit" --> X["A hop in front refused the length:<br/>budget kept below it for the life of the client"]
    R -- "400 carrying RequiresBody" --> Y["The server marks something sensitive<br/>this client did not know about"]
    Z --> P
    X --> P
    Y --> P
    R -- Anything else --> D[Answered]
```

The 405 reaches a client that has not yet learned that the budget is `0` (on its first queries, or after the budget is lowered while it is running), or one behind a gateway that blocks `GET`. The `RequiresBody` flag reaches only a *stale* client: one generated before a member was marked. Neither needs a redeploy to recover. Each response tells the client what to do instead, and the query still returns, one round trip later.

The `400, 404, 414 or 431` branch covers a server whose advertised budget is too high for the hops in front of it: some proxy, load balancer or IIS's request filtering does not honour it. Every response Scry writes carries `Scry-Url-Limit`, including its own rejections, so a refusal without that header never reached the server. Those four statuses are the ones a hop returns for a URL that is too long, so the client treats them as a refusal of the length. The client resends that query as a body, and from then on keeps its budget below the refused length, and the server's advertised budget cannot raise it again. Shorter queries keep the URL form and their caching. A 401 or 403 carries no header either, but a body would be refused in the same way, so the client does not retry it. Raise the hop's limit or lower [`QueryUrlLimit`](server.md#options) to save each client that first round trip.

Each of the three retries a query at most once, and only ever from a URL to a body.



## What identifies a response

The ETag has to change whenever the bytes it stands for would change. Four things decide those bytes:

| Part | Changes when | Read from |
| --- | --- | --- |
| Schema stamp | the queryable surface is redeployed | `ScryProcessor.SchemaStamp` |
| Freshness token | anything is written | `ScryOptions.QueryFreshness` |
| Query fingerprint | a different question is asked | a hash of the `q` parameter |
| Cache scope | a different caller asks | `ScryOptions.CacheScope` |

The fingerprint costs nothing to compute: the encoded request in the URL *is* the query, so hashing it identifies the query exactly. It is hashed only to make it shorter, since `q` can run to thousands of characters and an ETag should be a handful. Because the hash is of the encoded **bytes**, two spellings of the same query miss rather than collide, which is the safe direction for a cache key: a miss costs a round trip, but a collision would cost correctness.

The four parts are not written into the tag side by side. The tag is the schema stamp plus an HMAC of the other three, keyed with the server's [`CursorKey`](paging.md), or with a random key of the process's own if none is set. A tag stands for a response the server sent, so a caller must not be able to create one. Yet every part except the key is something a caller knows or can compute: the stamp is a response header, the query is the caller's own URL, and any genuine tag carries the rest. Without the signature, a caller holding one tag could create the tag of any other query, and get a `304` for a query that was never decoded, validated or checked against a policy. A server farm whose nodes share a `CursorKey` also shares its tags. If the nodes do not share a key, a tag from another node gets a full response.

No part of the tag comes from the client's own description of what it sent. No header carries a query hash, and nothing reads one. A client cannot present its request as anything other than its URL, because the server hashes the URL itself.

Delta's own ETag starts with the entry assembly's last write time, so any redeployment invalidates every entry. The schema stamp is a narrower version of the same idea: a redeployed binary that left the queryable surface unchanged keeps its caches warm. It also means a client whose model has drifted can never get a 304. The stamp in its ETag is the old one, so the comparison fails and the client gets a full response carrying the server's current stamp, which is what [drift detection](schema-versioning.md) reads.

`If-None-Match` is compared the way HTTP defines it, not as a plain string. A list matches if any of its members does. `*` matches nothing: the RFC reads it as any current representation, which for a query would mean answering `304` to a query that was never decoded. The comparison is the weak one RFC 9110 requires, so a tag that a proxy weakened along the way still matches, instead of turning every hit into a permanent miss.


## The server half

The server needs two settings and nothing else:

<!-- snippet: serverRegistration -->
<a id='snippet-serverRegistration'></a>
```cs
services
    .AddScry<SampleContext>(_ =>
    {
        // Holiday is a [QueryablePoco]: it has no table, so the server supplies its rows. Every
        // [QueryablePoco] type must be registered here or AddScry throws at startup.
        _.AddPocoSource(_ => Holiday.Seed());
        // Department.Handbook and Employee.Photo are [Attachment]s, and one exposed without a
        // check is a startup failure. Registered here rather than by [AttachmentWith] because
        // the model project references the annotations alone and has no server type to name.
        _.AddAttachmentPolicy<Department, HandbookPolicy>();
        _.AddAttachmentPolicy<Employee, PhotoPolicy>();
        _.MaxPageSize = 200;

        // A row policy whose decision is too slow to run per row in SQL, so it runs in C# and
        // the server remembers what it answered. Revision is what tells it a row has changed
        // and needs deciding again — see /docs/policies.md and the /permissions page.
        _.AddCachedPolicy<Order, long, RegionAccessPolicy>(_ => _.Revision);

        // Repeat a query while nothing has been written and the answer is a 304 rather than a
        // re-execution. Optional, and off until a freshness source says how to tell — see
        // /docs/caching.md.
        _.UseDeltaFreshness<SampleContext>();

        // What a cached response belongs to. This server has sources whose answers depend on
        // who asked — the row policy above, and Department.Handbook's attachment check — and
        // MapScry refuses to start without this. The sample has no sign-in, so the caller
        // half is a constant; a real app returns its tenant or its principal, and a client
        // signing in as someone else is then never handed the previous one's rows.
        //
        // The grants version is the other half, and is the part worth copying. A response
        // varies by what the caller is allowed to see, and QueryFreshness only watches the
        // database — so a grant changing outside it would move nothing, and a cache holding
        // the old rows would go on answering with rows the caller has since lost.
        _.CacheScope = _ => $"sample-{_.RequestServices.GetRequiredService<RegionGrants>().Version}";

        // Live queries: the /live pages. Off until a server says how many it will hold open,
        // which is also what maps the route — see /docs/live-queries.md.
        _.MaxSubscriptions = 100;

        // The interceptor above reports this server's own saves, at once and by entity. This
        // watches the database's change marker for everything it cannot see: a bulk update,
        // another node, a script run by hand.
        _.UseDeltaChanges<SampleContext>();

        // Commands: the /commands page and the /live pages' Reprice. Off until a server says
        // how many it will have in flight, which is also what maps the routes — see
        // /docs/commands.md.
        _.UseSampleCommands();

        // An AI agent's way in: the schema, queries and commands over MCP, at /mcp. Off
        // until a server says what an agent may do — see /docs/mcp.md.
        _.Mcp = ScryMcpAccess.ReadWrite;
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L59-L119' title='Snippet source file'>snippet source</a> | <a href='#snippet-serverRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`QueryFreshness` returns a token for the point the rows are current as of. When it is null, the default, the server writes no `ETag` and answers no request conditionally, so a server that never sets it returns every response in full. If the delegate returns null, only that one request skips the check; the feature stays on. So a freshness source that cannot answer at the moment falls back to a full response.

`CacheScope` identifies who a cached response belongs to. Where it matters, it is required. A source's rows depend on the caller when any of these holds:

- it has a [row policy](policies.md) or an [attachment policy](attachments.md)
- it has a [capability](commands.md#what-a-caller-may-do) that a command policy or a [capability policy](capabilities.md) decides
- it can read a [masked member](masking.md)
- it is a [POCO source](server.md#poco-sources) supplied by a factory

The URL does not identify the caller, so in any of these cases `MapScry` **refuses to start** until the host sets what a cached response is scoped to. The failure is loud at startup because the alternative is silent in production: a browser profile outlives a sign-out, so the next user revalidates, matches, and receives the previous user's rows.


### The freshness source

The hard part is finding out cheaply whether anything has changed, and there is no single answer: a transaction log position, a change-tracking version, a counter in Redis. [Delta](https://github.com/SimonCropp/Delta) solves it for a database, and `Scry.Server.Delta` connects Delta to Scry:

<!-- snippet: useDeltaFreshness -->
<a id='snippet-useDeltaFreshness'></a>
```cs
/// <summary>
/// Answers a repeated query with <c>304 Not Modified</c> while nothing has been written, by
/// reading <typeparamref name="TContext"/>'s own change marker through Delta's
/// <c>GetLastTimeStamp</c> — the transaction log's end position on SQL Server,
/// <c>pg_last_committed_xact</c> on PostgreSQL.
/// </summary>
/// <remarks>
/// <para>
/// One read of a marker the database already maintains, in place of executing the query and
/// writing its rows. That trade pays in almost any read-heavy app and does not pay where the data
/// changes on every request, since the marker moves for a write to anything at all.
/// </para>
/// <para>
/// On SQL Server the marker counts a commit once its log records are flushed. A commit waits for
/// that flush by default, so the marker has moved by the time a write returns. Under delayed
/// durability it does not wait: the marker trails the commit, by tens of milliseconds and
/// sometimes more, and inside that window a client that has just written can be told its copy is
/// still current. A client that needs read-after-write there sends
/// <c>Cache-Control: no-cache</c>, which skips the comparison and re-executes.
/// </para>
/// <para>
/// Where any source carries a row or attachment policy, its rows depend on who asked, and
/// <see cref="ScryOptions.CacheScope"/> has to say what a cached response belongs to.
/// <c>MapScry</c> refuses to start otherwise.
/// </para>
/// </remarks>
public ScryOptions UseDeltaFreshness<TContext>()
    where TContext : DbContext
{
    options.QueryFreshness = async (context, cancel) =>
    {
        var data = context.RequestServices.GetRequiredService<TContext>();
        var timeStamp = await data.GetLastTimeStamp(cancel);

        // A marker that says nothing identifies nothing, so the request is answered in full rather
        // than with an ETag that has a hole where its freshness should be.
        if (timeStamp.Length == 0)
        {
            return null;
        }

        return timeStamp;
    };

    return options;
}
```
<sup><a href='/src/Scry.Server.Delta/ScryDeltaExtensions.cs#L11-L58' title='Snippet source file'>snippet source</a> | <a href='#snippet-useDeltaFreshness' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Any other freshness source has the same shape: a delegate that returns a string, which changes when the data changes.

| Package | Use |
| --- | --- |
| [`Scry.Server.Delta`](https://nuget.org/packages/Scry.Server.Delta/) | `UseDeltaFreshness<TContext>()`. The sample uses this. |
| [`Delta`](https://nuget.org/packages/Delta/) | `UseDelta` for the app's own GET traffic — the host page, static assets, conventional endpoints. |
| [`Delta.SqlServer`](https://nuget.org/packages/Delta.SqlServer/) | Helpers for enabling and inspecting SQL Server change tracking. |


## The client half

In a browser, most of the client half already exists. A query sent as a URL is an ordinary cacheable `GET`, so the browser stores the response, adds `If-None-Match` itself the next time, and turns the `304` back into the rows it already has. The app sees none of this. That is the whole reason the request is a URL.

The handler below adds the same behaviour where there is no browser cache: in a console app, a service, or a test host. The sample needs it because its own tests run outside a browser, and because without it `ScryClient` treats a bare 304 as what it is at that layer: a response with no rows, raised as a `ScryRequestException` with status 304.

It is a `DelegatingHandler` below the client. It sends `If-None-Match` when it repeats a query it has cached, and rebuilds the response that a 304 stands for:

<!-- snippet: clientCacheHandler -->
<a id='snippet-clientCacheHandler'></a>
```cs
public sealed class QueryCacheHandler(QueryCache cache) :
    DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        Cancel cancel)
    {
        if (Key(request) is not { } key)
        {
            return await base.SendAsync(request, cancel);
        }

        var cached = cache.Get(key);
        if (cached is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", cached.ETag);
        }

        var response = await base.SendAsync(request, cancel);

        if (response.StatusCode == HttpStatusCode.NotModified &&
            cached is not null)
        {
            cache.RecordHit();
            return Replay(request, response, cached);
        }

        cache.RecordMiss();

        // Nothing to store: either the server is not offering ETags, or this is a response that
        // cannot be replayed from bytes held in memory.
        if (response.Headers.ETag?.ToString() is not { } etag ||
            response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return response;
        }

        var body = await response.Content.ReadAsByteArrayAsync(cancel);
        cache.Store(key, new(etag, body, "application/json", Stamp(response)));

        // The content has been read to the end, so the response is handed back over the bytes rather
        // than over the stream they came out of.
        return WithBody(request, response, body, "application/json");
    }
```
<sup><a href='/samples/Sample.WebClient/QueryCacheHandler.cs#L13-L58' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientCacheHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The handler is registered in the named client's pipeline, and the store is registered separately. The factory rotates handlers every couple of minutes, and a cache that rotated with them would lose everything:

<!-- snippet: clientCacheRegistration -->
<a id='snippet-clientCacheRegistration'></a>
```cs
services.AddSingleton<QueryCache>();
services.AddTransient<QueryCacheHandler>();
services
    .AddHttpClient("scry")
    .AddHttpMessageHandler<QueryCacheHandler>();
```
<sup><a href='/samples/Sample.WebClient/Program.cs#L36-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientCacheRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Above the handler nothing changes: the same `ScryClient`, the same generated models, the same rows.


## The exchange

Here are two identical queries, recorded at the socket. Both are `GET`s with the query in `q`, shown here decoded, since what is actually sent is base64url. The first gets a full response with an `ETag`. The second sends the `ETag` back and gets only a status:

<!-- snippet: ConditionalQueryTests.ConditionalExchange.verified.txt -->
<a id='snippet-ConditionalQueryTests.ConditionalExchange.verified.txt'></a>
```txt
[
  {
    RequestUri: {
      Path: http://localhost/api/query,
      Query: {
        q: {"version":1,"root":"Employee","pipeline":[{"$type":"where","predicate":{"$type":"binary","op":"AndAlso","left":{"$type":"member","path":"Active"},"right":{"$type":"binary","op":"Equal","left":{"$type":"member","path":["Department","Name"]},"right":{"$type":"const","value":"Engineering","tag":"String"}}}},{"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},{"$type":"select","projection":{"members":["Name"]}}],"stamp":"{scrubbed stamp}"}
      }
    },
    RequestMethod: GET,
    ResponseStatus: OK 200,
    ResponseHeaders: {
      Cache-Control: no-cache, private,
      ETag: {Scrubbed},
      Scry-Schema-Stamp: {Scrubbed},
      Scry-Url-Limit: 4096
    },
    ResponseContent: {"version":2,"kind":"List","payload":[{"name":"Aaron"},{"name":"Alice"}],"stamp":"{scrubbed stamp}"}
  },
  {
    RequestUri: {
      Path: http://localhost/api/query,
      Query: {
        q: {"version":1,"root":"Employee","pipeline":[{"$type":"where","predicate":{"$type":"binary","op":"AndAlso","left":{"$type":"member","path":"Active"},"right":{"$type":"binary","op":"Equal","left":{"$type":"member","path":["Department","Name"]},"right":{"$type":"const","value":"Engineering","tag":"String"}}}},{"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},{"$type":"select","projection":{"members":["Name"]}}],"stamp":"{scrubbed stamp}"}
      }
    },
    RequestMethod: GET,
    RequestHeaders: {
      If-None-Match: {Scrubbed}
    },
    ResponseStatus: NotModified 304,
    ResponseHeaders: {
      Cache-Control: no-cache, private,
      ETag: {Scrubbed},
      Scry-Schema-Stamp: {Scrubbed},
      Scry-Url-Limit: 4096
    }
  }
]
```
<sup><a href='/samples/Sample.Tests/ConditionalQueryTests.ConditionalExchange.verified.txt#L1-L38' title='Snippet source file'>snippet source</a> | <a href='#snippet-ConditionalQueryTests.ConditionalExchange.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The ETag values are scrubbed from the snapshot because they depend on the database's log position. The 304 proves that the two match.

The 304 also carries `Scry-Schema-Stamp`, because the header is written before the comparison is made. So a client that reads the stamp from every response reads it from a hit too. On a hit the stamp tells the client nothing new: the stamp is part of the ETag, so a drifted client's tag never matches and it gets a full response. The handler above falls back to the stamp it cached only when a 304 arrives without one.


## What it costs

For a query sent as a URL, the server reads the freshness token before doing anything else. That read is cheap (a lookup, not a scan) but not free, and it happens whether or not the request turns out to be a hit. The trade is one lookup against one query execution and one response serialization. It pays off in almost any read-heavy app, and does not pay off if the data changes on every request. A query sent in a body pays nothing, since it is never answered conditionally.


## The sharp edges

**A write is not always visible immediately.** On SQL Server, the log position Delta reads includes a commit only once the commit's log records are flushed. By default a commit waits for that flush, so the position has changed by the time the write returns, and the next query gets a full response. Under delayed durability the commit does not wait. The position lags behind the commit (by 15 to 160 milliseconds where it was measured, on LocalDB), and within that window a client that has written can still be told its cached copy is current. EfLocalDb, which the sample runs on, forces delayed durability on the databases it creates, so the sample turns it back off at startup. A client that needs read-after-write consistency under delayed durability sends `Cache-Control: no-cache`, which skips the comparison and runs the query again. That is the standard way out, and the server honours it. Beyond that, this approach suits data that is updated rarely compared with how often it is read, which is the assumption Delta states explicitly.

**With the disclosure audit on, a `304` is recorded.** Telling a client that its copy is still current tells it something, so a server with the [disclosure audit](disclosure-audit.md#caching) on records each `304` as a confirmation before sending it. If the server remembers nothing of the query to record the confirmation from, it sends a full response instead. A hit then costs one accepted record, where it otherwise costs nothing. If the record is kept in the database Delta watches, a recorded answer never gets a hit at all, because recording it changes the log position its `ETag` was made from. When using Delta, keep the record in a separate database.

**A command's write is a write like any other.** Whatever a [command](commands.md) saves changes the freshness token, as any save does. So a repeated query that the command affected runs again once the token changes, subject to the same lag where there is one. A screen that needs to read its own write as soon as the outcome arrives either sends `no-cache` or reads through a [live query](live-queries.md), which learns of the save immediately and never makes a conditional GET at all. A command's own routes are never answered conditionally: a receipt and a caller's capabilities are sent `no-store`, and the sample's handler stores only URLs that carry a query.

**One token invalidates everything.** A write to anything at all changes the freshness token, so it invalidates the whole cache, not only the entries that write affected. SQL Server's own writes count too: with Query Store on, SQL Server writes to the database even when no one else has written anything, and each of those writes costs a re-execution as well. This is correct behaviour, and it is the reason the trade fails on a write-heavy database.

**Anything a response varies by must be in the scope.** A [row policy](policies.md) that limits rows to a tenant, an [attachment policy](attachments.md) that decides per principal, a `Can…` [capability](commands.md#what-a-caller-may-do) that a command policy or a [capability policy](capabilities.md) decides per caller, or a [masked member](masking.md), each makes two identical queries produce different bytes for different callers, and the URL does not identify the caller. That information goes in `CacheScope`, and a server with such a source will not start without it. For the same reason, a client must clear its own store on sign-in and sign-out.

**The freshness token only tracks the database.** A [cached row policy](policies.md#when-the-decision-is-too-expensive-for-sql) is the clearest case. Its decisions usually depend on authorization data stored somewhere else, so a changed grant does not change the token at all. Invalidating the policy is then not enough. A caller holding an `ETag` gets a `304`, the query never runs, and the caller keeps showing rows it no longer has access to. Put whatever the decisions depend on into `CacheScope`, as a version that changes when that data does. The sample does exactly that, and the failure is worth seeing once: without it, revoking a region leaves the revoked rows on screen.

**A 304 skips the policies.** Nothing runs on a hit, which is the point, so a response header that a policy writes is missing from a 304. A client that reads such a header has to treat its absence as "unchanged" rather than "gone".

**A denied query is never cached.** Where a policy is set to [fail the request](policies.md#what-a-denied-row-produces) rather than hide the row, the 403 carries `Cache-Control: no-store` and no `ETag`, so it is neither stored nor revalidated. The *successful* response is kept from reaching the next caller by the same `CacheScope` that every source with a policy already requires.

**A query in a body is never answered conditionally.** A query too long for a URL, or one that `[Sensitive]` keeps out of a URL, gets no ETag and no 304. It is answered exactly as it would be with none of this configured. This is the same fact seen from the other side: a cache identifies a response by its URL, and a query sent in a body has none.

**A sensitive member affects both halves.** If a query compares a constant against a member the model marks [`[Sensitive]`](annotations.md), the query is sent as a body, so nothing ends up in a log. A result containing a sensitive member is sent with `Cache-Control: no-store` and no `ETag`, so nothing ends up on a disk. The second point matters, because `private, no-cache` **does store**: it means revalidate before reuse, not do not keep. The server sets `no-store` whatever the client assumed, which makes it a control rather than a convention. A query with no `Select` returns every member of the row type it ends on (the derived type after an `OfType`, the collection's element after a `SelectMany`), so it falls under that rule without naming a sensitive member.

**A URL response is cacheable, so the server states who may keep it.** Every response to a `GET` carries `Cache-Control: private, no-cache`, and both directives matter. `private` keeps CDNs and shared proxies from storing it. Rows are shaped by [policies](policies.md) that read the request, so the same URL can return different rows to two principals, and a shared cache keyed on the URL alone would give one of them the other's rows. `no-cache` makes a stored copy revalidate rather than expire on a guess. Without a directive, a browser is free to invent a freshness lifetime and serve stale rows without checking. An app whose rows really do not vary by caller can relax this in a layer above the endpoint; no other app should.

**The client cannot cache every response.** The sample's handler stores only `application/json` responses. A [streamed](querying.md#streaming-rows) result is meant to be read a row at a time, and a [multipart](wire-format.md#binary-transfer) one carries binary parts alongside its envelope. Caching either one means buffering it whole, so the handler passes both through untouched. The server still gives them an ETag, so a client that wants to cache them needs a strategy of its own.

**It is a cache, so it needs a limit.** The sample's cache is an unbounded dictionary, which suits a page that sends the same handful of queries. A real one needs an LRU policy, or a cap on the bytes stored.


## The simpler options

Not every app needs this. Consider these first:

- **Nothing.** A query that runs in single-digit milliseconds against a warm database does not need a caching layer. This one costs a freshness read per request, and adds two places where stale data can hide. That is why `QueryFreshness` is unset by default.
- **Delta's `UseDelta`, on the app's own GET traffic.** The Blazor host page, static assets, and any conventional endpoints get the same treatment from one line and no client-side work, because the browser already implements the client half.
- **A shorter-lived client cache with no server involvement.** If "the last few seconds" is fresh enough, a client that reuses a response for a fixed window skips the round trip entirely rather than shortening it.
