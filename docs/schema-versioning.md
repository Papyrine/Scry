# Schema versioning

A Scry server serves one query surface at a time, and keeps no older version of it alive. Every request and response carries a [schema stamp](#the-two-version-axes), a hash of that surface, so a deployed client generated against an older model notices the drift and can offer a reload, and a query that does break is reported as `ScryStaleClientException`. A rename can be bridged for a while with `[PreviousNames]`; any other incompatible change needs clients to regenerate.

This page covers [what moves the stamp](#the-two-version-axes), [detecting a stale client](#detecting-a-stale-client), [when the break arrives](#when-the-break-arrives), and [what is not handled](#what-is-not-handled). [The versioning spectrum](#the-versioning-spectrum), at the end, compares this choice with the other ways an API can treat older clients.


## The two version axes

A Scry deployment has two independent version axes, both documented in [Wire format](wire-format.md):

- The **[wire version](wire-format.md#versioning)** covers the *format* — the shape of the request and response. The server rejects a request whose version is newer than its own, and a client refuses an answer whose version is newer than its own.
- The **[schema stamp](wire-format.md#schema-stamp)** covers the *model* — the allow-listed surface a client was generated against. It is sent on every request and every response.

The wire version is a hard compatibility gate. The schema stamp is softer: a mismatch is not an error, but a deployed client can use it as a signal that it has drifted from the server. This page covers the client-side API for that, which also reports a server whose wire version is newer than the client's.

The stamp changes when the surface a client was built against changes, or when what a client is allowed to do with it changes. It is a hash of the same names and types the generated client is written from, so these change it:

- Adding, removing or renaming a source, or changing its kind (entity, view or POCO). Renaming an opted-in CLR type changes it too, even behind a fixed [`Name`](annotations.md#naming-a-source), since its query model is named after the type.
- Adding, removing, renaming or retyping an exposed member, or giving a type a different allow-listed base.
- Adding, removing or renaming an enum member, changing a member's value, or changing the enum's underlying type or `[Flags]`.
- Adding or removing an [`[Attachment]`](attachments.md), or changing the key it is fetched by.
- [`[Sensitive]`](annotations.md#sensitive). A client generated before a member was marked still sends a query comparing it with a constant as a URL. The server refuses the URL, and the client sends the same request again as a body ([When the break arrives](#when-the-break-arrives)), so each such query costs an extra round trip until the client is regenerated. The stamp change reports that as staleness rather than leaving it a mystery.
- [`[Masked]`](masking.md) on a value type. The generator then declares the member nullable, because a hidden value reads as null.
- Adding, removing or renaming a [command](commands.md), or changing its target, its payload, the properties that carry its target's key, or its result. Its capability member changes the stamp too, because it is an ordinary member of its target's query model.
- Adding, removing or renaming a [capability](capabilities.md), or changing its target.

These do not change it:

- [`[Obsolete]`](annotations.md#obsolete). An obsolete member is still allowed, validated and executed, so including it in the hash would report every deployed client as stale over a note.
- [`[PreviousNames]`](annotations.md#renaming), which the server alone reads. The rename itself still changes the stamp, so a client generated before it is told it is behind.
- [`[BinaryTransfer]`](wire-format.md#binary-transfer), which changes how a value is sent, not its type.
- An attachment's content type, and the order members and enum values are declared in.
- Whether a reference type is annotated nullable (`string` or `string?`), on a member or on a command's or result's property. The server enforces a command's annotation all the same ([Commands](commands.md#declaring-a-command)).
- [`[Masked]`](masking.md) on a `string`, a `byte[]`, a navigation or a collection. The generator declares a masked `string` as `string?`, but a client generated before it was marked can already hold the null.
- Policies of every kind, which the server decides afresh on each request.
- The URL budget: the longest encoded query the server wants a client to send as a URL (`ScryOptions.QueryUrlLimit`, 4,096 characters by default). It describes the network in front of the server rather than the model, and the server advertises it on every response rather than enforcing it ([Caching](caching.md)).
- `MaxPageSize` and the other [limits](server.md#limits), for the reason given under [Tightening a limit](#tightening-a-limit).


## Detecting a stale client

A generated client is bound to the model surface it was generated against. That is fine while the two change together, but a **deployed** client can outlive a server redeploy. A Blazor WASM app can stay cached and open in a browser tab, and an installed desktop app even more so, since it can sit unpatched on a machine for months. If the model has since changed incompatibly, the first symptom would otherwise be a query that starts returning `400`.

Every response includes the server's [schema stamp](wire-format.md#schema-stamp), so the client can notice the drift *before* anything breaks. `ScryClient` exposes it in these members:

| Member | Use |
| --- | --- |
| `ServerSchemaStamp` | The stamp from the most recent response, or null before the first. |
| `ServerWireVersion` | The wire version from the most recent HTTP response, and 1 until one carries it. |
| `SchemaStale` | True once that stamp differs from the client's own, or that version is newer than the client's. Poll it wherever convenient. |
| `SchemaStaleDetected` | Raised the first time drift is detected. Handle this one to show a prompt. |

The stamp is part of the [response body](wire-format.md#response), so this works over **any** transport (SignalR, or an in-process `ScryProcessor`), not only HTTP. The HTTP transport also reads it from the `Scry-Schema-Stamp` header, which covers error responses too, since an error body carries no stamp.

A server can also move to a newer [wire format](wire-format.md#versioning) on the same model, which changes no stamp. Over HTTP it says so in the `Scry-Wire-Version` header of every response, and the client reports that as drift too: a reload fetches a client that reads the newer format. The header is read before the body, so an app is prompted even by an answer it then cannot read. Over any other transport such an answer fails with a `ScryWireException` whose message says that the server is newer, and the event is not raised. A server on an *older* version than the client is not drift, since a reload would fetch the same client.

The event passes a `SchemaDrift` with both stamps (`ClientStamp`, `ServerStamp`) and the server's wire version (`ServerWireVersion`). Where only the wire version has moved, the two stamps are the same. It is raised at most once per `ScryClient`, so an app that sends many queries does not prompt again on every one.

Here is the exchange in which a client first sees drift. What it sees when a later query breaks is drawn under [When the break arrives](#when-the-break-arrives):

```mermaid
sequenceDiagram
    participant App
    participant Client as ScryClient
    participant Server

    App->>Client: a query
    Client->>Server: the request, carrying the client's stamp
    Server-->>Client: rows, with the server's stamp<br/>in the body and the Scry-Schema-Stamp header
    Note over Client: the two stamps differ
    Client-->>App: SchemaStaleDetected, raised once
    Client-->>App: the rows
    Note over App: shows a reload prompt
```

Drift is **not** an error. The query that revealed it has already succeeded, and an additive model change (a new source, a new member) leaves an older client working indefinitely. Treat the signal as "a newer client exists", not "this client is broken".

The [sample](sample.md) handles it in a banner component rendered above the router. The banner subscribes to the event when it initializes, and offers a reload:

<!-- snippet: detectSchemaDrift -->
<a id='snippet-detectSchemaDrift'></a>
```cs
protected override void OnInitialized() =>
    Client.SchemaStaleDetected += OnSchemaStale;

// The server has been redeployed with a different query surface, so a newer client exists. The
// app is still working — queries against the old surface keep succeeding — so show a prompt
// rather than reloading out from under whatever the user is doing.
void OnSchemaStale(SchemaDrift value)
{
    drift = value;
    InvokeAsync(StateHasChanged);
}

// Bypasses the browser cache, so the reload fetches the newly published client.
void Reload() =>
    Navigation.Refresh(forceReload: true);
```
<sup><a href='/samples/Sample.WebClient/StaleBanner.razor.cs#L12-L28' title='Snippet source file'>snippet source</a> | <a href='#snippet-detectSchemaDrift' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The prompt itself is ordinary markup. The banner renders only after drift has been detected:

<!-- snippet: staleBannerMarkup -->
<a id='snippet-staleBannerMarkup'></a>
```razor
@if (drift is not null)
{
    <div class="stale" role="alert">
        <span>A newer version of this app is available.</span>
        <button @onclick="Reload">Reload</button>
    </div>
}
```
<sup><a href='/samples/Sample.WebClient/StaleBanner.razor#L4-L12' title='Snippet source file'>snippet source</a> | <a href='#snippet-staleBannerMarkup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Prompt rather than reloading automatically. A forced reload discards whatever the user was in the middle of, and their current client still works. There is no reason to interrupt them mid-task for a change that has not broken anything yet.


## When the break arrives

Eventually a drifted client's query does fail: a member it still references has been removed, or a result no longer fits the shape it was generated for. These failures are recognized as staleness, and all of them are thrown as one exception, **`ScryStaleClientException`**:

| Failure | Attributed by |
| --- | --- |
| The server rejects the query (`400`) | `"code": "StaleClient"` on the [error body](wire-format.md#the-error-body), instead of the `Validation` code it would otherwise have |
| The query fails during execution (`500`) | the same code, instead of `ExecutionFailed`. A drifted client's query can still fail in ways that neither validation nor rebinding can identify |
| A result contains an enum value name the generated model does not have | the client's reader, after the [alias table](annotations.md#the-response-side) fails to resolve it |
| A result cannot be read at all, such as a widened numeric that now overflows, or a member that became nullable | the client, when the stamp or the wire version already shows that it has drifted |

Here is what a stale client sees in each of those cases, and in the one refusal it recovers from by itself: a query that compares a member the server now marks [`[Sensitive]`](annotations.md#sensitive) with a constant, which the client sent as a URL because its model does not know the mark:

```mermaid
sequenceDiagram
    participant App
    participant Client as ScryClient
    participant Server

    App->>Client: a query the server's model no longer fits
    Client->>Server: the request, carrying the client's old stamp
    Note over Server: the stamps differ, so a failure<br/>is attributed to the client being stale
    alt validation rejects it, such as for a removed member
        Server-->>Client: 400, code StaleClient
        Client-->>App: ScryStaleClientException
    else it compares a member now marked sensitive, sent as a URL
        Server-->>Client: 400, code StaleClient, requiresBody true
        Client->>Server: the same request, once more, as a POST body
        Server-->>Client: rows
        Client-->>App: the rows
    else it fails while running
        Server-->>Client: 500, code StaleClient
        Client-->>App: ScryStaleClientException
    else it runs, and a row does not fit the generated model
        Server-->>Client: rows, with the alias table<br/>where enum values have previous names
        Note over Client: an enum name no alias resolves,<br/>or a value the reader cannot read
        Client-->>App: ScryStaleClientException
    end
    Note over App,Server: over HTTP every answer carries the Scry-Schema-Stamp header, read before the body,<br/>so SchemaStaleDetected has been raised before any exception is thrown
```

For a client that is wrong for any other reason, the server keeps the ordinary 400/500 shape. When the stamps match and the server is on no newer wire version, the client keeps the raw parse failure: a current client that fails to read a current payload has a bug, not drift, and that failure must stay loud. The leniency applies only where the stamp or the version *proves* the client is behind.

So one `catch` covers every failure that a newer client would fix. Where there was an original exception, it is kept as `InnerException`.

The exception and the `SchemaStaleDetected` event complement each other. The stamp header is present on rejections too, and the client records it before reading the payload. So `SchemaStaleDetected` is already raised by the time the exception is thrown: on the failed query itself if no earlier response had shown the drift, since the event is raised at most once. That ordering is also what lets the client classify an unreadable payload in the first place. An app with the banner shown earlier therefore needs no extra handling: the failed query throws, and the reload prompt is already on screen explaining why. Handle the exception where that gives a better experience, such as retrying the interrupted operation after the reload, not because the signal would otherwise be lost.

The [sample](sample.md)'s Index page tells the stale failure apart from an application error where it runs its queries:

<!-- snippet: handleStaleClient -->
<a id='snippet-handleStaleClient'></a>
```cs
// The query failed because this deployed app was generated against a model surface the server
// no longer has. SchemaStaleDetected has already fired on the same response, so the reload
// banner is showing; render a directed placeholder for the data that could not load, rather
// than presenting the failure as an application error.
catch (ScryStaleClientException)
{
    stale = true;
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L150-L159' title='Snippet source file'>snippet source</a> | <a href='#snippet-handleStaleClient' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

In place of the data, the stale branch renders a placeholder that points to the reload prompt. The fix is a reload, and the banner offering one is already visible above:

<!-- snippet: staleDataMarkup -->
<a id='snippet-staleDataMarkup'></a>
```razor
@if (stale)
{
    <p class="stale" role="alert">
        This page needs a newer version of the app. Use the reload prompt above to update.
    </p>
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor#L18-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-staleDataMarkup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The generic `catch` stays: a failure without the stale marker is an ordinary error and should still look like one. Order matters. Put `ScryStaleClientException` first, since the general handler would otherwise catch it.


## What is not handled

The sections above cover the changes a deployed client survives or is told about. This section covers the opposite: the changes that are **not** bridged, and why each is excluded by design rather than by omission. None of them is a bug to be fixed later. In each case the alternative was worse.

Which of them matter depends on what the clients still deployed ask for. [Client usage](client-usage.md) records that, and a test then reports the clients a change would break, or leave misreading an answer, before it ships.

Each entry below starts with the **direction** in which the change causes trouble: filtering a query (the request), or materializing rows (the response). Several changes affect both, and the two halves do not always behave alike. A representation change is caught in the response and missed in the request.


### Adding an enum value that reaches results

**Request:** unaffected. **Response:** `ScryStaleClientException` on the row carrying the new value.

The [alias table](annotations.md#the-response-side) maps a renamed value to a name the client already has. A genuinely new value has no old name to map from, so there is nothing to translate. The change is additive on the server but breaking for old clients: the one asymmetry in the additive story.


### Changing a scalar's representation

**Both directions:** sometimes a clean failure, sometimes nothing at all, and which one happens depends on the *value*, not on the change. This is the least reliable signal of all, and the two halves fail by different rules, so they are covered separately.


#### The request half

A literal is sent on the wire as text plus a loose [`ClrTypeTag`](wire-format.md#const). At a comparison, the server **ignores the tag** and parses the text into whatever type its own schema now gives the member: CLR types come from the schema, never from the wire. So the question is never "did the type change", but "does this text still parse, and is this operator still defined for the result".

*Loosening* a member to `string`, from a number, a `bool`, an enum or anything else, always parses, because reading text as text cannot fail:

| A client generated against `int Age` wrote | The server builds | Result |
| --- | --- | --- |
| `Age == 30` | `Age == "30"` | **Silent.** Executes and returns whatever matches the text. |
| `Age != 30` | `Age != "30"` | **Silent.** |
| `Age > 30` | — | Rejected — `>` is not defined for two strings. |

Ordering comparisons are caught by accident. .NET defines no relational operator on `string`, so the expression cannot be built, and the query is rejected before it runs. Equality *is* defined, so it goes straight through. **An equality filter against a member retyped to `string` is the one case with no signal on either half of the round trip.**

*Tightening* a member from `string` to another type is caught only when the text does not parse as the new type:

| A client generated against `string` wrote | The server does | Result |
| --- | --- | --- |
| `Id == "1"` | parses `1` | **Silent** — and, as it happens, correct. |
| `Status == "FullTime"` | parses the enum value | **Silent** — and correct. |
| `Status == "Alice"` | enum parse fails | Rejected (`400`) — `'Alice' is not a value of enum 'Status'.` |
| `Id == "Alice"` | `int.Parse` fails | Rejected (`400`) — `'Alice' is not a valid Int32 value.` |

Parsing happens while the expression is rebound, after validation has already passed. Even so, a value that does not parse is reported as a rejected query, never as a server fault. For an enum or `char`, the message names what the text failed to be. For every other scalar, it names the member's type. For a drifted client, the rejection is attributed to the stamp and reaches the client as `ScryStaleClientException`, so the same `catch` covers it.


#### The response half

When rows are materialized, what matters is **JSON's token kinds**, not CLR types. A change from one token kind to another cannot be read. A change that stays within a kind goes unnoticed until a value no longer fits:

| Retype | Token kinds | Result |
| --- | --- | --- |
| `int` → `string`, or `string` → `int` | number ↔ string | Caught |
| `bool` → `string`, or `string` → `bool` | boolean ↔ string | Caught |
| enum → `string`, or `string` → enum | string → string | **Silent** — enum values serialize as their names, which are strings either way |
| `Guid` or `DateTime` → `string` | string → string | **Silent** |
| `int` → `long` | number → number | **Silent** until a value exceeds `int` |

So the response half is *not* the safety net it appears to be. It catches a retype only when the new type serializes to a different JSON token, and the string family is wide enough that enums, `Guid` and `DateTime` all pass as text. When it does catch one, the failure is a bare `JsonException`, which becomes a `ScryStaleClientException` only [where the stamp already proves the client is behind](#when-the-break-arrives).


#### Why it is not bridged

Catching the request half would mean type-checking `ConstNode.Tag` against the member, but the tags are deliberately loose. `uint`, `ulong` and `char` have no tag of their own and use the `String` tag, and `short` and `byte` use `Int32`. So a strict check would reject legitimate traffic from a fully current client. A looser "compatible" check lets through exactly the number-versus-text case worth catching, since `String` is the fallback tag. No rule separates the two.

Treat a representation change as needing a coordinated deploy, or rename the member at the same time ([below](#the-common-shape)).


### Tightening a limit

**Request:** the plain `400` the limit produces, with no drift signal.

`MaxPageSize`, `MaxNavigationDepth` and the other limits are [server options](server.md#limits), not schema, so they are rightly left out of the stamp. A reload would not help: the client's own code requests the page size, so the fix is a change to the app. Reporting it as drift would tell the user to do something that cannot fix it.


### Reusing a retired name for something else

**Both directions:** the query silently gets whatever now has that name. A reused source or member sends a filter to the wrong place, and a reused enum value materializes a row with the wrong member.

Every other mistake here fails loudly, apart from a changed representation, which fails for some values and not others. This one cannot: once an entry is pruned, nothing records that the name ever meant something else, so no startup check can catch it. See [pruning](annotations.md#renaming).


### Removing a source, member, or enum value

**Both directions:** `ScryStaleClientException`. The filter is rejected, or the row cannot be read.

This cannot be bridged *by definition*: the data is gone. It is listed among the [handled failures](#when-the-break-arrives) because it is detected and attributed, not because the client keeps working.


### The common shape

Most of these have the same shape: the *meaning* changed while the *name* stayed the same. Scry's compatibility machinery is a name-mapping layer. It can say "this used to be called that", and nothing more. No such layer can express a change that keeps a name but alters what it means, in either direction. That is why the answer there is a coordinated deploy rather than a broader mechanism. Tightened limits are the exception: they are not a naming problem at all, but a bound on what the surface will serve.

This also suggests a workaround where a coordinated deploy is not possible: if the meaning has to change, change the name with it. Retyping `Age` from `int` to `string` **and** renaming it, with no `PreviousNames` entry because the old name no longer means what it did, turns an unbridged change into a bridged one. The member the deployed client filters on no longer exists, so the query is rejected. The rejection is attributed to the stamp, and the client gets a `ScryStaleClientException` that points to the reload prompt, instead of silently comparing numbers as text. This does not keep the old client working. It makes the client fail where it would otherwise have been quietly wrong, at the cost of a rename the model might not otherwise want.

For anything on this list except a tightened limit, which is left out of the stamp, the [stamp](#the-two-version-axes) still changes, so `SchemaStaleDetected` still fires and the reload prompt still appears. The difference is that queries break before the user acts on the prompt, rather than continuing to work while they decide.


## The versioning spectrum

Every client/server API has to decide how long older clients keep working. The choice is a spectrum, and each position on it trades one set of costs for another.

At one end is **no versioning**. The server exposes exactly one surface and makes no attempt to keep older clients working, so a client breaks as soon as a server change is *incompatible* with what it uses. At the other end is **never break**: every surface the server has ever shipped keeps working forever. Neither end is free. One pushes the cost onto *deployments* and the other onto *maintenance*, and most real systems sit somewhere in between.

Here are five representative positions, from the most willing to break to the least:

- **No versioning**: one surface, and no compatibility promises. A client that has drifted keeps working until the server ships a change it cannot handle, and then gets a hard error with no warning. Cheapest to build, and the most disruptive when it breaks.
- **Drift detection**: still one surface, but every response tells the client the server's current schema. A stale client can then *notice* that it has drifted and update itself (reload, re-fetch, prompt) instead of failing a query. This is where Scry sits, through the [schema stamp](#the-two-version-axes).
- **Additive-only evolution**: a standing promise never to remove or change existing surface, only to add to it. Old clients keep working on the subset they know. Nothing breaks, but the surface can only grow.
- **Parallel versions**: `v1`, `v2`, … served side by side, each a maintained contract. Clients migrate on their own schedule within a deprecation window.
- **Never break**: permanent backward compatibility. Every version is supported indefinitely, and nothing a client has ever relied on is allowed to change.


### The impacts

The positions differ along six axes:

- **Deployment risk** — the chance that shipping a server change breaks a client that is already live (or cached in a browser tab).
- **Server change freedom** — how freely the server's surface can be changed, renamed or removed without ceremony. High freedom allows a fast release cadence. Low freedom means compatibility constrains every change.
- **Technical debt** — the compatibility shims, dead columns, deprecated fields, and parallel code paths carried forward to keep old clients working.
- **UI ↔ business-model lag** — how far a running UI is allowed to drift from the *current* model and business rules. Strong backward compatibility cuts both ways. It lets an old client keep running, which also means users can keep seeing an outdated version of the business long after it changed.
- **Developer effort** — the ongoing engineering cost of the strategy, separate from debt: discipline, tests across versions, migration tooling.
- **Failure mode** — what a mismatch *feels like*: a hard error a user hits, a self-healing prompt, or nothing at all.


### Comparison

| | No versioning | Drift detection *(Scry)* | Additive-only | Parallel versions | Never break |
| --- | --- | --- | --- | --- | --- |
| **Deployment risk** | High — any incompatible change breaks live clients | Medium — a breaking change still breaks in-flight queries, but the client self-heals; additive changes are safe | Low — old clients keep working | Low — old versions keep serving | Lowest — nothing ever breaks |
| **Server change freedom** | Highest — change anything, anytime | High — same freedom, with a safety net | Medium — add freely, never remove or change | Medium — new version anytime, but each is a commitment | Lowest — every change gated by compat forever |
| **Technical debt** | Lowest — one surface, no shims | Low — one surface | Growing — deprecated surface accumulates and can't be cleaned | High — multiple live code paths and migration machinery | Highest — everything supported forever |
| **UI ↔ business-model lag** | Uncontrolled — a lagging UI runs silently until a breaking change forces it out | Minimal — stale clients are detected and prompted promptly | Can be large — old clients linger indefinitely | Bounded by the deprecation window | Unbounded — ancient clients live forever; the model ossifies |
| **Developer effort** | Low ongoing effort, but high coordination per deploy | Low — the mechanism is built in | Medium — discipline to stay additive | High — build, test, and support N versions | Highest |
| **Failure mode** | Hard error the user hits first | Early signal before the break; graceful self-update | Silent — nothing breaks | Silent within the window, then a planned cutover | Silent |

No column is "correct". The table shows what each position optimizes for. A tightly coupled internal app whose client and server deploy in lockstep is well served by **no versioning**. A public API with thousands of consumers it does not control is pushed toward **parallel versions** or **never break**, and pays for it in debt and lag.


### Where Scry sits

Scry's client is **generated and type-safe** against a specific model surface, so the query schema is deliberately *not* versioned in parallel. There is one surface at a time, and keeping several live would defeat the point. Instead, Scry takes the **drift-detection** position. The wire *format* is versioned and fails closed ([The two version axes](#the-two-version-axes)). The *model* surface is not versioned, but it is stamped, so a deployed client detects drift early and updates itself rather than discovering the problem through a failed query. This keeps the deployment cadence high and technical debt low. The cost is that a breaking model change requires clients to regenerate, and the stamp turns that into a graceful reload rather than a broken page.

Renames are the one breaking change with a built-in soft landing. With `[PreviousNames]`, the server keeps accepting the name a source, member, enum value, command or capability was previously exposed under, and maps a renamed enum value in a result back for a drifted client, so a deployed client can keep querying and sending until it picks up a regenerated one ([Renaming](annotations.md#renaming)). The rename still shows up as drift: previous names buy a migration window, not silence. They are meant to be removed once clients have refreshed, which is why Scry stays short of the *additive-only* position.
