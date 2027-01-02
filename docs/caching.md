# Caching and 304 Not Modified

By default, Scry caches nothing. Every query is executed, and every response is written in full. This means a response is never stale, but the server repeats its work whenever a client sends the same query twice and the database has not changed in between.

[304 Not Modified](https://www.keycdn.com/support/304-not-modified) is the standard solution. The server sends an `ETag` with a response, and the client sends it back as `If-None-Match` the next time. If nothing has changed, the server replies with a status and no body. This only saves work if the server can find out cheaply that nothing has changed. [Delta](https://github.com/SimonCropp/Delta) does this: it derives the `ETag` from the database's own change tracking, so the check takes one cheap read instead of running the query again.

In Scry, a query short enough to fit in a URL is sent with `GET`, and so is a [batch](batching.md) of them, so existing caches can identify the response, and `Scry.Server` writes the `ETag` and returns the `304`. The server cannot tell by itself whether anything has changed. A delegate set by the host answers that, and [`Scry.Server.Delta`](#the-freshness-source) supplies one in a single line. None of this is active until that delegate is set.

Caching helps a client that sends the same query again. A client that wants to know when the data changes uses a [live query](live-queries.md) instead. Delta works for both: `UseDeltaFreshness` tells the server that a query does not need to run, and `UseDeltaChanges` tells it when to run one again. A host can use either or both.


## Why a query is a URL

A cache, whether a browser's, a proxy's or a CDN's, decides what it can store from the method and the URL. Caches do not store `POST` responses, and a request body is not part of any cache key, so a query sent as a `POST` is invisible to every cache between the client and the server, whatever headers it carries.

So a query short enough is sent as `GET {endpoint}?q={encoded}`, where `q` is the serialized `QueryRequest` a `POST` would carry, compressed and then base64url-encoded ([`QueryUrl`](wire-format.md#the-url-form)). A batch is sent the same way, as `GET {endpoint}/batch?q={encoded}`. The URL identifies the response, which is what a cache needs, and a browser or proxy then handles the `304` as it would for any other URL.

This has three consequences:

**The query goes in the URL, not in a body on the `GET`.** A body would hold a query of any size, but a `GET` cannot carry one reliably. A browser refuses to send one, because the Fetch standard forbids content on a `GET`, which rules it out for a WASM client and for the explorer. Other clients can send one, but an intermediary is allowed to drop it. The server then receives a well-formed request with nothing to execute and returns 400, which the client cannot tell apart from a rejection it caused itself. That failure depends on infrastructure the client cannot see, and does not reproduce locally. A URL survives every hop.

**A URL has a length limit, so `POST` stays mapped.** Servers and proxies usually limit a request line to 8 KB, and the strictest hop rejects a longer one: as a 414 or a 400 depending on the deployment, or as a 404 from IIS, whose request filtering refuses a query string over 2,048 characters by default. The budget the server advertises, [`QueryUrlLimit`](server.md#limits), is 4,096 characters by default, well below the usual limit, and a longer query is sent as a body, which no cache stores. Compression keeps most requests far below it: the ten-query batch behind the [showcase](/showcase/docs/queries.md)'s dashboard is 7,233 characters of JSON, and 1,035 in its URL. An `IN` list reaches the limit soonest, since ids repeat little: about 600 seven-digit keys fit, or about 130 `Guid`s. Behind IIS's default request filtering, a query between 2,048 and 4,096 characters is refused as a URL and sent again as a body, one round trip later; the client then keeps its budget below the refused length ([Which transport a query gets](#which-transport-a-query-gets)). Setting `QueryUrlLimit` to 2,048 there saves that round trip.

**A URL is logged.** Everything in the request, including the constants a filter compares against, ends up in the access log of every hop and in the `Referer` of the page's next request. To keep a constant that is sensitive on its own, such as an account number or a person's id, out of URLs, mark its member [`[Sensitive]`](annotations.md#sensitive). A query that compares it against a constant is then sent as a `POST`, whatever its length, and so is a batch that holds such a query. Compression hides nothing: anyone who can read the URL can read the request.


The server also accepts [`QUERY`](https://www.rfc-editor.org/rfc/rfc10008.html), which was designed for this: a body of any size, on a method whose responses a cache may store. Scry's clients do not send it, because browsers do not store its responses yet. Edge and Chrome 159, Chromium 161 and Firefox 162 ask for the whole answer again every time, whatever `ETag`, `Last-Modified` or `Cache-Control` the last one carried, so for now a `QUERY` would cache nothing that a `POST` does not. Safari has not been tested. The server gives a `QUERY` response no `ETag` either, so a cache that did store one would have nothing to revalidate it with.


## Which transport a query gets

The client picks the transport for each query or batch before sending it, and has no setting for this: the host sets the length budget on the server, through `QueryUrlLimit`. Streamed and live queries and attachment fetches have no URL form, so they always use `POST`. Anything else uses `POST` only when it compares a `[Sensitive]` member against a constant, or when it is longer than the server's budget. A batch is one request, so the choice is made once for all of it: one query in it that needs a body makes the whole batch a body.

```mermaid
flowchart TD
    Q[A query or a batch to send] --> T{"Streamed, live,<br/>or an attachment fetch?"}
    T -- Yes --> P["POST<br/>no URL to identify it,<br/>so never cached, never conditional"]
    T -- No --> S{"Compares a Sensitive member<br/>against a constant?"}
    S -- Yes --> P
    S -- No --> L{"Encoded request within<br/>the server budget?"}
    L -- "No, or the budget is 0" --> P
    L -- Yes --> G["GET endpoint?q=encoded<br/>or endpoint/batch?q=encoded"]
    G --> R{What came back}
    R -- "405 Method Not Allowed" --> Z[Budget set to 0<br/>for the life of the client]
    R -- "400, 404, 414 or 431<br/>without Scry-Url-Limit" --> X["A hop in front refused the length:<br/>budget kept below it for the life of the client"]
    R -- "400 carrying RequiresBody" --> Y["The server marks something sensitive<br/>this client did not know about"]
    Z --> P
    X --> P
    Y --> P
    R -- Anything else --> D[Answered]
```

A client gets the 405 when it has not yet learned that the budget is `0` (on its first queries, or after the budget was lowered while the client was running), or when a gateway in front of the server blocks `GET`. Only a *stale* client gets `RequiresBody`: one generated before a member was marked. Neither needs a redeploy. Each response tells the client what to do instead, and the query still returns, one round trip later.

The `400, 404, 414 or 431` branch covers a server that advertises a longer budget than a proxy, a load balancer or IIS's request filtering in front of it allows. Every response Scry writes carries `Scry-Url-Limit`, its own rejections included, so a refusal without that header came from a hop and never reached the server. Those four statuses are what a hop returns for a URL that is too long, so the client resends the query as a body and from then on keeps its budget below the refused length, whatever budget the server advertises. Shorter queries keep the URL form and their caching. A 401 or 403 from a hop carries no header either, but the client does not retry it, since a body would be refused the same way. To save each client that first round trip, raise the hop's limit or lower [`QueryUrlLimit`](server.md#limits).

In each of these three cases the client retries a request at most once, and only from a URL to a body.


## What identifies a response

The ETag has to change whenever the bytes it stands for would change. Four things decide those bytes, and a fifth decides whether they would be sent at all:

| Part | Changes when | Read from |
| --- | --- | --- |
| Schema stamp | the queryable surface is redeployed | `ScryProcessor.SchemaStamp` |
| Freshness token | anything is written | `ScryOptions.QueryFreshness` |
| Query fingerprint | a different question is asked | a hash of the `q` parameter |
| Cache scope | a different caller asks | `ScryOptions.CacheScope` |
| Trusted queries | the host's [list](trusted-queries.md) changes, or starts or stops being enforced | a hash of what the list holds |

The fingerprint is a hash of the encoded request in the URL. That request *is* the query, so nothing needs parsing or normalizing first. The hash only makes it short, since `q` can run to thousands of characters and an ETag should not. Because the hash is of the encoded **bytes**, two spellings of the same query get different fingerprints, and so does one query compressed by two different libraries. That is the safe way for a cache key to be wrong: a miss costs a round trip, but a collision would cost correctness. In practice neither happens, since a cache belongs to one client, which spells and compresses a query the same way each time. The request includes its [wire version](wire-format.md#versioning), so a client on one version is never given an answer cached for another.

The list is there because a `304` is given without the query being read. A query taken off the list would otherwise go on being confirmed, to everyone who was answered before. Where no list is enforced the tag has no such part.

The tag is the schema stamp followed by an HMAC of the other parts, keyed with the server's [`CursorKey`](paging.md), or with a random per-process key if none is set. A tag stands for a response the server sent, so a caller must not be able to make one up. Yet a caller knows or can work out every part but the key: the stamp is a response header, the query is the caller's own URL, and a tag written in plain text would show the rest. Without the HMAC, a caller holding one tag could forge the tag of any other query and get a `304` for a query that was never decoded, validated or checked against a policy. Nodes that share a `CursorKey` accept each other's tags. A node with a different key answers another node's tag with a full response.

The server hashes the URL itself. No header carries a query hash from the client, so a client cannot claim to have sent anything other than its URL.

Delta's own ETag starts with the entry assembly's last write time, so any redeployment invalidates every entry. The schema stamp narrows that: a redeployment that leaves the queryable surface unchanged keeps cached responses valid. The stamp also means a client whose model has drifted never gets a 304. Its ETag holds the old stamp, so the comparison fails and the client gets a full response carrying the server's current stamp, which is what [drift detection](schema-versioning.md) reads.

The server parses `If-None-Match` as HTTP defines it, not as a plain string, with one exception. A list matches if any of its members does, and the comparison is the weak one RFC 9110 requires, so a tag that a proxy weakened on the way still matches instead of missing every time. The exception is `*`, which matches nothing: the RFC reads it as any current representation, which for a query would mean answering `304` to a query that was never decoded.


## The server half

Caching needs two server settings: `QueryFreshness`, which `UseDeltaFreshness` sets here, and `CacheScope`. The sample sets both:

<!-- snippet: deltaFreshness -->
<a id='snippet-deltaFreshness'></a>
```cs
// Repeating a query while nothing has been written is answered 304 rather than run again.
_.UseDeltaFreshness<SampleContext>();
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L86-L89' title='Snippet source file'>snippet source</a> | <a href='#snippet-deltaFreshness' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: grantsCacheScope -->
<a id='snippet-grantsCacheScope'></a>
```cs
_.CacheScope = context => $"sample-{context.RequestServices.GetRequiredService<RegionGrants>().Version}";
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L102-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-grantsCacheScope' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`QueryFreshness` is a delegate that returns a token for the current state of the data. While it is unset, which is the default, the server writes no `ETag` and answers every request in full. When the delegate returns null, only that request is answered in full, so a freshness source that cannot answer at the moment costs one full response rather than turning the feature off.

### When `CacheScope` is required

`CacheScope` identifies who a cached response belongs to. The URL does not identify the caller, so where a response can differ from one caller to the next, a server with `QueryFreshness` set **refuses to start** until `CacheScope` is set. Without that check, the mistake would show up in production, with no error: a browser profile outlives a sign-out, so the next user revalidates, matches, and receives the previous user's rows.

A response can differ by caller where a source:

- has a [row policy](policies.md), including one inherited from a base type and a [cached row policy](policies.md#when-the-decision-is-too-expensive-for-sql), or an [attachment policy](attachments.md#the-policy);
- has a `Can{X}` member that a policy decides: a targeted command with a [command policy](command-policies.md), a targeted command the [read-only policy](command-policies.md#a-server-that-takes-no-commands) gates (one not marked `WhileReadOnly`), or any targeted [capability](capabilities.md);
- can read a [masked member](masking.md), whether on itself, through a navigation or a collection, or on a subclass;
- is a [POCO source](server.md#poco-sources) supplied by a factory, which is given the request's services.

So can any query on a server that lets a policy decide which callers may lift the [query filters](query-filters.md) (`AllowIgnoringQueryFilters<TPolicy>`).

The check is server-wide: one such source anywhere in the model is enough, whatever a given query reads. `MapScry` makes it, since only its `GET` route answers conditionally; `EnsureReady` does not. A grant held outside the database needs a place in the scope too, even though no check can see it: see [The freshness token tracks only the database](#the-sharp-edges).


### The freshness source

The server needs a cheap way to find out whether anything has changed, and the answer depends on the store: a transaction log position, a change-tracking version, a counter in Redis. [Delta](https://github.com/SimonCropp/Delta) provides one for a database, and `Scry.Server.Delta` connects Delta to Scry.

`UseDeltaFreshness<TContext>()`, which the sample calls [above](#the-server-half), sets `QueryFreshness` to the change marker Delta's `GetLastTimeStamp` reads from the context's database: the transaction log's end position on SQL Server, `pg_last_committed_xact` on PostgreSQL. That is one read of a marker the database already keeps, in place of running the query and writing its rows. A marker that comes back empty answers that request in full rather than with an `ETag` that has a hole where its freshness should be. The marker moves for a write to anything at all; [What it costs](#what-it-costs) and [The sharp edges](#the-sharp-edges) say what follows from that.

Any other freshness source has the same shape: a delegate that returns a string, which changes when the data changes.

| Package | Use |
| --- | --- |
| [`Scry.Server.Delta`](https://nuget.org/packages/Scry.Server.Delta/) | `UseDeltaFreshness<TContext>()`. The sample uses this. |
| [`Delta`](https://nuget.org/packages/Delta/) | `UseDelta` for the app's own GET traffic — the host page, static assets, conventional endpoints. |
| [`Delta.SqlServer`](https://nuget.org/packages/Delta.SqlServer/) | Helpers for enabling and inspecting SQL Server change tracking. |


## The client half

In a browser, the browser is the client half. A query or a batch sent as a URL is an ordinary cacheable `GET`, so the browser stores the response, adds `If-None-Match` itself the next time, and turns the `304` back into the rows it already has, without the app seeing any of it. This is the main reason the query is sent as a URL.

The handler below does the same where there is no browser cache: in a console app, a service, or a test host. Without it, `ScryClient` sees a bare 304 as a response with no rows and throws a `ScryRequestException` with status 304. The sample uses it because its own tests run outside a browser.

It is a `DelegatingHandler` in the `HttpClient` pipeline under `ScryClient`. It sends `If-None-Match` when it repeats a query it has cached, and turns a 304 back into the cached response:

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

The handler goes in the named client's pipeline, and the store is a separate singleton. The factory replaces handlers every couple of minutes, so a store held by the handler would be lost with it:

<!-- snippet: clientCacheRegistration -->
<a id='snippet-clientCacheRegistration'></a>
```cs
services.AddSingleton<QueryCache>();
services.AddTransient<QueryCacheHandler>();
services
    .AddHttpClient("scry")
    .AddHttpMessageHandler<QueryCacheHandler>();
```
<sup><a href='/samples/Sample.WebClient/Program.cs#L46-L52' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientCacheRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Nothing above the handler changes: the app uses the same `ScryClient` and generated models, and gets the same rows.


## The exchange

Here a query sent as a URL is asked twice of a server with `QueryFreshness` set, along with what the [disclosure audit](disclosure-audit.md#caching) records where it is on. Three cases are left out, each always answered in full: a request carrying `Cache-Control: no-cache`, a freshness token that comes back null or empty, and an answer that returns a `[Sensitive]` member, which is sent with no `ETag` to send back.

```mermaid
sequenceDiagram
    participant Client as Client or its cache
    participant Server as MapScry GET route
    participant Freshness as QueryFreshness
    participant Sink as Disclosure audit sink

    Client->>Server: GET ?q=…
    Server->>Freshness: the current token
    Freshness-->>Server: token
    Note over Server: makes the ETag from the schema stamp, and an HMAC<br/>of the token, the URL's fingerprint and CacheScope
    Note over Server: no If-None-Match, so decodes, validates and runs the query
    opt the disclosure audit is on
        Server->>Sink: Append the answer's record
        Sink-->>Server: durable
        Note over Server: remembers what this URL's answer was recorded as
    end
    Server-->>Client: 200, ETag, the rows
    Client->>Server: GET ?q=…, If-None-Match with that ETag
    Server->>Freshness: the current token
    Freshness-->>Server: token
    Note over Server: makes the ETag again, and compares it with If-None-Match
    alt the tag does not match
        Note over Server: answers in full, as the first time
        Server-->>Client: 200, the new ETag, the rows
    else it matches, and the audit is off or remembers the query as left out of the record
        Server-->>Client: 304, ETag
    else it matches, and the audit remembers the query's record
        Server->>Sink: Append a Confirmed event, with no units
        Sink-->>Server: durable (a refusal is a 500 in place of the 304)
        Server-->>Client: 304, ETag
    else it matches, and the audit remembers nothing of the query
        Note over Server: answers in full, records and remembers it,<br/>as the first time
        Server-->>Client: 200, ETag, the rows
    end
```

Recorded at the socket with the audit off, the two requests look like this. Both are `GET`s with the query in `q`, shown decoded rather than compressed as it is sent. The first gets a full response with an `ETag`. The second sends the `ETag` back and gets only a status:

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
      Scry-Url-Limit: 4096,
      Scry-Wire-Version: 1
    },
    ResponseContent: {"version":1,"kind":"List","payload":[{"name":"Aaron"},{"name":"Alice"}],"stamp":"{scrubbed stamp}"}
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
      Scry-Url-Limit: 4096,
      Scry-Wire-Version: 1
    }
  }
]
```
<sup><a href='/samples/Sample.Tests/ConditionalQueryTests.ConditionalExchange.verified.txt#L1-L40' title='Snippet source file'>snippet source</a> | <a href='#snippet-ConditionalQueryTests.ConditionalExchange.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The ETag values are scrubbed from the snapshot because they depend on the database's log position. The 304 shows that the second request's tag matched the first response's.

The 304 also carries `Scry-Schema-Stamp`, because the server writes that header before comparing tags, so a client that reads the stamp from every response finds it on a hit too. On a hit it tells the client nothing new: the stamp is part of the ETag, so a drifted client's tag never matches. The handler above uses the stamp it cached only when a 304 arrives without one.


## What it costs

For a query sent as a URL, the server reads the freshness token first, on a hit and on a miss. The read is a lookup, not a scan, but it is not free. On a hit it replaces a query execution and a response serialization, which pays off in almost any read-heavy app and does not if the data changes on every request. A query sent in a body costs nothing extra, since the server skips the freshness read for it.


## The sharp edges

**A write is not always visible immediately.** On SQL Server, the log position Delta reads includes a commit only once the commit's log records are flushed. By default a commit waits for that flush, so the position has changed by the time the write returns, and the next query gets a full response. Under delayed durability the commit does not wait. The position lags behind the commit (by 15 to 160 milliseconds, measured on LocalDB), and within that window a client that has written can still be told its cached copy is current. EfLocalDb, which the sample runs on, forces delayed durability on the databases it creates, so the sample turns it back off at startup. A client that needs read-after-write consistency under delayed durability sends `Cache-Control: no-cache`, which skips the comparison and runs the query again.

**With the disclosure audit on, a `304` is recorded.** Telling a client that its copy is still current tells it something, so a server with the [disclosure audit](disclosure-audit.md#caching) on records each `304` as a confirmation before sending it, as [the exchange](#the-exchange) shows. A hit then costs one accepted record on top of the freshness read. If the record is kept in the database Delta watches, a recorded answer never gets a hit at all, because recording it changes the log position its `ETag` was made from. When using Delta, keep the record in a separate database.

**A command's save moves the token like any other save.** After a [command](commands.md) saves, every repeated query runs again, subject to the same lag under delayed durability. A screen that must read its own write as soon as the outcome arrives sends `no-cache`, or reads through a [live query](live-queries.md), which learns of the save immediately and makes no conditional GET. A command's own routes are never answered conditionally: a receipt and a caller's capabilities are sent `no-store`, and the sample's handler stores only URLs that carry a query.

**One token invalidates everything.** Any write changes the freshness token, so it invalidates the whole cache, not only the entries it affected. SQL Server's own writes count too: with Query Store on, SQL Server writes to the database when nothing else has, and each of those writes costs a re-execution. No stale rows are served, but this is why the trade fails on a write-heavy database.

**Anything a response varies by must be in the scope**, not only what [When `CacheScope` is required](#when-cachescope-is-required) lists. The next edge is the case no startup check can see. A client must also clear its own store on sign-in and sign-out.

**The freshness token tracks only the database.** A [cached row policy](policies.md#when-the-decision-is-too-expensive-for-sql) shows why that matters. Its decisions usually depend on authorization data stored somewhere else, so a changed grant does not change the token. Invalidating the policy is then not enough: a caller holding an `ETag` gets a `304`, the query never runs, and the caller keeps showing rows it no longer has access to. Put whatever the decisions depend on into `CacheScope`, as a version that changes when that data does. The sample does this with its grants version. Without it, revoking a region leaves the revoked rows on screen.

The same goes for anything else a policy reads outside the database, or keeps for a while after reading it. A [read-only policy](command-policies.md#a-server-that-takes-no-commands) that holds its answer for a second is an example: a query that reads a `Can{X}` member within that second is answered from the old state, under a token that has already moved, and nothing moves it again. The showcase puts its month-end freeze in the scope for this reason.

**A batch is confirmed or answered whole.** It has one URL and one `ETag`, so a `304` says that every answer in it still stands. It follows that whatever keeps one answer out of a cache keeps out all of them. A batch is sent `no-store` with no `ETag` where any query in it returns a `[Sensitive]` member, where any entry was refused or failed, and where its answer grew past `ResponseSpillThreshold` while entries were still to run. Send a query that returns a sensitive member on its own, beside the batch, and the rest of the page can be kept.

**A moment in a query makes a new URL.** A query that compares a date with the current time is a different query each time it is asked, so nothing kept of one visit serves the next. Cut the moment to the minute, the hour or the day, whichever the page can stand.

**A 304 skips the policies.** No policy runs on a hit, so a 304 lacks any response header a policy writes. A client that reads such a header has to treat its absence as "unchanged" rather than "gone".

**A 304 is not measured against the limits on an answer.** It sends no rows, so a client that holds a list from before [`MaxListRows`](server.md#rows-in-a-list) or `MaxResponseBytes` was lowered is still told that its copy is current. The list is refused the next time the data changes and the query runs. A refusal has no `ETag`, so raising the limit takes effect at once.

**A denied query is never cached.** Where a policy is set to [fail the request](policies.md#what-a-denied-row-produces) rather than hide the row, the 403 carries `Cache-Control: no-store` and no `ETag`, so it is neither stored nor revalidated. `CacheScope`, which every source with a policy already requires, keeps a *successful* response from reaching another caller.

**A later page is confirmed like the first, unless its ordering is sensitive.** A page carries the same [cursors](paging.md#why-a-page-has-one-cursor) each time it is asked for, so the page after it, and the page before, are the same URLs and their `ETag`s can match. Where the query is ordered by a [`[Sensitive]`](annotations.md#sensitive) member, each cursor is sealed differently on purpose, and every page after the first is answered in full.

**A request in a body is never answered conditionally.** A query or a batch too long for a URL, or one that `[Sensitive]` keeps out of one, gets no ETag and no 304, for the reason [Why a query is a URL](#why-a-query-is-a-url) gives. It is answered exactly as it would be with caching off.

**A result with a sensitive member stays off disk.** A query that compares a [`[Sensitive]`](annotations.md#sensitive) member against a constant stays out of URLs, as [above](#why-a-query-is-a-url); a result containing one is sent with `Cache-Control: no-store` and no `ETag`, so it ends up on no disk. That rule matters because `private, no-cache` **does store**: it means revalidate before reuse, not do not keep. The server sets `no-store` itself rather than relying on the client to skip storing the result. A query with no `Select` returns every member of the row type it ends on (the derived type after an `OfType`, the collection's element after a `SelectMany`), so it falls under that rule without naming a sensitive member.

**A URL response is cacheable, so the server states who may keep it.** Every response to a `GET` carries `Cache-Control: private, no-cache`, and both directives matter. `private` keeps CDNs and shared proxies from storing it: [policies](policies.md) can shape rows by caller, so the same URL can return different rows to two principals, and a shared cache keyed on the URL alone would give one of them the other's rows. `no-cache` makes a stored copy revalidate rather than expire on a guess. Without a directive, a browser may invent a freshness lifetime and serve stale rows without checking. An app whose rows do not vary by caller can relax this in a layer above the endpoint. No other app should.

**The sample's handler caches only JSON.** A [multipart](wire-format.md#binary-transfer) response carries binary parts alongside its envelope, and caching it would mean buffering it whole, so the handler passes it through untouched. The server still gives it an ETag, so a client that wants to cache it has to do so itself.

**The store needs a limit.** The sample's store is an unbounded dictionary, which suits a page that sends the same handful of queries. A production store needs an eviction policy such as LRU, or a cap on the bytes it holds.


## Other options

Not every app needs this. Consider these first:

- **Nothing.** A query that runs in single-digit milliseconds against a warm database gains little from caching, which costs a freshness read per request and brings the stale-data cases listed under [the sharp edges](#the-sharp-edges). That is why `QueryFreshness` is unset by default.
- **Delta's `UseDelta`, on the app's own GET traffic.** The Blazor host page, static assets, and any conventional endpoints get the same treatment from one line and no client-side work, because the browser already implements the client half.
- **A client cache with a fixed lifetime and no server involvement.** If a response a few seconds old is fresh enough, a client that reuses it for a fixed window skips the round trip entirely, where a 304 only makes it cheaper.
