# Debug sidecar

`Scry.Client` ships an opt-in debug sidecar for Blazor WebAssembly apps. The sidecar and the client's [`ScryPendingWork`](commands.md#a-command-that-takes-longer) panel are Razor components, so a WPF, Windows Forms or console client has neither. Everything else in `Scry.Client` works the same in every host, as [Client hosts](clients.md) explains.

The sidecar keeps what it captures in a singleton. In WebAssembly that is one browser tab. Do not register it in a server-rendered Blazor app (Blazor Server, or interactive server rendering), where a singleton is shared by every user of the process, and the panel would show each user the others' requests, including any sensitive constants in them.

The panel opens on the right of the running page and lists every Scry exchange the app has made. For each one it shows:

- the wire request, decoded and pretty-printed, including a GET URL's `q=` parameter, which is otherwise an opaque compressed string
- the response, pretty-printed
- the request and response headers

A [live query](live-queries.md) is listed as a session, with its connections under it and every event that came back.

A selected exchange has buttons that copy its URL and its wire request, and the panel's **Clear** button forgets every exchange captured so far.

<img src="../samples/Sample.Tests/UiScreenshotTests.SampleSidecar.verified.png" border="1" alt="The sidecar open over the sample app: the captured exchanges, queries and attachment fetches alike, and one query's decoded request, response, and headers">

Open and close it with <kbd>Alt</kbd>+<kbd>Q</kbd> (configurable), or with the small floating **Scry** button in the page's corner. While closed, it renders only that button, or nothing at all if the button is turned off.

The panel works without a mouse. Opening it moves the focus into it, every row is a button, and <kbd>Esc</kbd> closes it and puts the focus back where it was.


## Enabling it

Register the sidecar's services and attach its capture handler to the `HttpClient` the app's `ScryClient` is built from. The sample builds it from a named client, `scry`, as [Getting started](getting-started.md#3-the-client) shows, so that is where the handler goes:

<!-- snippet: sidecarRegistration -->
<a id='snippet-sidecarRegistration'></a>
```cs
services.AddScrySidecar();
services
    .AddHttpClient("scry")
    .AddHttpMessageHandler<ScrySidecarHandler>();
```
<sup><a href='/samples/Sample.WebClient/Program.cs#L57-L62' title='Snippet source file'>snippet source</a> | <a href='#snippet-sidecarRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Then render the panel once, above the router:

<!-- snippet: sidecarMarkup -->
<a id='snippet-sidecarMarkup'></a>
```razor
<ScrySidecar />
```
<sup><a href='/samples/Sample.WebClient/App.razor#L2-L4' title='Snippet source file'>snippet source</a> | <a href='#snippet-sidecarMarkup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The plain `AddScryClient(endpoint)` overload builds the client from the container's own `HttpClient`, which has no handler pipeline to attach to. An app that registered Scry that way switches to the overload that names a client before adding the sidecar.

The handler is attached explicitly, not automatically, so the sidecar watches only the client the app attaches it to, not every `HttpClient` in the container. If the app also uses the [caching handler](caching.md), register the sidecar's handler after it. The sidecar then records the real wire exchange (the `If-None-Match` request and the raw 304) rather than the cache's replay.


## Options

`AddScrySidecar` takes an optional delegate that sets `ScrySidecarOptions`:

| Option | Default | Meaning |
| --- | --- | --- |
| `Enabled` | `true` | Whether the sidecar does anything. `false` turns it off completely: nothing is captured, no key listener is registered, and nothing renders. |
| `ToggleShortcut` | `"Alt+Q"` | The shortcut that opens and hides the panel: one key and any of `Ctrl`, `Alt`, `Shift` and `Meta` (or `Cmd`), joined with `+`, such as `"Ctrl+Shift+D"`. A value it cannot read falls back to the default. |
| `ToggleButton` | `ScrySidecarOptions.Always` | Decides whether the floating button is shown while the panel is closed. Asked once, when the panel first loads. |
| `ExplorerRoute` | `"/scry"` | Where the query explorer is mapped, for [Open in explorer](#open-in-explorer). Null hides the action. |
| `MaxEntries` | `100` | Captured entries kept. Beyond this the oldest is evicted, passing over a live query that is still open. |
| `LiveRefresh` | 500 ms | How often an open live query's row may redraw, and how often the times it shows are brought up to date. A live query answering steadily still redraws at this rate. |
| `MaxSubscriptionEvents` | `200` | Events kept per connection of a live query, heartbeats included. Beyond this the oldest is dropped, and the row says how many were. |
| `MaxRetainedAnswers` | `3` | Answers kept with their bodies, per connection, most recent first. |
| `MaxRetainedAnswerBytes` | 16 KiB | The largest answer whose body is kept. A longer one is listed with its size. |
| `DownloadClient` | null: a plain `HttpClient` | The client the **Download** action re-sends an attachment request with. |

Capture is on by default once the sidecar is wired up. For builds that should not have a query log, set `Enabled` from the environment:

```cs
builder.Services.AddScrySidecar(_ => _.Enabled = builder.HostEnvironment.IsDevelopment());
```

Override the shortcut where <kbd>Alt</kbd>+<kbd>Q</kbd> clashes with a browser, keyboard-layout or assistive-technology binding.

By default everyone sees the floating button: it is the visible way to open the panel, and the only way on a touch device. Either way, the panel's own **Close** button hides an open panel. `ScrySidecarOptions.Never` removes the floating button, so the shortcut becomes the only way to open the panel:

```cs
builder.Services.AddScrySidecar(_ => _.ToggleButton = ScrySidecarOptions.Never);
```

`ToggleButton` is a predicate over the app's services, so its result can depend on the current context. This test shows the button only to a developer. It reads a stand-in for the signed-in user, and an app reads its `AuthenticationStateProvider` from `services` the same way:

<!-- snippet: sidecarTogglePredicate -->
<a id='snippet-sidecarTogglePredicate'></a>
```cs
var options = new ScrySidecarOptions
{
    ToggleButton = async services =>
    {
        var user = services.GetRequiredService<FakeCurrentUser>();
        await Task.Yield();
        return user.IsDeveloper;
    }
};
```
<sup><a href='/samples/Sample.Tests/SidecarComponentTests.cs#L41-L51' title='Snippet source file'>snippet source</a> | <a href='#snippet-sidecarTogglePredicate' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The predicate is evaluated once, when the panel first loads. If the result should change during a session, for example when a user signs in after the app has started, put the condition in the markup instead. Render `<ScrySidecar />` inside the condition (an `<AuthorizeView>`, for example). The component is then created and removed along with the condition, and evaluates everything again each time it is created.


## What is captured — and what deliberately is not

- **Queries and batches** are recorded whole: the decoded request, the pretty-printed response, and both header sets. Their bodies are safe to buffer because the client buffers them itself.
- **Streams** are recorded as status and headers only. A streamed result is meant to be read a row at a time, and buffering it for display would stall the read.
- **Live queries** are recorded as one entry each, with every event that came back, however many connections it took to keep the live query open. A [live query](live-queries.md)'s response has no end to buffer up to, so the sidecar reads it as it arrives instead; see [Live queries](#live-queries) below.
- **Commands** are recorded as one entry each, named after the command:
  - A command the server answered at once shows the request and the receipt.
  - A command answered with a stream of receipts shows the request and the headers only, since the client reads the stream above the handler.
  - Asking about the command again by its id adds to the same row.
  - Where the app passes its client to [`Observe`](#live-queries-the-sidecar-cannot-see), the row also shows the state the client reported: sent, refused, pending, reattaching, completed, failed or unknown.
  - The capabilities request is listed as a command exchange that is not about any one command.
- **Attachments** are recorded as status, headers and the *request* body. The content itself is never cached. The **Download** action re-sends the captured request and hands the fresh bytes to the browser, so the server's policies check every download again. Supply `DownloadClient` when that request needs the app's handler pipeline (for an auth header, for example).
- **Sensitive constants are shown.** A query that compares a `[Sensitive]` member with a constant is sent as a POST body, and the panel shows bodies. The sidecar shows the app's own traffic in as much detail as browser devtools, so add it only to builds where opening the network tab would be equally acceptable.

The handler sorts each request before sending it, and decides what to keep once the response headers arrive, in this order. Anything that goes wrong while recording is swallowed, so the sidecar never turns a working request into a failed one:

```mermaid
flowchart TD
    Request["A request on the HttpClient<br/>the handler is attached to"] --> Enabled{"Enabled?"}
    Enabled -->|"no"| Untouched["Sent on, nothing recorded"]
    Enabled -->|"yes"| Sort["Sorted by URL, method and content type:<br/>attachment, batch, stream, live query,<br/>command, query or other"]
    Sort --> Capture["Request captured: headers, a GET's q= decoded,<br/>a JSON body read, a command's id"]
    Capture --> Send["Sent on down the pipeline"]
    Send -->|"throws"| Thrown["Recorded with the error, and rethrown"]
    Send -->|"response headers arrive"| Kind{"What came back?"}
    Kind -->|"a command answered with<br/>a stream of receipts"| Receipts["Headers recorded, the command shown as pending,<br/>the body passed through"]
    Kind -->|"a live query answered<br/>with an event stream"| Tee["The live query's row opened, or found again on a reconnect,<br/>and the body wrapped so each event is copied as the client reads it"]
    Kind -->|"a stream, an attachment or other,<br/>whatever the status"| HeadersOnly["Status and headers recorded,<br/>the body passed through"]
    Kind -->|"anything else, a refused<br/>live query or command included"| Buffered["Body read whole, pretty-printed and recorded,<br/>then handed back as the same bytes"]
```

One logical query is not always one entry. A GET that the server refuses to take in a URL is retried as a POST, so it appears twice. A batch combines several queries into one entry, sent either way. A live query is always one entry, however many times it had to reconnect.


## Live queries

A [live query](live-queries.md) is a session, not a single exchange, and its row shows it that way. A status and a latency would describe only the handshake after the first moment. Instead, the row shows the live query's state, how many answers have arrived, and how long ago anything last arrived. That last number tells an idle live query from a hung one. The server pings an idle connection, so a row whose last event is only seconds old is healthy, however long ago its last new answer was.

<img src="../samples/Sample.Tests/UiScreenshotTests.SampleSidecarLive.verified.png" border="1" alt="The sidecar over the live sample: two live queries as sessions, one expanded to the connection holding it open, and that connection's event timeline">



Expanding the row lists its connections under it, newest first. Each connection shows what it resumed from and how it finished: `end` with the server's reason, `closed` if the app ended it, or `cut` if it stopped without any closing event. Selecting a connection shows its event timeline: every `result` with its size and the identifier the next connection will send back, every `ping` and `unchanged` heartbeat, and the closing event. Selecting a `result` shows the answer itself, if it is recent enough to still be kept.

Reading the body must not hold up the code consuming it, so nothing is buffered: each read is passed straight through, and the sidecar frames a copy as it goes past. Nothing is read until the consumer asks for it, so the panel shows what the app saw rather than what had arrived on the socket.

A live query can stay open for days, so what the sidecar keeps is bounded: `MaxSubscriptionEvents` events per connection, `MaxRetainedAnswers` answers kept with their bodies, and at most `MaxRetainedAnswerBytes` per answer. A longer answer is listed with its size instead. A connection replaced by a newer one keeps only its last answer. An open live query is not evicted to stay within `MaxEntries`. Only when the log grows past twice that many does the oldest entry go even if it is still open, and the sidecar then stops recording that live query.

A live query the server refuses is not a stream at all, so it is recorded like any other failure, with the server's reason.


### Live queries the sidecar cannot see

The sidecar watches the `HttpClient` it is attached to. A client built over `ScrySignalRClient` sends its live queries over a hub connection instead, so none of that traffic reaches the handler. Pass the client to `ScrySidecarStore.Observe` and its live queries are listed anyway. The store is the singleton `AddScrySidecar` registers, so it can be injected anywhere. The sample's live pages are given it by the container, and call this as soon as they build a client over a hub:

<!-- snippet: sidecarObserve -->
<a id='snippet-sidecarObserve'></a>
```cs
// A hub carries its live queries on one socket that never reaches the sidecar's HTTP
// handler, so this client is handed to the panel directly or they would not be listed.
sidecar.Observe(client);
```
<sup><a href='/samples/Sample.WebClient/Pages/Live/LiveTransport.cs#L84-L88' title='Snippet source file'>snippet source</a> | <a href='#snippet-sidecarObserve' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Observe` shows what the client itself knows about its live queries: their states, their answers, and which attempt each is on. For a live query over a hub, that is all the sidecar has: there are no connections, event identifiers or sizes, and the row says so. For a live query over HTTP, the wire already provides most of the picture, and `Observe` adds the client's authoritative view. Without it, a live query is still listed, its reconnects are still folded into one row, and every event is still shown. But the gap between two connections reads as `retry` without the client having confirmed that it will reconnect.

`Observe` lists the client's [commands](commands.md) the same way, from `CommandActivity`. A command sent over a hub never reaches the handler. For a command sent over HTTP, the client's own report of its outcome is added to the row the exchange created. Both appear as one row, keyed by the command's id.

`Observe` is separate from `AddScrySidecar` because the app builds its own `ScryClient`, so at registration there is no client to attach to.

Call `Observe` once per client. Each call subscribes to the client's activity again, so a second call reports everything twice, and the row of a live query over a hub counts each answer twice.


## Open in explorer

Every captured query whose request can be turned back into C# gets an **Open in explorer** action. It opens the [query explorer](explorer.md) in a new tab with the query already in the editor, using the explorer's own share-link format. The snippet goes in the URL fragment, which is never sent to a server.

The action is hidden when the request cannot be written back exactly as a snippet the explorer accepts. It is always hidden for a query with a `[Sensitive]` constant, because the constant is the secret and a link is made to be shared.

Point `ExplorerRoute` at wherever `MapScryExplorer` is mapped, or set it null to hide the action. The link is `ExplorerRoute` followed by `/#q=` and the query, so a path such as the default `/scry` is read from the root of the page's own origin, not from the app's base address. Where the explorer is served from another origin, as when the WebAssembly app is hosted apart from the server, set `ExplorerRoute` to the explorer's full URL, such as `https://api.example.com/scry`.
